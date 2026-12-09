import json
import os
import re
import sys
import uuid
from contextlib import contextmanager
from pathlib import Path

from .Config import DEFAULT_EVALUATION_GRID, evaluation_grid_path, settings_text
from .FileIdentity import DOTNET_EPOCH_TICKS, file_lock, sha256, write_json
from .RunConfig import SLURM_RECORD, release_finished_slurm_jobs, slurm_busy_message


MANIFEST_RELATIVE = Path(".pinna2hrtf") / "generated-output-manifest.json"
EDITOR_FOLDERS = {"meshedits", "manual ppm"}
PROJECT_WORK_FOLDERS = {".pinna2hrtf", "input", "prepared", "meshedits", "manual ppm", "projects", "intermediates", "logs"}
STAGES = ("Scan-Preparation", "Inference", "Preprocessing", "Numcalc", "Postprocessing")
FILES = (
    ("Preprocessing", re.compile(r"^Intermediates/AcousticTorsoGrids/[0-9a-f]{64}/((requested/)?(Nodes|Elements)\.txt|torso_grid_manifest\.json|pinna_torso_grid\.json)$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^Intermediates/Output2HRTF/HRTF_[^/]+\.sofa$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^HRTF/Upsampled/HRIR_[^/]+/(hrtf_Nd=[0-5](_dense)?\.sofa|upsampling_report\.(txt|mat)|upsampling\.json)$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^HRTF/\.pinna2hrtf-upsampling-[a-z0-9_]{8}/(plan\.json|Upsampled/HRIR_[^/]+/(hrtf_Nd=[0-5](_dense)?\.sofa|upsampling_report\.(txt|mat)|upsampling\.json))$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Manual PPM/((Left|Right)\.(stl|json|blend[0-9]*)|PPM\.blend[0-9]*|Templates/[0-9a-f-]{36}-PPM\.blend[0-9]*)$", re.IGNORECASE)),
    ("Scan-Preparation", re.compile(r"^MeshEdits/((Individual)?(Left|Right)\.(stl|json)|AlignedScan\.(ply|json))$", re.IGNORECASE)),
    ("Inference", re.compile(r"^Prepared/inference\.json$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Prepared/preprocessing\.json$", re.IGNORECASE)),
    ("Scan-Preparation", re.compile(r"^Prepared/(Left\.stl|Right\.stl|mesh_preparation\.json)$", re.IGNORECASE)),
    ("Inference", re.compile(r"^Intermediates/Results Inference\.csv$", re.IGNORECASE)),
    ("Inference", re.compile(r"^Intermediates/(Left|Right)/(ICP_[^/]+\.stl|Prediction_[^/]+\.stl|Prediction_Parameters_[^/]+\.csv)$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Intermediates/(Left|Right)/(input_ear\.stl|source_landmark\.json|closed_ear\.stl|cut_head\.stl|stitched_head\.stl|graded_head\.ply|dummy_head\.stl)$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Intermediates/dummy_head\.stl$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Projects/(Left|Right)/(parameters\.json|3d Model\.blend[0-9]*|NumCalc/source_[0-9]+/NC\.inp|(ObjectMeshes|EvaluationGrids)/[^/]+/(Nodes|Elements)\.txt)$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^\.pinna2hrtf-preprocessing-inputs-v1\.json$", re.IGNORECASE)),
    ("Numcalc", re.compile(r"^Projects/(Left|Right)/NumCalc/source_[0-9]+/(NC[0-9]+-[0-9]+_log\.txt|NC([0-9]+-[0-9]+|from[0-9]+|until[0-9]+)?\.out|Memory\.txt|be\.out/be\.[0-9]+/(pBoundary|pEvalGrid|vBoundary|vEvalGrid))$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^(HRTF|Projects/(Left|Right)/Output2HRTF)/(HRIR|HRTF)_[^/]+\.(sofa|png|jpg|jpeg|pdf)$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^Projects/(Left|Right)/Output2HRTF/(report_source_[0-9]+\.csv|report_issues\.(txt|csv))$", re.IGNORECASE)),
    ("Inference", re.compile(r"^\.pinna2hrtf-inference-receipt\.json$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^\.pinna2hrtf-postprocessing-receipt\.json$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Projects/(Left|Right)/\.pinna2hrtf-export\.json$", re.IGNORECASE)),
)

