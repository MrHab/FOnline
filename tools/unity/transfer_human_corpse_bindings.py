"""Build review-only human corpse binding candidates from one Unity geometry export.

The input is emitted by RoaHumanCorpseBindingExporter.RunBatch. Every .bytes file
and the manifest stay in Library; promotion to Assets requires separate native
outfit probes. This script changes no model, rig, scale or Unity asset.

Example:
  python tools/unity/transfer_human_corpse_bindings.py
"""
import argparse
import hashlib
import heapq
import json
import struct
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
MAGIC = b'ROACSK1\0'
PHYSICAL_BONES = 16
MAX_EXACT_ERROR = 2e-5


def sha(data):
    return hashlib.sha256(data).hexdigest()


def read_approved(path, expected_geometry, expected_profile, expected_vertices):
    data = path.read_bytes()
    if data[:8] != MAGIC or data[8:40].hex() != expected_geometry or data[40:72].hex() != expected_profile:
        raise ValueError(f'Approved fingerprint mismatch: {path}')
    offset = 72

    def take(fmt):
        nonlocal offset
        value = struct.unpack_from(fmt, data, offset)
        offset += struct.calcsize(fmt)
        return value

    count = take('<i')[0]
    if count != PHYSICAL_BONES:
        raise ValueError(f'Expected {PHYSICAL_BONES} approved human bones: {path}')
    names = []
    for _ in range(count):
        length = take('<i')[0]
        if length < 1 or length > 128:
            raise ValueError(f'Invalid bone name in {path}')
        names.append(data[offset:offset + length].decode('utf-8'))
        offset += length
    unique = take('<i')[0]
    if unique < 1 or unique > expected_vertices:
        raise ValueError(f'Invalid palette count in {path}')
    palette = np.zeros((unique, count), dtype=np.float64)
    for row in palette:
        indices = take('<8H')
        values = take('<8f')
        for index, value in zip(indices, values):
            if index >= count or value < 0 or not np.isfinite(value):
                raise ValueError(f'Invalid approved influence in {path}')
            row[index] += value
        if abs(row.sum() - 1) > 1e-4:
            raise ValueError(f'Unnormalised approved palette in {path}')
    flat = take('<i')[0]
    if flat != expected_vertices:
        raise ValueError(f'Approved vertex count mismatch: {path}')
    remap = np.frombuffer(data, dtype='<u4', count=flat, offset=offset).copy()
    offset += flat * 4
    if remap.max() >= unique:
        raise ValueError(f'Approved remap overflow: {path}')
    contact_count = take('<i')[0]
    if contact_count not in (0, flat):
        raise ValueError(f'Invalid approved contacts: {path}')
    offset += contact_count * 2
    if offset != len(data):
        raise ValueError(f'Trailing approved binding data: {path}')
    return names, palette[remap], data


def closest_triangle(point, triangle):
    """Exact closest point and barycentric coordinates, including edge cases."""
    a, b, c = triangle
    ab, ac, ap = b - a, c - a, point - a
    d1, d2 = np.dot(ab, ap), np.dot(ac, ap)
    if d1 <= 0 and d2 <= 0:
        return a, (1., 0., 0.)
    bp = point - b
    d3, d4 = np.dot(ab, bp), np.dot(ac, bp)
    if d3 >= 0 and d4 <= d3:
        return b, (0., 1., 0.)
    vc = d1 * d4 - d3 * d2
    if vc <= 0 and d1 >= 0 and d3 <= 0:
        t = d1 / (d1 - d3)
        return a + t * ab, (1 - t, t, 0.)
    cp = point - c
    d5, d6 = np.dot(ab, cp), np.dot(ac, cp)
    if d6 >= 0 and d5 <= d6:
        return c, (0., 0., 1.)
    vb = d5 * d2 - d1 * d6
    if vb <= 0 and d2 >= 0 and d6 <= 0:
        t = d2 / (d2 - d6)
        return a + t * ac, (1 - t, 0., t)
    va = d3 * d6 - d5 * d4
    if va <= 0 and d4 - d3 >= 0 and d5 - d6 >= 0:
        t = (d4 - d3) / ((d4 - d3) + (d5 - d6))
        return b + t * (c - b), (0., 1 - t, t)
    denom = 1. / (va + vb + vc)
    v, w = vb * denom, vc * denom
    return a + v * ab + w * ac, (1 - v - w, v, w)


