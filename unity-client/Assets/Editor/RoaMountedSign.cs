#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Measured facade-mounted signs. Text size is fitted to its physical board.</summary>
    public static class RoaMountedSign
    {
        const string Art = "Assets/Art/Kromka/StvorSigns";
        public const string RootName = "Mounted municipal sign";
        static Font font;
        static Material border, panel, letters, bolts;
        public sealed class Mount
        {
            public Vector3 position;
            public Quaternion rotation;
            public float width, height;
            public Vector3[] anchors;
            public string[] hosts;
        }
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static bool Ray(Vector3 origin, Vector3 direction, MeshFilter[] filters, float limit, out Vector3 point, out string host)
        {
            float best = limit; point = default; host = null;
            foreach (var f in filters)
            {
                var shape = RoaStvorFixtureMountAudit.Read(f.sharedMesh); var indices = shape.indices; var vertices = shape.vertices;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = f.transform.TransformPoint(vertices[indices[i]]); var b = f.transform.TransformPoint(vertices[indices[i + 1]]); var c = f.transform.TransformPoint(vertices[indices[i + 2]]);
                    var e1 = b - a; var e2 = c - a; var normal = Vector3.Cross(e1, e2);
                    if (Mathf.Abs(Vector3.Dot(normal.normalized, direction)) < .9f) continue;
                    var cross = Vector3.Cross(direction, e2); float det = Vector3.Dot(e1, cross); if (Mathf.Abs(det) < 1e-8f) continue;
                    var t = origin - a; float u = Vector3.Dot(t, cross) / det; if (u < -.0001f || u > 1.0001f) continue;
                    var q = Vector3.Cross(t, e1); float v = Vector3.Dot(direction, q) / det; if (v < -.0001f || u + v > 1.0001f) continue;
                    float distance = Vector3.Dot(e2, q) / det; if (distance < -.0001f || distance > best) continue;
                    best = distance; point = origin + direction * distance; host = f.name;
                }
            }
            return host != null;
        }
        public static Mount Measure(Transform parent, Vector3 desiredLocal, float yaw, float width, float height, MeshFilter[] hosts = null)
        {
            hosts ??= parent.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.GetComponent<Renderer>() != null && f.GetComponent<Renderer>().enabled && f.gameObject.activeInHierarchy && !f.transform.GetComponentsInParent<Transform>().Any(t => t.name == RootName)
                && f.name != "CivicSignBacking" && f.name != "WarehouseServiceFascia").ToArray();
            var rotation = parent.rotation * Quaternion.Euler(0, yaw, 0); var inward = rotation * Vector3.forward;
            var desired = parent.TransformPoint(desiredLocal);
            bool found = Ray(desired - inward * .4f, inward, hosts, 1.3f, out var surface, out _);
            // A plate may span the opening of a hatch frame. Its four screws
            // still require real bearing triangles; an empty center is valid.
            if (!found) foreach (float x in new[] { -width / 2 + .1f, width / 2 - .1f }) foreach (float y in new[] { -height / 2 + .055f, height / 2 - .055f })
            {
                var offset = rotation * new Vector3(x, y, 0);
                if (!found && Ray(desired + offset - inward * .4f, inward, hosts, 1.3f, out var hit, out _)) { surface = hit - offset; found = true; }
            }
            Need(found, "No actual facade behind sign on " + parent.name);
            var m = new Mount { position = surface - inward * .06f, rotation = rotation, width = width, height = height, anchors = new Vector3[4], hosts = new string[4] };
            int n = 0;
            foreach (float x in new[] { -width / 2 + .1f, width / 2 - .1f }) foreach (float y in new[] { -height / 2 + .055f, height / 2 - .055f })
            {
                var from = m.position + rotation * new Vector3(x, y, .023f);
                Need(Ray(from, inward, hosts, .5f, out var hit, out string host), "Unsupported sign corner on " + parent.name + " x=" + x + " y=" + y);
                var local = Quaternion.Inverse(rotation) * (hit - m.position); Need(local.z >= .022f && local.z < .45f, "Sign mounting depth invalid");
                m.anchors[n] = local; m.hosts[n++] = host;
            }
            return m;
        }
        static void Assets()
        {
            if (font != null && border != null && panel != null && letters != null && bolts != null) return;
            if (!AssetDatabase.IsValidFolder(Art)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorSigns");
            string fontPath = Art + "/SignFont.ttf";
            if (AssetDatabase.LoadAssetAtPath<Font>(fontPath) == null) Need(AssetDatabase.CopyAsset("Assets/Resources/RealmUi/Fonts/NotoSans.ttf", fontPath), "Noto Sans sign font missing");
            var importer = (TrueTypeFontImporter)AssetImporter.GetAtPath(fontPath);
            string glyphs = new string(" АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюяABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789·•/−-№:.,()".Distinct().OrderBy(c => c).ToArray());
            if (importer.fontTextureCase != FontTextureCase.CustomSet || importer.fontSize != 64 || importer.customCharacters != glyphs) { importer.fontTextureCase = FontTextureCase.CustomSet; importer.fontSize = 64; importer.customCharacters = glyphs; importer.includeFontData = false; importer.fontReferences = Array.Empty<Font>(); importer.SaveAndReimport(); }
            font = AssetDatabase.LoadAssetAtPath<Font>(fontPath);
            Material Mat(string name, Color color, float metallic)
            {
                string path = Art + "/" + name + ".mat"; var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) { mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name, color = color }; mat.SetFloat("_Metallic", metallic); mat.SetFloat("_Smoothness", .3f); AssetDatabase.CreateAsset(mat, path); }
                return mat;
            }
            border = Mat("Galvanized sign rim", new Color(.36f, .4f, .4f), .65f); panel = Mat("Uprava sign enamel", new Color(.055f, .14f, .16f), .2f); bolts = Mat("Sign screw heads", new Color(.61f, .63f, .58f), .75f);
            letters = AssetDatabase.LoadAssetAtPath<Material>(Art + "/Lettering.mat");
            if (letters == null) { letters = new Material(Shader.Find("Realm of Ashes/Siege One Sided Text")) { name = "Noto sign enamel lettering" }; AssetDatabase.CreateAsset(letters, Art + "/Lettering.mat"); }
            letters.SetTexture("_MainTex", font.material.mainTexture); letters.SetColor("_Color", Color.white); EditorUtility.SetDirty(letters);
        }
        public static GameObject Create(Transform parent, string caption, Mount m, Action<Object> save)
        {
            Assets(); var root = new GameObject(RootName); root.transform.SetParent(parent, false); root.transform.SetPositionAndRotation(m.position, m.rotation);
            var b = new RoaStvorInfrastructureGeometry.Builder(root, save);
            b.Box("Folded metal rim", Vector3.zero, new Vector3(m.width, m.height, .045f), border, false, .012f);
            b.Box("Enamel face", new Vector3(0, 0, -.0245f), new Vector3(m.width - .055f, m.height - .045f, .006f), panel, false, .009f);
            foreach (var a in m.anchors)
            {
                float start = .021f, end = a.z + .003f;
                b.Box("Masonry anchor stud", new Vector3(a.x, a.y, (start + end) / 2), new Vector3(.026f, .026f, end - start), bolts, false, .004f);
                b.Box("Visible retaining screw", new Vector3(a.x, a.y, -.031f), new Vector3(.027f, .027f, .009f), bolts, false, .006f);
            }
            b.Flush();
            var go = new GameObject("Painted lettering"); go.transform.SetParent(root.transform, false); go.transform.localPosition = new Vector3(0, 0, -.030f);
            var text = go.AddComponent<TextMesh>(); text.font = font; text.fontSize = 0; text.characterSize = .1f; text.anchor = TextAnchor.MiddleCenter; text.alignment = TextAlignment.Center; text.color = new Color(.94f, .94f, .83f); text.text = caption;
            var renderer = go.GetComponent<MeshRenderer>(); renderer.sharedMaterial = letters; renderer.shadowCastingMode = ShadowCastingMode.Off;
            float width = m.width - .27f, height = m.height - .13f;
            var bounds = renderer.localBounds; Need(bounds.size.x > .001f && bounds.size.y > .001f, "Letter mesh did not populate: " + caption);
            text.characterSize *= Mathf.Min(width / bounds.size.x, height / bounds.size.y);
            bounds = renderer.localBounds; go.transform.localPosition += new Vector3(-bounds.center.x, -bounds.center.y, 0);
            return root;
        }
        public static GameObject Create(Transform parent, string caption, Vector3 at, float yaw, float width, float height, Action<Object> save, MeshFilter[] hosts = null)
            => Create(parent, caption, Measure(parent, at, yaw, width, height, hosts), save);
    }
}
#endif
