using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Camera-selected, exact prepared render chunks. Reservations include live, pending and retiring
    /// chunk ownership and shared dependencies. They are publication estimates, not a process, GPU or WASM heap measurement.
    /// The caller owns view/hysteresis selection and must Pump while open and Dispose on destruction.
    /// </summary>
    public sealed class RoaWorldMapPreparedRenderCache : IDisposable
    {
        public const long DefaultBudgetBytes = 96L * 1024 * 1024;
        /// <summary>Optional single-owner map visibility contract. Callbacks are synchronous; never render a Camera inside a commit.
        /// Prepare may bind state but must leave fallback visible and candidate inactive. Commit runs after near activation
        /// and hides the matching fallback. BeforeRetire must restore coverage before returning; throwing retains near/resources.</summary>
        public interface IVisibilityOwner
        {
            long Generation { get; }
            void PrepareInactive(string key, GameObject candidate, long generation);
            void CommitVisible(string key, GameObject candidate, long generation);
            void BeforeRetire(string key, GameObject visible, long generation);
        }
        /// <summary>Expected asynchronous ownership fence. False preserves every lease
        /// without treating a later-frame wait as a failed BeforeRetire invariant.</summary>
        public interface IVisibilityRetirementFence
        { bool CanRetire(string key, GameObject instance, long generation); }
        enum Phase { Reserved, LoadingBundle, BundleReady, LoadingAsset, PrefabReady, Staged, Live, Destroying, Retiring, Closed }
        sealed class Shared
        {
            public RoaWorldMapPreparedRenderCatalog.Bundle Spec;
            public AssetBundle Bundle;
            public int References;
            public Phase Phase;
            public bool RetireQueued, Failed;
            public readonly Dictionary<string, Mesh> Meshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
            public readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        }
        sealed class Chunk
        {
            public RoaWorldMapPreparedRenderCatalog.Chunk Spec;
            public AssetBundle Bundle;
            public GameObject Prefab, Instance;
            public Shared[] Dependencies;
            public Phase Phase;
            public bool Cancelled, RetireQueued, VisibilityPublished, RetiringInProgress, CommitInProgress;
            public long Generation;
        }
        sealed class Native
        {
            public RoaWorldMapPreparedRenderCache Owner;
            public Chunk Chunk;
            public Shared Shared;
            public UnityWebRequest Web;
            public bool Asset;
        }
        sealed class Ticket
        {
            public RoaWorldMapPreparedRenderCache Owner;
            public string Root, Hash;
        }
        // Unity's native bundle registry outlives an UnloadAsync call. Tickets stay until its callback,
        // across Clear, Dispose and a newly configured cache, not merely across one iterator's lifetime.
        static readonly Dictionary<string, Ticket> Tickets = new Dictionary<string, Ticket>(StringComparer.Ordinal);
        static readonly List<Func<bool>> Retirement = new List<Func<bool>>();
        static Native _native;
        static int _unloads;
        static RoaWorldMapPreparedRenderRetirementPump _driver;
        static bool _pumpingRetirement;
        public static long GlobalAccountedBytes { get; private set; }
        public static long GlobalPeakAccountedBytes { get; private set; }
        public static int GlobalNativeOperations => (_native == null ? 0 : 1) + _unloads;
        public static int GlobalRetirementJobs => Retirement.Count;

        readonly Dictionary<string, RoaWorldMapPreparedRenderCatalog.Chunk> _specs = new Dictionary<string, RoaWorldMapPreparedRenderCatalog.Chunk>(StringComparer.Ordinal);
        readonly Dictionary<string, RoaWorldMapPreparedRenderCatalog.Bundle> _sharedSpecs = new Dictionary<string, RoaWorldMapPreparedRenderCatalog.Bundle>(StringComparer.Ordinal);
        readonly Dictionary<string, Chunk> _chunks = new Dictionary<string, Chunk>(StringComparer.Ordinal);
        readonly Dictionary<string, Shared> _shared = new Dictionary<string, Shared>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _issues = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly HashSet<string> _admissionWaits = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _visible = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _retained = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, int> _priority = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<string> _order = new List<string>();
        readonly List<Chunk> _victims = new List<Chunk>();
        Transform _parent;
        GameObject _staging;
        IVisibilityOwner _visibilityOwner;
        string _root;
        bool _configured, _disposed;
        static int _globalLastInstantiationFrame = -1;
        public int LastInstantiationFrame { get; private set; } = -1;
        public long BudgetBytes { get; private set; }
        public long AccountedBytes { get; private set; }
        public long PeakAccountedBytes { get; private set; }
        public long LiveRawGeometryBytes { get; private set; }
        public long TotalInstantiations { get; private set; }
        public long TotalBundleOpens { get; private set; }
        public long TotalBundleUnloads { get; private set; }
        public long TotalSharedMeshLoads { get; private set; }
        public long TotalSharedMaterialLoads { get; private set; }
        public int LiveCount { get; private set; }
        public int PendingCount { get; private set; }
        public int RetiringCount { get; private set; }
        public int SharedCount => _shared.Count;
        public int InFlight => _native?.Owner == this ? 1 : 0;
        public string InFlightStage => _native?.Owner == this ? (_native.Asset ? "asset" : "bundle") : null;
        public bool IsDisposed => _disposed;
        public bool IsDrained => AccountedBytes == 0 && _chunks.Count == 0 && _shared.Count == 0 && InFlight == 0;
        public bool HasPendingWork
        {
            get { if (PendingCount != 0 || RetiringCount != 0 || InFlight != 0 || RetiringBytes != 0) return true;
                foreach (var value in _shared.Values) if (value.RetireQueued || value.References == 0) return true; return false; }
        }
        public bool IsSelectionReady
        {
            get { if (!_configured || _disposed) return false; foreach (string key in _visible) if (!TryGetInstance(key, out _)) return false; return true; }
        }
        public int IssueCount => _issues.Count;
        public string PublicationId { get; private set; }
        public long RetiringBytes
        {
            get { long bytes = 0; foreach (var value in _chunks.Values) if (value.Phase >= Phase.Destroying) bytes += value.Spec.NativeReservationBytes;
                foreach (var value in _shared.Values) if (value.Phase == Phase.Retiring) bytes += value.Spec.NativeReservationBytes; return bytes; }
        }
        public long LiveBytes
        {
            get { long bytes = 0; foreach (var value in _chunks.Values) if (value.Phase == Phase.Live) bytes += value.Spec.NativeReservationBytes;
                foreach (var value in _shared.Values) if (value.Phase == Phase.BundleReady) bytes += value.Spec.NativeReservationBytes; return bytes; }
        }
        /// <summary>Native/data/visibility failures only. Known reservation/ticket
        /// waits remain observable in IssuesSnapshot and are bounded by caller deadline.</summary>
        public bool TryGetFailure(out string key, out string message)
        {
            foreach (var issue in _issues) if (!_admissionWaits.Contains(issue.Key))
            { key = issue.Key; message = issue.Value; return true; }
            key = null; message = null; return false;
        }
        public long ReservedBytes => AccountedBytes - LiveBytes - RetiringBytes;

        public void Configure(RoaWorldMapPreparedRenderCatalog.Document document, Transform parent,
            string bundleRootOverride = null, long budgetBytes = DefaultBudgetBytes, IVisibilityOwner visibilityOwner = null)
        {
            if (_disposed || !IsDrained) throw new InvalidOperationException("Configure requires a new or fully drained prepared render cache.");
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            if (budgetBytes <= 0 || budgetBytes > DefaultBudgetBytes) throw new ArgumentOutOfRangeException(nameof(budgetBytes));
            var frozen = RoaWorldMapPreparedRenderCatalog.Clone(document);
            if (visibilityOwner == null)
                foreach (var spec in frozen.Chunks)
                    if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(spec))
                        throw new InvalidOperationException("Shared exact draws require an explicit visibility owner.");
            if (frozen.Target != RuntimeTarget()) throw new InvalidOperationException("Prepared render bundle target differs from the current runtime.");
            string root = string.IsNullOrEmpty(bundleRootOverride)
                ? Application.streamingAssetsPath.TrimEnd('/', '\\') + "/" + RoaWorldMapPreparedRenderCatalog.BundleFolder + "/" + frozen.Target
                : bundleRootOverride.TrimEnd('/', '\\');
            if (string.IsNullOrEmpty(root)) throw new ArgumentException("Missing prepared render bundle root.");
            _root = root.Contains("://") ? new Uri(root.TrimEnd('/') + "/", UriKind.Absolute).AbsoluteUri.TrimEnd('/') : Path.GetFullPath(root).TrimEnd('/', '\\');
            _specs.Clear(); _sharedSpecs.Clear(); _issues.Clear(); _admissionWaits.Clear(); _failed.Clear(); _visible.Clear(); _retained.Clear(); _order.Clear(); _priority.Clear();
            foreach (var spec in frozen.Chunks) _specs.Add(spec.Key, spec);
            foreach (var spec in frozen.Shared) _sharedSpecs.Add(spec.Key, spec);
            if (_staging != null) { if (_staging.transform.childCount != 0) throw new InvalidOperationException("Prepared staging root still owns objects."); DestroyOwned(_staging); _staging = null; }
            _visibilityOwner = visibilityOwner; _parent = parent; BudgetBytes = budgetBytes; PublicationId = frozen.PublicationId; _configured = true;
        }
        static string RuntimeTarget()
        {
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsEditor: case RuntimePlatform.WindowsPlayer: return "StandaloneWindows64";
                case RuntimePlatform.OSXEditor: case RuntimePlatform.OSXPlayer: return "StandaloneOSX";
                case RuntimePlatform.LinuxEditor: case RuntimePlatform.LinuxPlayer: return "StandaloneLinux64";
                case RuntimePlatform.WebGLPlayer: return "WebGL";
                case RuntimePlatform.Android: return "Android";
                case RuntimePlatform.IPhonePlayer: return "iOS";
                default: throw new PlatformNotSupportedException("Prepared render target is unsupported.");
            }
        }
        /// <summary>Visible order is admission priority. Retained keys only preserve existing ownership; they never start a load.</summary>
        public void SetSelection(IEnumerable<string> visibleOrdered, IEnumerable<string> retained)
        {
            RequireOpen();
            // Validate first so a malformed caller cannot partly replace a previous valid selection.
            var order = new List<string>(); var keep = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (visibleOrdered != null) foreach (string key in visibleOrdered)
            {
                if (key == null || !_specs.ContainsKey(key) || !seen.Add(key)) throw new ArgumentException("Unknown or repeated visible prepared chunk.");
                order.Add(key); keep.Add(key);
            }
            if (retained != null) foreach (string key in retained)
            {
                if (key == null || !_specs.ContainsKey(key)) throw new ArgumentException("Unknown retained prepared chunk.");
                keep.Add(key);
            }
            _order.Clear(); _order.AddRange(order); _visible.Clear(); foreach (string key in order) _visible.Add(key);
            _priority.Clear(); for (int i = 0; i < order.Count; i++) _priority.Add(order[i], i);
            _retained.Clear(); foreach (string key in keep) _retained.Add(key);
            CancelUnselected();
        }
        void RequireOpen()
        { if (_disposed || !_configured) throw new InvalidOperationException("Prepared render cache is not configured/open."); }
        public bool TryGetInstance(string key, out GameObject instance)
        {
            instance = null;
            if (key == null || !_chunks.TryGetValue(key, out var chunk) || chunk.Phase != Phase.Live || chunk.Cancelled || chunk.Instance == null) return false;
            instance = chunk.Instance; return true;
        }
        /// <summary>Prepared hook-owned instances are inactive and not reported by TryGetInstance/IsSelectionReady.</summary>
        public bool TryGetPrepared(string key, out GameObject candidate, out long generation)
        {
            candidate = null; generation = 0;
            if (_visibilityOwner == null || key == null || !_chunks.TryGetValue(key, out var chunk)
                || chunk.Phase != Phase.Staged || chunk.Cancelled || chunk.Instance == null || !Current(chunk)) return false;
            candidate = chunk.Instance; generation = chunk.Generation; return true;
        }
        /// <summary>Borrow a declared draw resource only while this complete marker is staged/live in the current owner generation.
        /// The caller never owns/unloads/clones it. Retirement must stop using it before BeforeRetire returns.</summary>
        public bool TryGetSharedMesh(string chunkKey, string bundleKey, string resourceKey, out Mesh mesh)
        {
            mesh = null;
            if (resourceKey == null || !TryResolveSharedBorrower(chunkKey, bundleKey, out var chunk, out var shared)) return false;
            foreach (var record in chunk.Spec.SharedDrawRecords)
                if (record.MeshSharedKey == bundleKey && record.MeshKey == resourceKey)
                    return shared.Meshes.TryGetValue(resourceKey, out mesh) && mesh != null;
            return false;
        }
        public bool TryGetSharedMaterial(string chunkKey, string bundleKey, string resourceKey, out Material material)
        {
            material = null;
            if (resourceKey == null || !TryResolveSharedBorrower(chunkKey, bundleKey, out var chunk, out var shared)) return false;
            foreach (var record in chunk.Spec.SharedDrawRecords)
                if (record.MaterialSharedKey == bundleKey && record.MaterialKey == resourceKey)
                    return shared.Materials.TryGetValue(resourceKey, out material) && material != null;
            return false;
        }
        bool TryResolveSharedBorrower(string chunkKey, string bundleKey, out Chunk chunk, out Shared shared)
        {
            shared = null; chunk = null;
            if (_visibilityOwner == null || chunkKey == null || bundleKey == null || !_chunks.TryGetValue(chunkKey, out chunk)
                || !RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Spec)
                || (chunk.Phase != Phase.Staged && chunk.Phase != Phase.Live) || !Current(chunk)) return false;
            foreach (var dependency in chunk.Dependencies)
                if (dependency.Spec.Key == bundleKey)
                {
                    if (dependency.Failed || dependency.RetireQueued || dependency.Phase != Phase.BundleReady
                        || dependency.Bundle == null || dependency.References <= 0) return false;
                    shared = dependency; return true;
                }
            return false;
        }
        bool Current(Chunk chunk) => !_disposed && !chunk.Cancelled && _parent != null && _visible.Contains(chunk.Spec.Key)
            && _visibilityOwner != null && chunk.Generation == _visibilityOwner.Generation;
        Transform Staging()
        {
            if (_staging == null)
            {
                _staging = new GameObject("Prepared render inactive staging") { hideFlags = HideFlags.HideAndDontSave };
                _staging.SetActive(false); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(_staging, _parent.gameObject.scene);
                _staging.transform.SetParent(_parent, false);
            }
            return _staging.transform;
        }
        /// <summary>Owner explicitly commits an already bound candidate. Near and its owner's fallback change in one call.</summary>
        public bool CommitVisibility(string key, long generation)
        {
            RequireOpen();
            if (_visibilityOwner == null || key == null || !_chunks.TryGetValue(key, out var chunk) || chunk.Phase != Phase.Staged || chunk.CommitInProgress) return false;
            if (generation != chunk.Generation || !Current(chunk)) { Cancel(chunk); return false; }
            bool committed = false; chunk.CommitInProgress = true;
            try
            {
                if (chunk.Instance == null || _staging == null || chunk.Instance.transform.parent != _staging.transform
                    || chunk.Instance.activeSelf || chunk.Instance.activeInHierarchy || !_parent.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("Prepared visibility candidate/parent activation changed before commit.");
                chunk.Instance.transform.SetParent(_parent, false);
                chunk.VisibilityPublished = true; // A failed/reentrant commit must restore fallback before this near can disappear.
                chunk.Instance.SetActive(true);
                _visibilityOwner.CommitVisible(key, chunk.Instance, generation);
                if (!Current(chunk) || chunk.Phase != Phase.Staged || chunk.Instance == null) return false;
                if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Spec)) ValidateSharedExactMarker(chunk.Instance);
                if (!chunk.Instance.activeInHierarchy || chunk.Instance.transform.parent != _parent)
                    throw new InvalidOperationException("Visibility owner changed candidate activation/parent during commit.");
                chunk.Phase = Phase.Live; PendingCount--; LiveCount++; LiveRawGeometryBytes += chunk.Spec.RawGeometryBytes;
                _issues.Remove(key); committed = true; return true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(chunk, error); return false; }
            finally
            {
                // Clear/Dispose may be requested inside CommitVisible, but its later statements may still hide far.
                // Wait until the callback has fully returned/thrown, then restore coverage before this call returns.
                chunk.CommitInProgress = false;
                if (!committed) { Cancel(chunk); RetireChunk(chunk); }
            }
        }
        public bool TryGetIssue(string key, out string issue) => _issues.TryGetValue(key, out issue);
        public Dictionary<string, string> IssuesSnapshot() => new Dictionary<string, string>(_issues, StringComparer.Ordinal);
        public void RetryFailures() { RequireOpen(); _failed.Clear(); _issues.Clear(); }
        void Reserve(long bytes)
        {
            AccountedBytes = checked(AccountedBytes + bytes); GlobalAccountedBytes = checked(GlobalAccountedBytes + bytes);
            PeakAccountedBytes = Math.Max(PeakAccountedBytes, AccountedBytes); GlobalPeakAccountedBytes = Math.Max(GlobalPeakAccountedBytes, GlobalAccountedBytes);
            if (AccountedBytes > BudgetBytes || GlobalAccountedBytes > DefaultBudgetBytes) throw new InvalidOperationException("Prepared render reservation cap exceeded.");
        }
        void Release(long bytes)
        {
            AccountedBytes -= bytes; GlobalAccountedBytes -= bytes;
            if (AccountedBytes < 0 || GlobalAccountedBytes < 0) throw new InvalidOperationException("Prepared render ownership accounting underflow.");
        }
        bool Available(RoaWorldMapPreparedRenderCatalog.Bundle bundle)
        {
            if (!Tickets.TryGetValue(bundle.File, out var ticket)) return true;
            return ticket.Owner == this && ticket.Root == _root && ticket.Hash == bundle.SHA256;
        }
        void Take(RoaWorldMapPreparedRenderCatalog.Bundle bundle)
        { Tickets.Add(bundle.File, new Ticket { Owner = this, Root = _root, Hash = bundle.SHA256 }); }
        void Drop(RoaWorldMapPreparedRenderCatalog.Bundle bundle)
        {
            if (!Tickets.TryGetValue(bundle.File, out var ticket) || ticket.Owner != this || ticket.Root != _root || ticket.Hash != bundle.SHA256)
                throw new InvalidOperationException("Prepared bundle ownership identity changed before retirement.");
            Tickets.Remove(bundle.File);
        }
        bool Admit(RoaWorldMapPreparedRenderCatalog.Chunk spec, out bool pressure)
        {
            pressure = false;
            long total = spec.NativeReservationBytes, minimum = spec.NativeReservationBytes;
            bool ticketBlocked = !Available(spec.Bundle), failedDependency = false;
            foreach (string key in spec.SharedKeys)
            {
                var dependency = _sharedSpecs[key]; minimum = checked(minimum + dependency.NativeReservationBytes);
                if (_shared.TryGetValue(key, out var shared))
                { if (shared.Failed) failedDependency = true; if (shared.Failed || shared.RetireQueued || shared.Phase >= Phase.Destroying) ticketBlocked = true; }
                else { total = checked(total + dependency.NativeReservationBytes); ticketBlocked |= !Available(dependency); }
            }
            if (minimum > BudgetBytes)
            { _admissionWaits.Remove(spec.Key); _issues[spec.Key] = "blocked: chunk and required shared dependencies exceed the configured reservation budget"; return false; }
            if (failedDependency)
            { _admissionWaits.Remove(spec.Key); _issues[spec.Key] = "failed: required shared dependency failed"; _failed.Add(spec.Key); return false; }
            if (ticketBlocked)
            { _admissionWaits.Add(spec.Key); _issues[spec.Key] = "blocked: an older owner is still retiring the same native bundle identity"; return false; }
            if (AccountedBytes + total > BudgetBytes || GlobalAccountedBytes + total > DefaultBudgetBytes)
            { pressure = true; _admissionWaits.Add(spec.Key); _issues[spec.Key] = "blocked: live, pending or retiring reservations occupy the budget"; return false; }
            var chunk = new Chunk { Spec = spec, Phase = Phase.Reserved, Dependencies = new Shared[spec.SharedKeys.Length], Generation = _visibilityOwner?.Generation ?? 0 };
            // Atomic logical admission: all missing dependency and chunk reservations precede any native IO.
            Reserve(total); Take(spec.Bundle); _chunks.Add(spec.Key, chunk); PendingCount++;
            for (int i = 0; i < chunk.Dependencies.Length; i++)
            {
                string key = spec.SharedKeys[i];
                if (!_shared.TryGetValue(key, out var dependency))
                {
                    dependency = new Shared { Spec = _sharedSpecs[key], Phase = Phase.Reserved };
                    Take(dependency.Spec); _shared.Add(key, dependency);
                }
                dependency.References++; chunk.Dependencies[i] = dependency;
            }
            _issues.Remove(spec.Key); _admissionWaits.Remove(spec.Key); return true;
        }
        void CancelUnselected()
        {
            _victims.Clear(); foreach (var chunk in _chunks.Values)
                if ((!_retained.Contains(chunk.Spec.Key) || _visibilityOwner != null && chunk.Generation != _visibilityOwner.Generation) && !chunk.Cancelled) _victims.Add(chunk);
            CancelVictims();
        }
        void CancelVictims()
        {
            if (_victims.Count == 0) return;
            // An owner callback can call Clear/SetSelection and reuse _victims. Detach this batch first.
            var victims = _victims.ToArray(); _victims.Clear();
            foreach (var chunk in victims) Cancel(chunk);
        }
        /// <summary>Nonblocking: starts at most one native operation and instantiates at most once in a Unity frame.</summary>
        public void Pump()
        {
            PumpRetirements();
            if (_disposed || !_configured) return;
            if (_parent == null) { Dispose(); return; }
            CancelUnselected();
            // Retained-only chunks are lower priority under pressure and can be evicted without admitting them again.
            foreach (string key in _order)
            {
                if (_chunks.ContainsKey(key) || _failed.Contains(key)) continue;
                if (!Admit(_specs[key], out bool pressure) && pressure)
                {
                    _victims.Clear(); foreach (var value in _chunks.Values)
                        if ((!_priority.TryGetValue(value.Spec.Key, out int rank) || rank > _priority[key]) && !value.Cancelled) _victims.Add(value);
                    CancelVictims();
                }
                // Admission only progresses the highest-priority unowned candidate per Pump.
                break;
            }
            if (GlobalNativeOperations != 0) return;
            foreach (string key in _order)
            {
                if (!_chunks.TryGetValue(key, out var chunk) || chunk.Cancelled || chunk.Phase == Phase.Live || chunk.Phase == Phase.Staged) continue;
                foreach (var dependency in chunk.Dependencies)
                    if (dependency.Phase == Phase.Reserved) { BeginBundle(null, dependency); return; }
                bool ready = true;
                foreach (var dependency in chunk.Dependencies)
                {
                    if (dependency.Failed || dependency.Phase != Phase.BundleReady) { ready = false; continue; }
                    // One existing native ticket, one typed resource request at a time. The frozen bundle
                    // descriptor owns each resource once; all borrowers share these exact native objects.
                    if (dependency.Spec.MeshResources != null)
                        foreach (var resource in dependency.Spec.MeshResources)
                            if (!dependency.Meshes.ContainsKey(resource.Key)) { BeginSharedMesh(dependency, resource); return; }
                    if (dependency.Spec.MaterialResources != null)
                        foreach (var resource in dependency.Spec.MaterialResources)
                            if (!dependency.Materials.ContainsKey(resource.Key)) { BeginSharedMaterial(dependency, resource); return; }
                }
                if (!ready) continue;
                if (chunk.Phase == Phase.Reserved) { BeginBundle(chunk, null); return; }
                if (chunk.Phase == Phase.BundleReady) { BeginAsset(chunk); return; }
                if (chunk.Phase == Phase.PrefabReady && _globalLastInstantiationFrame != Time.frameCount)
                {
                    try
                    {
                        _globalLastInstantiationFrame = Time.frameCount; LastInstantiationFrame = Time.frameCount;
                        if (_visibilityOwner != null && !Current(chunk)) { Cancel(chunk); return; }
                        chunk.Instance = Object.Instantiate(chunk.Prefab, _visibilityOwner == null ? _parent : Staging(), false);
                        TotalInstantiations++;
                        if (_visibilityOwner == null)
                        {
                            chunk.Phase = Phase.Live; PendingCount--; LiveCount++;
                            LiveRawGeometryBytes += chunk.Spec.RawGeometryBytes; _issues.Remove(key);
                        }
                        else
                        {
                            if (!chunk.Instance.activeSelf) throw new InvalidOperationException("Visibility-owned prepared prefab must have an authored active root.");
                            chunk.Instance.SetActive(false); chunk.Phase = Phase.Staged;
                            _visibilityOwner.PrepareInactive(key, chunk.Instance, chunk.Generation);
                            if (!Current(chunk) || chunk.Instance == null) { Cancel(chunk); return; }
                            if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Spec)) ValidateSharedExactMarker(chunk.Instance);
                            if (chunk.Instance.activeSelf || chunk.Instance.activeInHierarchy || chunk.Instance.transform.parent != _staging.transform)
                                throw new InvalidOperationException("Visibility preparation changed the inactive staging boundary.");
                            _issues.Remove(key);
                        }
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(chunk, error); }
                    return;
                }
            }
        }
        void BeginBundle(Chunk chunk, Shared shared)
        {
            var spec = chunk == null ? shared.Spec : chunk.Spec.Bundle;
            var pending = new Native { Owner = this, Chunk = chunk, Shared = shared }; _native = pending;
            if (chunk != null) chunk.Phase = Phase.LoadingBundle; else shared.Phase = Phase.LoadingBundle;
            string path = _root + "/" + spec.File;
            try
            {
                if (path.Contains("://"))
                {
                    var request = UnityWebRequestAssetBundle.GetAssetBundle(path, spec.Crc); pending.Web = request; request.timeout = 30;
                    request.SendWebRequest().completed += _ =>
                    {
                        AssetBundle bundle = null; Exception error = null;
                        try
                        {
                            if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error);
                            bundle = DownloadHandlerAssetBundle.GetContent(request);
                        }
                        catch (Exception problem) when (!(problem is OutOfMemoryException)) { error = problem; }
                        finally { pending.Web = null; request.Dispose(); }
                        BundleFinished(pending, bundle, error);
                    };
                }
                else
                {
                    var request = AssetBundle.LoadFromFileAsync(path, spec.Crc);
                    request.completed += _ => BundleFinished(pending, request.assetBundle, null);
                }
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { pending.Web?.Dispose(); pending.Web = null; BundleFinished(pending, null, error); }
        }
        void FinishNative(Native pending)
        {
            if (!ReferenceEquals(_native, pending)) throw new InvalidOperationException("Prepared native operation ownership changed.");
            _native = null;
        }
        void BundleFinished(Native pending, AssetBundle bundle, Exception error)
        {
            FinishNative(pending); if (bundle != null) TotalBundleOpens++;
            if (pending.Chunk != null)
            {
                var chunk = pending.Chunk; chunk.Bundle = bundle; chunk.Phase = Phase.BundleReady;
                if (chunk.Cancelled || _disposed) Cancel(chunk);
                else if (error != null || bundle == null) Fail(chunk, error ?? new IOException("Prepared chunk bundle did not load."));
            }
            else
            {
                var shared = pending.Shared; shared.Bundle = bundle; shared.Phase = Phase.BundleReady;
                if (error != null || bundle == null)
                {
                    shared.Failed = true; // Reject every new borrower before victim callbacks/retirement can reenter admission.
                    _victims.Clear(); foreach (var chunk in _chunks.Values)
                        if (!chunk.Cancelled && !_disposed && Array.IndexOf(chunk.Dependencies, shared) >= 0) _victims.Add(chunk);
                    var victims = _victims.ToArray(); _victims.Clear();
                    foreach (var chunk in victims) Fail(chunk, error ?? new IOException("Prepared shared bundle did not load."));
                }
                if (shared.References == 0) RetireShared(shared);
            }
        }
        void BeginAsset(Chunk chunk)
        {
            var pending = new Native { Owner = this, Chunk = chunk, Asset = true }; _native = pending; chunk.Phase = Phase.LoadingAsset;
            try
            {
                var request = chunk.Bundle.LoadAssetAsync<GameObject>(chunk.Spec.AssetName);
                request.completed += _ =>
                {
                    FinishNative(pending); chunk.Phase = Phase.PrefabReady;
                    if (chunk.Cancelled || _disposed) { Cancel(chunk); return; }
                    try
                    {
                        chunk.Prefab = request.asset as GameObject;
                        if (chunk.Prefab == null) throw new IOException("Prepared chunk prefab is missing.");
                        ValidatePrefab(chunk);
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { Fail(chunk, error); }
                };
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { FinishNative(pending); chunk.Phase = Phase.PrefabReady; Fail(chunk, error); }
        }
        static void ValidatePrefab(Chunk chunk)
        {
            if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Spec))
            {
                ValidateSharedExactMarker(chunk.Prefab); return;
            }
            if (RoaWorldMapPreparedRenderCatalog.IsFarContainer(chunk.Spec)) { ValidateFarPrefab(chunk); return; }
            var filters = chunk.Prefab.GetComponentsInChildren<MeshFilter>(true);
            var renderers = chunk.Prefab.GetComponentsInChildren<MeshRenderer>(true);
            if (filters.Length != 1 || renderers.Length != 1 || filters[0].gameObject != renderers[0].gameObject
                || filters[0].sharedMesh == null || filters[0].sharedMesh.isReadable
                || renderers[0].sharedMaterials.Length != 1 || renderers[0].sharedMaterial == null
                || chunk.Prefab.GetComponentsInChildren<MonoBehaviour>(true).Length != 0
                || chunk.Prefab.GetComponentsInChildren<Collider>(true).Length != 0)
                throw new InvalidOperationException("Prepared prefab must be one non-readable exact render leaf without gameplay components"
                    + "; filters=" + filters.Length + "; renderers=" + renderers.Length
                    + "; readable=" + (filters.Length == 1 && filters[0].sharedMesh != null ? filters[0].sharedMesh.isReadable.ToString() : "no-mesh") + ".");
            Mesh mesh = filters[0].sharedMesh; long bytes = 0;
            for (int i = 0; i < mesh.vertexBufferCount; i++) bytes = checked(bytes + (long)mesh.vertexCount * mesh.GetVertexBufferStride(i));
            long indices = 0; for (int i = 0; i < mesh.subMeshCount; i++) indices = checked(indices + (long)mesh.GetIndexCount(i));
            bytes = checked(bytes + indices * (mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2L : 4L));
            if (bytes != chunk.Spec.RawGeometryBytes || bytes > RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes)
                throw new InvalidOperationException("Prepared native geometry differs from its published raw reservation"
                    + "; actualRawBytes=" + bytes + "; expectedRawBytes=" + chunk.Spec.RawGeometryBytes
                    + "; vertices=" + mesh.vertexCount + "; vertexBuffers=" + mesh.vertexBufferCount
                    + "; indices=" + indices + "; indexFormat=" + mesh.indexFormat + ".");
        }
        void BeginSharedMesh(Shared shared, RoaWorldMapPreparedRenderCatalog.SharedMeshResource resource)
        {
            var pending = new Native { Owner = this, Shared = shared, Asset = true };
            _native = pending; shared.Phase = Phase.LoadingAsset;
            try
            {
                var request = shared.Bundle.LoadAssetAsync<Mesh>(resource.AssetName);
                request.completed += _ =>
                {
                    FinishNative(pending); shared.Phase = Phase.BundleReady;
                    Exception failure = null;
                    try
                    {
                        var mesh = request.asset as Mesh; ValidateSharedMesh(resource, mesh);
                        shared.Meshes.Add(resource.Key, mesh); TotalSharedMeshLoads++;
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { failure = error; }
                    if (failure != null) FailSharedResources(shared, failure);
                    if (shared.References == 0) RetireShared(shared);
                };
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { FinishNative(pending); shared.Phase = Phase.BundleReady; FailSharedResources(shared, error); }
        }
        void BeginSharedMaterial(Shared shared, RoaWorldMapPreparedRenderCatalog.SharedMaterialResource resource)
        {
            var pending = new Native { Owner = this, Shared = shared, Asset = true };
            _native = pending; shared.Phase = Phase.LoadingAsset;
            try
            {
                var request = shared.Bundle.LoadAssetAsync<Material>(resource.AssetName);
                request.completed += _ =>
                {
                    FinishNative(pending); shared.Phase = Phase.BundleReady;
                    Exception failure = null;
                    try
                    {
                        var material = request.asset as Material; ValidateSharedMaterial(resource, material);
                        shared.Materials.Add(resource.Key, material); TotalSharedMaterialLoads++;
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { failure = error; }
                    if (failure != null) FailSharedResources(shared, failure);
                    if (shared.References == 0) RetireShared(shared);
                };
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { FinishNative(pending); shared.Phase = Phase.BundleReady; FailSharedResources(shared, error); }
        }
        void FailSharedResources(Shared shared, Exception error)
        {
            shared.Failed = true;
            // Detach before Fail/Cancel invokes an owner that can reenter Clear/selection.
            var victims = new List<Chunk>();
            foreach (var chunk in _chunks.Values)
                if (!chunk.Cancelled && Array.IndexOf(chunk.Dependencies, shared) >= 0) victims.Add(chunk);
            foreach (var chunk in victims) Fail(chunk, error);
            if (shared.References == 0) RetireShared(shared);
        }
        static bool SharedBoundsMatch(Bounds actual, int[] bits)
        {
            if (bits == null || bits.Length != 6) return false;
            for (int axis = 0; axis < 3; axis++)
                if (BitConverter.SingleToInt32Bits(actual.center[axis]) != bits[axis]
                    || BitConverter.SingleToInt32Bits(actual.extents[axis]) != bits[axis + 3]) return false;
            return true;
        }
        static void ValidateSharedMesh(RoaWorldMapPreparedRenderCatalog.SharedMeshResource spec, Mesh mesh)
        {
            if (spec == null || spec.VertexStrides == null || mesh == null || mesh.isReadable != spec.CpuReadable
                || mesh.subMeshCount != 1 || mesh.vertexCount != spec.VertexCount
                || mesh.vertexBufferCount != spec.VertexStrides.Length || spec.IndexStart != 0
                || (mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4) != spec.IndexElementBytes
                || mesh.GetIndexCount(0) != (ulong)spec.IndexCount || mesh.GetTopology(0) != MeshTopology.Triangles)
                throw new InvalidOperationException("Shared exact Mesh native descriptor/readability differs.");
            var sub = mesh.GetSubMesh(0);
            if (sub.indexStart != spec.IndexStart || sub.indexCount != spec.IndexCount || sub.baseVertex != spec.BaseVertex
                || sub.firstVertex != spec.FirstVertex || sub.vertexCount != spec.SubMeshVertexCount
                || !SharedBoundsMatch(mesh.bounds, spec.BoundsBits) || !SharedBoundsMatch(sub.bounds, spec.SubMeshBoundsBits))
                throw new InvalidOperationException("Shared exact Mesh index translation/base vertex/range/bounds differs.");
            long raw = checked((long)spec.IndexCount * spec.IndexElementBytes);
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
            {
                int stride = mesh.GetVertexBufferStride(stream);
                if (stride != spec.VertexStrides[stream]) throw new InvalidOperationException("Shared exact Mesh vertex stride differs.");
                raw = checked(raw + (long)mesh.vertexCount * stride);
            }
            if (raw != spec.RawGeometryBytes) throw new InvalidOperationException("Shared exact Mesh native byte count differs.");
            // Source/index bytes and shader variants are independently target-qualified by publication.
            // Descriptor validation never makes a readable copy, changes a Mesh or loads a source model.
        }
        static void ValidateSharedMaterial(RoaWorldMapPreparedRenderCatalog.SharedMaterialResource spec, Material material)
        {
            if (spec == null || material == null || material.shader == null || !material.shader.isSupported
                || !material.enableInstancing || material.shader.name != spec.ShaderName
                || material.renderQueue != spec.RenderQueue || material.passCount != spec.ShaderPassCount)
                throw new InvalidOperationException("Shared exact Material native shader/instancing/queue/pass state differs.");
            if (spec.TargetProfile != null) RoaWorldMapPreparedRenderCatalog.ValidateLoadedMaterialTargetProfile(spec, material);
            // Borrow exactly the loaded native Material. No clone, keyword/instancing setter or fallback shader.
            // Catalog production admission binds NativeVariantAcceptanceSHA256; staging may not claim it.
        }
        static void ValidateSharedExactMarker(GameObject marker)
        {
            if (marker == null || !OnlyTransform(marker) || marker.transform.childCount != 0)
                throw new InvalidOperationException("Shared exact payload must remain a Transform-only marker without children or native render references.");
        }
        static bool OnlyTransform(GameObject value)
        {
            var components = value.GetComponents<Component>();
            return components.Length == 1 && components[0] != null && components[0].GetType() == typeof(Transform);
        }
        static long FarRawBytes(Mesh mesh)
        {
            if (mesh == null || mesh.isReadable || mesh.subMeshCount != 1)
                throw new InvalidOperationException("Far leaf mesh is missing, readable or not single-submesh.");
            long bytes = 0;
            for (int i = 0; i < mesh.vertexBufferCount; i++) bytes = checked(bytes + (long)mesh.vertexCount * mesh.GetVertexBufferStride(i));
            return checked(bytes + (long)mesh.GetIndexCount(0) * (mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4));
        }
        static void ValidateFarPrefab(Chunk chunk)
        {
            var root = chunk.Prefab.transform; var leaves = chunk.Spec.FarLeaves;
            if (!OnlyTransform(root.gameObject) || root.childCount != leaves.Length)
                throw new InvalidOperationException("Far container root/declared leaf count differs.");
            var children = new Dictionary<string, Transform>(StringComparer.Ordinal);
            for (int i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (children.ContainsKey(child.name)) throw new InvalidOperationException("Far container has duplicate native child names.");
                children.Add(child.name, child);
            }
            long raw = 0;
            foreach (var leaf in leaves)
            {
                if (!children.TryGetValue(leaf.ChildName, out var at) || !OnlyTransform(at.gameObject))
                    throw new InvalidOperationException("Far container named transform group is missing or has components.");
                while (at.childCount == 1)
                {
                    if (!OnlyTransform(at.gameObject)) throw new InvalidOperationException("Far ancestry has extra components.");
                    at = at.GetChild(0);
                }
                var components = at.GetComponents<Component>();
                var filter = at.GetComponent<MeshFilter>(); var renderer = at.GetComponent<MeshRenderer>();
                if (at.childCount != 0 || components.Length != 3 || filter == null || renderer == null
                    || components[0] == null || components[1] == null || components[2] == null
                    || renderer.additionalVertexStreams != null || renderer.enlightenVertexStream != null
                    || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial == null)
                    throw new InvalidOperationException("Far ancestry must end in exactly one render leaf without branches/extras.");
                long bytes = FarRawBytes(filter.sharedMesh);
                if (bytes != leaf.RawGeometryBytes) throw new InvalidOperationException("Far native leaf raw bytes differ from publication.");
                raw = checked(raw + bytes);
            }
            if (raw != chunk.Spec.RawGeometryBytes || raw > RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes)
                throw new InvalidOperationException("Far native summed geometry differs from its publication.");
        }
        void Fail(Chunk chunk, Exception error)
        { _admissionWaits.Remove(chunk.Spec.Key); _issues[chunk.Spec.Key] = "failed: " + error.GetType().Name + ": " + error.Message; _failed.Add(chunk.Spec.Key); Cancel(chunk); }
        void Cancel(Chunk chunk)
        {
            if (chunk.Phase == Phase.Closed) return;
            chunk.Cancelled = true;
            if (chunk.RetireQueued) return;
            chunk.RetireQueued = true;
            QueueRetirement(() => RetireChunk(chunk));
            // A reentrant/failed explicit commit cannot return with a newly published stale near waiting for next Update.
            if (chunk.VisibilityPublished && !_pumpingRetirement) RetireChunk(chunk);
        }
        bool RetireChunk(Chunk chunk)
        {
            if (chunk.CommitInProgress || chunk.RetiringInProgress) return false;
            chunk.RetiringInProgress = true;
            try { return RetireChunkCore(chunk); }
            finally { chunk.RetiringInProgress = false; }
        }
        bool RetireChunkCore(Chunk chunk)
        {
            if (chunk.Phase == Phase.Closed) return true;
            if (_native?.Chunk == chunk) return false; // File/asset integration cannot be cancelled safely.
            if (chunk.Phase != Phase.Destroying && chunk.Phase != Phase.Retiring)
            {
                // SharedExact companions may have registered an inactive group during PrepareInactive.
                // Even a failed/cancelled precommit must retire that group before its borrowed resources.
                // Fence owners also bind inactive ordinary payloads. Cancelled staging
                // must release those bindings before destroying their renderers.
                // Other owners preserve the legacy published-only callback contract.
                if (chunk.Instance != null && (chunk.VisibilityPublished || RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Spec)
                    || _visibilityOwner is IVisibilityRetirementFence))
                {
                    try
                    {
                        if (_visibilityOwner is IVisibilityRetirementFence fence
                            && !fence.CanRetire(chunk.Spec.Key, chunk.Instance, chunk.Generation)) return false;
                        _visibilityOwner.BeforeRetire(chunk.Spec.Key, chunk.Instance, chunk.Generation);
                    }
                    catch (Exception error) when (!(error is OutOfMemoryException))
                    { _admissionWaits.Remove(chunk.Spec.Key); _issues[chunk.Spec.Key] = "blocked: visibility owner must restore fallback before retirement: " + error.Message; return false; }
                    chunk.VisibilityPublished = false;
                }
                if (chunk.Phase == Phase.Live)
                { LiveCount--; LiveRawGeometryBytes -= chunk.Spec.RawGeometryBytes; }
                else PendingCount--;
                RetiringCount++; chunk.Phase = Phase.Destroying;
                if (chunk.Instance != null) DestroyOwned(chunk.Instance);
            }
            // In a player Destroy completes at end of frame. Never unload a referenced prefab/material/mesh first.
            if (chunk.Instance != null || chunk.Phase == Phase.Retiring || GlobalNativeOperations != 0) return false;
            chunk.Prefab = null; chunk.Phase = Phase.Retiring;
            Unload(chunk.Bundle, () =>
            {
                chunk.Bundle = null; chunk.Instance = null; chunk.Phase = Phase.Closed; RetiringCount--;
                _chunks.Remove(chunk.Spec.Key); Drop(chunk.Spec.Bundle); Release(chunk.Spec.NativeReservationBytes);
                if (_disposed && _chunks.Count == 0 && _staging != null) { DestroyOwned(_staging); _staging = null; }
                foreach (var dependency in chunk.Dependencies)
                { if (--dependency.References < 0) throw new InvalidOperationException("Prepared shared dependency underflow."); if (dependency.References == 0) RetireShared(dependency); }
            });
            return chunk.Phase == Phase.Closed;
        }
        void RetireShared(Shared shared)
        {
            if (shared.RetireQueued || shared.Phase == Phase.Closed) return;
            shared.RetireQueued = true;
            QueueRetirement(() =>
            {
                if (shared.Phase == Phase.Closed) return true;
                if (_native?.Shared == shared || shared.References != 0 || shared.Phase == Phase.Retiring || GlobalNativeOperations != 0) return false;
                shared.Phase = Phase.Retiring;
                Unload(shared.Bundle, () =>
                {
                    // These borrowed native objects remain addressable until actual bundle unload completes.
                    // A failed BeforeRetire keeps the chunk reference count, so active draws cannot reach this clear.
                    shared.Meshes.Clear(); shared.Materials.Clear();
                    shared.Bundle = null; shared.Phase = Phase.Closed; _shared.Remove(shared.Spec.Key); Drop(shared.Spec); Release(shared.Spec.NativeReservationBytes);
                });
                return shared.Phase == Phase.Closed;
            });
        }
        void Unload(AssetBundle bundle, Action complete)
        {
            if (bundle == null) { complete(); return; }
            _unloads++; TotalBundleUnloads++;
            var operation = bundle.UnloadAsync(true);
            operation.completed += _ => { _unloads--; complete(); };
        }
        static void DestroyOwned(Object instance)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(instance); return; }
#endif
            Object.Destroy(instance);
        }
        internal static void QueueCompanionRetirement(Func<bool> job)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            QueueRetirement(job);
        }
        static void QueueRetirement(Func<bool> job)
        {
            Retirement.Add(job);
            if (_driver != null) return;
            var gameObject = new GameObject("Prepared map native retirement") { hideFlags = HideFlags.HideAndDontSave };
            if (Application.isPlaying) Object.DontDestroyOnLoad(gameObject);
            _driver = gameObject.AddComponent<RoaWorldMapPreparedRenderRetirementPump>();
        }
        internal static void PumpRetirements()
        {
            if (_pumpingRetirement) return;
            _pumpingRetirement = true;
            try { for (int i = Retirement.Count - 1; i >= 0; i--) if (Retirement[i]()) Retirement.RemoveAt(i); }
            finally { _pumpingRetirement = false; }
            if (Retirement.Count == 0 && _driver != null) { var owned = _driver.gameObject; _driver = null; DestroyOwned(owned); }
        }
