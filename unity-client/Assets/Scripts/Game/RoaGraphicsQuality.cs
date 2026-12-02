using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    /// <summary>URP settings for the existing quality menu; authored assets stay unchanged.</summary>
    public static class RoaGraphicsQuality
    {
        private static readonly Dictionary<int, UniversalRenderPipelineAsset> RuntimeAssets =
            new Dictionary<int, UniversalRenderPipelineAsset>();

        public static int RecommendedIndex(bool mobile, int ramMb, int videoMb, int threads, int current)
        {
            if (videoMb > 0 && videoMb <= 2048) return 0;
            if (mobile || (ramMb > 0 && ramMb <= 8192) || (videoMb > 0 && videoMb <= 4096)
                || (threads > 0 && threads <= 4)) return 1;
            return current;
        }

        public static void Apply(int index)
        {
            index = Mathf.Clamp(index, 0, QualitySettings.names.Length - 1);
            QualitySettings.SetQualityLevel(index, true);
            if (!RuntimeAssets.TryGetValue(index, out var runtime) || runtime == null)
            {
                var authored = QualitySettings.renderPipeline as UniversalRenderPipelineAsset
                    ?? GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
                if (authored == null) return;
                runtime = Object.Instantiate(authored);
                runtime.name = "Roa runtime " + QualitySettings.names[index];
                runtime.hideFlags = HideFlags.DontSave;
                if (index <= 1)
                {
                    runtime.shadowDistance = 0f;
                    runtime.supportsHDR = false;
                    runtime.msaaSampleCount = 1;
                    // The authored low profile retains vertex lighting variants in
                    // the build. QualitySettings.pixelLightCount does not control URP.
                    runtime.maxAdditionalLightsCount = index == 0 ? 1 : 2;
                }
                RuntimeAssets[index] = runtime;
            }
            // Keep every preset at native resolution, including cached profiles
            // when switching back from another quality level.
            runtime.renderScale = 1f;
            QualitySettings.renderPipeline = runtime;
        }
    }
}
