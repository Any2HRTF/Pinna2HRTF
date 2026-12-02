import json
import shutil
import tempfile
from pathlib import Path

from ..Config import evaluation_grid_path
from ..FileIdentity import json_digest, sha256


GRID_FILES = ("Nodes.txt", "Elements.txt", "torso_grid_manifest.json")


def digest(path):
    path = Path(path)
    if path.is_symlink() or not path.is_file():
        raise ValueError(f"Expected an unchanged regular file: {path}")
    return sha256(path)


def algorithm_identity(names):
    return {name: digest(Path(__file__).parent / name) for name in names}


def setup_spec(config):
    grid = evaluation_grid_path(config)
    settings = config.acoustic_torso
    return {"version": 1, "source": {name: digest(grid / name) for name in ("Nodes.txt", "Elements.txt")},
            "parameters": {"max_angular_gap_deg": settings.max_angular_gap_deg},
            "algorithm": algorithm_identity(("grid_workflow.py", "torso_reflection_model.py"))}


def grid_path(config):
    key = json_digest(setup_spec(config))
    root = config.paths.output_dir.resolve()
    destination = root / "Intermediates/AcousticTorsoGrids" / key
    if not destination.resolve().is_relative_to(root) or any(p.is_symlink() for p in (destination, *destination.parents) if p != root and p.is_relative_to(root)):
        raise ValueError("Acoustic torso grid output must stay inside the project without symbolic links.")
    return destination


def validate_grid(config):
    grid = grid_path(config)
    receipt_path = grid / "pinna_torso_grid.json"
    if not receipt_path.exists():
        raise ValueError("Run Simulation setup first: the prepared acoustic torso grid is missing.")
    try:
        digest(receipt_path)
        receipt = json.loads(receipt_path.read_text(encoding="utf-8"))
    except FileNotFoundError as error:
        raise ValueError("Run Simulation setup first: the prepared acoustic torso grid is missing.") from error
    expected_files = {*GRID_FILES, "requested/Nodes.txt", "requested/Elements.txt"}
    if set(receipt.get("files", {})) != expected_files:
        raise ValueError("The acoustic torso grid receipt is incomplete. Run Simulation setup again.")
    if receipt["setup"] != setup_spec(config):
        raise ValueError("Acoustic torso grid settings changed. Run Simulation setup again.")
    for name, expected in receipt["files"].items():
        if digest(grid / name) != expected:
            raise ValueError("The prepared acoustic torso grid was modified. Restore it or run Simulation setup with a new grid.")
    return grid


def grid_covers_reflections(config):
    import numpy as np
    from .grid_workflow import _angular_gaps, _query_directions, _reference_coverage, _unit

    nodes = np.loadtxt(evaluation_grid_path(config) / "Nodes.txt", skiprows=1, ndmin=2)
    if nodes.ndim != 2 or nodes.shape[1] != 4 or len(nodes) == 0 or not np.isfinite(nodes).all():
        raise ValueError("Invalid evaluation grid nodes")
    xyz = nodes[:, 1:]
    radii = np.linalg.norm(xyz, axis=1)
    if np.any(radii <= 0) or not np.allclose(radii, radii[0], rtol=0, atol=1e-6):
        raise ValueError("Evaluation grid must have one spherical radius")
    directions = _unit(xyz)
    target = _reference_coverage(directions, config.acoustic_torso.max_angular_gap_deg)["target_gap_deg"]
    return bool(np.all(_angular_gaps(_query_directions(directions), directions) <= target + 1e-9))


def uses_requested_grid(config, grid):
    requested = evaluation_grid_path(config)
    return all(digest(grid / name) == digest(requested / name) for name in ("Nodes.txt", "Elements.txt"))


def prepare_grid(config, logger=print):
    from .grid_workflow import extend_grid
    spec = setup_spec(config)
    destination = grid_path(config)
    if destination.exists():
        return validate_grid(config)
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".torso-grid-", dir=destination.parent) as temporary:
        staging = Path(temporary)
        requested = staging / "requested"
        requested.mkdir()
        for name in ("Nodes.txt", "Elements.txt"):
            shutil.copy2(evaluation_grid_path(config) / name, requested / name)
            if digest(requested / name) != spec["source"][name]:
                raise ValueError("Evaluation grid changed during acoustic torso preparation.")
        grid = staging / "grid"
        manifest = extend_grid(requested, grid, **spec["parameters"])
        shutil.copytree(requested, grid / "requested")
        files = (*GRID_FILES, "requested/Nodes.txt", "requested/Elements.txt")
        receipt = {"setup": spec, "files": {name: digest(grid / name) for name in files}}
        (grid / "pinna_torso_grid.json").write_text(json.dumps(receipt, indent=2, allow_nan=False) + "\n", encoding="utf-8")
        if setup_spec(config) != spec:
            raise ValueError("Evaluation grid changed during acoustic torso preparation.")
        if destination.exists():
            return validate_grid(config)
        grid.rename(destination)
    logger(f"Acoustic torso grid: {len(manifest['original_node_ids'])} output directions, {len(manifest['added_node_ids'])} helper directions")
    return destination