class TriangleTree:
    def __init__(self, points, indices):
        self.points = points
        self.indices = indices
        triangles = points[indices]
        self.minimum = triangles.min(axis=1)
        self.maximum = triangles.max(axis=1)
        self.centres = triangles.mean(axis=1)
        self.root = self.build(np.arange(len(indices), dtype=np.int32))

    def build(self, ids):
        bounds = (self.minimum[ids].min(axis=0), self.maximum[ids].max(axis=0))
        if len(ids) <= 12:
            return (bounds, ids, None, None)
        axis = int(np.argmax(np.ptp(self.centres[ids], axis=0)))
        ordered = ids[np.argsort(self.centres[ids, axis], kind='stable')]
        middle = len(ordered) // 2
        return (bounds, None, self.build(ordered[:middle]), self.build(ordered[middle:]))

    @staticmethod
    def bound_distance(point, bounds):
        lo, hi = bounds
        delta = np.maximum(np.maximum(lo - point, point - hi), 0)
        return float(np.dot(delta, delta))

    def closest(self, point):
        best_distance = float('inf')
        best = None
        serial = 0
        queue = [(self.bound_distance(point, self.root[0]), serial, self.root)]
        while queue:
            lower, _, node = heapq.heappop(queue)
            if lower > best_distance + 1e-12:
                break
            _, ids, left, right = node
            if ids is not None:
                for index in ids:
                    triangle = self.points[self.indices[index]]
                    position, barycentric = closest_triangle(point, triangle)
                    distance = float(np.dot(point - position, point - position))
                    if distance < best_distance - 1e-12 or (
                        abs(distance - best_distance) <= 1e-12 and
                        (best is None or index < best[0])
                    ):
                        best_distance = distance
                        best = (index, barycentric)
            else:
                for child in (left, right):
                    distance = self.bound_distance(point, child[0])
                    if distance <= best_distance + 1e-12:
                        serial += 1
                        heapq.heappush(queue, (distance, serial, child))
        if best is None:
            raise ValueError('Source has no projectable triangle')
        return best[0], best[1], best_distance ** .5


def exact_positions(points, weights):
    groups = {}
    for index, point in enumerate(points):
        key = tuple(np.round(point / MAX_EXACT_ERROR).astype(np.int64))
        groups.setdefault(key, []).append(index)
    result = {}
    maximum_spread = 0.
    for key, indices in groups.items():
        values = weights[indices]
        mean = values.mean(axis=0)
        maximum_spread = max(maximum_spread, float(np.max(np.abs(values - mean))))
        result[key] = (points[indices], mean)
    return result, maximum_spread


def transfer(source_points, source_indices, source_weights, target_points):
    exact, seam_spread = exact_positions(source_points, source_weights)
    tree = TriangleTree(source_points, source_indices)
    output = np.zeros((len(target_points), PHYSICAL_BONES), dtype=np.float64)
    distances = np.zeros(len(target_points), dtype=np.float64)
    exact_mask = np.zeros(len(target_points), dtype=np.bool_)
    for index, point in enumerate(target_points):
        key = tuple(np.round(point / MAX_EXACT_ERROR).astype(np.int64))
        if key in exact:
            candidates, mean = exact[key]
            if float(np.linalg.norm(candidates - point, axis=1).min()) <= MAX_EXACT_ERROR:
                output[index] = mean
                exact_mask[index] = True
                continue
        triangle, barycentric, distance = tree.closest(point)
        output[index] = np.asarray(barycentric) @ source_weights[source_indices[triangle]]
        distances[index] = distance
    if not np.isfinite(output).all() or np.any(output < -1e-8):
        raise ValueError('Transferred weights are invalid')
    return output, exact_mask, distances, seam_spread


