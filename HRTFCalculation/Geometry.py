"""Ear-distance measurement and placement, shared by native apps and preprocessing."""
from __future__ import annotations
import argparse
from pathlib import Path
import json
import math
import networkx as nx
import numpy as np
import trimesh
from .Config import DEFAULT_HEAD_RADIUS_FACTOR

TORSO_TOP_Z_MM = -139.6
NECK_RADIUS_FACTOR = 0.77


def load_mesh(path, process=False, merge=True, validate=False):
    """Load a mesh file as one Trimesh; scenes are concatenated.

    merge welds duplicate vertices and drops unreferenced ones. validate
    rejects empty or non-finite geometry.
    """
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
    return float(np.mean(boundary(ear), axis=0)[1])


def positive(value, name="Ear distance", allow_zero=False):
    value = float(value)
    if not math.isfinite(value) or value < 0 or (value == 0 and not allow_zero):
        raise ValueError(f"{name} must be finite and {'nonnegative' if allow_zero else 'positive'}, in millimetres.")
    return value


def resolve_head_radius(ear_distance, radius_mm=None, radius_factor=None):
    factor = DEFAULT_HEAD_RADIUS_FACTOR if radius_factor is None else radius_factor
    return positive(ear_distance * factor if radius_mm is None else radius_mm, "Head radius")


def resolve_geometry(ears, settings, validate=True):
    centers = {side: boundary_y(ear) for side, ear in ears.items() if ear is not None}
    if not centers:
        raise ValueError("Load at least one ear mesh to calculate its distance.")
    measured = {side: abs(center) for side, center in centers.items()}
    mean = float(np.mean(list(measured.values()))) if settings.ear_distance is None else positive(settings.ear_distance)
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


def head_preview(command):
    import trimesh
    from .Config import PreprocessingConfig
    from .Preprocessing.src.create_head import head
    from .SettingsRules import check
    found = check({"preprocessing": command.get("preprocessing") or {}})
    if found:
        raise ValueError(found[0]["message"])
    settings = PreprocessingConfig.model_validate(command.get("preprocessing") or {})
    ears = {side: trimesh.load(command[side], force="mesh") if command.get(side) else None for side in ("left", "right")}
    geometry = resolve_geometry(ears, settings)
    folder = Path(command["folder"])
    folder.mkdir(parents=True, exist_ok=True)
    result = {}
    for side, ear in ears.items():
        if ear is None:
            continue
        ear.apply_translation(geometry["translations"][side])
        ear.export(folder / f"{side}.stl")
        result[side] = str(folder / f"{side}.stl")
    head(geometry["head_ear_distances"], folder / "head.stl", radius_mm=geometry["head_radius_mm"], width_factor=settings.head_width_factor,
         height_factor=settings.head_height_factor, taper_percent=settings.head_taper_percent,
         subdivisions=4, torso_mode="geometric" if settings.torso_mode == "geometric" else "off", torso_width_mm=settings.torso_width_mm,
         torso_depth_mm=settings.torso_depth_mm, torso_height_mm=settings.torso_height_mm)
    result["head"] = str(folder / "head.stl")
    return result


def needs_distance_warning(distance):
    return distance <= 50.


def main():
    from .Config import PreprocessingConfig, load_config
    defaults = PreprocessingConfig()
    parser = argparse.ArgumentParser(description=__doc__)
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
