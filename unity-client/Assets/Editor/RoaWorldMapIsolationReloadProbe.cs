#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Opt-in overview scene repair only. No model/source-prefab/local-scene edits,
    // no Play session, no server and no full global-map/terrain rebake.
    public static class RoaWorldMapIsolationReloadProbe
    {
        const string Wasteland = "Assets/Scenes/Wasteland.unity";
        static readonly string[] Scenes = { RoaWorldMapSceneSplitBaker.BasePath, RoaWorldMapSceneSplitBaker.DetailPath };
        static string Project => Directory.GetParent(Application.dataPath).FullName;
        static string Full(string path) => Path.GetFullPath(Path.Combine(Project, path));
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Hash(byte[] value) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }
        static string FileHash(string path) { using (var stream = File.OpenRead(path)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        [MenuItem("Realm of Ashes/World Map/Repair saved isolation and reload audit")]
        public static void Repair() => Run(true);
        [MenuItem("Realm of Ashes/Checks/World map saved isolation reload audit")]
        public static void Audit() => Run(false);
        static void Run(bool repair)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "A saved idle Editor is required");
            Need(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == Wasteland && !SceneManager.GetActiveScene().isDirty, "One clean saved Wasteland scene is required; nothing was changed");
            foreach (string key in new[] { "Roa.ConnectedEconomyJourney", "Roa.PreparedGroundPlayProbe", "RoaWorldMapOpeningProbe", "Roa.AuctionMarketProbe", "roa.mechanics.visual-probe" })
                Need(!SessionState.GetBool(key, false), "Another Editor probe is active: " + key);
            foreach (string scene in Scenes) Need(File.Exists(Full(scene)), "Saved overview scene is missing: " + scene);
            string output = Full("Library/WorldMapIsolationProbe/run_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(output);
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup(); string originalSceneHash = FileHash(Full(Wasteland));
            var report = new JObject { ["schema"] = "roa.worldMapIsolationReload.v1", ["mode"] = repair ? "repair" : "read-only audit",
                ["at"] = DateTime.UtcNow.ToString("o"), ["scenes"] = new JArray(), ["scope"] = "Overview scene instance isolation only; native visual meshes, materials, TRS and source prefabs preserved. This is not evidence of the native-loading performance cause." };
            var sourcePrefabs = new Dictionary<string, string>(StringComparer.Ordinal); bool committed = false;
            try
            {
                // Durable bytes exist before either of the two overview scenes
                // can be saved. Copy metadata as well to preserve scene identity.
                var backup = new JObject();
                foreach (string path in Scenes) foreach (string file in new[] { path, path + ".meta" })
                {
                    Need(File.Exists(Full(file)), "Overview scene metadata is absent: " + file);
                    string destination = Path.Combine(output, "before", file); Directory.CreateDirectory(Path.GetDirectoryName(destination)); File.Copy(Full(file), destination, false);
                    backup[file] = FileHash(Full(file));
                }
                File.WriteAllText(Path.Combine(output, "restore-snapshot.json"), new JObject { ["savedActiveScene"] = Wasteland, ["sceneSHA256"] = originalSceneHash,
                    ["ownedScenes"] = backup, ["repair"] = repair }.ToString(Formatting.Indented));
                foreach (string path in Scenes)
                {
                    Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    CapturePrefabSources(scene, sourcePrefabs);
                    string visualBefore = VisualContract(scene); var before = Observe(scene);
                    if (repair)
                    {
                        RoaWorldMapSceneSplitBaker.BakeIsolation(scene);
                        foreach (var root in scene.GetRootGameObjects()) foreach (var map in root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true))
                        { map.SetRuntimeIsolationBaked(true); EditorUtility.SetDirty(map); }
                        RequireIsolation(scene);
                        Need(VisualContract(scene) == visualBefore, "Isolation changed authored visual mesh/material/TRS state before save: " + path);
                        EditorSceneManager.MarkSceneDirty(scene);
                        Need(EditorSceneManager.SaveScene(scene, path), "Could not save owned overview scene: " + path);
                    }
                    // Reopen through a DIFFERENT clean scene so a second handle
                    // cannot merely observe the still-loaded mutated instances.
                    EditorSceneManager.OpenScene(Wasteland, OpenSceneMode.Single);
                    Scene loaded = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    RequireIsolation(loaded);
                    string visualAfter = VisualContract(loaded);
                    Need(visualAfter == visualBefore, "Saved/reloaded overview visual contract changed: " + path);
                    Need(!loaded.isDirty, "Reloaded overview scene is unexpectedly dirty");
                    CapturePrefabSources(loaded, sourcePrefabs);
                    Need(sourcePrefabs.All(pair => FileHash(Full(pair.Key)) == pair.Value), "A shared source prefab changed");
                    ((JArray)report["scenes"]).Add(new JObject { ["path"] = path, ["before"] = before, ["reloaded"] = Observe(loaded),
                        ["visualBeforeSHA256"] = visualBefore, ["visualAfterSHA256"] = visualAfter, ["sourcePrefabsUnchanged"] = true,
                        ["savedSceneSHA256"] = FileHash(Full(path)), ["actualReload"] = true });
                    File.WriteAllText(Path.Combine(output, "progress.json"), report.ToString(Formatting.Indented));
                }
                report["sourcePrefabs"] = JObject.FromObject(sourcePrefabs); committed = true;
                report["status"] = "PASS_SAVED_RELOADED_OVERVIEW_ISOLATION_AND_UNCHANGED_VISUAL_CONTRACT";
            }
            catch (Exception error)
            {
                report["status"] = "FAIL"; report["error"] = error.ToString();
                if (repair)
                {
                    try
                    {
                        EditorSceneManager.OpenScene(Wasteland, OpenSceneMode.Single);
                        foreach (string path in Scenes) foreach (string file in new[] { path, path + ".meta" })
                        { string copy = Path.Combine(output, "before", file); if (File.Exists(copy)) File.Copy(copy, Full(file), true); }
                        foreach (string path in Scenes) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                        report["ownedSceneBytesRolledBack"] = true;
                    }
                    catch (Exception rollback) { report["rollbackError"] = rollback.ToString(); }
                }
            }
            finally
            {
                var restored = new JObject { ["at"] = DateTime.UtcNow.ToString("o"), ["committed"] = committed, ["sceneAssetsIntentionallySaved"] = repair && committed };
                try
                {
                    EditorSceneManager.RestoreSceneManagerSetup(setup);
                    restored["sceneSetupRestored"] = SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == Wasteland && !SceneManager.GetActiveScene().isDirty;
                    restored["savedWastelandBytesUnchanged"] = FileHash(Full(Wasteland)) == originalSceneHash;
                    restored["sourcePrefabsUnchanged"] = sourcePrefabs.All(pair => File.Exists(Full(pair.Key)) && FileHash(Full(pair.Key)) == pair.Value);
                    restored["status"] = restored["sceneSetupRestored"].Value<bool>() && restored["savedWastelandBytesUnchanged"].Value<bool>() && restored["sourcePrefabsUnchanged"].Value<bool>() ? "RESTORED" : "RESTORATION_REQUIRES_REVIEW";
                }
                catch (Exception error) { restored["status"] = "RESTORATION_FAILED"; restored["error"] = error.ToString(); }
                File.WriteAllText(Path.Combine(output, "restored.json"), restored.ToString(Formatting.Indented));
                File.WriteAllText(Path.Combine(output, "report.json"), report.ToString(Formatting.Indented));
                File.WriteAllText(Full("Library/world-map-isolation-probe-latest.json"), new JObject { ["output"] = output, ["status"] = report["status"] }.ToString());
            }
            Debug.Log("[ROA] Saved overview isolation " + report["status"] + "; evidence: " + output);
            Need(committed, "Saved overview isolation failed; inspect " + output);
        }
        static IEnumerable<T> All<T>(Scene scene) where T : Component => scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true));
        static JObject Observe(Scene scene)
        {
            var colliders = All<Collider>(scene).ToArray();
            return new JObject { ["colliders"] = colliders.Length, ["enabledColliders"] = colliders.Count(x => x.enabled),
                ["activeEnabledColliders"] = colliders.Count(x => x.enabled && x.gameObject.activeInHierarchy),
                ["meshColliders"] = colliders.OfType<MeshCollider>().Count(), ["enabledMeshColliders"] = colliders.OfType<MeshCollider>().Count(x => x.enabled),
                ["prefabColliders"] = colliders.Count(PrefabUtility.IsPartOfPrefabInstance),
                ["prefabEnabledColliders"] = colliders.Count(x => x.enabled && PrefabUtility.IsPartOfPrefabInstance(x)),
                ["wrongLayerNodes"] = All<Transform>(scene).Count(x => x.gameObject.layer != RoaWorldMap3D.MapLayer),
                ["enabledCameras"] = All<Camera>(scene).Count(x => x.enabled), ["enabledListeners"] = All<AudioListener>(scene).Count(x => x.enabled),
                ["wrongLightMasks"] = All<Light>(scene).Count(x => x.cullingMask != (1 << RoaWorldMap3D.MapLayer)),
                ["maps"] = new JArray(All<RoaUnityGlobalMapScene>(scene).Select(map => new JObject { ["isolationBaked"] = map.RuntimeIsolationBaked,
                    ["selectionSurfacePresent"] = map.SelectionSurface != null, ["selectionSurfaceDisabled"] = map.SelectionSurface != null && !map.SelectionSurface.enabled })) };
        }
        static void RequireIsolation(Scene scene)
        {
            JObject state = Observe(scene);
            foreach (string field in new[] { "enabledColliders", "wrongLayerNodes", "enabledCameras", "enabledListeners", "wrongLightMasks" })
                Need(state[field].Value<int>() == 0, scene.path + " isolation failed: " + field + "=" + state[field]);
            foreach (JObject map in (JArray)state["maps"]) Need(map["isolationBaked"].Value<bool>() && map["selectionSurfacePresent"].Value<bool>() && map["selectionSurfaceDisabled"].Value<bool>(), "Saved map isolation flag/selection-surface reference invalid");
            if (scene.path == RoaWorldMapSceneSplitBaker.BasePath) Need(((JArray)state["maps"]).Count == 1, "Expected one saved base-map descriptor");
        }
        static void CapturePrefabSources(Scene scene, Dictionary<string, string> files)
        {
            foreach (var collider in All<Collider>(scene))
            {
                Object source = PrefabUtility.GetCorrespondingObjectFromSource(collider); if (source == null) continue;
                string path = AssetDatabase.GetAssetPath(source); Need(!string.IsNullOrEmpty(path) && File.Exists(Full(path)), "Shared collider source prefab is unresolved");
                foreach (string file in new[] { path, path + ".meta" })
                { string hash = FileHash(Full(file)); if (files.TryGetValue(file, out string original)) Need(hash == original, "Shared prefab was modified: " + file); else files.Add(file, hash); }
            }
        }
        static string VisualContract(Scene scene)
        {
            using (var data = new MemoryStream())
            {
                using (var writer = new BinaryWriter(data, System.Text.Encoding.UTF8, true))
                {
                    string PathOf(Transform t) => t.parent == null ? t.GetSiblingIndex() + ":" + t.name : PathOf(t.parent) + "/" + t.GetSiblingIndex() + ":" + t.name;
                    bool Transient(Transform t) { for (Transform at = t; at != null; at = at.parent) if ((at.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0) return true; return false; }
                    void V(Vector3 value) { writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); }
                    string Identity(Object asset)
                    {
                        if (asset == null) return "null";
                        Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long file), "Unexpected unsaved overview render asset: " + asset.name);
                        return guid + ":" + file;
                    }
                    foreach (var t in All<Transform>(scene).Where(t => !Transient(t)))
                    {
                        writer.Write(PathOf(t)); V(t.localPosition); V(t.localScale); Quaternion q = t.localRotation; writer.Write(q.x); writer.Write(q.y); writer.Write(q.z); writer.Write(q.w); writer.Write(t.gameObject.activeSelf);
                        foreach (var filter in t.GetComponents<MeshFilter>()) writer.Write(Identity(filter.sharedMesh));
                        foreach (var renderer in t.GetComponents<Renderer>())
                        {
                            writer.Write(renderer.GetType().FullName); writer.Write(renderer.enabled); writer.Write((int)renderer.shadowCastingMode); writer.Write(renderer.receiveShadows);
                            foreach (var material in renderer.sharedMaterials) writer.Write(Identity(material));
                            if (renderer is SkinnedMeshRenderer skin) writer.Write(Identity(skin.sharedMesh));
                        }
                        // Collider identities/geometry are retained; only their
                        // enabled flags are the intended isolation correction.
                        foreach (var collider in t.GetComponents<Collider>())
                        {
                            writer.Write(collider.GetType().FullName); writer.Write(collider.isTrigger); writer.Write(collider.contactOffset); writer.Write(Identity(collider.sharedMaterial));
                            if (collider is MeshCollider mesh) { writer.Write(Identity(mesh.sharedMesh)); writer.Write(mesh.convex); writer.Write((int)mesh.cookingOptions); }
                            else if (collider is BoxCollider box) { V(box.center); V(box.size); }
                            else if (collider is CapsuleCollider capsule) { V(capsule.center); writer.Write(capsule.height); writer.Write(capsule.radius); writer.Write(capsule.direction); }
                            else if (collider is SphereCollider sphere) { V(sphere.center); writer.Write(sphere.radius); }
                            else Need(false, "Unreviewed saved overview collider: " + collider.GetType().FullName);
                        }
                    }
                }
                return Hash(data.ToArray());
            }
        }
    }
}
#endif
