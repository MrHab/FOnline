"""Review-only fit of physical human corpse weights for visible outfit layers.

Uses frozen native normal/motion observations and 32 deterministic joint-limit
poses. Stress is read only after fitting as a holdout. The optimization changes
only an eight-influence palette on the existing mesh; no source vertices,
topology, bindposes, scale, or Gari solver code are changed.

Example:
  python tools/unity/fit_human_corpse_clothes.py --pass 0 --mesh 1 --iterations 150
Requires the pinned NumPy/SciPy versions in tools/blender/requirements-creature-corpse-skin.txt.
Outputs remain under unity-client/Library/human-corpse-bindings/fitted-pass-N.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path

import numpy as np
from scipy.sparse import coo_matrix

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools/blender'))
from build_creature_corpse_skin import baseline, read_catalog, topology, write_catalog
from corpse_joint_authoring import author_poses
import gari_corpse_skin_fit as core
from transfer_human_corpse_bindings import read_approved


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def valid_natural(mesh):
    accepted, excluded = [], []
    counts = {'normal': 0, 'motion': 0}
    for kind in ('normal', 'motion'):
        for pose in mesh[kind]:
            excess = max((float(angle.get('excess', 0.)) for angle in pose['jointAngles']), default=float('inf'))
            anchor = float(pose['maximumJointError'])
            # Same strict native angular/anchor gate as the shared creature
            # fitter. One male leather normal pose sits 0.00014 degrees past
            # the limit; it remains excluded and coverage reports that fact.
            if excess < 1. and anchor < .01:
                accepted.append(dict(pose, vertices=mesh['vertices'], joints=mesh['joints'],
                                     parents=mesh['parents']))
                counts[kind] += 1
            else:
                excluded.append({'kind': kind, 'scenario': pose['scenario'],
                                 'seconds': pose['seconds'], 'maximumAngularExcessDegrees': excess,
                                 'maximumJointErrorMetres': anchor})
    if not accepted:
        raise ValueError(f'{mesh["key"]}: no valid natural observations')
    return accepted, {'normalAvailable': len(mesh['normal']), 'motionAvailable': len(mesh['motion']),
                      'normalUsed': counts['normal'], 'motionUsed': counts['motion'],
                      'excluded': excluded,
                      'partialNaturalCoverage': counts['normal'] < 4 or counts['motion'] < 12}


def palette(flat, remap, count):
    grouped = np.zeros((count, flat.shape[1]), dtype=np.float64)
    np.add.at(grouped, remap, flat)
    divisor = np.bincount(remap, minlength=count)
    if np.any(divisor == 0):
        raise ValueError('Welded palette has an empty group')
    grouped /= divisor[:, None]
    seam = float(np.max(np.abs(flat - grouped[remap])))
    supports = np.argsort(-grouped, axis=1, kind='stable')[:, :8]
    prior = np.take_along_axis(grouped, supports, axis=1)
    discarded = 1. - prior.sum(axis=1)
    if np.any(prior.sum(axis=1) <= 0.):
        raise ValueError('A corpse vertex has no transferred physical support')
    prior /= prior.sum(axis=1, keepdims=True)
    return supports, prior, seam, float(np.max(np.maximum(discarded, 0.)))


def fit_one(fixture, fixture_path, manifest, entry, mesh, iterations, output_dir, pass_id):
    key = mesh['key']
    if key != entry['key'] or mesh['profileId'] != 'human' or \
            mesh['geometrySHA256'] != entry['geometrySHA256'] or \
            mesh['profileSHA256'] != entry['profileSHA256'] or \
            fixture['sourceSHA256'] != entry['sourceSHA256']:
        raise ValueError(f'Frozen source/profile/geometry mismatch for {key}')
    candidate = manifest.parent / entry['candidate']
    if sha(candidate) != entry['candidateSHA256']:
        raise ValueError(f'Candidate binding changed after manifest: {key}')
    names, transferred, _ = read_approved(candidate, mesh['geometrySHA256'],
                                           mesh['profileSHA256'], mesh['vertexCount'])
    if names != mesh['bones']:
        raise ValueError(f'Candidate physical bone order differs from native fixture: {key}')
    observations = mesh['normal'] + mesh['motion']
    _, baseline_report = baseline(mesh, observations)
    baseline_max = max((row['maximumMetres'] for row in baseline_report), default=float('inf'))
    if baseline_max > 1e-5:
        raise ValueError(f'Native source LBS does not reconstruct ({baseline_max:.8f} m): {key}')
    points, first, remap, edges, _, _ = topology(mesh)
    supports, prior, seam, discarded = palette(transferred, remap, len(points))
    if seam > .025 or discarded > .025:
        raise ValueError(f'Candidate cannot be preserved in a welded top-eight palette: '
                         f'seam={seam:.5f}, discarded={discarded:.5f}: {key}')
    natural, coverage = valid_natural(mesh)
    profile = mesh['profile']
    authored, author_report = author_poses(mesh, profile, 32, 1942)
    training = natural + authored
    arrays = core.pose_arrays(training, mesh['bones'], first, remap, edges, supports)
    if not len(edges):
        raise ValueError(f'No visible cloth edges: {key}')
    row = np.repeat(np.arange(len(edges)), 2)
    incidence = coo_matrix((np.tile([-1., 1.], len(edges)), (row, edges.ravel())),
                           shape=(len(edges), len(points))).tocsr()
    visible = np.zeros(len(points), dtype=np.bool_)
    visible[edges.ravel()] = True
    keep = ~visible
    # Fixed, source-independent settings. Stress never participates in this
    # objective or in support selection; it is evaluated only after fitting.
    tree = core.tree_regularizer(training, first, edges, supports, .0001)
    penalty = np.full((len(points), 1), .0002, dtype=np.float64)
    initial_dense = np.zeros((len(points), len(names)), dtype=np.float64)
    np.put_along_axis(initial_dense, supports, prior, axis=1)
    before = core.metrics(prior, arrays[1], arrays[2], edges, arrays[4])
    fitted, solver = core.fit(prior, prior, arrays[1], arrays[2], edges, incidence,
                              1.5, iterations, .015, penalty, keep, tree,
                              augmented=True, checkpoint=None, early_streak=0)
    dense = np.zeros_like(initial_dense)
    np.put_along_axis(dense, supports, fitted, axis=1)
    stem = entry['candidate'].removesuffix('.bytes')
    binary_path = output_dir / f'{stem}.bytes'
    catalog = write_catalog(binary_path, mesh, dense, remap)
    decoded, decoded_remap, owners = read_catalog(binary_path, mesh)
    if not np.array_equal(decoded_remap, remap) or len(owners) or \
            np.max(np.abs(decoded-dense)) > 2e-6:
        raise ValueError(f'Fitted serialization changed weights/remap: {key}')
    train_after = core.metrics(fitted, arrays[1], arrays[2], edges, arrays[4])
    stress = []
    if mesh['stress']:
        holdout = [dict(pose, vertices=mesh['vertices'], joints=mesh['joints'],
                        parents=mesh['parents']) for pose in mesh['stress']]
        stress_arrays = core.pose_arrays(holdout, mesh['bones'], first, remap, edges, supports)
        stress = {'initial': core.metrics(prior, stress_arrays[1], stress_arrays[2],
                                          edges, stress_arrays[4]),
                  'fitted': core.metrics(fitted, stress_arrays[1], stress_arrays[2],
                                         edges, stress_arrays[4])}
    report = {'status': 'PARTIAL_EQUIPMENT_CANDIDATE_NATIVE_PROBE_REQUIRED',
              'equipmentPass': pass_id,
              'key': key, 'sourceSHA256': fixture['sourceSHA256'],
              'fixtureSHA256': sha(fixture_path), 'manifestSHA256': sha(manifest),
              'inputCandidateSHA256': entry['candidateSHA256'],
              'geometrySHA256': mesh['geometrySHA256'], 'profileSHA256': mesh['profileSHA256'],
              'catalog': catalog, 'binary': str(binary_path),
              'vertices': mesh['vertexCount'], 'weldedVertices': len(points),
              'visibleWeldedVertices': int(visible.sum()), 'visibleEdges': len(edges),
              'palette': {'influencesMaximum': 8, 'sourceSeamWeightSpread': seam,
                          'topEightDiscardedMassMaximum': discarded,
                          'hiddenVerticesFrozen': int(keep.sum())},
              'baselineLBS': {'maximumMetres': baseline_max, 'observations': baseline_report},
              'naturalCoverage': coverage, 'authoring': author_report,
              'optimizer': solver, 'trainingInitial': before,
              'trainingFitted': train_after, 'stressHoldout': stress,
              'acceptance': 'Native fall/revival and visual review remain required; a single equipment pass is partial coverage.'}
    report_path = output_dir / f'{stem}.report.json'
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    return {'key': key, 'report': str(report_path), 'binary': str(binary_path),
            'natural': (coverage['normalUsed'], coverage['motionUsed']),
            'trainingMaximum': max(row['maximum'] for row in train_after),
            'stressMaximum': max((row['maximum'] for row in stress['fitted']), default=None) if stress else None}


def check_reused_footwear(fixture, fixture_path, manifest, entries, output_dir):
    """Pass-3 footwear is the same eight keys fitted in pass 1: holdout only."""
    previous = output_dir.parent / 'fitted-pass-1'
    rows = []
    for mesh in fixture['meshes']:
        entry = entries[mesh['key']]
        if entry['kind'] != 'footwear':
            continue
        stem = entry['candidate'].removesuffix('.bytes')
        report_path = previous / f'{stem}.report.json'
        fitted_path = previous / f'{stem}.bytes'
        prior_report = json.loads(report_path.read_text(encoding='utf-8'))
        if prior_report['key'] != mesh['key'] or \
                prior_report['geometrySHA256'] != mesh['geometrySHA256'] or \
                prior_report['profileSHA256'] != mesh['profileSHA256'] or \
                sha(fitted_path) != prior_report['catalog']['SHA256']:
            raise ValueError(f'Previously fitted footwear does not match pass-3 geometry: {mesh["key"]}')
        _, initial_flat, _ = read_approved(manifest.parent / entry['candidate'],
                                            mesh['geometrySHA256'], mesh['profileSHA256'],
                                            mesh['vertexCount'])
        points, first, remap, edges, _, _ = topology(mesh)
        fitted, serial_remap, owners = read_catalog(fitted_path, mesh)
        if not np.array_equal(remap, serial_remap) or len(owners):
            raise ValueError(f'Pass-3 footwear changed welded topology/contact payload: {mesh["key"]}')
        initial = np.zeros_like(fitted)
        np.add.at(initial, remap, initial_flat)
        initial /= np.bincount(remap)[:, None]
        observations = mesh['normal'] + mesh['motion']
        _, baseline_report = baseline(mesh, observations)
        if max((r['maximumMetres'] for r in baseline_report), default=float('inf')) > 1e-5:
            raise ValueError(f'Pass-3 source LBS reconstruction changed: {mesh["key"]}')
        named = np.arange(len(mesh['bones']))
        row = {'key': mesh['key'], 'fittedPass1SHA256': sha(fitted_path),
               'fixturePass3SHA256': sha(fixture_path), 'sourceSHA256': fixture['sourceSHA256'],
               'normalAndMotion': {}, 'stress': {}}
        for kind, poses in [('normalAndMotion', observations), ('stress', mesh['stress'])]:
            items = [dict(pose, vertices=mesh['vertices'], joints=mesh['joints'],
                          parents=mesh['parents']) for pose in poses]
            arrays = core.pose_arrays(items, mesh['bones'], first, remap, edges, named)
            row[kind] = {'originalTransfer': core.metrics(initial, arrays[1], arrays[2],
                                                            edges, arrays[4]),
                         'fittedPass1': core.metrics(fitted, arrays[1], arrays[2],
                                                     edges, arrays[4])}
        rows.append(row)
    if len(rows) != 8:
        raise ValueError(f'Expected eight reused footwear bindings, got {len(rows)}')
    report = {'status': 'CROSS_OUTFIT_HOLDOUT_ONLY', 'pass': 3,
              'method': 'No fitting or selection on pass-3 footwear observations',
              'fixtureSHA256': sha(fixture_path), 'sourceSHA256': fixture['sourceSHA256'],
              'entries': rows}
    target = output_dir / 'reused-footwear-cross-outfit-holdout.json'
    target.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'status': report['status'], 'entries': len(rows),
                      'report': str(target)}), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pass', dest='pass_id', type=int, choices=range(4), default=0)
    parser.add_argument('--fixture', type=Path)
    parser.add_argument('--manifest', type=Path,
                        default=ROOT / 'unity-client/Library/human-corpse-bindings/candidates/manifest.json')
    parser.add_argument('--output', type=Path)
    parser.add_argument('--mesh', type=int, action='append',
                        help='Fixture index; repeat to fit a selected subset')
    parser.add_argument('--iterations', type=int, default=150)
    args = parser.parse_args()
    if args.fixture is None:
        args.fixture = ROOT / f'unity-client/Library/human-equipment-{args.pass_id}.json'
    if args.output is None:
        args.output = ROOT / f'unity-client/Library/human-corpse-bindings/fitted-pass-{args.pass_id}'
    if args.iterations < 100 or args.iterations > 200:
        raise ValueError('First deterministic fit must use 100-200 iterations')
    if 'assets' in [part.casefold() for part in args.output.resolve().parts]:
        raise ValueError('Candidate output must stay outside Unity Assets')
    fixture = json.loads(args.fixture.read_text(encoding='utf-8-sig'))
    manifest = json.loads(args.manifest.read_text(encoding='utf-8-sig'))
    if fixture['schema'] != 'roa-corpse-training-1' or fixture['species'] != 'human' or \
            len(fixture['meshes']) != (10 if args.pass_id % 2 == 0 else 18) or \
            len(manifest['entries']) != 44:
        raise ValueError(f'Expected native human equipment pass {args.pass_id} and 44 source candidates')
    source = ROOT / fixture['source']
    if sha(source) != fixture['sourceSHA256']:
        raise ValueError('Native Characters FBX changed after frozen fixture')
    entries = {entry['key']: entry for entry in manifest['entries']}
    indices = ([index for index, mesh in enumerate(fixture['meshes'])
                if entries[mesh['key']]['kind'] not in
                (('naked', 'mask', 'footwear') if args.pass_id == 3 else ('naked', 'mask'))]
               if args.mesh is None else args.mesh)
    if any(index < 0 or index >= len(fixture['meshes']) for index in indices):
        raise ValueError('Mesh index outside frozen fixture')
    args.output.mkdir(parents=True, exist_ok=True)
    for index in indices:
        mesh = fixture['meshes'][index]
        if mesh['key'] not in entries:
            raise ValueError(f'No transferred candidate for {mesh["key"]}')
        if entries[mesh['key']]['kind'] in ('naked', 'mask'):
            raise ValueError(f'Exact body/naked binding must remain unchanged: {mesh["key"]}')
        if args.pass_id == 3 and entries[mesh['key']]['kind'] == 'footwear':
            raise ValueError(f'Pass-3 footwear is already fitted in pass 1; use its holdout: {mesh["key"]}')
        result = fit_one(fixture, args.fixture, args.manifest, entries[mesh['key']],
                         mesh, args.iterations, args.output, args.pass_id)
        print(json.dumps(result), flush=True)
    if args.pass_id == 3 and args.mesh is None:
        check_reused_footwear(fixture, args.fixture, args.manifest, entries, args.output)


if __name__ == '__main__':
    main()
