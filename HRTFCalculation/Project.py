from __future__ import annotations

import copy
import hashlib
import importlib
import json
import os
import stat as stat_module
import tempfile
from pathlib import Path, PureWindowsPath
import shutil
import sys
import uuid
from concurrent.futures import ThreadPoolExecutor

import yaml

from . import __version__
from .Config import DEFAULT_EVALUATION_GRID, EVALUATION_GRID_FILES, RETIRED_SETTINGS, PipelineConfig, config_from_text, default_resource, evaluation_grid_missing, settings_text
from .FileIdentity import file_lock, replace_text, sha256, windows_mesh_identity, write_json
from .MicrophonePlacement import ignore_stale_placements, placements_path, read_placements, statuses, updated_placements


class SettingsRevisionConflict(Exception):
    pass


def _inside(path: Path, root: Path) -> bool:
    return path == root or root in path.parents


def relocate(value, roots, destination):
    if isinstance(value, dict):
        return {key: relocate(item, roots, destination) for key, item in value.items()}
    if isinstance(value, list):
        return [relocate(item, roots, destination) for item in value]
    if isinstance(value, str):
        for root in roots:
            prefix = str(root).replace("\\", "/").rstrip("/")
            spelling = value.replace("\\", "/")
            if prefix.startswith("/") and len(spelling) > 2 and spelling[1] == ":":
                spelling = spelling[2:]
            if spelling.casefold() == prefix.casefold() or spelling.casefold().startswith(prefix.casefold() + "/"):
                return str(destination) + spelling[len(prefix):].replace("/", os.sep)
    return value


def publish_copy(staging: Path, destination: Path):
    if os.name == "nt":
        staging.rename(destination)
        return
    import ctypes
    libc = ctypes.CDLL(None, use_errno=True)
    if sys.platform == "darwin":
        status = libc.renamex_np(os.fsencode(staging), os.fsencode(destination), 4)
    else:
        status = libc.renameat2(-100, os.fsencode(staging), -100, os.fsencode(destination), 1)
    if status:
        error = ctypes.get_errno()
        raise OSError(error, os.strerror(error), str(destination))


def duplicate(command: dict) -> dict:
    from .Outputs import output_manifest_lock
    source = Path(command["source"]).resolve() if command["source"] else None
    if source is None or not source.is_dir():
        if command.get("empty_project") and (source is None or not source.exists()):
            return _duplicate_locked(command, source=None)
        raise ValueError("The source project must exist.")
    with output_manifest_lock(source) as held:
        if not held:
            raise RuntimeError("The source project is busy in another app window.")
        return _duplicate_locked(command, source)


