# Brahmin rigid-skull K-frame candidate

This is historical research material. Brahmin is excluded from the active
recipe, candidate manifest, native acceptance, and game.

This package contains a **candidate, not a native-accepted binding**. It uses
the unchanged K-frame source fixture and experimental native report frozen
here, plus the reviewed anchors. The approved GLB, runtime scale and Gari fitter
are unchanged.

Every vertex owned by the reviewed nearest-geodesic `Head` or `Head.R` region
is bound with weight 1 to its respective head bone. The single trainable
topological transition ring lies **outside** each head, on Neck2/Neck3 or
Neck2.R/Neck3.R. Head has 180 rigid unique vertices (738 flat); Head.R has
169 (689 flat). Across valid natural plus authored poses and the independent
stress holdout, both head-owner regions retain rigid volume 1, minor PCA ratio
1 and zero p95 displacement from their rigid bone.

The fit used 3 valid normal, 10 valid motion and 64 authored poses (seed 1942,
cap 300). Fifteen stress poses were evaluated only after fitting. The 1.65
**optimization target was not met**: maximum training stretch is 1.933905;
stress holdout maximum is 1.665642. Both are below the existing native edge
limit 2, which must still be checked in a separate Unity run. The worst
training edge is 548–594 on author-limit-10, owned by Neck3.R and Neck2.R,
outside the rigid head region. No runtime range or acceptance criterion was
relaxed.

Candidate `candidate.bytes` is 127,000 bytes with SHA-256
`7973de127b2d95ca4355c3ca2c5a8f16b074996c21dc565769c7523f38599ac4`.
`manifest.json` records exact fixture, anchor, tool, profile, binary and fit
report hashes. The archived fit report has SHA-256
`e83fef9e77c11d13a755991c0230aaa54e3aac177bf96bb0547a4e7708f23548`.

To reproduce from the repository root, decompress this folder's
`fixture.json.gz` to
`unity-client/Library/brahmin-k-rigidskull-native8/fixture.json` and this folder's
`anchors.json.gz` to
`unity-client/Library/brahmin-k-rigidskull-native8/anchors.json`; verify the
input hashes in `manifest.json`. Then run:

```powershell
$python = 'C:\Users\Эмиль\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe'
$env:PYTHONPATH = (Resolve-Path -LiteralPath 'unity-client/Library/gari-skin-experiment-deps').Path
& $python tools/blender/build_creature_corpse_skin.py `
  --fixture unity-client/Library/brahmin-k-rigidskull-native8/fixture.json `
  --anchors unity-client/Library/brahmin-k-rigidskull-native8/anchors.json `
  --output unity-client/Library/BrahminCorpseSkin-K-rigidskull-author64-300 `
  --mesh 0 --fit --valid-natural-only --allow-incomplete-training `
  --geodesic-contacts --map-source-frame --author-samples 64 `
  --author-seed 1942 --iterations 300
```

Only ignored `unity-client/Library` output is written. Compare the resulting
`.bytes` SHA-256 to the packaged candidate. The separate Unity native review
determines whether this candidate is acceptable.
