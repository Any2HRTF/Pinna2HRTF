from __future__ import annotations

import argparse
import json
import os
import shlex
import shutil
import subprocess
import tempfile
import uuid
from contextlib import ExitStack
from datetime import datetime, timezone
from pathlib import Path, PurePosixPath
from types import SimpleNamespace
from typing import Callable, Iterable

from .CLI import STAGES
from .Config import NumCalcConfig, PipelineConfig, evaluation_grid_path, load_config, save_config, template_config
from .FileIdentity import cached_sha256, mesh_identity_matches, sha256, write_json
from .LiveEvents import emit_live_event


Logger = Callable[[str], None]


def log_default(message: str) -> None:
    print(message, flush=True)


def input_paths(config: PipelineConfig, validate: bool = False):
    if not config.scan_preparation.enabled and not (config.paths.edited_left_ear or config.paths.edited_right_ear):
        return config.paths.left_ear, config.paths.right_ear
    from .MeshEditing import reviewed_inputs
    if not config.scan_preparation.enabled:
        return reviewed_inputs(config, validate=validate)
    settings = config.scan_preparation
    if not settings.prepare_left and not settings.prepare_right:
        raise ValueError("Select at least one ear to prepare.")
    if validate:
        from .ScanPreparation import validate_prepared
        validate_prepared(config)
    return reviewed_inputs(config, validate=validate)


def run_scan_preparation(config, dry_run, logger, force=False):
    settings = config.scan_preparation
    if settings.scan_path is None:
        raise ValueError("Choose a full-head scan.")
    if settings.rotation_degrees is None and not settings.whole_head:
        raise ValueError("Set an explicit crop rotation for the full-head scan.")
    rotation_degrees = settings.rotation_degrees or 0.0
    result = "head" if settings.whole_head else "ears"
    if not force:
        try:
            from .ScanPreparation import validate_prepared
            validate_prepared(config)
        except (OSError, ValueError, KeyError, TypeError):
            pass
        else:
            emit_live_event("Prepared head is current; reusing it" if settings.whole_head else "Prepared ears are current; reusing them")
            logger(f"The prepared {result} {'is' if settings.whole_head else 'are'} current. Reusing the files in {config.paths.output_dir / 'Prepared'}")
            return False
    emit_live_event(f"Preparing {Path(settings.scan_path).name} · {'whole head' if settings.whole_head else 'cropped ears'}, rotation {rotation_degrees:g}°")
    logger(f"Preparing full-head scan {settings.scan_path} into {config.paths.output_dir / 'Prepared'}; {'whole head' if settings.whole_head else 'cropped ears'}, rotation {rotation_degrees} degrees")
    if dry_run:
        return False
    from .ScanPreparation import prepare_scan
    prepare_scan(config, logger)
    return True


def forget_ear_reviews(config: PipelineConfig, logger: Logger) -> None:
    """Fresh prepared ears supersede earlier manual edits for the rest of this run.

    Only this run's working copy changes (the desktop apps clear the saved
    project settings themselves).
    """
    settings = config.scan_preparation
    if settings.reviewed_left is not None or settings.reviewed_right is not None:
        logger("Preparation produced new ears. Earlier manual ear edits are not used in this run.")
        settings.reviewed_left = settings.reviewed_right = None


def project_dirs(config: PipelineConfig) -> list[Path]:
    return [config.paths.output_dir / "Projects" / side for side, path in zip(("Left", "Right"), input_paths(config)) if path is not None]


def run_from_config(config: PipelineConfig, stages: Iterable[str] | None = None, dry_run: bool = False, logger: Logger = log_default) -> None:
    from .Outputs import stage_outputs
    from .StageReceipt import record as record_receipt
    selected = list(stages or ["all"])
    config = config.resolved()

    def wanted(stage):
        return stage in selected or ("all" in selected and getattr(config, stage.replace("-", "_")).enabled)

    if any(map(wanted, ("inference", "preprocessing", "numcalc", "postprocessing"))) and not config.scan_preparation.enabled \
            and config.paths.left_ear is None and config.paths.right_ear is None:
        raise ValueError("Set paths.left_ear and/or paths.right_ear, or enable scan_preparation.")
    from .SettingsRules import whole_head_issues
    for issue in whole_head_issues(config):
        if any(map(wanted, issue["stages"])):
            raise ValueError(issue["message"])
    warning = config.preprocessing.hrir_frequency_warning
    if warning and any(map(wanted, ("preprocessing", "numcalc", "postprocessing"))):
        logger("Warning: " + warning)
    if os.name == "nt" and wanted("preprocessing") and not dry_run:
        import bpy
    prepared = False
    if wanted("scan-preparation"):
        with stage_outputs(config, "scan-preparation", dry_run):
            prepared = run_scan_preparation(config, dry_run, logger, force="scan-preparation" in selected)
    if prepared:
        forget_ear_reviews(config, logger)
    if wanted("inference"):
        with stage_outputs(config, "inference", dry_run):
            run_inference(config, dry_run, logger)
            if not dry_run:
                record_receipt(config, "inference")
    if wanted("preprocessing"):
        with stage_outputs(config, "preprocessing", dry_run):
            if "preprocessing" in selected and config.scan_preparation.enabled and "scan-preparation" not in selected:
                prepared = run_scan_preparation(config, dry_run, logger) or prepared
                if prepared:
                    forget_ear_reviews(config, logger)
            run_preprocessing(config, dry_run, logger)
    if wanted("numcalc"):
        with stage_outputs(config, "numcalc", dry_run):
            run_numcalc(config, dry_run, logger)
        if config.numcalc.mode == "slurm" and not dry_run:
            if wanted("postprocessing"):
                logger("SOFA export needs the finished Slurm jobs. Run it after they finish.")
            return
    if wanted("postprocessing"):
        with stage_outputs(config, "postprocessing", dry_run):
            run_postprocessing(config, dry_run, logger)
            if not dry_run:
                record_receipt(config, "postprocessing")