DIRECTORIES = (
    ("Postprocessing", re.compile(r"^Intermediates/Output2HRTF$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Intermediates/AcousticTorsoGrids(/[0-9a-f]{64}(/requested)?)?$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Manual PPM(/Templates)?$", re.IGNORECASE)),
    ("Scan-Preparation", re.compile(r"^MeshEdits$", re.IGNORECASE)),
    ("Scan-Preparation", re.compile(r"^Prepared$", re.IGNORECASE)),
    ("Inference", re.compile(r"^Intermediates$", re.IGNORECASE)),
    ("Numcalc", re.compile(r"^Projects/(Left|Right)/NumCalc/source_[0-9]+/be\.out(/be\.[0-9]+)?$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Intermediates/(Left|Right)$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Projects$", re.IGNORECASE)),
    ("Preprocessing", re.compile(r"^Projects/(Left|Right)(/(ObjectMeshes|EvaluationGrids|NumCalc)(/.*)?)?$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^HRTF(/.*)?$", re.IGNORECASE)),
    ("Postprocessing", re.compile(r"^Projects/(Left|Right)/Output2HRTF(/.*)?$", re.IGNORECASE)),
)


def protected_inputs(config, resetting=False):
    def value(section, key):
        return (config.get(section) or {}).get(key) or ""
    scan_path, original = value("scan_preparation", "scan_path"), value("scan_preparation", "original_scan_path")
    grid = value("paths", "evaluation_grid")
    paths = [value("paths", "left_ear"), value("paths", "right_ear"), original, "" if grid in ("Default", DEFAULT_EVALUATION_GRID) else grid]
    aligned = Path(value("paths", "output_dir")) / "MeshEdits" / "AlignedScan.ply"
    if not (resetting and original and scan_path and os.path.normpath(scan_path) == os.path.normpath(aligned) and original != scan_path):
        paths.append(scan_path)
    if not resetting:
        paths += [value("scan_preparation", "reviewed_left"), value("scan_preparation", "reviewed_right"),
                  value("paths", "edited_left_ear"), value("paths", "edited_right_ear"), value("manual_ppm", "template_blend")]
        paths += [value("manual_ppm", f"{side}_{kind}") for side in ("left", "right") for kind in ("mesh", "parameters", "blend", "source")]
    return [path for path in paths if path]


def sofa_folder(config):
    root = (config.get("paths") or {}).get("output_dir") or ""
    folder = (config.get("postprocessing") or {}).get("output_sofa_dir") or "HRTF"
    return str(Path(root, folder)) if root or Path(folder).is_absolute() else ""


def output_location_conflict(save_location, other_projects):
    if not save_location:
        return "Choose a save location."
    root = Path(os.path.realpath(save_location))
    for other in other_projects:
        if other.get("save_location"):
            other_root = Path(os.path.realpath(other["save_location"]))
            if root.is_relative_to(other_root) or other_root.is_relative_to(root):
                return f"Choose a separate output folder; this location overlaps {other.get('name', '')}."
    return None


def sofa_folder_prefix(root, folder, inputs):
    output = Path(folder).resolve()
    if not output.is_relative_to(root):
        return None
    relative = output.relative_to(root)
    if not relative.parts or relative.parts[0].casefold() in PROJECT_WORK_FOLDERS:
        raise ValueError("Choose a separate output folder")
    if any(p.is_relative_to(output) or output.is_relative_to(p) for p in inputs):
        raise ValueError("The output folder overlaps a protected input")
    return relative.as_posix()


def read_output_manifest(project_root):
    path = project_root / MANIFEST_RELATIVE
    if not path.is_file():
        return {"Version": 1, "Files": {}, "Directories": {}}
    document = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(document, dict) or document.get("Version") != 1 or not isinstance(document.get("Files", {}), dict) \
            or not isinstance(document.get("Directories", {}), dict):
        raise ValueError(f"Unsupported generated-output manifest: {path}")
    document.setdefault("Files", {})
    document.setdefault("Directories", {})
    return document


def output_manifest_lock(project_root):
    metadata = project_root / ".pinna2hrtf"
    metadata.mkdir(parents=True, exist_ok=True)
    return file_lock(metadata / "outputs.lock", blocking=False, optional=True)


def stage_name(value):
    for stage in STAGES:
        if stage.replace("-", "").lower() == str(value).replace("-", "").lower():
            return stage
    raise ValueError(f"Unknown stage: {value}")


def classify(relative, patterns=FILES):
    return next((stage for stage, pattern in patterns if pattern.fullmatch(relative)), None)


