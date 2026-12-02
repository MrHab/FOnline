"""Freeze the human-44 authoring inputs outside Unity Library, without Assets writes."""
import gzip
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
LIBRARY = ROOT / 'unity-client/Library'
WORK = LIBRARY / 'human-corpse-bindings'
PACKAGE = ROOT / 'art/authoring/human-corpse-44'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def json_bytes(value):
    return (json.dumps(value, ensure_ascii=False, indent=2) + '\n').encode('utf-8')


def main():
    geometry = (WORK / 'geometry.json').read_bytes()
    approved = (LIBRARY / 'creature-skin-training-human.json').read_bytes()
    transfer = json.loads((WORK / 'candidates/manifest.json').read_text(encoding='utf-8'))
    final = json.loads((WORK / 'final-candidates/manifest.json').read_text(encoding='utf-8'))
    if sha(geometry) != transfer['geometryExportSHA256'] or \
            sha(approved) != transfer['approvedFixtureSHA256'] or \
            transfer['sourceSHA256'] != final['sourceSHA256'] or \
            len(transfer['entries']) != 44 or len(final['entries']) != 44:
        raise ValueError('The input export or 44-key candidate provenance changed')
    fbx = ROOT / 'unity-client/Assets/Synty/PolygonApocalypse/Models/Characters.fbx'
    if sha(fbx.read_bytes()) != transfer['sourceSHA256']:
        raise ValueError('Source Character FBX differs from frozen candidate manifest')
    input_files = {
        'geometry.json': WORK / 'geometry.json',
        'creature-skin-training-human.json': LIBRARY / 'creature-skin-training-human.json',
        **{f'human-equipment-{i}.json': LIBRARY / f'human-equipment-{i}.json'
           for i in range(4)},
        'human-male.bytes': ROOT / 'unity-client/Assets/Resources/RealmOfAshes/CorpseBindings/human-male.bytes',
        'human-female.bytes': ROOT / 'unity-client/Assets/Resources/RealmOfAshes/CorpseBindings/human-female.bytes',
    }
    for sex in ('male', 'female'):
        source_sha = {row['sourceBindingSHA256'] for row in transfer['entries']
                      if row['sex'] == sex}
        if source_sha != {sha(input_files[f'human-{sex}.bytes'].read_bytes())}:
            raise ValueError(f'Approved {sex} body was replaced')
    reports = []
    for pass_id in range(4):
        fixture = input_files[f'human-equipment-{pass_id}.json']
        found = list((WORK / f'fitted-pass-{pass_id}').glob('*.report.json'))
        for path in sorted(found):
            report = json.loads(path.read_text(encoding='utf-8'))
            if report['fixtureSHA256'] != sha(fixture.read_bytes()) or \
                    report['authoring']['samples'] != 32 or \
                    report['authoring']['seed'] != 1942 or \
                    report['status'] != 'PARTIAL_EQUIPMENT_CANDIDATE_NATIVE_PROBE_REQUIRED':
                raise ValueError(f'Nonfrozen fit input or authoring seed: {path}')
            reports.append({
                'key': report['key'], 'pass': pass_id,
                'sourceSHA256': report['sourceSHA256'],
                'fixtureSHA256': report['fixtureSHA256'],
                'inputCandidateSHA256': report['inputCandidateSHA256'],
                'fittedBindingSHA256': report['catalog']['SHA256'],
                'geometrySHA256': report['geometrySHA256'],
                'profileSHA256': report['profileSHA256'],
                'naturalCoverage': report['naturalCoverage'],
                'baselineLBSMaximumMetres': report['baselineLBS']['maximumMetres'],
                'trainingMaximum': max(row['maximum'] for row in report['trainingFitted']),
                'stressHoldoutMaximum': max(row['maximum'] for row in
                                             report['stressHoldout']['fitted'])
                                             if report['stressHoldout'] else None,
            })
        if len(found) != (16 if pass_id == 1 else 8 if pass_id == 0 else 6):
            raise ValueError(f'Incomplete fitted report pass {pass_id}')
    if len(reports) != 36:
        raise ValueError('Expected 36 frozen fitted report summaries')
    holdout_path = WORK / 'fitted-pass-3/reused-footwear-cross-outfit-holdout.json'
    holdout = json.loads(holdout_path.read_text(encoding='utf-8'))
    if len(holdout['entries']) != 8 or holdout['status'] != 'CROSS_OUTFIT_HOLDOUT_ONLY':
        raise ValueError('Incomplete pass-3 footwear holdout')
    holdout_summary = [{
        'key': row['key'], 'fittedPass1SHA256': row['fittedPass1SHA256'],
        'fixturePass3SHA256': row['fixturePass3SHA256'],
        'normalMotionMaximum': max(m['maximum'] for m in row['normalAndMotion']['fittedPass1']),
        'stressMaximum': max(m['maximum'] for m in row['stress']['fittedPass1']),
    } for row in holdout['entries']]
    summaries = {'schema': 'roa.humanCorpseFrozenReportSummary.v1',
                 'configuration': {'physicalInfluencesMaximum': 8,
                                   'fitIterations': 150, 'authoredPoses': 32,
                                   'authoringSeed': 1942,
                                   'naturalGate': 'angularExcess<1deg; jointError<0.01m',
                                   'stressPolicy': 'read only after fit; never optimize or select'},
                 'sourceSHA256': transfer['sourceSHA256'],
                 'fitted': reports, 'crossOutfitFootwearHoldout': holdout_summary}
    metadata = {
        'transfer-candidates-manifest.json': json_bytes(transfer),
        'final-candidates-manifest.json': json_bytes(final),
        'fit-report-summary.json': json_bytes(summaries),
    }
    PACKAGE.mkdir(parents=True, exist_ok=True)
    records = []
    for name, path in input_files.items():
        data = path.read_bytes()
        packed = gzip.compress(data, compresslevel=9, mtime=0)
        target = PACKAGE / f'{name}.gz'
        if target.exists() and target.read_bytes() != packed:
            raise ValueError(f'Existing frozen input differs: {target}')
        target.write_bytes(packed)
        records.append({'name': name, 'sourcePath': str(path.relative_to(ROOT)).replace('\\', '/'),
                        'size': len(data), 'sha256': sha(data),
                        'archive': target.name, 'compressedSize': len(packed),
                        'compressedSHA256': sha(packed)})
    for name, data in metadata.items():
        target = PACKAGE / name
        if target.exists() and target.read_bytes() != data:
            raise ValueError(f'Existing frozen metadata differs: {target}')
        target.write_bytes(data)
    manifest = {'schema': 'roa.humanCorpseFrozenInputs.v1',
                'status': 'FROZEN_PRE_NATIVE_PROMOTION',
                'sourceFBX': str(fbx.relative_to(ROOT)).replace('\\', '/'),
                'sourceFBXSHA256': transfer['sourceSHA256'],
                'geometryExportSchema': json.loads(geometry)['schema'],
                'canonicalTransferMode': 'legacy-v1-root-bindpose-correction',
                'transferCandidateManifestSHA256': sha((WORK / 'candidates/manifest.json').read_bytes()),
                'finalCandidateManifestSHA256': sha((WORK / 'final-candidates/manifest.json').read_bytes()),
                'files': records}
    target = PACKAGE / 'manifest.json'
    data = json_bytes(manifest)
    if target.exists() and target.read_bytes() != data:
        raise ValueError('Existing frozen manifest differs')
    target.write_bytes(data)
    print(json.dumps({'archive': str(PACKAGE), 'inputs': len(records),
                      'rawBytes': sum(row['size'] for row in records),
                      'compressedBytes': sum(row['compressedSize'] for row in records),
                      'fitSummaries': len(reports), 'holdoutSummaries': len(holdout_summary)}))


if __name__ == '__main__':
    main()