def _duplicate_locked(command: dict, source: Path | None) -> dict:
    from .Outputs import classify, stamp
    roots = tuple(dict.fromkeys((source, Path(command["source"]).absolute()))) if source else ()
    parent = Path(command["parent"]).resolve()
    name = command["name"].strip()
    if not name or name in {".", ".."} or any(c in name for c in '<>:"/\\|?*') or name.endswith((" ", ".")):
        raise ValueError("Enter a valid project name without path separators.")
    if name.split(".")[0].upper() in {"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(1, 10)), *(f"LPT{i}" for i in range(1, 10))}:
        raise ValueError("This project name is reserved by Windows.")
    destination = parent / name
    for root in command.get("project_roots", []):
        if root and _inside(destination, Path(root).resolve()):
            raise ValueError("Choose a destination outside existing project folders.")
    if source and (_inside(destination, source) or _inside(source, destination)):
        raise ValueError("Choose a destination outside the original project.")
    if destination.exists():
        raise FileExistsError("The destination already exists; choose another name.")
    parent.mkdir(parents=True, exist_ok=True)
    for directory, dirs, files in (os.walk(source, followlinks=False) if source else ()):
        for child in dirs + files:
            path = Path(directory) / child
            if path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & stat_module.FILE_ATTRIBUTE_REPARSE_POINT:
                raise ValueError("Linked project files cannot be duplicated automatically.")
    staging = parent / (".pinna-copy-" + uuid.uuid4().hex)
    try:
        uncopied = {"outputs.lock", "settings.lock", "slurm-jobs.json", "slurm"}
        def copied(relative):
            parts = relative.split("/")
            return not (len(parts) > 1 and parts[0] == ".pinna2hrtf" and parts[1] in uncopied)
        def snapshot():
            return {path.relative_to(source).as_posix(): (path.stat().st_size, path.stat().st_mtime_ns)
                    for path in source.rglob("*") if path.is_file() and copied(path.relative_to(source).as_posix())}
        before = snapshot() if source else {}
        if not source:
            staging.mkdir()
        else:
            shutil.copytree(source, staging, ignore=lambda folder, names: uncopied & set(names) if Path(folder) == source / ".pinna2hrtf" else set())
        if source and snapshot() != before:
            raise RuntimeError("The source changed during duplication; no copy was registered.")
        with ThreadPoolExecutor() as pool:
            unchanged = pool.map(lambda relative: sha256(source / relative) == sha256(staging / relative), before)
            for relative, same in zip(before, unchanged):
                if not same:
                    raise RuntimeError("The source changed during duplication: " + relative)
        external_ownership = staging / ".pinna2hrtf/external-sofa-outputs.json"
        if external_ownership.exists():
            external_ownership.unlink()
        settings_path = staging / "Project Settings.yaml"
        saved_roots = roots
        if settings_path.is_file():
            saved_root = (settings_mapping(settings_path.read_bytes()).get("paths") or {}).get("output_dir")
            if saved_root and Path(saved_root).is_absolute():
                saved_roots = (saved_root, *roots)
        for path in staging.rglob("*"):
            if path.suffix.lower() not in {".json", ".yaml", ".yml"} or not path.is_file():
                continue
            relative = path.relative_to(staging).as_posix()
            if relative not in {"Project Settings.yaml", ".pinna2hrtf/generated-output-manifest.json"} and not classify(relative):
                continue
            raw = settings_text(path.read_bytes())
            if path.suffix == ".json":
                try:
                    data = json.loads(raw)
                except json.JSONDecodeError:
                    continue
            else:
                data = yaml.safe_load(raw)
            original_data = data
            data = relocate(data, saved_roots, destination)
            if path.suffix != ".json" and isinstance(data, dict):
                if relative == "Project Settings.yaml":
                    settings = data.get("postprocessing") or {}
                    folder = settings.get("output_sofa_dir")
                    if folder and Path(folder).is_absolute() and not Path(folder).is_relative_to(destination):
                        settings["output_sofa_dir"] = None
                if not isinstance(data.get("preprocessing"), dict):
                    data["preprocessing"] = {}
                data["preprocessing"]["title"] = name
            if data == original_data:
                continue
            path.write_text(json.dumps(data, indent=2, allow_nan=False) if path.suffix == ".json" else yaml.safe_dump(data, sort_keys=False), encoding="utf-8")
        manifest = staging / ".pinna2hrtf/generated-output-manifest.json"
        if manifest.is_file():
            data = json.loads(manifest.read_text(encoding="utf-8-sig"))
            for relative, entry in data.get("Files", {}).items():
                duplicated = staging / relative
                if not _inside(duplicated.resolve(), staging):
                    raise ValueError("Invalid relative path in output manifest")
                original = source / relative
                if not duplicated.is_file() or not original.is_file():
                    continue
                if sha256(original).lower() != entry.get("Sha256", "").lower():
                    continue
                entry.update(stamp(duplicated.stat()), Sha256=sha256(duplicated))
            manifest.write_text(json.dumps(data, indent=2), encoding="utf-8")
        if reset_from := command.get("reset_from"):
            from .Outputs import execute as output_operation, sofa_folder
            config = relocate(command["config"], roots, staging)
            folder = sofa_folder(config)
            reset = {
                "action": "reset", "root": str(staging), "config": config, "resetting": True,
                "stage": reset_from, "output_folder": str(folder) if Path(folder).is_relative_to(staging) else "",
            }
            result = output_operation(reset)
            if result.get("conflicts"):
                for relative in result["conflicts"]:
                    (staging / relative).unlink()
                result = output_operation(reset)
            if result["errors"]:
                raise RuntimeError("Could not reset the project copy: " + "; ".join(result["messages"]))
        revision = settings_revision(staging / "Project Settings.yaml")
        if "mac_record" in command:
            record = relocate(command["mac_record"], roots, destination)
            record.update(id=str(uuid.uuid4()), name=name, saveLocation=str(destination), settingsRevision=revision)
            record.pop("stageOutcomes", None)
            if record.get("preservedConfigJSON"):
                record["preservedConfigJSON"] = json.dumps(relocate(json.loads(record["preservedConfigJSON"]), roots, destination))
            publish_copy(staging, destination)
            return {"project": record}
        if "project" not in command:
            publish_copy(staging, destination)
            return {"path": str(destination)}
        project = relocate(command["project"], roots, destination)
        project.update(Id=str(uuid.uuid4()), Name=name, SaveLocation=str(destination), SettingsRevision=revision)
        original_settings = command["project"]["Settings"]["Preprocessing"]
        settings = project["Settings"]["Preprocessing"]
        for key in ("SourcePositionInputLeft", "SourcePositionInputRight"):
            original = original_settings.get(key) or {}
            position = settings.get(key)
            mesh = original.get("MeshPath")
            identity = windows_mesh_identity(mesh) if mesh else ""
            if position and identity and original.get("MeshIdentity") == identity:
                target = Path(position["MeshPath"])
                local_mesh = staging / target.relative_to(destination) if target.is_relative_to(destination) else target
                suffix = windows_mesh_identity(local_mesh)
                if suffix:
                    position["MeshIdentity"] = ":".join([str(target.absolute()).lower(), *suffix.rsplit(":", 3)[1:]])
                    continue
            settings[key] = None
        preserved = project.get("PreservedConfigJSON")
        if preserved:
            project["PreservedConfigJSON"] = json.dumps(relocate(json.loads(preserved), roots, destination))
        publish_copy(staging, destination)
        return {"project": project}
    finally:
        if staging.exists():
            shutil.rmtree(staging)


EDITABLE_SETTINGS = {
    "scan_preparation": (
        "enabled", "scan_path", "original_scan_path", "rotation_degrees", "prepare_left",
        "prepare_right", "whole_head", "close_holes", "target_edge_mm", "left_margin_mm", "right_margin_mm", "side_min_mm",
        "side_max_mm", "reviewed_left", "reviewed_right",
    ),
    "paths": (
        "edited_left_ear", "edited_right_ear", "left_ear", "right_ear", "output_dir",
        "external_deps_dir", "mesh2hrtf_path", "numcalc_executable", "mesh_grading_executable", "evaluation_grid",
    ),
    "inference": (
        "enabled", "model_config_file", "model_checkpoint", "target_left_folder",
        "target_right_folder", "prediction_left_folder", "prediction_right_folder",
        "use_predictions_for_preprocessing",
    ),
    "ui": (
        "ear_model_method",
    ),
    "manual_ppm": (
        "enabled", "left_mesh", "right_mesh", "left_parameters", "right_parameters", "left_blend",
        "right_blend", "left_source", "right_source", "left_source_identity",
        "right_source_identity", "template_blend",
    ),
    "preprocessing": (
        "title", "ear_distance", "ear_lateral_offset_mm", "min_frequency", "max_frequency",
        "frequency_step_count", "frequency_vector_type", "compute_hrirs", "source_assignment_face_count", "source_position_input_left",
        "source_position_input_right", "mesh_min_edge_length", "mesh_max_edge_length",
        "mesh_max_error", "mesh_gamma", "mesh_gamma_opposite", "skip_mesh_grading", "head_radius_factor", "head_radius_mm",
        "head_width_factor", "head_height_factor", "head_taper_percent", "torso_mode", "torso_width_mm", "torso_depth_mm", "torso_height_mm",
        "ear_canal_closer_mode", "ear_cut_mode", "ear_cut_clearance_scale", "projected_cut_margin", "seam_smoothing_iterations", "seam_smoothing_factor",
    ),
    "acoustic_torso": (
        "gain", "max_angular_gap_deg",
        "delay_model", "model_source_distance_m", "apply_shadow", "normalize_reflection_mix",
    ),
    "numcalc": (
        "automatic_instances", "max_instances", "max_cpu_load", "keep_computer_awake", "adaptive_fmm_length",
    ),
    "postprocessing": (
        "overwrite", "output_sofa_dir", "normalize", "level_offset_db", "resample_hrirs",
        "sampling_rate", "spatial_upsampling", "spatial_subdivisions", "spatial_normalize",
    ),
}


def settings_revision(path: Path | None) -> str | None:
    try:
        return sha256(path) if path is not None else None
    except FileNotFoundError:
        return None


def settings_lock(path: Path, create: bool = True):
    metadata = path.parent / ".pinna2hrtf"
    if create:
        metadata.mkdir(parents=True, exist_ok=True)
    return file_lock(metadata / "settings.lock", optional=not create)


def settings_mapping(raw: bytes) -> dict:
    mapping = yaml.safe_load(settings_text(raw))
    return mapping if isinstance(mapping, dict) else {}


def save_settings(command: dict, path: Path) -> dict:
    if command.get("stage"):
        from .SettingsRules import check
        found = check(command["config"], command["stage"])
        if found:
            raise ValueError(found[0]["message"])
    path.parent.mkdir(parents=True, exist_ok=True)
    with settings_lock(path):
        try:
            previous = path.read_bytes()
        except FileNotFoundError:
            previous = None
        if "revision" in command:
            expected = command["revision"]
            if previous is None and expected is not None:
                raise SettingsRevisionConflict(f"{path.name} was removed after it was loaded. Reload the project settings, then try again.")
            if previous is not None and expected is None:
                raise SettingsRevisionConflict(f"{path.name} was created by another save. Reload the project settings, then try again.")
            if previous is not None and hashlib.sha256(previous).hexdigest() != expected:
                raise SettingsRevisionConflict(f"{path.name} changed after it was loaded. Reload the project settings, then try again.")
        edited = command["config"]
        merging = "preserved" in command or "revision" in command or command.get("merge") is True
        saved = settings_mapping(previous) if previous is not None else None
        current = merge_settings(edited, command.get("preserved"), saved) if merging else edited
        record_creation_version(current, edited, saved, created=previous is None)
        config = PipelineConfig.model_validate(current)
        serialized = yaml.safe_dump(current if command.get("preserve_fields") else config.model_dump(mode="json"), sort_keys=False)
        placements_file, placements = None, None
        if merging:
            resolved = config.resolved(path.resolve().parent)
            placements_file = placements_path(resolved.paths.output_dir)
            placements = updated_placements(resolved, edited.get("preprocessing") or {}, read_placements(resolved.paths.output_dir))
        publish_settings(path, serialized, previous is not None, placements_file, placements)
        return {"path": str(path), "revision": settings_revision(path)}


def creation_version(mapping: dict | None) -> str | None:
    project = mapping.get("project") if isinstance(mapping, dict) else None
    version = project.get("created_with_version") if isinstance(project, dict) else None
    return version if isinstance(version, str) and version else None


def record_creation_version(current: dict, edited: dict, saved: dict | None, created: bool) -> None:
    version = creation_version(saved) or creation_version(current) or creation_version(edited) or (__version__ if created else None)
    if version is None:
        return
    if not isinstance(current.get("project"), dict):
        current["project"] = {}
    current["project"]["created_with_version"] = version


def publish_settings(path: Path, serialized: str, existed: bool, placements_file: Path | None, placements: dict | None) -> None:
    if placements is None:
        replace_text(path, serialized)
        return
    backup = path.with_name(f".{path.name}.{uuid.uuid4().hex}.bak") if existed else None
    if backup is not None:
        shutil.copy2(path, backup)
    try:
        replace_text(path, serialized)
        try:
            placements_file.parent.mkdir(parents=True, exist_ok=True)
            write_json(placements_file, placements)
        except BaseException:
            if backup is not None:
                os.replace(backup, path)
            else:
                path.unlink(missing_ok=True)
            raise
    finally:
        if backup is not None:
            backup.unlink(missing_ok=True)


def merge_settings(edited: dict, preserved: dict | None, saved: dict | None) -> dict:
    merged = copy.deepcopy(preserved if preserved is not None else saved or {})
    previous = saved if saved is not None else preserved or {}
    for section, keys in EDITABLE_SETTINGS.items():
        changes = edited.get(section) or {}
        if not isinstance(merged.get(section), dict):
            merged[section] = dict(changes)
        values = merged[section]
        earlier = previous.get(section) if isinstance(previous.get(section), dict) else {}
        for key in keys:
            if key in changes:
                values[key] = changes[key]
            elif key in earlier:
                values[key] = earlier[key]
            else:
                values.pop(key, None)
        if not values:
            merged.pop(section)
    return merged


def copy_input(source: Path, folder: Path) -> Path:
    folder.mkdir(parents=True, exist_ok=True)
    digest = sha256(source)
    target = folder / source.name
    if target.exists() and sha256(target) != digest:
        target = folder / f"{source.stem}-{digest[:12]}{source.suffix}"
    if target.exists():
        if sha256(target) != digest:
            raise FileExistsError(f"An input copy already exists with different contents: {target}")
        return target
    with tempfile.NamedTemporaryFile(dir=folder, delete=False) as stream:
        staged = Path(stream.name)
    try:
        shutil.copy2(source, staged)
        if sha256(staged) != digest or sha256(source) != digest:
            raise ValueError("The input changed while it was being copied")
        try:
            publish_copy(staged, target)
        except FileExistsError:
            if sha256(target) != digest:
                raise
    finally:
        staged.unlink(missing_ok=True)
    return target


DEFAULTS_FILE_FORMAT = "Pinna2HRTF.ProjectDefaults"
DEFAULTS_FILE_VERSION = 2
PROJECT_DEFAULT_KEYS = ("project_directory", "input_handling", "evaluation_grid", "minimum_frequency", "maximum_frequency",
                        "frequency_steps", "max_instances", "max_cpu_load", "workflow")


def validated_project_defaults(values) -> dict:
    if not isinstance(values, dict) or set(values) != set(PROJECT_DEFAULT_KEYS):
        raise ValueError("Choose a supported Pinna2HRTF project defaults file.")
    if values["input_handling"] not in ("copy", "reference"):
        raise ValueError("Input handling must be copy or reference.")
    directory, grid = values["project_directory"], values["evaluation_grid"]
    if not isinstance(directory, str) or not isinstance(grid, str):
        raise ValueError("The project location and evaluation grid must be text.")
    if directory and not Path(directory).expanduser().is_absolute():
        raise ValueError("The default project location must be an absolute folder.")
    if any(type(values[key]) is not int for key in PROJECT_DEFAULT_KEYS[3:8]):
        raise ValueError("Frequencies, steps, instances and CPU load must be whole numbers.")
    if grid:
        validate_grid({"path": grid})
    settings = new_project_workflow(values)
    workflow = values.get("workflow", {})
    if isinstance(workflow.get("acoustic_torso"), dict):
        workflow["acoustic_torso"] = settings["acoustic_torso"]
    return {key: values[key] for key in PROJECT_DEFAULT_KEYS}


def save_project_defaults(command: dict) -> dict:
    path = Path(command["path"]).expanduser()
    document = {"format": DEFAULTS_FILE_FORMAT, "version": DEFAULTS_FILE_VERSION, "defaults": validated_project_defaults(command["defaults"])}
    path.parent.mkdir(parents=True, exist_ok=True)
    replace_text(path, json.dumps(document, indent=2, allow_nan=False) + "\n")
    return {"path": str(path)}


def read_project_defaults(command: dict) -> dict:
    path = Path(command["path"]).expanduser()
    if path.stat().st_size > 1024 * 1024:
        raise ValueError("This file is too large to be a project defaults file.")
    try:
        document = json.loads(path.read_text(encoding="utf-8-sig"))
    except json.JSONDecodeError as error:
        raise ValueError("Choose a supported Pinna2HRTF project defaults file.") from error
    if not isinstance(document, dict) or document.get("format") != DEFAULTS_FILE_FORMAT or document.get("version") != DEFAULTS_FILE_VERSION:
        raise ValueError("Choose a supported Pinna2HRTF project defaults file.")
    return {"defaults": validated_project_defaults(document.get("defaults"))}


def default_settings() -> dict:
    mapping = PipelineConfig().model_dump(mode="json")
    return {section: {key: mapping[section][key] for key in keys if key in mapping[section]} for section, keys in EDITABLE_SETTINGS.items()}


def new_project_workflow(values: dict) -> dict:
    groups = {
        "scan_preparation": ("prepare_left", "prepare_right", "target_edge_mm", "left_margin_mm", "right_margin_mm", "side_min_mm", "side_max_mm"),
        "preprocessing": ("source_assignment_face_count", "mesh_min_edge_length", "mesh_max_edge_length", "mesh_max_error", "mesh_gamma", "mesh_gamma_opposite", "skip_mesh_grading",
                          "head_width_factor", "head_height_factor", "head_taper_percent", "torso_mode", "torso_width_mm", "torso_depth_mm", "torso_height_mm",
                          "ear_canal_closer_mode", "ear_cut_mode", "ear_cut_clearance_scale", "projected_cut_margin", "seam_smoothing_iterations", "seam_smoothing_factor"),
        "numcalc": ("automatic_instances", "keep_computer_awake", "adaptive_fmm_length"),
        "postprocessing": ("normalize", "level_offset_db", "resample_hrirs", "sampling_rate", "spatial_upsampling", "spatial_subdivisions", "spatial_normalize"),
    }
    workflow = values.get("workflow", {})
    allowed = {key for keys in groups.values() for key in keys} | {"full_head_scan", "ear_model_method", "inference_model", "acoustic_torso"}
    if isinstance(workflow, dict):
        workflow.pop("head_radius_factor", None)
        for key in RETIRED_SETTINGS["scan_preparation"]:
            workflow.pop(key, None)
    if not isinstance(workflow, dict) or workflow.keys() - allowed:
        raise ValueError("Unsupported new-project workflow defaults.")
    settings = {section: {key: workflow[key] for key in keys if key in workflow} for section, keys in groups.items()}
    from .Config import AcousticTorsoConfig
    settings["acoustic_torso"] = AcousticTorsoConfig.model_validate(workflow.get("acoustic_torso", {})).model_dump(mode="json")
    settings["scan_preparation"]["enabled"] = workflow.get("full_head_scan", False)
    method = workflow.get("ear_model_method", "none")
    settings["ui"] = {"ear_model_method": method}
    settings["manual_ppm"] = {"enabled": method == "manual"}
    model = workflow.get("inference_model", "Local 3 Views")
    available = {path.stem for path in default_resource("Local 3 Views.yaml").parent.glob("*.yaml")}
    if model not in available:
        raise ValueError("Choose a bundled Mesh2PPM model.")
    settings["inference"] = {"model_config_file": str(default_resource(model + ".yaml")), "model_checkpoint": str(default_resource(model + ".pth")),
                             "enabled": method == "mesh2ppm", "use_predictions_for_preprocessing": method == "mesh2ppm"}
    settings["preprocessing"].update(min_frequency=values["minimum_frequency"], max_frequency=values["maximum_frequency"], frequency_step_count=values["frequency_steps"])
    settings["numcalc"].update(max_instances=values["max_instances"], max_cpu_load=values["max_cpu_load"])
    settings["paths"] = {"evaluation_grid": values.get("evaluation_grid") or DEFAULT_EVALUATION_GRID}
    from .SettingsRules import check
    checked = default_settings()
    for section, entries in settings.items():
        checked[section].update(entries)
    checked["scan_preparation"]["enabled"] = True
    for issue in check(checked, app_frequencies=True):
        if issue["id"] not in {"scan.path", "ear_model.method"}:
            raise ValueError("New-project defaults: " + issue["message"])
    config = PipelineConfig.model_validate(settings)
    return config.model_dump(mode="json", exclude_unset=True)


def validate_grid(command: dict) -> dict:
    grid = Path(command["path"]).expanduser().resolve()
    if not all((grid / name).is_file() for name in EVALUATION_GRID_FILES):
        raise ValueError("Choose a folder with Nodes.txt and Elements.txt.")
    return {"path": str(grid)}


def new_defaults(command: dict) -> dict:
    values = command["defaults"]
    fields = ("minimum_frequency", "maximum_frequency", "frequency_steps", "max_instances", "max_cpu_load")
    if any(type(values[field]) is not int for field in fields):
        raise ValueError("New-project defaults must be whole numbers.")
    minimum, maximum, steps, instances, cpu = (values[field] for field in fields)
    grid = values.get("evaluation_grid", "")
    if grid:
        validate_grid({"path": grid})
    save_location = Path(command["parent"]).expanduser().resolve() / ("Project " + str(command["index"]) + "-" + str(uuid.uuid4()))
    settings = new_project_workflow(values)
    config = default_settings()
    for section, entries in settings.items():
        config[section].update({key: value for key, value in entries.items() if key in config[section]})
    config["paths"].update(output_dir=str(save_location), evaluation_grid=grid or DEFAULT_EVALUATION_GRID)
    config["preprocessing"].update(title="Project " + str(command["index"]), min_frequency=minimum, max_frequency=maximum, frequency_step_count=steps)
    config["project"] = {"created_with_version": __version__}
    config["numcalc"].update(max_instances=instances, max_cpu_load=cpu)
    return {"save_location": str(save_location), "config": config,
            "preprocessing": {"min_frequency": minimum, "max_frequency": maximum, "frequency_step_count": steps, "evaluation_grid": grid},
            "numcalc": {"max_instances": instances, "max_cpu_load": cpu}, "settings": settings}


def prepare_folder(command: dict) -> dict:
    path = Path(command["path"])
    if not path.is_absolute() or path == path.parent:
        raise ValueError("Choose an absolute project folder below the filesystem root")
    try:
        path.mkdir(parents=True)
        return {"created": True}
    except FileExistsError:
        if not path.is_dir():
            raise
    return {"created": False}


def read(command: dict) -> dict:
    path = Path(command["path"])
    with settings_lock(path, create=False):
        raw = path.read_bytes()
        mapping = yaml.safe_load(settings_text(raw))
        if not isinstance(mapping, dict):
            raise ValueError("Project settings must contain a mapping")
        try:
            config = PipelineConfig.model_validate(mapping).resolved(path.resolve().parent)
            placements = read_placements(config.paths.output_dir)
        except ValueError:
            config = None
    return {"config": mapping, "revision": hashlib.sha256(raw).hexdigest(),
            "microphone_placements": statuses(config, placements) if config is not None else {}}


def recorded_evaluation_grid(root: Path) -> dict | None:
    from .RunConfig import PREPROCESSING_INPUT_RECEIPT
    try:
        ears = json.loads((root / PREPROCESSING_INPUT_RECEIPT).read_text(encoding="utf-8"))["ears"]
        grids = [{name: ear["grid"][name] for name in EVALUATION_GRID_FILES} for ear in ears.values()]
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return None
    return grids[0] if grids and all(grid == grids[0] for grid in grids) else None


def recover_evaluation_grid(config: PipelineConfig) -> Path | None:
    root = config.paths.output_dir
    recorded = recorded_evaluation_grid(root)
    if recorded is None:
        return None
    destination = root / "Input" / "EvaluationGrids" / PureWindowsPath(config.paths.evaluation_grid).name
    try:
        if any((destination / name).exists() and sha256(destination / name) != digest for name, digest in recorded.items()):
            return None
        for pattern in ("Input/EvaluationGrids/*", "Projects/*/EvaluationGrids/*", "Intermediates/AcousticTorsoGrids/*/requested"):
            for grid in sorted(root.glob(pattern)):
                if all((grid / name).is_file() and sha256(grid / name) == digest for name, digest in recorded.items()):
                    for name in recorded:
                        copy_input(grid / name, destination)
                    return destination
    except (OSError, ValueError):
        return None
    return None


def load(command: dict) -> dict:
    path = Path(command["path"]).expanduser().resolve()
    with settings_lock(path, create=False):
        raw = path.read_bytes()
        config = config_from_text(settings_text(raw), path.parent)
    saved = settings_mapping(raw)
    as_saved = command.get("as_saved")
    folder = command.get("folder")
    if folder:
        old_root = saved.get("paths", {}).get("output_dir", "")
        new_root = Path(folder).absolute() if as_saved else Path(folder).resolve()
        relocated = relocate(config.model_dump(mode="json"), (old_root,) if old_root else (), new_root)
        relocated["paths"]["output_dir"] = str(new_root)
        config = PipelineConfig.model_validate(relocated)
    notices = []
    if folder and evaluation_grid_missing(config):
        recovered = recover_evaluation_grid(config)
        if recovered:
            notices.append(f"Evaluation grid not found: {config.paths.evaluation_grid}. The project now uses its own copy: {recovered}")
            config.paths.evaluation_grid = str(recovered)
    ignore_stale_placements(config, notices.append)
    mapping = config.model_dump(mode="json")
    if as_saved:
        mapping = {section: {key: None if value is None else mapping[section][key] for key, value in values.items() if key in mapping[section]}
                   for section, values in saved.items() if isinstance(values, dict) and section in mapping}
    if folder:
        mapping.setdefault("paths", {})["output_dir"] = str(new_root)
    if as_saved and isinstance(mapping.get("inference"), dict):
        mapping["inference"].update(bundled_models(mapping["inference"]))
    return {"config": mapping, "warnings": notices, "revision": hashlib.sha256(raw).hexdigest()}


MODEL_KEYS = ("model_config_file", "model_checkpoint")


def bundled_model(value: str) -> str:
    name = Path(value).name
    stem = name.removesuffix(".coreml.json") if name.endswith(".coreml.json") else Path(name).stem
    bundled = default_resource(stem + ".pth" if name.endswith((".coreml.json", ".pth")) else name)
    replace = not Path(value).exists() or "HRTFCalculation/Inference/resources/" in value.replace("\\", "/")
    return str(bundled) if replace and bundled.is_file() else value


def bundled_models(models: dict) -> dict:
    return {key: bundled_model(models[key]) for key in MODEL_KEYS if models.get(key)}


def check_settings(command: dict) -> dict:
    from .SettingsRules import check, field_messages, issues
    if "form_values" in command:
        values = command["form_values"]
        return {"issues": issues(values, command.get("stage")), "fields": field_messages(values)}
    return {"issues": check(command["config"], command.get("stage"))}


def delegated(module: str, function: str):
    return lambda command: getattr(importlib.import_module(module, __package__), function)(command)


ACTIONS = {
    "duplicate": duplicate,
    "defaults": lambda command: {"config": default_settings()},
    "rules": lambda command: importlib.import_module(".SettingsRules", __package__).rules(),
    "check": check_settings,
    "setting-reset": delegated(".SettingsRules", "setting_reset"),
    "geometry-state": delegated(".Geometry", "geometry_state"),
    "head-preview": delegated(".Geometry", "head_preview"),
    "acoustic-torso-status": delegated(".AcousticTorso", "grid_status"),
    "save-defaults": save_project_defaults,
    "read-defaults": read_project_defaults,
    "new-defaults": new_defaults,
    "validate-grid": validate_grid,
    "load": load,
    "models": lambda command: {"models": [bundled_models(models) for models in command["models"]]},
    "save": lambda command: save_settings(command, Path(command["path"])),
    "read": read,
    "copy-input": lambda command: {"path": str(copy_input(Path(command["source"]), Path(command["folder"])))},
    "publish-editor": delegated(".EditorPublication", "publish"),
    "status": delegated(".ProjectStatus", "status"),
    "verify-outputs": delegated(".ProjectStatus", "verify_outputs"),
    "prepare-folder": prepare_folder,
    "recycle-plan": delegated(".ProjectTrash", "execute"),
    "recycle": delegated(".ProjectTrash", "execute"),
    "update-check": delegated(".Updates", "check"),
}


def execute(command: dict) -> dict:
    action = ACTIONS.get(command["action"])
    if action is None:
        raise ValueError("Unknown desktop operation: " + command["action"])
    return action(command)
