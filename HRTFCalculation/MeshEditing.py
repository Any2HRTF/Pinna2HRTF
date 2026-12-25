"""Non-destructive mesh editing backend for the macOS preparation workspace."""
from __future__ import annotations

from .FileIdentity import cached_sha256, sha256 as digest, file_identity as identity, write_json
from .Geometry import boundary_graph, load_mesh
from .LiveEvents import emit_live_event
import json
import shutil
from pathlib import Path
import uuid

import networkx as nx
import numpy as np
import trimesh


def load(path, merge=False):
    return load_mesh(path, process=False, merge=merge, validate=True)


ALIGNMENT_LANDMARKS = ['left_orbitale', 'right_orbitale', 'left_ear_canal_entrance', 'right_ear_canal_entrance', 'nose_tip']
ALIGNMENT_METHOD = 'frankfurt_nose'


def frankfurt_transform(points):
    points = np.asarray(points, dtype=float)
    if points.shape != (5, 3) or not np.isfinite(points).all():
        raise ValueError('Pick the lowest points of the left and right lower orbital rims, the left and right ear-canal entrances, then the nose tip.')
    left_eye, right_eye, left, right, nose = points
    ear_midpoint = (left + right) / 2
    lateral = left - right
    ear_distance = np.linalg.norm(lateral)
    if ear_distance < 1e-6:
        raise ValueError('The two ear-canal entrance landmarks must be distinct.')
    lateral /= ear_distance
    if np.dot(left_eye - right_eye, lateral) <= 0:
        raise ValueError('The orbital rim points look swapped. Pick the left side first, then the right.')
    anterior = (left_eye + right_eye) / 2 - ear_midpoint
    anterior -= np.dot(anterior, lateral) * lateral
    if np.linalg.norm(anterior) < 1e-6:
        raise ValueError('The eye points must lie in front of the ear canals.')
    anterior /= np.linalg.norm(anterior)
    if np.dot(nose - ear_midpoint, anterior) <= 0:
        raise ValueError('The nose tip must lie in front of the ear canals. Pick the most forward point of the nose.')
    nose_lateral = np.dot(nose - ear_midpoint, lateral)
    if abs(nose_lateral) >= ear_distance / 2:
        raise ValueError('The nose tip must lie between the two ear canals. Check the nose and ear-canal picks.')
    origin = ear_midpoint + nose_lateral * lateral
    superior = np.cross(anterior, lateral)
    rotation = np.stack([anterior, lateral, superior])
    matrix = np.eye(4)
    matrix[:3, :3] = rotation
    matrix[:3, 3] = -rotation @ origin
    return matrix


def cut_plane(mesh, normal, origin):
    normal, origin = np.asarray(normal, dtype=float), np.asarray(origin, dtype=float)
    if normal.shape != (3,) or origin.shape != (3,) or not np.isfinite([normal, origin]).all() or np.linalg.norm(normal) < 1e-9:
        raise ValueError('Enter a finite, nonzero cutting-plane normal and origin.')
    result = trimesh.intersections.slice_mesh_plane(mesh, normal / np.linalg.norm(normal), origin, cap=False)
    if not len(result.faces):
        raise ValueError('This cut removes the entire mesh. Flip the kept side or move the plane.')
    result.merge_vertices()
    result.remove_unreferenced_vertices()
    return result


def delete_faces(mesh, indices):
    indices = np.asarray(indices, dtype=int)
    if not len(indices) or np.any(indices < 0) or np.any(indices >= len(mesh.faces)):
        raise ValueError('Select valid mesh faces before deleting.')
    keep = np.ones(len(mesh.faces), dtype=bool)
    keep[indices] = False
    if not np.any(keep):
        raise ValueError('The selection removes the entire mesh.')
    result = mesh.submesh([np.flatnonzero(keep)], append=True, repair=False)
    result.remove_unreferenced_vertices()
    return result


