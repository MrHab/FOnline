#if UNITY_EDITOR
using System.IO;
using System.Linq;
using UnityEditor;
using RealmOfAshes.World;
using UnityEngine;

namespace Kromka.EditorTools
{
    /// <summary>Renders one camera into a PNG at a fixed size; shared by the Play Mode audits.</summary>
    internal static class KromkaSceneShot
    {
        internal static void Capture(Camera camera, string path, int width, int height)
        {
            RenderTexture original = camera.targetTexture;
            RenderTexture active = RenderTexture.active;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D pixels = null;
            bool asynchronousShaders = ShaderUtil.allowAsyncCompilation;
            bool? mobileGround = width == 844 && height == 390 ? true
                : width == 1280 && height == 720 ? false : (bool?)null;
            var groundMaterials = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)
                .Where(r => r.enabled).SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null && m.shader.name == RoaGroundTextures.ShaderName)
                .Distinct().Select(m => (material:m, lite:m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword))).ToArray();
            try
            {
                // A just-enabled mobile variant can otherwise render as an
                // absent surface while the Editor compiles it in the background.
                ShaderUtil.allowAsyncCompilation = false;
                // Standard game-size mobile shots exercise the actual lightweight
                // ground variant. Restore every saved material after the render.
                if(mobileGround.HasValue)foreach(var state in groundMaterials)
                    if(mobileGround.Value)state.material.EnableKeyword(RoaGroundTextures.LiteKeyword);
                    else state.material.DisableKeyword(RoaGroundTextures.LiteKeyword);
                target.Create(); camera.targetTexture = target;
                camera.Render(); camera.Render();
                RenderTexture.active = target;
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                pixels.Apply();
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asynchronousShaders;
                foreach(var state in groundMaterials)
                    if(state.lite)state.material.EnableKeyword(RoaGroundTextures.LiteKeyword);
                    else state.material.DisableKeyword(RoaGroundTextures.LiteKeyword);
                camera.targetTexture = original; RenderTexture.active = active;
                if (pixels != null) Object.DestroyImmediate(pixels);
                target.Release(); Object.DestroyImmediate(target);
            }
        }
    }
}
#endif
