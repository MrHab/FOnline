#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact transient scene rewrite proof. Synthetic entry needs no generated publication; saved-scene entry requires the actual WebGL publication.</summary>
    public static class RoaWorldMapWebGlSceneBudgetProbe
    {
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static string Hash(string path)
        { using var sha = SHA256.Create(); using var input = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant(); }
        static Mesh Source()
        {
            var mesh = new Mesh { name = "Owned exact render source", indexFormat = IndexFormat.UInt32 };
            mesh.vertices = new[] { new Vector3(-1,.125f,-1), new Vector3(1,.25f,-1), new Vector3(-1,.75f,1), new Vector3(1,.5f,1) };
            mesh.normals = Enumerable.Repeat(Vector3.up, 4).ToArray(); mesh.tangents = Enumerable.Repeat(new Vector4(1,0,0,1), 4).ToArray();
            mesh.uv = new[] { new Vector2(0,0), new Vector2(1,0), new Vector2(0,1), new Vector2(1,1) };
            mesh.colors32 = new[] { new Color32(1,2,3,255), new Color32(10,20,30,255), new Color32(50,60,70,255), new Color32(100,110,120,255) };
            mesh.subMeshCount = 2; mesh.SetTriangles(new[] { 0,2,1 }, 0); mesh.SetTriangles(new[] { 2,3,1 }, 1); mesh.RecalculateBounds(); return mesh;
        }
        static void Reject(Action action, string label, JArray rows)
        {
            bool rejected = false; try { action(); } catch (BuildFailedException) { rejected = true; }
            Need(rejected, "Exact geometry verification accepted " + label); rows.Add(new JObject { ["case"] = label, ["status"] = "PASS_REJECTED" });
        }
        static void Write(string directory, JObject report)
        { Directory.CreateDirectory(directory); File.WriteAllText(directory + "/report.json", report.ToString() + "\n"); }
        [MenuItem("Realm of Ashes/World map packed picking/Check exact direct scene mesh rewrite (synthetic)")]
        public static void Run() => Wrapper(false);
        [MenuItem("Realm of Ashes/World map packed picking/Check exact compact saved scene rewrite")]
        public static void RunSavedScene() => Wrapper(true);
        static void Wrapper(bool saved)
        {
            try { Verify(saved); if (Application.isBatchMode) EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
        public static JObject VerifySynthetic() => Verify(false);
        static JObject Verify(bool saved)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling, "Scene rewrite proof requires idle Edit mode.");
            Need(RoaWorldMapHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.Count == 0 && RoaWorldMapPackedHeightCache.AccountedBytes == 0,
                "Do not replace another owner's live map height readers.");
            string directory = "Library/WorldMapWebGlSceneBudgetProbe/run_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N");
            var rows = new JArray(); var report = new JObject { ["status"] = "RUNNING", ["scope"] = saved ? "Actual saved compact scene exact direct-reference rewrite" : "Synthetic actual policy helper, no producer prerequisite",
                ["policySHA256"] = Hash("Assets/Editor/RoaWorldMapWebGlSceneBudget.cs"), ["probeSHA256"] = Hash("Assets/Editor/RoaWorldMapWebGlSceneBudgetProbe.cs"),
                ["nativePlayerMemoryOrVisualAcceptance"] = false, ["cases"] = rows };
            Scene active = SceneManager.GetActiveScene(), fixture = default; var setup = EditorSceneManager.GetSceneManagerSetup();
            var original = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            var dirty = original.ToDictionary(scene => scene.handle, scene => scene.isDirty); var loaded = original.ToDictionary(scene => scene.handle, scene => scene.isLoaded);
            Object[] selection = Selection.objects; Object activeSelection = Selection.activeObject;
            var owned = new List<Object>(); var files = new Dictionary<string, string>(StringComparer.Ordinal); var dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
            RoaWorldMapWebGlSceneBudget.RewriteResult result = null; Exception failure = null;
            void Preserve(string path)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path) || files.ContainsKey(path)) return;
                files.Add(path, Hash(path)); if (File.Exists(path + ".meta")) files.Add(path + ".meta", Hash(path + ".meta"));
                dependencies[path] = AssetDatabase.GetAssetDependencyHash(path).ToString();
            }
            try
            {
                if (saved)
                {
                    Preserve(KromkaLocationSceneCatalog.WorldMapScenePath);
                    fixture = EditorSceneManager.OpenPreviewScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                    foreach (var reference in RoaWorldMapWebGlSceneBudget.DirectMeshReferences(fixture)) Preserve(AssetDatabase.GetAssetPath(reference.Mesh));
                    Need(RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(fixture, BuildTarget.StandaloneWindows64) == null, "Non-WebGL build scene was unexpectedly rewritten.");
                    result = RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(fixture, BuildTarget.WebGL);
                    Need(result != null && result.PackedBindings == 214 && result.Surfaces == 198, "Saved scene does not bind the complete 214 compact height sources.");
                    rows.Add(new JObject { ["case"] = "saved-scene-214-height-bindings-shared-exact-render-only-copies", ["status"] = "PASS", ["result"] = result.Describe() });
                }
                else
                {
                    fixture = EditorSceneManager.NewPreviewScene();
                    var host = new GameObject("Owned exact map scene rewrite"); host.hideFlags = HideFlags.HideAndDontSave; host.SetActive(false); SceneManager.MoveGameObjectToScene(host, fixture);
                    var a = Source(); var b = Source(); var unreadable = Source(); unreadable.UploadMeshData(true); owned.Add(a); owned.Add(b); owned.Add(unreadable);
                    string aBefore = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(a), bBefore = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(b);
                    host.transform.localPosition = new Vector3(3, 4, -5); host.transform.localRotation = Quaternion.Euler(5, 40, 12); host.transform.localScale = new Vector3(1.2f, 1.4f, .8f);
                    var filter = host.AddComponent<MeshFilter>(); filter.sharedMesh = a; var renderer = host.AddComponent<MeshRenderer>();
                    var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Hidden/InternalErrorShader"); Need(shader != null, "Fixture shader unavailable.");
                    var material = new Material(shader); owned.Add(material); renderer.sharedMaterials = new[] { material, material };
                    var collider = host.AddComponent<MeshCollider>(); collider.enabled = false; collider.sharedMesh = a;
                    var sector = host.AddComponent<RoaWorldMapSectorAppearance>(); sector.enabled = false; sector.PackedHeights = true;
                    sector.DesktopGround = a; sector.MobileGround = a; sector.SurfaceCovers = new[] { a, null, b }; sector.OriginalMeshes = new[] { a, b, a };
                    var exterior = host.AddComponent<RoaWorldExteriorSurface>(); exterior.enabled = false; exterior.PackedHeights = true; exterior.DesktopMesh = b; exterior.MobileMesh = a;
                    var privateOwner = host.AddComponent<RoaBridgeGroundCut>(); privateOwner.enabled = false;
                    using (var serialized = new SerializedObject(privateOwner))
                    { serialized.FindProperty("_sourceMesh").objectReferenceValue = a; serialized.FindProperty("_renderedMesh").objectReferenceValue = b; serialized.ApplyModifiedPropertiesWithoutUndo(); }
                    var child = new GameObject("Owned skinned reference"); child.transform.SetParent(host.transform, false);
                    var skinned = child.AddComponent<SkinnedMeshRenderer>(); skinned.enabled = false; skinned.sharedMesh = a; skinned.sharedMaterials = new[] { material, material };
                    var other = new GameObject("Already non-readable reference"); other.transform.SetParent(host.transform, false); var otherFilter = other.AddComponent<MeshFilter>(); otherFilter.sharedMesh = unreadable;
                    Need(RoaWorldMapWebGlSceneBudget.ApplyBuildPolicyForProbe(fixture, BuildTarget.WebGL) == null && filter.sharedMesh == a && sector.MobileGround == a,
                        "Production policy mutated a non-canonical scene or required a producer for its exclusion branch.");
                    rows.Add(new JObject { ["case"] = "non-canonical-scene-untouched-without-publication", ["status"] = "PASS" });
                    var drawSource = Source(); owned.Add(drawSource);
                    var drawOnly = new GameObject("Render-only indexed mesh"); drawOnly.transform.SetParent(host.transform, false);
                    var drawFilter = drawOnly.AddComponent<MeshFilter>(); drawFilter.sharedMesh = drawSource;
                    result = RoaWorldMapWebGlSceneBudget.RewriteSceneMeshes(fixture, true);
                    Need(result.Copies.Count == 3 && result.Copies[a] != result.Copies[b] && result.Copies[a].name == a.name && result.Copies[b].name == b.name,
                        "Clone deduplication merged different source identities or changed authored names.");
                    Need(result.NarrowedIndexBuffers == 1 && result.IndexBytesSaved == 12 && drawSource.indexFormat == IndexFormat.UInt32
                        && drawFilter.sharedMesh.indexFormat == IndexFormat.UInt16 && !drawFilter.sharedMesh.isReadable
                        && result.Copies[a].indexFormat == IndexFormat.UInt32 && result.Copies[b].indexFormat == IndexFormat.UInt32,
                        "Expected six losslessly narrowed indices only in the unaliased render copy.");
                    Need(filter.sharedMesh == result.Copies[a] && collider.sharedMesh == result.Copies[a] && skinned.sharedMesh == result.Copies[a]
                        && sector.MobileGround == result.Copies[a] && sector.DesktopGround == result.Copies[a] && exterior.MobileMesh == result.Copies[a]
                        && sector.SurfaceCovers[0] == result.Copies[a] && sector.SurfaceCovers[1] == null && sector.SurfaceCovers[2] == result.Copies[b]
                        && sector.OriginalMeshes[0] == result.Copies[a] && sector.OriginalMeshes[1] == result.Copies[b] && sector.OriginalMeshes[2] == result.Copies[a]
                        && privateOwner.SourceMesh == result.Copies[a] && privateOwner.RenderedMesh == result.Copies[b] && otherFilter.sharedMesh == unreadable,
                        "A public/private/collider/skinned/array reference did not share its exact render-only clone.");
                    Need(a.isReadable && b.isReadable && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(a) == aBefore
                        && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(b) == bBefore, "A source Mesh was modified.");
                    rows.Add(new JObject { ["case"] = "all-direct-mesh-owner-types-sharing-null-slot-exact-streams-trs-materials", ["status"] = "PASS", ["result"] = result.Describe() });
                    foreach (string mutation in new[] { "changed-uv", "changed-indices", "changed-bounds", "changed-name" })
                    {
                        var candidate = Object.Instantiate(a); candidate.name = a.name; owned.Add(candidate);
                        if (mutation == "changed-uv") { var uv = candidate.uv; uv[0].x = .125f; candidate.uv = uv; }
                        else if (mutation == "changed-indices") candidate.SetTriangles(new[] { 2,0,1 }, 0);
                        else if (mutation == "changed-bounds") candidate.bounds = new Bounds(candidate.bounds.center + Vector3.up * .125f, candidate.bounds.size);
                        else candidate.name += " altered";
                        Reject(() => RoaWorldMapWebGlSceneBudget.VerifyExactGeometry(a, candidate), mutation, rows);
                    }
                }
                foreach (var before in files) Need(File.Exists(before.Key) && Hash(before.Key) == before.Value, "Saved source file/meta changed: " + before.Key);
                foreach (var before in dependencies) Need(AssetDatabase.GetAssetDependencyHash(before.Key).ToString() == before.Value, "Saved source import dependency changed: " + before.Key);
                report["savedSourceFilesAndMetasUnchanged"] = true; report["sourceFilesChecked"] = files.Count;
                report["sourceImportDependenciesUnchanged"] = true; report["result"] = result.Describe(); report["status"] = "PASS";
            }
            catch (Exception error) { failure = error; report["status"] = "FAIL"; report["error"] = error.ToString(); }
            finally
            {
                try
                {
                    if (fixture.IsValid()) EditorSceneManager.ClosePreviewScene(fixture);
                    result?.Dispose(); foreach (var item in owned) if (item != null) Object.DestroyImmediate(item);
                    if (active.IsValid() && active.isLoaded && SceneManager.GetActiveScene() != active) Need(SceneManager.SetActiveScene(active), "Original active scene did not restore.");
                    var restored = EditorSceneManager.GetSceneManagerSetup(); Need(restored.Length == setup.Length, "Original scene setup count changed.");
                    for (int i = 0; i < setup.Length; i++) Need(restored[i].path == setup[i].path && restored[i].isLoaded == setup[i].isLoaded && restored[i].isActive == setup[i].isActive, "Original scene setup changed.");
                    foreach (var scene in original) Need(scene.IsValid() && scene.isLoaded == loaded[scene.handle] && scene.isDirty == dirty[scene.handle], "Original scene load/dirty state changed.");
                    Selection.objects = selection; Selection.activeObject = activeSelection;
                    Need(Selection.objects.SequenceEqual(selection) && Selection.activeObject == activeSelection, "Editor selection did not restore.");
                    report["fixtureClosedAndOwnedClonesDestroyed"] = true; report["originalScenesAndSelectionRestored"] = true;
                }
                catch (Exception error) { failure ??= error; report["status"] = "FAIL_CLEANUP"; report["cleanupError"] = error.ToString(); }
                report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write(directory, report);
            }
            if (failure != null) throw new InvalidOperationException("Exact scene rewrite proof failed; " + directory + "/report.json", failure);
            Debug.Log("[WORLD MAP EXACT SCENE REWRITE] PASS; " + directory + "/report.json"); return report;
        }
    }
}
#endif