def distance_metrics(distances, exact_mask, active):
    selected = distances[active]
    projected = selected[~exact_mask[active]]
    return {'vertices': int(active.sum()), 'exactVertices': int(exact_mask[active].sum()),
            'projectedVertices': int((~exact_mask[active]).sum()),
            'distanceMetres': {
                'median': float(np.median(projected)) if len(projected) else 0.,
                'p95': float(np.percentile(selected, 95)) if len(selected) else 0.,
                'maximum': float(selected.max()) if len(selected) else 0.,
                'over5cm': int(np.count_nonzero(selected > .05)),
                'over10cm': int(np.count_nonzero(selected > .10))}}


def canonical_target(mesh, approved, export_schema):
    """Rebase old exports and new exports into the approved body's root space.

    The original female approved nude FBX is offset 4.201 m from the outfit
    meshes. Using its canonical matrix for every outfit produced false 4 m
    distances. Root bindposes encode this offset without a bounds heuristic.
    """
    def matrix(flat):
        return np.asarray(flat, dtype=np.float64).reshape(4, 4)

    def root_bind(entry):
        names = entry['sourceBoneNames']
        if names.count('Root') != 1:
            raise ValueError(f'Missing unique Root bone: {entry["key"]}')
        return matrix(entry['sourceBindposes'][names.index('Root')])

    exported = matrix(mesh['canonicalFromSource'])
    expected = matrix(approved['canonicalFromSource']) @ np.linalg.inv(root_bind(approved)) @ root_bind(mesh)
    points = np.asarray(mesh['vertices'], dtype=np.float64)
    if export_schema == 'roa.humanCorpseGeometry.v2':
        # The v2 exporter already applies the approved-root transform. Check
        # its declaration against bindposes and never apply it a second time.
        if not np.allclose(exported, expected, rtol=0, atol=2e-5):
            raise ValueError(f'v2 canonical/root bindpose mismatch: {mesh["key"]}')
        return points, 0.
    if export_schema != 'roa.humanCorpseGeometry.v1':
        raise ValueError(f'Unknown geometry export schema: {export_schema}')
    correction = expected @ np.linalg.inv(exported)
    rebased = points @ correction[:3, :3].T + correction[:3, 3]
    displacement = np.linalg.norm(rebased - points, axis=1)
    return rebased, float(displacement.max()) if len(displacement) else 0.


