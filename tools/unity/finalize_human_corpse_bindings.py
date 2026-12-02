"""Stage one review-only 44-key human corpse binding set in Unity Library.

No file under Assets is written. The 36 clothing/footwear palettes come from
the fixed 150-iteration fit; the two approved bodies and six exact-index masks
retain their transfer bytes. Pass-3 repeats pass-1 footwear as a holdout.
"""
import argparse
import hashlib
import json
from pathlib import Path

import numpy as np

from transfer_human_corpse_bindings import read_approved

ROOT = Path(__file__).resolve().parents[2]
LIBRARY = ROOT / 'unity-client/Library/human-corpse-bindings'
DEST = LIBRARY / 'final-candidates'


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def relative(path):
    return str(path.relative_to(ROOT)).replace('\\', '/')


def load(path):
    return json.loads(path.read_text(encoding='utf-8'))


def parse_weights(path, source):
    count = int(source['key'].split('|')[2])
    names, flat, binary = read_approved(path, source['geometrySHA256'],
                                        source['profileSHA256'], count)
    if names != source['physicalBoneNames'] or len(flat) != count:
        raise ValueError(f'Physical rig or palette length changed: {source["key"]}')
    nonzero = np.count_nonzero(flat > 1e-7, axis=1)
    if nonzero.max() > 8 or np.max(np.abs(flat.sum(axis=1) - 1.)) > 1e-4:
        raise ValueError(f'Invalid top-eight palette: {source["key"]}')
    return flat, binary, int(nonzero.max())


