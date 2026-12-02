using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldMap3D
    {
        public string LastStaticOverlayIssue { get; private set; }
        public int StaticOverlayBuildCount { get; private set; }
        private StaticOverlaySources _staticOverlaySources;
        private RoaWorldMapStaticOverlay _staticOverlay;
        private bool _staticOverlayLoadAttempted;
        private string _zoneOverlaySignature;
        private readonly Dictionary<long, RoaWorldMapStaticOverlay.Cell> _staticOverlayCells = new Dictionary<long, RoaWorldMapStaticOverlay.Cell>();
#if UNITY_EDITOR
        private bool _staticOverlayProbe;
        /// <summary>Explicit Edit-mode test scope; never enables transient fixtures in a player.</summary>
        public void SetStaticOverlayForProbe(RoaWorldMapStaticOverlay asset)
        {
            if (Application.isPlaying) throw new InvalidOperationException("Static overlay fixture injection is Edit-mode only.");
            _staticOverlayProbe = asset != null; _staticOverlay = asset; _staticOverlayLoadAttempted = asset != null;
            _staticOverlayCells.Clear(); LastStaticOverlayIssue = null; _zoneOverlaySignature = null;
        }
#endif
        private void CaptureStaticOverlaySources()
        {
            _staticOverlaySources = new StaticOverlaySources(this);
            _staticOverlay = null; _staticOverlayLoadAttempted = false; _staticOverlayCells.Clear();
        }
        private IEnumerator LoadStaticOverlay(OverlayBuildBudget budget)
        {
            if (_staticOverlayLoadAttempted) yield break;
            _staticOverlayLoadAttempted = true;
            var request = Resources.LoadAsync<RoaWorldMapStaticOverlay>(RoaWorldMapStaticOverlay.ResourcePrefix + RoaWorldMapStaticOverlay.Role(_mobile));
            while (!request.isDone)
            {
                if (budget.Cancelled) { _staticOverlayLoadAttempted = false; yield break; }
                yield return null;
            }
            if (budget.Cancelled) { _staticOverlayLoadAttempted = false; yield break; }
            _staticOverlay = request.asset as RoaWorldMapStaticOverlay;
        }
        private bool StaticOverlayReady(ICollection<JObject> zones, float zoneKm)
        {
            if (_staticOverlay == null) { LastStaticOverlayIssue = "No saved static overlay; using exact incremental sampling."; return false; }
            if (!_staticOverlay.Validate(out string issue)) { LastStaticOverlayIssue = issue; return false; }
            if (_staticOverlay.Mobile != _mobile || !RoaWorldMapStaticOverlay.BitsEqual(_staticOverlay.WorldWidth, _widthKm)
                || !RoaWorldMapStaticOverlay.BitsEqual(_staticOverlay.WorldHeight, _heightKm)
                || !RoaWorldMapStaticOverlay.BitsEqual(_staticOverlay.ZoneKm, zoneKm))
            { LastStaticOverlayIssue = "Static overlay role or dimensions changed."; return false; }
            bool probe = false;
#if UNITY_EDITOR
            probe = _staticOverlayProbe;
#endif
            if (_staticOverlaySources == null || !_staticOverlaySources.TryFingerprint(this, probe, out string fingerprint)
                || fingerprint != _staticOverlay.SourceFingerprint)
            { LastStaticOverlayIssue = "Static overlay height-source identity/order/transform changed."; return false; }
            _staticOverlayCells.Clear();
            foreach (var cell in _staticOverlay.Cells) _staticOverlayCells.Add(RoaWorldMapStaticOverlay.CellKey(cell.Col, cell.Row), cell);
            foreach (var zone in zones)
            {
                int col = RoaWorldMapRoute.Col(zone), row = RoaWorldMapRoute.Row(zone);
                if (col < 0 || row < 0 || col >= 1000 || row >= 1000
                    || !_staticOverlayCells.ContainsKey(RoaWorldMapStaticOverlay.CellKey(col, row)))
                { LastStaticOverlayIssue = "Requested cell has no saved static overlay."; return false; }
            }
            LastStaticOverlayIssue = null; return true;
        }
        private void AppendStaticBlock(MeshBuilder destination, RoaWorldMapStaticOverlay.Block block, Color color)
        {
            int first = destination.Vertices.Count;
            for (int i = 0; i < block.VertexCount; i++)
            { destination.Vertices.Add(_staticOverlay.Vertices[block.VertexStart + i]); destination.Colors.Add(color); }
            for (int i = 0; i < block.IndexCount; i++) destination.Triangles.Add(first + _staticOverlay.Indices[block.IndexStart + i]);
        }
        private void AppendStaticCell(JObject zone, Dictionary<int, JObject> cells, float zoneKm, Func<string, Color> colorOf,
            MeshBuilder fill, MeshBuilder lines)
        {
            int col = RoaWorldMapRoute.Col(zone), row = RoaWorldMapRoute.Row(zone);
            var cell = _staticOverlayCells[RoaWorldMapStaticOverlay.CellKey(col, row)];
            Color color = colorOf(zone["mode"]?.ToString());
            AppendStaticBlock(fill, cell.Fill, new Color(color.r, color.g, color.b, FillTint.a));
            StaticEdge(0, 'n'); StaticEdge(1, 'w');
            if (!cells.ContainsKey((col + 1) * 1000 + row)) StaticEdge(2, 'e');
            if (!cells.ContainsKey(col * 1000 + row + 1)) StaticEdge(3, 's');
            void StaticEdge(int slot, char side)
            {
                RoaWorldMapRoute.Step(col, row, side, out int nc, out int nr);
                bool open = RoaWorldMapRoute.IsOpen(zone, side) && cells.ContainsKey(nc * 1000 + nr);
                AppendStaticBlock(lines, open ? cell.Open[slot] : cell.Closed[slot], LineColor);
            }
        }
        // Keep the current visible overlay until its replacement is complete.
        // Release only this overlay's owned resources; routes/highlights stay live.
        private void PublishZoneOverlay(MeshBuilder fill, MeshBuilder lines)
        {
            GameObject previous = _zonesView;
            var next = new GameObject("WorldMapZones"); next.layer = MapLayer; next.transform.SetParent(_root, false);
            try { AddMesh(next.transform, "Fill", fill, 3001); AddMesh(next.transform, "Borders", lines, 3002); }
            catch { ReleaseZoneOverlay(next); throw; }
            _zonesView = next; ReleaseZoneOverlay(previous);
        }
        private void ReleaseZoneOverlay(GameObject view)
        {
            if (view == null) return;
            foreach (var filter in view.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh != null && _meshes.Remove(mesh)) Discard(mesh);
            }
            foreach (var renderer in view.GetComponentsInChildren<MeshRenderer>(true))
                foreach (Material material in renderer.sharedMaterials)
                    if (material != null && _materials.Remove(material)) Discard(material);
            Discard(view);
        }
        /// <summary>Rebuild current colors/gate choices from authoritative data without dropping the previous view.</summary>
        public IEnumerator RefreshZonesIncrementally(ICollection<JObject> zones, float zoneKm, Func<string, Color> colorOf)
        {
            if (_root == null || zones == null) yield break;
            int request = ++_zonesBuildGeneration;
            while (IsBuildingZones) yield return null;
            if (request != _zonesBuildGeneration) yield break;
            if (ZoneOverlaySignature(zones, zoneKm, colorOf) == _zoneOverlaySignature
                && _staticOverlaySources != null && _staticOverlaySources.Matches(this)) yield break;
            yield return BuildZoneOverlay(zones, zoneKm, colorOf);
        }
        private string ZoneOverlaySignature(ICollection<JObject> zones, float zoneKm, Func<string, Color> colorOf)
        {
            var key = new StringBuilder(BitConverter.SingleToInt32Bits(zoneKm).ToString("x8", CultureInfo.InvariantCulture));
            key.Append(':').Append(BitConverter.SingleToInt32Bits(_widthKm).ToString("x8", CultureInfo.InvariantCulture));
            key.Append(':').Append(BitConverter.SingleToInt32Bits(_heightKm).ToString("x8", CultureInfo.InvariantCulture));
            foreach (var zone in zones)
            {
                key.Append('|').Append(RoaWorldMapRoute.Col(zone)).Append(',').Append(RoaWorldMapRoute.Row(zone));
                string mode = zone["mode"]?.ToString() ?? string.Empty, gates = zone["gates"]?.ToString() ?? string.Empty;
                key.Append(':').Append(mode.Length).Append(':').Append(mode).Append(':').Append(gates.Length).Append(':').Append(gates);
                Color color = colorOf(mode);
                key.Append(':').Append(BitConverter.SingleToInt32Bits(color.r).ToString("x8", CultureInfo.InvariantCulture));
                key.Append(':').Append(BitConverter.SingleToInt32Bits(color.g).ToString("x8", CultureInfo.InvariantCulture));
                key.Append(':').Append(BitConverter.SingleToInt32Bits(color.b).ToString("x8", CultureInfo.InvariantCulture));
            }
            return key.ToString();
        }

        private sealed class StaticOverlaySources
        {
            readonly Transform _root;
            readonly RoaWorldMapSectorAppearance[] _sectors;
            readonly Sector[] _saved;
            readonly RoaWorldExteriorSurface _exterior;
            readonly Mesh _exteriorMesh;
            readonly string _exteriorName;
            readonly bool _exteriorPacked;
            readonly RoaGlobalMapRelief _relief;
            readonly float[] _reliefHeights;
            readonly float[] _reliefValues;
            readonly int _sx, _sy;
            readonly float _rw, _rh;
            readonly bool _mobile;
            string _fingerprint; int _revision = -1, _packedRevision = -1; bool _probe;
            sealed class Sector
            {
                public RoaWorldMapSectorAppearance Owner; public Mesh Ground; public Mesh[] Covers;
                public Vector2 Min, Max; public Vector3 Position, Scale; public Quaternion Rotation;
                public int HeightSide; public float[] Heights, FallbackValues; public string Name;
                public bool Packed; public RoaWorldMapPackedHeightMetadataBinding Metadata;
            }
            public StaticOverlaySources(RoaWorldMap3D owner)
            {
                _root = owner._root; _mobile = owner._mobile;
                _sectors = owner._sectorAppearances == null ? Array.Empty<RoaWorldMapSectorAppearance>() : (RoaWorldMapSectorAppearance[])owner._sectorAppearances.Clone();
                _saved = new Sector[_sectors.Length];
                for (int i = 0; i < _sectors.Length; i++)
                {
                    var s = _sectors[i]; if (s == null) continue;
                    _saved[i] = new Sector { Owner = s, Name = s.name, Ground = _mobile ? s.MobileGround : s.DesktopGround,
                        Covers = s.SurfaceCovers == null ? Array.Empty<Mesh>() : (Mesh[])s.SurfaceCovers.Clone(),
                        Packed = s.PackedHeights, Metadata = s.PackedMetadata, Min = s.MapMin, Max = s.MapMax, Position = s.transform.localPosition,
                        Rotation = s.transform.localRotation, Scale = s.transform.localScale, HeightSide = s.HeightSide, Heights = s.Heights };
                    if (_saved[i].Ground == null && _saved[i].Metadata == null && s.Heights != null) _saved[i].FallbackValues = (float[])s.Heights.Clone();
                }
                _exterior = owner._exteriorSurface;
                _exteriorName = _exterior == null ? null : _exterior.name;
                _exteriorPacked = _exterior != null && _exterior.PackedHeights;
                _exteriorMesh = _exterior == null ? null : _mobile ? _exterior.MobileMesh : _exterior.DesktopMesh;
                _relief = owner._relief; _reliefHeights = _relief == null ? null : _relief.Heights;
                _reliefValues = _reliefHeights == null ? null : (float[])_reliefHeights.Clone();
                if (_relief != null) { _sx = _relief.SamplesX; _sy = _relief.SamplesY; _rw = _relief.WidthPoints; _rh = _relief.HeightPoints; }
            }
            static bool Same(float a, float b) => RoaWorldMapStaticOverlay.BitsEqual(a, b);
            static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);
            static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);
            static bool Same(Quaternion a, Quaternion b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z) && Same(a.w, b.w);
            static bool Same(float[] a, float[] b)
            {
                if (a == null || b == null) return a == null && b == null;
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (!Same(a[i], b[i])) return false;
                return true;
            }
            public bool Matches(RoaWorldMap3D owner)
            {
                if (_root == null || owner._root != _root || owner._mobile != _mobile || owner._relief != _relief
                    || owner._exteriorSurface != _exterior || owner._sectorAppearances == null || owner._sectorAppearances.Length != _sectors.Length) return false;
                var authored = _root.GetComponent<RoaUnityGlobalMapScene>();
                var current = authored != null && authored.SectorAppearances != null && authored.SectorAppearances.Length > 0
                    ? authored.SectorAppearances : _root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                if (current.Length != _sectors.Length) return false;
                for (int i = 0; i < _sectors.Length; i++)
                {
                    if (current[i] != _sectors[i] || owner._sectorAppearances[i] != _sectors[i]) return false;
                    Sector before = _saved[i]; if (before == null) { if (_sectors[i] != null) return false; continue; }
                    var s = before.Owner;
                    if (s == null || s.name != before.Name || s.PackedHeights != before.Packed || !ReferenceEquals(s.PackedMetadata, before.Metadata) || (_mobile ? s.MobileGround : s.DesktopGround) != before.Ground
                        || !Same(s.MapMin, before.Min) || !Same(s.MapMax, before.Max)
                        || !Same(s.transform.localPosition, before.Position) || !Same(s.transform.localRotation, before.Rotation)
                        || !Same(s.transform.localScale, before.Scale) || s.HeightSide != before.HeightSide || !ReferenceEquals(s.Heights, before.Heights)) return false;
                    if (before.Ground == null && before.Metadata == null && !Same(s.Heights, before.FallbackValues)) return false;
                    if ((s.SurfaceCovers == null ? 0 : s.SurfaceCovers.Length) != before.Covers.Length) return false;
                    for (int j = 0; j < before.Covers.Length; j++) if (s.SurfaceCovers[j] != before.Covers[j]) return false;
                }
                if (_root.GetComponentInChildren<RoaWorldExteriorSurface>(true) != _exterior
                    || (_exterior != null && (_exterior.name != _exteriorName || _exterior.PackedHeights != _exteriorPacked || (_mobile ? _exterior.MobileMesh : _exterior.DesktopMesh) != _exteriorMesh))) return false;
                if (_relief != null && (_relief.SamplesX != _sx || _relief.SamplesY != _sy || !Same(_rw, _relief.WidthPoints)
                    || !Same(_rh, _relief.HeightPoints) || !ReferenceEquals(_reliefHeights, _relief.Heights) || !Same(_relief.Heights, _reliefValues))) return false;
                return true;
            }
            public bool TryFingerprint(RoaWorldMap3D owner, bool probe, out string fingerprint)
            {
                fingerprint = null; if (!Matches(owner)) return false;
                if (_fingerprint != null && _revision == RoaWorldMapHeightCatalog.Revision
                    && _packedRevision == RoaWorldMapPackedHeightCatalog.Revision && _probe == probe)
                { fingerprint = _fingerprint; return true; }
                var key = new StringBuilder("world-map-static-overlay-sources-v1|");
                void F(float value) => key.Append(unchecked((uint)BitConverter.SingleToInt32Bits(value)).ToString("x8", CultureInfo.InvariantCulture));
                void V(Vector3 v) { F(v.x); F(v.y); F(v.z); }
                void Text(string value) { key.Append(value == null ? -1 : value.Length).Append(':').Append(value).Append('|'); }
                bool Mesh(MonoBehaviour component, UnityEngine.Mesh source, string context)
                {
                    Text(context);
                    RoaWorldMapHeightCatalog.Entry metadata;
                    if (component is RoaWorldMapSectorAppearance meshless && meshless.PackedMetadata != null)
                    {
                        // Validate even an invalid reattached source before any legacy binding can be reused.
                        if (!meshless.PackedMetadata.TryGetSourceMetadata(meshless, _mobile, context, out metadata))
                        { Text(null); return true; } // Exact absent-cover slot, not a missing ground identity.
                    }
                    else if (source == null) { Text(null); return true; }
                    else
                    {
                        bool packed = component is RoaWorldMapSectorAppearance sector && sector.PackedHeights
                            || component is RoaWorldExteriorSurface exterior && exterior.PackedHeights;
                        if (packed)
                        {
                            if (!RoaWorldMapPackedHeightCatalog.TryGetForSource(component, source, context, out _, out metadata)) return false;
                        }
                        else
                        {
                            RoaWorldMapHeightCatalog.Binding binding;
#if UNITY_EDITOR
                            if (probe) binding = RoaWorldMapHeightCatalog.BindForProbe(source, context);
                            else
#endif
                            binding = RoaWorldMapHeightCatalog.Bind(component, source, context);
                            if (binding == null || !binding.Matches(source)) return false;
                            metadata = binding.Metadata;
                        }
                    }
                    Text(metadata.SourceGuid); Text(metadata.SourceLocalId.ToString(CultureInfo.InvariantCulture));
                    Text(metadata.SourceDependencyHash); Text(metadata.GeometryFingerprint); Text(metadata.Context); return true;
                }
                Text(RoaWorldMapStaticOverlay.Role(_mobile)); key.Append(_saved.Length).Append('|');
                foreach (var before in _saved)
                {
                    if (before == null) { Text(null); continue; }
                    Text(before.Name); F(before.Min.x); F(before.Min.y); F(before.Max.x); F(before.Max.y);
                    V(before.Position); V(before.Scale); F(before.Rotation.x); F(before.Rotation.y); F(before.Rotation.z); F(before.Rotation.w);
                    string Context(string role) => RoaWorldMapHeightCatalog.SectorContext(before.Name, before.Min, before.Max, role);
                    if (!Mesh(before.Owner, before.Ground, Context(_mobile ? RoaWorldMapHeightCatalog.MobileRole : RoaWorldMapHeightCatalog.DesktopRole))) return false;
                    key.Append(before.Covers.Length).Append('|');
                    for (int i = 0; i < before.Covers.Length; i++) if (!Mesh(before.Owner, before.Covers[i], Context(RoaWorldMapHeightCatalog.CoverRole(i)))) return false;
                    // The legacy null-ground fallback is also static input.
                    if (before.Ground == null && before.Metadata == null)
                    { key.Append(before.HeightSide).Append('|').Append(before.Heights == null ? -1 : before.Heights.Length).Append('|'); if (before.Heights != null) foreach (float h in before.Heights) F(h); }
                }
                if (_exterior == null) Text(null);
                else if (!Mesh(_exterior, _exteriorMesh, RoaWorldMapHeightCatalog.ExteriorContext(_exterior.name,
                    _mobile ? RoaWorldMapHeightCatalog.MobileRole : RoaWorldMapHeightCatalog.DesktopRole))) return false;
                if (_relief == null) Text(null);
                else
                {
                    key.Append(_sx).Append('|').Append(_sy).Append('|'); F(_rw); F(_rh);
                    key.Append(_reliefHeights == null ? -1 : _reliefHeights.Length).Append('|');
                    if (_reliefHeights != null) foreach (float h in _reliefHeights) F(h);
                }
                using (var sha = SHA256.Create()) fingerprint = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToString()))).Replace("-", "").ToLowerInvariant();
                _fingerprint = fingerprint; _revision = RoaWorldMapHeightCatalog.Revision;
                _packedRevision = RoaWorldMapPackedHeightCatalog.Revision; _probe = probe; return true;
            }
        }

