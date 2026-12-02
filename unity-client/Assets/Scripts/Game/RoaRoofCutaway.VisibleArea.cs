using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaRoofCutaway
    {
        public const float FadeOutSeconds = 0.2f;
        public const float FadeInSeconds = 0.3f;
        private const int BodyPlaneCount = 5;
        private const int CameraVolumePlaneCount = BodyPlaneCount + 2;
        private readonly Plane[] _playerVolume = new Plane[CameraVolumePlaneCount];
        private readonly Plane[] _targetVolume = new Plane[CameraVolumePlaneCount];
        private readonly List<KeyValuePair<Renderer,Roof>> _activated = new List<KeyValuePair<Renderer,Roof>>();
        private readonly List<Renderer> _environmentRenderers = new List<Renderer>();
        private readonly HashSet<Renderer> _registeredRenderers = new HashSet<Renderer>();
        private readonly HashSet<Renderer> _examinedRenderers = new HashSet<Renderer>();
        private readonly HashSet<Renderer> _groundRenderers = new HashSet<Renderer>();
        private readonly Dictionary<Renderer, Roof> _environmentStates = new Dictionary<Renderer, Roof>();
        private RoaLocationLoader _environmentLoader;
        private float _nextDiscovery;

        private void RegisterEnvironment(RoaLocationLoader loader)
        {
            _environmentLoader = loader;
            foreach (Roof roof in _roofs) foreach (Renderer r in roof.Renderers) _registeredRenderers.Add(r);
            DiscoverEnvironment();
        }

        private void DiscoverEnvironment()
        {
            if (_environmentLoader == null) return;
#if UNITY_EDITOR
            using (RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.EnvironmentCollection))
#endif
            _environmentLoader.CollectEnvironmentRenderers(_environmentRenderers);
#if UNITY_EDITOR
            RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.EnvironmentCollected, _environmentRenderers.Count);
            int examinedBefore = _examinedRenderers.Count;
            using var classification = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.EnvironmentClassification);
#endif
            foreach (Renderer r in _environmentRenderers)
            {
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.EnvironmentVisited);
#endif
                if (!_examinedRenderers.Add(r) || _groundRenderers.Contains(r) || !IsEnvironmentCandidate(r, _environmentLoader.CurrentGroundRenderer)
                    || !_registeredRenderers.Add(r)) continue;
                // Materials are copied only on the first actual obstruction.
                _environmentStates.Add(r, null);
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.EnvironmentAccepted);
#endif
            }
#if UNITY_EDITOR
            RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.NewlyExamined, _examinedRenderers.Count - examinedBefore);
#endif
        }

        public static bool IsEnvironmentCandidate(Renderer r, Renderer ground)
        {
            if (r == null || r == ground || !(r is MeshRenderer || r is SkinnedMeshRenderer)) return false;
            if (r.GetComponent<RoaSectorSurface>() != null || r.GetComponent<RoaRoomSurface>() != null
                || r.GetComponent<RoaZoneReliefProjection>() != null || r.GetComponentInParent<RoaLocalTerrain>() != null) return false;
            if (r.GetComponentInParent<RoaAuthoredWalkFloor>() != null) return false;
            if (r.GetComponentInParent<RoaPlayerController>() != null) return false;
            // City streets and parcel bases use imported road prefabs, separate
            // from the terrain renderer. Their height/AABB can overlap a target
            // standing lower on a slope; that must never make the floor fade.
            bool roof = false;
            for (Transform frame = r.transform; frame != null; frame = frame.parent)
            {
                var authored = frame.GetComponent<KromkaPlacedObjectAuthoring>();
                if (authored == null) continue;
                if (IsGroundArchetype(authored.ServerArchetypeId)
                    || authored.GameplayTags.Contains("keep-visible-surface")) return false;
                roof |= authored.GameplayTags.Contains("roof") || authored.GameplayTags.Contains("roof-cutaway");
            }
            string meshName = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh?.name : null;
            if (!roof && IsNativeFloor(meshName)) return false;
            // Surface decals and river materials remain visible under the camera.
            if (r.name.Contains("GroundBlend") || r.name.Contains("GroundShadow")) return false;
            Material material = r.sharedMaterial;
            string shaderName = material != null && material.shader != null ? material.shader.name : null;
            return shaderName != "Realm of Ashes/Dam Road River" && shaderName != "Realm of Ashes/Kromka Global Water";
        }

        private static bool IsNativeFloor(string meshName)
            => meshName == "SM_Bld_Bunker_Floor_Stone_01" || meshName == "SM_Bld_Bunker_Floor_Stone_x2_01"
                || meshName == "ApronUV_SM_Bld_Bunker_Floor_Stone_x2_01"
                || meshName == "RailRoom_FineRailGravel_True" || meshName == "RailRoom_FineRailGravel_False";

        private static bool IsGroundArchetype(string key)
        {
            return string.Equals(key, "roadTile", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "road_tile", System.StringComparison.OrdinalIgnoreCase);
        }

        private void RegisterGroundSurfaces(LocationDefinition location, RoaLocationLoader loader)
        {
#if UNITY_EDITOR
            using var groundPhase = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.GroundRegistration);
