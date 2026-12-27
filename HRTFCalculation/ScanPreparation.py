"""Full-head scan preparation ported from EvaPPM Scripts/_support/prepare_meshes.py.

Geometry follows the archived crop/remesh/Screened Poisson/boundary method.
Crop rotations are explicit per project; there is no subject-name calibration.
"""
from pathlib import Path
from .LiveEvents import emit_live_event
from .FileIdentity import cached_sha256, sha256, file_identity, write_json
from .Geometry import boundary_graph, load_mesh
from .MeshEditing import ALIGNMENT_METHOD
import json
import shutil
import tempfile
import uuid
import sys
import numpy as np
import networkx as nx
import trimesh

TARGET_FACES = 150_000
POISSON = dict(depth=7, fulldepth=5, scale=1.1, samplespernode=3.0,
               pointweight=1.0, iters=8, threads=1)


def _meshlab():
    if sys.platform == "win32":
        import bpy
    import pymeshlab
    return pymeshlab


def _meshset(mesh, **arrays):
    ml = _meshlab()
    ms = ml.MeshSet()
    ms.add_mesh(ml.Mesh(vertex_matrix=np.asarray(mesh.vertices), face_matrix=np.asarray(mesh.faces), **arrays))
    return ml, ms


def _current_mesh(ms):
    current = ms.current_mesh()
    return trimesh.Trimesh(vertices=current.vertex_matrix().copy(), faces=current.face_matrix().copy(), process=True)


def _largest(mesh, message):
    components = mesh.split(only_watertight=False, repair=False)
    if not len(components):
        raise ValueError(message)
    return max(components, key=lambda item: len(item.faces))


def z_rotation(degrees):
    """Homogeneous rotation about +Z by degrees."""
    angle = np.deg2rad(degrees)
    transform = np.eye(4)
    transform[:3, :3] = np.array(
        [[np.cos(angle), -np.sin(angle), 0],
         [np.sin(angle), np.cos(angle), 0], [0, 0, 1]], dtype=float
    )
    return transform


def mesh_metrics(mesh):
    _, graph = boundary_graph(mesh)
    return {
        "vertices": int(len(mesh.vertices)),
        "faces": int(len(mesh.faces)),
        "bounds_mm": np.asarray(mesh.bounds).tolist(),
        "components": int(len(mesh.split(only_watertight=False, repair=False))),
        "watertight": bool(mesh.is_watertight),
        "winding_consistent": bool(mesh.is_winding_consistent),
        "finite": bool(np.isfinite(mesh.vertices).all()),
        "positive_volume": bool(mesh.volume > 0),
        "euler_number": int(mesh.euler_number),
        "boundary_edges": int(graph.number_of_edges()),
        "boundary_components": int(nx.number_connected_components(graph)),
    }


def boundary_loop_sizes(mesh):
    _, graph = boundary_graph(mesh)
    return sorted((len(component) for component in nx.connected_components(graph)), reverse=True)


def cap_boundaries(mesh, keep_largest=True):
    """Fan-cap residual loops, optionally preserving the largest one."""
    _, graph = boundary_graph(mesh)
    loops = sorted(nx.connected_components(graph), key=len, reverse=True)[int(keep_largest):]
    if not loops:
        return mesh
    vertices = np.asarray(mesh.vertices).tolist()
    faces = np.asarray(mesh.faces).tolist()
    directed = {
        (int(face[index]), int(face[(index + 1) % 3]))
        for face in np.asarray(mesh.faces)
        for index in range(3)
    }
    for component in loops:
        subgraph = graph.subgraph(component)
        cycles = nx.cycle_basis(subgraph)
        cycle_edges = {
            tuple(sorted((cycle[index], cycle[(index + 1) % len(cycle)])))
            for cycle in cycles
            for index in range(len(cycle))
        }
        subgraph_edges = {tuple(sorted(edge)) for edge in subgraph.edges}
        if cycle_edges != subgraph_edges:
            raise ValueError("Residual boundary contains an open branch")
        for ordered in cycles:
            center_index = len(vertices)
            vertices.append(np.asarray(mesh.vertices)[ordered].mean(axis=0).tolist())
            for index, first in enumerate(ordered):
                second = ordered[(index + 1) % len(ordered)]
                if (first, second) in directed:
                    faces.append([second, first, center_index])
                else:
                    faces.append([first, second, center_index])
    result = trimesh.Trimesh(
        vertices=np.asarray(vertices, dtype=float),
        faces=np.asarray(faces, dtype=int),
        process=False,
    )
    result.remove_unreferenced_vertices()
    result.fix_normals()
    return result


