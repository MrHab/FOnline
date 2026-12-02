using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Saved exterior ground in the world map's local coordinate frame.</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-10000)]
    public sealed class RoaWorldExteriorSurface : MonoBehaviour
    {
        public Mesh DesktopMesh;
        public Mesh MobileMesh;
        public GameObject DesktopDetail;
        public GameObject MobileDetail;
        public bool PackedHeights;
        [SerializeReference] public RoaWorldMapPackedHeightMetadataBinding PackedMetadata;

        private bool _mobile;
        private bool _sourcesCaptured;
        private Mesh _originalDesktopMesh, _originalMobileMesh;
        private string _heightContextName;
        private int _bindingRevision = -1;
        private RoaWorldMapHeightCatalog.Binding _desktopBinding, _mobileBinding;
        private RoaWorldMapPackedHeightCatalog.Entry _packedEntry;
        private int _packedRevision = -1, _packedSourceRevision = -1;
        private void Awake() => CaptureHeightSources(false);
        private void CaptureHeightSources(bool bind = true)
        {
            if (!_sourcesCaptured)
            {
                _sourcesCaptured = true; _originalDesktopMesh = DesktopMesh; _originalMobileMesh = MobileMesh; _heightContextName = name;
            }
            if (!bind || PackedMetadata != null || PackedHeights || _bindingRevision == RoaWorldMapHeightCatalog.Revision) return;
            _desktopBinding = RoaWorldMapHeightCatalog.Bind(this, _originalDesktopMesh,
                RoaWorldMapHeightCatalog.ExteriorContext(_heightContextName, RoaWorldMapHeightCatalog.DesktopRole));
            _mobileBinding = RoaWorldMapHeightCatalog.Bind(this, _originalMobileMesh,
                RoaWorldMapHeightCatalog.ExteriorContext(_heightContextName, RoaWorldMapHeightCatalog.MobileRole));
            _bindingRevision = RoaWorldMapHeightCatalog.Revision;
        }
        private void CapturePackedSource()
        {
            if (PackedMetadata != null) { PackedMetadata.Resolve(this,_mobile,out _packedEntry); return; }
            CaptureHeightSources(false);
            if (!_mobile || !ReferenceEquals(MobileMesh, _originalMobileMesh) || name != _heightContextName)
                throw new InvalidOperationException("Packed exterior height source changed.");
            if (_packedRevision == RoaWorldMapPackedHeightCatalog.Revision && _packedSourceRevision == RoaWorldMapHeightCatalog.Revision) return;
            if (!RoaWorldMapPackedHeightCatalog.TryGetForSource(this, _originalMobileMesh,
                RoaWorldMapHeightCatalog.ExteriorContext(_heightContextName, RoaWorldMapHeightCatalog.MobileRole), out _packedEntry, out _))
                throw new InvalidOperationException("Missing or stale packed exterior height source.");
            _packedRevision = RoaWorldMapPackedHeightCatalog.Revision; _packedSourceRevision = RoaWorldMapHeightCatalog.Revision;
        }
        public void CollectPackedHeightEntries(ICollection<RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            if (!PackedHeights) throw new InvalidOperationException("Mixed packed and readable world-map surfaces.");
            CapturePackedSource(); entries.Add(_packedEntry);
        }
        public IEnumerator PrefetchHeights(bool mobile)
        {
            PackedMetadata?.RequirePacked(this); if(PackedMetadata!=null)PackedMetadata.RequireMobile(mobile);
            if (PackedHeights) { CapturePackedSource(); yield return RoaWorldMapPackedHeightCache.Prefetch(_packedEntry); yield break; }
            CaptureHeightSources(); var binding = mobile ? _mobileBinding : _desktopBinding;
            if (binding != null && binding.Matches(mobile ? MobileMesh : DesktopMesh)) yield return RoaWorldMapHeightCache.Prefetch(binding);
        }

        public IEnumerator SampleHeight(Vector2 point, RoaWorldMapHeightCache.HeightSample result)
        {
            PackedMetadata?.RequirePacked(this);
            result.Reset();
            if (PackedHeights)
            {
                CapturePackedSource();
                yield return RoaWorldMapPackedHeightCache.SampleHeight(_packedEntry, (point.x - 190f) * .1f, (150f - point.y) * .1f, result);
                if (!result.Cancelled && !RoaWorldMapPackedHeightCache.TryQuery(_packedEntry, (point.x - 190f) * .1f, (150f - point.y) * .1f, out _, out _))
                    throw new InvalidOperationException("Packed exterior heights are unavailable.");
                yield break;
            }
            Mesh source = _mobile ? MobileMesh : DesktopMesh;
            if (source == null || source.vertexCount < 3) yield break;
            CaptureHeightSources();
            yield return RoaWorldMapHeightCache.SampleHeight(source, _mobile ? _mobileBinding : _desktopBinding,
                (point.x - 190f) * .1f, (150f - point.y) * .1f, result);
        }

        public void SetMobile(bool mobile)
        {
            PackedMetadata?.RequireMobile(mobile);
            _mobile = mobile;
            if (DesktopDetail != null) DesktopDetail.SetActive(!mobile);
            if (MobileDetail != null) MobileDetail.SetActive(mobile);
        }

        public bool TryHeight(Vector2 point, out float height)
        {
            PackedMetadata?.RequirePacked(this);
            height = 0f;
            if (PackedHeights)
            {
                CapturePackedSource();
                if (!RoaWorldMapPackedHeightCache.TryQuery(_packedEntry, (point.x - 190f) * .1f, (150f - point.y) * .1f, out bool found, out height))
                    throw new InvalidOperationException("Packed exterior heights are not prepared.");
                return found;
            }
            Mesh source = _mobile ? MobileMesh : DesktopMesh;
            if (source == null || source.vertexCount < 3) return false;
            CaptureHeightSources();
            // Query actual triangles so prepared-sector holes remain holes.
            return RoaWorldMapHeightCache.TryHeight(source, _mobile ? _mobileBinding : _desktopBinding, (point.x - 190f) * .1f,
                (150f - point.y) * .1f, out height);
        }
    }
}