#if UNITY_EDITOR
        public static void PumpNativeRetirementsForProbe() => PumpRetirements();
        public static int LastInstantiationFrameForProbe => _globalLastInstantiationFrame;
        public string[] DescribeStatesForProbe()
        {
            var rows = new List<string>();
            foreach (var value in _chunks.Values) rows.Add("chunk=" + value.Spec.Key + "; phase=" + value.Phase
                + "; cancelled=" + value.Cancelled + "; prefab=" + (value.Prefab != null) + "; instance=" + (value.Instance != null));
            foreach (var value in _shared.Values) rows.Add("shared=" + value.Spec.Key + "; phase=" + value.Phase
                + "; references=" + value.References + "; retireQueued=" + value.RetireQueued + "; bundle=" + (value.Bundle != null));
            rows.Sort(StringComparer.Ordinal); return rows.ToArray();
        }
#endif
        public void Clear()
        {
            _visible.Clear(); _retained.Clear(); _order.Clear(); _priority.Clear(); _issues.Clear(); _admissionWaits.Clear(); _failed.Clear();
            _victims.Clear(); foreach (var chunk in _chunks.Values) _victims.Add(chunk);
            CancelVictims();
            if (_native?.Owner == this) _native.Web?.Abort();
            PumpRetirements();
        }
        public void Dispose() { if (_disposed) return; _disposed = true; Clear(); if (_chunks.Count == 0 && _staging != null) { DestroyOwned(_staging); _staging = null; } }
    }

    [ExecuteAlways]
    internal sealed class RoaWorldMapPreparedRenderRetirementPump : MonoBehaviour
    {
        void Update() => RoaWorldMapPreparedRenderCache.PumpRetirements();
    }
}
