from __future__ import annotations

import math

from .Config import PreprocessingConfig, frequency_plan

STAGES = ("scan-preparation", "inference", "preprocessing", "numcalc", "postprocessing")
SIMULATION_STAGES = ("preprocessing",)
SCAN_STAGES = ("scan-preparation", "inference", "preprocessing")
MODEL_STAGES = ("inference", "preprocessing", "numcalc", "postprocessing")

FIELDS = (
    {"id": "mesh2hrtf.min_frequency", "config": "preprocessing.min_frequency", "kind": "integer", "minimum": 0, "maximum": 0,
     "message": "Min frequency is fixed at 0 Hz.", "stages": SIMULATION_STAGES},
    {"id": "mesh2hrtf.max_frequency", "config": "preprocessing.max_frequency", "kind": "integer", "minimum": 1, "maximum": 96000,
     "message": "Use 1 to 96000 Hz.", "stages": SIMULATION_STAGES},
    {"id": "mesh2hrtf.frequency_steps", "config": "preprocessing.frequency_step_count", "kind": "integer", "minimum": 3, "maximum": 8193,
     "message": "Use 3 to 8193 frequency steps.", "stages": SIMULATION_STAGES},
    {"id": "mesh2hrtf.microphone_faces", "config": "preprocessing.source_assignment_face_count", "kind": "integer", "minimum": 1, "maximum": 100,
     "message": "Use 1 to 100 microphone faces.", "stages": SIMULATION_STAGES},
    {"id": "mesh2hrtf.ear_distance", "config": "preprocessing.ear_distance", "kind": "decimal", "exclusive_minimum": 0, "optional": True,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "head.ear_offset", "config": "preprocessing.ear_lateral_offset_mm", "kind": "decimal", "optional": True,
     "message": "Enter a finite offset in millimetres.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.min_edge_length", "config": "preprocessing.mesh_min_edge_length", "kind": "decimal", "unless": "mesh_grading.skip", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.max_edge_length", "config": "preprocessing.mesh_max_edge_length", "kind": "decimal", "unless": "mesh_grading.skip", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.max_error", "config": "preprocessing.mesh_max_error", "kind": "decimal", "unless": "mesh_grading.skip", "minimum": 0,
     "message": "Use 0 or more.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.gamma", "config": "preprocessing.mesh_gamma", "kind": "decimal", "unless": "mesh_grading.skip", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.gamma_opposite", "config": "preprocessing.mesh_gamma_opposite", "kind": "decimal", "unless": "mesh_grading.skip", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "head.radius_mm", "config": "preprocessing.head_radius_mm", "kind": "decimal", "exclusive_minimum": 0, "optional": True,
     "message": "Use a radius greater than 0 mm.", "stages": SIMULATION_STAGES},
    {"id": "head.width_factor", "config": "preprocessing.head_width_factor", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "head.height_factor", "config": "preprocessing.head_height_factor", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "head.taper_percent", "config": "preprocessing.head_taper_percent", "kind": "decimal",
     "message": "Enter a finite head taper strength in percent.", "stages": SIMULATION_STAGES},
    {"id": "ear.canal_closure", "config": "preprocessing.ear_canal_closer_mode", "kind": "text", "choices": ("legacy", "interpolated"),
     "message": "Choose Direct or Interpolated.", "stages": SIMULATION_STAGES},
    {"id": "attachment.cut_mode", "config": "preprocessing.ear_cut_mode", "kind": "text", "choices": ("ellipse", "projected_footprint", "exact"),
     "message": "Choose Ellipse, Bounding box or Ear outline.", "stages": SIMULATION_STAGES},
    {"id": "attachment.clearance", "config": "preprocessing.ear_cut_clearance_scale", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a number greater than 0.", "stages": SIMULATION_STAGES},
    {"id": "attachment.margin", "config": "preprocessing.projected_cut_margin", "kind": "decimal", "minimum": 0,
     "message": "Use 0 mm or more.", "stages": SIMULATION_STAGES},
    {"id": "attachment.smoothing_passes", "config": "preprocessing.seam_smoothing_iterations", "kind": "integer", "minimum": 0, "maximum": 100,
     "message": "Use 0 to 100 passes.", "stages": SIMULATION_STAGES},
    {"id": "attachment.smoothing_strength", "config": "preprocessing.seam_smoothing_factor", "kind": "decimal", "minimum": 0, "maximum": 1,
     "message": "Use a strength from 0 to 1.", "stages": SIMULATION_STAGES},
    {"id": "torso.mode", "config": "preprocessing.torso_mode", "kind": "text", "choices": ("off", "geometric", "acoustic"),
     "message": "Choose Off, Geometric or Acoustic.", "stages": SIMULATION_STAGES},
    {"id": "torso.width", "config": "preprocessing.torso_width_mm", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a dimension greater than 0 mm.", "stages": SIMULATION_STAGES},
    {"id": "torso.depth", "config": "preprocessing.torso_depth_mm", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a dimension greater than 0 mm.", "stages": SIMULATION_STAGES},
    {"id": "torso.height", "config": "preprocessing.torso_height_mm", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a dimension greater than 0 mm.", "stages": SIMULATION_STAGES},
    {"id": "acoustic_torso.gain", "config": "acoustic_torso.gain", "kind": "decimal", "minimum": 0,
     "message": "Use a reflection gain of 0 or greater.", "stages": ("postprocessing",)},
    {"id": "acoustic_torso.model_source_distance_m", "config": "acoustic_torso.model_source_distance_m", "kind": "decimal", "exclusive_minimum": 0,
     "message": "Use a positive model source distance in metres.", "stages": ("postprocessing",)},
    {"id": "acoustic_torso.max_angular_gap_deg", "config": "acoustic_torso.max_angular_gap_deg", "kind": "decimal", "exclusive_minimum": 0, "exclusive_maximum": 90,
     "message": "Use an angular gap greater than 0 and less than 90 degrees.", "stages": SIMULATION_STAGES},
    {"id": "acoustic_torso.delay_model", "config": "acoustic_torso.delay_model", "kind": "text", "choices": ('algazi', 'reijniers'),
     "message": "Choose a supported acoustic torso option.", "stages": SIMULATION_STAGES},
    {"id": "acoustic_torso.apply_shadow", "config": "acoustic_torso.apply_shadow", "kind": "text", "choices": ("true", "false"),
     "message": "Choose on or off.", "stages": ("postprocessing",)},
    {"id": "acoustic_torso.normalize_reflection_mix", "config": "acoustic_torso.normalize_reflection_mix", "kind": "text", "choices": ("true", "false"),
     "message": "Choose on or off.", "stages": ("postprocessing",)},
    {"id": "numcalc.parallel_instances", "config": "numcalc.max_instances", "kind": "integer", "unless": "numcalc.automatic_instances", "minimum": 1, "maximum": 1024,
     "message": "Use 1 to 1024 parallel instances.", "stages": ("numcalc",)},
    {"id": "numcalc.cpu_limit", "config": "numcalc.max_cpu_load", "kind": "integer", "unless": "numcalc.automatic_instances", "minimum": 1, "maximum": 100,
     "message": "Use a CPU limit from 1 to 100%.", "stages": ("numcalc",)},
    {"id": "postprocessing.level_offset", "config": "postprocessing.level_offset_db", "kind": "decimal", "when": "postprocessing.normalize",
     "message": "Enter a finite number.", "stages": ("postprocessing",)},
    {"id": "postprocessing.sampling_rate", "config": "postprocessing.sampling_rate", "kind": "integer", "minimum": 10, "multiple_of": 10,
     "when": "postprocessing.resample_hrirs", "message": "Use a positive rate divisible by 10 Hz.", "stages": ("postprocessing",)},
    {"id": "postprocessing.spatial_subdivisions", "config": "postprocessing.spatial_subdivisions", "kind": "integer", "minimum": 0, "maximum": 5,
     "when": "postprocessing.spatial_upsampling", "message": "Choose a subdivision level from 0 to 5.", "stages": ("postprocessing",)},
    {"id": "scan.path", "config": "scan_preparation.scan_path", "kind": "text", "when": "scan.enabled",
     "message": "Choose a full-head scan.", "stages": SCAN_STAGES},
    {"id": "scan.rotation", "config": "scan_preparation.rotation_degrees", "kind": "decimal", "optional": True, "when": "scan.enabled",
     "message": "Enter a finite rotation.", "stages": SCAN_STAGES},
    {"id": "scan.target_edge", "config": "scan_preparation.target_edge_mm", "kind": "decimal", "exclusive_minimum": 0, "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Use a number greater than 0.", "stages": SCAN_STAGES},
    {"id": "scan.left_margin", "config": "scan_preparation.left_margin_mm", "kind": "decimal", "minimum": 0, "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Use 0 or more.", "stages": SCAN_STAGES},
    {"id": "scan.right_margin", "config": "scan_preparation.right_margin_mm", "kind": "decimal", "minimum": 0, "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Use 0 or more.", "stages": SCAN_STAGES},
    {"id": "scan.side_min", "config": "scan_preparation.side_min_mm", "kind": "decimal", "minimum": 0, "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Use 0 or more.", "stages": SCAN_STAGES},
    {"id": "scan.side_max", "config": "scan_preparation.side_max_mm", "kind": "decimal", "exclusive_minimum": 0, "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Use a number greater than 0.", "stages": SCAN_STAGES},
    {"id": "ear_model.method", "config": "ui.ear_model_method", "kind": "text",
     "message": "Choose a parametric ear model method.", "stages": MODEL_STAGES},
)

SWITCHES = (
    {"id": "mesh_grading.skip", "config": "preprocessing.skip_mesh_grading"},
    {"id": "scan.enabled", "config": "scan_preparation.enabled"},
    {"id": "scan.prepare_left", "config": "scan_preparation.prepare_left"},
    {"id": "scan.prepare_right", "config": "scan_preparation.prepare_right"},
    {"id": "scan.whole_head", "config": "scan_preparation.whole_head"},
    {"id": "scan.close_holes", "config": "scan_preparation.close_holes"},
    {"id": "numcalc.automatic_instances", "config": "numcalc.automatic_instances"},
    {"id": "postprocessing.normalize", "config": "postprocessing.normalize"},
    {"id": "postprocessing.resample_hrirs", "config": "postprocessing.resample_hrirs"},
    {"id": "postprocessing.spatial_upsampling", "config": "postprocessing.spatial_upsampling"},
    {"id": "mesh2hrtf.frequency_vector_type", "config": "preprocessing.frequency_vector_type"},
)

FREQUENCY_FIELDS = ("mesh2hrtf.min_frequency", "mesh2hrtf.max_frequency", "mesh2hrtf.frequency_steps")

RELATIONS = (
    {"id": "mesh2hrtf.max_frequency", "kind": "greater", "other": "mesh2hrtf.min_frequency",
     "message": "Max frequency must be greater than min frequency.", "stages": SIMULATION_STAGES},
    {"id": "mesh_grading.max_edge_length", "kind": "at_least", "other": "mesh_grading.min_edge_length",
     "message": "Max edge length must be at least the min edge length.", "stages": SIMULATION_STAGES},
    {"id": "scan.side_max", "kind": "greater", "other": "scan.side_min", "when": "scan.enabled", "unless": "scan.whole_head",
     "message": "Outer crop limit must exceed inner crop limit.", "stages": SCAN_STAGES},
    {"id": "scan.sides", "kind": "any", "fields": ("scan.prepare_left", "scan.prepare_right"), "when": "scan.enabled",
     "message": "Select at least one ear.", "stages": SCAN_STAGES},
)

PARSE_MESSAGES = {"integer": "Enter a whole number.", "decimal": "Enter a finite number."}


def rules() -> dict:
    return {"stages": list(STAGES), "fields": [dict(rule, stages=list(rule["stages"])) for rule in FIELDS],
            "switches": [dict(rule) for rule in SWITCHES],
            "relations": [{key: list(value) if isinstance(value, tuple) else value for key, value in rule.items()} for rule in RELATIONS],
            "parse_messages": PARSE_MESSAGES}


def number(text: str, kind: str) -> float | int | None:
    text = text.strip()
    try:
        value = int(text) if kind == "integer" else float(text)
    except ValueError:
        return None
    return value if math.isfinite(value) else None


def field_message(rule: dict, text: str) -> str | None:
    text = text.strip()
    if not text:
        return None if rule.get("optional") else PARSE_MESSAGES.get(rule["kind"], rule["message"])
    if rule["kind"] == "text":
        return rule["message"] if "choices" in rule and text not in rule["choices"] else None
    value = number(text, rule["kind"])
    if value is None:
        return PARSE_MESSAGES[rule["kind"]]
    if "minimum" in rule and value < rule["minimum"]:
        return rule["message"]
    if "exclusive_minimum" in rule and value <= rule["exclusive_minimum"]:
        return rule["message"]
    if "maximum" in rule and value > rule["maximum"]:
        return rule["message"]
    if "exclusive_maximum" in rule and value >= rule["exclusive_maximum"]:
        return rule["message"]
    if "multiple_of" in rule and value % rule["multiple_of"]:
        return rule["message"]
    return None


def enabled(values: dict[str, str], rule: dict) -> bool:
    def on(switch):
        return values.get(switch, "").strip().lower() == "true"
    return ("when" not in rule or on(rule["when"])) and ("unless" not in rule or not on(rule["unless"]))


def cli_frequency_issues(values: dict[str, str]) -> list[dict]:
    defaults = PreprocessingConfig()
    fallback = (defaults.min_frequency, defaults.max_frequency, defaults.frequency_step_count)
    parsed = [number(values.get(field, str(default)), "integer") for field, default in zip(FREQUENCY_FIELDS, fallback)]
    for field, value in zip(FREQUENCY_FIELDS, parsed):
        if value is None:
            return [{"id": field, "message": "Enter a whole number.", "stages": SIMULATION_STAGES}]
    vector_type = values.get("mesh2hrtf.frequency_vector_type", defaults.frequency_vector_type)
    if vector_type not in ("Num steps", "Step size"):
        return [{"id": "mesh2hrtf.frequency_vector_type", "message": "Use Num steps or Step size.", "stages": SIMULATION_STAGES}]
    error, _ = frequency_plan(*parsed, vector_type)
    return [{"id": "mesh2hrtf.frequency_steps", "message": error, "stages": SIMULATION_STAGES}] if error else []

def issues(values: dict[str, str], stage: str | None = None, *, app_frequencies: bool = True) -> list[dict]:
    found = [] if app_frequencies else cli_frequency_issues(values)
    by_id = {rule["id"]: rule for rule in FIELDS}
    for rule in FIELDS:
        if not app_frequencies and rule["id"] in FREQUENCY_FIELDS:
            continue
        if rule["id"] in values and enabled(values, rule):
            message = field_message(rule, values[rule["id"]])
            if message:
                found.append({"id": rule["id"], "message": message, "stages": rule["stages"]})
    invalid = {issue["id"] for issue in found}
    for rule in RELATIONS:
        if not app_frequencies and rule["id"] in FREQUENCY_FIELDS:
            continue
        if not enabled(values, rule) or not enabled(values, by_id.get(rule["id"], {})):
            continue
        if rule["kind"] == "any":
            if not any(values.get(field, "").strip().lower() == "true" for field in rule["fields"]):
                found.append({"id": rule["id"], "message": rule["message"], "stages": rule["stages"]})
            continue
        if rule["id"] in invalid or rule["other"] in invalid or rule["id"] not in values or rule["other"] not in values:
            continue
        kind = by_id[rule["id"]]["kind"]
        value, other = number(values[rule["id"]], kind), number(values[rule["other"]], kind)
        if value is None or other is None:
            continue
        if (rule["kind"] == "greater" and value <= other) or (rule["kind"] == "at_least" and value < other):
            found.append({"id": rule["id"], "message": rule["message"], "stages": rule["stages"]})
    return [{"id": issue["id"], "message": issue["message"]} for issue in found if stage is None or stage in issue["stages"]]


def field_messages(values: dict[str, str]) -> dict[str, str]:
    by_id = {rule["id"]: rule for rule in FIELDS}
    found = issues(values)
    messages = {}
    for field, text in values.items():
        message = field_message(by_id[field], text) if field in by_id else None
        if message is None:
            related = {rule["id"] for rule in RELATIONS if field in (rule["id"], rule.get("other"), *rule.get("fields", ()))}
            message = next((issue["message"] for issue in found if issue["id"] in related), None)
        if message:
            messages[field] = message
    return messages


def form_values(config: dict) -> dict[str, str]:
    values = {}
    for rule in (*FIELDS, *SWITCHES):
        section, key = rule["config"].split(".")
        mapping = config.get(section)
        if not isinstance(mapping, dict) or key not in mapping:
            continue
        value = mapping[key]
        if isinstance(value, float) and value.is_integer() and rule.get("kind") == "integer":
            value = int(value)
        values[rule["id"]] = "" if value is None else str(value).lower() if isinstance(value, bool) else str(value)
    if not values.get("ear_model.method"):
        manual = (config.get("manual_ppm") or {}).get("enabled")
        inference = config.get("inference") or {}
        values["ear_model.method"] = "manual" if manual else "mesh2ppm" if inference.get("use_predictions_for_preprocessing") or inference.get("enabled") else "none"
    return values


def check(config: dict, stage: str | None = None, *, app_frequencies: bool = False) -> list[dict]:
    if stage is not None and stage not in STAGES:
        raise ValueError("Unknown stage: " + stage)
    return issues(form_values(config), stage, app_frequencies=app_frequencies)


def setting_reset_stage(field: str, old_mode: str, new_mode: str) -> str | None:
    if field == "preprocessing.torso_mode":
        return "postprocessing" if (old_mode, new_mode) == ("acoustic", "off") else "preprocessing"
    if field.startswith("acoustic_torso."):
        if new_mode != "acoustic":
            return None
        return "preprocessing" if field in {"acoustic_torso.delay_model", "acoustic_torso.max_angular_gap_deg"} else "postprocessing"
    if field.startswith("preprocessing.torso_") and new_mode != "geometric":
        return None
    if field in {"scan_preparation.reviewed_left", "scan_preparation.reviewed_right", "paths.edited_left_ear", "paths.edited_right_ear"}:
        return "inference"
    if field.startswith("scan_preparation.") or field in {"paths.left_ear", "paths.right_ear"}:
        return "scan-preparation"
    if field.startswith("inference.") or field == "ui.ear_model_method":
        return "inference"
    if (field.startswith("preprocessing.") and field != "preprocessing.title") or field == "paths.evaluation_grid":
        return "preprocessing"
    if field.startswith("postprocessing."):
        return "postprocessing"
    return None


def setting_reset(command: dict) -> dict:
    if "setting" in command:
        field = command["setting"]
        config = next((rule["config"] for rule in (*FIELDS, *SWITCHES) if rule["id"] == field), field)
        config = {
            "torso.mode": "preprocessing.torso_mode",
            "ear_model.method": "ui.ear_model_method",
            "project.use_bezierppm": "inference.enabled",
            "project.left_ear": "paths.left_ear",
            "project.right_ear": "paths.right_ear",
            "postprocessing.output_folder": "postprocessing.output_sofa_dir",
        }.get(field, config)
        return {"stage": setting_reset_stage(config, command.get("old_mode", "off"), command.get("new_mode", "off"))}
    before, after = command["before"], command["after"]
    old_mode = (before.get("preprocessing") or {}).get("torso_mode", "off")
    new_mode = (after.get("preprocessing") or {}).get("torso_mode", "off")
    affected = []
    for section, values in after.items():
        previous = before.get(section, {})
        for key, value in values.items():
            if previous.get(key) != value:
                stage = setting_reset_stage(f"{section}.{key}", old_mode, new_mode)
                if stage:
                    affected.append(stage)
    return {"stage": min(affected, key=STAGES.index) if affected else None}


def whole_head_issues(config) -> list[dict]:
    if not (config.scan_preparation.enabled and config.scan_preparation.whole_head):
        return []
    found = []
    if config.manual_ppm.enabled or config.inference.use_predictions_for_preprocessing:
        found.append({"id": "ear_model.method", "message": "Turn off the parametric ear model to simulate the whole head.",
                      "stages": ["inference", "preprocessing"]})
    if config.preprocessing.torso_mode == "geometric":
        found.append({"id": "torso.mode", "message": "The geometric torso only fits the generated head. Choose Off or Acoustic to simulate the whole head.",
                      "stages": ["preprocessing"]})
    return found


def missing_microphone(side: str) -> str:
    return f"Place the {side} microphone. The whole head has no automatic position."