#endif
            foreach (LocationObject entry in location.Objects)
            {
                if (entry == null || !(IsGroundArchetype(entry.Model) || IsGroundArchetype(entry.Prefab) || HasTag(entry,"keep-visible-surface"))) continue;
                if (!loader.TryGetObjectRoot(entry.Id, out GameObject root)) continue;
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.GroundRootsScanned);
#endif
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    _groundRenderers.Add(renderer);
#if UNITY_EDITOR
                    RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.GroundRendererVisits);
#endif
                }
            }
        }

        private void ClearVisibleArea()
        {
            _localPlayerFocusOnly = false;
            _cutawayMeshes.Clear();
            _cutawayAlphaMasks.Clear();
            _cutawayMaterialBuffer.Clear();
            _environmentStates.Clear();
            _groundRenderers.Clear();
            _registeredRenderers.Clear(); _examinedRenderers.Clear(); _environmentRenderers.Clear();
            _environmentLoader = null; _nextDiscovery = 0; _activated.Clear();
        }

        // A continuous camera-to-body pyramid catches thin beams between sample
        // rays, but does not open the rest of the visible ground or neighbourhood.
        private static bool FillBodyVolume(Plane[] result, Vector3 feet, Vector3 camera, float height)
        {
            Vector3 forward = feet - camera;
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            if (side.sqrMagnitude < 0.000001f) return false;
            side = side.normalized * 0.4f;
            Vector3 bottom = feet + Vector3.up * 0.18f;
            Vector3 top = feet + Vector3.up * height;
            Vector3 middle = (bottom + top) * 0.5f;
            Vector3 a = bottom - side, b = bottom + side, c = top + side, d = top - side;
            result[0] = new Plane(camera, a, b); result[1] = new Plane(camera, b, c);
            result[2] = new Plane(camera, c, d); result[3] = new Plane(camera, d, a);
            for (int i = 0; i < 4; i++)
                if (result[i].GetDistanceToPoint(middle) < 0) result[i].Flip();
            Vector3 towardCamera = (camera - middle).normalized;
            result[4] = new Plane(towardCamera, middle + towardCamera * 0.08f);
            return true;
        }

        private static void SetCameraClipPlanes(Plane[] volume, Camera camera)
        {
            var pose = camera.transform;
            Vector3 position = pose.position;
            Vector3 forward = pose.forward;
            // Triangles outside the rendered depth range cannot cover the body.
            volume[BodyPlaneCount] = new Plane(forward, position + forward * camera.nearClipPlane);
            volume[BodyPlaneCount + 1] = new Plane(-forward, position + forward * camera.farClipPlane);
        }

        public static float StepOpacity(float current, bool hidden, float delta)
        {
            return Mathf.MoveTowards(current, hidden ? CutawayOpacity : 1f,
                (1f - CutawayOpacity) * Mathf.Max(0,delta)/(hidden ? FadeOutSeconds : FadeInSeconds));
        }

        private static bool CoversBody(Bounds bounds, Plane[] planes, Vector3 feet, Renderer orientedPart=null)
        {
            // Retain supporting floors, low foundations and road surfaces.
            if(bounds.max.y<=feet.y+.25f || !GeometryUtility.TestPlanesAABB(planes,bounds))return false;
            if(orientedPart==null)return true;
            // A diagonal wall has large empty corners in its world AABB. Test the
            // mesh's own box against the same camera-to-body volume before fading it.
            var local=orientedPart.localBounds;
            var matrix=orientedPart.localToWorldMatrix;
            var center=matrix.MultiplyPoint3x4(local.center);
            var x=matrix.MultiplyVector(new Vector3(local.extents.x,0,0));
            var y=matrix.MultiplyVector(new Vector3(0,local.extents.y,0));
            var z=matrix.MultiplyVector(new Vector3(0,0,local.extents.z));
            foreach(var plane in planes)
            {
                var n=plane.normal;
                float radius=Mathf.Abs(Vector3.Dot(n,x))+Mathf.Abs(Vector3.Dot(n,y))+Mathf.Abs(Vector3.Dot(n,z));
                if(plane.GetDistanceToPoint(center)<-radius)return false;
            }
            return true;
        }

        private void RestoreUnfocused(float delta)
        {
            foreach (Roof roof in _roofs) { roof.Faded = false; roof.ReleaseSince = -1f; }
            UpdateOpacity(delta);
        }

        private void UpdateVisibleArea(float delta, float now)
        {
            Camera camera = _cameraRig != null ? _cameraRig.GetComponent<Camera>() : null;
            if (_player == null || camera == null || !camera.enabled || camera.cullingMask == 0)
            {
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.UnfocusedUpdates);
#endif
                RestoreUnfocused(delta); return;
            }
            _elapsed += delta;
            if (_elapsed >= RefreshInterval)
            {
                _elapsed = 0;
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.Refreshes);
#endif
                if (now >= _nextDiscovery) { DiscoverEnvironment(); _nextDiscovery = now + 0.75f; }
                Vector3 feet = _player.transform.position;
                // The player transform is at the capsule centre, not at the soles.
                if (_playerBody != null)
                    feet = _playerBody.transform.TransformPoint(_playerBody.center - Vector3.up * (_playerBody.height * 0.5f));
                Vector3 cameraPosition = camera.transform.position;
                bool playerVolume = FillBodyVolume(_playerVolume, feet, cameraPosition,
                    _player.Crouching ? 1.1f : 1.7f);
                if (playerVolume) SetCameraClipPlanes(_playerVolume, camera);
                Vector3 targetFeet = default;
                bool targetVolume = !_localPlayerFocusOnly && _combat != null && _combat.TryGetCutawayFocus(out targetFeet)
                    && FillBodyVolume(_targetVolume, targetFeet, cameraPosition, 1.7f);
                if (targetVolume) SetCameraClipPlanes(_targetVolume, camera);
                int mask = camera.cullingMask;
                foreach (Roof roof in _roofs)
                {
#if UNITY_EDITOR
                    RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.RoofBoundsTests);
