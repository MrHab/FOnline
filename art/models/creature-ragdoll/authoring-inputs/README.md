# Frozen creature skin authoring inputs

This package preserves the exact input bytes and evidence for eight **candidate**
corpse skins. It does not turn a candidate into an accepted native ragdoll. Native
physics and visual acceptance must use the separate holdout scenarios.

Each species directory contains deterministic gzip archives of its fixture,
reviewed anchors, and original fit report, plus the exact candidate `.bytes`
catalog. `manifest.json` records SHA-256 of both archive and decompressed bytes,
the original source paths, coverage, solver settings, and the reproduction
arguments. `reproduce.py` verifies the report's fixture and anchor hashes and
the report/catalog hash. The source meshes and geometry are not repackaged or
modified. No optimizer state, checkpoint, training log, or stress pose is used
as a training input.

Three historical source manifests are also archived byte-for-byte. They are
provenance only; the portable commands below use the package manifest and do
not depend on paths recorded in those older files.

| Species | Frozen fixture identity | Natural poses used (normal, motion) | Author samples | Iteration cap |
| --- | --- | ---: | ---: | ---: |
| Burned | initial | 4, 9 | 32 | 600 |
| Dustling | **native v2**, after hinge axis revision | 4, 11 | 64 | 300 |
| Fold | **allhull**, before the later impulse revision | 3, 12 | 128 | 600 |
| Lantern | hybrid remediation, frozen 4 normal + 12 motion | 4, 12 | 128 | 600 |
| Listener | flesh full | 4, 9 | 64 | 300 |
| Mourner | initial | 3, 4 | 64 | 600 |
| Rat | initial | 3, 5 | 64 | 600 |
| Rykhlyak | flesh slope | 1, 3 | 64 | 300 |

The fit reports document pose exclusions and early stopping. The command
arguments are reconstructed from the archived report's objective and packaged
settings; original shell history is not available for every candidate. In
particular, Fold has no source frame mapping, while the other seven do.

The Lantern package contains candidate `9c51264d...` from the frozen hybrid
fixture. All 16 stress poses were held out of fitting. Its worst authored
limit pose reached 2.040 stretch, so the 1.65 optimization target was missed;
this is recorded as a candidate, not an offline acceptance. The separate
native gate remains strictly below 2 on real physical scenarios and is not
relaxed by that authored result. Native acceptance is recorded by the review
pipeline after the full scenario run, not by this package.

Historical Brahmin authoring evidence remains archived separately in
[`brahmin-k-rigidskull-native8`](brahmin-k-rigidskull-native8/README.md)
and ignored local recovery. It is excluded from this active eight-species
manifest, reproduction selection, and native acceptance.

Use the bundled Python 3.12 runtime with NumPy and SciPy from
`unity-client/Library/gari-skin-experiment-deps`:

```powershell
$env:PYTHONPATH = 'unity-client/Library/gari-skin-experiment-deps'
$python = 'C:\Users\Эмиль\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe'
& $python art/models/creature-ragdoll/authoring-inputs/reproduce.py
& $python art/models/creature-ragdoll/authoring-inputs/reproduce.py --species listener
```

The first command verifies all eight frozen candidates without fitting. The
second verifies all eight, then expands Listener's fixture and anchors under
`unity-client/Library/creature-authoring-reproduction/listener/`, runs one fit,
and compares its output SHA-256 with the archived candidate. Replace
`listener` with another species to reproduce that one. Run one fit at a time
because each optimization can use substantial memory. The script rejects a
changed fit tool, so a different code revision cannot silently masquerade as
reproduction. It writes no file to Unity `Assets`.
