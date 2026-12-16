"""Ear-distance measurement and placement, shared by native apps and preprocessing."""
from __future__ import annotations
import argparse
from pathlib import Path
import json
import math
from statistics import fmean
from .Config import DEFAULT_HEAD_RADIUS_FACTOR

TORSO_TOP_Z_MM = -139.6
NECK_RADIUS_FACTOR = 0.77


def load_mesh(path, process=False, merge=True, validate=False):
    """Load a mesh file as one Trimesh; scenes are concatenated.

    merge welds duplicate vertices and drops unreferenced ones. validate
    rejects empty or non-finite geometry.
    """
    import trimesh
    import numpy as np
    mesh = trimesh.load_mesh(path, process=process)
    if isinstance(mesh, trimesh.Scene):
        mesh = trimesh.util.concatenate(tuple(mesh.geometry.values()))
    if merge:
        mesh.merge_vertices()
        mesh.remove_unreferenced_vertices()
    if validate and (not len(mesh.faces) or not np.isfinite(mesh.vertices).all()):
        raise ValueError('The mesh must contain finite, nonempty triangle geometry.')
    return mesh


def boundary_graph(mesh):
    """Return per-edge face counts and the graph of edges used by one face only."""
    import networkx as nx
    import numpy as np
    edges = np.asarray(mesh.edges_sorted)
    if not len(edges):
        return np.zeros(0, dtype=int), nx.Graph()
    unique_edges, counts = np.unique(edges, axis=0, return_counts=True)
    return counts, nx.Graph(unique_edges[counts == 1].tolist())


def boundary(ear):
    entities = ear.outline().entities
    if entities is None or len(entities) == 0:
        raise ValueError("The ear mesh has no attachment boundary. Check the input mesh.")
    return max((entity.discrete(ear.vertices) for entity in entities), key=len)


def boundary_y(ear):
    return fmean(float(point[1]) for point in boundary(ear))


def positive(value, name="Ear distance", allow_zero=False):
    value = float(value)
    if not math.isfinite(value) or value < 0 or (value == 0 and not allow_zero):
        raise ValueError(f"{name} must be finite and {'nonnegative' if allow_zero else 'positive'}, in millimetres.")
    return value


def resolve_head_radius(ear_distance, radius_mm=None, radius_factor=None):
    factor = DEFAULT_HEAD_RADIUS_FACTOR if radius_factor is None else radius_factor
    return positive(ear_distance * factor if radius_mm is None else radius_mm, "Head radius")


def resolve_geometry(ears, settings, validate=True):
    return resolve_measurements({side: boundary_y(ear) for side, ear in ears.items() if ear is not None}, settings, validate)


def resolve_measurements(centers, settings, validate=True):
    if not centers:
        raise ValueError("Load at least one ear mesh to calculate its distance.")
    measured = {side: abs(center) for side, center in centers.items()}
    mean = fmean(measured.values()) if settings.ear_distance is None else positive(settings.ear_distance)
    measured_offset = (measured["left"] - measured["right"]) / 2 if len(measured) == 2 else 0.0
    offset = measured_offset if settings.ear_lateral_offset_mm is None else settings.ear_lateral_offset_mm
    distances = {side: positive(mean + (offset if side == "left" else -offset), f"{side.title()} ear distance", allow_zero=True)
                 for side in centers}
    translations = {side: (0., (1 if side == "left" else -1) * distances[side] - center, 0.)
                    for side, center in centers.items()}
    if validate:
        positive(mean)
    radius = resolve_head_radius(mean, settings.head_radius_mm, settings.head_radius_factor)
    return {"ear_distance_left": distances.get("left"), "ear_distance_right": distances.get("right"),
            "ear_distance": mean, "ear_lateral_offset_mm": offset,
            "neck_diameter_mm": 2 * radius * NECK_RADIUS_FACTOR, "neck_height_above_torso_mm": -TORSO_TOP_Z_MM, "measured_ear_lateral_offset_mm": measured_offset,
            "head_ear_distances": {side: mean for side in centers}, "translations": translations,
            "head_radius_mm": radius, "head_diameter_mm": 2 * radius,
            "head_depth_mm": 2 * radius * settings.head_width_factor, "head_height_mm": 2 * radius * settings.head_height_factor}