def close_boundaries(mesh, keep_largest=True):
    """Use MeshLab to close every boundary, optionally preserving the largest one."""
    sizes = boundary_loop_sizes(mesh)[int(keep_largest):]
    if not sizes:
        return mesh
    _, ms = _meshset(mesh)
    ms.meshing_close_holes(
        maxholesize=int(sizes[0]), selfintersection=False, refinehole=False
    )
    ms.meshing_repair_non_manifold_edges(method=0)
    ms.meshing_repair_non_manifold_vertices(vertdispratio=0.0)
    ms.meshing_remove_unreferenced_vertices()
    result = _largest(_current_mesh(ms), "Hole closing produced no connected surface")
    result.fill_holes()
    result = cap_boundaries(result, keep_largest)
    result.fix_normals()
    return result


def attachment_boundary_is_simple(mesh):
    _, graph = boundary_graph(mesh)
    if not graph.number_of_nodes():
        return False
    outer = max(nx.connected_components(graph), key=len)
    return all(graph.degree(vertex) == 2 for vertex in outer)


def regularize_surface(mesh, target_edge_mm):
    """Regularize triangles near an inset cut for the native HRTF grader."""
    ml, ms = _meshset(mesh)
    ms.meshing_isotropic_explicit_remeshing(
        iterations=6,
        adaptive=False,
        targetlen=ml.PureValue(target_edge_mm),
        checksurfdist=True,
    )
    result = _largest(_current_mesh(ms), "Final regularization produced no connected surface")
    result.fix_normals()
    return result


def clip_polygon_to_plane(points, normal, origin):
    result = []
    distances = [float(np.dot(point - origin, normal)) for point in points]
    for index, current in enumerate(points):
        previous = points[index - 1]
        current_distance = distances[index]
        previous_distance = distances[index - 1]
        current_inside = current_distance >= -1e-9
        previous_inside = previous_distance >= -1e-9
        if current_inside != previous_inside:
            t = previous_distance / (previous_distance - current_distance)
            result.append(previous + t * (current - previous))
        if current_inside:
            result.append(current)
    return result


def clip_mesh_to_plane(mesh, normal, origin):
    vertices = np.asarray(mesh.vertices, dtype=float)
    faces = np.asarray(mesh.faces, dtype=int)
    inside = np.dot(vertices - origin, normal)[faces] >= -1e-9
    kept = inside.all(axis=1)
    new_vertices, new_faces, sources = [], [], []
    for source in np.flatnonzero(inside.any(axis=1) & ~kept):
        clipped = clip_polygon_to_plane(vertices[faces[source]], normal, origin)
        first = len(vertices) + len(new_vertices)
        if len(clipped) < 3:
            continue
        new_vertices.extend(clipped)
        for index in range(1, len(clipped) - 1):
            new_faces.append([first, first + index, first + index + 1])
            sources.append(source)
    order = np.argsort(np.concatenate([np.flatnonzero(kept), np.asarray(sources, dtype=int)]), kind="stable")
    clipped_mesh = trimesh.Trimesh(
        vertices=np.concatenate([vertices, np.reshape(new_vertices, (-1, 3))]),
        faces=np.concatenate([faces[kept], np.asarray(new_faces, dtype=int).reshape(-1, 3)])[order],
        process=False,
    )
    clipped_mesh.remove_unreferenced_vertices()
    return clipped_mesh


