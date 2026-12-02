#if UNITY_EDITOR
using System.IO;
using System;
using Object = UnityEngine.Object;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPolygonWeaponModAudit
    {
        private const string AssetRoot = "Assets/Synty/PolygonApocalypse/Prefabs/Weapons/";

        [MenuItem("Realm of Ashes/Probe/Polygon weapon parts")]
        public static void Run()
        {
            string output = Path.GetFullPath("Temp/PolygonWeaponParts");
            Directory.CreateDirectory(output);
            var parts = new JArray();
            var guns = new JArray();
            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { AssetRoot + "Modular",
                AssetRoot + "Guns", AssetRoot + "Misc", "Assets/Resources/RealmOfAshes/WeaponVariants" });
            Array.Sort(guids, (a, b) => StringComparer.Ordinal.Compare(AssetDatabase.GUIDToAssetPath(a), AssetDatabase.GUIDToAssetPath(b)));
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                var row = new JObject { ["name"] = prefab.name, ["path"] = path, ["nodes"] = new JArray() };
                var instance = Object.Instantiate(prefab);
                try
                {
                    instance.transform.position = Vector3.zero;
                    foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
                    {
                        Mesh mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                            : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                        var bounds = renderer.bounds;
                        ((JArray)row["nodes"]).Add(new JObject
                        {
                            ["path"] = AnimationUtility.CalculateTransformPath(renderer.transform, instance.transform),
                            ["mesh"] = mesh != null ? mesh.name : "",
                            ["center"] = Vector(bounds.center - instance.transform.position),
                            ["size"] = Vector(bounds.size),
                            ["position"] = Vector(renderer.transform.position - instance.transform.position)
                        });
                        if (!path.Contains("/Modular/") && renderer.transform == instance.transform && mesh != null)
                            row["centerline"] = Centerline(mesh);
                    }
                    if (path.Contains("/Modular/"))
                    {
                        parts.Add(row);
                        Capture(instance, Path.Combine(output, prefab.name + ".png"));
                    }
                    else guns.Add(row);
                }
                finally { Object.DestroyImmediate(instance); }
            }
            File.WriteAllText(Path.Combine(output, "audit.json"), new JObject
                { ["parts"] = parts, ["guns"] = guns }.ToString());
            File.WriteAllText(Path.GetFullPath("../tools/data/polygon-weapon-parts.json"),
                new JObject { ["parts"] = parts, ["guns"] = guns }.ToString());
            Debug.Log("[ROA POLYGON PARTS] " + parts.Count + " parts, " + guns.Count + " weapons: " + output);
        }

        private static JArray Vector(Vector3 value) => new JArray(value.x, value.y, value.z);

        // Exact imported geometry at x=0: use surfaces instead of a whole-gun AABB
        // (which includes the pistol grip, stock and carrying handle).
        private static JArray Centerline(Mesh mesh)
        {
            var rows = new JArray();
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            for (float z = mesh.bounds.min.z; z <= mesh.bounds.max.z; z += .01f)
            {
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
                    float denominator = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                    if (Mathf.Abs(denominator) < .0000001f) continue;
                    float u = ((b.z - c.z) * -c.x + (c.x - b.x) * (z - c.z)) / denominator;
                    float v = ((c.z - a.z) * -c.x + (a.x - c.x) * (z - c.z)) / denominator;
                    float w = 1 - u - v;
                    if (u < -.0001f || v < -.0001f || w < -.0001f) continue;
                    float y = u * a.y + v * b.y + w * c.y;
                    low = Mathf.Min(low, y); high = Mathf.Max(high, y);
                }
                if (!float.IsInfinity(low)) rows.Add(new JArray(z, low, high));
            }
            return rows;
        }

        private static void Capture(GameObject model, string path)
        {
            model.transform.position = new Vector3(0f, -13000f, 0f);
            var root = new GameObject("WeaponPartAuditCamera");
            var target = new RenderTexture(256, 160, 24);
            Texture2D pixels = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                Bounds bounds = default;
                bool found = false;
                foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>())
                {
                    renderer.gameObject.layer = 31;
                    if (!found) bounds = renderer.bounds; else bounds.Encapsulate(renderer.bounds);
                    found = true;
                }
                if (!found) return;
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = Mathf.Max(0.03f, bounds.extents.magnitude * 0.85f);
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 15f;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.18f, 0.19f, 0.20f, 1f);
                root.transform.position = bounds.center + new Vector3(3f, 1.4f, -1.4f);
                root.transform.LookAt(bounds.center);
                var lightRoot = new GameObject("Light");
                lightRoot.transform.SetParent(root.transform, false);
                var light = lightRoot.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 2f;
                light.cullingMask = 1 << 31;
                target.Create();
                camera.targetTexture = target;
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera,
                        new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target;
                pixels = new Texture2D(256, 160, TextureFormat.RGBA32, false);
                pixels.ReadPixels(new Rect(0, 0, 256, 160), 0, 0);
                pixels.Apply();
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (pixels != null) Object.DestroyImmediate(pixels);
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(root);
            }
        }
    }
}
#endif
