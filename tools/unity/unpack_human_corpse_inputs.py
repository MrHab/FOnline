"""Verify and unpack frozen human corpse authoring inputs into a scratch folder."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_PACKAGE = ROOT / 'art/authoring/human-corpse-44'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--package', type=Path, default=DEFAULT_PACKAGE)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    if 'assets' in [part.casefold() for part in output.parts]:
        raise ValueError('Frozen authoring inputs cannot be unpacked under Unity Assets')
    manifest = json.loads((args.package / 'manifest.json').read_text(encoding='utf-8'))
    if manifest['schema'] != 'roa.humanCorpseFrozenInputs.v1' or len(manifest['files']) != 8:
        raise ValueError('Unexpected frozen human input package')
    output.mkdir(parents=True, exist_ok=True)
    for record in manifest['files']:
        name = record['name']
        if Path(name).name != name:
            raise ValueError(f'Invalid package filename: {name}')
        packed = (args.package / record['archive']).read_bytes()
        if sha(packed) != record['compressedSHA256'] or len(packed) != record['compressedSize']:
            raise ValueError(f'Compressed archive checksum mismatch: {name}')
        data = gzip.decompress(packed)
        if sha(data) != record['sha256'] or len(data) != record['size']:
            raise ValueError(f'Unpacked input checksum mismatch: {name}')
        target = output / name
        if target.exists() and target.read_bytes() != data:
            raise ValueError(f'Existing output differs: {target}')
        target.write_bytes(data)
    print(json.dumps({'verifiedInputs': len(manifest['files']), 'output': str(output)}))


if __name__ == '__main__':
    main()
