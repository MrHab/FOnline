"""Compare recreated 44 human bindings with frozen pre-promotion hashes."""
import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_PACKAGE = ROOT / 'art/authoring/human-corpse-44'


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--package', type=Path, default=DEFAULT_PACKAGE)
    parser.add_argument('--workspace', type=Path, required=True)
    args = parser.parse_args()
    baseline_transfer = json.loads((args.package / 'transfer-candidates-manifest.json').read_text())
    baseline_final = json.loads((args.package / 'final-candidates-manifest.json').read_text())
    current_transfer = json.loads((args.workspace / 'candidates/manifest.json').read_text())
    current_final = json.loads((args.workspace / 'final-candidates/manifest.json').read_text())
    for label, baseline, current, field, folder, filename in (
        ('transfer', baseline_transfer, current_transfer, 'candidateSHA256', 'candidates', 'candidate'),
        ('final', baseline_final, current_final, 'bindingSHA256', 'final-candidates', 'binding'),
    ):
        expected = {row['key']: row[field] for row in baseline['entries']}
        actual = {row['key']: row[field] for row in current['entries']}
        if len(expected) != 44 or actual != expected:
            differing = sorted(key for key in expected.keys() | actual.keys()
                               if expected.get(key) != actual.get(key))
            raise ValueError(f'{label}: {len(differing)} binding hashes differ: {differing[:8]}')
        for row in current['entries']:
            path = args.workspace / folder / Path(row[filename]).name
            if sha(path) != expected[row['key']]:
                raise ValueError(f'{label} file differs from its recorded SHA: {row["key"]}')
    print(json.dumps({'transferBindingsMatched': 44, 'finalBindingsMatched': 44,
                      'workspace': str(args.workspace.resolve())}))


if __name__ == '__main__':
    main()
