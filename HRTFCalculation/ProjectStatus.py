import copy
import json
import os
import re
from functools import cached_property
from pathlib import Path

from pydantic import ValidationError

from .Config import PipelineConfig, evaluation_grid_missing
from .FileIdentity import mesh_identity_matches
from .NumCalc import frequency_step_complete
from .Outputs import output_location_conflict, protected_inputs, sofa_folder_prefix
from .SettingsRules import STAGES, form_values, issues as setting_issues, missing_microphone, whole_head_issues
from .StageReceipt import CHECK_ERRORS, identity_matches, is_sofa_container, receipt_current

SIDES = ("left", "right")
FINISHED = ("failed", "stopped")
MESH_SUFFIXES = (".stl", ".ply")
IMAGE_SUFFIXES = (".jpeg", ".jpg", ".png", ".pdf")


def lenient_config(mapping, base):
    data = copy.deepcopy(mapping)
    exact = True
    for _ in range(100):
        try:
            return PipelineConfig.model_validate(data).resolved(base), exact
        except ValidationError as error:
            exact = False
            for problem in error.errors():
                location = [part for part in problem["loc"] if isinstance(part, str)] or ["preprocessing"]
                parent = data
                for key in location[:-1]:
                    parent = parent.get(key) if isinstance(parent, dict) else None
                if isinstance(parent, dict):
                    parent.pop(location[-1], None)
    raise ValueError("Project settings can't be read")


def natural_key(name):
    return [int(part) if part.isdigit() else part.casefold() for part in re.split(r"(\d+)", name)]


def listing(folder):
    try:
        return list(Path(folder).iterdir())
    except OSError:
        return []


def file_has_data(path):
    try:
        info = os.stat(path)
    except (OSError, ValueError):
        return False
    return os.path.isfile(path) and info.st_size > 0


def contains_sofa(folder):
    return any(path.suffix.lower() == ".sofa" and file_has_data(path) and is_sofa_container(path) for path in listing(folder))


def read_document(path):
    try:
        document = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    return document if isinstance(document, dict) else None


def standardized(path):
    return os.path.normpath(str(path))


def is_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def artifact(key, group, title, path, side=None):
    path = Path(path)
    suffix = path.suffix.lower()
    kind = "pressure" if path.name == "NC.inp" else "hrtf" if suffix == ".sofa" else "image" if suffix in IMAGE_SUFFIXES else "mesh" if suffix in MESH_SUFFIXES else "file"
    return {"id": key, "group": group, "side": side, "title": title, "path": str(path), "kind": kind, "exists": path.exists()}


def numbered(entries, key, group, title, side=None):
    return [artifact(key if index == 0 else f"{key}-{index + 1}", group, title if index == 0 else f"{title} {index + 1}", path, side)
            for index, path in enumerate(entries)]


