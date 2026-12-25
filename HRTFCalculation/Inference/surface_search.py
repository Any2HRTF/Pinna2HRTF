from concurrent.futures import ThreadPoolExecutor
from itertools import chain

import numpy as np
from scipy.spatial import cKDTree
from trimesh.constants import tol
from trimesh.proximity import ProximityQuery
from trimesh.triangles import closest_point
from trimesh.util import diagonal_dot

DISTANCE_MARGIN = 1e-6
THIN_FACE_RATIO = 1e-5
POINTS_PER_BLOCK = 512


class SurfaceSearch:
    def __init__(self, mesh):
        self.reference = ProximityQuery(mesh)
        self.triangles = mesh.triangles.view(np.ndarray)
        self.face_normals = mesh.face_normals
        self.lower, self.upper = self.triangles.min(axis=1), self.triangles.max(axis=1)
        self.centers = self.triangles.mean(axis=1)
        self.radii = np.sqrt(((self.triangles - self.centers[:, None]) ** 2).sum(axis=2).max(axis=1))
        edges = self.triangles - np.roll(self.triangles, 1, axis=1)
        crosses = np.cross(edges[:, 0], edges[:, 1])
        doubled_area = np.sqrt((crosses ** 2).sum(axis=1))
        thin = ~(doubled_area ** 2 > THIN_FACE_RATIO * (edges ** 2).sum(axis=2).max(axis=1) ** 2)
        self.planes = np.divide(crosses, doubled_area[:, None], out=np.zeros_like(crosses), where=~thin[:, None])
        self.vertex_tree = cKDTree(mesh.vertices[mesh.referenced_vertices])
        self.center_tree = cKDTree(self.centers)
        self.regular = self._group(~thin)
        self.thin = self._group(thin)

    def _group(self, members):
        faces = np.flatnonzero(members)
        return faces, cKDTree(self.centers[faces]), self.radii[faces].max(initial=0)

    @staticmethod
    def _nearby(points, group, reach):
        faces, tree, radius = group
        found = tree.query_ball_point(points, reach + radius, return_sorted=False)
        counts = np.fromiter(map(len, found), np.int64, len(found))
        return (np.repeat(np.arange(len(points)), counts),
                faces[np.fromiter(chain.from_iterable(found), np.int64, counts.sum())])

    def _candidates(self, points, reach, limit):
        rows, faces = self._nearby(points, self.regular, limit)
        offsets = points[rows] - self.centers[faces]
        height = np.einsum("ij,ij->i", offsets, self.planes[faces]) ** 2
        sideways = np.sqrt(np.maximum(np.einsum("ij,ij->i", offsets, offsets) - height, 0)) - self.radii[faces]
        reachable = height + np.maximum(sideways, 0) ** 2 <= limit[rows] ** 2
        thin_rows, thin_faces = self._nearby(points, self.thin, np.sqrt(3) * reach)
        rows = np.concatenate((rows[reachable], thin_rows))
        faces = np.concatenate((faces[reachable], thin_faces))
        boxed = ((self.lower[faces] <= (points + reach[:, None])[rows])
                 & (self.upper[faces] >= (points - reach[:, None])[rows])).all(axis=1)
        return rows[boxed], faces[boxed]

    def _evaluate(self, points, faces):
        closest = closest_point(self.triangles[faces], points)
        vectors = points - closest
        return closest, vectors, diagonal_dot(vectors, vectors)

    def _search(self, points):
        reach = self.vertex_tree.query(points)[0] + tol.merge
        bound = np.fmin(reach ** 2, self._evaluate(points, self.center_tree.query(points)[1])[2])
        rows, faces = self._candidates(points, reach, np.sqrt(bound + tol.merge) + DISTANCE_MARGIN)
        counts = np.bincount(rows, minlength=len(points))
        if not counts.all():
            return np.empty_like(points), reach, np.ones(len(points), dtype=bool)
        closest, vectors, squared = self._evaluate(points[rows], faces)
        order = np.lexsort((squared, rows))
        rows, faces, closest, vectors, squared = (values[order] for values in (rows, faces, closest, vectors, squared))
        first = np.cumsum(counts) - counts

        tied = squared - squared[first[rows]] < tol.merge
        differing = tied & (closest != closest[first[rows]]).any(axis=1)
        mixed = np.flatnonzero(np.bincount(rows[differing], minlength=len(points)))
        pairs = first[mixed, None] + np.arange(2)
        distances = squared[pairs]
        comparable = np.all(distances > tol.merge, axis=1)
        dots = np.zeros_like(distances)
        dots[comparable] = (self.face_normals[faces[pairs[comparable]]]
                            * (vectors[pairs[comparable]] / distances[comparable].reshape(-1, 2, 1) ** 0.5)).sum(axis=2)
        chosen = first.copy()
        chosen[mixed] += np.where(comparable, dots.argmax(axis=1), 0)

        third = np.minimum(pairs[:, 1] + 1, len(rows) - 1)
        unresolved = ~(squared[first] <= bound)
        unresolved[mixed] |= (((counts[mixed] > 2) & (squared[third] == distances[:, 1]))
                              | ((distances[:, 0] == distances[:, 1]) & (~comparable | (dots[:, 0] == dots[:, 1]))))
        return closest[chosen], squared[chosen] ** 0.5, unresolved

    def on_surface(self, points):
        points = np.asanyarray(points, dtype=np.float64)
        blocks = np.array_split(points, len(points) // POINTS_PER_BLOCK + 1)
        with ThreadPoolExecutor() as pool:
            closest, distance, unresolved = map(np.concatenate, zip(*pool.map(self._search, blocks)))
        if unresolved.any():
            closest[unresolved], distance[unresolved], _ = self.reference.on_surface(points[unresolved])
        return closest, distance, None
