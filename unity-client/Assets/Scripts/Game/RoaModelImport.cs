using GLTFast;
using UnityEngine;

namespace RealmOfAshes.Game
{
    internal static class RoaModelImport
    {
        // The editor has no DontDestroyOnLoad player loop. glTFast's default
        // frame-budget agent creates one, so offline previews supply their own.
        internal static GltfImport Create() => new GltfImport(deferAgent:
            Application.isPlaying ? null : new UninterruptedDeferAgent());
    }
}