def stamp(path):
    info = path.stat()
    return {"Size": info.st_size, "ModifiedUtcTicks": info.st_mtime_ns // 100 + DOTNET_EPOCH_TICKS}


def fingerprint(path, stage):
    before = stamp(path)
    digest = sha256(path)
    if before != stamp(path):
        raise OSError(f"Output changed during inspection: {path}")
    return dict(before, Stage=stage, Sha256=digest.upper())


class Outputs:
    def __init__(self, request):
        if not request.get("root"):
            raise ValueError("Choose a project folder")
        self.root = Path(request["root"]).resolve()
        if self.root == self.root.parent:
            raise ValueError("A filesystem root cannot be a project")
        inputs = list(request.get("inputs", []))
        if request.get("config"):
            inputs += protected_inputs(request["config"], request.get("resetting", False))
        for other in request.get("other_projects", []):
            inputs += protected_inputs(other.get("config") or {})
        conflict = output_location_conflict(str(self.root), request.get("other_projects", []))
        if conflict:
            raise ValueError(conflict)
        self.inputs = {Path(p).resolve() for p in inputs if p}
        settings = self.root / "Project Settings.yaml"
        if request.get("action") == "reset" and settings.is_file():
            import yaml
            mapping = yaml.safe_load(settings_text(settings.read_bytes())) or {}
            for section, fields in {"paths": ("left_ear", "right_ear", "edited_left_ear", "edited_right_ear", "evaluation_grid"),
                                    "scan_preparation": ("scan_path", "original_scan_path", "reviewed_left", "reviewed_right"),
                                    "manual_ppm": ("left_source", "right_source", "template_blend"),
                                    "inference": ("model_checkpoint", "model_config_file")}.items():
                for field in fields:
                    value = mapping.get(section, {}).get(field)
                    if value:
                        self.inputs.add((self.root / value).resolve())
        folder = request.get("output_folder")
        self.destination = Path(folder).resolve() if folder else None
        self.prefix = sofa_folder_prefix(self.root, folder, self.inputs) if folder else None

    def normalized(self, relative):
        if self.prefix and (relative == self.prefix or relative.startswith(self.prefix + "/")):
            return "HRTF" + relative[len(self.prefix):]
        return relative

    def safe(self, relative):
        if not relative or any(part in {"", ".", ".."} or part.endswith((" ", ".")) for part in relative.split("/")) or ":" in relative or "\\" in relative:
            return None
        path = self.root / relative
        if path.resolve() != path:
            return None
        return path

    def protected(self, path):
        return any(path.is_relative_to(input_path) for input_path in self.inputs)

    @contextmanager
    def locked(self):
        for relative in (".pinna2hrtf", MANIFEST_RELATIVE.as_posix(), ".pinna2hrtf/outputs.lock", SLURM_RECORD.as_posix(), ".pinna2hrtf/slurm"):
            if self.safe(relative) is None:
                raise ValueError("Linked project metadata")
        with output_manifest_lock(self.root) as held:
            if not held:
                raise RuntimeError("Project outputs are busy")
            self.doc = read_output_manifest(self.root)
            for entry in self.doc["Files"].values():
                if not re.fullmatch("[a-fA-F0-9]{64}", entry["Sha256"]):
                    raise ValueError("Invalid ownership fingerprint")
                entry["Stage"] = stage_name(entry["Stage"])
            for relative, stage in self.doc["Directories"].items():
                self.doc["Directories"][relative] = stage_name(stage)
            yield

    def scan(self):
        files, directories = {}, set()
        def visit(parent):
            for path in parent.iterdir():
                relative = path.relative_to(self.root).as_posix()
                name = self.normalized(relative)
                if self.safe(relative) is None or self.protected(path):
                    continue
                if path.is_dir():
                    if classify(name, DIRECTORIES) or name.split("/")[0] in {"Projects", "Prepared", "Intermediates", "HRTF", "MeshEdits", "Manual PPM"} or (self.prefix and self.prefix.startswith(relative + "/")):
                        directories.add(relative)
                        visit(path)
                elif classify(name) and path.is_file():
                    files[relative] = stamp(path)
        visit(self.root)
        return files, directories

    def reconcile(self):
        self.slurm_jobs = release_finished_slurm_jobs(self.root)
        files, directories = self.scan()
        owned = self.doc["Files"]
        known = self.doc["Directories"]
        pending = self.doc.get("Pending")
        if pending:
            stage = stage_name(pending["Stage"])
            awaiting_slurm = stage == "Numcalc" and bool(self.slurm_jobs)
            for relative, now in files.items():
                before = pending["Before"].get(relative)
                if before and (all(before[k] == now[k] for k in now) or any(owned.get(relative, {}).get(k) != before[k] for k in now)):
                    continue
                producer = classify(self.normalized(relative))
                if stage in ("Scan-Preparation", "Inference", "Postprocessing") and producer != stage:
                    continue
                current = owned.get(relative)
                if current and current["Stage"] == producer and all(current[k] == now[k] for k in now):
                    continue
                try:
                    owned[relative] = fingerprint(self.root / relative, producer)
                except OSError:
                    if not awaiting_slurm:
                        raise
            if not awaiting_slurm:
                self.doc["Pending"] = None
        for mapping in (owned, known):
            for relative in list(mapping):
                path = self.safe(relative)
                if path and not self.protected(path) and not path.exists():
                    del mapping[relative]
        for relative, entry in owned.items():
            for parent in Path(relative).parents:
                key = parent.as_posix()
                if key in directories and (key not in known or STAGES.index(entry["Stage"]) < STAGES.index(known[key])):
                    known[key] = entry["Stage"]
        for relative in directories - known.keys():
            stage = classify(self.normalized(relative), DIRECTORIES)
            if stage and not any((self.root / relative).iterdir()):
                known[relative] = stage
        return files, directories

    def begin(self, stage):
        files, directories = self.reconcile()
        if self.slurm_jobs and stage != "Numcalc":
            raise RuntimeError(slurm_busy_message(self.slurm_jobs))
        for path in self.inputs:
            if path.is_relative_to(self.root):
                name = self.normalized(path.relative_to(self.root).as_posix())
                if name.split("/")[0].casefold() in EDITOR_FOLDERS:
                    continue
                if classify(name) == stage or classify(name, DIRECTORIES) == stage or (stage == "Preprocessing" and name.startswith("Projects/")):
                    raise ValueError(f"Stage would overwrite an input: {path}")
        if not self.doc.get("Pending"):
            self.doc["Pending"] = {"Token": uuid.uuid4().hex, "Stage": stage, "Before": {k: dict(v, Stage=stage, Sha256="") for k, v in files.items()}, "Directories": sorted(directories)}
        write_json(self.root / MANIFEST_RELATIVE, self.doc)

    def reset(self, boundary):
        result = dict(deleted=0, protectedInputs=0, modified=0, nonEmpty=0, errors=0, kept=[], messages=[])
        files = self.doc["Files"]
        known = self.doc["Directories"]
        for directory, entries in ((False, files), (True, known)):
            for relative in sorted(entries, key=len, reverse=True):
                entry = entries[relative]
                stage = entry if directory else entry["Stage"]
                if boundary and STAGES.index(stage) < STAGES.index(boundary):
                    continue
                name = self.normalized(relative)
                if name.split("/")[0].casefold() in EDITOR_FOLDERS:
                    continue
                path = self.safe(relative)
                if not path or not classify(name, DIRECTORIES if directory else FILES):
                    continue
                if self.protected(path) or directory and any(p.is_relative_to(path) for p in self.inputs):
                    result["nonEmpty" if directory else "protectedInputs"] += 1
                    continue
                try:
                    if path.exists():
                        if directory:
                            if any(path.iterdir()):
                                result["nonEmpty"] += 1
                                continue
                            path.rmdir()
                        else:
                            actual = fingerprint(path, stage)
                            if actual["Sha256"] != entry["Sha256"].upper():
                                result["modified"] += 1
                                result["kept"].append(str(path))
                                del entries[relative]
                                continue
                            if self.safe(relative) is None or stamp(path)["ModifiedUtcTicks"] != actual["ModifiedUtcTicks"]:
                                raise OSError(f"Output changed during reset: {path}")
                            path.unlink()
                            result["deleted"] += 1
                    del entries[relative]
                except OSError as error:
                    result["errors"] += 1
                    result["kept"].append(str(path))
                    result["messages"].append(str(error))
        external = self.root / ".pinna2hrtf/external-sofa-outputs.json"
        if external.is_file() and self.destination:
            if external.is_symlink():
                raise ValueError("Linked SOFA ownership file")
            entries = json.loads(external.read_text(encoding="utf-8-sig"))
            for filename, digest in list(entries.items()):
                path = Path(filename)
                if not path.is_absolute() or not path.is_relative_to(self.destination):
                    result["protectedInputs"] += 1
                    continue
                relative = path.relative_to(self.destination).as_posix()
                if path.resolve() != path or classify("HRTF/" + relative) != "Postprocessing":
                    result["errors"] += 1
                    result["messages"].append(f"Not a SOFA export: {path}")
                    continue
                if self.protected(path):
                    result["protectedInputs"] += 1
                    continue
                try:
                    if path.exists():
                        if fingerprint(path, "Postprocessing")["Sha256"] != digest.upper():
                            result["modified"] += 1
                            result["kept"].append(str(path))
                        else:
                            path.unlink()
                            result["deleted"] += 1
                    del entries[filename]
                except OSError as error:
                    result["errors"] += 1
                    result["kept"].append(str(path))
                    result["messages"].append(str(error))
            write_json(external, entries)
        return result


@contextmanager
def stage_outputs(config, stage, dry_run):
    if dry_run:
        yield
        return
    stage = stage_name(stage)
    root = config.paths.output_dir
    token = os.environ.get("PINNA2HRTF_OUTPUT_TOKEN")
    if token:
        pending = read_output_manifest(root).get("Pending") or {}
        if pending.get("Token") != token or pending.get("Stage") != stage:
            raise RuntimeError("The stage output reservation has expired")
        yield
        return
    inputs = [p for p in (config.paths.left_ear, config.paths.right_ear, config.scan_preparation.scan_path, config.scan_preparation.original_scan_path,
                          config.inference.model_config_file, config.inference.model_checkpoint) if p]
    if config.preprocessing.torso_mode == "acoustic":
        inputs.append(evaluation_grid_path(config))
    store = Outputs({"root": str(root), "inputs": inputs, "output_folder": config.postprocessing.output_sofa_dir})
    with store.locked():
        store.begin(stage)
        try:
            yield
        finally:
            store.reconcile()
            write_json(root / MANIFEST_RELATIVE, store.doc)


def execute(command):
    action = command["action"]
    if action not in {"record", "status", "reset"}:
        raise ValueError("Unknown output operation")
    store = Outputs(command)
    with store.locked():
        store.reconcile()
        if action == "record":
            for entry in command["paths"]:
                path = Path(entry).resolve()
                if not path.is_relative_to(store.root):
                    continue
                relative = path.relative_to(store.root).as_posix()
                stage = classify(store.normalized(relative))
                if not stage or not store.safe(relative) or store.protected(path) or not path.is_file():
                    continue
                if relative.startswith("Manual PPM/Templates/") and relative in store.doc["Files"]:
                    continue
                store.doc["Files"][relative] = fingerprint(path, stage)
            store.reconcile()
        write_json(store.root / MANIFEST_RELATIVE, store.doc)
        if action == "reset":
            boundary = stage_name(command["stage"]) if command.get("stage") else None
            if store.slurm_jobs and boundary != "Postprocessing":
                raise RuntimeError(slurm_busy_message(store.slurm_jobs))
            result = store.reset(boundary)
            write_json(store.root / MANIFEST_RELATIVE, store.doc)
            return result
        stages = {entry["Stage"] for relative, entry in store.doc["Files"].items()
                  if relative.split("/")[0].casefold() not in EDITOR_FOLDERS}
        external = store.root / ".pinna2hrtf/external-sofa-outputs.json"
        if store.destination and external.is_file() and not external.is_symlink():
            owned = json.loads(external.read_text(encoding="utf-8-sig"))
            if any(Path(name).is_relative_to(store.destination) and Path(name).is_file() for name in owned):
                stages.add("Postprocessing")
        return {"stages": sorted(stages),
                "slurmJobs": [{"side": job["Side"], "jobId": job["JobId"], "state": job["State"], "submitted": job.get("SubmittedUtc")} for job in store.slurm_jobs]}


def serve():
    request = json.loads(sys.stdin.readline())
    store = Outputs(request)
    with store.locked():
        store.begin(stage_name(request["stage"]))
        print(json.dumps({"ready": True, "token": store.doc["Pending"]["Token"], "inputs": sorted(str(path) for path in store.inputs)}), flush=True)
        line = sys.stdin.readline()
        if line and json.loads(line).get("action") == "complete":
            store.reconcile()
            write_json(store.root / MANIFEST_RELATIVE, store.doc)
            print('{"complete": true}', flush=True)
