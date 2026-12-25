import argparse
from ..FileIdentity import sha256, write_json
from ..SolverProjectFiles import EXPORT_RECORD, project_files, write_export_record
import hashlib
import json
import os
import sys
import trimesh
import tempfile
import subprocess
import shutil
from datetime import datetime
from pathlib import Path

from .src.create_head import head
from .src.ear_canal_closer import ear_canal_closer, estimate_ear_canal_position
from .src.cut_eararea import cut_eararea, cut_eararea_projected_footprint
from HRTFCalculation.Config import BUNDLED_EVALUATION_GRID_PATH, DEFAULT_EVALUATION_GRID, PreprocessingConfig
from HRTFCalculation.Geometry import resolve_geometry, needs_distance_warning
from HRTFCalculation.LiveEvents import emit_live_event
from HRTFCalculation.MicrophonePlacement import is_stale, read_placements, stale_message


def _is_generated_project(path, protected_paths):
    """True if path looks like a Mesh2HRTF project written by this step and holds no user input."""
    path = Path(path).resolve()
    if any(path == protected or path in protected.parents for protected in protected_paths):
        return False
    return path.is_dir() and (path / "parameters.json").is_file()


def _manifest_owned_unchanged(path, protected_paths):
    """True if every file in a Projects/<side> remnant is an unchanged manifest-owned preprocessing output."""
    path = Path(path).resolve()
    if any(path == protected or path in protected.parents for protected in protected_paths):
        return False
    if path.is_symlink() or not path.is_dir() or path.parent.name != "Projects":
        return False
    from ..Outputs import read_output_manifest
    root = path.parent.parent
    try:
        owned = read_output_manifest(root)["Files"]
    except (OSError, ValueError):
        return False
    prefix = path.relative_to(root).as_posix()
    files, other = project_files(path)
    if other or not files:
        return False
    for name in files:
        entry = owned.get(f"{prefix}/{name}")
        if entry is None or entry.get("Stage") != "Preprocessing" or sha256(path / name).upper() != str(entry.get("Sha256", "")).upper():
            return False
    return True


def _backup_fingerprint(backup):
    """Identity of a backup's contents: every file's path, size and modification time."""
    digest = hashlib.sha256()
    files, other = project_files(backup)
    for name in sorted(files + other):
        info = (Path(backup) / name).lstat()
        digest.update(f"{name}\0{info.st_size}\0{info.st_mtime_ns}\0{info.st_mode}\n".encode())
    return digest.hexdigest()


PREVIOUS_RECORD = ".pinna2hrtf-previous.json"


def _read_previous_record(folder):
    """Fingerprints of the <name>.previous intermediate copies as Pinna2HRTF made them."""
    try:
        record = json.loads((Path(folder) / PREVIOUS_RECORD).read_text(encoding="utf-8"))
        return {str(name): str(digest) for name, digest in record["files"].items()}
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return {}


def previous_backup_path(destination):
    return Path(f"{destination}.previous")


def _folder_size(root):
    total = 0
    for dirpath, _, filenames in os.walk(root):
        for name in filenames:
            try:
                total += (Path(dirpath) / name).lstat().st_size
            except OSError:
                pass
    return total


def _format_size(size):
    for unit in ("B", "KB", "MB", "GB"):
        if size < 1024 or unit == "GB":
            return f"{size:.0f} {unit}" if unit == "B" else f"{size:.1f} {unit}"
        size /= 1024


def inspect_previous_backup(backup, protected_paths=()):
    """Whether an older export backup holds only unchanged generated files and may be deleted.

    Returns (deletable, reason). Unknown files, changed or missing recorded files,
    links, a missing record, or an input mesh inside the folder all keep it.
    """
    backup = Path(backup)
    if backup.is_symlink() or not backup.is_dir():
        return False, "it is not a regular folder"
    resolved = backup.resolve()
    if any(resolved == path or resolved in path.parents for path in protected_paths):
        return False, "it contains an input mesh"
    try:
        recorded = json.loads((backup / EXPORT_RECORD).read_text(encoding="utf-8"))["files"]
    except (OSError, ValueError, KeyError, TypeError):
        return False, "it has no Pinna2HRTF export record"
    files, other = project_files(backup)
    if other:
        return False, f"it contains links or special files ({other[0]})"
    present = set(files) - {EXPORT_RECORD}
    for name, digest in recorded.items():
        if name not in present:
            return False, f"a generated file was removed ({name})"
        if sha256(backup / name) != digest:
            return False, f"a generated file was changed ({name})"
    unknown = sorted(present - set(recorded))
    if unknown:
        return False, f"it contains files Pinna2HRTF did not generate ({unknown[0]})"
    return True, "only unchanged generated files"