def lateral_centring(config):
    receipt_path = config.paths.output_dir / "MeshEdits" / "AlignedScan.json"
    try:
        receipt = json.loads(receipt_path.read_text())
        aligned = receipt.get("kind") == "alignment" and receipt.get("output_sha256") == cached_sha256(Path(config.scan_preparation.scan_path))
        methods = [operation.get("alignment_method") for operation in receipt.get("operations", []) if operation.get("action") == "align"]
    except (OSError, ValueError, AttributeError, TypeError):
        return "bounding_box"
    return "aligned_origin" if aligned and methods and methods[-1] == ALIGNMENT_METHOD else "bounding_box"


def rotated_scan(path, degrees, centring):
    mesh = load_mesh(path)
    mesh.apply_transform(z_rotation(degrees))
    if centring == "bounding_box":
        mesh.apply_translation([0.0, -float((mesh.bounds[0, 1] + mesh.bounds[1, 1]) / 2), 0.0])
    return mesh


def cut_planes(side, settings):
    sign = 1 if side == "left" else -1
    margin = settings.left_margin_mm if side == "left" else settings.right_margin_mm
    planes = [
        (np.asarray([0.0, sign, 0.0]), np.asarray([0.0, sign * (settings.side_min_mm - margin), 0.0])),
        (np.asarray([0.0, -sign, 0.0]), np.asarray([0.0, sign * (settings.side_max_mm + margin), 0.0])),
    ]
    polygon = np.asarray(settings.crop_polygon_xz, dtype=float)
    polygon_center = polygon.mean(axis=0)
    center_3d = np.asarray([polygon_center[0], 0.0, polygon_center[1]])
    for index in range(len(polygon)):
        start = polygon[index]
        end = polygon[(index + 1) % len(polygon)]
        direction = end - start
        normal = np.asarray([-direction[1], 0.0, direction[0]], dtype=float)
        origin = np.asarray([start[0], 0.0, start[1]], dtype=float)
        if np.dot(center_3d - origin, normal) < 0:
            normal *= -1.0
        origin -= normal / np.linalg.norm(normal) * margin
        planes.append((normal, origin))
    return planes


def cut_side(mesh, side, settings):
    cut = mesh.copy()
    for normal, origin in cut_planes(side, settings):
        if len(cut.faces) == 0:
            break
        cut = clip_mesh_to_plane(cut, normal, origin)
    if not len(cut.faces):
        raise ValueError(f"{side} crop is empty")
    cut.merge_vertices()
    cut.remove_unreferenced_vertices()
    return cut


def remesh(cut, output, rotation_degrees, target_edge_mm):
    ml = _meshlab()
    output.parent.mkdir(parents=True, exist_ok=True)
    cut.apply_transform(z_rotation(-rotation_degrees))
    temp = output.with_suffix(".cut.tmp.stl")
    cut.export(temp)
    try:
        ms = ml.MeshSet()
        ms.load_new_mesh(str(temp))
        ms.meshing_remove_duplicate_faces()
        ms.meshing_remove_duplicate_vertices()
        ms.meshing_remove_unreferenced_vertices()
        ms.meshing_merge_close_vertices(threshold=ml.PercentageValue(0.05))
        ms.meshing_remove_duplicate_faces()
        ms.meshing_remove_duplicate_vertices()
        ms.meshing_remove_unreferenced_vertices()
        ms.meshing_remove_connected_component_by_face_number(mincomponentsize=60, removeunref=True)
        ms.meshing_remove_unreferenced_vertices()
        ms.meshing_isotropic_explicit_remeshing(
            iterations=6, adaptive=False, targetlen=ml.PureValue(target_edge_mm),
            checksurfdist=True,
        )
        if ms.current_mesh().face_number() > TARGET_FACES:
            ms.meshing_decimation_quadric_edge_collapse(
                targetfacenum=TARGET_FACES, preserveboundary=True, boundaryweight=8.0,
                preservenormal=True, optimalplacement=True, autoclean=True,
            )
        ms.save_current_mesh(str(output))
        result = _largest(load_mesh(output, process=True), "Remeshing produced no connected surface")
        result.fix_normals()
        result.export(output)
        return result
    finally:
        temp.unlink(missing_ok=True)