def run_inference(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    config = config.model_copy(deep=True)
    config.paths.left_ear, config.paths.right_ear = input_paths(config, validate=not dry_run)
    logger(f"Running Mesh2PPM in {config.paths.output_dir}")
    if config.paths.left_ear is None and config.paths.right_ear is None:
        logger("No ear meshes were selected for Mesh2PPM.")
        return
    if config.paths.left_ear is not None:
        logger(f"Left input mesh: {config.paths.left_ear}")
    if config.paths.right_ear is not None:
        logger(f"Right input mesh: {config.paths.right_ear}")
    if dry_run:
        return
    from .Outputs import check_output_replacements
    from .StageReceipt import receipt_path
    root = config.paths.output_dir
    destinations = [root / "Intermediates/Results Inference.csv", receipt_path(config, "inference")]
    if config.scan_preparation.enabled:
        destinations.append(root / "Prepared/inference.json")
    for side, source in (("left", config.paths.left_ear), ("right", config.paths.right_ear)):
        if source is not None:
            destinations.extend([
                root / "Intermediates" / side.title() / f"ICP_{source.stem}.stl",
                root / getattr(config.inference, f"prediction_{side}_folder") / f"Prediction_{source.stem}.stl",
                root / getattr(config.inference, f"prediction_parameters_{side}_folder") / f"Prediction_Parameters_{source.stem}.csv",
            ])
    check_output_replacements(root, destinations)
    emit_live_event("Starting Mesh2PPM")
    config.paths.output_dir.mkdir(parents=True, exist_ok=True)
    from .Inference.inference_stl import main
    args = SimpleNamespace(
        configuration=str(config.inference.model_config_file),
        model_checkpoint=str(config.inference.model_checkpoint),
        data_dir=str(config.paths.output_dir),
        target_left_file=config.paths.left_ear.name if config.paths.left_ear is not None else None,
        target_right_file=config.paths.right_ear.name if config.paths.right_ear is not None else None,
        target_left_folder=str(config.paths.left_ear.parent) if config.paths.left_ear is not None else None,
        target_right_folder=str(config.paths.right_ear.parent) if config.paths.right_ear is not None else None,
        prediction_left_folder=config.inference.prediction_left_folder,
        prediction_right_folder=config.inference.prediction_right_folder,
        prediction_parameters_left_folder=config.inference.prediction_parameters_left_folder,
        prediction_parameters_right_folder=config.inference.prediction_parameters_right_folder,
        intermediates_folder="Intermediates",
    )
    main(args)
    if config.scan_preparation.enabled:
        from .ScanPreparation import record_stage
        predictions = [predicted_stl(config.paths.output_dir / folder, source.stem)
                       for source, folder in ((config.paths.left_ear, config.inference.prediction_left_folder),
                                              (config.paths.right_ear, config.inference.prediction_right_folder)) if source is not None]
        if any(path is None for path in predictions):
            raise ValueError("Mesh2PPM did not predict every selected ear.")
        record_stage(config, "inference", predictions)


PREPROCESSING_INPUT_RECEIPT = ".pinna2hrtf-preprocessing-inputs-v1.json"


HEAD_MODEL_SETTINGS = ("head_", "ear_", "projected_cut_", "seam_smoothing_")


def preprocessing_input_signature(config: PipelineConfig) -> dict:
    from .Config import DEFAULT_HEAD_RADIUS_FACTOR
    from .MicrophonePlacement import is_stale, placement_key, read_placements

    settings = config.preprocessing.model_dump(mode="json")
    if settings["head_radius_mm"] is None:
        settings.pop("head_radius_mm")
        if settings["head_radius_factor"] is None:
            settings["head_radius_factor"] = DEFAULT_HEAD_RADIUS_FACTOR
    else:
        settings.pop("head_radius_factor")
    for key in ("enabled", "title", "pictures", "write_intermediates"):
        settings.pop(key, None)
    if config.scan_preparation.enabled and config.scan_preparation.whole_head:
        settings = {"whole_head": True, **{key: value for key, value in settings.items() if not key.startswith(HEAD_MODEL_SETTINGS)}}
    if settings.get("ear_lateral_offset_mm") is None:
        settings.pop("ear_lateral_offset_mm", None)
    if settings.get("torso_mode") == "off":
        settings = {key: value for key, value in settings.items() if not key.startswith("torso_")}
    if settings["skip_mesh_grading"]:
        settings = {key: value for key, value in settings.items() if not key.startswith("mesh_")}
    if config.preprocessing.torso_mode == "acoustic":
        from .AcousticTorso import setup_spec
        settings = {key: value for key, value in settings.items() if key not in ("torso_width_mm", "torso_depth_mm", "torso_height_mm")}
        settings["acoustic_torso_grid"] = setup_spec(config)
    grid = evaluation_grid_path(config)
    grid_hashes = {name: cached_sha256(grid / name) for name in ("Nodes.txt", "Elements.txt")}
    placements = read_placements(config.paths.output_dir)
    ears = {}
    for side, source in zip(("left", "right"), preprocessing_input_paths(config, lambda _: None)):
        if source is None:
            continue
        effective = dict(settings)
        other = "right" if side == "left" else "left"
        effective.pop("source_position_" + other, None)
        effective.pop("source_position_input_" + other, None)
        input_position_key = placement_key(side)
        if is_stale(placements, side, effective[input_position_key], source):
            effective[input_position_key] = None
        ears[side] = {"mesh_sha256": cached_sha256(source), "settings": effective, "grid": grid_hashes}
    return {"format": "pinna2hrtf-preprocessing-inputs-v2", "ears": ears}


def validate_preprocessing_inputs(config: PipelineConfig) -> Path | None:
    from .AcousticTorso import validate_grid
    from .StageReceipt import StageNotCurrent, preprocessing_outputs_match

    path = config.paths.output_dir / PREPROCESSING_INPUT_RECEIPT
    if not path.exists():
        raise ValueError("This project has no record of its simulation inputs. Run Simulation setup first. Existing results are kept.")
    recorded = json.loads(path.read_text(encoding="utf-8"))
    current = preprocessing_input_signature(config)
    if recorded.get("format") != current["format"]:
        raise StageNotCurrent("Run Simulation setup with the current inputs before NumCalc or SOFA export.")
    grid_config = config if config.preprocessing.torso_mode == "acoustic" else None
    recorded_grid = None
    if recorded.get("ears") != current["ears"]:
        if config.preprocessing.torso_mode == "off":
            recorded_settings = next(iter((recorded.get("ears") or {}).values()), {}).get("settings", {})
            spec = recorded_settings.get("acoustic_torso_grid")
            if spec:
                alternate = config.model_copy(update={
                    "preprocessing": config.preprocessing.model_copy(update={"torso_mode": "acoustic"}),
                    "acoustic_torso": config.acoustic_torso.model_copy(update={
                        "max_angular_gap_deg": spec["parameters"]["max_angular_gap_deg"],
                        "delay_model": spec.get("delay_model", "algazi"),
                    }),
                })
                alternate_ears = preprocessing_input_signature(alternate)["ears"]
                for ear in alternate_ears.values():
                    ear["settings"]["acoustic_torso_grid"] = spec
                if recorded["ears"] == alternate_ears:
                    grid_config, recorded_grid = alternate, spec
        if grid_config is None or config.preprocessing.torso_mode == "acoustic":
            raise StageNotCurrent("The inputs or settings of Simulation setup changed. Run it again before Calculation or SOFA export.")
    if not preprocessing_outputs_match(config, recorded.get("outputs") or {}):
        raise StageNotCurrent("The generated solver inputs changed. Run Simulation setup again.")
    return validate_grid(grid_config, recorded_grid) if grid_config else None

def run_preprocessing(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    emit_live_event("Preparing ear meshes and building the head model")
    logger(f"Running Simulation setup into {config.paths.output_dir}")
    if dry_run:
        return
    from .Preprocessing import run_preprocessing_pipeline
    left_path, right_path = preprocessing_input_paths(config, logger)
    if config.inference.use_predictions_for_preprocessing and not config.manual_ppm.enabled:
        from .StageReceipt import require_current_inference
        require_current_inference(config, [side for side, path in (("left", left_path), ("right", right_path)) if path is not None])
    signature = preprocessing_input_signature(config)
    receipt = config.paths.output_dir / PREPROCESSING_INPUT_RECEIPT
    if receipt.is_file():
        recorded = json.loads(receipt.read_text(encoding="utf-8"))
        if recorded.get("format") != signature["format"] or recorded.get("ears") != signature["ears"]:
            raise ValueError("Simulation setup has existing outputs for different settings. Reset outputs from Simulation setup or duplicate the project before running it again.")
    evaluation_grid = config.paths.evaluation_grid
    if config.preprocessing.torso_mode == "acoustic":
        from .AcousticTorso import prepare_grid
        emit_live_event("Checking and extending the acoustic torso evaluation grid")
        evaluation_grid = str(prepare_grid(config, logger))
    run_preprocessing_pipeline(
        left_path=left_path,
        right_path=right_path,
        output_dir=config.paths.output_dir,
        mesh_grading_executable=config.paths.mesh_grading_executable,
        mesh2hrtf_path=config.paths.mesh2hrtf_path,
        evaluation_grid=evaluation_grid,
        preprocessing=config.preprocessing,
        logger=logger,
        allow_previous_backups=receipt.is_file(),
        whole_head=config.scan_preparation.enabled and config.scan_preparation.whole_head,
    )
    if signature != preprocessing_input_signature(config):
        raise ValueError("The inputs changed while the mesh was being built. Run Simulation setup again.")
    from .StageReceipt import record_preprocessing
    record_preprocessing(config, signature)
    if config.scan_preparation.enabled:
        from .ScanPreparation import record_stage
        record_stage(config, "preprocessing", [path / "NumCalc/source_1/NC.inp" for path in project_dirs(config)])


def preprocessing_input_paths(config: PipelineConfig, logger: Logger) -> tuple[Path | None, Path | None]:
    if config.manual_ppm.enabled and config.inference.use_predictions_for_preprocessing:
        raise ValueError('Choose one parametric ear model method: Automatic with Mesh2PPM or Manual PPM fitting.')
    left, right = input_paths(config, validate=True)
    if config.scan_preparation.enabled and config.inference.use_predictions_for_preprocessing and not config.manual_ppm.enabled:
        from .ScanPreparation import validate_stage
        validate_stage(config, "inference")
    inputs = []
    for side, source, folder_name, manual_path in [
        ("left", left, config.inference.prediction_left_folder, config.manual_ppm.left_mesh),
        ("right", right, config.inference.prediction_right_folder, config.manual_ppm.right_mesh),
    ]:
        if source is None:
            inputs.append(None)
            continue
        selected = source
        if config.manual_ppm.enabled:
            if manual_path is None:
                raise ValueError(f'Fit the {side} ear before running manual PPM preprocessing.')
            parameters = getattr(config.manual_ppm, f"{side}_parameters")
            if parameters is None or not parameters.is_file():
                raise ValueError(f"Refit the {side} ear: the saved fit parameters are missing.")
            if not manual_path.is_file():
                raise FileNotFoundError(f"Saved manual {side} PPM fit is missing: {manual_path}")
            fit_source = getattr(config.manual_ppm, f"{side}_source")
            identity = getattr(config.manual_ppm, f"{side}_source_identity") or ""
            if (fit_source is None or fit_source.resolve() != source.resolve()
                    or not identity
                    or not mesh_identity_matches(identity, str(fit_source))):
                raise ValueError(f"Refit the {side} ear: the saved fit does not match the current source mesh.")
            selected = manual_path
            logger(f"Using manually fitted {side} PPM for Simulation setup: {manual_path}")
        elif config.inference.use_predictions_for_preprocessing:
            predicted = predicted_stl(config.paths.output_dir / folder_name, source.stem)
            if predicted is None:
                raise FileNotFoundError(f"Run Mesh2PPM for the {side} ear before Simulation setup.")
            selected = predicted
            logger(f"Using predicted {side} ear for Simulation setup: {predicted}")
        inputs.append(selected)
    return inputs[0], inputs[1]


def predicted_stl(folder: Path, preferred_stem: str) -> Path | None:
    if not folder.exists():
        return None
    preferred = folder / f"Prediction_{preferred_stem}.stl"
    if preferred.exists():
        return preferred
    files = [path for path in folder.iterdir() if path.suffix.lower() == ".stl"]
    if len(files) == 1:
        return files[0]
    return None


def run_numcalc(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    if config.scan_preparation.enabled and not dry_run:
        input_paths(config, validate=True)
        from .ScanPreparation import validate_stage
        validate_stage(config, "preprocessing")
    if not dry_run:
        validate_preprocessing_inputs(config)
    if config.numcalc.mode == "slurm":
        run_numcalc_slurm(config, dry_run, logger)
    else:
        run_numcalc_local(config, dry_run, logger)


def run_numcalc_local(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    emit_live_event("Checking completed frequency steps")
    logger(f"Running local NumCalc with {config.paths.numcalc_executable}")
    if not dry_run:
        require_no_slurm_jobs(config.paths.output_dir)
    projects_root = config.paths.output_dir / "Projects"
    projects = project_dirs(config)
    for project_dir in projects:
        if not (project_dir / "parameters.json").exists():
            raise FileNotFoundError(f"Missing Mesh2HRTF project: {project_dir}")
    from .NumCalc import resolve_numcalc_executable, run_local_numcalc
    numcalc_path = resolve_numcalc_executable(config.paths.numcalc_executable)
    logger(f"Local NumCalc project root: {projects_root}")
    if dry_run:
        return
    run_local_numcalc(
        project_path=projects,
        numcalc_path=numcalc_path,
        max_ram_load_gb=config.numcalc.max_ram_load_gb,
        ram_safety_factor=config.numcalc.ram_safety_factor,
        max_cpu_load=config.numcalc.max_cpu_load,
        max_instances=config.numcalc.max_instances,
        starting_order=config.numcalc.starting_order,
        wait_time=config.numcalc.wait_time,
        adaptive_fmm_length=config.numcalc.adaptive_fmm_length,
        automatic_instances=config.numcalc.automatic_instances,
        keep_computer_awake=config.numcalc.keep_computer_awake,
    )


SLURM_RECORD = Path(".pinna2hrtf") / "slurm-jobs.json"
SLURM_WORKERS = Path(".pinna2hrtf") / "slurm"
SLURM_ACTIVE_STATES = {"PENDING", "RUNNING", "REQUEUED", "REQUEUE_FED", "REQUEUE_HOLD", "RESIZING", "SUSPENDED",
                       "CONFIGURING", "COMPLETING", "SIGNALING", "STAGE_OUT", "STOPPED"}
SLURM_CANCEL_HINT = "cancel them with Pinna2HRTF calculation --config <settings> --cancel"


def run_numcalc_slurm(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    from .NumCalc import solver_inputs
    root = config.paths.output_dir
    jobs = slurm_jobs(root) if dry_run else release_finished_slurm_jobs(root)
    unknown = [job for job in jobs if job["State"] == "unknown"]
    if unknown:
        raise RuntimeError(f"Cannot query Slurm for {describe_slurm_jobs(unknown)}. Run this command where squeue or sacct is available, or {SLURM_CANCEL_HINT}.")
    active = {job["Side"]: job for job in jobs}
    missing = []
    for project_dir in project_dirs(config):
        if project_dir.name in active:
            logger(f"{project_dir.name}: Slurm job {active[project_dir.name]['JobId']} is still active and is not submitted again")
        else:
            missing.append(project_dir)
    if not missing:
        raise RuntimeError(slurm_busy_message(jobs))
    recorded = [slurm_record_entry(job) for job in jobs]
    submitted = []
    plans = [(project, solver_inputs(project)[1]) for project in missing]
    for project_dir, steps in plans:
        side = project_dir.name
        worker_relative = SLURM_WORKERS / f"numcalc-{side.lower()}-{datetime.now():%Y%m%d-%H%M%S}-{uuid.uuid4().hex[:8]}.sh"
        worker = root / worker_relative
        command = [
            "sbatch",
            "--parsable",
            f"--job-name={project_dir.parent.parent.name}_{side}_NumCalc",
            f"--partition={config.numcalc.partition}",
            f"--qos={config.numcalc.qos}",
            f"--time={config.numcalc.time_limit}",
            f"--mem={config.numcalc.memory}",
            f"--array=1-{steps}%{config.numcalc.array_concurrency}",
            f"--output={root}/slurm-%x-%A_%a.out",
            str(worker),
            str(project_dir),
        ]
        logger(shlex.join(command))
        if dry_run:
            continue
        worker.parent.mkdir(parents=True, exist_ok=True)
        with open(worker, "x", encoding="utf-8", newline="\n") as stream:
            stream.write(slurm_worker_text(config))
        worker.chmod(0o555)
        try:
            result = subprocess.run(command, capture_output=True, text=True, timeout=300)
        except subprocess.TimeoutExpired:
            raise RuntimeError(slurm_submission_failure(side, "sbatch did not reply within 5 minutes and may have queued the job. Check squeue before submitting again", submitted)) from None
        except OSError as error:
            worker.unlink(missing_ok=True)
            raise RuntimeError(slurm_submission_failure(side, f"sbatch is unavailable ({error.strerror or error})", submitted)) from None
        if result.returncode != 0:
            worker.unlink(missing_ok=True)
            raise RuntimeError(slurm_submission_failure(side, f"sbatch failed: {result.stderr.strip() or result.returncode}", submitted))
        reply = result.stdout.strip().splitlines()
        job_id, _, cluster = (reply[-1] if reply else "").strip().partition(";")
        if not job_id.isdigit():
            raise RuntimeError(slurm_submission_failure(side, f"sbatch returned no job ID ({result.stdout.strip()!r}) and may have queued the job. Check squeue before submitting again", submitted))
        entry = {"Side": side, "JobId": job_id, "Cluster": cluster or None, "Project": project_dir.relative_to(root).as_posix(),
                 "Steps": steps, "SubmittedUtc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                 "Worker": worker_relative.as_posix(), "WorkerSha256": sha256(worker).upper()}
        try:
            write_json(root / SLURM_RECORD, {"Version": 1, "Jobs": [*recorded, entry]})
        except BaseException:
            slurm_command(entry, "scancel", job_id)
            raise
        recorded.append(entry)
        submitted.append(entry)
        logger(f"{side}: submitted Slurm job {job_id} for {steps} frequency steps")


def slurm_submission_failure(side: str, reason: str, submitted: list[dict]) -> str:
    message = f"The {side} ear was not submitted: {reason}."
    if submitted:
        message += f" {describe_slurm_jobs(submitted)} stays queued and recorded. Run the command again to submit only the missing ear, or {SLURM_CANCEL_HINT}."
    return message


def describe_slurm_jobs(jobs: Iterable[dict]) -> str:
    return ", ".join(f"{job['Side']} job {job['JobId']}" for job in jobs)


def slurm_record_entry(job: dict) -> dict:
    return {key: value for key, value in job.items() if key != "State"}


def slurm_command(job: dict, *command: str) -> subprocess.CompletedProcess | None:
    cluster = ["--clusters", job["Cluster"]] if job.get("Cluster") else []
    try:
        return subprocess.run([*command, *cluster], capture_output=True, text=True, timeout=60)
    except (OSError, subprocess.TimeoutExpired):
        return None


def slurm_job_state(job: dict) -> str:
    queue = slurm_command(job, "squeue", "--noheader", "--jobs", job["JobId"], "--format", "%i")
    if queue is not None:
        if queue.returncode == 0:
            listed = any(line.strip().split("_")[0] == job["JobId"] for line in queue.stdout.splitlines())
            return "active" if listed else "finished"
        if "invalid job id" in queue.stderr.lower():
            return "finished"
    accounting = slurm_command(job, "sacct", "--noheader", "--allocations", "--parsable2", "--jobs", job["JobId"], "--format", "State")
    if accounting is not None and accounting.returncode == 0:
        states = {line.split()[0].upper() for line in accounting.stdout.splitlines() if line.strip()}
        if states:
            return "active" if states & SLURM_ACTIVE_STATES else "finished"
    return "finished" if job.get("Cancelled") else "unknown"


def slurm_jobs(root: Path) -> list[dict]:
    path = root / SLURM_RECORD
    if not path.is_file():
        return []
    record = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(record, dict) or record.get("Version") != 1 or not isinstance(record.get("Jobs"), list) \
            or not all(isinstance(job, dict) and job.get("Side") in ("Left", "Right") and str(job.get("JobId", "")).isdigit() for job in record["Jobs"]):
        raise ValueError(f"Unsupported Slurm job record: {path}")
    return [dict(job, State=slurm_job_state(job)) for job in record["Jobs"]]


def release_finished_slurm_jobs(root: Path) -> list[dict]:
    jobs = slurm_jobs(root)
    remaining = [job for job in jobs if job["State"] != "finished"]
    if len(remaining) != len(jobs):
        write_json(root / SLURM_RECORD, {"Version": 1, "Jobs": [slurm_record_entry(job) for job in remaining]})
        for job in jobs:
            if job["State"] == "finished":
                remove_slurm_worker(root, job)
    return remaining


def remove_slurm_worker(root: Path, job: dict) -> None:
    relative = PurePosixPath(str(job.get("Worker", "")))
    if relative.parent != PurePosixPath(SLURM_WORKERS.as_posix()) or not relative.name.endswith(".sh"):
        return
    worker = root / relative
    if worker.is_symlink() or not worker.is_file() or sha256(worker).upper() != str(job.get("WorkerSha256", "")).upper():
        return
    worker.unlink()


def cancel_numcalc_slurm(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    from .Outputs import output_manifest_lock
    root = config.paths.output_dir
    if dry_run:
        for job in slurm_jobs(root):
            logger(f"{job['Side']}: Slurm job {job['JobId']} is {job['State']}")
        return
    with output_manifest_lock(root) as held:
        if not held:
            raise RuntimeError("Project outputs are busy")
        jobs = release_finished_slurm_jobs(root)
        if not jobs:
            logger("No active Slurm jobs for this project")
            return
        failures = []
        for job in jobs:
            result = slurm_command(job, "scancel", job["JobId"])
            if result is not None and (result.returncode == 0 or "invalid job id" in result.stderr.lower()):
                job["Cancelled"] = True
                logger(f"{job['Side']}: cancelled Slurm job {job['JobId']}")
            else:
                failures.append(job)
        write_json(root / SLURM_RECORD, {"Version": 1, "Jobs": [slurm_record_entry(job) for job in jobs]})
    if failures:
        raise RuntimeError(f"Could not cancel {describe_slurm_jobs(failures)}. Check scancel and squeue on the cluster.")


def slurm_busy_message(jobs: Iterable[dict]) -> str:
    return f"NumCalc is running on Slurm ({describe_slurm_jobs(jobs)}). Wait for the jobs to finish, or {SLURM_CANCEL_HINT}."


def require_no_slurm_jobs(root: Path) -> None:
    jobs = [job for job in slurm_jobs(root) if job["State"] != "finished"]
    if jobs:
        raise RuntimeError(slurm_busy_message(jobs))


def slurm_worker_text(config: PipelineConfig) -> str:
    adaptive_flag = " -adapt_fmmlength" if config.numcalc.adaptive_fmm_length else ""
    return "\n".join([
        "#!/usr/bin/env bash",
        "set -euo pipefail",
        "PROJECT_DIR=\"${1:?missing project dir}\"",
        "STEP=\"${SLURM_ARRAY_TASK_ID:?missing array step}\"",
        f"NUMCALC_EXE={shlex.quote(str(config.paths.numcalc_executable))}",
        "step_complete() {",
        "    local source_dir=\"$1\" name",
        "    for name in pBoundary pEvalGrid vBoundary vEvalGrid; do",
        "        [[ -f \"$source_dir/be.out/be.$STEP/$name\" && -s \"$source_dir/be.out/be.$STEP/$name\" ]] || return 1",
        "    done",
        "    [[ -f \"$source_dir/NC${STEP}-${STEP}_log.txt\" ]] && grep -qF -- '---------- NumCalc ended:' \"$source_dir/NC${STEP}-${STEP}_log.txt\"",
        "}",
        "shopt -s nullglob",
        "SOURCE_DIRS=(\"$PROJECT_DIR\"/NumCalc/source_*/)",
        "if (( ${#SOURCE_DIRS[@]} == 0 )); then echo \"No NumCalc source folders in $PROJECT_DIR\" >&2; exit 1; fi",
        "for SOURCE_DIR in \"${SOURCE_DIRS[@]}\"; do",
        "    SOURCE_DIR=\"${SOURCE_DIR%/}\"",
        "    if step_complete \"$SOURCE_DIR\"; then echo \"Step $STEP already complete in $SOURCE_DIR\"; continue; fi",
        "    (cd \"$SOURCE_DIR\" && \"$NUMCALC_EXE\"" + adaptive_flag + " -istart \"$STEP\" -iend \"$STEP\" > \"NC${STEP}-${STEP}_log.txt\" 2>&1)",
        "    if ! step_complete \"$SOURCE_DIR\"; then echo \"NumCalc produced incomplete output for step $STEP in $SOURCE_DIR\" >&2; exit 1; fi",
        "done",
        "",
    ])


def solver_sofa_files(projects: list[Path], pattern: str = "*.sofa"):
    if len(projects) not in (1, 2):
        raise ValueError("SOFA export requires one or two projects")
    by_project = [{source.name: source for source in (project / "Output2HRTF").glob(pattern) if source.is_file()}
                  for project in projects]
    if not by_project[0] or any(entries.keys() != by_project[0].keys() for entries in by_project[1:]):
        raise ValueError("The included ears must have matching, non-empty SOFA file sets.")
    for name in sorted(by_project[0]):
        combined = Path(name).stem + "_merged.sofa" if len(projects) == 2 else name
        yield combined, tuple(entries[name] for entries in by_project)


def collect_sofa_files(projects: list[Path], output_dir: Path) -> None:
    files = list(solver_sofa_files(projects, "HRTF_*.sofa"))
    if len(projects) == 2:
        from mesh2hrtf.Output2HRTF.merge_sofa_files import _merge_sofa_files
        from .Postprocessing.postprocessing import write_free_field_conventions
        import numpy as np
        import sofar
        for name, (left_path, right_path) in files:
            left, right = (sofar.read_sofa(str(path)) for path in (left_path, right_path))
            left_positions, right_positions = (np.asarray(sofa.SourcePosition) for sofa in (left, right))
            if (left.SourcePosition_Type != right.SourcePosition_Type
                    or left.SourcePosition_Units != right.SourcePosition_Units
                    or left_positions.shape != right_positions.shape
                    or not np.allclose(left_positions, right_positions, atol=1e-8, rtol=0)):
                raise ValueError(f"Left and right SOFA source positions or their order differ for {name}. Use the same evaluation grid for both ears.")
            target = output_dir / name
            _merge_sofa_files((str(left_path), str(right_path)), str(target))
            if not target.is_file():
                raise ValueError(f"SOFA merge did not produce {target}")
            write_free_field_conventions(target)
    else:
        for name, (source,) in files:
            shutil.copy2(source, output_dir / name)


SOLVER_HRTF_ARCHIVE = Path("Intermediates/Output2HRTF")
SOLVER_HRTF_STAGING = ".solver-hrtfs"


def run_postprocessing(config: PipelineConfig, dry_run: bool, logger: Logger) -> None:
    from .SofaIO import install_windows_paths
    install_windows_paths()
    emit_live_event("Converting simulation results to SOFA")
    logger(f"Running SOFA export into {config.postprocessing.output_sofa_dir}")
    if config.postprocessing.spatial_upsampling and not config.preprocessing.exports_hrirs:
        logger("Warning: Spatial upsampling was skipped because it requires HRIRs.")
    if dry_run:
        return
    output_dir = config.postprocessing.output_sofa_dir
    if config.postprocessing.spatial_upsampling and config.preprocessing.exports_hrirs:
        from .Postprocessing.spatial_upsampling import resolve_dependencies
        resolve_dependencies(config.postprocessing)
    simulation_grid = validate_preprocessing_inputs(config)
    root = config.paths.output_dir.resolve()
    destination = output_dir.resolve()
    protected = [root / name for name in ("Input", "Projects", "Intermediates", "Prepared", "Manual PPM", "MeshEdits", "Logs", ".pinna2hrtf")]
    protected += [p.resolve() for p in (config.paths.left_ear, config.paths.right_ear, config.scan_preparation.scan_path) if p is not None]
    if config.preprocessing.torso_mode == "acoustic":
        protected.append(evaluation_grid_path(config).resolve())
    protected += [Path(p).resolve() for p in json.loads(os.environ.get("PINNA2HRTF_PROTECTED_INPUTS", "[]")) if p]
    archive = root / SOLVER_HRTF_ARCHIVE
    if any(p == archive or archive.is_relative_to(p) or p.is_relative_to(archive) for p in protected
           if p != root / "Intermediates"):
        raise ValueError("The solver HRTF archive overlaps a protected input.")
    if destination == destination.parent or destination == root or destination in root.parents or any(p == destination or p in destination.parents or destination in p.parents for p in protected):
        raise ValueError("Choose a separate SOFA output subfolder without inputs or project work.")
    destination.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix=".pinna-export-", dir=destination.parent))
    published = False
    acoustic = config.preprocessing.torso_mode == "acoustic"
    retire_previous = acoustic or any(destination.glob("HRIR_*.sofa"))
    try:
        _export_postprocessing(config, staging, logger, simulation_grid)
        if simulation_grid is not None:
            validate_preprocessing_inputs(config)
        from .Outputs import output_manifest_lock
        with output_manifest_lock(root) as can_record:
            published_files = _publish_export(staging, destination, config.postprocessing.overwrite, root, retire_previous=retire_previous,
                                              solver_archive=archive)
            if can_record:
                _record_published_outputs(root, [path for path in published_files if path.is_relative_to(root)], logger)
            else:
                logger("The active stage records the published files at completion.")
        published = True
    finally:
        backups = staging / ".backups"
        if published or not backups.exists() or not any(p.is_file() for p in backups.rglob("*")):
            shutil.rmtree(staging, ignore_errors=True)
        else:
            logger(f"Recovery copies retained in {staging}")


def _manifest_key(mapping: dict, relative: str) -> str | None:
    if relative in mapping:
        return relative
    folded = relative.casefold()
    return next((key for key in mapping if key.casefold() == folded), None)


def _record_published_outputs(project_root: Path, files: list[Path], logger: Logger) -> None:
    from .Outputs import MANIFEST_RELATIVE, fingerprint, read_output_manifest
    document = read_output_manifest(project_root)
    for path in files:
        relative = path.relative_to(project_root).as_posix()
        info = path.stat()
        os.utime(path, ns=(info.st_atime_ns, info.st_mtime_ns - info.st_mtime_ns % 1_000_000_000))
        document["Files"][_manifest_key(document["Files"], relative) or relative] = fingerprint(path, "Postprocessing")
        parent = PurePosixPath(relative).parent
        while str(parent) != ".":
            if _manifest_key(document["Directories"], str(parent)) is None:
                document["Directories"][str(parent)] = "Postprocessing"
            parent = parent.parent
    write_json(project_root / MANIFEST_RELATIVE, document)
    logger(f"Recorded {len(files)} published files in {project_root / MANIFEST_RELATIVE}")


def _publish_export(staging, destination, overwrite, project_root=None, retire_previous=False, solver_archive=None) -> list[Path]:
    destination.mkdir(parents=True, exist_ok=True)
    backups = staging / ".backups"
    backups.mkdir()
    installed = []
    retired = []
    from .Outputs import classify, read_output_manifest
    from .Project import publish_copy
    external = project_root is not None and not destination.is_relative_to(project_root)
    ledger = project_root / ".pinna2hrtf/external-sofa-outputs.json" if external else None
    if ledger and ledger.resolve() != ledger:
        raise ValueError("Linked SOFA ownership file")
    external_files = json.loads(ledger.read_text(encoding="utf-8-sig")) if ledger and ledger.exists() else {}
    owned_files = read_output_manifest(project_root)["Files"] if project_root else {}
    archive_staging = staging / SOLVER_HRTF_STAGING

    def put_archive(source, target, replace):
        with tempfile.NamedTemporaryFile(prefix=".pinna-raw-", suffix=".tmp", dir=target.parent, delete=False) as handle:
            local = Path(handle.name)
        try:
            shutil.copy2(source, local)
            if replace:
                local.replace(target)
            else:
                publish_copy(local, target)
        finally:
            local.unlink(missing_ok=True)

    try:
        if retire_previous:
            planned = {path.relative_to(staging) for path in staging.rglob("*")
                       if path.is_file() and not path.is_relative_to(archive_staging)}
            candidates = set(destination.rglob("*.sofa"))
            for key, info in (external_files if external else owned_files).items():
                target = Path(key) if external else project_root / key
                if target.is_relative_to(destination) and target.is_file() and (external or info.get("Stage") == "Postprocessing"):
                    candidates.add(target)
            for target in sorted(candidates):
                relative = target.relative_to(destination)
                if relative in planned:
                    continue
                info = external_files.get(str(target)) if external else owned_files.get(_manifest_key(owned_files, target.relative_to(project_root).as_posix()) or "")
                expected = info if external else (info or {}).get("Sha256")
                if not overwrite or target.is_symlink() or any(p.is_symlink() for p in target.parents) or not expected or sha256(target).upper() != str(expected).upper():
                    raise FileExistsError(f"Preserving an unowned or changed export: {target}. Choose a separate SOFA output folder.")
                backup = backups / "retired" / relative
                backup.parent.mkdir(parents=True, exist_ok=True)
                target.replace(backup)
                retired.append((target, backup))
                external_files.pop(str(target), None)
        for source in list(staging.rglob("*")):
            if not source.is_file() or backups in source.parents:
                continue
            relative = source.relative_to(staging)
            archiving = solver_archive is not None and source.is_relative_to(archive_staging)
            target_external = external and not archiving
            if target_external and classify("HRTF/" + relative.as_posix()) != "Postprocessing":
                continue
            target = solver_archive / source.relative_to(archive_staging) if archiving else destination / relative
            if target.is_symlink() or any(p.is_symlink() for p in target.parents):
                raise ValueError("Linked export paths are not supported.")
            target.parent.mkdir(parents=True, exist_ok=True)
            backup = backups / relative
            if not overwrite:
                if archiving:
                    if target.is_file() and sha256(source) == sha256(target):
                        continue
                    put_archive(source, target, False)
                else:
                    publish_copy(source, target)
                installed.append((target, backup))
            elif target.exists():
                if target_external:
                    if sha256(target).upper() != external_files.get(str(target), "").upper():
                        raise ValueError(f"Keeping modified or untracked output: {target}")
                elif project_root is not None:
                    key = _manifest_key(owned_files, target.relative_to(project_root).as_posix())
                    owned = owned_files.get(key) if key is not None else None
                    if not isinstance(owned, dict) or sha256(target).lower() != str(owned.get("Sha256", "")).lower():
                        raise ValueError(f"Keeping modified or untracked output: {target}. Move it away, then export again.")
                backup.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(target, backup)
            if overwrite:
                installed.append((target, backup))
                if archiving:
                    put_archive(source, target, True)
                else:
                    source.replace(target)
            if target_external:
                external_files[str(target)] = sha256(target)
        if ledger:
            if not any(target.is_relative_to(destination) and target.suffix.lower() == ".sofa" for target, _ in installed):
                raise ValueError("SOFA export produced no SOFA files")
            ledger.parent.mkdir(parents=True, exist_ok=True)
            write_json(ledger, external_files)
    except BaseException:
        for target, backup in reversed(installed + retired):
            if backup.exists():
                if solver_archive is not None and target.is_relative_to(solver_archive):
                    put_archive(backup, target, True)
                else:
                    backup.replace(target)
            else:
                target.unlink(missing_ok=True)
        raise
    return [target for target, _ in installed]


def hrir_frequency_error(project: Path) -> str | None:
    import numpy as np

    with (project / "parameters.json").open(encoding="utf-8") as stream:
        parameters = json.load(stream)
    if not parameters.get("computeHRIRs", False):
        return
    frequencies = np.asarray(parameters["frequencies"], dtype=float).reshape(-1)
    if len(frequencies) < 2 or not np.all(np.isfinite(frequencies)) or frequencies[0] <= 0:
        return f"HRIR export needs at least two finite positive frequencies in {project}."
    spacing = np.diff(frequencies)
    if np.any(spacing <= 0) or not np.allclose(spacing, spacing[0], atol=0.1, rtol=0) or not np.isclose(frequencies[0], spacing[0], atol=0.1, rtol=0):
        return f"HRIR frequencies in {project} must begin at one frequency step and be evenly spaced."
    return None


def validate_hrir_frequencies(project: Path) -> None:
    if error := hrir_frequency_error(project):
        raise ValueError(error)


def simulation_parameter(projects: list[Path], key: str):
    values = [json.loads((project / "parameters.json").read_text(encoding="utf-8"))[key] for project in projects]
    if any(value != values[0] for value in values):
        raise ValueError(f"The left and right simulations use different {key} values.")
    return values[0]


def _export_postprocessing(config, output_dir, logger, simulation_grid):
    import mesh2hrtf as m2h
    from .SolverProjectFiles import snapshot_generated_outputs, claim_generated_outputs
    projects = project_dirs(config)
    snapshots = {project: snapshot_generated_outputs(project) for project in projects}
    for project in projects:
        emit_live_event(f"Converting {project.name} results")
        validate_hrir_frequencies(project)
        m2h.output2hrtf(str(project))
        if config.preprocessing.torso_mode == "geometric":
            from .AcousticTorso import mark_geometric_exports
            mark_geometric_exports(project / "Output2HRTF")
    for project in projects:
        claim_generated_outputs(project, snapshots[project])
    if len(projects) == 2:
        emit_live_event("Combining left and right transfer functions")
    raw = output_dir / SOLVER_HRTF_STAGING
    raw.mkdir()
    collect_sofa_files(projects, raw)

    from .Postprocessing.postprocessing import write_hrir_from_hrtf
    mode = config.preprocessing.torso_mode
    if mode == "acoustic":
        from .AcousticTorso import correct_export
        emit_live_event("Applying acoustic torso to the HRTFs and restoring the output grid")
    rate = config.postprocessing.sampling_rate if config.postprocessing.resample_hrirs else None
    speed_of_sound = simulation_parameter(projects, "speedOfSound")
    for source in sorted(raw.glob("HRTF_*.sofa")):
        if mode == "acoustic":
            hrtf, acoustic_dc = correct_export(config, source, output_dir, simulation_grid, logger)
        elif simulation_grid is not None:
            from .AcousticTorso import restored_hrtf_name
            from .AcousticTorso.grid_workflow import trim_to_original_grid
            hrtf = output_dir / restored_hrtf_name(config, source.name, simulation_grid)
            emit_live_event("Restoring the requested evaluation grid")
            trim_to_original_grid(source, simulation_grid).replace(hrtf)
            acoustic_dc = None
        else:
            hrtf = output_dir / source.name
            shutil.copy2(source, hrtf)
            acoustic_dc = None
        if config.preprocessing.exports_hrirs:
            write_hrir_from_hrtf(hrtf, speed_of_sound, rate, acoustic_dc, mode)
    if config.postprocessing.normalize:
        from .Postprocessing.postprocessing import normalize_sofa_files
        normalize_sofa_files(output_dir, config.postprocessing.level_offset_db)
    if config.postprocessing.spatial_upsampling and config.preprocessing.exports_hrirs:
        from .Postprocessing.spatial_upsampling import upsample_hrtf_files
        emit_live_event("Spatially upsampling HRTFs with LocaDyn")
        upsample_hrtf_files(output_dir, config.postprocessing, logger)
    from .HRTFViewer import remove_plot_images
    remove_plot_images(output_dir)


def numcalc_cli() -> None:
    defaults = NumCalcConfig()
    parser = argparse.ArgumentParser()
    parser.add_argument("--project-path", required=True)
    parser.add_argument("--numcalc-path", required=True)
    parser.add_argument("--automatic-instances", action=argparse.BooleanOptionalAction, default=defaults.automatic_instances)
    parser.add_argument("--max-instances", type=int, default=defaults.max_instances)
    parser.add_argument("--max-cpu-load", type=int, default=defaults.max_cpu_load)
    parser.add_argument("--max-ram-load-gb", type=float)
    parser.add_argument("--ram-safety-factor", type=float, default=defaults.ram_safety_factor)
    parser.add_argument("--starting-order", choices=["high", "low", "alternate"], default=defaults.starting_order)
    parser.add_argument("--wait-time", type=int, default=defaults.wait_time)
    parser.add_argument("--keep-computer-awake", action=argparse.BooleanOptionalAction, default=defaults.keep_computer_awake)
    parser.add_argument("--adaptive-fmm-length", action=argparse.BooleanOptionalAction, default=defaults.adaptive_fmm_length)
    args = parser.parse_args()
    from .NumCalc import run_local_numcalc
    run_local_numcalc(
        project_path=Path(args.project_path).expanduser().resolve(),
        numcalc_path=Path(args.numcalc_path),
        max_ram_load_gb=args.max_ram_load_gb,
        ram_safety_factor=args.ram_safety_factor,
        max_instances=args.max_instances,
        max_cpu_load=args.max_cpu_load,
        starting_order=args.starting_order,
        wait_time=args.wait_time,
        adaptive_fmm_length=args.adaptive_fmm_length,
        automatic_instances=args.automatic_instances,
        keep_computer_awake=args.keep_computer_awake,
    )


def sofa_cli() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--left-project")
    parser.add_argument("--right-project")
    parser.add_argument("--output-dir", required=True)
    args = parser.parse_args()
    from .SofaIO import install_windows_paths
    install_windows_paths()
    import mesh2hrtf as m2h
    from .Outputs import output_manifest_lock
    output_dir = Path(args.output_dir).expanduser().resolve()
    projects = [Path(project).expanduser().resolve() for project in (args.left_project, args.right_project) if project]
    if not projects:
        raise SystemExit("At least one project is required")
    if len(set(projects)) != len(projects):
        raise ValueError("Choose different simulation projects for the left and right ears.")
    output_dir.parent.mkdir(parents=True, exist_ok=True)
    with ExitStack() as locks:
        roots = {project.parent.parent if project.parent.name == "Projects" else project for project in projects}
        for root in sorted(roots):
            if not locks.enter_context(output_manifest_lock(root)):
                raise RuntimeError(f"Project outputs are busy: {root}")
            require_no_slurm_jobs(root)
        frequency_errors = [error for project in projects if (error := hrir_frequency_error(project))]
        for error in frequency_errors:
            log_default("Warning: " + error + " Only HRTFs will be exported.")
        with tempfile.TemporaryDirectory(prefix=".pinna-export-", dir=output_dir.parent) as temporary:
            staging = Path(temporary)
            results = []
            for index, project in enumerate(projects):
                staged_project = staging / str(index)
                staged_project.mkdir()
                if frequency_errors:
                    parameters = json.loads((project / "parameters.json").read_text(encoding="utf-8"))
                    parameters["computeHRIRs"] = False
                    write_json(staged_project / "parameters.json", parameters)
                else:
                    shutil.copy2(project / "parameters.json", staged_project / "parameters.json")
                for folder in ("ObjectMeshes", "EvaluationGrids", "NumCalc"):
                    shutil.copytree(project / folder, staged_project / folder, copy_function=link_solver_file)
                m2h.output2hrtf(str(staged_project))
                results.append(staged_project)
            export = staging / "export"
            export.mkdir()
            collect_sofa_files(results, export)
            if simulation_parameter(results, "computeHRIRs"):
                from .Postprocessing.postprocessing import write_hrir_from_hrtf
                speed_of_sound = simulation_parameter(results, "speedOfSound")
                for hrtf in sorted(export.glob("HRTF_*.sofa")):
                    write_hrir_from_hrtf(hrtf, speed_of_sound)
            _publish_export(export, output_dir, overwrite=False)


def link_solver_file(source, destination):
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def cli() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=str, help="Path to a pipeline YAML config file.")
    parser.add_argument("--stage", action="append", choices=["all", *STAGES], help="Workflow step to run. Repeat it to run several steps.")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--numcalc-mode", choices=["local", "slurm"], help="Run NumCalc in this mode for this run only. The saved setting does not change.")
    parser.add_argument("--write-template", type=str, help="Write a default config template and exit.")
    parser.add_argument("--cancel", action="store_true", help="Cancel this project's recorded Slurm NumCalc jobs instead of running a step.")
    args = parser.parse_args()
    args.stage = [STAGES.get(stage, stage) for stage in args.stage or []] or None
    if args.write_template:
        save_config(template_config(), args.write_template)
        print(f"Wrote {args.write_template}")
        return
    if not args.config:
        raise SystemExit("--config is required unless --write-template is used")
    from .MicrophonePlacement import ignore_stale_placements
    config = load_config(args.config)
    if args.cancel:
        if args.stage != ["numcalc"]:
            raise SystemExit("--cancel applies only to the calculation step")
        cancel_numcalc_slurm(config.resolved(), args.dry_run, log_default)
        return
    if args.numcalc_mode:
        config.numcalc.mode = args.numcalc_mode
    if not args.stage or {"all", "preprocessing"} & set(args.stage):
        ignore_stale_placements(config, log_default)
    run_from_config(config, stages=args.stage, dry_run=args.dry_run)