def _kept_backup_path(destination):
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    candidate = Path(f"{destination}.previous-{stamp}")
    counter = 1
    while candidate.exists() or candidate.is_symlink():
        counter += 1
        candidate = Path(f"{destination}.previous-{stamp}-{counter}")
    return candidate


def _regenerable_project(destination, protected_paths):
    return (destination.exists() and not destination.is_symlink()
            and (inspect_previous_backup(destination, protected_paths)[0] or _manifest_owned_unchanged(destination, protected_paths)))


def plan_export_backups(destinations, protected_paths, logger=print, discard_replaced=False):
    """Describe what publishing will do with existing backups, before any work starts.

    Returns the backups that will be deleted as (path, size, fingerprint); the caller
    must confirm those and pass {str(path): fingerprint} to _publish_export_projects.
    """
    replace = []
    for destination in destinations.values():
        if not destination.exists() or discard_replaced and _regenerable_project(destination, protected_paths):
            continue
        backup = previous_backup_path(destination)
        if not (backup.exists() or backup.is_symlink()):
            logger(f"The current project {destination} will be kept as {backup}.")
            continue
        deletable, reason = inspect_previous_backup(backup, protected_paths)
        if deletable:
            replace.append((backup, _folder_size(backup), _backup_fingerprint(backup)))
        else:
            logger(f"Warning: the older backup {backup} will be kept because {reason}. "
                   f"It will be moved to {destination}.previous-<date> so the current project can become the new backup.")
    return replace


def _publish_export_projects(staged, destinations, protected_paths, logger=print, approved_backups=None, discard_replaced=False):
    """Swap freshly generated projects into place, keeping one previous export per ear.

    With discard_replaced, a replaced project that holds only unchanged generated
    files is deleted after the swap, and an older .previous holding only such files
    is deleted too. Otherwise each replaced project becomes <destination>.previous,
    and an older .previous is deleted only if the user confirmed exactly that folder
    (same fingerprint as in approved_backups) and it still holds just unchanged
    generated files; anything kept is moved to <destination>.previous-<date>. If any move fails, every move is undone,
    so both ears stay on the same export.
    """
    for destination in destinations.values():
        if destination.exists() and not _is_generated_project(destination, protected_paths) and not _manifest_owned_unchanged(destination, protected_paths):
            raise FileExistsError(f"Cannot replace {destination}. It is not a Mesh2HRTF project generated by Pinna2HRTF, or it contains input files.")
    approved_backups = approved_backups or {}
    disposable = {side for side, destination in destinations.items() if discard_replaced and _regenerable_project(destination, protected_paths)}
    moves = []
    retired = {}
    discarded = []

    def move(source, target):
        source.rename(target)
        moves.append((source, target))

    try:
        for side, destination in destinations.items():
            source = staged.get(side)
            if side in disposable:
                holder = Path(tempfile.mkdtemp(prefix=f".{destination.name}-replaced-", dir=destination.parent))
                discarded.append(holder)
                move(destination, holder / destination.name)
            elif destination.exists():
                backup = previous_backup_path(destination)
                if backup.exists() or backup.is_symlink():
                    holder = Path(tempfile.mkdtemp(prefix=f".{backup.name}-retiring-", dir=backup.parent))
                    retired[side] = holder / backup.name
                    move(backup, retired[side])
                move(destination, backup)
            if source is not None:
                move(source, destination)
    except BaseException:
        for source, target in reversed(moves):
            target.rename(source)
        for holder in [*(retiring.parent for retiring in retired.values()), *discarded]:
            try:
                holder.rmdir()
            except OSError:
                pass
        raise
    for side, retiring in retired.items():
        destination = destinations[side]
        approved = approved_backups.get(str(previous_backup_path(destination)))
        if discard_replaced:
            deletable, reason = inspect_previous_backup(retiring, protected_paths)
        elif approved is None:
            deletable, reason = False, "it was not among the backups you confirmed for deletion"
        elif _backup_fingerprint(retiring) != approved:
            deletable, reason = False, "it changed after you confirmed its deletion"
        else:
            deletable, reason = inspect_previous_backup(retiring, protected_paths)
        if deletable:
            shutil.rmtree(retiring.parent)
            logger(f"Deleted the older backup of {destination}; {previous_backup_path(destination)} now holds the previous export.")
        else:
            kept = _kept_backup_path(destination)
            retiring.rename(kept)
            retiring.parent.rmdir()
            logger(f"Warning: kept the older backup at {kept} because {reason}.")
    for holder in discarded:
        shutil.rmtree(holder)