def screened_poisson(mesh, output):
    output.parent.mkdir(parents=True, exist_ok=True)
    mesh.fix_normals(multibody=True)
    _, ms = _meshset(mesh, v_normals_matrix=np.asarray(mesh.vertex_normals))
    ms.generate_surface_reconstruction_screened_poisson(preclean=True, **POISSON)
    result = _current_mesh(ms)
    result.fix_normals(multibody=True)
    result.export(output)
    return result


def restore_attachment_boundary(poisson, planes, rotation_degrees, output, target_edge_mm):
    """Trim Poisson's exterior domain and restore the pinna/head cut boundary."""
    poisson.apply_transform(z_rotation(rotation_degrees))
    vertices = np.asarray(poisson.vertices)
    faces = np.asarray(poisson.faces)
    trimmed = None
    crop_offset_mm = None
    for candidate_offset in (0.0, 0.2, 0.5, 1.0, 1.5):
        keep = np.ones(len(faces), dtype=bool)
        for normal, origin in planes:
            unit_normal = normal / np.linalg.norm(normal)
            shifted_origin = origin + candidate_offset * unit_normal
            keep &= np.all(
                np.dot(vertices[faces] - shifted_origin, normal) >= 0.0, axis=1
            )
        if not np.any(keep):
            continue
        candidate = poisson.submesh(
            [np.flatnonzero(keep)], append=True, repair=False
        )
        candidate.remove_unreferenced_vertices()
        candidate.merge_vertices()
        components = candidate.split(only_watertight=False, repair=False)
        if not len(components):
            continue
        candidate = max(components, key=lambda item: len(item.faces))
        if attachment_boundary_is_simple(candidate):
            trimmed = candidate
            crop_offset_mm = candidate_offset
            break
    if trimmed is None:
        raise ValueError("Could not restore a simple Pinna2HRTF attachment boundary")
    trimmed.fix_normals()
    trimmed = close_boundaries(trimmed)
    if crop_offset_mm > 0:
        trimmed = regularize_surface(trimmed, target_edge_mm)
    if trimmed.volume < 0:
        trimmed.invert()
    output.parent.mkdir(parents=True, exist_ok=True)
    trimmed.export(output.with_suffix(".ply"))
    trimmed.export(output)
    verified = load_mesh(output, process=True)
    components = verified.split(only_watertight=False, repair=False)
    if len(components) > 1:
        components = sorted(components, key=lambda item: len(item.faces), reverse=True)
        stray_faces = sum(len(item.faces) for item in components[1:])
        if stray_faces <= max(10, int(len(components[0].faces) * 0.001)):
            verified = components[0]
            verified.fix_normals()
            verified.export(output.with_suffix(".ply"))
            verified.export(output)
            verified = load_mesh(output, process=True)
    checks = mesh_metrics(verified)
    if not all(checks[k] for k in ("winding_consistent", "finite", "positive_volume")):
        raise ValueError(f"Final ear topology failed: {checks}")
    if checks["components"] != 1:
        raise ValueError(f"Final ear has {checks['components']} connected components")
    if checks["boundary_components"] != 1:
        raise ValueError(
            f"Final ear needs exactly one Pinna2HRTF attachment boundary, found "
            f"{checks['boundary_components']}: {checks}"
        )
    if not attachment_boundary_is_simple(verified):
        raise ValueError("Final Pinna2HRTF attachment boundary is self-touching")
    return verified, crop_offset_mm


MINIMUM_HEAD_WIDTH_MM = 50.0
STRAY_FACE_FRACTION = 0.01
LARGE_HOLE_MM = 20.0
CLOSED_HEAD_CHECKS = ("watertight", "winding_consistent", "finite", "positive_volume")


