#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorSigns
    {
        const string Geometry = "Assets/Art/Kromka/StvorSigns/Geometry.asset";
        static Mesh bundle; static int serial;
        sealed class Spec { public string caption, owner; public Vector3 at; public float yaw, width, height; }
        static string Hash(string path) { using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(path))).Replace("-", ""); }
        static Spec Recipe(TextMesh text)
        {
            var owner = text.GetComponentInParent<KromkaPlacedObjectAuthoring>(); var at = owner.transform.InverseTransformPoint(text.transform.position); float yaw = (Quaternion.Inverse(owner.transform.rotation) * text.transform.rotation).eulerAngles.y;
            var s = new Spec { caption = text.text, owner = owner.StableObjectId, at = at, yaw = yaw };
            if (s.owner == "stvor_clinic" || s.owner == "stvor_townhall") { s.width = s.owner == "stvor_clinic" ? 2.7f : 3.6f; s.height = .38f; }
            else if (s.owner == "stvor_warehouse") { s.at.y = 5.8f; s.width = 6.8f; s.height = .65f; }
            else if (s.owner == "stvor_bank_entrance") { s.width = 2.55f; s.height = .48f; }
            else if (s.owner == "stvor_bank_vault") { s.at = new Vector3(-4,3.8f,1.25f); s.width = 2.2f; s.height = .45f; }
            else if (s.owner == "stvor_bank_exit_door") { bool lower = s.caption.StartsWith("ПОДЪЁМ", StringComparison.Ordinal); if (lower) s.at.y = 3.5f; s.width = lower ? 2.35f : 3.2f; s.height = .38f; }
            else
            {
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../..")); var plan = JObject.Parse(File.ReadAllText(repo + "/data/kromka/stvor-infrastructure-layout.json"));
                var row = plan["artifacts"].OfType<JObject>().Single(a => a.Value<string>("id") == s.owner); s.width = row.Value<float>("width") - .25f; s.height = .32f;
            }
            return s;
        }
        static KromkaPlacedObjectAuthoring[] Markers(Scene scene) => scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)).ToArray();
        static TextMesh[] Captions(Scene scene) => scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<TextMesh>(true)).Where(t => t.GetComponentInParent<KromkaPlacedObjectAuthoring>() != null).ToArray();
        static bool SignPart(Transform t) => t.GetComponentsInParent<Transform>(true).Any(p => p.name == RoaMountedSign.RootName || p.name == "CivicSignBacking" || p.name == "WarehouseServiceFascia" || p.GetComponent<TextMesh>() != null);
        static string ProtectedGeometry(Scene scene)
        {
            var records = new JArray();
            foreach (var t in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)).Where(t => !SignPart(t) && !t.GetComponentsInParent<Transform>(true).Any(p => (p.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0)))
            {
                var r = new JObject { ["name"] = t.name, ["parent"] = t.parent?.name, ["position"] = V(t.localPosition), ["rotation"] = new JArray(t.localRotation.x, t.localRotation.y, t.localRotation.z, t.localRotation.w), ["scale"] = V(t.localScale), ["active"] = t.gameObject.activeSelf };
                var f = t.GetComponent<MeshFilter>(); if (f != null && f.sharedMesh != null) { AssetDatabase.TryGetGUIDAndLocalFileIdentifier(f.sharedMesh, out string guid, out long id); r["mesh"] = guid + ":" + id; }
                var colliders = new JArray(); foreach (var c in t.GetComponents<Collider>()) { var q = new JObject { ["type"] = c.GetType().Name, ["enabled"] = c.enabled, ["trigger"] = c.isTrigger }; if (c is BoxCollider b) { q["center"] = V(b.center); q["size"] = V(b.size); } if (c is CapsuleCollider cap) { q["center"] = V(cap.center); q["radius"] = cap.radius; q["height"] = cap.height; } colliders.Add(q); } r["colliders"] = colliders;
                records.Add(r);
            }
            return records.ToString();
        }
        static void SaveMesh(Object asset) { asset.name = "MountedSign_" + serial++ + "_" + asset.name; AssetDatabase.AddObjectToAsset(asset, bundle); }
        static Spec[] Prepare(Scene scene)
        {
            var captions = Captions(scene); var specs = captions.Select(Recipe).ToArray();
            foreach (var m in Markers(scene)) foreach (var t in m.GetComponentsInChildren<Transform>(true).Where(t => t.name == "CivicSignBacking" || t.name == "WarehouseServiceFascia").ToArray()) Object.DestroyImmediate(t.gameObject);
            foreach (var t in captions) { if (t.transform.parent != null && t.transform.parent.name == RoaMountedSign.RootName) Object.DestroyImmediate(t.transform.parent.gameObject); else Object.DestroyImmediate(t.gameObject); }
            return specs;
        }
        static JArray Build(Scene scene, Spec[] selected = null)
        {
            var specs = selected ?? Prepare(scene); var markers = Markers(scene).ToDictionary(m => m.StableObjectId); var records = new JArray();
            foreach (var s in specs)
            {
                var parent = markers[s.owner].transform;
                var hosts = (s.owner == "stvor_bank_exit_door" || s.owner == "stvor_bank_vault" ? parent.parent : parent).GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.GetComponent<Renderer>() != null && f.GetComponent<Renderer>().enabled && !SignPart(f.transform)).ToArray();
                var mount = RoaMountedSign.Measure(parent, s.at, s.yaw, s.width, s.height, hosts);
                s.width = mount.width; s.height = mount.height;
                var sign = RoaMountedSign.Create(parent, s.caption, mount, SaveMesh);
                var text = sign.GetComponentInChildren<TextMesh>(); var b = text.GetComponent<Renderer>().localBounds; var p = text.transform.localPosition;
                Need(b.min.x + p.x >= -s.width / 2 + .08f && b.max.x + p.x <= s.width / 2 - .08f && b.min.y + p.y >= -s.height / 2 + .04f && b.max.y + p.y <= s.height / 2 - .04f, "Letters escape physical plate: " + s.caption);
                records.Add(new JObject { ["owner"] = s.owner, ["caption"] = s.caption, ["position"] = V(sign.transform.position), ["panelWidth"] = s.width, ["panelHeight"] = s.height, ["glyphBounds"] = B(b), ["letterPosition"] = V(p), ["fontCharacterSize"] = text.characterSize, ["mountingHosts"] = new JArray(mount.hosts), ["mountingPointsLocal"] = new JArray(mount.anchors.Select(V)) });
            }
            return records;
        }
        [MenuItem("Realm of Ashes/Stvor/Preflight mounted signs (preview only)")]
        public static void Preflight() => Run(false);
        [MenuItem("Realm of Ashes/Stvor/Save mounted signs in city and bank")]
        public static void ApplySigns() => Run(true);
        [MenuItem("Realm of Ashes/Stvor/Repair bank exit sign clearance")]
        public static void RepairExitClearance()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            foreach (var s in EditorSceneManager.GetSceneManagerSetup()) Need(!SceneManager.GetSceneByPath(s.path).isDirty, "Preserve unsaved changes");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                var report = JObject.Parse(File.ReadAllText(Work + "/saved.json")); var scene = EditorSceneManager.OpenScene(BankScene); string before = ProtectedGeometry(scene);
                var text = Captions(scene).Single(t => t.text.StartsWith("ПОДЪЁМ", StringComparison.Ordinal)); var spec = Recipe(text); Object.DestroyImmediate(text.transform.parent.gameObject);
                bundle = AssetDatabase.LoadAssetAtPath<Mesh>(Geometry); serial = AssetDatabase.LoadAllAssetsAtPath(Geometry).Length; var replacement = Build(scene, new[] { spec }).Single(); Need(ProtectedGeometry(scene) == before, "Exit correction changed protected geometry");
                AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene), "Cannot save exit correction"); scene = EditorSceneManager.OpenScene(BankScene); Need(ProtectedGeometry(scene) == before, "Exit correction changed reopened geometry");
                var bank = report["scenes"].Single(s => s.Value<string>("path") == BankScene); var old = bank["signs"].Single(s => s.Value<string>("caption").StartsWith("ПОДЪЁМ", StringComparison.Ordinal)); old.Replace(replacement); bank["sceneSHA256"] = Hash(BankScene); bank["exitClearanceCorrected"] = true; File.WriteAllText(Work + "/saved.json", report.ToString());
            }
            finally { EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        static void Run(bool apply)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first"); Directory.CreateDirectory(Work);
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Preserve unsaved editor changes before sign repair");
            var setup = EditorSceneManager.GetSceneManagerSetup(); var report = new JObject { ["status"] = "RUNNING" }; var results = new JArray(); report["scenes"] = results;
            try
            {
                if (!AssetDatabase.IsValidFolder("Assets/Art/Kromka/StvorSigns")) AssetDatabase.CreateFolder("Assets/Art/Kromka", "StvorSigns");
                bundle = AssetDatabase.LoadAssetAtPath<Mesh>(Geometry); if (bundle == null) { bundle = new Mesh { name = "Mounted municipal signs" }; AssetDatabase.CreateAsset(bundle, Geometry); } serial = AssetDatabase.LoadAllAssetsAtPath(Geometry).Length;
                foreach (string path in new[] { CityScene, BankScene })
                {
                    var scene = apply ? EditorSceneManager.OpenScene(path) : EditorSceneManager.OpenPreviewScene(path);
                    try
                    {
                        string before = ProtectedGeometry(scene); var signs = Build(scene); Need(ProtectedGeometry(scene) == before, "Sign repair changed protected building/ground/collider geometry");
                        var result = new JObject { ["path"] = path, ["signs"] = signs, ["protectedGeometryPreserved"] = true }; results.Add(result);
                        if (apply)
                        {
                            string backup = Work + "/before-" + Path.GetFileName(path); if (!File.Exists(backup)) File.Copy(path, backup);
                            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene), "Could not save signs");
                            scene = EditorSceneManager.OpenScene(path); string after = ProtectedGeometry(scene); if (after != before) { File.WriteAllText(Work + "/protection-before.json", before); File.WriteAllText(Work + "/protection-after.json", after); } Need(after == before, "Protected geometry changed after reopen");
                            Need(Captions(scene).Length == signs.Count, "Saved caption count changed");
                            var saved = new JArray(); foreach (var text in Captions(scene)) { var root = text.transform.parent; var b = text.GetComponent<Renderer>().localBounds; var p = text.transform.localPosition; var owner = text.GetComponentInParent<KromkaPlacedObjectAuthoring>().StableObjectId; Need(root.name == RoaMountedSign.RootName && AssetDatabase.Contains(text.font) && AssetDatabase.Contains(text.GetComponent<Renderer>().sharedMaterial), "Saved sign lost persistent assets"); saved.Add(new JObject { ["owner"] = owner, ["caption"] = text.text, ["glyphBounds"] = B(b), ["letterPosition"] = V(p), ["fontPath"] = AssetDatabase.GetAssetPath(text.font) }); } result["savedCaptions"] = saved; result["sceneSHA256"] = Hash(path);
                        }
                    }
                    finally { if (!apply) EditorSceneManager.ClosePreviewScene(scene); }
                }
                Need(results.Sum(r => r["signs"].Count()) == 13, "Expected thirteen city/bank signs"); report["status"] = apply ? "PASS_SAVED_REOPENED_GEOMETRY" : "PASS_PREVIEW_NOT_SAVED";
            }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally { if (apply) EditorSceneManager.RestoreSceneManagerSetup(setup); File.WriteAllText(Work + (apply ? "/saved.json" : "/preflight.json"), report.ToString()); }
        }
    }
}
#endif