def check_whole_head(heads, settings, paths, output_dir):
    from ..SettingsRules import missing_microphone
    placements = read_placements(output_dir) if output_dir is not None else {}
    for side, head in heads.items():
        if head is None:
            continue
        if not head.is_watertight:
            raise ValueError("The head mesh must be one closed surface.")
        placed = getattr(settings, f"source_position_input_{side}")
        if is_stale(placements, side, placed, paths[side]):
            placed = None
        position = getattr(settings, f"source_position_{side}") or placed
        if position is None:
            raise ValueError(missing_microphone(side))
        if (position[1] > 0) != (side == "left"):
            raise ValueError(f"The {side} microphone is on the wrong side of the head. The left ear must be on +Y.")
        distance_mm = trimesh.proximity.closest_point(head, [position])[1][0]
        if distance_mm > MAXIMUM_MICROPHONE_DISTANCE_MM:
            raise ValueError(f"The {side} microphone is {distance_mm:.1f} mm away from the head surface. Place it on the head.")


MAXIMUM_MICROPHONE_DISTANCE_MM = 5.0


def _run_mesh_gradings(commands, environment):
    """Grade the ears at the same time and print the output of one after the other."""
    running = []
    try:
        for command in commands:
            output = tempfile.TemporaryFile() if running else None
            running.append((subprocess.Popen(command, env=environment, stdout=output, stderr=subprocess.STDOUT if output else None), output))
        for process, output in running:
            process.wait()
            if output:
                output.seek(0)
                print(output.read().decode(errors="replace"), end="", flush=True)
            if process.returncode:
                raise subprocess.CalledProcessError(process.returncode, process.args)
    finally:
        for process, output in running:
            if process.poll() is None:
                process.kill()
                process.wait()
            if output:
                output.close()


