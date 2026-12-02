using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Editor-baked local sector displayed in the authored world map.</summary>
    [DefaultExecutionOrder(-10000)]
    public sealed class RoaWorldMapSectorAppearance : MonoBehaviour
    {
        public Vector2 MapMin = new Vector2(195.8f, 200f);
        public Vector2 MapMax = new Vector2(215.8f, 220f);
        public int HeightSide;
        public float[] Heights;
        public GameObject DesktopDetail;
        public GameObject MobileDetail;
        public Mesh DesktopGround;
        public Mesh MobileGround;
        public Mesh[] SurfaceCovers;
        // Enabled only in the transient WebGL build scene after publication validation.
        public bool PackedHeights;
        [SerializeReference] public RoaWorldMapPackedHeightMetadataBinding PackedMetadata;
        private bool _mobile;
        private bool _sourcesCaptured;
        private Mesh _originalDesktopGround, _originalMobileGround;
        private Mesh[] _originalCovers;
        private string _heightContextName;
        private Vector2 _heightContextMin, _heightContextMax;
        private int _bindingRevision = -1;
        private RoaWorldMapHeightCatalog.Binding _desktopBinding, _mobileBinding;
        private RoaWorldMapHeightCatalog.Binding[] _coverBindings;
        private int _packedRevision = -1, _packedSourceRevision = -1;
        private RoaWorldMapPackedHeightCatalog.Entry _packedGround;
        private RoaWorldMapPackedHeightCatalog.Entry[] _packedCovers;

        private void Awake() => CaptureHeightSources(false);
        private void CaptureHeightSources(bool bind = true)
        {
            if (!_sourcesCaptured)
            {
                _sourcesCaptured = true; _originalDesktopGround = DesktopGround; _originalMobileGround = MobileGround;
                _originalCovers = SurfaceCovers == null ? Array.Empty<Mesh>() : (Mesh[])SurfaceCovers.Clone();
                _heightContextName = name; _heightContextMin = MapMin; _heightContextMax = MapMax;
                _coverBindings = new RoaWorldMapHeightCatalog.Binding[_originalCovers.Length];
            }
            if (!bind || PackedMetadata != null || PackedHeights || _bindingRevision == RoaWorldMapHeightCatalog.Revision) return;
            _desktopBinding = RoaWorldMapHeightCatalog.Bind(this, _originalDesktopGround,
                RoaWorldMapHeightCatalog.SectorContext(_heightContextName, _heightContextMin, _heightContextMax, RoaWorldMapHeightCatalog.DesktopRole));
            _mobileBinding = RoaWorldMapHeightCatalog.Bind(this, _originalMobileGround,
                RoaWorldMapHeightCatalog.SectorContext(_heightContextName, _heightContextMin, _heightContextMax, RoaWorldMapHeightCatalog.MobileRole));
            for (int i = 0; i < _originalCovers.Length; i++)
                _coverBindings[i] = RoaWorldMapHeightCatalog.Bind(this, _originalCovers[i],
                    RoaWorldMapHeightCatalog.SectorContext(_heightContextName, _heightContextMin, _heightContextMax, RoaWorldMapHeightCatalog.CoverRole(i)));
            _bindingRevision = RoaWorldMapHeightCatalog.Revision;
        }
        private void CapturePackedSources()
        {
            if (PackedMetadata != null) { PackedMetadata.Resolve(this, _mobile, out _packedGround, out _packedCovers); return; }
            CaptureHeightSources(false);
            if (!_mobile || !ReferenceEquals(MobileGround, _originalMobileGround)
                || (SurfaceCovers?.Length ?? 0) != _originalCovers.Length || name != _heightContextName
                || BitConverter.SingleToInt32Bits(MapMin.x) != BitConverter.SingleToInt32Bits(_heightContextMin.x)
                || BitConverter.SingleToInt32Bits(MapMin.y) != BitConverter.SingleToInt32Bits(_heightContextMin.y)
                || BitConverter.SingleToInt32Bits(MapMax.x) != BitConverter.SingleToInt32Bits(_heightContextMax.x)
                || BitConverter.SingleToInt32Bits(MapMax.y) != BitConverter.SingleToInt32Bits(_heightContextMax.y))
                throw new InvalidOperationException("Packed sector height sources changed: " + name);
            for (int i = 0; i < _originalCovers.Length; i++)
                if (!ReferenceEquals(SurfaceCovers[i], _originalCovers[i]))
                    throw new InvalidOperationException("Packed sector cover changed: " + name);
            if (_packedRevision == RoaWorldMapPackedHeightCatalog.Revision && _packedSourceRevision == RoaWorldMapHeightCatalog.Revision) return;
            string Context(string role) => RoaWorldMapHeightCatalog.SectorContext(_heightContextName, _heightContextMin, _heightContextMax, role);
            if (!RoaWorldMapPackedHeightCatalog.TryGetForSource(this, _originalMobileGround, Context(RoaWorldMapHeightCatalog.MobileRole), out _packedGround, out _))
                throw new InvalidOperationException("Missing or stale packed sector ground: " + name);
            _packedCovers = new RoaWorldMapPackedHeightCatalog.Entry[_originalCovers.Length];
            for (int i = 0; i < _originalCovers.Length; i++)
                if (_originalCovers[i] != null && !RoaWorldMapPackedHeightCatalog.TryGetForSource(this, _originalCovers[i], Context(RoaWorldMapHeightCatalog.CoverRole(i)), out _packedCovers[i], out _))
                    throw new InvalidOperationException("Missing or stale packed sector cover: " + name + "/" + i);
            _packedRevision = RoaWorldMapPackedHeightCatalog.Revision; _packedSourceRevision = RoaWorldMapHeightCatalog.Revision;
        }
        public void CollectPackedHeightEntries(ICollection<RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            if (!PackedHeights) throw new InvalidOperationException("Mixed packed and readable world-map surfaces.");
            CapturePackedSources(); entries.Add(_packedGround);
            foreach (var entry in _packedCovers) if (entry != null) entries.Add(entry);
        }
        private bool TryPackedHeight(Vector2 point, out float height)
        {
            CapturePackedSources(); height = 0;
            Bounds bounds = _packedGround.SourceBounds;
            float px = Mathf.Lerp(bounds.min.x, bounds.max.x, (point.x - MapMin.x) / (MapMax.x - MapMin.x));
            float pz = Mathf.Lerp(bounds.max.z, bounds.min.z, (point.y - MapMin.y) / (MapMax.y - MapMin.y));
            if (!RoaWorldMapPackedHeightCache.TryQuery(_packedGround, px, pz, out bool found, out float local))
                throw new InvalidOperationException("Packed world-map heights are not prepared: " + name);
            if (!found) return false; // Covers must never fill a hole in the ground.
            foreach (var entry in _packedCovers)
            {
                if (entry == null) continue;
                Bounds cover = entry.SourceBounds;
                if (px < cover.min.x - .00001f || px > cover.max.x + .00001f || pz < cover.min.z - .00001f || pz > cover.max.z + .00001f) continue;
                if (!RoaWorldMapPackedHeightCache.TryQuery(entry, px, pz, out bool aboveFound, out float above))
                    throw new InvalidOperationException("Packed world-map cover is not prepared: " + name);
                if (aboveFound) local = Mathf.Max(local, above);
            }
            height = transform.localPosition.y + local * transform.localScale.y; return true;
        }
        public IEnumerator PrefetchHeights(bool mobile)
        {
            PackedMetadata?.RequirePacked(this); if (PackedMetadata != null) PackedMetadata.RequireMobile(mobile);
            if (PackedHeights)
            {
                CapturePackedSources(); yield return RoaWorldMapPackedHeightCache.Prefetch(_packedGround);
                foreach (var entry in _packedCovers) if (entry != null) yield return RoaWorldMapPackedHeightCache.Prefetch(entry);
                yield break;
            }
            CaptureHeightSources();
            var ground = mobile ? _mobileBinding : _desktopBinding;
            if (ground != null && ground.Matches(mobile ? MobileGround : DesktopGround)) yield return RoaWorldMapHeightCache.Prefetch(ground);
            if (SurfaceCovers == null) yield break;
            for (int i = 0; i < SurfaceCovers.Length && i < _coverBindings.Length; i++)
                if (_coverBindings[i] != null && _coverBindings[i].Matches(SurfaceCovers[i])) yield return RoaWorldMapHeightCache.Prefetch(_coverBindings[i]);
        }
        /// <summary>Same exact triangle query as TryHeight, preparing each source before it is queried.</summary>
        public IEnumerator SampleHeight(Vector2 point, RoaWorldMapHeightCache.HeightSample result)
        {
            PackedMetadata?.RequirePacked(this);
            result.Reset();
            if (point.x < MapMin.x || point.x > MapMax.x || point.y < MapMin.y || point.y > MapMax.y) yield break;
            if (PackedHeights)
            {
                yield return PrefetchHeights(true);
                result.Found = TryPackedHeight(point, out float packedHeight); result.Height = packedHeight; yield break;
            }
            Mesh source = _mobile ? MobileGround : DesktopGround;
            if (source == null)
            {
                result.Found = TryHeight(point, out float grid); result.Height = grid; yield break;
            }
            CaptureHeightSources(); Bounds bounds = source.bounds;
            float px = Mathf.Lerp(bounds.min.x, bounds.max.x, (point.x - MapMin.x) / (MapMax.x - MapMin.x));
            float pz = Mathf.Lerp(bounds.max.z, bounds.min.z, (point.y - MapMin.y) / (MapMax.y - MapMin.y));
            yield return RoaWorldMapHeightCache.SampleHeight(source, _mobile ? _mobileBinding : _desktopBinding, px, pz, result);
            if (result.Cancelled || !result.Found) yield break;
            float local = result.Height;
            if (SurfaceCovers != null) for (int i = 0; i < SurfaceCovers.Length; i++)
            {
                var mesh = SurfaceCovers[i]; if (mesh == null) continue;
                Bounds cover = mesh.bounds;
                if (px < cover.min.x - .00001f || px > cover.max.x + .00001f || pz < cover.min.z - .00001f || pz > cover.max.z + .00001f) continue;
                var binding = i < _coverBindings.Length ? _coverBindings[i] : null;
                yield return RoaWorldMapHeightCache.SampleHeight(mesh, binding, px, pz, result);
                if (result.Cancelled) yield break;
                if (result.Found) local = Mathf.Max(local, result.Height);
            }
            result.Found = true; result.Height = transform.localPosition.y + local * transform.localScale.y;
        }
        public void SetMobile(bool mobile)
        {
            PackedMetadata?.RequireMobile(mobile);
            if(_mobile!=mobile)RoaWorldMapHeightCache.Clear();
            _mobile=mobile;
            if(DesktopDetail!=null)DesktopDetail.SetActive(!mobile);
            if(MobileDetail!=null)MobileDetail.SetActive(mobile);
        }
#if UNITY_EDITOR
        // Diagnostic inspection of this component's own nonserialized cache; no reflection or mutation.
        public bool HasCapturedMeshReferencesForProbe => _originalDesktopGround != null || _originalMobileGround != null
            || (_originalCovers != null && Array.Exists(_originalCovers, mesh => mesh != null));
        // Original scene references make repeated baking reversible and idempotent.
        public MeshRenderer[] OriginalRenderers;
        public Mesh[] OriginalMeshes;
        public bool[] OriginalEnabled;
#endif

        public bool TryHeight(Vector2 point, out float height)
        {
            PackedMetadata?.RequirePacked(this);
            height = 0f;
            if (point.x < MapMin.x || point.x > MapMax.x || point.y < MapMin.y || point.y > MapMax.y)return false;
            if (PackedHeights) return TryPackedHeight(point, out height);
            Mesh source=_mobile?MobileGround:DesktopGround;
            if(source!=null)
            {
                CaptureHeightSources();
                Bounds bounds=source.bounds;
                float px=Mathf.Lerp(bounds.min.x,bounds.max.x,(point.x-MapMin.x)/(MapMax.x-MapMin.x));
                float pz=Mathf.Lerp(bounds.max.z,bounds.min.z,(point.y-MapMin.y)/(MapMax.y-MapMin.y));
                if(!RoaWorldMapHeightCache.TryHeight(source,_mobile?_mobileBinding:_desktopBinding,px,pz,out float local))return false;
                if(SurfaceCovers!=null)for(int i=0;i<SurfaceCovers.Length;i++)
                {
                    var mesh=SurfaceCovers[i];
                    if(mesh==null)continue;
                    Bounds coverBounds=mesh.bounds;
                    if(px<coverBounds.min.x-.00001f||px>coverBounds.max.x+.00001f||pz<coverBounds.min.z-.00001f||pz>coverBounds.max.z+.00001f)continue;
                    var binding=i<_coverBindings.Length?_coverBindings[i]:null;
                    if(RoaWorldMapHeightCache.TryHeight(mesh,binding,px,pz,out float above))local=Mathf.Max(local,above);
                }
                height=transform.localPosition.y+local*transform.localScale.y;return true;
            }
            if(Heights == null || HeightSide < 2 || Heights.Length != HeightSide * HeightSide)return false;
            float x = (point.x - MapMin.x) / (MapMax.x - MapMin.x) * (HeightSide - 1);
            float y = (MapMax.y - point.y) / (MapMax.y - MapMin.y) * (HeightSide - 1);
            int ix = Mathf.Min(Mathf.FloorToInt(x), HeightSide - 2);
            int iy = Mathf.Min(Mathf.FloorToInt(y), HeightSide - 2);
            float a = Mathf.Lerp(Heights[iy * HeightSide + ix], Heights[iy * HeightSide + ix + 1], x - ix);
            float b = Mathf.Lerp(Heights[(iy + 1) * HeightSide + ix], Heights[(iy + 1) * HeightSide + ix + 1], x - ix);
            height = Mathf.Lerp(a, b, y - iy);
            return true;
        }
    }
}
