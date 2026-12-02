#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Called inside the existing scene budget after packed-height source validation and
    /// desktop pruning, before metadata capture and remaining CPU mesh rewriting. No scene is saved.</summary>
    public static class RoaWorldMapPreparedFarNearBuildPolicy
    {
        public const string InputEnvironment = "ROA_MAP_FAR_NEAR_BUILD_INPUT", HashEnvironment = "ROA_MAP_FAR_NEAR_BUILD_INPUT_SHA256";
        public sealed class Result
        {
            internal Mesh[] Removed;
            internal Scene Scene;
            internal RoaWorldMapPreparedFarNear Consumer;
            internal RoaBridgeGroundCut[] RetainedCuts;
            public long SourceRawBytesNoLongerEmbedded { get; internal set; }
            public long RetainedDynamicRawBytes { get; internal set; }
            public int StrippedSources { get; internal set; }
            // Distinct remaining scene dependencies, including hidden source counterparts.
            // RetainedDynamicRawBytes above counts authored visible rows only; it is not this total.
            public int RemainingEmbeddedMeshCount { get; private set; }
            public long RemainingEmbeddedMeshRawBytes { get; private set; }
            public string ReceiptSHA256 { get; internal set; }
            public void VerifyAfterHeightMetadata()
            {
                var deps = new HashSet<Object>(EditorUtility.CollectDependencies(Scene.GetRootGameObjects()));
                Need(Removed.All(mesh => !deps.Contains(mesh)), "an original render Mesh still enters scene dependencies; preload exclusion is not complete");
                Need(Consumer != null && Consumer.gameObject.scene == Scene, "transient Far/Near owner lost");
                Need(RetainedCuts.All(cut => cut != null && cut.SourcePairIntact()), "retained bridge cut source/visual pair changed during mesh rewriting");
                RemainingEmbeddedMeshCount = 0; RemainingEmbeddedMeshRawBytes = 0;
                foreach (var mesh in deps.OfType<Mesh>())
                {
                    using var lease = MeshUtility.AcquireReadOnlyMeshData(mesh); long bytes = lease[0].GetIndexData<byte>().Length;
                    for (int stream = 0; stream < mesh.vertexBufferCount; stream++) bytes = checked(bytes + lease[0].GetVertexData<byte>(stream).Length);
                    RemainingEmbeddedMeshRawBytes = checked(RemainingEmbeddedMeshRawBytes + bytes); RemainingEmbeddedMeshCount++;
                }
            }
        }
        sealed class Alias { internal Object Owner; internal string Property; internal Mesh Mesh; }
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException("Full map preload strip: " + message); }
        static string Hash(string path) => RoaWorldMapPreparedFarNear.SHA(File.ReadAllBytes(RoaWorldMapBuildSceneProjection.AuthorityPath(path)));
        static bool Same(Matrix4x4 matrix, int[] bits)
        { if (bits?.Length != 16) return false; for (int i = 0; i < 16; i++) if (BitConverter.SingleToInt32Bits(matrix[i]) != bits[i]) return false; return true; }
        static bool Same(Bounds b, int[] bits)
        {
            if (bits?.Length != 6) return false;
            for (int axis = 0; axis < 3; axis++) if (BitConverter.SingleToInt32Bits(b.center[axis]) != bits[axis]
                || BitConverter.SingleToInt32Bits(b.extents[axis]) != bits[axis + 3]) return false;
            return true;
        }
        static bool Identity(Mesh mesh, RoaWorldMapPreparedFarNear.Source source)
            => mesh != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id)
                && guid == source.Guid && id.ToString(System.Globalization.CultureInfo.InvariantCulture) == source.LocalId;
        static Alias[] Aliases(Scene scene, HashSet<Mesh> selected)
        {
            var result = new List<Alias>();
            foreach (var owner in EditorUtility.CollectDependencies(scene.GetRootGameObjects()).Distinct())
            {
                if (!(owner is Component) && !(owner is ScriptableObject) && !(owner is GameObject)) continue;
                using var so = new SerializedObject(owner); var p = so.GetIterator();
                while (p.Next(true)) if (p.propertyType == SerializedPropertyType.ObjectReference && p.objectReferenceValue is Mesh mesh && selected.Contains(mesh))
                    result.Add(new Alias { Owner = owner, Property = p.propertyPath, Mesh = mesh });
            }
            return result.ToArray();
        }
        static bool HeightSlot(Alias alias)
        {
            if (alias.Owner is RoaWorldExteriorSurface) return alias.Property == nameof(RoaWorldExteriorSurface.MobileMesh);
            if (!(alias.Owner is RoaWorldMapSectorAppearance)) return false;
            if (alias.Property == nameof(RoaWorldMapSectorAppearance.MobileGround)) return true;
            const string prefix = "SurfaceCovers.Array.data[";
            return alias.Property.StartsWith(prefix, StringComparison.Ordinal) && alias.Property.EndsWith("]", StringComparison.Ordinal)
                && int.TryParse(alias.Property.Substring(prefix.Length, alias.Property.Length - prefix.Length - 1), out int index) && index >= 0;
        }
        static JObject ReadPointer(JToken pin)
        {
            string path = (string)pin["path"], sha = (string)pin["sha256"];
            Need(Path.IsPathRooted(path) && File.Exists(path) && RoaWorldMapPreparedRenderCatalog.IsHash(sha), "unsafe/unbound acceptance pointer");
            var bytes = File.ReadAllBytes(path); Need(RoaWorldMapPreparedFarNear.SHA(bytes) == sha, "acceptance bytes changed: " + path);
            return JObject.Parse(new System.Text.UTF8Encoding(false, true).GetString(bytes));
        }
        /// <summary>Executable without a scene or payload IO. Exercises the SAME production
        /// partition admission, including loss of the final interval and an entire submesh.</summary>
        public static string VerifyDataOnly()
        {
            var rows = new JArray();
            RoaWorldMapPreparedRenderCatalog.Chunk Part(int sub, int first, int count)
                => new RoaWorldMapPreparedRenderCatalog.Chunk { SubMesh = sub, FirstTriangle = first, TriangleCount = count };
            var all = new[] { Part(0, 0, 2), Part(0, 2, 1), Part(1, 0, 2) };
            void Case(string name, IEnumerable<RoaWorldMapPreparedRenderCatalog.Chunk> parts, bool pass)
            {
                bool accepted = true;
                try { RoaWorldMapPreparedFarNear.ValidateCompleteNearPartition(new[] { 3, 2 }, parts); }
                catch (InvalidOperationException) { accepted = false; }
                Need(accepted == pass, "partition behavioral case failed: " + name);
                rows.Add(new JObject { ["name"] = name, ["status"] = "PASS", ["partitionAccepted"] = accepted });
            }
            Case("complete-original-two-submeshes", all, true);
            Case("final-chunk-missing", new[] { all[0], all[2] }, false);
            Case("whole-submesh-missing", new[] { all[0], all[1] }, false);
            Case("duplicate-interval", all.Concat(new[] { all[1] }), false);
            Case("unknown-submesh", all.Concat(new[] { Part(2, 0, 1) }), false);
            Case("reordered-complete-input", all.Reverse(), true);
            return new JObject { ["schema"] = "roa.fullMapFarNearPartitionBehavior.v1", ["status"] = "PASS_DATA_ONLY_ORIGINAL_SUBMESH_COVERAGE_NO_IO",
                ["cases"] = rows, ["sceneOpened"] = false, ["payloadIO"] = false, ["nativeCacheOrCameraQualified"] = false }.ToString();
        }
        public static Result ApplyIfConfigured(Scene scene)
        {
            string input = Environment.GetEnvironmentVariable(InputEnvironment), sha = Environment.GetEnvironmentVariable(HashEnvironment);
            if (string.IsNullOrEmpty(input) && string.IsNullOrEmpty(sha)) return null;
            Need(scene.IsValid() && scene.isLoaded && scene.path == KromkaLocationSceneCatalog.WorldMapScenePath,
                "canonical transient build scene required");
            Need(Path.IsPathRooted(input) && RoaWorldMapPreparedRenderCatalog.IsHash(sha) && Hash(input) == sha, "explicit unchanged build admission required");
            var bytes = File.ReadAllBytes(input); Need(RoaWorldMapPreparedFarNear.SHA(bytes) == sha, "build input changed while capturing");
            var document = JObject.Parse(new System.Text.UTF8Encoding(false, true).GetString(bytes));
            Need((string)document["schema"] == "roa.fullMapFarNearBuildAdmission.v1", "unknown build admission");
            var visual = ReadPointer(document["visualAcceptance"]); var payload = ReadPointer(document["runtimePayloadAcceptance"]);
            Need((string)visual["status"] == "ACCEPT_FULL197_AND_EXTERIOR_FAR_NEAR_SUPPORTED_VIEWS"
                && (string)payload["status"] == "PASS_COMPLETE_TARGET_FAR_NEAR_BUNDLES_AND_NATIVE_CONTEXT", "candidate-only or partial evidence cannot strip production sources");
            string catalogPath = (string)document["catalogAssetPath"], publicationPath = (string)document["transitionAssetPath"];
            Need(catalogPath?.StartsWith("Assets/", StringComparison.Ordinal) == true && publicationPath?.StartsWith("Assets/", StringComparison.Ordinal) == true,
                "catalog/transition must be string-only imported JSON assets");
            var catalogAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(catalogPath); var publicationAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(publicationPath);
            Need(catalogAsset != null && publicationAsset != null && Hash(catalogPath) == (string)document["catalogSHA256"]
                && Hash(publicationPath) == (string)document["transitionSHA256"], "publication assets changed");
            Need(AssetDatabase.GetDependencies(catalogPath, true).SequenceEqual(new[] { catalogPath })
                && AssetDatabase.GetDependencies(publicationPath, true).SequenceEqual(new[] { publicationPath }), "catalog contains native render dependencies");
            var publication = JsonUtility.FromJson<RoaWorldMapPreparedFarNear.Publication>(publicationAsset.text);
            var catalog = RoaWorldMapPreparedRenderCatalog.Parse(catalogAsset, true);
            Need(catalog.Target == "WebGL", "transient WebGL scene requires WebGL payloads");
            Need(publication.CatalogSHA256 == Hash(catalogPath) && publication.SourceSceneSHA256 == Hash(KromkaLocationSceneCatalog.WorldMapScenePath)
                && publication.VisualAcceptanceSHA256 == (string)document["visualAcceptance"]["sha256"]
                && publication.RuntimePayloadAcceptanceSHA256 == (string)document["runtimePayloadAcceptance"]["sha256"], "acceptance source closure differs");
            foreach (JToken proof in new[] { visual, payload })
                Need((string)proof["catalogSHA256"] == publication.CatalogSHA256 && (string)proof["contextSHA256"] == publication.ContextSHA256
                    && (string)proof["sourceSceneSHA256"] == publication.SourceSceneSHA256
                    && (string)proof["completeSourceCoverageSHA256"] == publication.CompleteSourceCoverageSHA256, "acceptance does not cover these exact payload/source bindings");
            // Existing publisher bundles, including texture-only shared payloads, remain byte-pinned.
            string rootPath = Path.GetFullPath("Assets/StreamingAssets/" + RoaWorldMapPreparedRenderCatalog.BundleFolder + "/WebGL");
            foreach (var bundle in catalog.Shared.Concat(catalog.Chunks.Select(c => c.Bundle)))
            {
                string path = Path.Combine(rootPath, bundle.File);
                Need(File.Exists(path) && new FileInfo(path).Length == bundle.Bytes && Hash(path) == bundle.SHA256, "native bundle bytes changed: " + bundle.Key);
            }
            var admitted = RoaWorldMapPreparedFarNear.Admit(catalog, publication);
            var coverage = ReadPointer(document["completeSourceCoverage"]);
            Need((string)document["completeSourceCoverage"]["sha256"] == publication.CompleteSourceCoverageSHA256
                && (string)coverage["sceneSHA256"] == publication.SourceSceneSHA256 && coverage["renderers"].Count() == publication.ExpectedSources,
                "full source coverage is not the captured canonical authority");
            Need(RoaWorldMapPreparedArchitectureAuthoring.ValidateSavedSourceCoverage(coverage) == publication.ExpectedSources,
                "published coverage no longer matches every current saved source renderer");
            var authority = ((JArray)coverage["renderers"]).OfType<JObject>().ToDictionary(r => (string)r["path"], StringComparer.Ordinal);
            var owners = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).ToArray();
            Need(owners.Length == 1 && owners[0].SectorAppearances?.Length == 197, "canonical 197 owner structure changed"); var map = owners[0].transform;
            Need(map.parent == null && Same(map.localToWorldMatrix, publication.RootWorldMatrixBits), "canonical native root frame changed");
            Need(new HashSet<string>(publication.Sources.Select(s => map.name + "/" + s.RendererPath), StringComparer.Ordinal).SetEquals(authority.Keys),
                "a canonical source renderer is missing or a hidden/foreign renderer was substituted");
            Need(map.GetComponent<RoaWorldMapPreparedFarNear>() == null && map.GetComponentInChildren<RoaWorldMapRoadConsumer>(true) == null,
                "do not compose the historical two-road strip with full-map ownership");
            var filters = new List<MeshFilter>(); var renderers = new List<MeshRenderer>(); var removed = new HashSet<Mesh>();
            var retained = new HashSet<Mesh>(); var rows = new JArray(); long raw = 0;
            var retainedCuts = new HashSet<RoaBridgeGroundCut>();
            foreach (var source in publication.Sources)
            {
                var expected = authority[map.name + "/" + source.RendererPath];
                Need(source.Guid == (string)expected["meshGuid"] && source.LocalId == (string)expected["meshLocalId"], "canonical source identity differs");
                var at = map.Find(source.RendererPath); var filter = at != null ? at.GetComponent<MeshFilter>() : null; var renderer = at != null ? at.GetComponent<MeshRenderer>() : null;
                Need(filter != null && renderer != null && Identity(filter.sharedMesh, source) && Same(at.localToWorldMatrix, source.WorldMatrixBits)
                    && Same(renderer.bounds, source.WorldBoundsBits) && Same(filter.sharedMesh.bounds, source.MeshBoundsBits), "saved source native identity/frame/bounds changed: " + source.Key);
                Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(filter.sharedMesh) == source.GeometryFingerprint
                    && RoaWorldMapPreparedFarNear.SHA(System.Text.Encoding.UTF8.GetBytes(RoaWorldMapRoadBuildPolicy.RendererState(renderer))) == source.RendererStateSHA256,
                    "saved source geometry/renderer context changed: " + source.Key);
                if (source.Disposition == "retained-dynamic")
                {
                    var cut = at.GetComponentInParent<RoaBridgeGroundCut>(true);
                    Need(cut != null && cut.SourcePairIntact() && at.name == "BridgeGroundCut_VISUAL", "only explicitly covered bridge-cut visual pairs may retain dynamic source ownership");
                    retainedCuts.Add(cut); retained.Add(filter.sharedMesh); continue;
                }
                Need(source.CastsShadows == (renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off), "source shadow context differs");
                Need(!renderer.HasPropertyBlock() && !renderer.forceRenderingOff && renderer.additionalVertexStreams == null && renderer.enlightenVertexStream == null,
                    "unsupported dynamic/extra vertex context must remain an explicit retained source");
                filters.Add(filter); renderers.Add(renderer); removed.Add(filter.sharedMesh); raw = checked(raw + source.OriginalRawBytes);
                rows.Add(new JObject { ["key"] = source.Key, ["path"] = source.RendererPath, ["guid"] = source.Guid, ["localId"] = source.LocalId });
            }
            Need(!removed.Overlaps(retained), "a streamed source Mesh also belongs to retained dynamic geometry");
            Need(retainedCuts.Count == 3, "the canonical three bridge dynamic pairs must remain intact");
            var aliases = Aliases(scene, removed);
            foreach (var alias in aliases)
                Need(HeightSlot(alias) || alias.Owner is MeshFilter f && filters.Contains(f) && alias.Property == "m_Mesh"
                    || alias.Owner is MeshCollider c && !c.enabled && alias.Property == "m_Mesh" && c.gameObject.scene == scene,
                    "unqualified Mesh alias would still preload the source: " + alias.Owner.name + "/" + alias.Property);
            // All source authority/complete Near partitions/Far leaves/native payloads were checked before mutation.
            // Packed metadata capture follows; it is the only code allowed to clear the remaining height slots.
            foreach (var filter in filters) filter.sharedMesh = null;
            foreach (var renderer in renderers) { renderer.enabled = false; renderer.sharedMaterials = Array.Empty<Material>(); }
            foreach (var alias in aliases) if (alias.Owner is MeshCollider collider) collider.sharedMesh = null;
            var receipt = new JObject { ["schema"] = "roa.fullMapFarNearTransientPreloadStrip.v1", ["buildAdmissionSHA256"] = sha,
                ["sourceSceneSHA256"] = publication.SourceSceneSHA256, ["catalogSHA256"] = publication.CatalogSHA256,
                ["transitionSHA256"] = Hash(publicationPath), ["strippedRenderSources"] = filters.Count, ["sourceRawBytes"] = raw,
                ["retainedDynamicRawBytes"] = admitted.RetainedDynamicRawBytes, ["originalMaterialsCleared"] = true,
                ["heightMetadataStillMustRemoveRemainingAliases"] = true, ["rows"] = rows };
            string receiptSHA = RoaWorldMapPreparedFarNear.SHA(System.Text.Encoding.UTF8.GetBytes(receipt.ToString(Newtonsoft.Json.Formatting.None)));
            var consumer = map.gameObject.AddComponent<RoaWorldMapPreparedFarNear>(); consumer.ConfigureTransientBuild(catalogAsset, publicationAsset, receiptSHA);
            return new Result { Removed = removed.ToArray(), RetainedCuts = retainedCuts.ToArray(), Scene = scene, Consumer = consumer, SourceRawBytesNoLongerEmbedded = raw,
                RetainedDynamicRawBytes = admitted.RetainedDynamicRawBytes, StrippedSources = filters.Count, ReceiptSHA256 = receiptSHA };
        }
    }
}
#endif
