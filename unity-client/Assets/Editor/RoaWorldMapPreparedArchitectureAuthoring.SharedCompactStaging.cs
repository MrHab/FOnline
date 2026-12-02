#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        sealed partial class Job
        {
            const string CompactStageToolSource = "Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.SharedCompactStaging.cs";
            const string AcceptedNativeSharedSHA = "ae2d4bcb2c092e84b40e6d830adddb3fa8521a79698878ef0a9a4570eef382d8";
            readonly Dictionary<string, JObject> _compactGroups = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _compactZonePointers = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _compactNativeZonePointers = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _compactViewInputs = new Dictionary<string, JObject>(StringComparer.Ordinal);
            readonly Dictionary<string, RoaWorldMapPreparedRenderCatalog.SharedMeshResource> _compactMeshSpecs = new Dictionary<string, RoaWorldMapPreparedRenderCatalog.SharedMeshResource>(StringComparer.Ordinal);
            readonly Dictionary<string, RoaWorldMapPreparedRenderCatalog.SharedMaterialResource> _compactMaterialSpecs = new Dictionary<string, RoaWorldMapPreparedRenderCatalog.SharedMaterialResource>(StringComparer.Ordinal);
            readonly Dictionary<string, string[]> _compactMarkerResources = new Dictionary<string, string[]>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _compactVariantPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, JObject> _compactOriginalPins = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            readonly JArray _compactMaterialVariants = new JArray();
            int _compactSourceCount, _compactPassCount;
            long _compactOriginalRaw;
            bool CompactStageEnabled => _stageInput?["sharedNative"] is JObject;
            static string CompactIdentity(Object asset) => asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id)
                ? guid + ":" + id.ToString(CultureInfo.InvariantCulture) : null;
            static JObject CompactRendererState(MeshRenderer renderer)
            {
                var outer = JObject.Parse(EditorJsonUtility.ToJson(renderer));
                Need(outer.Count == 1 && outer["MeshRenderer"] is JObject, "unknown shared renderer JSON envelope");
                var body = (JObject)outer["MeshRenderer"].DeepClone();
                foreach (string key in new[] { "m_GameObject", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_Materials", "m_ProbeAnchor" }) body.Remove(key);
                body["enabled"] = renderer.enabled; body["forceRenderingOff"] = renderer.forceRenderingOff; body["layer"] = renderer.gameObject.layer;
                body["activeSelf"] = renderer.gameObject.activeSelf; body["activeInHierarchy"] = renderer.gameObject.activeInHierarchy;
                body["staticFlags"] = (int)GameObjectUtility.GetStaticEditorFlags(renderer.gameObject); return body;
            }
            JObject CompactReadEvidence(JToken pointer)
            {
                var complete = (JObject)pointer.DeepClone();
                if (complete["bytes"] == null) complete["bytes"] = new FileInfo((string)complete["path"]).Length;
                return StageRead(complete); // Captured bytes are still checked against the immutable expected SHA.
            }
            void PrepareCompactStageInputs(Dictionary<string, JObject> sources)
            {
                if (!CompactStageEnabled) return;
                Remember(CompactStageToolSource);
                var input = (JObject)_stageInput["sharedNative"];
                Need((string)input["report"]["sha256"] == AcceptedNativeSharedSHA, "shared subset native authority changed");
                var report = StageRead(input["report"]); var manifest = StageRead(input["manifest"]);
                var admission = StageRead(input["admission"]); var summary = CompactReadEvidence(admission["summary"]);
                Need((string)report["schema"] == "roa.shared197PassCandidatePublication.v1"
                    && (string)report["status"] == "PASS_SHARED_PER_PASS_CANDIDATE_ASSETS_AND_CONTEXT_ONLY"
                    && (bool)report["cleanupVerified"] && (int)report["publishedGroups"] == 286 && (int)report["publishedPassRenderers"] == 4714
                    && (string)report["sourceManifestSHA256"] == (string)input["manifest"]["sha256"]
                    && (string)report["admissionSHA256"] == (string)input["admission"]["sha256"]
                    && (string)manifest["coverage"]["sha256"] == _stageCoverageSHA && (string)manifest["canonicalScene"]["sha256"] == _stageSceneSHA
                    && (string)summary["status"] == "COMPLETE_NATIVE_WHOLE_PASS197_ACCOUNTING_ONLY" && (bool)summary["cleanupComplete"]
                    && (string)summary["inputSHA256"] == (string)input["manifest"]["sha256"],
                    "shared native/source scene/coverage closure differs");
                // Preserve original controller FAIL and its explicit reconciliation; no forged PASS.
                var reconciliation = CompactReadEvidence(admission["controllerReconciliation"]);
                var graph = StageRead(admission["independentGraphReview"]);
                Need((bool)admission["originalControllerFailPreserved"] && (bool)admission["candidateOnly"]
                    && (string)report["reportBindingReconciliationSHA256"] == (string)admission["controllerReconciliation"]["sha256"]
                    && graph != null && reconciliation != null, "shared reconciliation/graph authority absent");
                foreach (JObject pin in (JArray)manifest["sourcePins"]) _compactOriginalPins.Add(Path.GetFullPath((string)pin["path"]), pin);
                foreach (JObject pointer in (JArray)report["zoneReports"]) _compactZonePointers.Add((string)pointer["zone"], pointer);
                foreach (JObject pointer in (JArray)summary["zoneReports"]) _compactNativeZonePointers.Add((string)pointer["zone"], pointer);
                foreach (JObject view in (JArray)report["uniqueViews"]) _compactViewInputs.Add((string)view["path"], view);
                var coverage = StageRead(input["coverageAudit"]);
                Need((string)input["coverageAudit"]["sha256"] == "50f3f85475629e0cb356451c472ed1566a47c486f1be66b2533177787e3a0870"
                    && (string)coverage["schema"] == "roa.actual9828Canonical2407SourceCoverageJoin.v1" && coverage["coveredSources"] is JArray,
                    "shared canonical source join absent");
                foreach (JObject covered in (JArray)coverage["coveredSources"])
                {
                    string key = (string)covered["key"]; var row = sources[key]; var placement = _stagePlacements[key];
                    Need((string)row["sourceGuid"] == (string)covered["sourceGuid"] && (string)row["sourceLocalId"] == (string)covered["sourceLocalId"]
                        && (string)row["sourcePath"] == (string)covered["sourcePath"] && (long)row["sourceRawBytes"] == (long)covered["originalRawBytes"]
                        && (string)placement["rendererId"] == (string)covered["rendererId"] && (string)placement["domain"]["id"] == (string)covered["zone"],
                        "covered shared group no longer identifies the original source");
                    _compactGroups.Add(key, covered);
                }
                Need(_compactGroups.Count == 286 && _compactViewInputs.Count == 49, "whole shared subset count differs");
            }
            void CompactPinOriginalMaterial(string path)
            {
                bool hasPin = _compactOriginalPins.TryGetValue(Path.GetFullPath(path), out var pin);
                bool hasMeta = _compactOriginalPins.TryGetValue(Path.GetFullPath(path + ".meta"), out var meta);
                Need(hasPin && hasMeta, "original shared material lacks native source pins");
                StagePinAsset(path, (string)pin["sha256"], (string)meta["sha256"]);
            }
            Material CompactInstancingVariant(Material original)
            {
                string sourcePath = AssetDatabase.GetAssetPath(original), identity = CompactIdentity(original);
                CompactPinOriginalMaterial(sourcePath);
                if (_compactVariantPaths.TryGetValue(identity, out string oldPath))
                {
                    var prior = AssetDatabase.LoadAssetAtPath<Material>(oldPath);
                    Need(prior != null && prior.enableInstancing && !EditorUtility.IsDirty(prior), "persistent instancing variant changed");
                    return StageMaterial(oldPath);
                }
                string directory = AssetsRoot + "/Shared/instancing_" + Hash(identity).Substring(0, 16); Folder(directory);
                string path = directory + "/" + original.name + ".mat";
                Need(!File.Exists(path) && !File.Exists(path + ".meta"), "instancing variant path already exists");
                // Proven saved version-subasset copy, never new Material(source)/CreateAsset.
                var variant = CopyVersionedMaterial(original, sourcePath, path);
                string before = EditorJsonUtility.ToJson(variant), sourceRaw = EditorJsonUtility.ToJson(original);
                JArray versions = MaterialVersions(path);
                var oracle = Object.Instantiate(variant);
                string expected;
                try { oracle.name = variant.name; oracle.enableInstancing = true; expected = EditorJsonUtility.ToJson(oracle); }
                finally { Object.DestroyImmediate(oracle); }
                // The owned variant changes exactly ONE serialized boolean. Preserve
                // lexemes of every authored scalar/keyword/property/texture reference.
                var toggle = new Regex("\\\"m_EnableInstancingVariants\\\":(?:false|true)", RegexOptions.CultureInvariant);
                Need(toggle.Matches(before).Count == 1 && toggle.Matches(expected).Count == 1
                    && toggle.Replace(expected, toggle.Match(before).Value, 1) == before,
                    "instancing toggle oracle changed another material field");
                variant.enableInstancing = true; EditorUtility.SetDirty(variant); AssetDatabase.SaveAssetIfDirty(variant);
                variant = AssetDatabase.LoadAssetAtPath<Material>(path);
                Need(variant != null && variant.enableInstancing && !EditorUtility.IsDirty(variant) && EditorJsonUtility.ToJson(variant) == expected
                    && JToken.DeepEquals(MaterialVersions(path), versions) && !EditorUtility.IsDirty(original) && EditorJsonUtility.ToJson(original) == sourceRaw,
                    "saved instancing variant/source/version changed");
                RememberAsset(path); _compactVariantPaths.Add(identity, path);
                _compactMaterialVariants.Add(new JObject { ["source"] = sourcePath, ["variant"] = path, ["sourceIdentity"] = identity,
                    ["sourceRawSHA256"] = Hash(sourceRaw), ["variantRawSHA256"] = Hash(expected), ["onlyEnableInstancingChanged"] = true,
                    ["nativeDrawShaderOrPixelsAccepted"] = false });
                _compactMaterialSpecs.Add(path, new RoaWorldMapPreparedRenderCatalog.SharedMaterialResource { Key = "mi_" + Hash(identity), AssetName = path.ToLowerInvariant(),
                    ShaderName = variant.shader.name, RenderQueue = variant.renderQueue, ShaderPassCount = variant.passCount, NativeVariantAcceptanceSHA256 = null });
                return StageMaterial(path);
            }
            void VerifyCompactSourceFrame(Transform native, Transform root, JObject placement)
            {
                var frames = ((JArray)placement["nativeFrameInput"]).OfType<JObject>().ToArray();
                Need(frames.Length > 0 && frames.Length <= 64, "shared saved frame chain is absent/unbounded");
                var current = native;
                for (int i = frames.Length - 1; i >= 0; i--)
                {
                    var frame = frames[i];
                    Need(current != null && current.name == (string)frame["name"], "shared source native ancestor differs");
                    float ReadLexeme(JToken token) => float.Parse((string)token, NumberStyles.Float, CultureInfo.InvariantCulture);
                    int[] Expected(string field) => ((JArray)frame[field]).Select(value => BitConverter.SingleToInt32Bits(ReadLexeme(value))).ToArray();
                    int[] position = new[] { current.localPosition.x, current.localPosition.y, current.localPosition.z }.Select(BitConverter.SingleToInt32Bits).ToArray();
                    int[] rotation = new[] { current.localRotation.x, current.localRotation.y, current.localRotation.z, current.localRotation.w }.Select(BitConverter.SingleToInt32Bits).ToArray();
                    int[] scale = new[] { current.localScale.x, current.localScale.y, current.localScale.z }.Select(BitConverter.SingleToInt32Bits).ToArray();
                    Need(position.SequenceEqual(Expected("positionLexemes")) && rotation.SequenceEqual(Expected("rotationLexemes"))
                        && scale.SequenceEqual(Expected("scaleLexemes")), "shared source native saved local TRS differs");
                    if (i == 0) Need(current == root && current.parent == null, "shared source canonical root/ancestry differs");
                    current = current.parent;
                }
            }
            RoaWorldMapPreparedRenderCatalog.SharedMeshResource CompactMesh(Mesh mesh, JObject proof)
            {
                string path = (string)proof["path"];
                if (_compactMeshSpecs.TryGetValue(path, out var prior)) return prior;
                StagePinAsset(path, (string)proof["sha256"], (string)proof["metaSHA256"]);
                Need(mesh != null && AssetDatabase.GetAssetPath(mesh) == path && !EditorUtility.IsDirty(mesh) && mesh.isReadable
                    && mesh.subMeshCount == 1 && mesh.GetTopology(0) == MeshTopology.Triangles && RawBytes(mesh) == (long)proof["rawBytes"]
                    && AssetDatabase.AssetPathToGUID(path) == (string)proof["guid"] && AssetDatabase.GetAssetDependencyHash(path).ToString() == (string)proof["importHash"],
                    "saved shared native view changed");
                var descriptor = mesh.GetSubMesh(0); var expected = (JObject)proof["viewDescriptor"];
                Need(descriptor.indexStart == 0 && descriptor.indexStart == (int)expected["indexStart"] && descriptor.indexCount == (int)expected["indexCount"]
                    && descriptor.baseVertex == (int)expected["baseVertex"] && descriptor.firstVertex == (int)expected["firstVertex"]
                    && descriptor.vertexCount == (int)expected["vertexCount"] && JToken.DeepEquals(JArray.FromObject(StageBits(descriptor.bounds)), expected["boundsBits"]),
                    "shared selected-index descriptor changed");
                var resource = new RoaWorldMapPreparedRenderCatalog.SharedMeshResource { Key = Path.GetFileNameWithoutExtension(path), AssetName = path.ToLowerInvariant(),
                    RawGeometryBytes = RawBytes(mesh), VertexCount = mesh.vertexCount, IndexElementBytes = mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4,
                    IndexStart = descriptor.indexStart, IndexCount = descriptor.indexCount, BaseVertex = descriptor.baseVertex, FirstVertex = descriptor.firstVertex,
                    SubMeshVertexCount = descriptor.vertexCount, VertexStrides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray(),
                    BoundsBits = StageBits(mesh.bounds), SubMeshBoundsBits = StageBits(descriptor.bounds), CpuReadable = mesh.isReadable };
                _compactMeshSpecs.Add(path, resource); AddSharedPlan(path, "shared-mesh", checked(2 * resource.RawGeometryBytes + 65536)); return resource;
            }
            IEnumerator StageOneCompactSource(JObject row, JObject placement)
            {
                string key = (string)row["key"]; var covered = _compactGroups[key]; string zoneId = (string)covered["zone"];
                var zone = StageRead(_compactZonePointers[zoneId]); var native = StageRead(_compactNativeZonePointers[zoneId]);
                Need((string)zone["inputZoneReceiptSHA256"] == (string)_compactNativeZonePointers[zoneId]["sha256"], "shared zone/input-native receipt linkage differs");
                var group = ((JArray)native["groups"]).OfType<JObject>().Single(g => (string)g["rendererId"] == (string)covered["rendererId"]);
                Need((bool)group["rawWholePassContributorClosure"] && (string)group["savedMeshKey"] == (string)row["sourceGuid"] + ":" + (string)row["sourceLocalId"], "shared native original group is not closed");
                StagePinAsset((string)row["sourcePath"], (string)row["sourceSHA256"], (string)row["sourceMetaSHA256"]);
                var original = OpenStageSource(row, placement, out Transform mapRoot); var mesh = original.GetComponent<MeshFilter>().sharedMesh;
                string fingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                Need(fingerprint == (string)group["savedGeometrySHA256"] && RawBytes(mesh) == (long)group["savedRawBytes"]
                    && original.sharedMaterials.Length == 1 && original.shadowCastingMode == ShadowCastingMode.Off,
                    "current original shared group geometry/material/shadows differ");
                var context = StageSourceContext(original, mapRoot, row, placement, fingerprint);
                var originalMaterial = StageMaterial(AssetDatabase.GetAssetPath(original.sharedMaterial));
                var variant = CompactInstancingVariant(originalMaterial);
                PrepareMaterialBaselines(); VerifyMaterialBaselines();
                StagePinAsset((string)zone["prefabPath"], (string)zone["prefabSHA256"], (string)zone["prefabMetaSHA256"]);
                var passes = ((JArray)zone["passBindings"]).OfType<JObject>().Where(p => (string)p["savedGroupRendererId"] == (string)covered["rendererId"]).ToArray();
                Need(passes.Length == (int)covered["publishedPasses"], "shared source has incomplete native pass coverage");
                var records = new List<RoaWorldMapPreparedRenderCatalog.SharedDrawRecord>(); var resourcePaths = new HashSet<string>(StringComparer.Ordinal);
                GameObject loaded = null;
                try
                {
                    loaded = PrefabUtility.LoadPrefabContents((string)zone["prefabPath"]);
                    var renderers = loaded.GetComponentsInChildren<MeshRenderer>(true);
                    foreach (var pass in passes)
                    {
                        var renderer = renderers.Single(r => r.name == (string)pass["name"]); var transform = renderer.transform;
                        Need(CompactIdentity(originalMaterial) == (string)pass["materialKey"] && CompactIdentity(renderer.sharedMaterial) == (string)pass["materialKey"]
                            && JToken.DeepEquals(CompactRendererState(original), pass["rendererState"])
                            && JToken.DeepEquals(CompactRendererState(renderer), pass["rendererState"])
                            && StageBits(transform.parent.localToWorldMatrix).SequenceEqual(context.WorldMatrixBits)
                            && JToken.DeepEquals(JArray.FromObject(StageBits(original.bounds)), pass["worldBoundsBits"])
                            && JToken.DeepEquals(JArray.FromObject(StageBits(transform.parent.worldToLocalMatrix * renderer.localToWorldMatrix)), pass["nativeCombineFrameBits"])
                            && JToken.DeepEquals(JArray.FromObject(new[] { transform.localPosition.x, transform.localPosition.y, transform.localPosition.z }.Select(BitConverter.SingleToInt32Bits)), pass["flattenedLocalPositionBits"]),
                            "saved shared original/material/frame/bounds context differs");
                        var view = renderer.GetComponent<MeshFilter>().sharedMesh; string viewPath = (string)pass["viewPath"];
                        var viewSpec = CompactMesh(view, _compactViewInputs[viewPath]); string materialPath = AssetDatabase.GetAssetPath(variant);
                        resourcePaths.Add(viewPath); resourcePaths.Add(materialPath);
                        records.Add(new RoaWorldMapPreparedRenderCatalog.SharedDrawRecord { SourceKey = key, MeshKey = viewSpec.Key,
                            MaterialKey = _compactMaterialSpecs[materialPath].Key, ContributorOrdinal = (int)pass["ordinal"], SourceSubmesh = (int)pass["sourceSubmesh"],
                            OriginalSubmeshSlot = 0, WorldMatrixBits = StageBits(renderer.localToWorldMatrix), AnchorWorldPositionBits = ((JArray)pass["anchorWorldPositionBits"]).Values<int>().ToArray() });
                    }
                }
                finally { if (loaded != null) PrefabUtility.UnloadPrefabContents(loaded); }
                string markerKey = "x_" + key, path = AssetsRoot + "/Chunks/" + markerKey + ".prefab";
                _stageReleasePaths.Add(path); var marker = new GameObject("SharedExact_" + key); _transient.Add(marker);
                try { UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(marker, _working); Need(PrefabUtility.SaveAsPrefabAsset(marker, path, out bool saved) != null && saved, "shared marker save failed"); }
                finally { Object.DestroyImmediate(marker); _transient.Remove(marker); }
                var loadedMarker = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Need(loadedMarker != null && loadedMarker.transform.childCount == 0 && loadedMarker.GetComponents<Component>().Length == 1, "shared marker gained embedded render objects");
                string groupProof = Hash(group.ToString(Newtonsoft.Json.Formatting.None) + "\n" + new JArray(passes).ToString(Newtonsoft.Json.Formatting.None));
                var specification = new RoaWorldMapPreparedRenderCatalog.Chunk { Key = markerKey, Role = RoaWorldMapPreparedRenderCatalog.SharedExactRole,
                    ZoneId = context.DomainKind == "sector" ? context.DomainId : null, ExteriorDomainId = context.DomainKind == "exterior" ? context.DomainId : null,
                    AssetName = path.ToLowerInvariant(), SourceMeshName = mesh.name, SourcePath = (string)row["sourcePath"], SourceGuid = context.Guid, SourceLocalId = context.LocalId,
                    GeometryFingerprint = fingerprint, SharedNativeGroupProofSHA256 = groupProof, SharedDrawRecords = records.ToArray(), RawGeometryBytes = 0,
                    MapBounds = TightMapBounds(PositionBounds(mesh), RelativeMapFrame(original.transform, mapRoot)), SubMesh = -1, FirstTriangle = 0, TriangleCount = context.SubMeshTriangleCounts.Sum() };
                _chunks.Add(new SavedChunk { MeshPath = path, PrefabPath = path, MaterialPath = AssetDatabase.GetAssetPath(variant), MaterialPaths = new[] { AssetDatabase.GetAssetPath(variant) }, Specification = specification });
                _compactMarkerResources.Add(markerKey, resourcePaths.OrderBy(p => p, StringComparer.Ordinal).ToArray());
                context.Disposition = "shared-exact"; context.SharedNativeGroupProofSHA256 = groupProof; context.SharedMarkerKeys = new[] { markerKey };
                context.NearKeys = Array.Empty<string>(); context.FarLeaves = Array.Empty<RoaWorldMapPreparedFarNear.Leaf>(); context.OriginalTextureStateRetained = true;
                context.MaximumMapDeviation = 0; context.MaximumMapTexelSpan = 0;
                _stageContexts.Add(context); _compactSourceCount++; _compactPassCount += records.Count; _compactOriginalRaw = checked(_compactOriginalRaw + context.OriginalRawBytes);
                _stageRows.Add(new JObject { ["key"] = key, ["disposition"] = "shared-exact", ["nativeSharedReportSHA256"] = AcceptedNativeSharedSHA,
                    ["nativeGroupProofSHA256"] = groupProof, ["instances"] = records.Count, ["emptyMarkerPath"] = path,
                    ["originalRawBytes"] = context.OriginalRawBytes, ["wholeSourceNativeTriangleCountsVerifiedAfterBundlePartition"] = false,
                    ["compactDrawShaderPixelsOrTargetAccepted"] = false, ["colliderPickingOrOtherAliasesRemoved"] = false });
                NativeStageMesh(mesh, row); Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh) == fingerprint, "original shared source changed");
                VerifyMaterialBaselines(); CleanupStageProjection(); yield return null;
            }
            void PruneUnusedCompactOriginalMaterialBundles()
            {
                if (!CompactStageEnabled) return;
                var used = new HashSet<string>(_chunks.SelectMany(c => c.MaterialPaths ?? new[] { c.MaterialPath }), StringComparer.Ordinal);
                foreach (string path in _sharedPlans.Values.Where(p => p.Kind == "material" && !used.Contains(p.Path)).Select(p => p.Path).ToArray()) _sharedPlans.Remove(path);
            }
            string[] CompactLogicalDependencies(SavedChunk chunk, IReadOnlyDictionary<string, string[]> graph)
            {
                var result = new List<string>(); var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string path in _compactMarkerResources[chunk.Specification.Key])
                {
                    string file = _sharedPlans[path].Key + ".bundle";
                    foreach (string dependency in DependencyFirst(file, graph).Concat(new[] { file })) if (seen.Add(dependency)) result.Add(dependency);
                }
                return result.ToArray();
            }
            void FinalizeCompactCatalog()
            {
                if (!CompactStageEnabled) return;
                foreach (var bundle in _document.Shared)
                {
                    var plan = _sharedPlans.Values.Single(p => p.Key == bundle.Key);
                    if (_compactMeshSpecs.TryGetValue(plan.Path, out var mesh)) bundle.MeshResources = new[] { mesh };
                    if (_compactMaterialSpecs.TryGetValue(plan.Path, out var material)) bundle.MaterialResources = new[] { material };
                }
                foreach (var saved in _chunks.Where(c => RoaWorldMapPreparedRenderCatalog.IsSharedExact(c.Specification)))
                {
                    foreach (var record in saved.Specification.SharedDrawRecords)
                    {
                        string meshPath = _compactMeshSpecs.Single(p => p.Value.Key == record.MeshKey).Key;
                        string materialPath = _compactMaterialSpecs.Single(p => p.Value.Key == record.MaterialKey).Key;
                        record.MeshSharedKey = _sharedPlans[meshPath].Key; record.MaterialSharedKey = _sharedPlans[materialPath].Key;
                    }
                    string key = saved.Specification.SharedDrawRecords[0].SourceKey; var context = _stageContexts.Single(c => c.Key == key);
                    RoaWorldMapPreparedFarNear.ValidateCompleteSharedSource(key, context.SubMeshTriangleCounts, saved.Specification, _document.Shared);
                    ((JObject)_stageRows.Single(row => (string)row["key"] == key))["wholeSourceNativeTriangleCountsVerifiedAfterBundlePartition"] = true;
                }
            }
        }
    }
}
#endif
