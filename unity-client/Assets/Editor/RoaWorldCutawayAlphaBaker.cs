using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldCutawayAlphaBaker
    {
        private const string Destination = "Assets/Resources/RealmOfAshes/WorldCutawayAlpha.bytes";

        [MenuItem("Realm of Ashes/Art/Bake world cutaway transparency")]
        public static void Run()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("Baking imported textures requires a graphics device.");
            var textures = new HashSet<(string path, long id)>();
            var shaders = new SortedDictionary<string, int>(StringComparer.Ordinal);
            int materialCount = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                // Authored material assets can be loaded independently of their mesh.
                // Opening every FBX or GLB subasset would load the world into memory.
                if (!path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) continue;
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (RoaRoofCutaway.UsesCutawayAlphaClip(material) && material.shader != null
                    && !material.shader.name.StartsWith("TextMeshPro/", StringComparison.Ordinal)
                    && RoaRoofCutaway.TryGetCutawayAlbedo(material, out _, out Texture value)
                    && value is Texture2D texture)
                {
                    string texturePath = AssetDatabase.GetAssetPath(texture);
                    if ((texturePath.StartsWith("Assets/", StringComparison.Ordinal)
                            || texturePath.StartsWith("Packages/", StringComparison.Ordinal))
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string _, out long id))
                        textures.Add((texturePath, id));
                    string shader = material.shader.name;
                    shaders[shader] = shaders.TryGetValue(shader, out int instances) ? instances + 1 : 1;
                }
                if (++materialCount % 128 == 0) EditorUtility.UnloadUnusedAssetsImmediate(false);
            }

            var records = new SortedDictionary<string, RoaCutawayAlphaMask>(StringComparer.Ordinal);
            var ambiguous = new SortedSet<string>(StringComparer.Ordinal);
            Texture2D ResolveTexture((string path, long id) source)
            {
                bool Matches(Texture2D texture) => texture != null && texture.width > 0 && texture.height > 0
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string _, out long id) && id == source.id;
                var main = AssetDatabase.LoadAssetAtPath<Texture2D>(source.path);
                if (Matches(main)) return main;
                return AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Texture2D>().FirstOrDefault(Matches)
                    ?? throw new InvalidDataException("Unable to reopen imported cutaway texture " + source);
            }

            var sortedTextures = textures.OrderBy(entry => entry.path, StringComparer.Ordinal).ThenBy(entry => entry.id);
            foreach (var source in sortedTextures)
            {
                Texture2D texture = ResolveTexture(source);
                string key = RoaCutawayAlphaMask.Key(texture);
                if (ambiguous.Contains(key)) continue;
                RoaCutawayAlphaMask mask = RoaCutawayAlphaMask.Bake(texture, ReadPixels(texture));
                if (records.TryGetValue(key, out var previous)
                    && (previous.Width != mask.Width || previous.Height != mask.Height || !previous.Alpha.SequenceEqual(mask.Alpha)))
                {
                    // A texture with a generated name can match multiple imported assets.
                    // Retain geometry-only coverage whenever a mask cannot be identified.
                    records.Remove(key);
                    ambiguous.Add(key);
                    continue;
                }
                records[key] = mask;
            }
            if (records.Count == 0) throw new InvalidDataException("No alpha-clipped textures in the project.");

            using var output = new MemoryStream();
            using (var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
            {
                writer.Write(RoaCutawayAlphaMask.CatalogMagic);
                writer.Write(records.Count);
                foreach (var entry in records)
                {
                    writer.Write(entry.Key);
                    writer.Write((ushort)entry.Value.Width);
                    writer.Write((ushort)entry.Value.Height);
                    writer.Write(entry.Value.Alpha);
                }
            }
            byte[] bytes = output.ToArray();
            if (!File.Exists(Destination) || !File.ReadAllBytes(Destination).SequenceEqual(bytes))
            {
                File.WriteAllBytes(Destination, bytes);
                AssetDatabase.ImportAsset(Destination, ImportAssetOptions.ForceSynchronousImport);
            }
            RoaCutawayAlphaMask.ResetEditorCache();
            foreach (var source in sortedTextures)
            {
                Texture2D texture = ResolveTexture(source);
                if (!records.TryGetValue(RoaCutawayAlphaMask.Key(texture), out var expected)) continue;
                var actual = RoaCutawayAlphaMask.Find(texture);
                if (actual == null || actual.Width != expected.Width || actual.Height != expected.Height
                    || !actual.Alpha.SequenceEqual(expected.Alpha))
                    throw new InvalidDataException("Cutaway alpha reader changed texture coverage: " + texture.name);
            }
            Debug.Log($"[WORLD CUTAWAY] Verified {records.Count} texture masks ({bytes.Length} bytes) "
                + string.Join(", ", shaders.Select(entry => entry.Key + "=" + entry.Value))
                + $". Geometry fallback for {ambiguous.Count} ambiguous texture keys.");
        }

        private static Color32[] ReadPixels(Texture2D source)
        {
            if (source.isReadable) return source.GetPixels32();
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(source.width, source.height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                return copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(copy);
            }
        }
    }
}