def run_preprocessing_pipeline(left_path, right_path, mesh_grading_executable, mesh2hrtf_path, evaluation_grid, preprocessing=None, output_dir=None, export_path=None, logger=print, confirm_replace_previous=None, allow_previous_backups=True, whole_head=False, input_paths=None):
    settings = preprocessing or PreprocessingConfig()
    if evaluation_grid == DEFAULT_EVALUATION_GRID:
        evaluation_grid = BUNDLED_EVALUATION_GRID_PATH
    if output_dir is None and export_path is None:
        raise ValueError("output_dir or export_path is required")
    left_path = Path(left_path) if left_path else None
    right_path = Path(right_path) if right_path else None
    if left_path is None and right_path is None:
        raise ValueError("At least one ear mesh is required")
    ears = {side: trimesh.load(path, force="mesh") if path is not None else None for side, path in (("left", left_path), ("right", right_path))}
    if whole_head:
        check_whole_head(ears, settings, {"left": left_path, "right": right_path}, output_dir)
    geometry = {"translations": {}} if whole_head else resolve_geometry(ears, settings)
    if not whole_head and needs_distance_warning(geometry["ear_distance"]):
        logger(f"Warning: ear distance from head center is {geometry['ear_distance']:.3f} mm (50 mm or less). Check ear placement and head size.")
    protected = [Path(path).resolve() for path in (input_paths or (left_path, right_path)) if path is not None]
    if output_dir is not None:
        output_dir = Path(output_dir)
        left_project = output_dir / "Projects" / "Left"
        right_project = output_dir / "Projects" / "Right"
        intermediates = output_dir / "Intermediates"
    else:
        export_path = Path(export_path)
        left_project = Path(f"{export_path}-Left")
        right_project = Path(f"{export_path}-Right")
        intermediates = Path(f"{export_path}-Intermediates")
        for project in (left_project, right_project):
            if project.exists() and not _is_generated_project(project, protected):
                raise FileExistsError(f"Cannot replace {project}. It is not a Mesh2HRTF project generated by Pinna2HRTF, or it contains input files.")
    destinations = {"left": left_project, "right": right_project}
    owned_outputs = {}
    if output_dir is not None:
        from ..Outputs import read_output_manifest
        try:
            owned_outputs = read_output_manifest(Path(output_dir))["Files"]
        except (OSError, ValueError):
            owned_outputs = {}
    if not allow_previous_backups:
        for destination in destinations.values():
            if destination.exists() or destination.is_symlink():
                deletable, _ = inspect_previous_backup(destination, protected)
                if not deletable:
                    raise FileExistsError(f"Reset Simulation setup outputs before replacing {destination}. Unowned or modified files must be moved out of the way.")
    to_replace = plan_export_backups(destinations, protected, logger, discard_replaced=output_dir is not None) if allow_previous_backups else []
    if output_dir is None and to_replace:
        listing = "\n".join(f"  {path} ({_format_size(size)})" for path, size, _ in to_replace)
        question = ("Only one previous export is kept per ear. These older backups hold only unchanged "
                    f"generated files and will be deleted after the new export succeeds:\n{listing}")
        if confirm_replace_previous is None:
            raise FileExistsError(question + "\nCopy anything you need, then rerun with --replace-previous-backup.")
        if not confirm_replace_previous(question):
            raise RuntimeError("Cancelled: the older export backups were left unchanged.")
    approved_backups = {str(path): fingerprint for path, _, fingerprint in to_replace}

    from .src.head_stitcher import head_stitcher
    from .src.material_assign_and_mesh2input import main as mesh2input_main

    def is_input(path):
        resolved = path.resolve()
        return any(resolved == selected or resolved in selected.parents for selected in protected)

    def owned_unchanged(path):
        if output_dir is None or path.is_symlink() or not path.is_file():
            return False
        try:
            relative = path.resolve().relative_to(Path(output_dir).resolve()).as_posix()
        except ValueError:
            return False
        entry = owned_outputs.get(relative)
        return entry is not None and entry.get("Stage") == "Preprocessing" and str(entry.get("Sha256", "")).upper() == sha256(path).upper()

    def archive(path, keep_one=False):
        if not path.exists():
            return
        if is_input(path) or (not allow_previous_backups and not owned_unchanged(path)):
            raise FileExistsError(f"Cannot overwrite {path}. Reset Simulation setup outputs and move any retained files out of the way.")
        if owned_unchanged(path):
            path.unlink()
            return
        previous = Path(f"{path}.previous")
        if keep_one and not path.is_symlink() and path.is_file() and not ((previous.exists() or previous.is_symlink()) and is_input(previous)):
            target = previous
            record = _read_previous_record(path.parent)
            if target.exists() or target.is_symlink():
                expected = record.get(target.name)
                unchanged = (expected is not None and not target.is_symlink() and target.is_file()
                             and sha256(target) == expected)
                if not unchanged:
                    kept = _kept_backup_path(path)
                    target.rename(kept)
                    logger(f"Kept an older or edited copy at {kept}")
            digest = sha256(path)
            path.replace(target)
            record[target.name] = digest
            write_json(path.parent / PREVIOUS_RECORD, {"version": 1, "files": record})
        else:
            target = _kept_backup_path(path)
            path.rename(target)
        logger(f"Kept previous output at {target}")
    side_dirs = {"left": intermediates / "Left", "right": intermediates / "Right"}
    if settings.write_intermediates:
        work_dir = intermediates
        work_dir.mkdir(parents=True, exist_ok=True)
        generated_names = ["input_ear.stl", "source_landmark.json", "closed_ear.stl", "cut_head.stl", "stitched_head.stl", "graded_head.ply", "dummy_head.stl"]
        for side, path in (("left", left_path), ("right", right_path)):
            side_dir = side_dirs[side]
            if side_dir.exists():
                for name in generated_names:
                    generated_path = side_dir / name
                    if generated_path.exists():
                        archive(generated_path, keep_one=True)
            if path is not None:
                side_dir.mkdir(parents=True, exist_ok=True)
            elif side_dir.exists():
                try:
                    side_dir.rmdir()
                except OSError:
                    pass
        archive(work_dir / "dummy_head.stl", keep_one=True)
        cleanup = None
    else:
        cleanup = tempfile.TemporaryDirectory()
        work_dir = Path(cleanup.name)
        side_dirs = {"left": work_dir / "Left", "right": work_dir / "Right"}
        for side, path in (("left", left_path), ("right", right_path)):
            if path is not None:
                side_dirs[side].mkdir(parents=True, exist_ok=True)
    export_staging = None
    try:
        emit_live_event("Loading the head mesh" if whole_head else "Loading selected ear meshes")
        logger("Loading the head mesh" if whole_head else "Loading input ear meshes")
        translations = {side: geometry["translations"].get(side, (0., 0., 0.)) for side in ears}
        for side, ear in ears.items():
            if ear is not None:
                ear.apply_translation(translations[side])
        if not whole_head:
            logger(f"Ear distance from head center (mm): left={geometry['ear_distance_left']}, right={geometry['ear_distance_right']}")
        for side, ear in ears.items():
            if ear is not None and not whole_head:
                ear.export(side_dirs[side] / "input_ear.stl")
        closed = {side: side_dirs[side] / "closed_ear.stl" for side, ear in ears.items() if ear is not None}
        landmark_paths = {side: side_dirs[side] / "source_landmark.json" for side, ear in ears.items() if ear is not None}
        dummy_head = work_dir / "dummy_head.stl"
        cut = {side: side_dirs[side] / "cut_head.stl" for side, ear in ears.items() if ear is not None}
        stitched = {side: side_dirs[side] / "stitched_head.stl" for side, ear in ears.items() if ear is not None}
        graded = {side: side_dirs[side] / "graded_head.ply" for side, ear in ears.items() if ear is not None}
        landmarks = {}
        placements = read_placements(output_dir) if output_dir is not None else {}
        for side, ear in ears.items():
            if ear is None:
                continue
            source_position = settings.source_position_left if side == "left" else settings.source_position_right
            source_position_input = settings.source_position_input_left if side == "left" else settings.source_position_input_right
            if is_stale(placements, side, source_position_input, left_path if side == "left" else right_path):
                logger(stale_message(side))
                source_position_input = None
            if source_position is None and source_position_input is not None:
                source_position = tuple(coordinate + translation for coordinate, translation in zip(source_position_input, translations[side]))
            landmarks[side] = {"position": list(source_position), "method": "configured", "confidence": 1.0} if source_position is not None else estimate_ear_canal_position(ear, side=side)
            method = "using the saved position" if landmarks[side]["method"] == "configured" else "estimating the source position"
            emit_live_event(f"{side.title()} ear · {method}")
            with open(landmark_paths[side], "w") as f:
                json.dump(landmarks[side], f, indent=2)
            logger(f"{side.title()} source landmark: {landmarks[side]['method']} at {[round(v, 3) for v in landmarks[side]['position']]}, confidence {landmarks[side]['confidence']:.2f}")
        if whole_head:
            for side, ear in ears.items():
                if ear is not None:
                    ear.export(stitched[side])
        else:
            logger("Closing ear canals")
            for side, ear in ears.items():
                if ear is not None:
                    emit_live_event(f"{side.title()} ear · Closing the ear canal")
                    ear_canal_closer(ear, mode=settings.ear_canal_closer_mode).export(closed[side])
            emit_live_event("Building the dummy head")
            logger("Creating dummy head mesh")
            head(
                geometry["head_ear_distances"],
                dummy_head,
                radius_mm=geometry["head_radius_mm"],
                width_factor=settings.head_width_factor,
                height_factor=settings.head_height_factor,
                taper_percent=settings.head_taper_percent,
                torso_mode="geometric" if settings.torso_mode == "geometric" else "off",
                torso_width_mm=settings.torso_width_mm,
                torso_depth_mm=settings.torso_depth_mm,
                torso_height_mm=settings.torso_height_mm,
            )
            emit_live_event("Cutting ear areas from the head mesh")
            logger("Cutting ear areas from dummy head")
            dummy_head_mesh = trimesh.load(dummy_head, process=False, force="mesh")
            closed_meshes = {
                side: trimesh.load(closed[side], process=False, force="mesh")
                for side, ear in ears.items()
                if ear is not None
            }
            for side, ear in ears.items():
                if ear is None:
                    continue
                head_mesh = dummy_head_mesh.copy()
                ear_mesh = closed_meshes[side]
                if settings.ear_cut_mode == "projected_footprint":
                    result = cut_eararea_projected_footprint(head_mesh, ear_mesh, projected_cut_margin=settings.projected_cut_margin, side=side)
                else:
                    result = cut_eararea(head_mesh, ear_mesh, ear_cut_clearance_scale=settings.ear_cut_clearance_scale, side=side, mode=settings.ear_cut_mode)
                result.export(cut[side])
            for side, ear in ears.items():
                if ear is None:
                    continue
                emit_live_event(f"{side.title()} ear · Joining ear to head")
                logger(f"Stitching {side} ear to head")
                head_stitcher(head_path=str(cut[side]), ear_path=str(closed[side]), export_path=str(stitched[side]), seam_smoothing_iterations=settings.seam_smoothing_iterations, seam_smoothing_factor=settings.seam_smoothing_factor)
        grading_commands = []
        for side, ear in ears.items():
            if ear is None:
                continue
            if settings.skip_mesh_grading:
                stitched_mesh = trimesh.load(stitched[side], force="mesh")
                stitched_mesh.export(graded[side])
                warning = (f"Mesh grading is off: the {side} simulation mesh keeps all {len(stitched_mesh.faces):,} faces. "
                           "Ungraded meshes can have ten or more times as many faces as graded ones, which makes NumCalc much slower and needs much more memory.")
                emit_live_event(warning, level="warning")
                logger("Warning: " + warning)
                continue
            emit_live_event(f"{side.title()} mesh · Grading (this may take several minutes)")
            logger(f"Grading {side} head mesh; this can take several minutes")
            gamma_l = settings.mesh_gamma if side == "left" else settings.mesh_gamma_opposite
            gamma_r = settings.mesh_gamma_opposite if side == "left" else settings.mesh_gamma
            grading_commands.append([str(mesh_grading_executable), '-x', str(settings.mesh_min_edge_length), '-y', str(settings.mesh_max_edge_length), '-e', str(settings.mesh_max_error), '-v', '-g', str(gamma_l), '-h', str(gamma_r), '-s', side, '-i', str(stitched[side]), '-o', str(graded[side])])
        if grading_commands:
            grading_env = os.environ.copy()
            grading_env["DYLD_LIBRARY_PATH"] = os.pathsep.join(filter(None, [str(Path(mesh_grading_executable).parent), grading_env.get("DYLD_LIBRARY_PATH")]))
            _run_mesh_gradings(grading_commands, grading_env)
        export_destinations = {"left": left_project, "right": right_project}
        left_project.parent.mkdir(parents=True, exist_ok=True)
        for stale in left_project.parent.glob(f".{left_project.name}-staging-*"):
            if stale.is_dir() and not stale.is_symlink():
                shutil.rmtree(stale, ignore_errors=True)
        export_staging = Path(tempfile.mkdtemp(prefix=f".{left_project.name}-staging-", dir=left_project.parent))
        left_project = export_staging / "Left"
        right_project = export_staging / "Right"
        projects = {"left": left_project, "right": right_project}
        source_types = {"left": settings.source_type_left, "right": settings.source_type_right}
        for side, ear in ears.items():
            if ear is None:
                continue
            emit_live_event(f"{side.title()} ear · Creating Mesh2HRTF project")
            logger(f"Creating {side} Mesh2HRTF project")
            mesh2input_main(
                head=str(graded[side]), title=settings.title, source_type=source_types[side], filepath=str(projects[side]), mesh2hrtf_path=str(mesh2hrtf_path), evaluationGrids=str(evaluation_grid), method=settings.method, pictures=settings.pictures, reference=settings.reference, computeHRIRs=settings.exports_hrirs, unit=settings.unit, speedOfSound=settings.speed_of_sound, densityOfMedium=settings.air_density, materialSearchPaths=settings.material_search_paths, min_frequency=settings.min_frequency, max_frequency=settings.max_frequency, frequency_vector_type=settings.frequency_vector_type, frequency_step_count=settings.frequency_step_count, tolerance=settings.source_assignment_tolerance, source_position=landmarks[side]["position"], source_assignment_mode=settings.source_assignment_mode, source_face_count=settings.source_assignment_face_count,
            )
            from ..RunConfig import validate_hrir_frequencies
            validate_hrir_frequencies(projects[side])
            if os.name == "nt":
                from .src.solver_paths import normalize_solver_grid_paths
                normalize_solver_grid_paths(projects[side])
            if landmarks[side]["method"] == "configured":
                parameters_path = projects[side] / "parameters.json"
                with parameters_path.open("r", encoding="utf-8") as file:
                    parameters = json.load(file)
                unit_factor = {"m": 1.0, "dm": 0.1, "cm": 0.01, "mm": 0.001}[settings.unit]
                parameters["sourceCenter"] = [coordinate * unit_factor for coordinate in landmarks[side]["position"]]
                with parameters_path.open("w", encoding="utf-8") as file:
                    json.dump(parameters, file, indent=4)
                logger(f"Set {side} receiver position exactly to {parameters['sourceCenter']} m")
        for side, ear in ears.items():
            if ear is not None:
                write_export_record(projects[side])
        _publish_export_projects({side: projects[side] for side, ear in ears.items() if ear is not None}, export_destinations, protected, logger, approved_backups,
                                 discard_replaced=output_dir is not None)
        projects = export_destinations
        emit_live_event("Mesh2HRTF projects are ready")
        logger(f"Simulation setup completed: {', '.join(str(projects[side]) for side, ear in ears.items() if ear is not None)}")
    finally:
        if cleanup is not None:
            cleanup.cleanup()
        if export_staging is not None:
            shutil.rmtree(export_staging, ignore_errors=True)


