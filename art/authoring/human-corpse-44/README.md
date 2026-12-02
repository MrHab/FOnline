# Frozen human corpse skin inputs

This package freezes the inputs used to author 44 human corpse bindings **before** the native equipment re-probe. It does not contain accepted runtime bindings, optimizer state, checkpoints, Unity logs, or mutable `Library` caches. Do not use the bindings as production assets until the native probes pass.

`manifest.json` records SHA-256 for the original bytes and their deterministic gzip copies. The eight compressed inputs are the Unity geometry export, approved human-base fixture, four equipment fixtures, and the two approved base-body bindings. `transfer-candidates-manifest.json` and `final-candidates-manifest.json` preserve the 44-key hash lists. `fit-report-summary.json` keeps the 36 fit coverage/metric summaries and eight independent pass-3 footwear holdouts without solver traces.

The source FBX remains at `unity-client/Assets/Synty/PolygonApocalypse/Models/Characters.fbx` in the repository; its SHA-256 is in `manifest.json`. The frozen export uses the legacy v1 coordinate convention; `transfer_human_corpse_bindings.py` applies its root-bindpose correction once. Future v2 exports declare `approved-root-bindpose-rebased` and are not corrected again.

## Reproduce in an isolated checkout

Use Python 3.12 with NumPy 2.3.5 and SciPy 1.18.1 (`tools/blender/requirements-creature-corpse-skin.txt`). Run these PowerShell commands from the repository root. The work directory stays under Unity `Library`; none of the commands writes to `Assets`.

```powershell
$work = 'unity-client/Library/human-corpse-repro'
python tools/unity/unpack_human_corpse_inputs.py --output $work
python tools/unity/transfer_human_corpse_bindings.py --geometry "$work/geometry.json" --fixture "$work/creature-skin-training-human.json" --bindings $work --output "$work/candidates"
foreach ($pass in 0..3) {
  python tools/unity/fit_human_corpse_clothes.py --pass $pass --fixture "$work/human-equipment-$pass.json" --manifest "$work/candidates/manifest.json" --output "$work/fitted-pass-$pass" --iterations 150
}
python tools/unity/finalize_human_corpse_bindings.py --workspace $work
python tools/unity/verify_human_corpse_reproduction.py --workspace $work
```

The fit uses eight physical influences per vertex at most, 32 deterministic authored poses with seed `1942`, and natural poses only when angular excess is below 1° and joint error below 0.01 m. Stress poses are read after fitting as a holdout; they do not affect support selection, optimization, or model selection. The verifier requires all 44 transfer and all 44 final binding SHA-256 values to match this frozen package. Native falling, revival, visual checks, and four equipment passes remain separate acceptance steps.
