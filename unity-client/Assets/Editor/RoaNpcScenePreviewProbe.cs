#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNpcScenePreviewProbe
    {
        internal const string Folder = "D:/FOnline-work-runtime/npc-scene-current-models";
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static bool RemnantName(GameObject root) => root.name == "New Game Object" || root.name.StartsWith("Weapon:") || root.name == "glTF-StableFramerate";

        [MenuItem("Realm of Ashes/Checks/Verify current NPC scene models")]
        public static async void Verify()
        {
            var report = new JObject { ["status"] = "RUNNING" };
            Directory.CreateDirectory(Folder);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
                var scene = SceneManager.GetActiveScene();
                var npcs = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaNpcAuthoring>(true)).ToArray();
                Need(npcs.Length > 0, "No authored NPCs in current scene");
                int looseBefore = scene.GetRootGameObjects().Count(RemnantName);
                foreach (var npc in npcs) KromkaNpcPreview.Rebuild(npc);
                var pending = Task.WhenAll(npcs.Select(KromkaNpcPreview.WhenReady));
                Need(await Task.WhenAny(pending, Task.Delay(60000)) == pending, "NPC scene models timed out");
                await pending;
                var results = new JArray();
                foreach (var npc in npcs)
                {
                    Need(KromkaNpcPreview.Error(npc) == null, npc.NpcId + ": " + KromkaNpcPreview.Error(npc));
                    var views = npc.GetComponentsInChildren<RoaCharacterView>(true);
                    Need(views.Length == 1, "NPC must have exactly one current preview: " + npc.NpcId);
                    var view = views[0];
                    var skin = view.GetComponent<RoaApocalypseCharacterSkin>();
                    Need(view.Ready && !view.PendingEquipmentVisuals && skin != null, "Incomplete current preview " + npc.NpcId);
                    Need(skin.ActivePrefab == RoaApocalypseModels.Character(npc.BodyKey), "Wrong native body/sex " + npc.NpcId);
                    Need(Vector3.Distance(skin.PhysicalRigRoot.lossyScale, skin.ActivePrefab.transform.localScale) < .0001f, "Native model resized " + npc.NpcId);
                    foreach (var slot in new[] { ("armor", npc.Armor), ("helmet", npc.Helmet), ("boots", npc.Boots), ("backpack", npc.Backpack) })
                        Need(string.IsNullOrEmpty(slot.Item2) || view.HasLoadedEquipment(slot.Item1, slot.Item2), "Missing " + slot + " on " + npc.NpcId);
                    Need(string.IsNullOrEmpty(npc.Armor) || skin.ActiveArmorId == npc.Armor, "Current native armor missing " + npc.NpcId);
                    Need(string.IsNullOrEmpty(npc.Boots) || skin.ActiveFootwearId == npc.Boots, "Current native boots missing " + npc.NpcId);
                    Need(npc.Weapon == "fists" || view.WeaponReady && view.WeaponId == npc.Weapon, "Current weapon missing " + npc.NpcId);
                    var shown = npc.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
                    Need(shown.Length > 0, "NPC not visible " + npc.NpcId);
                    Need(shown.All(r => !skin.HidesOriginalRenderer(r)), "Legacy body/equipment visible " + npc.NpcId);
                    Need(shown.All(r => { string path = AssetDatabase.GetAssetPath(r is SkinnedMeshRenderer s ? s.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh); return path.Contains("PolygonApocalypse") || path.Contains("RealmOfAshes/ArmorLayers"); }), "Non-game mesh visible " + npc.NpcId);
                    Need(npc.transform.Find(KromkaNpcPreview.PreviewName).GetComponentsInChildren<Transform>(true).All(t => (t.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0), "Preview can leak into saved scene");
                    results.Add(new JObject { ["id"] = npc.NpcId, ["sex"] = npc.SexId, ["nativeBody"] = skin.ActivePrefab.name,
                        ["armor"] = skin.ActiveArmorId, ["boots"] = skin.ActiveFootwearId, ["weapon"] = view.WeaponId,
                        ["visibleCurrentRenderers"] = shown.Length, ["legacyVisible"] = 0, ["nativeScale"] = true });
                }
                string copy = Folder + "/verified-copy.unity";
                Need(EditorSceneManager.SaveScene(scene, copy, true), "Cannot verify serialized scene");
                string saved = File.ReadAllText(copy);
                Need(!saved.Contains(KromkaNpcPreview.PreviewName) && !saved.Contains("PolygonApocalypse_Armor:"), "Temporary visuals serialized into authoring scene");
                Need(scene.GetRootGameObjects().Count(RemnantName) == looseBefore, "Rebuild/save leaked preview remnants");
                report["rebuildAndSaveLeakedRoots"] = 0;
                report["npcs"] = results; report["previewsExcludedFromSavedScene"] = true; report["status"] = "PASS";
                Debug.Log("[NPC SCENE] PASS: " + results.Count + " current game NPC previews; zero visible legacy models");
            }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally { File.WriteAllText(Folder + "/verification.json", report.ToString()); }
        }

        [MenuItem("Realm of Ashes/Checks/Clean verified empty NPC preview remnants")]
        public static void CleanEmptyRemnants()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            var scene = SceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects().Where(RemnantName).ToArray();
            var inventory = JObject.Parse(File.ReadAllText(Folder + "/inventory.json"));
            Need(inventory.Value<string>("scene") == scene.path && roots.Length == ((JArray)inventory["looseRoots"]).Count, "Unexpected remnants; re-inventory before cleanup");
            Need(roots.All(r => r.transform.childCount == 0 && r.GetComponents<Component>().All(c => c is Transform)), "Remnant contains authored content");
            Directory.CreateDirectory(Folder);
            Need(EditorSceneManager.SaveScene(scene, Folder + "/before-empty-cleanup.unity", true), "Cannot preserve editor state");
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("Remove empty old NPC preview remnants");
            foreach (var root in roots) Undo.DestroyObjectImmediate(root);
            Undo.CollapseUndoOperations(group);
            Need(EditorSceneManager.SaveScene(scene, Folder + "/after-empty-cleanup.unity", true), "Cannot record cleanup");
            File.WriteAllText(Folder + "/cleanup.json", new JObject { ["removedEmptyRoots"] = roots.Length, ["originalSceneNotSaved"] = true, ["undoAvailable"] = true }.ToString());
            Debug.Log("[NPC SCENE] Removed " + roots.Length + " verified empty old preview roots; unrelated scene edits retained");
        }
        [MenuItem("Realm of Ashes/Checks/Inventory NPC scene previews (copy only)")]
        public static void Inventory()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            Directory.CreateDirectory(Folder);
            var scene = SceneManager.GetActiveScene();
            int beforeRoots = scene.GetRootGameObjects().Count(RemnantName);
            string copy = Folder + "/current-before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".unity";
            if (!EditorSceneManager.SaveScene(scene, copy, true)) throw new IOException("Cannot preserve editor scene");
            var npcs = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaNpcAuthoring>(true));
            var report = new JObject { ["scene"] = scene.path, ["copy"] = copy, ["dirty"] = scene.isDirty, ["looseBeforeCopy"] = beforeRoots,
                ["npcs"] = new JArray(npcs.Select(n => new JObject { ["id"] = n.NpcId, ["name"] = n.name,
                    ["sex"] = n.SexId, ["weapon"] = n.Weapon, ["armor"] = n.Armor,
                    ["children"] = new JArray(n.GetComponentsInChildren<Renderer>(true).Select(r => new JObject {
                        ["name"] = r.name, ["enabled"] = r.enabled, ["active"] = r.gameObject.activeInHierarchy,
                        ["mesh"] = AssetDatabase.GetAssetPath(r is SkinnedMeshRenderer s ? s.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh),
                        ["flags"] = r.gameObject.hideFlags.ToString() })) })),
                ["looseRoots"] = new JArray(scene.GetRootGameObjects().Where(RemnantName)
                    .Select(r => new JObject { ["name"] = r.name,
                        ["children"] = r.transform.childCount, ["components"] = new JArray(r.GetComponents<Component>().Select(c => c.GetType().Name)),
                        ["position"] = r.transform.position.ToString("F3") })) };
            File.WriteAllText(Folder + "/inventory.json", report.ToString());
            Debug.Log("[NPC SCENE] Inventory copied without saving original: " + copy);
        }
    }
}
#endif