#if UNITY_EDITOR
        /// <summary>Identity-only metadata regression seam. Does not sample or publish geometry.</summary>
        public string StaticOverlaySourceFingerprintForMetadataProbe()
        {
            if (Application.isPlaying || _root == null || _staticOverlaySources == null
                || !_staticOverlaySources.TryFingerprint(this, false, out string fingerprint))
                throw new InvalidOperationException("Owned static-overlay source identity probe cannot bind.");
            return fingerprint;
        }
        public bool StaticOverlaySourcesMatchForMetadataProbe() => !Application.isPlaying && _staticOverlaySources != null && _staticOverlaySources.Matches(this);
        public bool BakedSectorArchitectureForMetadataProbe() => !Application.isPlaying && UseBakedSectorArchitecture();
        /// <summary>Editor producer uses the exact existing draping routines, never another sampler.</summary>
        public RoaWorldMapStaticOverlay CreateStaticOverlayForAuthoring(Vector2Int[] cells, float zoneKm, bool probe)
        {
            if (Application.isPlaying || _root == null || cells == null || cells.Length == 0)
                throw new InvalidOperationException("An Edit-mode map fixture is required.");
            if (_sectorIndex == null) BuildSectorIndex();
            if (_staticOverlaySources == null) _staticOverlaySources = new StaticOverlaySources(this);
            if (!_staticOverlaySources.TryFingerprint(this, probe, out string fingerprint))
                throw new InvalidOperationException("Static overlay sources cannot bind to the published exact height catalog.");
            var asset = ScriptableObject.CreateInstance<RoaWorldMapStaticOverlay>();
            asset.WorldWidth = _widthKm; asset.WorldHeight = _heightKm; asset.ZoneKm = zoneKm; asset.Mobile = _mobile;
            asset.SourceFingerprint = fingerprint;
            var vertices = new List<Vector3>(); var indices = new List<int>(); var output = new List<RoaWorldMapStaticOverlay.Cell>();
            var all = new Dictionary<int, JObject>();
            foreach (var at in cells) all[at.x * 1000 + at.y] = new JObject { ["col"] = at.x, ["row"] = at.y };
            RoaWorldMapStaticOverlay.Block Save(MeshBuilder builder)
            {
                var block = new RoaWorldMapStaticOverlay.Block { VertexStart = vertices.Count, VertexCount = builder.Vertices.Count,
                    IndexStart = indices.Count, IndexCount = builder.Triangles.Count };
                vertices.AddRange(builder.Vertices); indices.AddRange(builder.Triangles); return block;
            }
            foreach (var at in cells)
            {
                var cell = new RoaWorldMapStaticOverlay.Cell { Col = at.x, Row = at.y,
                    Closed = new RoaWorldMapStaticOverlay.Block[4], Open = new RoaWorldMapStaticOverlay.Block[4] };
                var fill = new MeshBuilder(); AddDrapedCell(fill, new Vector2(at.x * zoneKm, at.y * zoneKm), zoneKm, Color.white, FillLift); cell.Fill = Save(fill);
                char[] sides = { 'n', 'w', 'e', 's' };
                for (int side = 0; side < sides.Length; side++)
                {
                    var closed = new MeshBuilder(); var zone = new JObject { ["col"] = at.x, ["row"] = at.y, ["gates"] = "" };
                    AddEdge(closed, zone, all, at.x, at.y, sides[side], zoneKm); cell.Closed[side] = Save(closed);
                    var opened = new MeshBuilder(); zone["gates"] = sides[side].ToString();
                    RoaWorldMapRoute.Step(at.x, at.y, sides[side], out int nc, out int nr);
                    var adjacent = new Dictionary<int, JObject>(all); adjacent[nc * 1000 + nr] = new JObject();
                    AddEdge(opened, zone, adjacent, at.x, at.y, sides[side], zoneKm); cell.Open[side] = Save(opened);
                }
                output.Add(cell);
            }
            asset.Cells = output.ToArray(); asset.Vertices = vertices.ToArray(); asset.Indices = indices.ToArray(); return asset;
        }
        public void PrepareStaticOverlayAuthoring(Transform root, bool mobile, float width, float height, RoaGlobalMapRelief relief)
        {
            if (Application.isPlaying) throw new InvalidOperationException("Static overlay authoring is Edit-mode only.");
            _root = root; _mobile = mobile; _widthKm = width; _heightKm = height; _relief = relief;
            BuildSectorIndex();
        }
#endif
    }
}
