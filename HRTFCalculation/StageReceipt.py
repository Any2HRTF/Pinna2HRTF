import json
import os
from pathlib import Path

from .Config import PipelineConfig
from .FileIdentity import cached_sha256 as sha256, json_digest, write_json
from .SolverProjectFiles import preprocessing_outputs
from .RunConfig import PREPROCESSING_INPUT_RECEIPT, input_paths, predicted_stl, preprocessing_input_signature, validate_preprocessing_inputs

STAGES = ("inference", "preprocessing", "postprocessing")
MESSAGES = {
    "current": "Up to date.",
    "missing-receipt": "Not run yet.",
    "inputs-changed": "Inputs, settings or outputs changed since the last run.",
    "inputs-unavailable": "Inputs or outputs of the last run are missing.",
    "receipt-unreadable": "The stage record can't be read.",
    "spatial-upsampling-stale": "Spatially upsampled HRIRs are missing or out of date.",
}
CHECK_ERRORS = (ValueError, OSError, KeyError, TypeError, AttributeError, IndexError)


class StageNotCurrent(ValueError):
    pass


def receipt_path(config, stage):
    return config.paths.output_dir / f".pinna2hrtf-{stage}-receipt.json"


def inference_signatures(config):
    settings = config.inference.model_dump(mode="json")
    model = sha256(Path(settings.pop("model_config_file")))
    from .Inference.model_runtime import checkpoint_path
    checkpoint = checkpoint_path(settings.pop("model_checkpoint"))
    weights = sha256(checkpoint)
    if checkpoint.name.endswith(".coreml.json"):
        weights = json.loads(checkpoint.read_text())["source_checkpoint_sha256"]
    ears = {}
    for side, ear in zip(("left", "right"), input_paths(config)):
        if ear is not None:
            prediction = predicted_stl(config.paths.output_dir / settings[f"prediction_{side}_folder"], ear.stem)
            if prediction is None:
                raise ValueError(f"Missing {side} prediction")
            ears[side] = [sha256(ear), sha256(prediction)]
    overall = json_digest({"settings": settings, "weights": weights, "model": model, "ears": ears})
    sides = {}
    for side, identity in ears.items():
        other = "right" if side == "left" else "left"
        side_settings = {name: value for name, value in settings.items()
                         if name not in ("enabled", "use_predictions_for_preprocessing") and not name.endswith(f"_{other}_folder")}
        sides[side] = json_digest({"settings": side_settings, "weights": weights, "model": model, "ear": identity})
    return overall, sides


def require_current_inference(config, sides):
    receipt = read_receipt(config, "inference")
    if receipt is None:
        raise StageNotCurrent(f"The {' and '.join(sides)} Mesh2PPM prediction has no inference record from this version of Pinna2HRTF. Run inference again before preprocessing.")
    current = inference_signatures(config)[1]
    recorded = receipt.get("ears") or {}
    stale = [side for side in sides if recorded.get(side) != current.get(side)]
    if stale:
        raise StageNotCurrent(f"The {' and '.join(stale)} Mesh2PPM prediction does not match the current ear mesh, model or inference settings. Run inference again before preprocessing.")


def signature(config, stage):
    if stage == "inference":
        return inference_signatures(config)[0]
    root = config.paths.output_dir
    settings = config.postprocessing.model_dump(mode="json")
    destination = Path(settings.pop("output_sofa_dir"))
    exports = sorted(destination.glob("*.sofa"))
    if not exports:
        raise ValueError("Missing SOFA exports")
    if settings.get("spatial_upsampling"):
        exports.extend(sorted((destination / "Upsampled").glob("HRIR_*/*.sofa")))
        exports.extend(sorted((destination / "Upsampled").glob("HRIR_*/upsampling.json")))
    settings.pop("enabled")
    settings.pop("overwrite")
    result = {"settings": settings, "preprocessing": preprocessing_input_signature(config),
              "exports": {p.relative_to(destination).as_posix(): sha256(p) for p in exports}, "ears": {}}
    if config.preprocessing.torso_mode == "acoustic":
        from .AcousticTorso import export_identity
        result["acoustic_torso"] = export_identity(config)
    for side, ear in zip(("left", "right"), input_paths(config)):
        if ear is not None:
            files = sorted((root / "Projects" / side.title() / "Output2HRTF").glob("*.sofa"))
            if not files:
                raise ValueError(f"Missing {side} SOFA results")
            result["ears"][side] = {p.name: sha256(p) for p in files}
    return json_digest(result)


def preprocessing_outputs_match(config, recorded):
    return all(recorded.get(side) == preprocessing_outputs(config.paths.output_dir / "Projects" / side.title())
               for side, ear in zip(("left", "right"), input_paths(config)) if ear is not None)