def write_binding(path, geometry, profile, names, weights):
    if len(names) != PHYSICAL_BONES or len(weights) < 1 or len(weights) > 200000:
        raise ValueError('Invalid candidate dimensions')
    data = bytearray(MAGIC + bytes.fromhex(geometry) + bytes.fromhex(profile))
    data += struct.pack('<i', len(names))
    for name in names:
        encoded = name.encode('utf-8')
        data += struct.pack('<i', len(encoded)) + encoded
    data += struct.pack('<i', len(weights))
    for row in weights:
        ids = np.argsort(-row, kind='stable')[:8]
        values = np.maximum(row[ids], 0)
        total = float(values.sum())
        if total <= 0:
            raise ValueError('Zero candidate palette')
        values /= total
        data += struct.pack('<8H8f', *map(int, ids), *map(float, values))
    data += struct.pack('<i', len(weights))
    data += np.arange(len(weights), dtype='<u4').tobytes()
    data += struct.pack('<i', 0)  # Humans use the authored skin for contacts.
    pending = path.with_suffix(path.suffix + '.pending')
    pending.write_bytes(data)
    pending.replace(path)
    return sha(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--geometry', type=Path,
                        default=ROOT / 'unity-client/Library/human-corpse-bindings/geometry.json')
    parser.add_argument('--fixture', type=Path,
                        default=ROOT / 'unity-client/Library/creature-skin-training-human.json')
    parser.add_argument('--bindings', type=Path,
                        default=ROOT / 'unity-client/Assets/Resources/RealmOfAshes/CorpseBindings')
    parser.add_argument('--output', type=Path,
                        default=ROOT / 'unity-client/Library/human-corpse-bindings/candidates')
    args = parser.parse_args()
    output = args.output.resolve()
    if 'assets' in [part.casefold() for part in output.parts]:
        raise ValueError('Candidate output must stay outside Unity Assets')
    exported = json.loads(args.geometry.read_text(encoding='utf-8-sig'))
    fixture = json.loads(args.fixture.read_text(encoding='utf-8-sig'))
    export_schema = exported['schema']
    if export_schema not in ('roa.humanCorpseGeometry.v1', 'roa.humanCorpseGeometry.v2') or \
            len(exported['meshes']) != 44:
        raise ValueError('Expected one complete 44-key Unity geometry export')
    if export_schema == 'roa.humanCorpseGeometry.v2' and \
            exported.get('canonicalSpace') != 'approved-root-bindpose-rebased':
        raise ValueError('v2 exporter lacks approved-root canonical marker')
    if exported['approvedFixtureSHA256'] != sha(args.fixture.read_bytes()):
        raise ValueError('The approved fixture changed after geometry export')
    if exported['sourceSHA256'] != fixture['sourceSHA256'] or \
            exported['sourceSHA256'] != sha((ROOT / exported['source']).read_bytes()):
        raise ValueError('Approved native Character FBX changed')
    approved = {entry['key']: entry for entry in fixture['meshes']}
    source = {}
    for sex in ('male', 'female'):
        entries = [entry for entry in exported['meshes'] if entry['sex'] == sex]
        if len(entries) != 22:
            raise ValueError(f'Expected 22 human meshes for {sex}')
        naked = next(entry for entry in entries if entry['kind'] == 'naked')
        frozen = approved[naked['key']]
        if naked['geometrySHA256'] != frozen['geometrySHA256'] or \
                exported['profileSHA256'] != frozen['profileSHA256']:
            raise ValueError(f'Approved naked geometry/profile changed for {sex}')
        source_points = np.asarray(frozen['vertices'], dtype=np.float64)
        exported_points = np.asarray(naked['vertices'], dtype=np.float64)
        error = np.linalg.norm(source_points - exported_points, axis=1).max()
        if error > MAX_EXACT_ERROR:
            raise ValueError(f'Canonical {sex} body moved by {error:.6f}m')
        source_indices = np.asarray(frozen['triangles'], dtype=np.int32).reshape(-1, 3)
        asset = args.bindings / f'human-{sex}.bytes'
        names, weights, binary = read_approved(asset, frozen['geometrySHA256'],
                                               frozen['profileSHA256'], len(source_points))
        if naked['physicalBoneNames'] != names:
            raise ValueError(f'Approved {sex} bone order changed')
        source[sex] = (source_points, source_indices, weights, names, binary,
                       sha(binary), error, naked)

    output.mkdir(parents=True, exist_ok=True)
    records = []
    cache = {}
    seen = set()
    for mesh in exported['meshes']:
        key = mesh['key']
        if key in seen:
            raise ValueError(f'Duplicate target binding key: {key}')
        seen.add(key)
        sex = mesh['sex']
        points, indices, trusted, names, binary, source_binding_sha, canonical_error, naked = source[sex]
        if mesh['approvedSourceKey'] not in approved or mesh['approvedSourceKey'] != \
                next(entry['key'] for entry in exported['meshes'] if entry['sex'] == sex and entry['kind'] == 'naked'):
            raise ValueError(f'Target source identity mismatch: {key}')
        if any(name not in mesh['sourceBoneNames'] for name in names):
            raise ValueError(f'Target rig lacks approved physical bones: {key}')
        target, canonical_rebase = canonical_target(mesh, naked, export_schema)
        if len(target) != mesh['vertexCount'] or len(target) < 1 or not np.isfinite(target).all():
            raise ValueError(f'Invalid target geometry: {key}')
        triangles = np.asarray(mesh['triangles'], dtype=np.int64)
        if len(triangles) == 0 or len(triangles) % 3 or triangles.min() < 0 or triangles.max() >= len(target):
            raise ValueError(f'Invalid visible triangles: {key}')
        active = np.zeros(len(target), dtype=np.bool_)
        active[triangles] = True
        if mesh['kind'] == 'naked':
            candidate = binary
            exact_mask = np.ones(len(target), dtype=np.bool_)
            distances = np.zeros(len(target), dtype=np.float64)
            method = 'approved-original'
            seam_spread = 0.
        else:
            direct = mesh['kind'] == 'mask'
            if direct:
                if len(target) != len(points) or np.linalg.norm(target - points, axis=1).max() > MAX_EXACT_ERROR:
                    raise ValueError(f'Body mask lost exact vertex identity: {key}')
                result = trusted.copy()
                exact_mask = np.ones(len(target), dtype=np.bool_)
                distances = np.zeros(len(target), dtype=np.float64)
                method = 'exact-vertex-index'
                seam_spread = 0.
            else:
                digest = sha(np.asarray(target, dtype='<f4').tobytes())
                cache_key = (sex, digest)
                if cache_key not in cache:
                    cache[cache_key] = transfer(points, indices, trusted, target)
                result, exact_mask, distances, seam_spread = cache[cache_key]
                method = 'exact-position-or-nearest-triangle-barycentric'
            file_name = f'human-{sex}-{mesh["meshName"]}.bytes'
            path = output / file_name
            candidate_sha = write_binding(path, mesh['geometrySHA256'], exported['profileSHA256'], names, result)
            candidate = None
        if mesh['kind'] == 'naked':
            file_name = f'human-{sex}-{mesh["meshName"]}.bytes'
            path = output / file_name
            pending = path.with_suffix('.bytes.pending')
            pending.write_bytes(candidate)
            pending.replace(path)
            candidate_sha = sha(candidate)
        full = distance_metrics(distances, exact_mask, np.ones(len(target), dtype=np.bool_))
        used = distance_metrics(distances, exact_mask, active)
        unused = distance_metrics(distances, exact_mask, ~active)
        transfer_report = {'method': method, 'exactVertices': full['exactVertices'],
                           'projectedVertices': full['projectedVertices'], 'coverage': 1.,
                           'distanceMetres': full['distanceMetres'],
                           'activeGeometry': used, 'inactiveGeometry': unused,
                           'sourceSeamWeightSpread': seam_spread,
                           'canonicalRebaseMetres': canonical_rebase,
                           'canonicalTransferMode': 'already-root-rebased' if export_schema.endswith('.v2')
                               else 'legacy-root-bindpose-correction'}
        records.append({'key': key, 'sex': sex, 'kind': mesh['kind'], 'candidate': file_name,
                        'candidateSHA256': candidate_sha, 'sourceBindingSHA256': source_binding_sha,
                        'sourceSHA256': exported['sourceSHA256'], 'assetPath': mesh['assetPath'],
                        'assetSHA256': mesh['assetSHA256'], 'geometrySHA256': mesh['geometrySHA256'],
                        'profileSHA256': exported['profileSHA256'],
                        'canonicalBodyErrorMetres': canonical_error, **transfer_report})
    manifest = {'schema': 'roa.humanCorpseBindingCandidates.v1', 'status': 'CANDIDATE_NATIVE_PROBE_REQUIRED',
                'sourceSHA256': exported['sourceSHA256'], 'geometryExportSchema': export_schema,
                'geometryExportSHA256': sha(args.geometry.read_bytes()),
                'approvedFixtureSHA256': exported['approvedFixtureSHA256'], 'entries': records}
    pending = output / 'manifest.json.pending'
    pending.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    pending.replace(output / 'manifest.json')
    print(json.dumps({'status': manifest['status'], 'entries': len(records),
                      'projected': sum(row['projectedVertices'] for row in records),
                      'over10cm': sum(row['distanceMetres']['over10cm'] for row in records),
                      'activeOver10cm': sum(row['activeGeometry']['distanceMetres']['over10cm'] for row in records),
                      'manifest': str(output / 'manifest.json')}))


if __name__ == '__main__':
    main()