def geometry_state(command):
    from .Config import PreprocessingConfig
    from .FileIdentity import json_digest, sha256
    settings = PreprocessingConfig.model_validate(command.get("preprocessing") or {})
    paths = {side: Path(command[side]).resolve() for side in ("left", "right") if command.get(side)}
    sources = {}
    for side, path in paths.items():
        before = path.stat()
        sources[side] = json_digest([str(path), before.st_size, before.st_mtime_ns, sha256(path)])
        after = path.stat()
        if (after.st_size, after.st_mtime_ns, after.st_ino) != (before.st_size, before.st_mtime_ns, before.st_ino):
            raise ValueError("An ear mesh changed during geometry inspection. Try again.")
    previous = command.get("measurement") or {}
    if previous.get("sources") == sources and set(previous.get("centers", {})) == set(sources):
        centers = {side: float(value) for side, value in previous["centers"].items()}
        if not all(math.isfinite(value) for value in centers.values()):
            raise ValueError("Invalid cached ear measurement.")
    else:
        centers = {side: boundary_y(load_mesh(path, process=True)) for side, path in paths.items()}
        for side, path in paths.items():
            stat = path.stat()
            if json_digest([str(path), stat.st_size, stat.st_mtime_ns, sha256(path)]) != sources[side]:
                raise ValueError("An ear mesh changed during geometry inspection. Try again.")
    result = resolve_measurements(centers, settings)
    result["measurement"] = {"sources": sources, "centers": centers}
    shape = {"radius": round(result["head_radius_mm"], 9), "width": round(settings.head_width_factor, 9),
             "height": round(settings.head_height_factor, 9), "taper": round(settings.head_taper_percent, 9),
             "geometric_torso": settings.torso_mode == "geometric"}
    if shape["geometric_torso"]:
        shape["torso"] = [round(value, 9) for value in (settings.torso_width_mm, settings.torso_depth_mm, settings.torso_height_mm)]
    result["shape_key"] = json_digest(shape)
    result["ear_keys"] = {side: json_digest([sources[side], [round(value, 9) for value in result["translations"][side]]]) for side in sources}
    result["preview_key"] = json_digest([result["shape_key"], result["ear_keys"]])
    result.pop("head_ear_distances")
    return result


def head_preview(command):
    from .Config import PreprocessingConfig
    from .SettingsRules import check
    found = check({"preprocessing": command.get("preprocessing") or {}})
    if found:
        raise ValueError(found[0]["message"])
    settings = PreprocessingConfig.model_validate(command.get("preprocessing") or {})
    geometry = geometry_state(command)
    if command.get("expected_preview_key") and command["expected_preview_key"] != geometry["preview_key"]:
        raise ValueError("Ear geometry changed while preparing the preview. Try again.")
    folder = Path(command["folder"])
    folder.mkdir(parents=True, exist_ok=True)
    previous = command.get("previous") or {}
    shape_changed = previous.get("shape_key") != geometry["shape_key"]
    result = {"shape_key": geometry["shape_key"], "preview_key": geometry["preview_key"]}
    for side, key in geometry["ear_keys"].items():
        result[side + "_key"] = key
        if (previous.get("ear_keys") or {}).get(side) != key:
            ear = load_mesh(command[side], process=True)
            ear.apply_translation(geometry["translations"][side])
            ear.export(folder / f"{side}.stl")
            result[side] = str(folder / f"{side}.stl")
    if shape_changed:
        from .Preprocessing.src.create_head import head
        head({side: geometry["ear_distance"] for side in geometry["ear_keys"]}, folder / "head.stl",
             radius_mm=geometry["head_radius_mm"], width_factor=settings.head_width_factor,
             height_factor=settings.head_height_factor, taper_percent=settings.head_taper_percent,
             subdivisions=4, torso_mode="geometric" if settings.torso_mode == "geometric" else "off",
             torso_width_mm=settings.torso_width_mm, torso_depth_mm=settings.torso_depth_mm, torso_height_mm=settings.torso_height_mm)
        result["head"] = str(folder / "head.stl")
    from .FileIdentity import json_digest, sha256
    for side, expected in geometry["measurement"]["sources"].items():
        path = Path(command[side]).resolve()
        stat = path.stat()
        if json_digest([str(path), stat.st_size, stat.st_mtime_ns, sha256(path)]) != expected:
            raise ValueError("An ear mesh changed while preparing the preview. Try again.")
    return result


