"""Install reviewed-format corpse weights as editor-only candidates.

This never accepts a model for production. Native and visual acceptance is a
separate step. The binary embeds immutable source-geometry/profile fingerprints.
"""
import argparse
import hashlib
import json
import pathlib
import shutil

ROOT = pathlib.Path(__file__).resolve().parents[2]
DEST = ROOT / 'unity-client/Assets/Resources/RealmOfAshes/CorpseBindings'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    args = argparse.ArgumentParser()
    args.add_argument('--human-manifest', type=pathlib.Path)
    args.add_argument('--allow-profile-change', action='store_true',
                      help='Explicitly replace a profile after a new native authoring export')
    args.add_argument('--creature', action='append', default=[],
                      help='Path to a fit .report.json (adjacent .bytes required)')
    options = args.parse_args()
    catalog_path = DEST / 'catalog.json'
    catalog = json.loads(catalog_path.read_text(encoding='utf-8-sig'))
    entries = {entry['key']: entry for entry in catalog['entries']}
    installs = []
    if options.human_manifest:
        manifest = json.loads(options.human_manifest.read_text(encoding='utf-8-sig'))
        if len(manifest['entries']) != 44:
            raise ValueError('Expected complete 44 human binding set')
        for row in manifest['entries']:
            old = entries[row['key']]
            path = old['path'].split('/')[-1]
            installs.append((row, ROOT / row['binding'], path))
    for name in options.creature:
        report_path = pathlib.Path(name)
        report = json.loads(report_path.read_text(encoding='utf-8-sig'))
        binary = report_path.with_name(report_path.name.replace('.report.json', '.bytes'))
        data = binary.read_bytes()
        row = dict(key=report['mesh'], sourceSHA256=report['sourceSHA256'],
                   geometrySHA256=data[8:40].hex(), profileSHA256=data[40:72].hex(),
                   bindingSHA256=report['catalog']['SHA256'])
        installs.append((row, binary, report['species']))
    # Validate every input before mutating any installed asset.
    for row, binary, name in installs:
        data = binary.read_bytes()
        if data[:8] != b'ROACSK1\0' or sha(data) != row['bindingSHA256']:
            raise ValueError(f'Invalid binding/checksum: {binary}')
        old = entries.get(row['key'])
        if old is not None:
            for field in ('geometrySHA256', 'profileSHA256', 'sourceSHA256'):
                if row[field] != old[field] and not (field == 'profileSHA256' and options.allow_profile_change):
                    raise ValueError(f'{field} changed: {row["key"]}')
        else:
            recipe = json.loads((ROOT / 'art/models/creature-ragdoll/profiles.json').read_text(encoding='utf-8-sig'))
            authored = next(p for p in recipe['profiles'] if p['id'] == row['key'].split('|')[0])
            if sha((ROOT / authored['source']).read_bytes()) != row['sourceSHA256']:
                raise ValueError('Source differs from authored recipe')
        if data[8:40].hex() != row['geometrySHA256'] or data[40:72].hex() != row['profileSHA256']:
            raise ValueError(f'Binary fingerprint mismatch: {binary}')
    for row, binary, name in installs:
        target = DEST / (name + '.bytes')
        shutil.copyfile(binary, target)
        entry = entries.setdefault(row['key'], {field: row[field] for field in
            ('key', 'sourceSHA256', 'geometrySHA256', 'profileSHA256')})
        entry['profileSHA256'] = row['profileSHA256']
        entry['path'] = 'RealmOfAshes/CorpseBindings/' + name
        # Preserve the already accepted two naked humans; all added variants
        # remain blocked in ordinary play until native acceptance.
        if entry.get('authoring', False) or not row['key'].startswith('human|SM_Chr_'):
            entry['authoring'] = True
    catalog['entries'] = [entries[key] for key in sorted(entries)]
    catalog_path.write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'installed': len(installs), 'productionAcceptance': False}))


if __name__ == '__main__':
    main()