def export_identity(config):
    return {"parameters": config.acoustic_torso.model_dump(mode="json"),
            "algorithm": algorithm_identity(("__init__.py", "apply_torso.py", "sofa_subset.py", "torso_reflection_model.py", "grid_workflow.py"))}


def process_exports(config, output_dir, logger=print):
    from netCDF4 import Dataset
    from .apply_torso import add_torso_reflection_to_sofa
    from .grid_workflow import trim_to_original_grid
    grid = validate_grid(config)
    settings = config.acoustic_torso
    raw = sorted(Path(output_dir).glob("*.sofa"))
    fir = []
    for path in raw:
        with Dataset(path) as sofa:
            kind = sofa.getncattr("DataType")
            if kind == "FIR":
                fir.append(path)
            elif kind != "TF":
                raise ValueError(f"Unsupported acoustic torso export data type: {kind}")
    if not fir:
        raise ValueError("Acoustic torso modelling requires HRIR output. Enable preprocessing.compute_hrirs.")
    for path in fir:
        logger(f"Applying acoustic torso reflection and shadow to {path.name}")
        corrected = add_torso_reflection_to_sofa(path, g_t=settings.gain,
            delay_model=settings.delay_model, model_source_distance_m=settings.model_source_distance_m,
            apply_shadow=settings.apply_shadow, normalize_reflection_mix=settings.normalize_reflection_mix,
            augmented_grid=grid)
        trimmed = trim_to_original_grid(corrected, grid)
        target = path.with_name(path.stem.replace(grid.name, evaluation_grid_path(config).name) + "_acTorso.sofa")
        if target == corrected:
            trimmed.replace(target)
        else:
            if target.exists():
                raise FileExistsError(target)
            trimmed.rename(target)
            corrected.unlink()
    for path in raw:
        path.unlink()


def mark_geometric_exports(folder):
    from netCDF4 import Dataset
    for path in Path(folder).glob("*.sofa"):
        with Dataset(path, "a") as sofa:
            sofa.setncattr("Pinna2HRTF_TorsoModel", "geometric")


def grid_status(command):
    from ..Config import PipelineConfig
    config = PipelineConfig.model_validate(command["config"])
    if config.preprocessing.torso_mode != "acoustic":
        return {"enabled": False, "prepared": False, "message": "Acoustic torso modelling is off."}
    export_hint = "The acoustic torso model is applied during SOFA export."
    if config.paths.output_dir is None:
        return {"enabled": True, "prepared": False, "message": "Choose a save location before preparing the grid. " + export_hint}
    config = config.resolved()
    try:
        grid = validate_grid(config)
        manifest = json.loads((grid / "torso_grid_manifest.json").read_text(encoding="utf-8"))
        requested = len(manifest["original_node_ids"])
        helpers = len(manifest["added_node_ids"])
        return {"enabled": True, "prepared": True, "requested_directions": requested,
                "helper_directions": helpers, "simulation_directions": requested + helpers,
                "message": f"{requested} output directions · {requested + helpers} simulation directions. {export_hint}"}
    except (OSError, ValueError, KeyError) as error:
        return {"enabled": True, "prepared": False, "message": "Simulation setup checks the evaluation grid and adds directions if needed for torso reflections. " + export_hint,
                "detail": str(error)}


def execute(command):
    action = command["action"]
    if action == "status":
        return grid_status(command)
    if action == "extend-grid":
        from .grid_workflow import extend_grid
        from ..Config import AcousticTorsoConfig
        settings = AcousticTorsoConfig.model_validate(command.get("settings", {}))
        return extend_grid(command["source_grid"], command["output_grid"],
            max_angular_gap_deg=settings.max_angular_gap_deg)
    if action == "trim":
        from .grid_workflow import trim_to_original_grid
        return {"path": str(trim_to_original_grid(command["path"], command["augmented_grid"], overwrite=command.get("overwrite", False)))}
    if action == "apply":
        from .apply_torso import add_torso_reflection_to_sofa
        from ..Config import AcousticTorsoConfig
        settings = AcousticTorsoConfig.model_validate(command.get("settings", {}))
        return {"path": str(add_torso_reflection_to_sofa(command["path"], g_t=settings.gain,
            max_angular_distance_deg=None if command.get("augmented_grid") else settings.max_angular_gap_deg,
            delay_model=settings.delay_model, model_source_distance_m=settings.model_source_distance_m,
            apply_shadow=settings.apply_shadow, normalize_reflection_mix=settings.normalize_reflection_mix,
            augmented_grid=command.get("augmented_grid"), overwrite=command.get("overwrite", False)))}
    if action == "prepare-grid":
        from ..Config import load_config
        from ..Outputs import stage_outputs
        config = load_config(command["config"])
        if config.preprocessing.torso_mode != "acoustic":
            raise ValueError("Select preprocessing.torso_mode: acoustic first.")
        with stage_outputs(config, "preprocessing", False):
            grid = prepare_grid(config)
        return {"path": str(grid), "manifest": json.loads((grid / "torso_grid_manifest.json").read_text(encoding="utf-8"))}
    raise ValueError("Unknown acoustic torso action: " + str(action))
