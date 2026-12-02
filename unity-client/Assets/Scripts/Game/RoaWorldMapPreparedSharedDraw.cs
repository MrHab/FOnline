using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    /// <summary>Compact exact shared geometry owned by the existing prepared cache session.
    /// Mesh/material objects are borrowed from that cache. No per-instance GameObjects,
    /// shader setters, source material clones, model resizing, or asset unloading occurs here.</summary>
    public sealed class RoaWorldMapPreparedSharedDraw : IDisposable
    {
        public const int MaximumInstances = 511;
        public const long RecordReservationBytes = 2048; // Records/SH plus two exact-size camera buffers/MPBs; logical policy, not measured GPU heap.
        sealed class Group
        {
            internal string Key; internal bool Visible, VisibleInSubmission;
            internal Bounds Bounds; internal Transform Anchor; internal Vector3 LastAnchor;
            internal SphericalHarmonicsL2 SH; internal Vector4 Occlusion;
            internal readonly List<Item> Items = new List<Item>();
            internal int LastSubmittedFrame = -1;
        }
        sealed class Item
        {
            internal Group Group; internal Matrix4x4 Matrix;
        }
        readonly struct StateKey : IEquatable<StateKey>
        {
            readonly EntityId _mesh, _material;
            readonly int _layer, _priority, _motion, _reflection;
            readonly uint _renderingLayer; readonly bool _receive;
            internal StateKey(Mesh mesh, Material material, MeshRenderer renderer)
            {
                _mesh = mesh.GetEntityId(); _material = material.GetEntityId(); _layer = renderer.gameObject.layer;
                _priority = renderer.rendererPriority; _motion = (int)renderer.motionVectorGenerationMode;
                _reflection = (int)renderer.reflectionProbeUsage; _renderingLayer = renderer.renderingLayerMask; _receive = renderer.receiveShadows;
            }
            public bool Equals(StateKey value) => _mesh.Equals(value._mesh) && _material.Equals(value._material) && _layer == value._layer
                && _priority == value._priority && _motion == value._motion && _reflection == value._reflection
                && _renderingLayer == value._renderingLayer && _receive == value._receive;
            public override bool Equals(object value) => value is StateKey key && Equals(key);
            public override int GetHashCode() => unchecked((((((_mesh.GetHashCode() * 397 ^ _material.GetHashCode()) * 397 ^ _layer) * 397 ^ _priority)
                * 397 ^ _motion) * 397 ^ _reflection) * 397 ^ (int)_renderingLayer ^ (_receive ? 1 : 0));
        }
        sealed class Packet
        {
            internal readonly Matrix4x4[] Matrices;
            internal readonly SphericalHarmonicsL2[] SH;
            internal readonly Vector4[] Occlusion;
            internal readonly MaterialPropertyBlock Properties = new MaterialPropertyBlock();
            internal Packet(int capacity) { Matrices = new Matrix4x4[capacity]; SH = new SphericalHarmonicsL2[capacity]; Occlusion = new Vector4[capacity]; }
        }
        sealed class Bucket
        {
            internal Mesh Mesh; internal RenderParams Parameters;
            internal int LastSubmittedFrame = -1;
            internal readonly List<Item> Items = new List<Item>();
            internal readonly List<Packet>[] Packets = { new List<Packet>(), new List<Packet>() };
        }
        sealed class View
        {
            internal Camera Camera; internal bool Released; internal int Frame = -1, Width, Height;
            internal Matrix4x4 Clip;
            internal readonly Plane[] Planes = new Plane[6];
        }
        readonly Transform _root;
        readonly int[] _rootBits;
        readonly Dictionary<string, Group> _groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        readonly Dictionary<StateKey, Bucket> _buckets = new Dictionary<StateKey, Bucket>();
        readonly List<StateKey> _retiredBuckets = new List<StateKey>();
        readonly View[] _views = { new View(), new View() };
        readonly List<Group> _probeGroups = new List<Group>();
        Vector3[] _probeArray = Array.Empty<Vector3>();
        SphericalHarmonicsL2[] _probeSH = Array.Empty<SphericalHarmonicsL2>();
        Vector4[] _probeOcclusion = Array.Empty<Vector4>();
        SphericalHarmonicsL2 _ambient;
        bool _stopped, _disposed, _sealed, _packetLayoutDirty = true, _lightingDirty = true, _environmentDirty = true, _probeTopologyDirty;
        int _lastSubmittedFrame = -1;
        public int GroupCount => _groups.Count;
        public int BucketCount => _buckets.Count;
        public long SubmittedInstances { get; private set; }
        public long SubmittedBatches { get; private set; }
        public int LightingRefreshes { get; private set; }
        public int LastSubmittedFrame => _lastSubmittedFrame;
        public bool IsDisposed => _disposed;
        static void Need(bool ok, string reason) { if (!ok) throw new InvalidOperationException("Prepared shared draw: " + reason); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool Same(Matrix4x4 a, Matrix4x4 b)
        { for (int i = 0; i < 16; i++) if (BitConverter.SingleToInt32Bits(a[i]) != BitConverter.SingleToInt32Bits(b[i])) return false; return true; }
        static bool Same(Vector3 a, int[] bits)
        { if (bits == null || bits.Length != 3) return false; for (int i = 0; i < 3; i++) if (BitConverter.SingleToInt32Bits(a[i]) != bits[i]) return false; return true; }
        static Matrix4x4 Matrix(int[] bits)
        {
            Need(bits != null && bits.Length == 16, "native matrix missing"); var value = new Matrix4x4();
            for (int i = 0; i < 16; i++) { value[i] = BitConverter.Int32BitsToSingle(bits[i]); Need(Finite(value[i]), "nonfinite native matrix"); }
            Need(value.m30 == 0 && value.m31 == 0 && value.m32 == 0 && value.m33 == 1 && Finite(value.determinant) && value.determinant != 0,
                "non-affine or singular native matrix"); return value;
        }
        void CheckRoot()
        {
            Need(_root != null && _root.gameObject.scene.IsValid() && _root.gameObject.scene.isLoaded, "canonical root scene unavailable");
            var matrix = _root.localToWorldMatrix;
            for (int i = 0; i < 16; i++) Need(BitConverter.SingleToInt32Bits(matrix[i]) == _rootBits[i], "canonical root moved");
        }
        public RoaWorldMapPreparedSharedDraw(Transform root, int[] rootWorldMatrixBits)
        {
            Need(root != null && rootWorldMatrixBits?.Length == 16, "native root binding required");
            _root = root; _rootBits = (int[])rootWorldMatrixBits.Clone(); CheckRoot(); CheckEnvironment();
            ReflectionProbe.reflectionProbeChanged += ReflectionChanged;
            LightProbes.lightProbesUpdated += LightingChanged;
            LightProbes.needsRetetrahedralization += TopologyChanged;
            LightProbes.tetrahedralizationCompleted += TopologyReady;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += SceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += SceneUnloaded;
        }
        void ReflectionChanged(ReflectionProbe probe, ReflectionProbe.ReflectionProbeEvent kind) { _environmentDirty = true; }
        void LightingChanged() { _lightingDirty = true; }
        void TopologyChanged() { _probeTopologyDirty = true; _lightingDirty = true; }
        void TopologyReady() { _probeTopologyDirty = false; _lightingDirty = true; }
        void SceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) { _environmentDirty = true; _lightingDirty = true; }
        void SceneUnloaded(UnityEngine.SceneManagement.Scene scene) { _environmentDirty = true; _lightingDirty = true; }
        public void MarkLightingContextChanged() { _environmentDirty = true; _lightingDirty = true; }
        void CheckEnvironment()
        {
            Need(SystemInfo.supportsInstancing, "instancing unsupported; keep the alternate complete representation");
            Need(!Shader.IsKeywordEnabled("PROBE_VOLUMES_L1") && !Shader.IsKeywordEnabled("PROBE_VOLUMES_L2"),
                "APV requires its own accepted shared-lighting path");
            Need(!_probeTopologyDirty, "probe topology update is pending");
            if (!_environmentDirty) return;
            foreach (var probe in Resources.FindObjectsOfTypeAll<ReflectionProbe>())
                Need(probe == null || !probe.enabled || !probe.gameObject.activeInHierarchy || !probe.gameObject.scene.IsValid()
                    || !probe.gameObject.scene.isLoaded, "local reflection probes require an accepted per-context batching path");
            _environmentDirty = false;
        }
        // The source marker and borrowed cache dependencies remain inactive until all
        // records validate. Source key is the ORIGINAL whole merged renderer group.
        public void AddSource(string key, MeshRenderer originalState, Transform originalProbeAnchor, Bounds originalWorldBounds,
            RoaWorldMapPreparedRenderCatalog.SharedDrawRecord[] records,
            Func<string, string, Mesh> mesh, Func<string, string, Material> material)
        {
            Need(!_disposed && !_stopped && key != null && !_groups.ContainsKey(key) && originalState != null
                && originalProbeAnchor != null && records != null && records.Length > 0, "invalid/repeated source binding");
            CheckRoot(); CheckEnvironment();
            Need(originalState.shadowCastingMode == ShadowCastingMode.Off && originalState.lightProbeUsage == LightProbeUsage.BlendProbes
                && originalState.reflectionProbeUsage == ReflectionProbeUsage.BlendProbes && originalState.lightProbeProxyVolumeOverride == null
                && !originalState.HasPropertyBlock() && originalState.sortingLayerID == 0 && originalState.sortingOrder == 0
                && originalState.lightmapIndex < 0 && originalState.realtimeLightmapIndex < 0,
                "renderer shadows/lightmaps/probes/sorting/property overrides lack a shared-draw admission");
            var group = new Group { Key = key, Bounds = originalWorldBounds, Anchor = originalProbeAnchor, LastAnchor = originalProbeAnchor.position };
            var pending = new List<(StateKey key, Mesh mesh, Material material, Item item)>(records.Length);
            foreach (var record in records)
            {
                Need(record.SourceKey == key && Same(originalProbeAnchor.position, record.AnchorWorldPositionBits), "source/anchor identity differs");
                var view = mesh(record.MeshSharedKey, record.MeshKey); var variant = material(record.MaterialSharedKey, record.MaterialKey);
                Need(view != null && view.subMeshCount == 1 && view.GetTopology(0) == MeshTopology.Triangles
                    && variant != null && variant.enableInstancing && variant.shader != null && variant.shader.isSupported,
                    "borrowed view/instancing material is unavailable");
                var item = new Item { Group = group, Matrix = Matrix(record.WorldMatrixBits) };
                group.Items.Add(item); pending.Add((new StateKey(view, variant, originalState), view, variant, item));
            }
            // No material clone/SetFloat/enableInstancing mutation occurs in runtime.
            // Persistent variants must have native/target/pixel admission already bound.
            foreach (var add in pending)
            {
                if (!_buckets.TryGetValue(add.key, out var bucket))
                {
                    bucket = new Bucket { Mesh = add.mesh, Parameters = new RenderParams(add.material) {
                        layer = originalState.gameObject.layer, renderingLayerMask = originalState.renderingLayerMask,
                        rendererPriority = originalState.rendererPriority, motionVectorMode = originalState.motionVectorGenerationMode,
                        shadowCastingMode = ShadowCastingMode.Off, receiveShadows = originalState.receiveShadows,
                        reflectionProbeUsage = originalState.reflectionProbeUsage, lightProbeUsage = LightProbeUsage.CustomProvided,
                        overrideSceneCullingMask = true, sceneCullingMask = _root.gameObject.sceneCullingMask } };
                    _buckets.Add(add.key, bucket);
                }
                bucket.Items.Add(add.item);
            }
            // New groups are inactive. Existing submitted packet arrays are untouched
            // until the owner seals the next complete view on a later Unity frame.
            _groups.Add(key, group); _lightingDirty = true; _packetLayoutDirty = true;
        }
        public void SealSources()
        {
            Need(!_disposed && !_stopped, "closed draw owner"); if (_sealed && !_packetLayoutDirty) return;
            Need(_lastSubmittedFrame < Time.frameCount, "packet layout cannot change in a submitted frame");
            foreach (var bucket in _buckets.Values) foreach (var packets in bucket.Packets)
            {
                foreach (var packet in packets) packet.Properties.Clear();
                packets.Clear();
                for (int first = 0; first < bucket.Items.Count; first += MaximumInstances)
                    packets.Add(new Packet(Math.Min(MaximumInstances, bucket.Items.Count - first)));
            }
            _sealed = true; _packetLayoutDirty = false;
        }
        public void SetSourceVisible(string key, bool visible)
        { Need(!_disposed && _groups.ContainsKey(key), "unknown source marker"); _groups[key].Visible = visible; }
        public bool CanRetireSource(string key)
        {
            if (!_groups.TryGetValue(key, out var group)) return true;
            if (group.LastSubmittedFrame >= Time.frameCount) return false;
            foreach (var bucket in _buckets.Values)
                if (bucket.LastSubmittedFrame >= Time.frameCount && bucket.Items.Exists(item => item.Group == group)) return false;
            return true;
        }
        public bool RetireSource(string key)
        {
            if (!_groups.TryGetValue(key, out var group)) return true;
            group.Visible = false;
            if (!CanRetireSource(key)) return false;
            _retiredBuckets.Clear();
            foreach (var pair in _buckets)
            {
                var bucket = pair.Value;
                if (bucket.Items.RemoveAll(item => item.Group == group) == 0) continue;
                foreach (var packets in bucket.Packets)
                {
                    foreach (var packet in packets) packet.Properties.Clear();
                    packets.Clear();
                    if (_sealed) for (int first = 0; first < bucket.Items.Count; first += MaximumInstances)
                        packets.Add(new Packet(Math.Min(MaximumInstances, bucket.Items.Count - first)));
                }
                if (bucket.Items.Count == 0) { bucket.Mesh = null; bucket.Parameters = default; _retiredBuckets.Add(pair.Key); }
            }
            foreach (var retired in _retiredBuckets) _buckets.Remove(retired);
            _retiredBuckets.Clear();
            _groups.Remove(key); _lightingDirty = true; return true;
        }
        void RefreshLighting()
        {
            foreach (var group in _groups.Values)
            {
                Need(group.Anchor != null, "borrowed original probe anchor was destroyed");
                var position = group.Anchor.position;
                for (int axis = 0; axis < 3; axis++) _lightingDirty |= BitConverter.SingleToInt32Bits(position[axis])
                    != BitConverter.SingleToInt32Bits(group.LastAnchor[axis]);
                group.LastAnchor = position;
            }
            var ambient = RenderSettings.ambientProbe; bool changed = false;
            for (int channel = 0; channel < 3; channel++) for (int coefficient = 0; coefficient < 9; coefficient++)
                changed |= BitConverter.SingleToInt32Bits(ambient[channel, coefficient]) != BitConverter.SingleToInt32Bits(_ambient[channel, coefficient]);
            if (!_lightingDirty && !changed) return;
            _probeGroups.Clear();
            foreach (var group in _groups.Values) _probeGroups.Add(group);
            int count = _probeGroups.Count;
            if (_probeArray.Length != count) { _probeArray = new Vector3[count]; _probeSH = new SphericalHarmonicsL2[count]; _probeOcclusion = new Vector4[count]; }
            for (int i = 0; i < count; i++) _probeArray[i] = _probeGroups[i].Anchor.position;
            if (count != 0) LightProbes.CalculateInterpolatedLightAndOcclusionProbes(_probeArray, _probeSH, _probeOcclusion);
            for (int i = 0; i < count; i++) { _probeGroups[i].SH = _probeSH[i]; _probeGroups[i].Occlusion = _probeOcclusion[i]; }
            _ambient = ambient; _lightingDirty = false; LightingRefreshes++;
        }
        View ViewFor(Camera camera)
        {
            foreach (var view in _views) if (view.Camera == camera) { view.Released = false; return view; }
            foreach (var view in _views) if ((view.Camera == null || view.Released) && view.Frame < Time.frameCount)
            { view.Camera = camera; view.Released = false; view.Frame = -1; return view; }
            return null; // An earlier frame submission still owns this slot; defer another request.
        }
        public void ReleaseCamera(Camera camera)
        { foreach (var view in _views) if (view.Camera == camera) view.Released = true; }
        public bool CanSubmit(Camera camera)
        {
            Need(!_disposed && !_stopped && _sealed && camera != null, "closed/unsealed draw owner or missing camera");
            var view = ViewFor(camera);
            return view != null && (view.Frame != Time.frameCount || Same(view.Clip, camera.cullingMatrix)
                && view.Width == camera.pixelWidth && view.Height == camera.pixelHeight);
        }
        static float Up(double value)
        { float f = (float)value; Need(Finite(f) && f >= 0, "unrepresentable batch bound"); if ((double)f < value) f = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(f) + 1); return f; }
        public void Submit(Camera camera)
        {
            Need(CanSubmit(camera), "same camera was already submitted at a different pose/viewport this frame; retry before rendering on a later frame");
            CheckRoot(); CheckEnvironment(); var view = ViewFor(camera);
            if (view.Frame == Time.frameCount) return; // No duplicate submissions for repeated same-view readiness calls.
            RefreshLighting(); GeometryUtility.CalculateFrustumPlanes(camera, view.Planes);
            foreach (var group in _groups.Values) group.VisibleInSubmission = group.Visible && GeometryUtility.TestPlanesAABB(view.Planes, group.Bounds);
            foreach (var bucket in _buckets.Values) Need(bucket.Mesh != null && bucket.Parameters.material != null
                && bucket.Parameters.material.enableInstancing && bucket.Parameters.material.shader.isSupported, "shared resource changed before submission");
            int slot = ReferenceEquals(view, _views[0]) ? 0 : 1;
            foreach (var bucket in _buckets.Values)
            {
                int count = 0, packetIndex = 0; Packet packet = null;
                // Double union scratch is local value storage, not a per-frame array.
                double lx = double.PositiveInfinity, ly = lx, lz = lx, hx = double.NegativeInfinity, hy = hx, hz = hx;
                void Flush()
                {
                    if (count == 0) return;
                    var center = new Vector3((float)((lx + hx) * .5), (float)((ly + hy) * .5), (float)((lz + hz) * .5));
                    var extents = new Vector3(Up(Math.Max(center.x - lx, hx - center.x)), Up(Math.Max(center.y - ly, hy - center.y)), Up(Math.Max(center.z - lz, hz - center.z)));
                    packet.Properties.CopySHCoefficientArraysFrom(packet.SH); packet.Properties.CopyProbeOcclusionArrayFrom(packet.Occlusion);
                    var parameters = bucket.Parameters; parameters.camera = camera; parameters.worldBounds = new Bounds(center, extents * 2); parameters.matProps = packet.Properties;
                    Graphics.RenderMeshInstanced(parameters, bucket.Mesh, 0, packet.Matrices, count, 0);
                    bucket.LastSubmittedFrame = Time.frameCount;
                    SubmittedBatches++; SubmittedInstances += count; packetIndex++; count = 0;
                    lx = ly = lz = double.PositiveInfinity; hx = hy = hz = double.NegativeInfinity;
                }
                foreach (var item in bucket.Items)
                {
                    var group = item.Group;
                    if (!group.VisibleInSubmission) continue;
                    if (count == 0) packet = bucket.Packets[slot][packetIndex];
                    packet.Matrices[count] = item.Matrix; packet.SH[count] = group.SH; packet.Occlusion[count] = group.Occlusion; count++;
                    var c = group.Bounds.center; var e = group.Bounds.extents;
                    lx = Math.Min(lx, (double)c.x - e.x); ly = Math.Min(ly, (double)c.y - e.y); lz = Math.Min(lz, (double)c.z - e.z);
                    hx = Math.Max(hx, (double)c.x + e.x); hy = Math.Max(hy, (double)c.y + e.y); hz = Math.Max(hz, (double)c.z + e.z);
                    group.LastSubmittedFrame = Time.frameCount;
                    if (count == packet.Matrices.Length) Flush();
                }
                Flush();
            }
            view.Frame = Time.frameCount; view.Clip = camera.cullingMatrix; view.Width = camera.pixelWidth; view.Height = camera.pixelHeight;
            _lastSubmittedFrame = Time.frameCount;
        }
        public void StopSubmitting() { _stopped = true; foreach (var group in _groups.Values) group.Visible = false; }
        public bool TryDisposeAfterCacheDrain()
        {
            if (_disposed) return true;
            if (_groups.Count != 0 || _lastSubmittedFrame >= Time.frameCount) return false;
            Dispose(); return true;
        }
        public void Dispose()
        {
            if (_disposed) return;
            Need(_groups.Count == 0 && _lastSubmittedFrame < Time.frameCount, "cache markers/shared leases must retire after the submitted frame before draw cleanup");
            _disposed = true; _stopped = true;
            ReflectionProbe.reflectionProbeChanged -= ReflectionChanged;
            LightProbes.lightProbesUpdated -= LightingChanged; LightProbes.needsRetetrahedralization -= TopologyChanged; LightProbes.tetrahedralizationCompleted -= TopologyReady;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= SceneLoaded; UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= SceneUnloaded;
            foreach (var bucket in _buckets.Values) foreach (var view in bucket.Packets) foreach (var packet in view) packet.Properties.Clear();
            _buckets.Clear(); _groups.Clear(); _probeGroups.Clear();
            // Borrowed Mesh/Material objects and AssetBundles are released only by the existing cache.
        }
    }
}