class ProjectStatus:
    def __init__(self, command):
        self.mapping = command["config"]
        self.outcomes = command.get("stage_outcomes") or {}
        self.other_projects = command.get("other_projects") or []
        self.microphone_meshes = command.get("microphone_meshes") or {}
        self.app_frequencies = "form_values" in command
        self.values = command.get("form_values") or form_values(self.mapping)
        self.save_location = str((self.mapping.get("paths") or {}).get("output_dir") or "")
        base = Path(self.save_location) if self.save_location else Path.cwd()
        self.config, self.exact = lenient_config(self.mapping, base)
        self.output = Path(self.save_location) if self.save_location else None
        self.prepared = self.output / "Prepared" if self.output else None
        self.scan = self.config.scan_preparation
        self.whole_head = self.scan.enabled and self.scan.whole_head
        self.receipts = {}
        self.documents = {}
        self.steps = {}
        self.missing_microphones = [side for side in SIDES if self.microphone_missing(side)]
        for side in SIDES:
            if not self.microphone_position_current(side):
                setattr(self.config.preprocessing, f"source_position_input_{side}", None)

    def document(self, path):
        key = str(path)
        if key not in self.documents:
            self.documents[key] = read_document(path)
        return self.documents[key]

    def outcome(self, stage):
        return self.outcomes.get(stage) in FINISHED

    def included(self, side):
        return getattr(self.scan, f"prepare_{side}") if self.scan.enabled else getattr(self.config.paths, f"{side}_ear") is not None

    def ear_edit(self, side):
        if self.whole_head:
            return None
        return getattr(self.scan, f"reviewed_{side}") if self.scan.enabled else getattr(self.config.paths, f"edited_{side}_ear")

    @cached_property
    def scan_preparation_current(self):
        report = self.document(self.prepared / "mesh_preparation.json") if self.prepared else None
        if not report or report.get("status") != "completed":
            return False
        settings = (report.get("signature") or {}).get("settings") if isinstance(report.get("signature"), dict) else None
        ears = report.get("ears")
        if not isinstance(settings, dict) or not isinstance(ears, dict):
            return False
        if bool(settings.get("whole_head", False)) != self.scan.whole_head:
            return False
        if self.scan.whole_head:
            if settings.get("close_holes") != self.scan.close_holes or (settings.get("rotation_degrees") or 0) != (self.scan.rotation_degrees or 0):
                return False
        for key in () if self.scan.whole_head else ("rotation_degrees", "target_edge_mm", "left_margin_mm", "right_margin_mm", "side_min_mm", "side_max_mm"):
            recorded, current = settings.get(key), getattr(self.scan, key)
            if not is_number(recorded) or current is None or float(recorded) != float(current):
                return False
        if self.scan.scan_path is None or not identity_matches(self.scan.scan_path, report.get("source_identity")):
            return False
        for side in SIDES:
            ear = ears.get(side)
            if getattr(self.scan, f"prepare_{side}") and not (isinstance(ear, dict) and identity_matches(self.prepared / f"{side.title()}.stl", ear.get("identity"))):
                return False
        return self.scan.prepare_left or self.scan.prepare_right

    def ear_review_current(self, side):
        path = self.ear_edit(side)
        if path is None or self.prepared is None:
            return False
        receipt = self.document(path.with_suffix(".json"))
        if not receipt or receipt.get("kind") != "ear" or receipt.get("side") != side:
            return False
        if not self.scan.enabled:
            original = getattr(self.config.paths, f"{side}_ear")
            return (original is not None and "generation" not in receipt
                    and identity_matches(original, receipt.get("source_identity")) and identity_matches(path, receipt.get("output_identity")))
        report = self.document(self.prepared / "mesh_preparation.json") or {}
        ears = report.get("ears") if isinstance(report.get("ears"), dict) else {}
        digest = (ears.get(side) or {}).get("sha256") if isinstance(ears.get(side), dict) else None
        return (isinstance(report.get("generation"), str) and isinstance(digest, str)
                and receipt.get("generation") == report["generation"] and receipt.get("source_sha256") == digest
                and identity_matches(self.prepared / f"{side.title()}.stl", receipt.get("source_identity"))
                and identity_matches(path, receipt.get("output_identity")))

    def source_ear(self, side):
        if self.scan.enabled:
            if not getattr(self.scan, f"prepare_{side}") or self.prepared is None:
                return None
            return self.ear_edit(side) if self.ear_review_current(side) else self.prepared / f"{side.title()}.stl"
        path = getattr(self.config.paths, f"{side}_ear")
        if path is None:
            return None
        return self.ear_edit(side) if self.ear_review_current(side) else path

    def fit_current(self, side):
        fit = self.config.manual_ppm
        mesh, parameters = getattr(fit, f"{side}_mesh"), getattr(fit, f"{side}_parameters")
        fit_source, identity = getattr(fit, f"{side}_source"), getattr(fit, f"{side}_source_identity")
        source = self.source_ear(side)
        return bool(mesh and parameters and fit_source and identity and source
                    and standardized(source) == standardized(fit_source) and mesh_identity_matches(identity, str(source))
                    and mesh.exists() and parameters.exists())

    def preprocessing_mesh(self, side):
        if self.config.manual_ppm.enabled:
            return getattr(self.config.manual_ppm, f"{side}_mesh") if self.fit_current(side) else None
        source = self.source_ear(side)
        if source is None:
            return None
        if not self.config.inference.use_predictions_for_preprocessing:
            return source if source.exists() else None
        if self.output is None:
            return None
        folder = self.output / getattr(self.config.inference, f"prediction_{side}_folder")
        for name in (f"Prediction_{source.stem}.stl", f"{source.stem}.stl"):
            if (folder / name).exists():
                return folder / name
        meshes = [path for path in listing(folder) if path.suffix.lower() == ".stl"]
        return meshes[0] if len(meshes) == 1 else None

    def microphone_position_current(self, side):
        placement = self.microphone_meshes.get(side) or {}
        mesh = self.preprocessing_mesh(side)
        return bool(getattr(self.config.preprocessing, f"source_position_input_{side}") is not None and mesh is not None
                    and placement.get("path") == standardized(mesh) and placement.get("identity")
                    and mesh_identity_matches(placement["identity"], str(mesh)))

    def microphone_missing(self, side):
        position = getattr(self.config.preprocessing, f"source_position_{side}") or getattr(self.config.preprocessing, f"source_position_input_{side}")
        return position is None or side in self.microphone_meshes and not self.microphone_position_current(side)

    def receipt_current(self, stage):
        if stage not in self.receipts:
            try:
                self.receipts[stage] = self.exact and self.output is not None and receipt_current(self.config, stage)
            except CHECK_ERRORS:
                self.receipts[stage] = False
        return self.receipts[stage]

    def scan_receipt_current(self, stage):
        report = self.document(self.prepared / "mesh_preparation.json")
        receipt = self.document(self.prepared / f"{stage}.json")
        if not report or not receipt or not isinstance(report.get("generation"), str) or receipt.get("generation") != report["generation"]:
            return False
        expected = receipt.get("input_ears")
        if isinstance(expected, dict) and all(isinstance(value, str) for value in expected.values()):
            ears = report.get("ears") if isinstance(report.get("ears"), dict) else {}
            for side in SIDES:
                if not getattr(self.scan, f"prepare_{side}"):
                    continue
                digest = (ears.get(side) or {}).get("sha256") if isinstance(ears.get(side), dict) else None
                review = self.document(self.ear_edit(side).with_suffix(".json")) if self.ear_edit(side) and self.ear_review_current(side) else None
                if review is not None:
                    digest = review.get("output_sha256")
                if expected.get(side) != digest:
                    return False
            return True
        return not any(self.ear_review_current(side) for side in SIDES)

    @cached_property
    def pipeline_sides(self):
        return [side for side in SIDES if self.source_ear(side) is not None]

    @cached_property
    def output_folder(self):
        explicit = (self.mapping.get("postprocessing") or {}).get("output_sofa_dir")
        return self.config.postprocessing.output_sofa_dir if self.output or explicit else None

    def side_folder(self, side):
        return self.output / "Projects" / side.title()

    def numcalc_total(self, side):
        total = (self.document(self.side_folder(side) / "parameters.json") or {}).get("numFrequencies")
        return int(total) if is_number(total) and float(total).is_integer() else 0

    def step_complete(self, source, step):
        key = (str(source), step)
        if key not in self.steps:
            self.steps[key] = frequency_step_complete(source, step)
        return self.steps[key]

    def numcalc_complete(self, side):
        total = self.numcalc_total(side)
        source = self.side_folder(side) / "NumCalc" / "source_1"
        return total > 0 and all(self.step_complete(source, step) for step in range(1, total + 1))

    def numcalc_done(self, side):
        if contains_sofa(self.side_folder(side) / "Output2HRTF"):
            return self.numcalc_total(side)
        source = self.side_folder(side) / "NumCalc" / "source_1"
        return sum(1 for path in listing(source / "be.out")
                   if path.name.startswith("be.") and path.name[3:].isdigit() and self.step_complete(source, int(path.name[3:])))

    def complete(self, stage, validate_receipt=True):
        inference = self.config.inference.use_predictions_for_preprocessing
        if stage == "inference" and not inference:
            return True
        if self.output is None:
            return stage == "scan-preparation" and not self.scan.enabled
        if self.scan.enabled and stage != "scan-preparation":
            if not self.scan_preparation_current:
                return False
            if stage == "inference" and not self.scan_receipt_current("inference"):
                return False
            if stage in ("preprocessing", "numcalc", "postprocessing") and not self.scan_receipt_current("preprocessing"):
                return False
        sides = self.pipeline_sides
        if stage == "scan-preparation":
            return not self.scan.enabled or self.scan_preparation_current
        if stage == "inference":
            if validate_receipt and not self.receipt_current("inference"):
                return False
            return bool(sides) and all(file_has_data(self.preprocessing_mesh(side) or "") for side in sides)
        if stage == "preprocessing":
            return bool(sides) and all(
                (not self.config.manual_ppm.enabled or self.fit_current(side))
                and file_has_data(self.side_folder(side) / "parameters.json")
                and file_has_data(self.output / "Intermediates" / side.title() / "graded_head.ply") for side in sides)
        if stage == "numcalc":
            return bool(sides) and all(contains_sofa(self.side_folder(side) / "Output2HRTF") or self.numcalc_complete(side) for side in sides)
        return contains_sofa(self.output_folder) and self.receipt_current("postprocessing")

    @cached_property
    def issues(self):
        by_stage = {stage: [(issue["id"], issue["message"]) for issue in setting_issues(self.values, stage, app_frequencies=self.app_frequencies)] for stage in STAGES}
        result = [dict(issue, stages=[stage for stage in STAGES if (issue["id"], issue["message"]) in by_stage[stage]])
                  for issue in setting_issues(self.values, app_frequencies=self.app_frequencies)]
        if self.config.postprocessing.spatial_upsampling and self.config.preprocessing.exports_hrirs and len(self.pipeline_sides) < 2:
            result.append({"id": "postprocessing.spatial_upsampling", "message": "Spatial upsampling requires both left and right ears.",
                           "stages": ["postprocessing"]})
        result += whole_head_issues(self.config)
        if self.whole_head and self.output is not None and self.scan_preparation_current:
            result += [{"id": f"microphone.{side}", "message": missing_microphone(side), "stages": ["preprocessing"]}
                       for side in self.pipeline_sides if side in self.missing_microphones]
        if self.config.manual_ppm.enabled:
            for side in SIDES:
                if self.included(side) and not self.fit_current(side):
                    result.append({"id": f"manual_ppm.{side}", "message": f"Fit the {side} ear: manual mode requires a current saved fit for every included ear.",
                                   "stages": ["preprocessing"]})
        for side in self.pipeline_sides:
            if self.ear_edit(side) is not None and not self.ear_review_current(side):
                result.append({"id": f"ear_edit.{side}", "message": f"The saved {side} ear edit is outdated. Edit it again or use the original ear in Preparation.",
                               "stages": ["inference", "preprocessing"]})
        return result

    @cached_property
    def conflict(self):
        return output_location_conflict(self.save_location, self.other_projects)

    def sofa_folder_reason(self):
        root = Path(self.save_location).resolve()
        try:
            sofa_folder_prefix(root, self.output_folder, [Path(path).resolve() for path in protected_inputs(self.mapping)])
        except ValueError:
            return "Choose a separate SOFA folder that does not contain inputs or project work."
        return None

    @cached_property
    def grid_missing(self):
        return evaluation_grid_missing(self.config)

    def blocked_reason(self, stage, completed):
        if not self.pipeline_sides:
            return "Choose at least one ear mesh."
        if self.output is None:
            return "Choose a save location."
        if self.scan.enabled and stage != "scan-preparation" and ("scan-preparation" not in completed or self.outcome("scan-preparation")):
            return "Run Preparation first."
        for path in (self.scan.scan_path,) if self.scan.enabled else (self.config.paths.left_ear, self.config.paths.right_ear):
            if path is not None and not path.exists():
                return f"Input not found: {path.name}. Choose the file again."
        issue = next((issue for issue in self.issues if stage in issue["stages"]), None)
        if issue and (issue["id"].startswith("microphone.") or issue in whole_head_issues(self.config)):
            return issue["message"]
        if issue:
            return f"Fix {issue['id'].split('.')[-1].replace('_', ' ')}: {issue['message']}"
        if self.conflict:
            return self.conflict
        paths = self.config.paths
        if stage == "scan-preparation" and not self.scan.enabled:
            return "Set the input source to a full-head scan first."
        if stage == "inference":
            if not self.config.inference.use_predictions_for_preprocessing:
                return "Automatic with Mesh2PPM is not selected."
            if not self.config.inference.model_config_file.exists() or not self.config.inference.model_checkpoint.exists():
                return "The selected model or checkpoint is missing."
        if stage == "preprocessing":
            if self.grid_missing:
                return f"Evaluation grid not found: {paths.evaluation_grid}. Choose the folder again."
            if self.config.inference.use_predictions_for_preprocessing and ("inference" not in completed or self.outcome("inference")):
                return "Run Mesh2PPM first."
            if self.config.manual_ppm.enabled:
                for side in self.pipeline_sides:
                    if getattr(self.config.manual_ppm, f"{side}_mesh") and not self.fit_current(side):
                        return f"The saved manual {side} PPM fit is missing or its source ear has changed. Refit that ear before Simulation setup."
            if not self.config.preprocessing.skip_mesh_grading and not os.access(paths.mesh_grading_executable, os.X_OK):
                return "Mesh grading tool not found. Check the path in Settings."
            if not paths.mesh2hrtf_path.exists():
                return "Mesh2HRTF dependencies are unavailable."
        if stage == "numcalc":
            if "preprocessing" not in completed or self.outcome("preprocessing"):
                return "Run Simulation setup first."
            if not os.access(paths.numcalc_executable, os.X_OK):
                return "NumCalc not found. Check the path in Settings."
        if stage == "postprocessing":
            if "preprocessing" not in completed:
                return "Run Simulation setup first."
            reason = self.sofa_folder_reason()
            if reason:
                return reason
            if "numcalc" not in completed or self.outcome("numcalc"):
                return "Run Calculation first."
        return None

    def state(self, stage, complete):
        if stage == "scan-preparation" and not self.scan.enabled:
            return "skipped"
        if self.outcomes.get(stage) in FINISHED:
            return self.outcomes[stage]
        if stage == "inference" and (not self.config.inference.use_predictions_for_preprocessing or not self.pipeline_sides):
            return "skipped"
        return "done" if complete else "ready"

    def artifacts(self, include_solver_results):
        found, sides = [], self.pipeline_sides
        if self.scan.enabled and self.scan.scan_path is not None:
            found.append(artifact("scan", "scan", "Head scan", self.scan.scan_path))
        if not self.scan.enabled:
            found += [artifact(f"input-{side}", "input", f"{side.title()} input ear", getattr(self.config.paths, f"{side}_ear"), side)
                      for side in sides if getattr(self.config.paths, f"{side}_ear") is not None]
        if not self.scan.enabled or self.scan_preparation_current:
            found += [artifact(f"prepared-{side}", "prepared", f"{side.title()} prepared {'head' if self.whole_head else 'ear'}", self.source_ear(side), side)
                      for side in sides if self.scan.enabled or self.ear_review_current(side)]
        for side in sides:
            if self.config.manual_ppm.enabled and getattr(self.config.manual_ppm, f"{side}_mesh") is not None:
                found.append(artifact(f"parametric-{side}", "parametric", f"{side.title()} parametric ear model", getattr(self.config.manual_ppm, f"{side}_mesh"), side))
            elif self.config.inference.use_predictions_for_preprocessing and self.output:
                folder = self.output / getattr(self.config.inference, f"prediction_{side}_folder")
                meshes = sorted((path for path in listing(folder) if path.name.startswith("Prediction_") and path.suffix.lower() in MESH_SUFFIXES), key=str)
                found += numbered(meshes, f"parametric-{side}", "parametric", f"{side.title()} parametric ear model", side)
        if not self.whole_head:
            head_ears = [self.preprocessing_mesh(side) for side in sides]
            found.append({"id": "head-model", "group": "head", "side": None, "title": "Head model", "path": "", "kind": "head-model",
                          "exists": bool(head_ears) and all(mesh is not None and file_has_data(mesh) for mesh in head_ears)})
        if self.output:
            found += [artifact(f"simulation-{side}", "simulation", f"{side.title()} simulation mesh",
                               self.output / "Intermediates" / side.title() / "graded_head.ply", side) for side in sides]
        computed_by_side = {}
        for side in sides if include_solver_results and self.output else ():
            sources = [path for path in listing(self.side_folder(side) / "NumCalc") if path.name.startswith("source_")]
            computed_by_side[side] = [source / "NC.inp" for source in sorted(sources, key=lambda path: natural_key(path.name))
                                      if (source / "NC.inp").exists() and any((step / "pBoundary").exists() or (step / "pEvalGrid").exists() for step in listing(source / "be.out"))]
        pressure_sources = [next(computed_by_side[side][index] for side in computed_by_side if index < len(computed_by_side[side]))
                            for index in range(max(map(len, computed_by_side.values()), default=0))]
        found += numbered(pressure_sources, "pressure", "pressure", "Sound pressure", sides[0] if len(sides) == 1 else None)
        hrtfs = sorted(path for path in listing(self.output_folder or "") if path.name.startswith("HRTF_") and path.suffix.lower() == ".sofa")
        if hrtfs:
            found.append(artifact("hrtf", "hrtf", "SOFA plot", hrtfs[0], sides[0] if len(sides) == 1 else None))
        return found

    def numcalc(self, include_solver_results):
        if not include_solver_results:
            return {}, "NumCalc: Checking results…"
        if not self.pipeline_sides:
            return {}, "NumCalc: No ear selected"
        progress = {side: {"done": self.numcalc_done(side), "total": self.numcalc_total(side)} for side in self.pipeline_sides if self.output}
        parts = [f"{side.title()} {value['done']}/{value['total']}" for side, value in progress.items() if value["total"] > 0]
        return progress, "NumCalc: " + " · ".join(parts) if parts else "NumCalc: Not started"

    def summary(self, completed, needs_rerun):
        if any(value == "failed" for value in self.outcomes.values()):
            return "Latest run failed · previous results may remain"
        if any(value == "stopped" for value in self.outcomes.values()):
            return "Task stopped · previous results may remain"
        if self.output is None:
            return ""
        if needs_rerun:
            return "Simulation setup is out of date"
        if self.grid_missing:
            return "Evaluation grid not found"
        for stage, text in (("postprocessing", "HRTFs ready"), ("numcalc", "Simulation complete"), ("preprocessing", "Simulation ready")):
            if stage in completed:
                return text
        if self.config.inference.use_predictions_for_preprocessing and "inference" in completed:
            return "Mesh2PPM predictions ready"
        return ""

    def report(self, include_solver_results=True):
        completed = {stage for stage in STAGES if (include_solver_results or stage != "numcalc") and self.complete(stage)}
        if self.grid_missing:
            completed -= {"preprocessing", "numcalc", "postprocessing"}
        needs_rerun = "preprocessing" in completed and not self.receipt_current("preprocessing")
        stages = {}
        for stage in STAGES:
            reason = self.blocked_reason(stage, completed)
            if needs_rerun and stage in ("numcalc", "postprocessing"):
                reason = "Run Simulation setup first."
            if not include_solver_results and stage == "postprocessing":
                reason = "Checking solver results…"
            state = self.state(stage, stage in completed)
            outdated = stage == "preprocessing" and needs_rerun
            stages[stage] = {"state": "ready" if outdated and state == "done" else state, "complete": stage in completed,
                             "outdated": outdated, "blocked_reason": reason}
        progress, numcalc_status = self.numcalc(include_solver_results)
        sides = {}
        for side in SIDES:
            source = self.source_ear(side)
            mesh = self.preprocessing_mesh(side)
            sides[side] = {
                "included": self.included(side),
                "source_ear": str(source) if source else None,
                "preprocessing_mesh": str(mesh) if mesh else None,
                "ear_edit_current": self.ear_review_current(side),
                "fittable": bool(not self.whole_head and (not self.scan.enabled or "scan-preparation" in completed) and source is not None
                                 and source.suffix.lower() in MESH_SUFFIXES and source.exists()),
                "fit_current": self.fit_current(side),
                "microphone_position_current": self.microphone_position_current(side),
                "numcalc": progress.get(side),
            }
        return {
            "summary": self.summary(completed, needs_rerun) if include_solver_results else None,
            "stages": stages,
            "sides": sides,
            "issues": self.issues,
            "numcalc_status": numcalc_status,
            "artifacts": self.artifacts(include_solver_results),
            "output_folder": str(self.output_folder) if self.output_folder else None,
            "output_location_conflict": self.conflict,
            "scan_preparation_current": bool(self.output) and self.scan_preparation_current,
            "preprocessing_needs_rerun": needs_rerun,
            "evaluation_grid_missing": self.grid_missing,
            "checking_solver_results": not include_solver_results,
        }

    def verify(self, stage):
        if self.output is None:
            return "Choose a save location."
        if not self.complete(stage, validate_receipt=False):
            return "The task finished, but expected output files are missing, empty, or incomplete."
        if stage == "scan-preparation":
            from .Config import load_config
            from .ScanPreparation import validate_prepared
            validate_prepared(load_config(self.output / "Project Settings.yaml"))
        if stage == "numcalc":
            for side in self.pipeline_sides:
                if not self.numcalc_complete(side):
                    return f"NumCalc exited, but {side}-ear frequency results are incomplete. Previous SOFA files do not validate the new run."
        if stage != "postprocessing":
            return None
        return self.verify_sofa_exports()

    def verify_sofa_exports(self):
        import numpy as np
        from .AcousticTorso import corrected_hrtf_name, restored_hrtf_name
        from .Postprocessing.postprocessing import hrir_export_name, native_hrir_rate
        from .RunConfig import SOLVER_HRTF_ARCHIVE, solver_sofa_files, validate_preprocessing_inputs

        projects = [self.side_folder(side) for side in self.pipeline_sides]
        try:
            solver_files = list(solver_sofa_files(projects, pattern="HRTF_*.sofa"))
        except ValueError as error:
            return str(error)
        grid = validate_preprocessing_inputs(self.config)
        export_settings = self.config.postprocessing
        checked = set()

        for name, _ in solver_files:
            archived = self.output / SOLVER_HRTF_ARCHIVE / name
            if not is_sofa_container(archived):
                return f"Missing the full-grid solver HRTF archive: {name}"
            hrtf_name = name
            if grid is not None:
                name_for_grid = corrected_hrtf_name if self.config.preprocessing.torso_mode == "acoustic" else restored_hrtf_name
                hrtf_name = name_for_grid(self.config, name, grid)
            hrtf = self.output_folder / hrtf_name
            if not is_sofa_container(hrtf):
                return f"Missing the final HRTF: {hrtf_name}"
            transfer = read_valid_sofa(hrtf)
            checked.add(hrtf)
            if transfer.GLOBAL_DataType != "TF":
                return f"Expected a complex transfer function in {hrtf_name}."
            if not self.config.preprocessing.exports_hrirs:
                continue
            rate = export_settings.sampling_rate if export_settings.resample_hrirs else native_hrir_rate(transfer)
            hrir_name = hrir_export_name(hrtf, rate)
            hrir = self.output_folder / hrir_name
            if not is_sofa_container(hrir):
                return f"Missing the final HRIR: {hrir_name}"
            impulse = read_valid_sofa(hrir)
            checked.add(hrir)
            transfer_receivers = np.asarray(transfer.ReceiverPosition).reshape(-1, 3)
            impulse_receivers = np.asarray(impulse.ReceiverPosition).reshape(-1, 3)
            if (impulse.GLOBAL_DataType != "FIR" or not np.all(np.asarray(impulse.Data_SamplingRate) == rate)
                    or not np.array_equal(transfer.SourcePosition, impulse.SourcePosition)
                    or not np.array_equal(transfer_receivers, impulse_receivers)):
                return f"HRIR rate or positions do not match the HRTF export: {hrir_name}"
        validate_sofa([path for path in listing(self.output_folder) if path.suffix.lower() == ".sofa" and path not in checked])
        return None


def read_valid_sofa(path):
    from .SofaIO import install_windows_paths
    install_windows_paths()
    import numpy as np
    import sofar

    sofa = sofar.read_sofa(str(path), verify=True, verbose=False)
    arrays = [np.asarray(getattr(sofa, key)) for key in ("Data_IR", "Data_Real", "Data_Imag") if hasattr(sofa, key)]
    if not arrays or any(not array.size or not np.all(np.isfinite(array)) for array in arrays):
        raise ValueError("SOFA contains missing or nonfinite data: " + str(path))
    return sofa


def validate_sofa(paths):
    for path in paths:
        read_valid_sofa(path)


def status(command):
    return ProjectStatus(command).report(command.get("include_solver_results", True))


def worker_request(command):
    if command["action"] == "status":
        return status(command)
    if command["action"] == "numcalc-progress":
        return {"numcalc_status": ProjectStatus(command).numcalc(True)[1]}
    if command["action"] in ("check", "setting-reset"):
        from .Project import execute
        return execute(command)
    raise ValueError("Unknown status request")


def verify_outputs(command):
    message = ProjectStatus(command).verify(command["stage"])
    return {"valid": message is None, "message": message}
