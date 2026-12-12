"""Ear-distance measurement and placement, shared by native apps and preprocessing."""
from __future__ import annotations
import argparse
from pathlib import Path
import json
import math
import networkx as nx
import numpy as np
import trimesh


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


def resolve_geometry(ears, settings, validate=True):
    centers = {side: boundary_y(ear) for side, ear in ears.items() if ear is not None}
    if not centers:
        raise ValueError("Load at least one ear mesh to calculate its distance.")
    distances = {side: abs(center) for side, center in centers.items()}
    mean = float(np.mean(list(distances.values())))
    target = settings.ear_distance
    delta = 0. if target is None else positive(target) - mean
    translations = {}
    for side, center in centers.items():
        distance = distances[side] + delta
        positive(distance, f"{side.title()} ear distance", allow_zero=True)
        distances[side] = distance
        translations[side] = (0., 0. if target is None else (1 if side == "left" else -1) * distance - center, 0.)
    mean = float(np.mean(list(distances.values())))
    if validate:
        positive(mean)
    head_distances = dict(distances)
    offset = settings.ear_lateral_offset_mm
    if offset:
        for side in distances:
            distances[side] = positive(distances[side] + (offset if side == "left" else -offset), f"{side.title()} ear distance")
            translations[side] = (0., translations[side][1] + offset, 0.)
    return {"ear_distance_left": distances.get("left"), "ear_distance_right": distances.get("right"),
            "ear_distance": mean, "head_ear_distances": head_distances, "translations": translations}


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
    head(geometry["head_ear_distances"], folder / "head.stl", radius_factor=settings.head_radius_factor, width_factor=settings.head_width_factor,
         height_factor=settings.head_height_factor, taper_percent=settings.head_taper_percent,
         subdivisions=4, torso_mode="geometric" if settings.torso_mode == "geometric" else "off", torso_width_mm=settings.torso_width_mm,
         torso_depth_mm=settings.torso_depth_mm, torso_height_mm=settings.torso_height_mm)
    result["head"] = str(folder / "head.stl")
    return result


def needs_distance_warning(distance):
    return distance <= 50.


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config")
    parser.add_argument("--left")
    parser.add_argument("--right")
    parser.add_argument("--ear-distance", type=float, help="Mean ear distance from the head centre in mm; preserves the left/right difference.")
    parser.add_argument("--ear-lateral-offset", type=float, default=0.0, help="Shift both ears toward the person's left (+Y) by this many mm.")
    args = parser.parse_args()
    from .Config import PreprocessingConfig, load_config
    if args.config:
        from .RunConfig import preprocessing_input_paths
        config = load_config(args.config)
        left, right = preprocessing_input_paths(config, lambda _: None)
        settings = config.preprocessing
    else:
        left, right = args.left, args.right
        settings = PreprocessingConfig(ear_distance=args.ear_distance, ear_lateral_offset_mm=args.ear_lateral_offset)
    ears = {"left": load_mesh(left, process=True) if left else None, "right": load_mesh(right, process=True) if right else None}
    geometry = resolve_geometry(ears, settings)
    geometry.pop("head_ear_distances")
    print(json.dumps(geometry, allow_nan=False))
