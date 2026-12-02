#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedRenderCacheProbe
    {
        const string FarKey = "far_group";
        sealed class FarVariant
        {
            public string Kind, Asset;
            public RoaWorldMapPreparedRenderCatalog.Bundle Bundle;
        }
        static readonly List<FarVariant> FarVariants = new List<FarVariant>();
        static readonly JArray FarNativeRejections = new JArray();
        public static void RunFarContainerFixtureProbe() => Begin(false, true, false, true);
        public static void BeginFarContainerFixtureProbe(bool exitWhenDone = false) => Begin(false, exitWhenDone, false, true);
        static RoaWorldMapPreparedRenderCatalog.Chunk CopyFarSpec(RoaWorldMapPreparedRenderCatalog.Chunk value)
            => JsonUtility.FromJson<RoaWorldMapPreparedRenderCatalog.Chunk>(JsonUtility.ToJson(value));

        static void AddFarFixture(List<AssetBundleBuild> builds, List<RoaWorldMapPreparedRenderCatalog.Chunk> chunks)
        {
            FarVariants.Clear(); FarNativeRejections.Clear(); _report["farMalformedNativeRejections"] = FarNativeRejections;
            foreach (var near in chunks) near.Role = RoaWorldMapPreparedRenderCatalog.NearRole;
            var meshes = new Mesh[2];
            for (int i = 0; i < meshes.Length; i++)
            {
                var original = AssetDatabase.LoadAssetAtPath<GameObject>(_assets + "/chunk_" + i + ".prefab");
                Need(original != null, "Owned near prefab is missing before grouped far construction.");
                meshes[i] = Object.Instantiate(original.GetComponentInChildren<MeshFilter>(true).sharedMesh);
                meshes[i].name += "_GroupedFar";
                Need(!meshes[i].isReadable, "Native far fixture clone retained CPU readability.");
                AssetDatabase.CreateAsset(meshes[i], _assets + "/far_mesh_" + i + ".asset");
            }
            var extraStream = Object.Instantiate(meshes[0]); extraStream.name = "OwnedUnaccountedFarVertexStream";
            AssetDatabase.CreateAsset(extraStream, _assets + "/far_extra_stream.asset");
            foreach (string kind in new[] { "good", "extra", "missing", "streams" })
            {
                var root = new GameObject("OwnedFarContainer"); SceneManager.MoveGameObjectToScene(root, _preview);
                try
                {
                    for (int i = 0; i < 2; i++)
                    {
                        if (kind == "missing" && i == 1) continue;
                        var group = new GameObject(i == 0 ? "leaf_a" : "leaf_b"); group.transform.SetParent(root.transform, false);
                        var source = AssetDatabase.LoadAssetAtPath<GameObject>(_assets + "/chunk_" + i + ".prefab");
                        var copy = Object.Instantiate(source); copy.name = source.name;
                        copy.transform.SetParent(group.transform, false);
                        copy.GetComponentInChildren<MeshFilter>(true).sharedMesh = meshes[i];
                        if (kind == "streams" && i == 0)
                            copy.GetComponentInChildren<MeshRenderer>(true).additionalVertexStreams = extraStream;
                    }
                    if (kind == "extra") new GameObject("undeclared_leaf").transform.SetParent(root.transform, false);
                    string path = _assets + "/far_" + kind + ".prefab";
                    Need(PrefabUtility.SaveAsPrefabAsset(root, path) != null, "Could not save owned grouped far fixture.");
                    string file = "prepared_probe_" + _id + "_far_" + kind + ".bundle";
                    var bundle = new RoaWorldMapPreparedRenderCatalog.Bundle { Key = "far_" + kind + "_bundle", File = file,
                        AssetNames = new[] { path.ToLowerInvariant() } };
                    builds.Add(new AssetBundleBuild { assetBundleName = file, assetNames = new[] { path } });
                    FarVariants.Add(new FarVariant { Kind = kind, Asset = path, Bundle = bundle });
                }
                finally { Object.DestroyImmediate(root); }
            }
            var good = FarVariants.Single(value => value.Kind == "good");
            chunks.Add(new RoaWorldMapPreparedRenderCatalog.Chunk { Key = FarKey, ZoneId = "z_15_10",
                Role = RoaWorldMapPreparedRenderCatalog.FarContainerRole, AssetName = good.Asset.ToLowerInvariant(), Bundle = good.Bundle,
                SharedKeys = new[] { "shared" }, RawGeometryBytes = checked(chunks[0].RawGeometryBytes + chunks[1].RawGeometryBytes),
                MapBounds = new[] { 0f, 0f, 0f, 20f, 20f, 20f },
                FarLeaves = new[] {
                    new RoaWorldMapPreparedRenderCatalog.FarLeaf { NearKey = "chunk_0", ChildName = "leaf_a", RawGeometryBytes = chunks[0].RawGeometryBytes },
                    new RoaWorldMapPreparedRenderCatalog.FarLeaf { NearKey = "chunk_1", ChildName = "leaf_b", RawGeometryBytes = chunks[1].RawGeometryBytes } } });
        }
        static void FinishFarFixture(AssetBundleManifest manifest, string sharedFile)
        {
            foreach (var variant in FarVariants)
            {
                string path = Path.Combine(_bundleRoot, variant.Bundle.File);
                variant.Bundle.Bytes = new FileInfo(path).Length; variant.Bundle.SHA256 = Hash(path);
                Need(BuildPipeline.GetCRCForAssetBundle(path, out uint crc), "Grouped far fixture CRC sidecar missing.");
                variant.Bundle.Crc = crc; variant.Bundle.NativeReservationBytes = variant.Bundle.Bytes;
                OwnedBundleNames.Add(variant.Bundle.File);
                Need(manifest.GetAllDependencies(variant.Bundle.File).SequenceEqual(new[] { sharedFile }),
                    "Grouped far fixture unexpectedly depends on another chunk bundle.");
            }
        }
        static RoaWorldMapPreparedRenderCatalog.Document FarDocument(string kind = "good")
        {
            var document = RoaWorldMapPreparedRenderCatalog.Clone(_document);
            var far = document.Chunks.Single(value => value.Key == FarKey);
            var variant = FarVariants.Single(value => value.Kind == kind);
            far.Bundle = JsonUtility.FromJson<RoaWorldMapPreparedRenderCatalog.Bundle>(JsonUtility.ToJson(variant.Bundle));
            far.AssetName = variant.Asset.ToLowerInvariant();
            far.NativeReservationBytes = RoaWorldMapPreparedRenderCatalog.MinimumFarReservationBytes(
                far.RawGeometryBytes, far.Bundle.NativeReservationBytes, far.FarLeaves.Length);
            return document;
        }
        static void RejectFarMetadata(Action<RoaWorldMapPreparedRenderCatalog.Document> change, string expected)
        {
            var document = FarDocument(); change(document); bool rejected = false;
            try { RoaWorldMapPreparedRenderCatalog.Validate(document); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains(expected); }
            Need(rejected, "Grouped far malformed metadata was not rejected at its intended contract: " + expected);
        }
        static IEnumerator RejectedFar(RoaWorldMapPreparedRenderCatalog.Document document, string expected, string name)
        {
            var cache = New(document, RoaWorldMapPreparedRenderCache.DefaultBudgetBytes);
            cache.SetSelection(new[] { FarKey }, Array.Empty<string>());
            yield return Until(() => cache.TryGetIssue(FarKey, out string issue) && issue.StartsWith("failed:", StringComparison.Ordinal),
                "Malformed grouped far native prefab did not fail.");
            Need(cache.TryGetIssue(FarKey, out string actual) && actual.Contains(expected) && cache.TotalBundleOpens >= 2
                && !cache.TryGetInstance(FarKey, out _), "Native grouped far did not fail at the intended actual prefab boundary.");
            cache.Dispose(); yield return Drain(cache);
            var witness = new JObject { ["expectedBoundary"] = expected, ["actualNativeFailure"] = actual,
                ["nativeBundleOpens"] = cache.TotalBundleOpens, ["afterActualRetirement"] = State(cache) };
            FarNativeRejections.Add(witness);
            if (name != null) Row(name, witness); else Write();
        }
        static IEnumerator ExerciseFarContainers()
        {
            Fixture(); Need(!_published && _document.Version == 2, "Grouped far requires the existing isolated native fixture.");
            var cache = New(FarDocument(), RoaWorldMapPreparedRenderCache.DefaultBudgetBytes);
            cache.SetSelection(new[] { FarKey, "chunk_0" }, Array.Empty<string>());
            yield return Ready(cache, FarKey, "chunk_0");
            Need(cache.TryGetInstance(FarKey, out var group), "Actual grouped far missing.");
            Need(cache.TryGetInstance("chunk_0", out var near), "Actual near missing.");
            var a = group.transform.Find("leaf_a"); var b = group.transform.Find("leaf_b");
            var meshes = group.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh).ToArray();
            Need(a != null && b != null && a.parent == group.transform && b.parent == group.transform && meshes.Length == 2
                && meshes.All(mesh => mesh != null && !mesh.isReadable && mesh.vertexCount == 12288), "Native far leaves/count/layout changed.");
            long expected = _document.Chunks.Where(value => value.Key == FarKey || value.Key == "chunk_0").Sum(value => value.NativeReservationBytes)
                + _document.Shared.Single().NativeReservationBytes;
            Need(cache.AccountedBytes == expected && cache.SharedCount == 1 && cache.LiveCount == 2
                && cache.AccountedBytes <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes, "Far/near/shared did not use one global reservation.");
            a.gameObject.SetActive(false);
            Need(!a.gameObject.activeInHierarchy && b.gameObject.activeInHierarchy && near.activeInHierarchy,
                "One far leaf toggle hid another leaf or the independently loaded near.");
            a.gameObject.SetActive(true); Need(a.gameObject.activeInHierarchy, "Far leaf coverage could not be restored.");
            cache.Dispose(); yield return Drain(cache);
            Need(group == null && near == null && meshes.All(mesh => mesh == null), "Actual grouped far retirement retained native instances/meshes.");
            Row("v2-multiple-native-far-leaves-independent-toggle-and-global-near-shared-budget", State(cache));

            yield return RejectedFar(FarDocument("extra"), "root/declared leaf count", null);
            yield return RejectedFar(FarDocument("streams"), "without branches/extras", "v2-native-extra-far-leaf-rejected");
            yield return RejectedFar(FarDocument("missing"), "root/declared leaf count", "v2-native-missing-far-leaf-rejected");
            RejectFarMetadata(document => document.Chunks.Single(value => value.Key == FarKey).Role = "farcontainer", "unsupported chunk role");
            RejectFarMetadata(document => document.Chunks.Single(value => value.Key == FarKey).FarLeaves[0].NearKey = "chunk_2", "same-zone near");
            RejectFarMetadata(document => document.Chunks.Single(value => value.Key == FarKey).FarLeaves[1].NearKey = "chunk_0", "repeated");
            var wrongRole = FarDocument(); var role = wrongRole.Chunks.Single(value => value.Key == FarKey);
            var original = wrongRole.Chunks.Single(value => value.Key == "chunk_0");
            role.Role = RoaWorldMapPreparedRenderCatalog.NearRole; role.FarLeaves = null;
            role.SourceMeshName = original.SourceMeshName; role.SourcePath = original.SourcePath; role.SourceGuid = original.SourceGuid;
            role.SourceLocalId = original.SourceLocalId; role.GeometryFingerprint = original.GeometryFingerprint;
            role.SubMesh = original.SubMesh; role.FirstTriangle = original.FirstTriangle; role.TriangleCount = original.TriangleCount;
            yield return RejectedFar(wrongRole, "one non-readable exact render leaf", "v2-wrong-near-role-rejects-actual-multiple-leaves-and-invalid-role-links");
            var wrongRaw = FarDocument(); var raw = wrongRaw.Chunks.Single(value => value.Key == FarKey);
            raw.FarLeaves[0].RawGeometryBytes += 4; raw.RawGeometryBytes += 4;
            raw.NativeReservationBytes = RoaWorldMapPreparedRenderCatalog.MinimumFarReservationBytes(raw.RawGeometryBytes,
                raw.Bundle.NativeReservationBytes, raw.FarLeaves.Length);
            yield return RejectedFar(wrongRaw, "native leaf raw bytes", "v2-native-leaf-raw-mismatch-rejected");
        }
    }
}
#endif