def topology(mesh):
    counts, boundary = boundary_graph(mesh)
    loops = list(nx.connected_components(boundary))
    return dict(vertices=len(mesh.vertices), faces=len(mesh.faces),
                components=len(mesh.split(only_watertight=False, repair=False)),
                boundary_components=len(loops),
                simple_boundaries=all(degree == 2 for _, degree in boundary.degree),
                manifold=bool(np.all(counts <= 2)),
                finite=bool(np.isfinite(mesh.vertices).all()),
                winding_consistent=bool(mesh.is_winding_consistent))


def validate_ear(mesh):
    checks = topology(mesh)
    if not checks['finite'] or not checks['winding_consistent'] or not checks['manifold']:
        raise ValueError('The edited ear has invalid geometry or inconsistent winding. Undo the last edit.')
    if checks['components'] != 1:
        raise ValueError('The edited ear has disconnected pieces. Undo the edit or use Keep Largest Component.')
    if not checks['simple_boundaries'] or checks['boundary_components'] not in (1, 2):
        raise ValueError('Keep one simple attachment boundary and, optionally, one ear-canal opening. Undo stray cuts or selections.')
    return checks


def frame(mesh, folder):
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    np.asarray(mesh.vertices, dtype='<f4').tofile(folder / 'vertices.bin')
    np.asarray(mesh.vertex_normals, dtype='<f4').tofile(folder / 'normals.bin')
    np.asarray(mesh.faces, dtype='<u4').tofile(folder / 'faces.bin')
    return dict(vertices=str(folder / 'vertices.bin'), normals=str(folder / 'normals.bin'),
                faces=str(folder / 'faces.bin'), bounds=mesh.bounds.tolist(),
                vertex_count=len(mesh.vertices), face_count=len(mesh.faces))


def execute(request):
    action = request['action']
    if action == 'open':
        mesh = load(request['source'], merge=True)
        path = Path(request['output'])
        path.parent.mkdir(parents=True, exist_ok=True)
        mesh.export(path)
        return dict(frame(mesh, request['frame']), source_sha256=digest(request.get('original_source', request['source'])))
    if action == 'inspect':
        return frame(load(request['source']), request['frame'])
    if action == 'save':
        source = Path(request['original_source'])
        if digest(source) != request['original_sha256']:
            raise ValueError('The source mesh changed while editing. Reopen the editor before saving.')
        kind = request['kind']
        preview = request.get('alignment_preview') if kind == 'alignment' else None
        if preview is None:
            mesh = load(request['source'], merge=True)
            mesh.fix_normals()
            if mesh.volume < 0:
                mesh.invert()
            checks = validate_ear(mesh) if kind == 'ear' else topology(mesh)
        else:
            checks = dict(vertices=preview['vertex_count'], faces=preview['face_count'], finite=True)
        report = dict(source_path=str(source.resolve()), source_sha256=request['original_sha256'], source_identity=identity(source),
                      kind=request['kind'], operations=request.get('operations', []), metrics=checks)
        if request['kind'] == 'ear':
            report['side'] = request['side']
        if request['kind'] == 'ear' and request.get('prepared_report'):
            prepared = json.loads(Path(request['prepared_report']).read_text())
            if prepared['generation'] != request['prepared_generation']:
                raise ValueError('Scan preparation changed while editing. Reopen the prepared ear.')
            report['generation'] = prepared['generation']
            report['side'] = request['side']
        destination = Path(request['destination'])
        if destination.resolve() == source.resolve():
            raise ValueError('Save edits as a separate mesh; the source is read only.')
        destination.parent.mkdir(parents=True, exist_ok=True)
        temporary = destination.with_name(f'.{destination.stem}-{uuid.uuid4().hex}{destination.suffix}')
        try:
            if preview is None:
                mesh.export(temporary)
                if kind == 'ear':
                    validate_ear(load(temporary, merge=True))
                output_digest = digest(temporary)
            else:
                if Path(request['source']).suffix.lower() != '.ply' or destination.suffix.lower() != '.ply':
                    raise ValueError('An alignment preview must be saved as a PLY mesh.')
                shutil.copyfile(request['source'], temporary)
                output_digest = digest(temporary)
                if output_digest != preview['sha256']:
                    raise ValueError('The alignment preview changed while editing. Preview the alignment again before saving.')
            temporary.replace(destination)
        finally:
            temporary.unlink(missing_ok=True)
        report['output_sha256'] = output_digest
        report['output_identity'] = identity(destination)
        report['edit_generation'] = uuid.uuid4().hex
        note = destination.with_suffix('.json')
        write_json(note, report)
        return report
    mesh = load(request['source'])
    if action == 'align':
        matrix = frankfurt_transform(request['points'])
        mesh.apply_transform(matrix)
    elif action == 'delete':
        mesh = delete_faces(mesh, request['faces'])
    elif action == 'cut':
        mesh = cut_plane(mesh, request['normal'], request['origin'])
    elif action == 'largest':
        components = mesh.split(only_watertight=False, repair=False)
        mesh = max(components, key=lambda item: len(item.faces))
    else:
        raise ValueError(f'Unknown mesh edit: {action}')
    mesh.export(request['output'])
    result = frame(mesh, request['frame']) if action != 'align' or request.get('frame') else {}
    if action == 'align':
        result['transform'] = matrix.tolist()
        result['aligned_points'] = trimesh.transform_points(np.asarray(request['points'], dtype=float), matrix).tolist()
        if Path(request['output']).suffix.lower() == '.ply':
            result['alignment_preview'] = dict(sha256=digest(request['output']), vertex_count=len(mesh.vertices), face_count=len(mesh.faces))
        if request.get('original_source'):
            result['source_sha256'] = digest(request['original_source'])
        result['alignment_method'] = ALIGNMENT_METHOD
        result['landmark_labels'] = ALIGNMENT_LANDMARKS
    return result


