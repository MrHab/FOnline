using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaRoofCutaway
    {
        private static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int[] AlbedoProperties = {
            Shader.PropertyToID("_BaseMap"), Shader.PropertyToID("baseColorTexture"),
            Shader.PropertyToID("_Albedo_Map"), Shader.PropertyToID("_LairAlbedo"),
            Shader.PropertyToID("_MainTex"), Shader.PropertyToID("_GroundAlbedo"),
        };
        private static readonly int[] AlphaCutoffs = {
            Shader.PropertyToID("_Alpha_Clip_Threshold"), Shader.PropertyToID("_Cutoff"),
            Shader.PropertyToID("alphaCutoff"),
        };
        private readonly Dictionary<Texture2D, RoaCutawayAlphaMask> _cutawayAlphaMasks =
            new Dictionary<Texture2D, RoaCutawayAlphaMask>();

        public static bool UsesCutawayAlphaClip(Material material)
            => material != null && (material.IsKeywordEnabled("_ALPHATEST_ON")
                || material.HasProperty(AlphaClipId) && material.GetFloat(AlphaClipId) > .5f
                || material.GetTag("RenderType", false, "") == "TransparentCutout");

        public static bool TryGetCutawayAlbedo(Material material, out int slot, out Texture texture)
        {
            foreach (int property in AlbedoProperties)
            {
                if (!material.HasProperty(property)) continue;
                texture = material.GetTexture(property);
                if (texture == null) continue;
                slot = property;
                return true;
            }
            slot = 0;
            texture = null;
            return false;
        }

        private static float CutawayAlphaCutoff(Material material)
        {
            foreach (int property in AlphaCutoffs)
                if (material.HasProperty(property)) return material.GetFloat(property);
            return .5f;
        }

        private readonly struct CutawayAlpha
        {
            public readonly RoaCutawayAlphaMask Mask;
            public readonly Vector2 Scale, Offset;
            public readonly TextureWrapMode WrapU, WrapV;
            public readonly float Cutoff;

            public CutawayAlpha(RoaCutawayAlphaMask mask, Texture2D texture, Material material, int slot)
            {
                Mask = mask;
                Scale = material.GetTextureScale(slot);
                Offset = material.GetTextureOffset(slot);
                WrapU = texture.wrapModeU;
                WrapV = texture.wrapModeV;
                Cutoff = CutawayAlphaCutoff(material);
            }

            public Vector2 Transform(Vector2 uv) => Vector2.Scale(uv, Scale) + Offset;
        }

        private CutawayAlpha GetCutawayAlpha(Material material)
        {
            if (!UsesCutawayAlphaClip(material) || !TryGetCutawayAlbedo(material, out int slot, out Texture texture)
                || !(texture is Texture2D image)) return default;
            if (!_cutawayAlphaMasks.TryGetValue(image, out RoaCutawayAlphaMask mask))
            {
                mask = RoaCutawayAlphaMask.Find(image);
                _cutawayAlphaMasks.Add(image, mask);
            }
            return mask == null ? default : new CutawayAlpha(mask, image, material, slot);
        }
    }
}