#endif
                    bool raw = false;
                    for (int part = 0; part < roof.Renderers.Count && !raw; ++part)
                    {
                        Renderer r = roof.Renderers[part];
                        if (!DrawnByCamera(r, mask)) continue;
                        var bounds = r.bounds;
                        var materials = roof.OriginalMaterials[part];
                        raw = (playerVolume && CoversFocus(r, bounds, feet, _playerVolume, cameraPosition, materials, roof.OrientedPart))
                           || (targetVolume && CoversFocus(r, bounds, targetFeet, _targetVolume, cameraPosition, materials, roof.OrientedPart));
                    }
                    roof.Faded = StableCutaway(roof,raw,now);
                }
                // Do not mutate the dictionary while enumerating pooled renderers.
                _activated.Clear();
                foreach (var entry in _environmentStates)
                {
#if UNITY_EDITOR
                    RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.EnvironmentBoundsCandidates);
#endif
                    Renderer r=entry.Key;
                    if (entry.Value != null || !DrawnByCamera(r, mask)) continue;
                    var bounds = r.bounds;
                    if (!(playerVolume && CoversFocus(r, bounds, feet, _playerVolume, cameraPosition))
                        && !(targetVolume && CoversFocus(r, bounds, targetFeet, _targetVolume, cameraPosition))) continue;
                    AddRoof(r.name,r.gameObject,new List<Renderer>{r});
                    Roof state=_roofs[_roofs.Count-1]; state.Faded=true;
                    _activated.Add(new KeyValuePair<Renderer,Roof>(r,state));
#if UNITY_EDITOR
                    RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.Activated);
#endif
                }
                foreach (var entry in _activated) _environmentStates[entry.Key]=entry.Value;
            }
            UpdateOpacity(delta);
        }

        private static bool DrawnByCamera(Renderer renderer, int mask)
            => renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy
                && !renderer.forceRenderingOff
                && renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly
                && (mask & (1 << renderer.gameObject.layer)) != 0;

        private void UpdateOpacity(float delta)
        {
#if UNITY_EDITOR
            using var opacityPhase = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.OpacityUpdate);
#endif
            int faded=0;
            foreach (Roof roof in _roofs)
            {
                float next=StepOpacity(roof.Opacity,roof.Faded,delta);
                if (!Mathf.Approximately(next,roof.Opacity))
                {
                    if (next < 0.999f) EnsureMaterials(roof);
                    roof.Opacity=next; ApplyOpacity(roof,next);
                }
                if (roof.Opacity<0.999f)
                {
                    // Weather can change while opacity is already at its target.
                    RefreshFallbackColors(roof);
                    faded++;
                }
            }
            FadedCount=faded;
        }
    }
}