def preprocess():
    defaults = PreprocessingConfig()
    parser = argparse.ArgumentParser(description="Build Mesh2HRTF project folders from ear meshes.")
    parser.add_argument('--left-path', type=str, help='Path to left ear mesh.')
    parser.add_argument('--right-path', type=str, help='Path to right ear mesh.')
    parser.add_argument('--head-path', type=str, help='Path to a whole head mesh that is simulated as it is. Use it instead of the ear paths, with a microphone position for each ear to simulate.')
    parser.add_argument('--left-microphone', type=float, nargs=3, metavar=('X', 'Y', 'Z'), help='Left microphone position in mm, in the coordinates of the mesh.')
    parser.add_argument('--right-microphone', type=float, nargs=3, metavar=('X', 'Y', 'Z'), help='Right microphone position in mm, in the coordinates of the mesh.')
    parser.add_argument('--close-holes', action=argparse.BooleanOptionalAction, default=True, help='Close every hole in the whole head mesh. Without it, a mesh with holes is refused.')
    parser.add_argument('--export-path', type=str, required=True,  help='Path to exported Mesh2HRTF Project.')
    parser.add_argument('--mesh-grading-executable', type=str, help='Path to the mesh_grading executable. Required unless --skip-mesh-grading is given.')
    parser.add_argument('--skip-mesh-grading', action='store_true', help='Use the stitched head mesh without grading. Ungraded meshes make NumCalc much slower and need much more memory.')
    parser.add_argument('--Mesh2HRTF-path', type=str, required=True, help='Path to the mesh2hrtf directory.')
    parser.add_argument('--Mesh2HRTF-Evaluation-Grid', type=str, default=DEFAULT_EVALUATION_GRID, help='Name or path of the evaluation grid.')
    parser.add_argument('--ear-cut-clearance-scale', type=float, default=defaults.ear_cut_clearance_scale)
    parser.add_argument('--ear-cut-mode', choices=['ellipse', 'projected_footprint', 'exact'], default=defaults.ear_cut_mode)
    parser.add_argument('--ear-canal-closer-mode', choices=['legacy', 'interpolated'], default=defaults.ear_canal_closer_mode)
    parser.add_argument('--ear-distance', type=float, help='Average ear distance from the head centre in mm. The left/right difference is kept.')
    parser.add_argument('--head-radius', type=float, help='Head radius in mm. Omit to use 1.01 times the ear distance.')
    parser.add_argument('--head-width-factor', type=float, default=defaults.head_width_factor,
                        help='Scales the head radius in the front-to-back direction. Default: 1.39.')
    parser.add_argument('--head-height-factor', type=float, default=defaults.head_height_factor,
                        help='Scales the head radius in the vertical direction. Default: 1.5.')
    parser.add_argument('--ear-lateral-offset', type=float, default=defaults.ear_lateral_offset_mm, help="Resulting lateral ear offset in mm, positive toward the person's left (+Y). Omit to measure from both ear meshes. 0 centres the ears.")
    parser.add_argument('--min-frequency', type=int, default=defaults.min_frequency, help='Minimum in Hz. A positive minimum exports HRTFs only.')
    parser.add_argument('--max-frequency', type=int, default=defaults.max_frequency)
    parser.add_argument('--frequency-step-count', type=int, default=defaults.frequency_step_count, help='Requested frequency points, including 0 Hz when selected. For one positive frequency, use equal min and max.')
    parser.add_argument('--source-face-count', type=int, default=defaults.source_assignment_face_count)
    parser.add_argument('--replace-previous-backup', action='store_true',
                        help='Allow deleting an older export backup that holds only unchanged generated files. Without it, the command asks first.')
    args = parser.parse_args()
    if args.head_path and (args.left_path or args.right_path):
        parser.error('Use either --head-path or the ear paths.')
    if args.head_path and not (args.left_microphone or args.right_microphone):
        parser.error('--head-path needs --left-microphone, --right-microphone or both.')
    if not args.head_path and not args.left_path and not args.right_path:
        parser.error('Set --head-path or at least one ear mesh path.')
    if not args.mesh_grading_executable and not args.skip_mesh_grading:
        parser.error('--mesh-grading-executable is required unless --skip-mesh-grading is given.')
    settings = PreprocessingConfig(
        ear_cut_clearance_scale=args.ear_cut_clearance_scale,
        ear_cut_mode=args.ear_cut_mode,
        ear_canal_closer_mode=args.ear_canal_closer_mode,
        ear_distance=args.ear_distance,
        head_radius_mm=args.head_radius,
        head_width_factor=args.head_width_factor,
        head_height_factor=args.head_height_factor,
        ear_lateral_offset_mm=args.ear_lateral_offset,
        min_frequency=args.min_frequency,
        max_frequency=args.max_frequency,
        frequency_step_count=args.frequency_step_count,
        source_assignment_face_count=args.source_face_count,
        skip_mesh_grading=args.skip_mesh_grading,
        source_position_input_left=args.left_microphone,
        source_position_input_right=args.right_microphone,
    )
    if settings.hrir_frequency_warning:
        print("Warning: " + settings.hrir_frequency_warning)
    with tempfile.TemporaryDirectory(prefix="pinna-head-") as temporary:
        left_path, right_path = args.left_path, args.right_path
        if args.head_path:
            from HRTFCalculation.Geometry import load_mesh
            from HRTFCalculation.ScanPreparation import close_head
            closed_head = Path(temporary) / "head.stl"
            close_head(load_mesh(args.head_path), args.close_holes)[0].export(closed_head)
            left_path = closed_head if args.left_microphone else None
            right_path = closed_head if args.right_microphone else None
        run_from_arguments(args, settings, left_path, right_path)


def run_from_arguments(args, settings, left_path, right_path):
    run_preprocessing_pipeline(
        left_path=left_path,
        right_path=right_path,
        whole_head=args.head_path is not None,
        input_paths=[args.head_path] if args.head_path else None,
        export_path=args.export_path,
        mesh_grading_executable=args.mesh_grading_executable,
        mesh2hrtf_path=args.Mesh2HRTF_path,
        evaluation_grid=args.Mesh2HRTF_Evaluation_Grid,
        preprocessing=settings,
        confirm_replace_previous=_cli_confirmation(args.replace_previous_backup),
    )


def _cli_confirmation(preapproved):
    if preapproved:
        return lambda question: True
    if not sys.stdin.isatty():
        return None

    def ask(question):
        print(question)
        return input("Delete these older backups? [y/N] ").strip().lower() in {"y", "yes"}
    return ask
