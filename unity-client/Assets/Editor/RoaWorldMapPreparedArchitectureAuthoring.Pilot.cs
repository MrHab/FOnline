#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        public const long PilotFarRawCap = 16L * 1024 * 1024;
        public static void BeginTwoHeavyExactNearFoundation() => Begin(false, null, null, true, 0, null, true);
        // This is a CAMERA-SPACE depth contract in canonical map units, not distance
        // from the orbit target. Production may show this far only after its actual
        // patch-depth/admission/critic contract has been independently accepted.
        // Error pixels means the maximum absolute x/y displacement (L-infinity),
        // not radial2D length; the latter is bounded by sqrt(2)*errorPixels.
        public static void BeginTwoHeavyGeometryPilot(float minimumFarCameraDepthMapUnits,
            int maximumViewportHeightPixels, float maximumViewportAspect, float maximumProjectedErrorPixels)
        {
            Need(minimumFarCameraDepthMapUnits > 0 && maximumViewportHeightPixels >= 1 && maximumViewportHeightPixels <= 16384
                && maximumViewportAspect >= 1 && maximumViewportAspect <= 8 && maximumProjectedErrorPixels > 0
                && !float.IsInfinity(minimumFarCameraDepthMapUnits) && !float.IsInfinity(maximumViewportAspect)
                && !float.IsInfinity(maximumProjectedErrorPixels), "explicit finite pilot projection contract required");
            // RoaWorldMap3D owns the fixed40 degree perspective field of view.
            double tangent = Math.Tan(20d * Math.PI / 180d), focal = maximumViewportHeightPixels / (2d * tangent);
            double factor = focal * (1d + tangent * Math.Max(1d, maximumViewportAspect));
            double requested = maximumProjectedErrorPixels * minimumFarCameraDepthMapUnits / (factor + maximumProjectedErrorPixels);
            float epsilon = (float)requested;
            if (epsilon > requested) epsilon = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(epsilon) - 1);
            Need(epsilon > 0 && epsilon < minimumFarCameraDepthMapUnits, "pilot displacement is not representable");
            Begin(false, null, null, true, epsilon, new[] { minimumFarCameraDepthMapUnits,
                (float)maximumViewportHeightPixels, maximumViewportAspect, maximumProjectedErrorPixels, 40f });
        }
        sealed class PilotFar
        {
            public PreparedOwnerSource Owner;
            public MeshRenderer Renderer;
            public Material Material;
            public Mesh SourcePart;
            public Matrix4x4 Frame;
            public RoaWorldMapFarArchitectureBaker.Options Options;
            public RoaWorldMapFarArchitectureBaker.Result Result;
            public SavedChunk Near, Container;
            public string MeshPath, ChildName;
            public long RawBytes;
        }
        static MeshRenderer[] CollectPilotRenderers(RoaWorldMapSectorAppearance owner)
        {
            Need(owner.MobileDetail != null && owner.DesktopDetail != owner.MobileDetail, "missing distinct authored mobile variant");
            var mobile = owner.MobileDetail.GetComponentsInChildren<MeshRenderer>(true);
            var selected = CollectArchitectureRenderers(owner).Concat(mobile).Distinct()
                .OrderBy(renderer => renderer.name, StringComparer.Ordinal).ToArray();
            Need(selected.Length > mobile.Length && mobile.Length > 0, "empty pilot base/architecture source set");
            Need(mobile.Length == 2 && selected.Length == (owner.name == "z_15_10_LocalAppearance" ? 10
                : owner.name == "z_10_07_LocalAppearance" ? 23 : -1), "selected pilot source count changed; explicit scope review required");
            foreach (var renderer in selected)
            {
                Need(renderer.enabled && renderer.gameObject.activeSelf, "pilot renderer is not an authored enabled leaf: " + renderer.name);
                var components = renderer.GetComponents<Component>();
                Need(components.Length == 3 && components.All(value => value is Transform || value is MeshFilter || value is MeshRenderer),
                    "pilot render leaf has additional authored behavior/provenance: " + renderer.name);
                for (var at = renderer.transform.parent; at != owner.transform; at = at.parent)
                    Need(at != null && at.GetComponents<Component>().All(value => value is Transform), "pilot ancestor has non-transform behavior");
            }
            return selected;
        }
        static void ActivatePilotMobileRole(Transform source, Transform clone, PreparedOwnerSource owner, Transform mapRoot)
        {
            // Preserve the exact saved-chain witness first, then select ONLY its
            // existing mobile role just as owner.SetMobile(true) does at runtime.
            for (var a = source; a != mapRoot; a = a.parent, clone = clone.parent)
                if (a == owner.MobileDetail.transform) clone.gameObject.SetActive(true);
        }
        static void VerifyPilotRendererContext(MeshRenderer source, MeshRenderer candidate, Transform root, Transform mapRoot)
        {
            Need(mapRoot.parent == null && root.parent == null, "pilot context roots must be independent scene roots");
            root.localPosition = mapRoot.localPosition; root.localRotation = mapRoot.localRotation; root.localScale = mapRoot.localScale;
            try
            {
                SameMatrix(source.localToWorldMatrix, candidate.localToWorldMatrix);
                Bounds a = source.bounds, b = candidate.bounds;
                Need(Same(a.center, b.center) && Same(a.extents, b.extents)
                    && source.lightProbeUsage == candidate.lightProbeUsage && source.reflectionProbeUsage == candidate.reflectionProbeUsage
                    && source.probeAnchor == candidate.probeAnchor && source.lightProbeProxyVolumeOverride == candidate.lightProbeProxyVolumeOverride
                    && source.renderingLayerMask == candidate.renderingLayerMask && source.forceRenderingOff == candidate.forceRenderingOff,
                    "pilot native renderer bounds/probe/render-layer context differs: " + source.name);
            }
            finally { root.localPosition = Vector3.zero; root.localRotation = Quaternion.identity; root.localScale = Vector3.one; }
        }
        sealed partial class Job
        {
            readonly float _pilotDeviation;
            readonly float[] _pilotProjection;
            readonly bool _pilotNearOnly;
            readonly List<PilotFar> _pilotPairs = new List<PilotFar>();
            readonly JArray _pilotFreshImports = new JArray();
            readonly List<string> _pilotContainerKeys = new List<string>();
            long _pilotFarRaw, _pilotFarReservation, _pilotSharedReservation;
            bool _pilotPairPublished, _pilotFarRawFits, _pilotResidentFits;
            bool _pilotNearProofComplete;
            bool _pilotPreBundleBudgetBlocked;
            string _pilotNearFoundationSHA256;
            public bool PilotBudgetBlocked => _pilot && (_pilotPreBundleBudgetBlocked || _pilotPairPublished && (!_pilotFarRawFits || !_pilotResidentFits));
            public bool ExactNearOnlySucceeded => _pilot && _pilotNearOnly && _pilotNearProofComplete && _cleanupComplete;
            MeshRenderer[] SelectedRenderers(PreparedOwnerSource owner) => owner.ProjectedRenderers ?? (_pilot ? CollectPilotRenderers(owner.Legacy) : CollectArchitectureRenderers(owner.Legacy));
            PilotFar CapturePilotPair(PreparedOwnerSource owner, MeshRenderer renderer,
                RoaWorldMapExactRenderChunkBaker.Chunk part, Matrix4x4 frame, Material material)
            {
                Need(_pilot && part.Mesh != null && part.RawBytes <= RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes, "invalid exact pilot partition");
                var options = new RoaWorldMapFarArchitectureBaker.Options { MaximumMapDeviation = _pilotDeviation,
                    MinimumFacingCosine = .995f, MaximumRepairPasses = 12,
                    MaximumOutputRawBytes = RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes,
                    VisualTrialNormalUv0Deviation = true, VisualTrialMergeNearbyComponents = true };
                var pair = new PilotFar { Owner = owner, Renderer = renderer, Material = material, SourcePart = part.Mesh,
                    Frame = frame, Options = options };
                _pilotPairs.Add(pair); return pair;
            }
            void WritePilotNearFoundation()
            {
                Need(_pilotPairs.Count == _chunks.Count && _sourceRows.Count == 33
                    && _sourceRows.Sum(row => row.Value<long>("rawBytes")) == 218788420L, "pilot near source closure changed");
                CheckSources();
                var rows = new JArray(_chunks.Select(chunk => new JObject { ["key"] = chunk.Specification.Key,
                    ["meshPath"] = chunk.MeshPath, ["meshSHA256"] = FileHash(chunk.MeshPath),
                    ["meshMetaSHA256"] = FileHash(chunk.MeshPath + ".meta"), ["meshImportHash"] = AssetDatabase.GetAssetDependencyHash(chunk.MeshPath).ToString(),
                    ["prefabPath"] = chunk.PrefabPath, ["prefabSHA256"] = FileHash(chunk.PrefabPath),
                    ["prefabMetaSHA256"] = FileHash(chunk.PrefabPath + ".meta"), ["prefabImportHash"] = AssetDatabase.GetAssetDependencyHash(chunk.PrefabPath).ToString(),
                    ["materialPath"] = chunk.MaterialPath, ["specificationWithoutTargetBundle"] = JObject.Parse(JsonUtility.ToJson(chunk.Specification)) }));
                var recipe = new JObject { ["schema"] = "roa.twoHeavyExactNearFoundation.v1", ["status"] = "EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG",
                    ["publicationId"] = _id, ["producerFingerprint"] = _producer, ["sourceSceneSHA256"] = _document.SourceSceneSHA256,
                    ["heightPublicationSHA256"] = _document.HeightPublicationSHA256, ["target"] = _target.ToString(),
                    ["allExpandedRecordsAndFreshGuidDiskImportsVerified"] = true, ["nativeRelativeTrsBoundsAndProbeContextVerified"] = true,
                    ["sourceRows"] = _sourceRows.DeepClone(), ["near"] = rows,
                    ["sharedMaterialDerivatives"] = new JArray(_materialPaths.Select(path => new JObject { ["path"] = path,
                        ["sha256"] = FileHash(path), ["metaSHA256"] = FileHash(path + ".meta"), ["importHash"] = AssetDatabase.GetAssetDependencyHash(path).ToString() })),
                    ["sourceInputs"] = new JArray(_sources.Select(pair => new JObject { ["path"] = pair.Key, ["sha256"] = pair.Value })),
                    ["productionStripAllowed"] = false, ["requiresExplicitFrozenRecipeResumeValidation"] = true };
                string path = AssetsRoot + "/near-foundation.json"; Need(!File.Exists(path), "refusing to overwrite exact-near foundation");
                File.WriteAllText(path, recipe.ToString() + "\n"); AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                _pilotNearFoundationSHA256 = FileHash(path); _pilotNearProofComplete = true;
            }
            void DerivePilotFar(PilotFar pair)
            {
                _phase = "deriving-paired-far-" + pair.Owner.name + ":" + pair.Renderer.name + ":" + pair.Near.Specification.FirstTriangle; Progress(true);
                var result = RoaWorldMapFarArchitectureBaker.Bake(pair.SourcePart, pair.Frame, pair.Options);
                _transient.Add(result.Mesh);
                Need(result.Certificate.ExactProtectedBoundaries && result.Certificate.CompleteSurfaceCertificate
                    && result.Certificate.BidirectionalContinuousDistanceCertified && !result.Certificate.ExactNonPositionRecords
                    && !result.Certificate.VisualAttributesAccepted, "pilot far certificate exceeded its explicit trial scope");
                string path = AssetsRoot + "/Far/far_" + pair.Near.Specification.Key + ".asset";
                result.Mesh.name = "PairedFar_" + pair.Near.Specification.Key;
                result.Mesh.UploadMeshData(true); Need(!result.Mesh.isReadable, "pilot far retained CPU readability");
                AssetDatabase.CreateAsset(result.Mesh, path); AssetDatabase.SaveAssetIfDirty(result.Mesh); _transient.Remove(result.Mesh);
                pair.Result = result; pair.MeshPath = path; pair.RawBytes = result.Certificate.OutputRawBytes;
                _pilotFarRaw = checked(_pilotFarRaw + pair.RawBytes);
            }
            void AttachPilotNear(PilotFar pair, SavedChunk near)
            { Need(pair != null && pair.Near == null && !near.IsFar, "pilot near/far identity duplicated"); pair.Near = near; }
            bool PilotSharedFloorBlocked()
            {
                // All33 source renderers need their original materials in the far.
                // This is a lower bound, before bundle bytes, far geometry and leaf
                // ownership. Do not spend a far bake on a known impossible cache.
                _pilotSharedReservation = _sharedPlans.Values.Sum(plan => plan.Native);
                _pilotPreBundleBudgetBlocked = _pilotSharedReservation > RoaWorldMapPreparedRenderCache.DefaultBudgetBytes;
                if (_pilotPreBundleBudgetBlocked) _pilotFarReservation = _pilotSharedReservation;
                return _pilotPreBundleBudgetBlocked;
            }
            IEnumerator DeriveAndVerifyPilotFar()
            {
                foreach (var pair in _pilotPairs)
                {
                    Need(pair.Near != null && pair.Near.Part.Mesh == pair.SourcePart, "far was not derived from its exact near partition");
                    DerivePilotFar(pair);
                    string temporary = AssetsRoot + "/Validation/f_" + pair.Near.Specification.Key + ".asset";
                    File.Copy(pair.MeshPath, temporary, false); AssetDatabase.ImportAsset(temporary, ImportAssetOptions.ForceSynchronousImport);
                    try
                    {
                        Mesh fresh = AssetDatabase.LoadAssetAtPath<Mesh>(temporary);
                        Need(fresh != null && !fresh.isReadable && fresh != pair.Result.Mesh && FileHash(temporary) == FileHash(pair.MeshPath), "far fresh-GUID import failed");
                        var candidate = new RoaWorldMapFarArchitectureBaker.Result { Mesh = fresh,
                            SourceVertexForOutput = pair.Result.SourceVertexForOutput, RepresentativeForSource = pair.Result.RepresentativeForSource };
                        var certificate = RoaWorldMapFarArchitectureBaker.Verify(pair.SourcePart, pair.Frame, pair.Options, candidate);
                        Need(certificate.OutputRawBytes == pair.RawBytes && certificate.ExactProtectedBoundaries, "fresh far certificate differs");
                        _pilotFreshImports.Add(new JObject { ["nearKey"] = pair.Near.Specification.Key, ["freshGuidExactRecordsAndMappedCoverage"] = true });
                    }
                    finally { AssetDatabase.DeleteAsset(temporary); }
                    yield return null;
                }
            }
            IEnumerator GroupPilotFar(Transform mapRoot)
            {
                foreach (var zone in _pilotPairs.GroupBy(pair => pair.Near.Specification.ZoneId).OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    var batch = new List<PilotFar>(); long bytes = 0;
                    foreach (var pair in zone)
                    {
                        if (batch.Count > 0 && (bytes + pair.RawBytes > RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes
                            || batch.Count >= RoaWorldMapPreparedRenderCatalog.MaximumFarLeaves))
                        { SavePilotContainer(batch, bytes, mapRoot); batch.Clear(); bytes = 0; yield return null; }
                        batch.Add(pair); bytes = checked(bytes + pair.RawBytes);
                    }
                    if (batch.Count > 0) { SavePilotContainer(batch, bytes, mapRoot); yield return null; }
                }
            }
            void SavePilotContainer(List<PilotFar> batch, long raw, Transform mapRoot)
            {
                string key = "f_" + _pilotContainerKeys.Count.ToString("D6"), path = AssetsRoot + "/Chunks/" + key + ".prefab";
                var root = new GameObject("PreparedFarContainer_" + key); _transient.Add(root); SceneManager.MoveGameObjectToScene(root, _working);
                var leaves = new List<RoaWorldMapPreparedRenderCatalog.FarLeaf>();
                foreach (var pair in batch)
                {
                    pair.ChildName = "p_" + pair.Near.Specification.Key;
                    var child = new GameObject(pair.ChildName); child.transform.SetParent(root.transform, false);
                    var target = CloneChain(pair.Renderer.transform, mapRoot, child.transform);
                    ActivatePilotMobileRole(pair.Renderer.transform, target, pair.Owner, mapRoot);
                    target.gameObject.AddComponent<MeshFilter>().sharedMesh = pair.Result.Mesh;
                    var renderer = target.gameObject.AddComponent<MeshRenderer>(); EditorUtility.CopySerialized(pair.Renderer, renderer);
                    renderer.sharedMaterials = new[] { pair.Material };
                    VerifyPilotRendererContext(pair.Renderer, renderer, root.transform, mapRoot);
                    leaves.Add(new RoaWorldMapPreparedRenderCatalog.FarLeaf { NearKey = pair.Near.Specification.Key,
                        ChildName = pair.ChildName, RawGeometryBytes = pair.RawBytes });
                }
                Need(PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved) != null && saved, "could not save grouped far container");
                Object.DestroyImmediate(root); _transient.Remove(root);
                var closure = AssetDatabase.GetDependencies(path, true);
                Need(!closure.Any(value => value.StartsWith("Assets/Art/Kromka/WorldSectorSurfaces/", StringComparison.Ordinal)
                    || value == "Assets/Art/Kromka/RoadCleanup/z_10_07-mobile-roads.asset"), "far container retained original geometry dependency");
                Bounds bounds = batch[0].Near.Specification.Bounds;
                foreach (var pair in batch.Skip(1)) bounds.Encapsulate(pair.Near.Specification.Bounds);
                bounds.Expand(.00004f);
                var specification = new RoaWorldMapPreparedRenderCatalog.Chunk { Role = "FarContainer", Key = key,
                    ZoneId = batch[0].Near.Specification.ZoneId, AssetName = path.ToLowerInvariant(), SharedKeys = Array.Empty<string>(),
                    RawGeometryBytes = raw, FarLeaves = leaves.ToArray(),
                    MapBounds = new[] { bounds.center.x, bounds.center.y, bounds.center.z, bounds.extents.x, bounds.extents.y, bounds.extents.z } };
                var savedChunk = new SavedChunk { PrefabPath = path, IsFar = true, Specification = specification,
                    MaterialPath = AssetDatabase.GetAssetPath(batch[0].Material),
                    MaterialPaths = batch.Select(pair => AssetDatabase.GetAssetPath(pair.Material)).Distinct(StringComparer.Ordinal).ToArray() };
                foreach (var pair in batch) pair.Container = savedChunk;
                _chunks.Add(savedChunk); _pilotContainerKeys.Add(key);
            }
            JObject PilotReport()
            {
                return new JObject { ["status"] = ExactNearOnlySucceeded ? "PASS_EXACT_NEAR_FOUNDATION_ONLY"
                        : PilotBudgetBlocked ? "FAR_BUDGET_BLOCKED" : _pilotPairPublished ? "PAIRED_OFFLINE_CANDIDATE_ONLY" : "INCOMPLETE",
                    ["exactNearSourceProofComplete"] = _pilotNearProofComplete, ["nearFoundationRecipe"] = AssetsRoot + "/near-foundation.json",
                    ["nearFoundationVerified"] = _pilotNearProofComplete && _cleanupComplete, ["nearOnlyRequested"] = _pilotNearOnly,
                    ["nearFoundationSHA256"] = _pilotNearFoundationSHA256,
                    ["pairSidecar"] = AssetsRoot + "/pairs.json", ["nearPartitions"] = _pilotPairs.Count, ["farContainers"] = _pilotContainerKeys.Count,
                    ["farRawBytes"] = _pilotFarRaw, ["farRawCapBytes"] = PilotFarRawCap, ["farRawFits"] = _pilotFarRawFits,
                    ["residentFarReservationBytes"] = _pilotFarReservation, ["residentFarSharedReservationBytes"] = _pilotSharedReservation,
                    ["earlySharedFloorBlocked"] = _pilotPreBundleBudgetBlocked, ["farDerivationExecuted"] = _pilotPairs.Any(pair => pair.Result != null),
                    ["targetBundleBuildExecuted"] = _losslessBuildInvoked,
                    ["farResidentFits96MiB"] = _pilotResidentFits, ["freshImports"] = _pilotFreshImports,
                    ["sourceMeshCount"] = _sourceRows.Count, ["sourceRawBytes"] = _sourceRows.Sum(row => row.Value<long>("rawBytes")),
                    ["sourceMeshesOutsideTwoHeavyContainersIncluded"] = true, ["sourceMobileVariantActiveBitsPreserved"] = true,
                    ["clonedMobileVariantExplicitlySelected"] = true, ["defaultFarCertificateUnchanged"] = true,
                    ["visualAttributesAccepted"] = false, ["cameraDepthContractAccepted"] = false, ["productionStripAllowed"] = false,
                    ["pixelErrorMetric"] = "LInfinityPerAxis",
                    ["full197FarReady"] = false, ["actualWebGLMemoryOrPixelsAccepted"] = false };
            }
            void PublishPilotPairs()
            {
                Need(_pilotPairs.Count > 0 && _pilotPairs.Count == _pilotFreshImports.Count
                    && _pilotPairs.All(pair => pair.Container != null && pair.Near != null), "incomplete same-partition pilot coverage");
                _pilotFarRawFits = _pilotFarRaw <= PilotFarRawCap;
                var far = _chunks.Where(chunk => chunk.IsFar).Select(chunk => chunk.Specification).ToArray();
                var keys = new HashSet<string>(far.SelectMany(chunk => chunk.SharedKeys), StringComparer.Ordinal);
                _pilotSharedReservation = _document.Shared.Where(bundle => keys.Contains(bundle.Key)).Sum(bundle => bundle.NativeReservationBytes);
                _pilotFarReservation = checked(far.Sum(chunk => chunk.NativeReservationBytes) + _pilotSharedReservation);
                _pilotResidentFits = _pilotFarReservation <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes;
                var pairs = new JArray(_pilotPairs.Select(pair => new JObject {
                    ["nearKey"] = pair.Near.Specification.Key, ["farContainerKey"] = pair.Container.Specification.Key, ["farChildName"] = pair.ChildName,
                    ["nearMesh"] = pair.Near.MeshPath, ["farMesh"] = pair.MeshPath, ["nearRawBytes"] = pair.Near.Specification.RawGeometryBytes,
                    ["farRawBytes"] = pair.RawBytes, ["geometryCertificate"] = JObject.Parse(JsonUtility.ToJson(pair.Result.Certificate)),
                    ["nearSourceFingerprint"] = pair.Near.Specification.GeometryFingerprint,
                    ["sourceTriangleRange"] = new JArray(pair.Near.Specification.SubMesh, pair.Near.Specification.FirstTriangle, pair.Near.Specification.TriangleCount) }));
                var minima = new JArray(_chunks.Where(chunk => !chunk.IsFar).Select(chunk => new JObject {
                    ["nearKey"] = chunk.Specification.Key,
                    ["allFarPlusNearReservationBytes"] = checked(_pilotFarReservation + chunk.Specification.NativeReservationBytes
                        + _document.Shared.Where(bundle => chunk.Specification.SharedKeys.Contains(bundle.Key) && !keys.Contains(bundle.Key)).Sum(bundle => bundle.NativeReservationBytes)) }));
                var sidecar = new JObject { ["schema"] = "roa.preparedTwoHeavyGeometryPairs.v1", ["publicationId"] = _id,
                    ["manifestPath"] = ManifestPath, ["manifestSHA256"] = FileHash(ManifestPath), ["target"] = _target.ToString(),
                    ["sourceSceneSHA256"] = _document.SourceSceneSHA256, ["heightPublicationSHA256"] = _document.HeightPublicationSHA256,
                    ["farPolicy"] = new JObject { ["epsilonMaxMapUnits"] = _pilotDeviation, ["sourceFOV"] = _pilotProjection[4],
                        ["maxAspect"] = _pilotProjection[2], ["viewportHeight"] = _pilotProjection[1], ["errorPx"] = _pilotProjection[3], ["minDepth"] = _pilotProjection[0],
                        ["pixelErrorMetric"] = "LInfinityPerAxis", ["radial2DPixelErrorUpperBound"] = Math.Sqrt(2d) * _pilotProjection[3] },
                    ["minimumFarCameraDepthMapUnits"] = _pilotProjection[0], ["maximumViewportHeightPixels"] = _pilotProjection[1],
                    ["maximumViewportAspect"] = _pilotProjection[2], ["maximumProjectedErrorPixels"] = _pilotProjection[3],
                    ["verticalFieldOfViewDegrees"] = _pilotProjection[4], ["maximumMapDeviation"] = _pilotDeviation,
                    ["projectionBound"] = "focalPx*epsilon*(1+tan(FOV/2)*max(1,aspect))/(minimumPatchCameraDepth-epsilon); source patch depth and viewport must satisfy the contract; orbit target distance is insufficient",
                    ["farRawCapBytes"] = PilotFarRawCap, ["farRawBytes"] = _pilotFarRaw, ["farRawFits"] = _pilotFarRawFits,
                    ["residentFarReservationBytes"] = _pilotFarReservation, ["farResidentFits96MiB"] = _pilotResidentFits,
                    ["nearAdmissionWithAllFar"] = minima, ["pairs"] = pairs,
                    ["visualAttributesAccepted"] = false, ["productionStripAllowed"] = false, ["full197FarReady"] = false };
                string path = AssetsRoot + "/pairs.json"; Need(!File.Exists(path), "refusing to overwrite pair sidecar");
                File.WriteAllText(path, sidecar.ToString() + "\n"); AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Need(AssetDatabase.GetDependencies(path, true).SequenceEqual(new[] { path }), "pair sidecar acquired render dependencies");
                _pilotPairPublished = true;
            }
        }
    }
}
#endif