def serve():
    import os
    import sys
    sys.stdout.flush()
    reply = os.fdopen(os.dup(1), "w", encoding="utf-8", buffering=1)
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    with reply:
        for line in sys.stdin:
            try:
                request = json.loads(line)
                action = request.get("action")
                if action == "shutdown":
                    return
                if action not in ("geometry-state", "head-preview"):
                    raise ValueError("Unknown geometry operation.")
                result = {"geometry-state": geometry_state, "head-preview": head_preview}[action](request)
                response = json.dumps(result, allow_nan=False)
            except Exception as error:
                response = json.dumps({"error": str(error) or type(error).__name__, "error_type": type(error).__name__})
            reply.write(response + "\n")
            reply.flush()


def needs_distance_warning(distance):
    return distance <= 50.


def main():
    from .Config import PreprocessingConfig, load_config
    defaults = PreprocessingConfig()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state-json", action="store_true", help="Read a geometry request from stdin and reuse validated source measurements.")
    parser.add_argument("--config")
    parser.add_argument("--left")
    parser.add_argument("--right")
    parser.add_argument("--ear-distance", type=float, help="Average ear distance from the head centre in mm; preserves the left/right difference.")
    parser.add_argument("--ear-lateral-offset", type=float, default=defaults.ear_lateral_offset_mm, help="Resulting lateral ear offset in mm, positive toward the person's left (+Y). Omit to measure from both ear meshes; 0 centres the ears.")
    parser.add_argument("--head-radius", type=float, help="Head radius in mm. Omit to use 1.01 times the ear distance.")
    parser.add_argument("--head-radius-factor", type=float, help=argparse.SUPPRESS)
    parser.add_argument("--head-width-factor", type=float, default=defaults.head_width_factor,
                        help="Scales the head radius in the front-to-back direction. Default: 1.39.")
    parser.add_argument("--head-height-factor", type=float, default=defaults.head_height_factor,
                        help="Scales the head radius in the vertical direction. Default: 1.5.")
    args = parser.parse_args()
    if args.state_json:
        import sys
        print(json.dumps(geometry_state(json.load(sys.stdin)), allow_nan=False))
        return
    if args.config:
        from .RunConfig import preprocessing_input_paths
        config = load_config(args.config)
        left, right = preprocessing_input_paths(config, lambda _: None)
        settings = config.preprocessing
    else:
        left, right = args.left, args.right
        settings = PreprocessingConfig(ear_distance=args.ear_distance, ear_lateral_offset_mm=args.ear_lateral_offset,
                                       head_radius_mm=args.head_radius, head_radius_factor=args.head_radius_factor,
                                       head_width_factor=args.head_width_factor, head_height_factor=args.head_height_factor)
    ears = {"left": load_mesh(left, process=True) if left else None, "right": load_mesh(right, process=True) if right else None}
    geometry = resolve_geometry(ears, settings)
    geometry.pop("head_ear_distances")
    print(json.dumps(geometry, allow_nan=False))