def main():
    global LIBRARY, DEST
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--workspace', type=Path, default=LIBRARY,
                        help='Directory containing geometry.json, candidates, and fitted-pass-N')
    args = parser.parse_args()
    LIBRARY = args.workspace.resolve()
    if 'assets' in [part.casefold() for part in LIBRARY.parts]:
        raise ValueError('Review candidates must stay outside Unity Assets')
    DEST = LIBRARY / 'final-candidates'
    geometry_path = LIBRARY / 'geometry.json'
    geometry = load(geometry_path)
    if geometry['schema'] != 'roa.humanCorpseGeometry.v1':
        raise ValueError('Frozen legacy geometry changed; review the canonical migration')
    original_path = LIBRARY / 'candidates/manifest.json'
    original = load(original_path)
    if original['geometryExportSHA256'] != digest(geometry_path) or \
            original['sourceSHA256'] != geometry['sourceSHA256'] or len(original['entries']) != 44:
        raise ValueError('Transferred candidate provenance changed')
    geometry_by_key = {row['key']: row for row in geometry['meshes']}
    if len(geometry_by_key) != 44:
        raise ValueError('Expected 44 unique exported mesh keys')
    fitted = {}
    for pass_id in range(4):
        for report_path in sorted((LIBRARY / f'fitted-pass-{pass_id}').glob('*.report.json')):
            report = load(report_path)
            key = report['key']
            if key in fitted or report.get('equipmentPass', 0) != pass_id or \
                    report['status'] != 'PARTIAL_EQUIPMENT_CANDIDATE_NATIVE_PROBE_REQUIRED':
                raise ValueError(f'Duplicate or invalid fit: {key}')
            binary = Path(report['binary'])
            if digest(binary) != report['catalog']['SHA256']:
                raise ValueError(f'Fitted binary changed: {key}')
            fitted[key] = (binary, report, report_path, pass_id)
    if len(fitted) != 36:
        raise ValueError(f'Expected 36 unique fitted keys, got {len(fitted)}')
    holdout_path = LIBRARY / 'fitted-pass-3/reused-footwear-cross-outfit-holdout.json'
    holdout = load(holdout_path)
    if holdout['status'] != 'CROSS_OUTFIT_HOLDOUT_ONLY' or \
            holdout['sourceSHA256'] != original['sourceSHA256']:
        raise ValueError('Pass-3 footwear holdout changed')
    held = {row['key']: row for row in holdout['entries']}
    if len(held) != 8:
        raise ValueError('Pass-3 must hold out exactly eight footwear keys')

    DEST.mkdir(parents=True, exist_ok=True)
    rows = []
    seen = set()
    counts = {'exact': 0, 'fitted': 0, 'footwearHoldout': 0}
    for source in original['entries']:
        key = source['key']
        if key in seen or key not in geometry_by_key:
            raise ValueError(f'Duplicate or unknown mesh key: {key}')
        seen.add(key)
        geo = geometry_by_key[key]
        if geo['geometrySHA256'] != source['geometrySHA256'] or \
                geometry['profileSHA256'] != source['profileSHA256'] or \
                source['sourceSHA256'] != original['sourceSHA256']:
            raise ValueError(f'Geometry/profile/source differs: {key}')
        exact = source['kind'] in ('naked', 'mask')
        if exact:
            if key in fitted or source['method'] not in ('approved-original', 'exact-vertex-index'):
                raise ValueError(f'Exact body/mask has a fitted candidate: {key}')
            binary = LIBRARY / 'candidates' / source['candidate']
            report = None
            report_path = None
            pass_id = None
            counts['exact'] += 1
        else:
            if key not in fitted:
                raise ValueError(f'No fitted clothing binding: {key}')
            binary, report, report_path, pass_id = fitted[key]
            if report['geometrySHA256'] != source['geometrySHA256'] or \
                    report['profileSHA256'] != source['profileSHA256'] or \
                    report['sourceSHA256'] != source['sourceSHA256'] or \
                    report['inputCandidateSHA256'] != source['candidateSHA256'] or \
                    report['manifestSHA256'] != digest(original_path):
                raise ValueError(f'Fitted report provenance differs: {key}')
            counts['fitted'] += 1
        if exact and digest(binary) != source['candidateSHA256']:
            raise ValueError(f'Exact candidate changed: {key}')
        flat, raw, influence_max = parse_weights(binary, source | {
            'physicalBoneNames': geo['physicalBoneNames']})
        out = DEST / source['candidate']
        pending = out.with_suffix(out.suffix + '.pending')
        pending.write_bytes(raw)
        pending.replace(out)
        copied_flat, copied, copied_influence_max = parse_weights(out, source | {
            'physicalBoneNames': geo['physicalBoneNames']})
        if copied != raw or not np.array_equal(copied_flat, flat) or \
                copied_influence_max != influence_max:
            raise ValueError(f'Catalog top-eight roundtrip changed: {key}')
        row = {'key': key, 'kind': source['kind'], 'binding': relative(out),
               'bindingSHA256': digest(out), 'sourceSHA256': source['sourceSHA256'],
               'profileSHA256': source['profileSHA256'],
               'geometrySHA256': source['geometrySHA256'],
               'vertexCount': len(flat), 'influencesMaximum': influence_max,
               'sourceCandidateSHA256': source['candidateSHA256'],
               'method': 'exact-approved-or-index' if exact else 'fixed-150-author32-seed1942',
               'fittedPass': pass_id, 'fitReport': relative(report_path) if report_path else None,
               'naturalCoverage': report['naturalCoverage'] if report else None,
               'trainingMaximum': max((metric['maximum'] for metric in report['trainingFitted']),
                                      default=None) if report else None,
               'stressHoldoutMaximum': max((metric['maximum'] for metric in
                                            report['stressHoldout']['fitted']), default=None)
                                            if report and report['stressHoldout'] else None}
        if source['kind'] == 'footwear':
            if pass_id != 1 or key not in held or held[key]['fittedPass1SHA256'] != digest(out):
                raise ValueError(f'Pass-3 footwear must reuse pass-1 weights: {key}')
            row['crossOutfitHoldout'] = relative(holdout_path)
            row['crossOutfitNormalMotionMaximum'] = max(
                metric['maximum'] for metric in held[key]['normalAndMotion']['fittedPass1'])
            row['crossOutfitStressMaximum'] = max(
                metric['maximum'] for metric in held[key]['stress']['fittedPass1'])
            counts['footwearHoldout'] += 1
        rows.append(row)
    if len(rows) != 44 or counts != {'exact': 8, 'fitted': 36, 'footwearHoldout': 8}:
        raise ValueError(f'Incomplete final candidate set: {counts}')
    files = {path.name for path in DEST.glob('*.bytes')}
    if files != {Path(row['binding']).name for row in rows}:
        raise ValueError('Final candidate folder contains stale or missing bytes')
    manifest = {'schema': 'roa.humanCorpseFinalCandidates.v1',
                'status': 'NATIVE_EQUIPMENT_REPROBE_REQUIRED',
                'sourceSHA256': original['sourceSHA256'],
                'profileSHA256': geometry['profileSHA256'],
                'frozenGeometryExportSchema': geometry['schema'],
                'canonicalTransferMode': 'legacy-v1-root-bindpose-correction; new v2 exports are already rebased',
                'geometryExportSHA256': digest(geometry_path),
                'transferManifestSHA256': digest(original_path),
                'pass3FootwearHoldoutSHA256': digest(holdout_path),
                'counts': counts, 'entries': rows}
    target = DEST / 'manifest.json'
    pending = target.with_suffix('.json.pending')
    pending.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n',
                       encoding='utf-8')
    pending.replace(target)
    print(json.dumps({'status': manifest['status'], 'counts': counts,
                      'bindings': len(rows), 'manifest': str(target)}))


if __name__ == '__main__':
    main()
