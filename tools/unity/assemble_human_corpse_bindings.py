"""Assemble 44 review-only human bindings from exact and fitted candidates.

Reads Library artifacts, verifies their geometry/profile fingerprints and
hashes, and writes only a Library manifest. It never promotes bytes to Assets.
"""
import hashlib
import json
from pathlib import Path

from transfer_human_corpse_bindings import read_approved

ROOT = Path(__file__).resolve().parents[2]
LIBRARY = ROOT / 'unity-client/Library/human-corpse-bindings'


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    original_path = LIBRARY / 'candidates/manifest.json'
    original = json.loads(original_path.read_text(encoding='utf-8'))
    if len(original['entries']) != 44:
        raise ValueError('Expected 44 transferred human candidates')
    fitted = {}
    for pass_id in range(4):
        directory = LIBRARY / f'fitted-pass-{pass_id}'
        for report_path in directory.glob('*.report.json'):
            report = json.loads(report_path.read_text(encoding='utf-8'))
            if report['status'] != 'PARTIAL_EQUIPMENT_CANDIDATE_NATIVE_PROBE_REQUIRED':
                raise ValueError(f'Unreviewed fitted status: {report_path}')
            key = report['key']
            if key in fitted:
                raise ValueError(f'Two fitted binaries compete for {key}')
            binary = Path(report['binary'])
            if sha(binary) != report['catalog']['SHA256']:
                raise ValueError(f'Fitted binary changed after report: {key}')
            fitted[key] = (binary, report, pass_id)
    if len(fitted) != 36:
        raise ValueError(f'Expected 36 unique fitted clothes/shoes, got {len(fitted)}')
    rows = []
    keys = set()
    for source in original['entries']:
        key = source['key']
        if key in keys:
            raise ValueError(f'Duplicate original key: {key}')
        keys.add(key)
        exact = source['kind'] in ('naked', 'mask')
        if exact:
            binary = LIBRARY / 'candidates' / source['candidate']
            if key in fitted or source['method'] not in ('approved-original', 'exact-vertex-index'):
                raise ValueError(f'Exact human body must not be fitted: {key}')
            pass_id = None
            report_path = None
        else:
            if key not in fitted:
                raise ValueError(f'Missing fitted human outfit: {key}')
            binary, report, pass_id = fitted[key]
            if report['geometrySHA256'] != source['geometrySHA256'] or \
                    report['profileSHA256'] != source['profileSHA256'] or \
                    report['sourceSHA256'] != source['sourceSHA256'] or \
                    report['inputCandidateSHA256'] != source['candidateSHA256']:
                raise ValueError(f'Fitted source fingerprints differ: {key}')
            report_path = binary.with_suffix('.report.json')
        names, weights, _ = read_approved(binary, source['geometrySHA256'],
                                           source['profileSHA256'],
                                           int(key.split('|')[2]))
        if len(names) != 16 or len(weights) != int(key.split('|')[2]):
            raise ValueError(f'Invalid final human physical palette: {key}')
        rows.append({'key': key, 'kind': source['kind'],
                     'binding': str(binary.relative_to(ROOT)).replace('\\', '/'),
                     'bindingSHA256': sha(binary), 'geometrySHA256': source['geometrySHA256'],
                     'profileSHA256': source['profileSHA256'],
                     'sourceSHA256': source['sourceSHA256'],
                     'sourceCandidateSHA256': source['candidateSHA256'],
                     'method': 'exact-original' if exact else 'fit-150-author32-seed1942',
                     'fittedPass': pass_id,
                     'fitReport': str(report_path.relative_to(ROOT)).replace('\\', '/')
                        if report_path else None})
    manifest = {'schema': 'roa.humanCorpseReviewBindings.v1',
                'status': 'CANDIDATE_NATIVE_PROBE_REQUIRED',
                'sourceSHA256': original['sourceSHA256'],
                'transferManifestSHA256': sha(original_path),
                'exactBindings': 8, 'fittedBindings': 36, 'entries': rows}
    target = LIBRARY / 'review-bindings-manifest.json'
    pending = target.with_suffix('.json.pending')
    pending.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n',
                       encoding='utf-8')
    pending.replace(target)
    print(json.dumps({'status': manifest['status'], 'entries': len(rows),
                      'exact': 8, 'fitted': 36, 'manifest': str(target)}))


if __name__ == '__main__':
    main()