def hole_widths_mm(mesh):
    _, graph = boundary_graph(mesh)
    vertices = np.asarray(mesh.vertices)
    widths = []
    for loop in nx.connected_components(graph):
        points = vertices[sorted(loop)]
        points = points[::max(1, len(points) // 500)]
        widths.append(float(np.linalg.norm(points[:, None] - points[None], axis=2).max()))
    return sorted(widths, reverse=True)


def main_surface(mesh):
    components = sorted(mesh.split(only_watertight=False, repair=False), key=lambda item: len(item.faces), reverse=True)
    for piece in components[1:]:
        if len(piece.faces) > STRAY_FACE_FRACTION * len(components[0].faces):
            raise ValueError(f"The head mesh has {len(components)} separate pieces. Join or remove them in a mesh editor.")
    return components[0], len(components) - 1


def clean_surface(mesh):
    _, ms = _meshset(mesh)
    ms.meshing_remove_duplicate_faces()
    ms.meshing_repair_non_manifold_edges(method=0)
    ms.meshing_repair_non_manifold_vertices(vertdispratio=0.0)
    ms.meshing_remove_unreferenced_vertices()
    return _current_mesh(ms)


def close_head(mesh, close_holes=True, logger=print):
    """Return a whole head as one closed surface in its own coordinates, with the widths of the closed holes."""
    if not len(mesh.faces) or not np.isfinite(mesh.vertices).all():
        raise ValueError("The head mesh must contain finite, nonempty geometry.")
    lower, upper = mesh.bounds[:, 1]
    if upper - lower < MINIMUM_HEAD_WIDTH_MM:
        raise ValueError(f"The head mesh is {upper - lower:.3g} mm wide. Export it in millimetres and align it so that the left ear points to +Y.")
    if not lower < 0 < upper:
        raise ValueError("The head mesh must be centred between the ears, with the left ear on +Y. Align the head scan first.")
    if close_holes and not mesh.is_watertight:
        mesh = clean_surface(mesh)
    mesh, strays = main_surface(mesh)
    if strays:
        logger(f"Removed {strays} loose {'piece' if strays == 1 else 'pieces'} from the head mesh")
    holes = hole_widths_mm(mesh)
    if holes and not close_holes:
        raise ValueError(f"The head mesh has {len(holes)} {'hole' if len(holes) == 1 else 'holes'}. Turn on Close holes or repair the mesh.")
    if holes:
        mesh = close_boundaries(mesh, keep_largest=False)
        message = f"Closed {len(holes)} {'hole' if len(holes) == 1 else 'holes'}. The widest was {holes[0]:.0f} mm."
        logger(message)
        if holes[0] > LARGE_HOLE_MM:
            message += " Large holes are filled almost flat, so check the prepared head."
        emit_live_event(message, level="warning" if holes[0] > LARGE_HOLE_MM else "info")
    mesh.fix_normals()
    if mesh.volume < 0:
        mesh.invert()
    checks = mesh_metrics(mesh)
    if not all(checks[key] for key in CLOSED_HEAD_CHECKS) or checks["components"] != 1:
        raise ValueError("The head mesh could not be made into one closed surface. Repair it in a mesh editor.")
    return mesh, holes


def effective_scan_settings(recorded):
    settings = {"whole_head": False, "close_holes": True, **recorded}
    unused = CROP_SETTINGS if settings["whole_head"] else ("close_holes",)
    return {key: value for key, value in settings.items() if key not in unused}


CROP_SETTINGS = ("target_edge_mm", "left_margin_mm", "right_margin_mm", "side_min_mm", "side_max_mm", "crop_polygon_xz")


def preparation_signature(settings, cached=True):
    source = Path(settings.scan_path)
    digest = cached_sha256(source) if cached else sha256(source)
    return {"settings": settings.model_dump(mode="json", exclude={"reviewed_left", "reviewed_right", "original_scan_path"}), "source_sha256": digest}


_validated_prepared_ears = set()


def selected_sides(settings):
    return [side for side in ("left", "right") if getattr(settings, f"prepare_{side}")]


def validate_prepared(config):
    """Check where the prepared ears came from and that their saved meshes are valid before using them."""
    folder = config.paths.output_dir / "Prepared"
    report = json.loads((folder / "mesh_preparation.json").read_text())
    signature = report.get("signature", {})
    recorded = effective_scan_settings(signature.get("settings", {}))
    current = preparation_signature(config.scan_preparation)
    expected = effective_scan_settings(current["settings"])
    whole_head = config.scan_preparation.whole_head
    for key in ("scan_path", "prepare_left", "prepare_right"):
        recorded.pop(key, None)
        expected.pop(key, None)
    if (report.get("status") != "completed" or recorded != expected or signature.get("source_sha256") != current["source_sha256"]
            or not whole_head and report.get("lateral_centring", "bounding_box") != lateral_centring(config)):
        raise ValueError(f"The prepared {'head is' if whole_head else 'ears are'} out of date. Run Preparation again.")
    for side, selected in (("left", config.scan_preparation.prepare_left), ("right", config.scan_preparation.prepare_right)):
        if not selected:
            continue
        path = folder / f"{side.title()}.stl"
        digest = cached_sha256(path)
        if report["ears"][side]["sha256"] != digest:
            raise ValueError(f"The prepared {side} {'head' if whole_head else 'ear'} was changed. Run Preparation again.")
        if digest in _validated_prepared_ears:
            continue
        mesh = load_mesh(path, process=True)
        checks = mesh_metrics(mesh)
        if whole_head:
            if not all(checks[key] for key in CLOSED_HEAD_CHECKS) or checks["components"] != 1:
                raise ValueError(f"The prepared {side} head is not one closed surface. Run Preparation again.")
            _validated_prepared_ears.add(digest)
            continue
        if not all(checks[k] for k in ("finite", "winding_consistent", "positive_volume")) or checks["components"] != 1 or checks["boundary_components"] != 1 or not attachment_boundary_is_simple(mesh):
            raise ValueError(f"Prepared {side} ear is unsuitable for stitching: {checks}")
        _validated_prepared_ears.add(digest)
    return report


def prepare_scan(config, logger=print):
    settings = config.scan_preparation
    if settings.scan_path is None or settings.rotation_degrees is None and not settings.whole_head:
        raise ValueError("Choose a full-head scan and a crop rotation before Preparation.")
    if not settings.prepare_left and not settings.prepare_right:
        raise ValueError("Select at least one ear to prepare.")
    source = Path(settings.scan_path)
    output = config.paths.output_dir / "Prepared"
    if source.resolve() == output.resolve() or output.resolve() in source.resolve().parents:
        raise ValueError("The source scan must be outside the generated Prepared folder.")
    signature = preparation_signature(settings, cached=False)
    centring = "none" if settings.whole_head else lateral_centring(config)
    report = {"status": "completed", "generation": uuid.uuid4().hex, "source_identity": file_identity(source), "signature": signature, "poisson": POISSON,
              "lateral_centring": centring, "method_source": "EvaPPM/Scripts/_support/prepare_meshes.py", "ears": {}}
    with tempfile.TemporaryDirectory(prefix="pinna-scan-") as temporary:
        work = Path(temporary)
        degrees = settings.rotation_degrees or 0.0
        mesh = rotated_scan(source, degrees, centring)
        if not np.isfinite(mesh.vertices).all() or not len(mesh.faces):
            raise ValueError("The full-head scan must contain finite, nonempty geometry.")
        if settings.whole_head:
            emit_live_event("Checking the head mesh and closing holes" if settings.close_holes else "Checking the head mesh")
            head, holes = close_head(mesh, settings.close_holes, logger)
            for side in selected_sides(settings):
                ready_path = work / f"{side.title()}.stl"
                head.export(ready_path)
                report["ears"][side] = {"sha256": sha256(ready_path), "closed_hole_widths_mm": holes, "metrics": mesh_metrics(head)}
        for side, enabled in () if settings.whole_head else (("left", settings.prepare_left), ("right", settings.prepare_right)):
            if not enabled:
                continue
            emit_live_event(f"{side.title()} ear · Cropping and remeshing")
            logger(f"Preparation: cropping and remeshing {side} ear")
            planes = cut_planes(side, settings)
            remeshed = remesh(cut_side(mesh, side, settings), work / f"{side}_remeshed.stl", degrees, settings.target_edge_mm)
            emit_live_event(f"{side.title()} ear · Closing mesh holes")
            logger(f"Preparation: Screened Poisson hole closing, {side} ear")
            poisson = screened_poisson(remeshed, work / f"{side}_poisson.ply")
            ready_path = work / f"{side.title()}.stl"
            emit_live_event(f"{side.title()} ear · Restoring and checking the attachment boundary")
            logger(f"Preparation: restoring and validating {side} attachment boundary")
            ready, inset = restore_attachment_boundary(poisson, planes, degrees, ready_path, settings.target_edge_mm)
            if np.sign(np.mean(ready.vertices[:, 1])) != (1 if side == "left" else -1):
                raise ValueError(f"Prepared {side} ear is on the wrong side. Review the scan's crop rotation and alignment.")
            report["ears"][side] = {"sha256": sha256(ready_path), "identity": file_identity(ready_path), "crop_boundary_inset_mm": inset,
                                    "metrics": mesh_metrics(ready)}
        if signature != preparation_signature(settings, cached=False):
            raise ValueError("The source scan changed during preparation; outputs were not published.")
        from .Outputs import check_output_replacements
        destinations = [output / f"{side.title()}.stl" for side in report["ears"]]
        check_output_replacements(config.paths.output_dir, [output / "mesh_preparation.json", *destinations])
        output.mkdir(parents=True, exist_ok=True)
        for side in report["ears"]:
            shutil.copy2(work / f"{side.title()}.stl", output / f"{side.title()}.stl")
            report["ears"][side]["identity"] = file_identity(output / f"{side.title()}.stl")
        write_json(output / "mesh_preparation.json", report)
    validate_prepared(config)
    emit_live_event("Prepared head passed validation" if settings.whole_head else "Prepared ears passed validation")
    logger(f"Preparation completed: {output}")


def record_stage(config, stage, outputs):
    folder = config.paths.output_dir / "Prepared"
    report = json.loads((folder / "mesh_preparation.json").read_text())
    from .MeshEditing import reviewed_inputs
    inputs = reviewed_inputs(config)
    receipt = {"generation": report["generation"],
               "input_ears": {side: sha256(path) for side, path in zip(("left", "right"), inputs) if path is not None},
               "outputs": {str(path): sha256(path) for path in outputs}}
    if stage == "inference":
        receipt["settings"] = config.inference.model_dump(mode="json")
    (folder / f"{stage}.json").write_text(json.dumps(receipt, indent=2) + "\n")


def validate_stage(config, stage):
    folder = config.paths.output_dir / "Prepared"
    report = json.loads((folder / "mesh_preparation.json").read_text())
    path = folder / f"{stage}.json"
    step = {"inference": "Mesh2PPM", "preprocessing": "Simulation setup"}[stage]
    if not path.exists():
        raise ValueError(f"Run {step} again after Preparation.")
    receipt = json.loads(path.read_text())
    if receipt.get("generation") != report["generation"]:
        raise ValueError(f"Run {step} again after Preparation.")
    from .MeshEditing import reviewed_inputs
    actual_inputs = {side: sha256(path) for side, path in zip(("left", "right"), reviewed_inputs(config)) if path is not None}
    recorded_inputs = receipt.get("input_ears", actual_inputs if not any((config.scan_preparation.reviewed_left, config.scan_preparation.reviewed_right)) else None)
    if recorded_inputs is None or any(recorded_inputs.get(side) != digest for side, digest in actual_inputs.items()):
        raise ValueError(f"The ear edits changed. Run {step} again.")
    if stage == "inference" and receipt.get("settings") != config.inference.model_dump(mode="json"):
        raise ValueError("The Mesh2PPM settings changed. Run Mesh2PPM again.")
    for output, digest in receipt["outputs"].items():
        if sha256(output) != digest:
            raise ValueError(f"{step} output changed: {output}. Run {step} again.")