def record_preprocessing(config, inputs=None):
    inputs = inputs or preprocessing_input_signature(config)
    outputs = {side: preprocessing_outputs(config.paths.output_dir / "Projects" / side.title()) for side in inputs["ears"]}
    path = config.paths.output_dir / PREPROCESSING_INPUT_RECEIPT
    write_json(path, {**inputs, "outputs": outputs})
    return path


def verdict(reason):
    return {"current": reason == "current", "reason": reason, "message": MESSAGES[reason]}


def checked(check):
    try:
        matches = check()
    except StageNotCurrent:
        return verdict("inputs-changed")
    except CHECK_ERRORS:
        return verdict("inputs-unavailable")
    return verdict("current" if matches else "inputs-changed")


def read_receipt(config, stage):
    try:
        receipt = json.loads(receipt_path(config, stage).read_bytes().decode("utf-8"))
    except (OSError, ValueError):
        return None
    return receipt if isinstance(receipt, dict) and receipt.get("version") == 2 else None


def receipt_status(config, stage):
    if not receipt_path(config, stage).exists():
        return verdict("missing-receipt")
    receipt = read_receipt(config, stage)
    if receipt is None:
        return verdict("receipt-unreadable")
    return checked(lambda: receipt.get("sha256") == signature(config, stage))


def preprocessing_status(config):
    if not (config.paths.output_dir / PREPROCESSING_INPUT_RECEIPT).exists():
        return verdict("missing-receipt")
    return checked(lambda: validate_preprocessing_inputs(config) or True)


def spatial_upsampling_current(config):
    settings = config.postprocessing
    if not settings.spatial_upsampling:
        return True
    from .Postprocessing.spatial_upsampling import dense_name
    root = Path(settings.output_sofa_dir)
    try:
        sources = [path for path in root.iterdir() if path.name.startswith("HRIR_") and path.suffix.lower() == ".sofa"]
    except OSError:
        return False
    if not sources:
        return False
    for source in sources:
        folder = root / "Upsampled" / source.stem
        target = folder / dense_name(settings.spatial_subdivisions)
        try:
            receipt = json.loads((folder / "upsampling.json").read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return False
        if not isinstance(receipt, dict) or receipt.get("method") != "LocaDyn-1948":
            return False
        if not is_number(receipt.get("subdivisions")) or receipt["subdivisions"] != settings.spatial_subdivisions:
            return False
        if not isinstance(receipt.get("normalize"), bool) or receipt["normalize"] != settings.spatial_normalize:
            return False
        if not identity_matches(source, receipt.get("input")) or not identity_matches(target, receipt.get("output")):
            return False
        if not is_sofa_container(target):
            return False
    return True


def is_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def identity_matches(path, identity, tolerance_s=0.001):
    if not isinstance(identity, dict) or not is_number(identity.get("size")) or not is_number(identity.get("mtime")):
        return False
    try:
        info = os.stat(path)
    except OSError:
        return False
    return info.st_size == identity["size"] and abs(info.st_mtime - identity["mtime"]) < tolerance_s


def is_sofa_container(path):
    try:
        with open(path, "rb") as stream:
            head = stream.read(8)
    except OSError:
        return False
    return head == b"\x89HDF\r\n\x1a\n" or (len(head) == 8 and head[:3] == b"CDF" and head[3] in (1, 2, 5))


def config_status(config, stage):
    if stage == "preprocessing":
        return preprocessing_status(config)
    result = receipt_status(config, stage)
    if stage == "postprocessing" and result["current"] and not spatial_upsampling_current(config):
        return verdict("spatial-upsampling-stale")
    return result


def receipt_current(config, stage):
    return config_status(config, stage)["current"]


def stage_status(command):
    return config_status(PipelineConfig.model_validate(command["config"]).resolved(), command["stage"])


def execute(command):
    stage = command["stage"]
    if stage not in STAGES:
        raise ValueError("Unknown receipt stage")
    if command["action"] == "stage-status":
        return stage_status(command)
    config = PipelineConfig.model_validate(command["config"]).resolved()
    if stage == "preprocessing":
        status = stage_status(command)
        if not status["current"]:
            raise StageNotCurrent(f"Preprocessing outputs can't be recorded ({status['reason']}): {status['message']} Run preprocessing again.")
        return {"path": str(record_preprocessing(config))}
    if stage == "inference":
        overall, sides = inference_signatures(config)
        receipt = {"version": 2, "sha256": overall, "ears": sides}
    else:
        receipt = {"version": 2, "sha256": signature(config, stage)}
    write_json(receipt_path(config, stage), receipt)
    return receipt
