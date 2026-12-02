using System.Collections.Generic;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Visual gravity only: the authoritative actor and loot never move.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(2000)]
    public sealed class RoaCorpseGrounding : MonoBehaviour
    {
        public const float Clearance = 0.015f;
        const float Gravity = 9.81f;
        const float SampleInterval = 0.08f;
        readonly List<SkinnedMeshRenderer> _skins = new List<SkinnedMeshRenderer>();
        readonly List<MeshFilter> _staticMeshes = new List<MeshFilter>();
        readonly List<Vector3> _vertices = new List<Vector3>();
        readonly List<Vector3> _contacts = new List<Vector3>();
        readonly Dictionary<Vector2Int, float> _heights = new Dictionary<Vector2Int, float>();
        readonly RaycastHit[] _hits = new RaycastHit[32];
        Mesh _baked;
        Animation _animation;
        Transform _actor;
        Vector3 _basePosition;
        bool _dead, _finalContacts, _resumeDeathPose;
        bool _hasTarget, _lastFlatGround;
        Matrix4x4 _lastMatrix;
        float _lastReference, _target;
        float _offset, _speed, _nextSample, _deathStartedAt;
        string _hybridProfile;
        Vector3 _impactDirection;
        bool _suppressHybrid;
        RoaHybridRagdoll _hybrid;
        RoaCharacterView _characterView;
        public float Offset => _offset;
        public int ContactSamples => _contacts.Count;
        public RoaHybridRagdoll Hybrid => _hybrid;
        public bool HybridOwnsPose => _hybrid != null && _hybrid.OwnsPose;

        public void ConfigureHybrid(string profile, Vector3 impactDirection = default)
        { _hybridProfile = profile; _impactDirection = impactDirection; }

        public void SetImpactDirection(Vector3 away) => _impactDirection = away;

        public void InvalidateVisual()
        {
            _finalContacts = _hasTarget = false;
            _nextSample = 0f;
            GetComponentsInChildren(true, _skins);
            GetComponentsInChildren(true, _staticMeshes);
        }

        public void SetDead(bool dead, Animation animation, Transform actor)
        {
            bool reloaded = _animation != animation;
            _animation = animation;
            _actor = actor != null ? actor : transform.parent;
            if (_dead == dead && !reloaded) return;
            if (!dead || reloaded)
            {
                _hybrid?.Dispose(); _hybrid = null;
            }
            if (dead && !_dead) _deathStartedAt = Time.unscaledTime;
            if (dead && !_dead) _suppressHybrid = false;
            _dead = dead;
            _resumeDeathPose = false;
            _offset = _speed = _nextSample = 0f;
            _finalContacts = false;
            _hasTarget = false;
            _contacts.Clear();
            if (dead)
            {
                _basePosition = transform.localPosition;
                InvalidateVisual();
            }
            else transform.localPosition = _basePosition;
        }

        // Called by animation/emergence owners before evaluating this frame's pose.
        public void PreparePose(Vector3 localPosition)
        {
            _basePosition = localPosition;
            transform.localPosition = localPosition;
        }

        void LateUpdate()
        {
            if (!_dead) return;
            if (_hybrid != null && _hybrid.Started &&
                _hybrid.Tick(_animation, _actor, Time.unscaledTime-_deathStartedAt, Time.deltaTime)) return;
            if (_resumeDeathPose && _animation != null && _animation["death"] != null)
            {
                // Legacy Animation restarts its default clip on reactivation.
                // Resume the fall or retain its final pose, never return to idle.
                _animation.Play("death", PlayMode.StopAll);
                AnimationState state = _animation["death"];
                float end = Mathf.Max(0f, state.length - .001f);
                float elapsed = Time.unscaledTime - _deathStartedAt;
                state.time = Mathf.Min(end, elapsed);
                state.speed = elapsed >= end ? 0f : 1f;
                _animation.Sample();
                GetComponent<RoaApocalypseCharacterSkin>()?.SyncPose();
                _resumeDeathPose = false;
            }
            if (Application.isPlaying && !_suppressHybrid)
            {
                if (_characterView == null) _characterView = GetComponent<RoaCharacterView>();
                if (_hybrid == null)
                {
                    RoaHybridRagdoll.Profile profile = RoaHybridRagdoll.Find(_hybridProfile);
                    if (profile != null) _hybrid = new RoaHybridRagdoll(transform, profile, _impactDirection);
                }
                if (_hybrid != null && !_hybrid.Started)
                {
                    transform.localPosition=_basePosition;
                    transform.position+=Vector3.up*_offset;
                }
                // Keep the authoritative death and the cheap grounded pose
                // visible while the first real outfit/weapon loads. Once a
                // physical corpse has started, later equipment requests must
                // never stop its simulation.
                if (_hybrid != null && !_hybrid.Started &&
                    _characterView != null && _characterView.PendingEquipmentVisuals)
                {
                    Settle(Time.deltaTime, false);
                    return;
                }
                if (_hybrid != null && _hybrid.Tick(_animation, _actor,
                    Time.unscaledTime-_deathStartedAt, Time.deltaTime)) return;
            }
            Settle(Time.deltaTime, false);
        }

        void OnEnable()
        {
            if (!_dead) return;
            _resumeDeathPose = true;
            _finalContacts = _hasTarget = false;
        }

        public void SettleImmediate(float groundY)
        {
            if (!_dead) return;
            _suppressHybrid = true;
            if (_hybrid != null)
            {
                _hybrid.Dispose(); _hybrid = null; InvalidateVisual();
                _animation?.Sample();
                GetComponent<RoaApocalypseCharacterSkin>()?.SyncPose();
            }
            Settle(0f, true, groundY);
        }

        void Settle(float dt, bool immediate, float fallbackGround = float.NaN)
        {
            // Owners may reset the view each frame; always apply an absolute offset.
            transform.localPosition = _basePosition;
            AnimationState death = _animation != null ? _animation["death"] : null;
            bool finished = death == null || death.time >= death.length - 0.003f || death.speed == 0f;
            if (!_finalContacts && (immediate || finished || Time.unscaledTime >= _nextSample))
            {
                if (finished && death != null)
                {
                    // Legacy can advance its clock before evaluating its final
                    // bones. Cache only an explicitly sampled, frozen last pose.
                    death.time = Mathf.Max(0f, death.length - .001f);
                    death.speed = 0f;
                    death.enabled = true;
                    death.weight = 1f;
                    _animation.Sample();
                    GetComponent<RoaApocalypseCharacterSkin>()?.SyncPose();
                }
                CollectContacts();
                _hasTarget = false;
                _nextSample = Time.unscaledTime + SampleInterval;
                // Invisible skins can become visible again. Do not freeze an empty cache.
                _finalContacts = finished && _contacts.Count > 0;
            }
            if (_contacts.Count == 0) return;
            float reference = float.IsNaN(fallbackGround)
                ? (_actor != null ? _actor.position.y : transform.position.y) : fallbackGround;
            bool flatGround = !float.IsNaN(fallbackGround);
            Matrix4x4 matrix = transform.localToWorldMatrix;
            if (!_hasTarget || !_lastMatrix.Equals(matrix) || reference != _lastReference || flatGround != _lastFlatGround)
            {
                _heights.Clear();
                _target = float.NegativeInfinity;
                foreach (Vector3 local in _contacts)
                {
                    Vector3 point = matrix.MultiplyPoint3x4(local);
                    // Reuse terrain queries within an 8 cm horizontal cell.
                    var key = new Vector2Int(Mathf.FloorToInt(point.x / .08f), Mathf.FloorToInt(point.z / .08f));
                    if (!_heights.TryGetValue(key, out float height))
                    {
                        height = flatGround ? reference : SurfaceHeight(point, reference);
                        _heights.Add(key, height);
                    }
                    _target = Mathf.Max(_target, height + Clearance - point.y);
                }
                _lastMatrix = matrix;
                _lastReference = reference;
                _lastFlatGround = flatGround;
                _hasTarget = true;
            }
            float target = _target;
            if (float.IsNaN(target) || float.IsInfinity(target)) return;
            // Prevent penetration immediately; unsupported bodies accelerate down to contact.
            if (immediate || target >= _offset)
            {
                _offset = target;
                _speed = 0f;
            }
            else
            {
                _speed += Gravity * Mathf.Clamp(dt, 0f, .05f);
                _offset = Mathf.Max(target, _offset - _speed * Mathf.Clamp(dt, 0f, .05f));
                if (_offset <= target) _speed = 0f;
            }
            transform.position += Vector3.up * _offset;
        }

        float SurfaceHeight(Vector3 point, float reference)
        {
            // Use the physical surface, not the height field's standing-feet
            // safety margin. Preserve the occupied bridge/floor layer and reject
            // actor colliders, triggers and vertical walls.
            int count = Physics.RaycastNonAlloc(new Vector3(point.x, reference + 1.5f, point.z),
                Vector3.down, _hits, 12f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hits[i];
                if (hit.normal.y < .5f || hit.rigidbody != null ||
                    (_actor != null && hit.transform.IsChildOf(_actor)) ||
                    hit.transform.IsChildOf(transform)) continue;
                best = Mathf.Max(best, hit.point.y);
            }
            if (!float.IsNegativeInfinity(best)) return best;
            if (RoaSectorSurface.Active || RoaRoomSurface.Active || RoaZoneReliefProjection.LegacyActive)
                return RoaZoneReliefProjection.GroundHeightAt(point.x, point.z, reference);
            return reference;
        }

        void CollectContacts()
        {
            _contacts.Clear();
            if (_baked == null) _baked = new Mesh { name = "Corpse contact sample" };
            // BakeMesh reads the deformed visible surface, not a conservative
            // Renderer.bounds envelope containing the standing/bind pose.
            foreach (SkinnedMeshRenderer skin in _skins)
            {
                if (skin == null || !skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh == null) continue;
                RoaCorpseBindFrames.BakeLocal(skin,_baked);
                _baked.GetVertices(_vertices);
                Matrix4x4 toLocal = transform.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                foreach (Vector3 point in _vertices) _contacts.Add(toLocal.MultiplyPoint3x4(point));
            }
            // Legacy static pack creatures have no skin. Their actual mesh is
            // still preferable to bounds; do not use a humanoid's weapon as a floor.
            if (_contacts.Count != 0) return;
            foreach (MeshFilter filter in _staticMeshes)
            {
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Renderer renderer = filter.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                filter.sharedMesh.GetVertices(_vertices);
                Matrix4x4 toLocal = transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                foreach (Vector3 point in _vertices) _contacts.Add(toLocal.MultiplyPoint3x4(point));
            }
        }

        void OnDestroy()
        {
            _hybrid?.Dispose(); _hybrid = null;
            if (_baked == null) return;
            if (Application.isPlaying) Destroy(_baked); else DestroyImmediate(_baked);
        }
    }
}