class StaleEarReview(ValueError):
    """A saved manual ear edit no longer matches the current prepared ear."""


_validated_ear_edits = set()


def reviewed_inputs(config, validate=True):
    """Use manual ear edits when selected, otherwise the prepared meshes.

    A stale edit is an error rather than a silent fallback: the user must
    review the ear again or clear the saved review. The config is not changed.
    """
    folder = config.paths.output_dir / 'Prepared'
    settings = config.scan_preparation
    report = None
    results = []
    for side, selected, reviewed_attr in (
        ('left', settings.prepare_left, 'reviewed_left'),
        ('right', settings.prepare_right, 'reviewed_right'),
    ):
        if not settings.enabled:
            selected = getattr(config.paths, side + '_ear') is not None
        if not selected:
            results.append(None)
            continue
        if settings.enabled and settings.whole_head:
            results.append(folder / f'{side.title()}.stl')
            continue
        reviewed = getattr(settings, reviewed_attr) if settings.enabled else getattr(config.paths, f"edited_{side}_ear")
        base = folder / f'{side.title()}.stl' if settings.enabled else getattr(config.paths, side + '_ear')
        if reviewed is None:
            results.append(base)
            continue
        path = Path(reviewed)
        if validate:
            try:
                if report is None:
                    report = json.loads((folder / 'mesh_preparation.json').read_text()) if settings.enabled else {'generation': None}
                receipt = json.loads(path.with_suffix('.json').read_text())
                current = (receipt.get('kind') == 'ear' and receipt.get('side') == side and
                           receipt.get('generation') == report['generation'] and
                           receipt.get('source_sha256') == cached_sha256(base) and
                           receipt.get('output_sha256') == cached_sha256(path))
            except (OSError, ValueError, KeyError, TypeError):
                current = False
            if not current:
                emit_live_event(f'Saved {side} ear edit is out of date; review the {side} ear again', level='warning')
                raise StaleEarReview(
                    f'The saved {side} ear edit ({path}) no longer matches the current prepared ear. '
                    f'Review the {side} ear again in the mesh editor, or clear scan_preparation.{reviewed_attr} '
                    'to use the prepared mesh.')
            validated = (receipt['output_sha256'], path.suffix.lower())
            if validated not in _validated_ear_edits:
                validate_ear(load(path, merge=True))
                _validated_ear_edits.add(validated)
        results.append(path)
    return tuple(results)
