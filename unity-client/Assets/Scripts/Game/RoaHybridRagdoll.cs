using System;
using System.Collections.Generic;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Short lived, isolated PhysX skeleton. Only presentation bones follow it;
    /// no Rigidbody is installed on the authoritative actor or its visible rig.
    /// </summary>
    public sealed class RoaHybridRagdoll : IDisposable
    {
        [Serializable] public sealed class PartDefinition
        {
            public string bone, end,parentBone;
            public float radius, length, mass, low, high, twist, side, padding, centerForward,skinRadius;
            public float[] skinPivot,skinRadii,skinTaper;
        }
        [Serializable] public sealed class Profile
        {
            public string id;
            public string rootBone;
            public string[] modelKeys;
            public float animationSeconds, blendSeconds, minimumSeconds, maximumSeconds, sideVelocity, backVelocity, contactPadding, foldVelocity;
            public PartDefinition[] parts;
            public bool anatomicalMass;
        }
        [Serializable] sealed class Catalog { public int maxActive,maxBuildsPerFrame; public float maxDistance; public Profile[] profiles; }
        sealed class Part
        {
            public Transform bone;
            public Rigidbody body;
            public CapsuleCollider collider;
            public Collider selfCollider;
            public MeshCollider surfaceHull;
            public ConfigurableJoint joint;
            public RoaRagdollContact contact;
            public Part parent;
            public Vector3 end;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 animatedPosition;
            public Quaternion animatedRotation;
            public Vector3 neutralPosition;
            public Quaternion neutralRotation, neutralRelative, frame;
            public PartDefinition definition;
            public JointAngles angles;
            public Vector3 restPosition;
            public Quaternion restRotation;
            public Matrix4x4 restSampleMatrix;
        }
        sealed class SurfaceRestSample
        {
            public Part[] parts;
            public Vector3[] local;
            public float[] weights;
            public Vector3 reference;
        }
        [Serializable] public sealed class JointAngles
        {
            public string bone;
            public float flexion, twist, side, low, high, twistLimit, sideLimit, excess;
        }
        [Serializable] public sealed class MassProperties
        {
            public string bone;
            public float kilograms;
            public bool gravity,kinematic;
            public float[] centerLocal,inertia;
        }
        public readonly List<MassProperties> Masses=new List<MassProperties>();
        public readonly List<JointAngles> InitialAngles=new List<JointAngles>();
        [Serializable] public sealed class PartSupport
        {
            public string bone,dynamicBody;
            public int staticContacts,dynamicContacts;
        }
        public readonly List<PartSupport> Supports=new List<PartSupport>();
#if UNITY_EDITOR
        public Action<string,Collider> ContactProbe;
        static bool _allowExperimentalSkin,_allowCandidateSkin;
        public static bool AllowExperimentalSkin
        {get=>_allowExperimentalSkin;set{if(value!=_allowExperimentalSkin)CorpseWeights.Clear();_allowExperimentalSkin=value;}}
        public static bool AllowCandidateSkin
        {get=>_allowCandidateSkin;set{if(value!=_allowCandidateSkin)CorpseWeights.Clear();_allowCandidateSkin=value;}}
#endif
        struct LocalPose
        {
            public Transform bone;
            public Vector3 position;
            public Quaternion rotation;
        }
        sealed class CorpseSkin
        {
            public SkinnedMeshRenderer renderer;
            public Mesh original,mesh;
            public Transform[] originalBones;
            public Transform originalRoot;
            public Transform originalParent;
            public Vector3 originalLocalPosition,originalLocalScale;
            public Quaternion originalLocalRotation;
            public Matrix4x4 restFromSource=Matrix4x4.identity;
            public GameObject rigidFrames;
            public Bounds bounds;
            public int[] contactBones;
            public Vector3[] initialJoints;
            public SkinQuality quality;
            public int repairShape=-1;
#if UNITY_EDITOR
            public Vector3[] handoffVertices;
#endif
        }
        sealed class CorpseBinding
        {
            public int influences;
            public int[] contacts;
            public BoneWeight[] four;
            public byte[] counts;
            public BoneWeight1[] all;
            public void Apply(Mesh mesh)
            {
                if(influences==4){mesh.boneWeights=four;return;}
                using(var countArray=new NativeArray<byte>(counts,Allocator.Temp))
                using(var weightArray=new NativeArray<BoneWeight1>(all,Allocator.Temp))
                    mesh.SetBoneWeights(countArray,weightArray);
            }
        }

        static Catalog _catalog;
        static int _active;
        static int _buildFrame=-1,_buildsThisFrame;
        static readonly Dictionary<Mesh,CorpseBinding> CorpseWeights=new Dictionary<Mesh,CorpseBinding>();
        static readonly Dictionary<Mesh,int[]> CorpseContacts=new Dictionary<Mesh,int[]>();
        const float StepSeconds = 1f / 60f;
        readonly Transform _view;
        readonly Profile _profile;
        readonly RoaCharacterView _character;
        RoaApocalypseCharacterSkin _skin;
        readonly List<Part> _parts = new List<Part>();
        readonly List<LocalPose> _rest = new List<LocalPose>();
        readonly List<LocalPose> _basePose = new List<LocalPose>();
        readonly List<Object> _ownedAssets = new List<Object>();
        readonly List<CorpseSkin> _corpseSkins=new List<CorpseSkin>();
        readonly List<SurfaceRestSample> _surfaceRestSamples=new List<SurfaceRestSample>();
        readonly Dictionary<SkinnedMeshRenderer,Mesh> _handoffSkins=new Dictionary<SkinnedMeshRenderer,Mesh>();
        readonly List<RoaCorpseWeapon> _weapons=new List<RoaCorpseWeapon>();
        readonly List<Collider> _environment=new List<Collider>();
        readonly Collider[] _overlap = new Collider[512];
        Scene _scene;
        PhysicsScene _physics;
        Animation _animation;
        Transform _rig;
        Transform _skinRoot;
        Matrix4x4 _bodyToSkinRoot;
        Vector3 _mainBoneScale;
        bool _started, _settled, _fallback, _disposed, _counted, _animationWasEnabled, _worldDisposed;
        bool _queuedPrefix;
        Matrix4x4 _posedViewMatrix;
        float _simulated, _accumulator, _quiet;
        public float RestWindowSeconds { get; private set; }
        public float RestWindowDrift { get; private set; }
        Vector3 _impulse;
        public bool Started => _started;
        public bool Settled => _settled;
        public bool OwnsPose => !_disposed && _started && (_settled || _basePose.Count>0 || _simulated >= _profile.blendSeconds);
        public bool Blending => _started && !_settled && _simulated < _profile.blendSeconds;
        public bool Isolated => _started && !_settled && _physics.IsValid() && !_physics.Equals(Physics.defaultPhysicsScene);
        public int BodyCount => _parts.Count;
        public int DynamicBodyCount => _settled ? 0 : _parts.Count+_weapons.Count;
        public int DroppedWeaponCount => _weapons.Count;
        public int ReleasedWeaponBodyContacts { get { int count=0;foreach(var weapon in _weapons)count+=weapon.ReleasedBodyContacts;return count; } }
        public IEnumerable<Transform> DroppedWeaponVisuals { get { foreach(var weapon in _weapons) yield return weapon.Visual; } }
        public float TailPenetration { get; private set; }
        public int TailCollisionPairs { get; private set; }
        public float AnatomicalPenetration { get; private set; }
        public int EnvironmentColliderCount { get; private set; }
        public float SimulatedSeconds => _simulated;
        public float MaximumJointError { get; private set; }
        public float MaximumBoneLengthError { get; private set; }
        public float InitialAnchorError { get; private set; }
        public float MaximumSpeed { get; private set; }
        public int SupportContacts { get; private set; }
        public string FastestPart { get; private set; }
        public float SkinRebindError { get; private set; }
        public int ReboundSkinCount=>_corpseSkins.Count;
        public int RepairedSkinCount { get { int count=0;foreach(var skin in _corpseSkins)if(skin.repairShape>=0)count++;return count; } }
        public Mesh OriginalCorpseMesh(SkinnedMeshRenderer renderer)
        {
            foreach(var skin in _corpseSkins)if(skin.renderer==renderer)return RoaCorpseMeshes.Readable(skin.original)??skin.original;
            return renderer.sharedMesh;
        }
        public Matrix4x4 CorpseRestFromSource(SkinnedMeshRenderer renderer)
        {foreach(var skin in _corpseSkins)if(skin.renderer==renderer)return skin.restFromSource;return Matrix4x4.identity;}
#if UNITY_EDITOR
        public Vector3[] HandoffCorpseVertices(SkinnedMeshRenderer renderer)
        {foreach(var skin in _corpseSkins)if(skin.renderer==renderer)return skin.handoffVertices;return null;}
        public Transform[] PhysicalBones()
        {var result=new Transform[_parts.Count];for(int i=0;i<result.Length;i++)result[i]=_parts[i].bone;return result;}
        public int[] CorpseContactOwners(SkinnedMeshRenderer renderer)
        {foreach(var skin in _corpseSkins)if(skin.renderer==renderer)return skin.contactBones;return null;}
        public Quaternion[] PhysicalJointFrames()
        {var result=new Quaternion[_parts.Count];for(int i=0;i<result.Length;i++)result[i]=_parts[i].parent==null?Quaternion.identity:_parts[i].frame;return result;}
        public Quaternion[] PhysicalNeutralRelatives()
        {var result=new Quaternion[_parts.Count];for(int i=0;i<result.Length;i++)result[i]=_parts[i].parent==null?Quaternion.identity:_parts[i].neutralRelative;return result;}
#endif
        public Vector3[] InitialJointPositions(SkinnedMeshRenderer renderer)
        {
            foreach(var skin in _corpseSkins)if(skin.renderer==renderer)return skin.initialJoints;
            return Array.Empty<Vector3>();
        }
        public int[] InitialJointParents()
        {
            var parents=new int[_parts.Count];
            for(int i=0;i<parents.Length;i++)parents[i]=_parts[i].parent==null?-1:_parts.IndexOf(_parts[i].parent);
            return parents;
        }
        public float MaximumAngularExcess { get; private set; }
        public readonly List<JointAngles> Angles=new List<JointAngles>();
        readonly Collider[] _supportOverlap = new Collider[32];
        public static int ActiveCount => _active;

        static Catalog Data
        {
            get
            {
                if (_catalog == null)
                {
                    TextAsset asset = Resources.Load<TextAsset>("RealmOfAshes/HybridRagdolls");
                    _catalog = asset != null ? JsonUtility.FromJson<Catalog>(asset.text) : new Catalog { profiles = Array.Empty<Profile>() };
                    var creatures=Resources.Load<TextAsset>("RealmOfAshes/CreatureRagdolls");
                    if(creatures!=null)
                    {
                        var profiles=new List<Profile>(_catalog.profiles);
                        profiles.AddRange(JsonUtility.FromJson<Catalog>(creatures.text).profiles);_catalog.profiles=profiles.ToArray();
                    }
                }
                return _catalog;
            }
        }

        public static Profile Find(string id)
        {
            foreach (Profile profile in Data.profiles) if (profile.id == id) return profile;
            return null;
        }
        public static Profile ForModel(string modelKey)
        {
            if(modelKey=="kromkaGari")return Find("gari");
            foreach(var profile in Data.profiles)
                if(profile.modelKeys!=null && Array.IndexOf(profile.modelKeys,modelKey)>=0)return profile;
            return null;
        }

        public RoaHybridRagdoll(Transform view, Profile profile, Vector3 impulse)
        {
            _view = view; _profile = profile; _impulse = impulse;
            _character = view.GetComponent<RoaCharacterView>();
            _skin = view.GetComponent<RoaApocalypseCharacterSkin>();
        }

        /// <returns>True while physics or its saved final pose owns presentation.</returns>
        public bool Tick(Animation animation, Transform actor, float deathElapsed, float dt)
        {
            if (_disposed || _fallback || _view == null) return false;
            // Gari's legacy Animation is disabled after handoff. Once frozen,
            // do not dirty every bone and reskin an unchanged corpse each frame.
            if(_settled && _basePose.Count>0)
            {
                // Owners may reset the visual root after emergence/grounding.
                // Keep frozen bones at their physical world pose when that
                // frame changes, without reskinning an unchanged body.
                if(!_posedViewMatrix.Equals(_view.localToWorldMatrix))ApplyPose();
                return true;
            }
            if (!_started)
            {
                AnimationState pending=animation!=null?animation["death"]:null;
                if(pending!=null && pending.time<.52f)_queuedPrefix=true;
                if (deathElapsed < _profile.animationSeconds || animation == null) return false;
                if(_queuedPrefix && pending!=null)
                {
                    // Waiting for this frame's build slot must not advance the
                    // legacy fall into a differently deformed bind surface.
                    // A corpse first observed late retains its existing pose.
                    pending.time=Mathf.Min(_profile.animationSeconds,pending.length-.001f);
                    animation.Sample();_skin?.SyncPose();
                }
                if (_character != null && !_character.Ready) return false;
                if (_skin == null) _skin=_view.GetComponent<RoaApocalypseCharacterSkin>();
                if (_buildFrame != Time.frameCount) { _buildFrame=Time.frameCount;_buildsThisFrame=0; }
                if (_buildsThisFrame >= Mathf.Max(1,Data.maxBuildsPerFrame)) return false;
                Camera camera = Camera.main;
                if (_active >= Data.maxActive || (camera != null &&
                    (camera.transform.position - _view.position).sqrMagnitude > Data.maxDistance * Data.maxDistance))
                { _fallback = true; return false; }
                _animation = animation;
                _rig = _skin != null ? _skin.PhysicalRigRoot : animation.transform;
                if (_rig == null) return false; // Late-loading visible skin.
                bool visible = false;
                foreach (Renderer r in _view.GetComponentsInChildren<Renderer>())
                    if (r.enabled && !r.forceRenderingOff) { visible = true; break; }
                if (!visible) return false;
                AnimationState death=animation["death"];
                float clock=death!=null?death.time:0;
                if(death!=null && (Mathf.Abs(clock-_profile.animationSeconds)<.12f || clock<.52f))
                {
                    // Frame rate must not select a different crouched keyframe
                    // for the initial joint pose. Late-loaded corpses retain
                    // their current pose rather than rewinding a finished fall.
                    death.time=Mathf.Min(_profile.animationSeconds,death.length-.001f);
                    animation.Sample();_skin?.SyncPose();
                }
                bool built;
                try { built=Build(actor); }
                catch { Dispose();throw; }
                if (!built) { _fallback = true; Dispose(); return false; }
                if(death!=null)death.time=clock;
                _buildsThisFrame++;
                _started = true;
                _character?.UpdateCorpseAttachments(true);
            }
            if (!_settled)
            {
                if (!_physics.IsValid()) { Dispose(); return false; }
                _accumulator += Mathf.Clamp(dt, 0f, .1f);
                int steps = 0;
                while (_accumulator >= StepSeconds && steps++ < 6)
                {
                    if(_simulated>.12f)foreach(var weapon in _weapons)weapon.ReleaseClearContacts();
                    if(steps==1)foreach (Part part in _parts) if(!part.body.IsSleeping())part.contact.BeginStep();
                    if (_simulated > 1.6f && SupportContacts > 0)
                        foreach (Part part in _parts)
                        {
                            float drag=Mathf.Lerp(1f,6f,Mathf.Clamp01((_simulated-1.6f)/1.6f));
                            if(_simulated>_profile.maximumSeconds)drag=24f;
                            // A grounded torso must not apply its braking to
                            // paws still falling. That froze suspended limbs
                            // before gravity could rotate their free joints.
                            if(_simulated<=_profile.maximumSeconds && _profile.anatomicalMass && (part.definition.bone.StartsWith("Front") || part.definition.bone.StartsWith("Rear")) && part.contact.StaticSupportContacts==0 &&
                                part.contact.DynamicSupportContacts==0)drag=.6f;
                            part.body.linearDamping=drag; part.body.angularDamping=drag;
                            if(part.joint!=null)
                            {
                                float elastic=1-Mathf.Clamp01((_simulated-1.6f)/1.4f);
                                float passive=Mathf.Min(1,part.body.mass/.5f);
                                part.joint.angularXDrive=new JointDrive{positionSpring=.8f*elastic*passive,positionDamper=.2f*passive,maximumForce=1.5f*passive};
                                part.joint.angularYZDrive=new JointDrive{positionSpring=.3f*elastic*passive,positionDamper=.15f*passive,maximumForce=.6f*passive};
                            }
                        }
                    // При затяжном падении Рыхляка контакт задней лапы со склоном
                    // может раскачивать сустав у предела сгибания. Уточняем только
                    // финальную фазу, сохраняя обычную стоимость коротких падений.
                    bool refineHock = _profile.id=="rykhlyak" && _simulated>_profile.maximumSeconds;
                    int substeps=_profile.id=="rat" || _profile.id=="dustling" || refineHock?4:
                        _profile.id!="human" && _profile.id!="gari"?2:1;
                    for(int substep=0;substep<substeps;substep++)_physics.Simulate(StepSeconds/substeps);
                    _simulated += StepSeconds; _accumulator -= StepSeconds;
                    MeasureSimulation();
                    // Constraint/contact velocities can oscillate while every
                    // visible link stays still. Also accept a bounded pose over
                    // time, never an instantaneous zero or an arbitrary timeout.
                    bool quiet = (MaximumSpeed < .18f || RestWindowSeconds>=.35f) && MaximumAngularExcess < 3f && SupportContacts > 0;
                    _quiet = quiet ? _quiet + StepSeconds : 0f;
                    if (_simulated >= _profile.minimumSeconds && _quiet >= .25f)
                    { Freeze(); break; }
                    if(_simulated>10f) { Dispose();_fallback=true;return false; }
                }
            }
            ApplyPose();
            return true;
        }

        Transform Bone(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_skin != null) return _skin.PhysicalBone(key);
            foreach (Transform t in _rig.GetComponentsInChildren<Transform>(true)) if (t.name == key) return t;
            return null;
        }

        bool Build(Transform actor)
        {
            // Validate the full authored skeleton before allocating a physics scene.
            bool complete=true;
            foreach (PartDefinition def in _profile.parts)
                if (Bone(def.bone) == null || (!string.IsNullOrEmpty(def.end) && Bone(def.end)==null))
                {Debug.LogWarning("[Ragdoll] Missing anatomical bone: "+def.bone+" -> "+def.end);complete=false;}
            if(!complete)return false;
            _scene = SceneManager.CreateScene("CorpsePhysics:" + Guid.NewGuid().ToString("N"), new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            _physics = _scene.GetPhysicsScene();
            _active++; _counted = true;
            foreach (Transform bone in _rig.GetComponentsInChildren<Transform>(true))
                _rest.Add(new LocalPose { bone=bone, position=bone.localPosition, rotation=bone.localRotation });
            _animationWasEnabled=_animation.enabled;
            PreparePhysicalPivots();
            var material = new PhysicsMaterial("Corpse friction") { dynamicFriction=.35f, staticFriction=.4f,
                bounciness=0, frictionCombine=PhysicsMaterialCombine.Minimum, bounceCombine=PhysicsMaterialCombine.Minimum };
            _ownedAssets.Add(material);
            var palmMaterial=new PhysicsMaterial("Relaxed palm contact") { dynamicFriction=.05f,staticFriction=.08f,
                bounciness=0,frictionCombine=PhysicsMaterialCombine.Minimum,bounceCombine=PhysicsMaterialCombine.Minimum };
            _ownedAssets.Add(palmMaterial);
            foreach (PartDefinition def in _profile.parts)
            {
                Transform bone = Bone(def.bone), end = Bone(def.end);
                Vector3 direction = end != null ? end.position - bone.position
                    : bone.up * def.length;
                float length = Mathf.Max(def.radius<.025f?.002f:.04f, direction.magnitude);
                if (direction.sqrMagnitude < .00001f) direction = _view.up * .08f;
                GameObject proxy = NewObject(def.bone);
                proxy.transform.SetPositionAndRotation(bone.position, bone.rotation);
                Rigidbody body = proxy.AddComponent<Rigidbody>();
                body.mass = Mathf.Max(.01f, def.mass);
                body.useGravity=true;body.isKinematic=false;
                body.linearDamping = 1f; body.angularDamping = 2f;
                body.solverIterations = _profile.anatomicalMass?48:24;
                body.solverVelocityIterations = _profile.anatomicalMass?24:16;
                body.maxDepenetrationVelocity = 1.2f;
                body.maxAngularVelocity = 8;
                body.sleepThreshold=.025f;
                body.collisionDetectionMode = CollisionDetectionMode.Discrete;
                // Child collider has unit world scale and its own longitudinal axis.
                var shape = new GameObject("Shape"); shape.transform.SetParent(proxy.transform,false);
                shape.transform.rotation = Quaternion.FromToRotation(Vector3.up, direction.normalized);
                CapsuleCollider collider = shape.AddComponent<CapsuleCollider>();
                collider.radius = def.radius;
                collider.height = Mathf.Max(2f * def.radius, length + def.radius * .35f);
                collider.center = new Vector3(0, length*.5f, 0);
                collider.sharedMaterial = def.bone.StartsWith("hand")?palmMaterial:material;
                collider.contactOffset = Mathf.Min(.008f,def.radius*.15f);
                if(def.centerForward!=0)
                    body.centerOfMass=body.transform.InverseTransformPoint(
                        collider.transform.TransformPoint(collider.center)+_view.forward*def.centerForward);
                _parts.Add(new Part { bone=bone, body=body, collider=collider,
                    contact=proxy.AddComponent<RoaRagdollContact>(), position=bone.position, rotation=bone.rotation,
                    end=bone.position+direction,definition=def });
            }
            var byBone = new Dictionary<Transform,Part>();
            foreach (Part part in _parts) byBone.Add(part.bone,part);
            _skinRoot=Bone(!string.IsNullOrEmpty(_profile.rootBone)?_profile.rootBone:_profile.id=="gari"?"Root":"root");
            if(_skinRoot!=null && _skinRoot!=_parts[0].bone)
            {
                _bodyToSkinRoot=_parts[0].bone.worldToLocalMatrix*_skinRoot.localToWorldMatrix;
                _mainBoneScale=_parts[0].bone.lossyScale;
            }
            ReadNeutralPose();
            if(!PrepareCorpseSkin())return false;
            // Human support is anatomical. Hair, coat hems, armour silhouette
            // and sleeves must never inflate a capsule or move its mass centre.
            if(_profile.id!="human")FitVisibleSkin(byBone);
            if(_profile.anatomicalMass)foreach(Part part in _parts)
            {
                if(_profile.id!="gari" && part.surfaceHull!=null)
                {
                    // The reviewed flesh hull, rather than an off-axis capsule,
                    // defines the inertia of irregular hocks and feet. Self
                    // contact proxies are added later and carry no extra mass.
                    part.body.ResetCenterOfMass();part.body.ResetInertiaTensor();
                    Vector3 fleshCenter=part.body.centerOfMass,fleshInertia=part.body.inertiaTensor;
                    Quaternion fleshRotation=part.body.inertiaTensorRotation;
                    // Reset selects automatic compound updates. Lock these
                    // measured flesh properties before adding self-contact
                    // proxies, which must not change the body's mass geometry.
                    part.body.centerOfMass=fleshCenter;part.body.inertiaTensor=fleshInertia;part.body.inertiaTensorRotation=fleshRotation;
                    continue;
                }
                // Contact bounds include armour plates and spikes. Their empty
                // enclosing volume must not move flesh mass or make paws hard
                // to rotate. Mass follows the anatomical bone segment instead.
                float length=Vector3.Distance(part.position,part.end),radius=part.definition.radius;
                bool fittedMass=part.definition.bone.StartsWith("Tail") || part.definition.bone.Contains("Foot") || part.definition.bone=="Head";
                part.body.centerOfMass=part.body.transform.InverseTransformPoint(fittedMass?
                    part.collider.transform.TransformPoint(part.collider.center):(part.position+part.end)*.5f);
                if(fittedMass){radius=part.collider.radius;length=part.collider.height;}
                float transverse=part.body.mass*(3*radius*radius+length*length)/12;
                float axial=part.body.mass*radius*radius*.5f;
                part.body.inertiaTensorRotation=Quaternion.Inverse(part.body.rotation)*part.collider.transform.rotation;
                float minimum=part.body.mass<.5f?.0000001f:.001f;
                part.body.inertiaTensor=new Vector3(Mathf.Max(minimum,transverse),Mathf.Max(minimum,axial),Mathf.Max(minimum,transverse));
            }
            if(_profile.id!="human")foreach(Part part in _parts)
            {
                if(_profile.id!="gari" && part.surfaceHull!=null)
                {
                    // The same reviewed flesh must collide with terrain and
                    // other limbs. A second axial capsule gives offset hocks
                    // contradictory contact positions and persistent torque.
                    part.selfCollider=part.surfaceHull;continue;
                }
                var shape=new GameObject("Anatomical self contact");shape.transform.SetParent(part.body.transform,false);
                shape.transform.SetPositionAndRotation(part.collider.transform.position,part.collider.transform.rotation);
                var c=shape.AddComponent<CapsuleCollider>();c.radius=part.definition.radius;
                float length=Vector3.Distance(part.position,part.end);
                c.height=Mathf.Max(c.radius*2,length+c.radius*.35f);c.center=Vector3.up*(length*.5f);
                if(part.definition.bone.Contains("Foot"))
                {c.center=part.collider.center;c.height=Mathf.Max(c.radius*2,part.collider.height);}
                c.sharedMaterial=material;c.contactOffset=Mathf.Min(.003f,c.radius*.1f);part.selfCollider=c;
            }
            // PhysX records the reference frames when the joint is created.
            // Use the anatomical neutral pose, never the bent death handoff.
            foreach(Part part in _parts)
                part.body.transform.SetPositionAndRotation(part.neutralPosition,part.neutralRotation);
            for (int i=0;i<_parts.Count;i++)
            {
                Part part = _parts[i]; PartDefinition def = _profile.parts[i];
                if(!string.IsNullOrEmpty(def.parentBone))
                {
                    if(!byBone.TryGetValue(Bone(def.parentBone),out Part explicitParent))throw new InvalidOperationException("Unknown physical parent "+def.parentBone);
                    part.parent=explicitParent;
                }
                else
                for (Transform ancestor=part.bone.parent;ancestor!=null;ancestor=ancestor.parent)
                    if (byBone.TryGetValue(ancestor,out Part parent)) { part.parent=parent; break; }
                if (part.parent == null) continue;
                var joint = part.body.gameObject.AddComponent<ConfigurableJoint>(); part.joint=joint;
                joint.connectedBody = part.parent.body;
                joint.autoConfigureConnectedAnchor=false;
                joint.anchor=Vector3.zero;
                joint.connectedAnchor=part.parent.body.transform.InverseTransformPoint(part.neutralPosition);
                Vector3 hingeAxis=AnatomicalHingeAxis(part);
                if((_profile.id=="human" || _profile.id=="burned") && (def.bone.StartsWith("upperarm") || def.bone.StartsWith("lowerarm") ||
                    def.bone.StartsWith("hand") || def.bone.StartsWith("thigh")))hingeAxis=-hingeAxis;
                Vector3 neutralSegment=part.neutralRotation*(Quaternion.Inverse(part.rotation)*(part.end-part.position));
                Vector3 secondary=Vector3.ProjectOnPlane(neutralSegment,hingeAxis).normalized;
                if(secondary.sqrMagnitude<.01f)secondary=Vector3.ProjectOnPlane(_view.up,hingeAxis).normalized;
                joint.axis=part.body.transform.InverseTransformDirection(hingeAxis);
                joint.secondaryAxis=part.body.transform.InverseTransformDirection(secondary);
                part.frame=Quaternion.LookRotation(Vector3.Cross(joint.axis,joint.secondaryAxis),joint.secondaryAxis);
                part.neutralRelative=Quaternion.Inverse(part.parent.neutralRotation)*part.neutralRotation;
                part.angles=new JointAngles{bone=def.bone,low=def.low,high=def.high,twistLimit=def.twist,sideLimit=def.side};
                Angles.Add(part.angles);
                joint.xMotion=joint.yMotion=joint.zMotion=ConfigurableJointMotion.Locked;
                joint.angularXMotion=ConfigurableJointMotion.Limited;
                joint.angularYMotion=def.twist>0 ? ConfigurableJointMotion.Limited : ConfigurableJointMotion.Locked;
                joint.angularZMotion=def.side>0 ? ConfigurableJointMotion.Limited : ConfigurableJointMotion.Locked;
                // PhysX expresses the connected frame relative to this body;
                // our authored flexion is this bone relative to its parent.
                // Keep the solver stops slightly inside the authored maximum:
                // contact pressure must not push a wrist beyond its safe range.
                bool tinyJoints=_profile.id=="rat" || _profile.id=="dustling";
                float margin=tinyJoints?8:4;
                joint.lowAngularXLimit=new SoftJointLimit { limit=-def.high+margin,contactDistance=1 };
                joint.highAngularXLimit=new SoftJointLimit { limit=-def.low-margin,contactDistance=1 };
                joint.angularYLimit=new SoftJointLimit { limit=Mathf.Max(.5f,def.twist-margin),contactDistance=1 };
                joint.angularZLimit=new SoftJointLimit { limit=Mathf.Max(.5f,def.side-margin),contactDistance=1 };
                // Weak passive joint elasticity, subordinate to gravity. This
                // releases knees/wrists from friction-supported crouching poses;
                // it cannot hold the chest or head upright like an active muscle.
                float passive=Mathf.Min(1,part.body.mass/.5f);
                joint.angularXDrive=new JointDrive{positionSpring=.8f*passive,positionDamper=.2f*passive,maximumForce=1.5f*passive};
                joint.angularYZDrive=new JointDrive{positionSpring=.3f*passive,positionDamper=.15f*passive,maximumForce=.6f*passive};
                joint.enablePreprocessing=_profile.id!="human" && _profile.id!="gari"; joint.enableCollision=false;
                joint.projectionMode=JointProjectionMode.PositionAndRotation;
                joint.projectionDistance=tinyJoints?Mathf.Min(.005f,Mathf.Min(def.radius,part.parent.definition.radius)*.1f):.005f;
                joint.projectionAngle=tinyJoints?.05f:_profile.id=="human" || _profile.id=="gari"?1:.2f;
            }
            foreach(Part part in _parts)
            {
                part.body.position=part.position;part.body.rotation=part.rotation;
                part.body.transform.SetPositionAndRotation(part.position,part.rotation);
            }
            foreach(Part part in _parts)if(part.joint!=null)
                InitialAnchorError=Mathf.Max(InitialAnchorError,Vector3.Distance(
                    part.body.transform.TransformPoint(part.joint.anchor),
                    part.parent.body.transform.TransformPoint(part.joint.connectedAnchor)));
            // Ignore the two nearest links of a flesh chain. With broad clothing
            // capsules, hand/upper-arm or forearm/chest contacts otherwise form
            // a rigid strut before the elbow can relax. Distant human parts
            // still collide (e.g. a hand resting on the chest).
            for(int i=0;i<_parts.Count;i++) for(int j=i+1;j<_parts.Count;j++)
            {
                Part a=_parts[i],b=_parts[j];
                bool adjacent=a.parent==b || b.parent==a || a.parent?.parent==b || b.parent?.parent==a;
                bool overlap=Physics.ComputePenetration(a.collider,a.collider.transform.position,a.collider.transform.rotation,
                    b.collider,b.collider.transform.position,b.collider.transform.rotation,out _,out _);
                // Gari's broad fur/plate capsules overlap anatomically close
                // limb chains. They are environment proxies, not separate flesh
                // volumes: self collision wedges the muzzle against a foreleg.
                Physics.IgnoreCollision(a.collider,b.collider,_profile.id!="human" || adjacent || overlap);
                if(a.selfCollider!=null)Physics.IgnoreCollision(a.selfCollider,b.collider,true);
                if(b.selfCollider!=null)Physics.IgnoreCollision(b.selfCollider,a.collider,true);
                if(a.selfCollider!=null && b.selfCollider!=null)
                {
                    bool tailBody=IsTailBodyPair(a,b);
                    bool fleshOverlap=Physics.ComputePenetration(a.selfCollider,a.selfCollider.transform.position,a.selfCollider.transform.rotation,
                        b.selfCollider,b.selfCollider.transform.position,b.selfCollider.transform.rotation,out _,out _);
                    Physics.IgnoreCollision(a.selfCollider,b.selfCollider,!tailBody && (adjacent || fleshOverlap));
                    if(tailBody)TailCollisionPairs++;
                }
            }
            CopyEnvironment(actor);
            foreach(Part part in _parts)
            {
                Vector3 centerLocal=part.body.centerOfMass,inertia=part.body.inertiaTensor;
                Masses.Add(new MassProperties{bone=part.definition.bone,kilograms=part.body.mass,
                    gravity=part.body.useGravity,kinematic=part.body.isKinematic,
                    centerLocal=new[]{centerLocal.x,centerLocal.y,centerLocal.z},inertia=new[]{inertia.x,inertia.y,inertia.z}});
            }
            foreach(Part part in _parts)if(part.selfCollider!=null && part.selfCollider!=part.surfaceHull)
                foreach(Collider environment in _environment)Physics.IgnoreCollision(part.selfCollider,environment,true);
            foreach(Part part in _parts)if(_profile.id=="gari" && part.surfaceHull!=null)
                foreach(Part other in _parts)if(other!=part)
                    foreach(Collider shape in other.body.GetComponentsInChildren<Collider>())
                        Physics.IgnoreCollision(part.surfaceHull,shape,true);
            if(_character!=null)
                foreach(Transform visual in _character.DeathDropVisuals())
                {
                    var weapon=new RoaCorpseWeapon(visual,NewObject("Dropped weapon physics"),_view,material);
                    if(!weapon.Ready){weapon.Dispose();continue;}
                    foreach(Part part in _parts)foreach(Collider shape in weapon.Colliders)
                        weapon.DeferBodyContact(shape,part.collider);
                    weapon.Body.linearVelocity=Vector3.ProjectOnPlane(_impulse,Vector3.up).normalized*.35f;
                    weapon.Body.angularVelocity=_view.right*2.5f;
                    _weapons.Add(weapon);
                }
            Vector3 away = Vector3.ProjectOnPlane(_impulse,Vector3.up);
            if(away.sqrMagnitude<.01f) away=-_view.forward;
            Vector3 standingAxis=_profile.id!="human" ? (_skinRoot!=null?_skinRoot.up:_parts[0].bone.up)
                : Bone("spine_03").position-_parts[0].bone.position;
            Vector3 lean=Vector3.ProjectOnPlane(standingAxis,Vector3.up);
            if(lean.sqrMagnitude<.001f)lean=away.normalized;
            lean.Normalize();
            if(_profile.id=="human" || _profile.id=="burned")lean=(lean+_view.right*.9f).normalized;
            else lean=(_view.right*.9f+away.normalized*.2f).normalized;
            Vector3 velocity=away.normalized*_profile.backVelocity+lean*_profile.sideVelocity;
            Vector3 angular=Vector3.Cross(Vector3.up,lean)*(_profile.id=="gari"?1.6f:2.8f);
            Vector3 center=Vector3.zero;float totalMass=0;
            foreach(Part part in _parts){center+=part.body.worldCenterOfMass*part.body.mass;totalMass+=part.body.mass;}
            center/=totalMass;
            foreach(Part part in _parts)
            {
                // Coherent whole-body angular momentum: spinning each bone in
                // place with equal linear velocity makes the anchors cancel
                // the intended tumble and leaves a rigid straight-arm brace.
                part.body.linearVelocity=velocity+Vector3.Cross(angular,part.body.worldCenterOfMass-center);
                // Continue the authored loss of balance, never right the actor
                // with an impulse opposed to the falling animation.
                part.body.angularVelocity=angular;
                if(_profile.foldVelocity>0 && part.joint!=null)
                {
                    string key=part.definition.bone;
                    float fold=key.StartsWith("lowerarm")?1:key.StartsWith("hand") || key=="head"?.3f:0;
                    if(_profile.id=="gari")fold=key.StartsWith("FrontLower")?-1:key.StartsWith("RearLower")?.6f:0;
                    else if(_profile.id!="human")
                    {
                        bool flexor=key.StartsWith("lowerarm") || key.StartsWith("calf") ||
                            key.Contains("Lower") || key.Contains("LowLeg") || key.Contains("Tibia");
                        if(flexor)
                        {
                            // Authored rigs use different hinge signs. Let the
                            // falling side lose support in its permitted bend,
                            // rather than pushing a knee into its straight stop.
                            float sign=Mathf.Abs(part.definition.low)>Mathf.Abs(part.definition.high)?-1:1;
                            float fallingSide=Vector3.Dot(part.neutralPosition-center,lean);
                            fold=sign*(fallingSide>0?1:.55f);
                        }
                    }
                    // Initial loss of muscle tone breaks the straight-arm brace
                    // inherited from mocap. This is a single velocity impulse,
                    // not a motor holding a scripted corpse pose afterwards.
                    part.body.angularVelocity+=part.body.transform.TransformDirection(part.joint.axis)*(_profile.foldVelocity*fold);
                }
            }
            MeasureSimulation();
            foreach(var angle in Angles)InitialAngles.Add(new JointAngles{bone=angle.bone,flexion=angle.flexion,twist=angle.twist,side=angle.side,
                low=angle.low,high=angle.high,twistLimit=angle.twistLimit,sideLimit=angle.sideLimit,excess=angle.excess});
            return true;
        }

        Vector3 AnatomicalHingeAxis(Part part)
        {
            string name=part.definition.bone;
            // Hind knees bend opposite to the front elbows in these rigs.
            // Keeping +X for both chains allowed extension and stopped the
            // rear knee at only five degrees of real flexion.
            if(_profile.id!="gari" && name.StartsWith("RearLower"))return -_view.right;
            if(_profile.id!="dustling" || !name.Contains("."))return _view.right;
            string side=name.Substring(name.LastIndexOf('.'));
            string chain=name.StartsWith("Front")?"Front":name.StartsWith("Middle")?"Middle":name.StartsWith("Rear")?"Rear":null;
            if(chain==null)return _view.right;
            Part a=_parts.Find(p=>p.definition.bone==chain+"Coxa"+side),b=_parts.Find(p=>p.definition.bone==chain+"Femur"+side),
                c=_parts.Find(p=>p.definition.bone==chain+"Tibia"+side),d=_parts.Find(p=>p.definition.bone==chain+"Tarsus"+side);
            if(a==null || b==null || c==null || d==null)throw new InvalidOperationException("Incomplete insect hinge chain: "+name);
            bool upper=name.Contains("Coxa") || name.Contains("Femur");
            Vector3 first=upper?b.neutralPosition-a.neutralPosition:name.Contains("Tibia")?c.neutralPosition-b.neutralPosition:d.neutralPosition-c.neutralPosition;
            Vector3 second=upper?c.neutralPosition-b.neutralPosition:name.Contains("Tibia")?d.neutralPosition-c.neutralPosition:d.neutralRotation*Vector3.up;
            Vector3 preferred=_view.forward*((side==".L")==upper?1:-1),axis=Vector3.Cross(first,second);
            if(axis.sqrMagnitude<1e-10f)axis=Vector3.ProjectOnPlane(preferred,first.normalized);
            if(axis.sqrMagnitude<1e-10f)axis=Vector3.Cross(first,_view.up);
            if(Vector3.Dot(axis,preferred)<0)axis=-axis;
            return axis.normalized;
        }

        void ReadNeutralPose()
        {
            var rest=new Dictionary<Transform,Matrix4x4>();
            foreach(var renderer in _view.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(renderer.sharedMesh==null)continue;
                var bind=renderer.sharedMesh.bindposes;var bones=renderer.bones;
                for(int i=0;i<bind.Length && i<bones.Length;i++)
                    if(bones[i]!=null && !rest.ContainsKey(bones[i]))
                        rest[bones[i]]=RoaCorpseBindFrames.WorldFrame(renderer)*bind[i].inverse;
            }
            foreach(Part part in _parts)
            {
                if(rest.TryGetValue(part.bone,out Matrix4x4 matrix))
                {part.neutralPosition=matrix.GetColumn(3);part.neutralRotation=matrix.rotation;}
                else {part.neutralPosition=part.position;part.neutralRotation=part.rotation;}
                if(part.definition.skinPivot!=null && part.definition.skinPivot.Length==3)
                    foreach(var skin in _handoffSkins.Keys)
                        if(Array.IndexOf(skin.bones,part.bone)>=0)
                        {var p=part.definition.skinPivot;part.neutralPosition=skin.transform.TransformPoint(new Vector3(p[0],p[1],p[2]));break;}
            }
            if(_profile.id!="human")return;
            // Synty's bind pose has outstretched arms. The shoulder's neutral
            // frame is a relaxed hanging arm; elbows/wrists keep bind relations.
            foreach(string suffix in new[]{"_l","_r"})
            {
                Part shoulder=_parts.Find(p=>p.definition.bone=="upperarm"+suffix);
                Part elbow=_parts.Find(p=>p.definition.bone=="lowerarm"+suffix);
                if(shoulder==null || elbow==null)continue;
                Quaternion down=Quaternion.FromToRotation(elbow.neutralPosition-shoulder.neutralPosition,-_view.up);
                foreach(Part part in _parts)
                    if(part==shoulder || part.bone.IsChildOf(shoulder.bone))
                    {
                        part.neutralPosition=shoulder.neutralPosition+down*(part.neutralPosition-shoulder.neutralPosition);
                        part.neutralRotation=down*part.neutralRotation;
                    }
            }
        }

        void PreparePhysicalPivots()
        {
            // Keep the accepted visible handoff before moving temporary pivots.
            // The sculpt has asymmetric planted legs; the original symmetric
            // animation rig put some hinges up to 28 cm outside the joint.
            var targets=new Dictionary<Transform,Vector3>();
            var neutral=new Dictionary<Transform,Vector3>();
            var rotations=new Dictionary<Transform,Quaternion>();
            var restFrames=new Dictionary<Transform,Matrix4x4>();
            foreach(var skin in _view.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh==null)continue;
                var baked=new Mesh();RoaCorpseBindFrames.BakeLocal(skin,baked);_handoffSkins.Add(skin,baked);
                var bones=skin.bones;var bind=skin.sharedMesh.bindposes;
                for(int i=0;i<bones.Length;i++)if(bones[i]!=null && !restFrames.ContainsKey(bones[i]))
                    restFrames[bones[i]]=RoaCorpseBindFrames.WorldFrame(skin)*bind[i].inverse;
                foreach(var def in _profile.parts)
                {
                    Transform bone=Bone(def.bone);int index=Array.IndexOf(bones,bone);
                    if(index<0)continue;
                    if(targets.ContainsKey(bone))continue;
                    Vector3 point=bone.position;
                    if(index>=0)
                    {
                        Matrix4x4 rest=RoaCorpseBindFrames.WorldFrame(skin)*bind[index].inverse;
                        rotations[bone]=rest.rotation;neutral[bone]=rest.GetColumn(3);
                    }
                    if(index>=0 && def.skinPivot!=null && def.skinPivot.Length==3)
                    {
                        var p=def.skinPivot;var position=new Vector3(p[0],p[1],p[2]);
                        neutral[bone]=skin.transform.TransformPoint(position);
                        point=(bone.localToWorldMatrix*bind[index]).MultiplyPoint3x4(position);
                    }
                    targets.Add(bone,point);
                }
            }
            var capturedRotations=new Dictionary<Transform,Quaternion>();
            foreach(var bone in targets.Keys)capturedRotations[bone]=bone.rotation;
            // Build the new chain through each parent's captured rotation.
            // Using the child's old skin matrix independently can separate
            // the two anchors of a moved hinge in a late, bent death pose.
            foreach(var def in _profile.parts)
            {
                Transform bone=Bone(def.bone),parent=!string.IsNullOrEmpty(def.parentBone)?Bone(def.parentBone):bone.parent;
                while(parent!=null && !targets.ContainsKey(parent))parent=parent.parent;
                if(parent!=null && neutral.ContainsKey(bone) && neutral.ContainsKey(parent))
                    targets[bone]=targets[parent]+parent.rotation*Quaternion.Inverse(rotations[parent])*(neutral[bone]-neutral[parent]);
            }
            if(_profile.id!="gari")foreach(var pair in restFrames)
            {
                Transform bone=pair.Key;
                if(targets.ContainsKey(bone) || bone.parent==null || !restFrames.TryGetValue(bone.parent,out var parentFrame))continue;
                // Intermediate clavicles, spine links and IK controls retain
                // bind lengths instead of a retargeted crouch's compensation.
                Matrix4x4 local=parentFrame.inverse*pair.Value;
                bone.localPosition=local.GetColumn(3);bone.localRotation=local.rotation;
            }
            foreach(var def in _profile.parts)
            {Transform bone=Bone(def.bone);if(targets.TryGetValue(bone,out var point))bone.SetPositionAndRotation(point,capturedRotations[bone]);}
            foreach(Transform bone in _rig.GetComponentsInChildren<Transform>(true))
                _basePose.Add(new LocalPose{bone=bone,position=bone.localPosition,rotation=bone.localRotation});
            // The authored prefix has already played. Blend from this captured
            // pose, without another animation sample restoring old hinge origins.
            _animation.enabled=false;
        }

        bool PrepareCorpseSkin()
        {
            foreach(var skin in _view.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh original=skin.sharedMesh;
                if(!skin.enabled || !skin.gameObject.activeInHierarchy || original==null)continue;
                Mesh authored=RoaCorpseMeshes.Readable(original);
                if(authored==null){Debug.LogWarning("[Ragdoll] Missing readable authored mesh: "+original.name);return false;}
                Transform[] bones=skin.bones;
                int[] contacts=null;
                if(_profile.id=="gari" && !CorpseContacts.TryGetValue(original,out contacts))
                {
                    try { contacts=ReadGariContacts(original,bones); }
                    catch(Exception error)
                    { Debug.LogWarning("[Ragdoll] Gari anatomy unavailable: "+error.Message);return false; }
                    if(CorpseContacts.Count>=8)CorpseContacts.Clear();CorpseContacts[original]=contacts;
                }
                if(!CorpseWeights.TryGetValue(original,out CorpseBinding weights))
                {
                    try
                    {
                        if(_profile.id=="gari")weights=ReadGariSkin(authored,bones);
                        else
                        {
                            TextAsset file=RoaCorpseMeshes.Binding(_profile.id,authored);
                            if(file!=null)weights=ReadGenericSkin(file,authored,bones);
#if UNITY_EDITOR
                            else if(AllowExperimentalSkin)
                                weights=SmoothCorpseBinding(authored,_profile.id!="human"?AnatomicalOwners(authored,skin):null);
#endif
                            else throw new InvalidOperationException("Missing authored corpse binding: "+_profile.id+"|"+RoaCorpseMeshes.Key(authored));
                        }
                    }
                    catch(Exception error)
                    { Debug.LogWarning("[Ragdoll] Corpse skin unavailable: "+error.Message);return false; }
                    if(CorpseWeights.Count>=8)CorpseWeights.Clear();CorpseWeights[original]=weights;
                }
                if(_profile.id!="gari")contacts=weights.contacts;
                if(!_handoffSkins.TryGetValue(skin,out Mesh baked)){baked=new Mesh();RoaCorpseBindFrames.BakeLocal(skin,baked);}
                else _handoffSkins.Remove(skin);
                Mesh mesh=NewCorpseMesh(authored);
                var entry=new CorpseSkin{renderer=skin,original=original,mesh=mesh,bounds=skin.localBounds,
                    quality=skin.quality,contactBones=contacts};
                _corpseSkins.Add(entry);_ownedAssets.Add(baked);
#if UNITY_EDITOR
                entry.handoffVertices=baked.vertices;
#endif
                Mesh canonical=null;int repairShape=-1;Matrix4x4 handoffFromOriginal=Matrix4x4.identity;
                if(_profile.id!="gari")
                {
                    // Keep authored bind frames. Rebaking a bent handoff as the
                    // rest mesh applies its shoulder/hip compression a second
                    // time when the body falls. Only the short transition delta
                    // is expressed in bind space; it fades before settling.
                    mesh.bindposes=authored.bindposes;

                    weights.Apply(mesh);skin.quality=SkinQuality.Auto;skin.sharedMesh=mesh;
                    var corrected=new Mesh();RoaCorpseBindFrames.BakeLocal(skin,corrected);
                    var observedSurface=baked.vertices;
                    if(entry.originalBones!=null)for(int v=0;v<observedSurface.Length;v++)observedSurface[v]=handoffFromOriginal.MultiplyPoint3x4(observedSurface[v]);
                    var canonicalSurface=corrected.vertices;var delta=new Vector3[observedSurface.Length];
                    var bindings=mesh.bindposes;var matrices=new Matrix4x4[bones.Length];
                    for(int i=0;i<matrices.Length;i++)matrices[i]=skin.transform.worldToLocalMatrix*bones[i].localToWorldMatrix*bindings[i];
                    var four=authored.boneWeights;int weightOffset=0;
                    for(int i=0;i<delta.Length;i++)
                    {
                        Matrix4x4 m=Matrix4x4.zero;
                        if(weights.influences>4)
                        {
                            for(int k=0;k<weights.counts[i];k++)
                            {var w=weights.all[weightOffset++];for(int j=0;j<16;j++)m[j]+=matrices[w.boneIndex][j]*w.weight;}
                        }
                        else
                        {
                            BoneWeight w=four[i];
                            for(int j=0;j<16;j++)m[j]=matrices[w.boneIndex0][j]*w.weight0+matrices[w.boneIndex1][j]*w.weight1+
                                matrices[w.boneIndex2][j]*w.weight2+matrices[w.boneIndex3][j]*w.weight3;
                        }
                        delta[i]=m.inverse.MultiplyVector(observedSurface[i]-canonicalSurface[i]);
                    }
                    repairShape=mesh.blendShapeCount;mesh.AddBlendShapeFrame("Physical handoff",100,delta,null,null);
                    entry.repairShape=repairShape;skin.SetBlendShapeWeight(repairShape,100);Object.Destroy(corrected);
                    var verifyGeneric=new Mesh();RoaCorpseBindFrames.BakeLocal(skin,verifyGeneric);var verified=verifyGeneric.vertices;
                    for(int i=0;i<observedSurface.Length;i++)SkinRebindError=Mathf.Max(SkinRebindError,Vector3.Distance(observedSurface[i],verified[i]));
                    var initial=new Vector3[_parts.Count];
                    for(int i=0;i<initial.Length;i++)initial[i]=skin.transform.InverseTransformPoint(_parts[i].position);
                    entry.initialJoints=initial;Bounds genericBounds=mesh.bounds;genericBounds.Expand(4);skin.localBounds=genericBounds;
                    if(_profile.id=="listener")AddSurfaceRestSamples(skin,mesh,weights);
                    _ownedAssets.Remove(baked);Object.Destroy(baked);Object.Destroy(verifyGeneric);
                    continue;
                }
                if(_animation["death"]!=null && _animation["death"].time>.52f && Overstretched(authored,baked))
                {
                    // A late legacy frame can already contain a stretched paw.
                    // Reconstruct its surface with the authored anatomical skin,
                    // then blend from the observed frame during physical handoff.
                    var neutral=(Matrix4x4[])authored.bindposes.Clone();
                    foreach(Part part in _parts)
                    {
                        int index=Array.IndexOf(bones,part.bone);
                        if(index<0)continue;
                        neutral[index]=Matrix4x4.TRS(part.neutralPosition,part.neutralRotation,part.bone.lossyScale).inverse*skin.transform.localToWorldMatrix;
                    }
                    mesh.bindposes=neutral;weights.Apply(mesh);skin.quality=SkinQuality.Auto;skin.sharedMesh=mesh;
                    canonical=new Mesh();_ownedAssets.Add(canonical);RoaCorpseBindFrames.BakeLocal(skin,canonical);skin.sharedMesh=original;
                }
                // Rebind the actual visible handoff. Contact fitting must use
                // the same surface that subsequently follows the rigidbodies.
                Mesh surface=canonical!=null?canonical:baked;
                mesh.vertices=surface.vertices;mesh.normals=surface.normals;mesh.tangents=surface.tangents;
                if(canonical!=null)
                {
                    var observed=baked.vertices;var repaired=canonical.vertices;
                    var delta=new Vector3[observed.Length];
                    for(int i=0;i<delta.Length;i++)delta[i]=observed[i]-repaired[i];
                    repairShape=mesh.blendShapeCount;mesh.AddBlendShapeFrame("Physical handoff repair",100,delta,null,null);
                    _ownedAssets.Remove(canonical);Object.Destroy(canonical);
                }
                var bindposes=new Matrix4x4[bones.Length];
                for(int i=0;i<bones.Length;i++)bindposes[i]=bones[i].worldToLocalMatrix*skin.transform.localToWorldMatrix;
                mesh.bindposes=bindposes;mesh.RecalculateBounds();
                var joints=new Vector3[_parts.Count];
                for(int i=0;i<joints.Length;i++)joints[i]=skin.transform.InverseTransformPoint(_parts[i].position);
                entry.initialJoints=joints;entry.repairShape=repairShape;
                weights.Apply(mesh);
                if(weights.influences>4)skin.quality=SkinQuality.Auto;
                skin.sharedMesh=mesh;Bounds bounds=mesh.bounds;bounds.Expand(4f);skin.localBounds=bounds;
                if(repairShape>=0)skin.SetBlendShapeWeight(repairShape,100);
                var verify=new Mesh();RoaCorpseBindFrames.BakeLocal(skin,verify);Vector3[] before=baked.vertices,after=verify.vertices;
                for(int i=0;i<before.Length;i++)SkinRebindError=Mathf.Max(SkinRebindError,Vector3.Distance(before[i],after[i]));
                _ownedAssets.Remove(baked);Object.Destroy(baked);Object.Destroy(verify);
            }
            return _corpseSkins.Count>0;
        }

        CorpseBinding ReadGenericSkin(TextAsset asset,Mesh mesh,Transform[] bones)
        {
            using(var reader=new System.IO.BinaryReader(new System.IO.MemoryStream(asset.bytes)))
            using(var hash=System.Security.Cryptography.SHA256.Create())
            {
                if(System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8))!="ROACSK1\0")throw new InvalidOperationException("Unknown corpse binding format");
                byte[] expectedGeometry=RoaCorpseMeshes.Fingerprint(mesh);
                byte[] expectedProfile=hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(_profile)));
                foreach(byte expected in expectedGeometry)if(reader.ReadByte()!=expected)throw new InvalidOperationException("Corpse geometry fingerprint mismatch");
                foreach(byte expected in expectedProfile)if(reader.ReadByte()!=expected)throw new InvalidOperationException("Corpse profile fingerprint mismatch");
                int count=reader.ReadInt32();if(count<1 || count>256)throw new InvalidOperationException("Invalid corpse bone count");
                var map=new int[count];
                for(int i=0;i<count;i++)
                {
                    int length=reader.ReadInt32();if(length<1 || length>128)throw new InvalidOperationException("Invalid corpse bone name");
                    string name=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
                    map[i]=Array.FindIndex(bones,b=>b!=null && b.name==name);
                    if(map[i]<0)throw new InvalidOperationException("Missing corpse bone: "+name);
                }
                int unique=reader.ReadInt32();if(unique<1 || unique>mesh.vertexCount)throw new InvalidOperationException("Invalid corpse vertex palette");
                var palette=new BoneWeight1[unique*8];
                for(int i=0;i<unique;i++)
                {
                    var ids=new int[8];for(int k=0;k<8;k++){int id=reader.ReadUInt16();if(id>=count)throw new InvalidOperationException("Invalid corpse influence");ids[k]=map[id];}
                    float total=0;
                    for(int k=0;k<8;k++)
                    {float weight=reader.ReadSingle();if(float.IsNaN(weight) || float.IsInfinity(weight) || weight<0 || weight>1)throw new InvalidOperationException("Invalid corpse weight");total+=weight;palette[i*8+k]=new BoneWeight1{boneIndex=ids[k],weight=weight};}
                    if(Mathf.Abs(total-1)>.0001f)throw new InvalidOperationException("Unnormalised corpse weights");
                }
                int flat=reader.ReadInt32();if(flat!=mesh.vertexCount)throw new InvalidOperationException("Corpse topology mismatch");
                var counts=new byte[flat];var all=new BoneWeight1[flat*8];
                for(int i=0;i<flat;i++)
                {uint vertex=reader.ReadUInt32();if(vertex>=unique)throw new InvalidOperationException("Invalid corpse vertex remap");counts[i]=8;Array.Copy(palette,(int)vertex*8,all,i*8,8);}
                int contactCount=reader.ReadInt32();if(contactCount!=0 && contactCount!=flat)throw new InvalidOperationException("Corpse contact topology mismatch");
                int[] contacts=contactCount==0?null:new int[flat];
                for(int i=0;i<contactCount;i++){int owner=reader.ReadUInt16();if(owner>=count)throw new InvalidOperationException("Invalid corpse anatomical owner");contacts[i]=map[owner];}
                if(_profile.id!="human" && contacts==null)throw new InvalidOperationException("Missing independent anatomical contacts");
                if(reader.BaseStream.Position!=reader.BaseStream.Length)throw new InvalidOperationException("Trailing corpse binding bytes");
                return new CorpseBinding{influences=8,counts=counts,all=all,contacts=contacts};
            }
        }

#if UNITY_EDITOR
        int[] AnatomicalOwners(Mesh mesh,SkinnedMeshRenderer skin)
        {
            var vertices=mesh.vertices;var rigBones=skin.bones;var rigBind=mesh.bindposes;
            var segmentBones=new List<int>();var segmentStarts=new List<Vector3>();var segmentEnds=new List<Vector3>();
            foreach(var definition in _profile.parts)
            {
                int bone=Array.IndexOf(rigBones,Bone(definition.bone));if(bone<0)continue;
                Matrix4x4 frame=skin.transform.localToWorldMatrix*rigBind[bone].inverse;
                Vector3 a=frame.GetColumn(3),b;int end=Array.IndexOf(rigBones,Bone(definition.end));
                if(end>=0)b=(skin.transform.localToWorldMatrix*rigBind[end].inverse).GetColumn(3);
                else b=a+frame.rotation*Vector3.up*definition.length;
                segmentBones.Add(bone);segmentStarts.Add(a);segmentEnds.Add(b);
            }
            var owners=new int[vertices.Length];
            for(int i=0;i<vertices.Length;i++)
            {
                Vector3 point=skin.transform.TransformPoint(vertices[i]);float best=float.PositiveInfinity;int owner=-1;
                for(int segment=0;segment<segmentBones.Count;segment++)
                {
                    Vector3 a=segmentStarts[segment],axis=segmentEnds[segment]-a;
                    float t=Mathf.Clamp01(Vector3.Dot(point-a,axis)/Mathf.Max(.0000001f,axis.sqrMagnitude));
                    float distance=(point-a-axis*t).sqrMagnitude;
                    if(distance<best){best=distance;owner=segmentBones[segment];}
                }
                if(owner<0)throw new InvalidOperationException("No anatomical skin segment");owners[i]=owner;
            }
            return owners;
        }

        CorpseBinding SmoothCorpseBinding(Mesh mesh,int[] owners)
        {
            var vertices=mesh.vertices;int boneCount=mesh.bindposes.Length;
            var groups=new Dictionary<Vector3Int,int>();var groupIds=new int[vertices.Length];var members=new List<List<int>>();
            for(int i=0;i<vertices.Length;i++)
            {
                var p=vertices[i];var key=new Vector3Int(Mathf.RoundToInt(p.x*100000),Mathf.RoundToInt(p.y*100000),Mathf.RoundToInt(p.z*100000));
                if(!groups.TryGetValue(key,out int id)){id=members.Count;groups.Add(key,id);members.Add(new List<int>());}
                groupIds[i]=id;members[id].Add(i);
            }
            var neighbors=new Dictionary<int,float>[members.Count];var values=new float[members.Count*boneCount];
            for(int i=0;i<neighbors.Length;i++)neighbors[i]=new Dictionary<int,float>();
            var source=mesh.boneWeights;
            for(int i=0;i<source.Length;i++)
            {
                int start=groupIds[i]*boneCount;float scale=1f/members[groupIds[i]].Count;
                if(_profile.id=="human")
                {
                    var w=source[i];
                    values[start+w.boneIndex0]+=w.weight0*scale;values[start+w.boneIndex1]+=w.weight1*scale;
                    values[start+w.boneIndex2]+=w.weight2*scale;values[start+w.boneIndex3]+=w.weight3*scale;
                }
                else
                {
                    values[start+owners[i]]+=scale;
                }
            }
            var triangles=mesh.triangles;
            for(int i=0;i<triangles.Length;i++)
            {
                int a=groupIds[triangles[i]],b=groupIds[triangles[i-i%3+(i+1)%3]];
                if(a!=b)
                {
                    float weight=1/Mathf.Max(.000001f,(vertices[members[a][0]]-vertices[members[b][0]]).sqrMagnitude);
                    neighbors[a][b]=weight;neighbors[b][a]=weight;
                }
            }
            for(int iteration=0;iteration<16;iteration++)
            {
                var next=new float[values.Length];
                for(int i=0;i<members.Count;i++)for(int b=0;b<boneCount;b++)
                {
                    float average=0,totalWeight=0;foreach(var n in neighbors[i]){average+=values[n.Key*boneCount+b]*n.Value;totalWeight+=n.Value;}
                    next[i*boneCount+b]=totalWeight==0?values[i*boneCount+b]:values[i*boneCount+b]*.5f+average/totalWeight*.5f;
                }
                values=next;
            }
            var counts=new byte[vertices.Length];var all=new BoneWeight1[vertices.Length*Mathf.Min(8,boneCount)];
            var indices=new int[boneCount];
            for(int g=0;g<members.Count;g++)
            {
                for(int b=0;b<boneCount;b++)indices[b]=b;
                Array.Sort(indices,(a,b)=>{int compare=values[g*boneCount+b].CompareTo(values[g*boneCount+a]);return compare!=0?compare:a.CompareTo(b);});
                float total=0;int count=Mathf.Min(8,boneCount);
                for(int k=0;k<count;k++)total+=values[g*boneCount+indices[k]];
                foreach(int vertex in members[g])
                {counts[vertex]=(byte)count;for(int k=0;k<count;k++)all[vertex*count+k]=new BoneWeight1{boneIndex=indices[k],weight=values[g*boneCount+indices[k]]/total};}
            }
            return new CorpseBinding{influences=8,counts=counts,all=all,contacts=owners};
        }
#endif

        static bool Overstretched(Mesh original,Mesh posed)
        {
            var before=original.vertices;var after=posed.vertices;var triangles=original.triangles;
            for(int i=0;i<triangles.Length;i++)
            {
                int a=triangles[i],b=triangles[i-i%3+(i+1)%3];
                float length=(before[a]-before[b]).sqrMagnitude;
                if(length>=.0004f && (after[a]-after[b]).sqrMagnitude>length*4)return true;
            }
            return false;
        }

        static Mesh NewCorpseMesh(Mesh original)
        {
            // glTFast's packed blend-index stream cannot be converted in-place
            // to Unity's variable-influence format. Preserve geometry and UVs
            // in a standard mesh, then install the authored weights once.
            var mesh=new Mesh{name=original.name+" (physical corpse only)",indexFormat=original.indexFormat};
            mesh.vertices=original.vertices;mesh.normals=original.normals;mesh.tangents=original.tangents;
            if(original.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color))mesh.colors=original.colors;
            for(int channel=0;channel<8;channel++)
            {
                var attribute=(UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0+channel);
                if(!original.HasVertexAttribute(attribute))continue;
                int dimension=original.GetVertexAttributeDimension(attribute);
                if(dimension==2){var uv=new List<Vector2>();original.GetUVs(channel,uv);mesh.SetUVs(channel,uv);}
                else if(dimension==3){var uv=new List<Vector3>();original.GetUVs(channel,uv);mesh.SetUVs(channel,uv);}
                else {var uv=new List<Vector4>();original.GetUVs(channel,uv);mesh.SetUVs(channel,uv);}
            }
            mesh.subMeshCount=original.subMeshCount;
            for(int sub=0;sub<original.subMeshCount;sub++)
                mesh.SetIndices(original.GetIndices(sub,false),original.GetTopology(sub),sub,false,checked((int)original.GetBaseVertex(sub)));
            mesh.bounds=original.bounds;return mesh;
        }

        static CorpseBinding ReadGariSkin(Mesh mesh,Transform[] bones)
        {
            // Generated offline along the surface of the accepted sculpt.
            // Runtime nearest-bone diffusion mixes opposite limbs and stretches
            // their connected surface when the physical pose changes.
            TextAsset data=Resources.Load<TextAsset>("RealmOfAshes/GariCorpseSkin");
            if(data==null)throw new InvalidOperationException("Missing authored skin weights");
            using(var reader=new System.IO.BinaryReader(new System.IO.MemoryStream(data.bytes)))
            {
                string format=System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8));
                int influences=format=="ROAGSK1\0"?4:format=="ROAGSK2\0"?8:0;
                if(influences==0)
                    throw new InvalidOperationException("Unknown skin weight format");
                reader.ReadBytes(32); // Source GLB SHA256, checked by the native acceptance probe.
                int count=reader.ReadInt32();if(count<1 || count>128)throw new InvalidOperationException("Invalid joint count");
                var map=new int[count];
                for(int i=0;i<count;i++)
                {
                    int length=reader.ReadInt32();if(length<1 || length>100)throw new InvalidOperationException("Invalid joint name");
                    string name=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
                    map[i]=Array.FindIndex(bones,b=>b.name==name);
                    if(map[i]<0)throw new InvalidOperationException("Missing bone "+name);
                }
                int unique=reader.ReadInt32();if(unique<1 || unique>65535)throw new InvalidOperationException("Invalid vertex count");
                var positions=new Vector3[unique];var samples=new BoneWeight1[unique*influences];
                var counts=new byte[unique];var indices=new int[influences];
                for(int i=0;i<unique;i++)
                {
                    positions[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                    if(!Finite(positions[i].x) || !Finite(positions[i].y) || !Finite(positions[i].z))
                        throw new InvalidOperationException("Invalid skin position");
                    for(int j=0;j<influences;j++)
                    {indices[j]=reader.ReadUInt16();if(indices[j]>=count)throw new InvalidOperationException("Invalid skin joint");}
                    float sum=0,previous=float.PositiveInfinity;
                    for(int j=0;j<influences;j++)
                    {
                        float weight=reader.ReadSingle();
                        if(!Finite(weight) || weight<0 || weight>previous+.000001f)
                            throw new InvalidOperationException("Invalid or unsorted skin weight");
                        sum+=weight;previous=weight;
                        samples[i*influences+j]=new BoneWeight1{boneIndex=map[indices[j]],weight=weight};
                        if(weight>0)counts[i]++;
                    }
                    if(Mathf.Abs(sum-1)>.0001f)throw new InvalidOperationException("Unnormalized skin weights");
                }
                if(reader.ReadInt32()!=mesh.vertexCount)throw new InvalidOperationException("Accepted mesh topology changed");
                var vertices=mesh.vertices;var remap=new int[vertices.Length];int total=0;
                for(int i=0;i<vertices.Length;i++)
                {
                    int sample=reader.ReadUInt16();
                    if(sample>=unique || Vector3.Distance(vertices[i],positions[sample])>.00002f)
                        throw new InvalidOperationException("Accepted mesh vertex mapping changed at "+i);
                    remap[i]=sample;total+=counts[sample];
                }
                if(reader.BaseStream.Position!=reader.BaseStream.Length)throw new InvalidOperationException("Trailing skin data");
                var binding=new CorpseBinding{influences=influences};
                if(influences==4)
                {
                    binding.four=new BoneWeight[vertices.Length];
                    for(int i=0;i<vertices.Length;i++)
                    {
                        int offset=remap[i]*4;
                        binding.four[i]=new BoneWeight{boneIndex0=samples[offset].boneIndex,boneIndex1=samples[offset+1].boneIndex,
                            boneIndex2=samples[offset+2].boneIndex,boneIndex3=samples[offset+3].boneIndex,
                            weight0=samples[offset].weight,weight1=samples[offset+1].weight,
                            weight2=samples[offset+2].weight,weight3=samples[offset+3].weight};
                    }
                }
                else
                {
                    binding.counts=new byte[vertices.Length];binding.all=new BoneWeight1[total];int cursor=0;
                    for(int i=0;i<vertices.Length;i++)
                    {
                        binding.counts[i]=counts[remap[i]];int offset=remap[i]*influences;
                        for(int j=0;j<binding.counts[i];j++)binding.all[cursor++]=samples[offset+j];
                    }
                }
                return binding;
            }
        }

        static bool Finite(float value)=>!float.IsNaN(value) && !float.IsInfinity(value);

        static int[] ReadGariContacts(Mesh mesh,Transform[] bones)
        {
            var data=Resources.Load<TextAsset>("RealmOfAshes/GariCorpseContacts");
            var skin=Resources.Load<TextAsset>("RealmOfAshes/GariCorpseSkin");
            if(data==null || skin==null)throw new InvalidOperationException("Missing authored contact regions");
            using(var reader=new System.IO.BinaryReader(new System.IO.MemoryStream(data.bytes)))
            {
                if(System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8))!="ROAGCT1\0")
                    throw new InvalidOperationException("Unknown contact region format");
                byte[] hash=reader.ReadBytes(32),expected=skin.bytes;
                if(hash.Length!=32 || expected.Length<40)throw new InvalidOperationException("Truncated anatomy catalog");
                for(int i=0;i<32;i++)if(hash[i]!=expected[8+i])throw new InvalidOperationException("Contact/skin source mismatch");
                int count=reader.ReadInt32();if(count<1 || count>128)throw new InvalidOperationException("Invalid contact joint count");
                var map=new int[count];
                for(int i=0;i<count;i++)
                {
                    int length=reader.ReadInt32();if(length<1 || length>100)throw new InvalidOperationException("Invalid contact joint");
                    string name=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
                    map[i]=Array.FindIndex(bones,b=>b.name==name);
                    if(map[i]<0)throw new InvalidOperationException("Missing anatomical joint "+name);
                }
                int vertices=reader.ReadInt32();if(vertices!=mesh.vertexCount)throw new InvalidOperationException("Contact topology mismatch");
                var owners=new int[vertices];
                for(int i=0;i<vertices;i++)
                {
                    int joint=reader.ReadUInt16();if(joint>=count)throw new InvalidOperationException("Invalid anatomical owner");
                    owners[i]=map[joint];
                }
                if(reader.BaseStream.Position!=reader.BaseStream.Length)throw new InvalidOperationException("Trailing contact data");
                return owners;
            }
        }

        void FitVisibleSkin(Dictionary<Transform,Part> byBone)
        {
            var clouds=new Dictionary<Part,List<Vector3>>();
            foreach(Part part in _parts)clouds.Add(part,new List<Vector3>());
            var baked=new Mesh();
            foreach(SkinnedMeshRenderer skin in _view.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin.enabled || !skin.gameObject.activeInHierarchy || skin.sharedMesh==null)continue;
                CorpseSkin binding=_corpseSkins.Find(entry=>entry.renderer==skin);
                if(binding!=null && binding.repairShape>=0)skin.SetBlendShapeWeight(binding.repairShape,0);
                RoaCorpseBindFrames.BakeLocal(skin,baked);
                if(binding!=null && binding.repairShape>=0)skin.SetBlendShapeWeight(binding.repairShape,100);
                Vector3[] vertices=baked.vertices;
                // Skinning weights remain available on imported meshes whose
                // vertex CPU copy is disabled. Assign coat/sleeve vertices to
                // their actual bones, not the nearest limb in a folded pose.
                Transform[] bones=skin.bones;
                Transform[] contactRig=binding?.originalBones??bones;
                int[] contacts=_corpseSkins.Find(entry=>entry.renderer==skin)?.contactBones;
                BoneWeight[] weights=contacts==null?skin.sharedMesh.boneWeights:null;
                bool anatomical=_profile.id!="gari" && contacts!=null;
                Mesh source=anatomical?RoaCorpseMeshes.Readable(binding.original):null;
                var authored=source!=null?(binding.originalBones!=null?skin.sharedMesh.vertices:source.vertices):null;
                var authoredBind=source!=null?skin.sharedMesh.bindposes:null;
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 world=skin.transform.TransformPoint(vertices[i]);Part part=null;
                    if(anatomical)world=(bones[contacts[i]].localToWorldMatrix*authoredBind[contacts[i]]).MultiplyPoint3x4(authored[i]);
                    if(contacts!=null && i<contacts.Length)
                        byBone.TryGetValue(contactRig[contacts[i]],out part);
                    else if(weights!=null && i<weights.Length)
                    {
                        BoneWeight w=weights[i];int index=w.boneIndex0;float best=w.weight0;
                        if(w.weight1>best){index=w.boneIndex1;best=w.weight1;}
                        if(w.weight2>best){index=w.boneIndex2;best=w.weight2;}
                        if(w.weight3>best)index=w.boneIndex3;
                        for(Transform bone=index<bones.Length?bones[index]:null;bone!=null;bone=bone.parent)
                            if(byBone.TryGetValue(bone,out part))break;
                    }
                    if(part==null)
                    {
                        float nearest=float.PositiveInfinity;
                        foreach(Part candidate in _parts)
                        {
                            Vector3 axis=candidate.end-candidate.bone.position;
                            float t=Mathf.Clamp01(Vector3.Dot(world-candidate.bone.position,axis)/Mathf.Max(.00001f,axis.sqrMagnitude));
                            float d=(world-candidate.bone.position-axis*t).sqrMagnitude;
                            if(d<nearest){nearest=d;part=candidate;}
                        }
                    }
                    Vector3 local=part.collider.transform.InverseTransformPoint(world);
                    // Diffused weights can make a shin vertex's largest weight
                    // the foot. It must not move the paw contact/COM up the leg.
                    if(_profile.id=="gari" && part.definition.bone.Contains("Foot") &&
                        (local.y<-.10f || local.y>part.definition.length+.10f ||
                         new Vector2(local.x,local.z).magnitude>.15f))continue;
                    clouds[part].Add(local);
                }
            }
            Object.Destroy(baked);
            for(int index=0;index<_parts.Count;index++)
            {
                Part part=_parts[index];PartDefinition definition=_profile.parts[index];
                List<Vector3> points=clouds[part];if(points.Count<6)continue;
                Bounds bounds=new Bounds(points[0],Vector3.zero);
                foreach(Vector3 p in points)bounds.Encapsulate(p);
                float x=bounds.center.x,z=bounds.center.z,r=0;
                foreach(Vector3 p in points)r=Mathf.Max(r,new Vector2(p.x-x,p.z-z).magnitude);
                r=Mathf.Max(.025f,r+.008f);
                float a=float.PositiveInfinity,b=float.NegativeInfinity;
                foreach(Vector3 p in points)
                {
                    float radial=(p.x-x)*(p.x-x)+(p.z-z)*(p.z-z);
                    float reach=Mathf.Sqrt(Mathf.Max(0,r*r-radial));
                    a=Mathf.Min(a,p.y+reach);b=Mathf.Max(b,p.y-reach);
                }
                // Skin weights include coat hems, claws and welded plates.
                // Fit flesh around the anatomical segment; those outliers must
                // not turn a paw into a pillar supporting the entire corpse.
                r=Mathf.Min(r,definition.radius*(definition.bone.Contains("Foot")?1f:1.6f))+
                    _profile.contactPadding+definition.padding;
                float length=Vector3.Distance(part.bone.position,part.end);
                part.collider.radius=r;
                part.collider.height=Mathf.Clamp(b-a+2*r,2*r,length+2*r);
                // Gari's long muzzle is a real head volume, not a claw/coat
                // outlier. Keep its fitted centre instead of pinning it to the
                // neck axis and letting the nose enter a stair riser.
                float centerLimit=definition.bone=="Head" || _profile.id=="human"?r:r*.35f;
                part.collider.center=new Vector3(Mathf.Clamp(x,-centerLimit,centerLimit),
                    Mathf.Clamp((a+b)*.5f,0,length),Mathf.Clamp(z,-centerLimit,centerLimit));
                if(definition.bone.Contains("Foot") || definition.bone=="Head")
                    part.collider.center=new Vector3(x,(a+b)*.5f,z);
                bool trunkHull=_profile.id!="gari" && _profile.id!="human" && HasContactVolume(points);
                if((_profile.id=="gari" && definition.bone=="Head") || trunkHull)
                {
                    // A canine muzzle is not a capsule. Its actual convex
                    // surface must stop at a stair riser rather than passing
                    // through it while an enclosing sphere props up the neck.
                    var support=_profile.id=="gari"?points:ConvexSupport(points);
                    var hull=new Mesh{name="Corpse flesh contact: "+definition.bone};hull.vertices=support.ToArray();
                    var triangles=new int[(support.Count-2)*3];
                    for(int i=0;i<support.Count-2;i++){triangles[i*3]=0;triangles[i*3+1]=i+1;triangles[i*3+2]=i+2;}
                    hull.triangles=triangles;hull.RecalculateBounds();_ownedAssets.Add(hull);
                    part.surfaceHull=part.collider.gameObject.AddComponent<MeshCollider>();
                    part.surfaceHull.sharedMesh=hull;part.surfaceHull.convex=true;
                    part.surfaceHull.sharedMaterial=part.collider.sharedMaterial;part.surfaceHull.contactOffset=_profile.id=="fold"?.012f:.005f;
                    // Keep the capsule only as a mass/axis reference. Its empty
                    // enclosing volume must not prop up the actual head hull.
                    part.collider.enabled=false;
                }
                if(definition.bone=="head")
                {
                    Vector3 mean=Vector3.zero;foreach(Vector3 p in points)mean+=p;mean/=points.Count;
                    Vector3 world=part.collider.transform.TransformPoint(mean);
                    part.body.centerOfMass=part.body.transform.InverseTransformPoint(world);
                }
            }
        }

        static bool HasContactVolume(List<Vector3> points)
        {
            Vector3 origin=points[0],axis=Vector3.zero;float far=0;
            foreach(var point in points){float d=(point-origin).sqrMagnitude;if(d>far){far=d;axis=point-origin;}}
            Vector3 normal=Vector3.zero;far=0;
            foreach(var point in points){Vector3 cross=Vector3.Cross(axis,point-origin);float d=cross.sqrMagnitude;if(d>far){far=d;normal=cross;}}
            if(far<1e-12f)return false;normal.Normalize();
            foreach(var point in points)if(Mathf.Abs(Vector3.Dot(normal,point-origin))>.00001f)return true;
            return false;
        }

        static List<Vector3> ConvexSupport(List<Vector3> points)
        {
            // At most 98 vertices means at most 192 triangular hull faces,
            // below PhysX's 256 polygon limit. Deterministic support samples
            // preserve contact extremes without cooking a partial dense hull.
            if(points.Count<=98)return points;
            var result=new List<Vector3>();var selected=new HashSet<int>();
            for(int i=0;i<98;i++)
            {
                Vector3 direction;
                if(i<6){direction=Vector3.zero;direction[i/2]=i%2==0?1:-1;}
                else {float y=1-2*(i-6+.5f)/92,r=Mathf.Sqrt(1-y*y),a=(i-6)*2.39996323f;direction=new Vector3(Mathf.Cos(a)*r,y,Mathf.Sin(a)*r);}
                int best=0;float maximum=float.NegativeInfinity;
                for(int p=0;p<points.Count;p++){float dot=Vector3.Dot(points[p],direction);if(dot>maximum){maximum=dot;best=p;}}
                if(selected.Add(best))result.Add(points[best]);
            }
            return result;
        }

        GameObject NewObject(string name)
        {
            // HideFlags.DontSave/HideInHierarchy removes an object from its
            // physics scene in Unity. These transient scenes own cleanup instead.
            var go=new GameObject(name);
            SceneManager.MoveGameObjectToScene(go,_scene); return go;
        }

        void CopyEnvironment(Transform actor)
        {
            Physics.SyncTransforms();
            int count=Physics.OverlapBoxNonAlloc(_view.position+Vector3.up, new Vector3(6,4,6),_overlap,
                Quaternion.identity,~0,QueryTriggerInteraction.Ignore);
            for(int i=0;i<count;i++)
            {
                Collider source=_overlap[i];
                if(source==null || !source.enabled || source.attachedRigidbody!=null ||
                    source is CharacterController || source.transform.IsChildOf(_view) ||
                    (actor!=null && source.transform.IsChildOf(actor))) continue;
                GameObject go=NewObject("Environment:"+source.name);
                go.transform.SetPositionAndRotation(source.transform.position,source.transform.rotation);
                go.transform.localScale=source.transform.lossyScale;
                Collider clone=null;
                if(source is BoxCollider box)
                { var c=go.AddComponent<BoxCollider>(); c.center=box.center;c.size=box.size;clone=c; }
                else if(source is MeshCollider mesh && mesh.sharedMesh!=null)
                { var c=go.AddComponent<MeshCollider>();c.sharedMesh=mesh.sharedMesh;c.convex=mesh.convex;clone=c; }
                else if(source is TerrainCollider terrain && terrain.terrainData!=null)
                { var c=go.AddComponent<TerrainCollider>();c.terrainData=terrain.terrainData;clone=c; }
                else if(source is SphereCollider sphere)
                { var c=go.AddComponent<SphereCollider>();c.center=sphere.center;c.radius=sphere.radius;clone=c; }
                else if(source is CapsuleCollider capsule)
                { var c=go.AddComponent<CapsuleCollider>();c.center=capsule.center;c.radius=capsule.radius;c.height=capsule.height;c.direction=capsule.direction;clone=c; }
                if(clone==null) { Object.Destroy(go);continue; }
                clone.sharedMaterial=source.sharedMaterial;
                _environment.Add(clone);
                EnvironmentColliderCount++;
            }
            if(EnvironmentColliderCount==0)
            {
                // A room can arrive before its colliders. Sample its authored
                // surface rather than allowing a cosmetic body to fall forever.
                var mesh=new Mesh { name="Corpse fallback surface" };
                const int n=12; var v=new Vector3[(n+1)*(n+1)];var t=new int[n*n*6];int k=0;
                float reference=actor!=null?actor.position.y:_view.position.y;
                for(int z=0;z<=n;z++)for(int x=0;x<=n;x++)
                {
                    float wx=_view.position.x-6+x,wz=_view.position.z-6+z;
                    v[z*(n+1)+x]=new Vector3(wx,RoaZoneReliefProjection.GroundHeightAt(wx,wz,reference),wz);
                    if(x<n&&z<n){int a=z*(n+1)+x;t[k++]=a;t[k++]=a+n+1;t[k++]=a+1;t[k++]=a+1;t[k++]=a+n+1;t[k++]=a+n+2;}
                }
                mesh.vertices=v;mesh.triangles=t;mesh.RecalculateBounds();_ownedAssets.Add(mesh);
                var floor=NewObject("Authored fallback floor").AddComponent<MeshCollider>();
                floor.sharedMesh=mesh;_environment.Add(floor);
                EnvironmentColliderCount++;
            }
        }

        void MeasureSimulation()
        {
            MaximumSpeed=0; SupportContacts=0;
            MaximumAngularExcess=0;
            TailPenetration=0;
            foreach(Part tail in _parts)foreach(Part torso in _parts)
                if(IsTailBodyPair(tail,torso) && Physics.ComputePenetration(
                    tail.selfCollider,tail.selfCollider.transform.position,tail.selfCollider.transform.rotation,
                    torso.selfCollider,torso.selfCollider.transform.position,torso.selfCollider.transform.rotation,out _,out float depth))
                    TailPenetration=Mathf.Max(TailPenetration,depth);
            foreach(var weapon in _weapons)
            {
                float speed=Mathf.Max(weapon.Body.linearVelocity.magnitude,weapon.Body.angularVelocity.magnitude*.2f);
                if(speed>MaximumSpeed){MaximumSpeed=speed;FastestPart="dropped weapon";}
                if(_simulated>_profile.maximumSeconds){weapon.Body.linearDamping=8;weapon.Body.angularDamping=8;}
            }
            foreach(Part part in _parts)
            {
                float speed=Mathf.Max(part.body.linearVelocity.magnitude,part.body.angularVelocity.magnitude*.2f);
                if(speed>MaximumSpeed){MaximumSpeed=speed;FastestPart=part.bone.name;}
                if(part.joint!=null)
                {
                    Vector3 a=part.body.transform.TransformPoint(part.joint.anchor);
                    Vector3 b=part.parent.body.transform.TransformPoint(part.joint.connectedAnchor);
                    MaximumJointError=Mathf.Max(MaximumJointError,Vector3.Distance(a,b));
                    Quaternion relative=Quaternion.Inverse(part.parent.body.rotation)*part.body.rotation;
                    Quaternion q=Quaternion.Inverse(part.frame)*Quaternion.Inverse(part.neutralRelative)*relative*part.frame;
                    // Measure in the same connected-frame convention as the
                    // native swing cone. Inverting only X would rotate Y/Z by
                    // the current flexion and report false shoulder violations.
                    q=Quaternion.Inverse(q);
                    if(q.w<0)q=new Quaternion(-q.x,-q.y,-q.z,-q.w);
                    Quaternion flex=new Quaternion(q.x,0,0,q.w).normalized;
                    Quaternion swing=q*Quaternion.Inverse(flex);
                    float x=-Mathf.DeltaAngle(0,2*Mathf.Atan2(flex.x,flex.w)*Mathf.Rad2Deg);
                    float y=-Mathf.DeltaAngle(0,2*Mathf.Atan2(swing.y,swing.w)*Mathf.Rad2Deg);
                    float z=-Mathf.DeltaAngle(0,2*Mathf.Atan2(swing.z,swing.w)*Mathf.Rad2Deg);
                    PartDefinition d=part.definition;
                    float excess=Mathf.Max(0,Mathf.Max(d.low-x,x-d.high));
                    excess=Mathf.Max(excess,Mathf.Max(Mathf.Abs(y)-d.twist,Mathf.Abs(z)-d.side));
                    MaximumAngularExcess=Mathf.Max(MaximumAngularExcess,excess);
                    part.angles.flexion=x;part.angles.twist=y;part.angles.side=z;part.angles.excess=excess;
                }
                SupportContacts += part.contact.StaticContacts;
            }
            if(SupportContacts==0)
                foreach(Part part in _parts)
                {
                    CapsuleCollider c=part.collider;
                    Vector3 center=c.transform.TransformPoint(c.center),axis=c.transform.up*Mathf.Max(0,c.height*.5f-c.radius);
                    int count=_physics.OverlapCapsule(center-axis,center+axis,c.radius+.018f,_supportOverlap,~0,QueryTriggerInteraction.Ignore);
                    for(int i=0;i<count;i++)if(_supportOverlap[i].attachedRigidbody==null)SupportContacts++;
                }
            // Tiny links can retain solver correction velocities while their
            // positions and orientations no longer move. For these rigs the
            // same bounded pose window below is the stopping evidence; never
            // freeze merely because a velocity or timeout reached a threshold.
            bool poseWindowOnly=_profile.id=="rat" || _profile.id=="dustling" || _profile.id=="listener";
            bool stable=SupportContacts>0 && MaximumAngularExcess<3 &&
                (poseWindowOnly || MaximumSpeed<.6f) && _simulated>=3.1f;
            RestWindowDrift=0;
            if(_profile.id=="listener")
            {
                // Large ears amplify tiny joint rotations, while tiny feet
                // can retain solver velocities without visible motion. Track
                // sparse, exact LBS surface points instead of a uniform angle.
                foreach(var part in _parts)part.restSampleMatrix=Matrix4x4.TRS(part.body.position,part.body.rotation,Vector3.one);
                stable&=_surfaceRestSamples.Count>0;
                if(stable && RestWindowSeconds>0)
                {
                    foreach(var sample in _surfaceRestSamples)
                        RestWindowDrift=Mathf.Max(RestWindowDrift,Vector3.Distance(sample.reference,SurfaceRestPosition(sample)));
                    stable&=RestWindowDrift<.006f;
                }
            }
            else if(stable && RestWindowSeconds>0)
            {
                foreach(Part part in _parts)
                {
                    RestWindowDrift=Mathf.Max(RestWindowDrift,Vector3.Distance(part.restPosition,part.body.position));
                    stable&=Quaternion.Angle(part.restRotation,part.body.rotation)<2f;
                }
                foreach(var weapon in _weapons)stable&=weapon.WithinRestWindow;
                stable&=RestWindowDrift<.008f;
            }
            if(!stable || RestWindowSeconds==0)
            {
                foreach(Part part in _parts){part.restPosition=part.body.position;part.restRotation=part.body.rotation;}
                if(_profile.id=="listener")foreach(var sample in _surfaceRestSamples)sample.reference=SurfaceRestPosition(sample);
                foreach(var weapon in _weapons)weapon.BeginRestWindow();
                RestWindowSeconds=0;
            }
            if(stable)RestWindowSeconds+=StepSeconds;
        }

        void AddSurfaceRestSamples(SkinnedMeshRenderer skin,Mesh mesh,CorpseBinding weights)
        {
            var vertices=mesh.vertices;var bind=mesh.bindposes;var bones=skin.bones;
            var chosen=new HashSet<int>();int stride=Mathf.Max(1,Mathf.CeilToInt(vertices.Length/128f));
            for(int i=0;i<vertices.Length;i+=stride)chosen.Add(i);
            // Include silhouette extremes as well as the distributed samples.
            for(int axis=0;axis<3;axis++)
            {
                int lo=0,hi=0;
                for(int v=1;v<vertices.Length;v++)
                {if(vertices[v][axis]<vertices[lo][axis])lo=v;if(vertices[v][axis]>vertices[hi][axis])hi=v;}
                chosen.Add(lo);chosen.Add(hi);
            }
            int offset=0;
            for(int v=0;v<vertices.Length;v++)
            {
                int count=weights.counts[v];
                if(chosen.Contains(v))
                {
                    var sample=new SurfaceRestSample{parts=new Part[count],local=new Vector3[count],weights=new float[count]};
                    for(int k=0;k<count;k++)
                    {
                        var weight=weights.all[offset+k];Transform bone=bones[weight.boneIndex];
                        Part part=_parts.Find(p=>p.bone==bone);
                        if(part==null)throw new InvalidOperationException("Surface rest sample has no physical owner");
                        sample.parts[k]=part;sample.weights[k]=weight.weight;
                        Vector3 world=(bone.localToWorldMatrix*bind[weight.boneIndex]).MultiplyPoint3x4(vertices[v]);
                        sample.local[k]=part.body.transform.InverseTransformPoint(world);
                    }
                    _surfaceRestSamples.Add(sample);
                }
                offset+=count;
            }
        }

        static Vector3 SurfaceRestPosition(SurfaceRestSample sample)
        {
            Vector3 result=Vector3.zero;
            for(int i=0;i<sample.parts.Length;i++)result+=sample.parts[i].restSampleMatrix.MultiplyPoint3x4(sample.local[i])*sample.weights[i];
            return result;
        }

        void ApplyPose()
        {
            float weight=_settled?1:Mathf.SmoothStep(0,1,Mathf.Clamp01(_simulated/Mathf.Max(.01f,_profile.blendSeconds)));
            if(weight>=1 && _basePose.Count==0)
            {
                // Non-physical fingers/neck links must keep the same pose used
                // to fit the contact volumes and rebind the corpse skin. A later
                // animation frame can open the fingers outside their collider.
                _basePose.AddRange(_rest);
                _animation.enabled=false;
            }
            if(_basePose.Count>0) Restore(_basePose);
            foreach(Part part in _parts)
            {
                if(!_settled){part.position=part.body.position;part.rotation=part.body.rotation;}
                part.animatedPosition=part.bone.position;part.animatedRotation=part.bone.rotation;
            }
            if(_skinRoot!=null && _skinRoot!=_parts[0].bone)
            {
                // Root has skin weights too. Leaving it behind pins a fraction
                // of the surface in space and stretches paws into long triangles.
                Matrix4x4 root=Matrix4x4.TRS(_parts[0].position,_parts[0].rotation,_mainBoneScale)*_bodyToSkinRoot;
                _skinRoot.position=Vector3.Lerp(_skinRoot.position,root.GetColumn(3),weight);
                _skinRoot.rotation=Quaternion.Slerp(_skinRoot.rotation,root.rotation,weight);
            }
            foreach(Part part in _parts)
            {
                if(part.bone==null)continue;
                part.bone.position=Vector3.Lerp(part.animatedPosition,part.position,weight);
                part.bone.rotation=Quaternion.Slerp(part.animatedRotation,part.rotation,weight);
            }
            if(weight>=1)foreach(Part part in _parts)if(part.parent!=null)
                MaximumBoneLengthError=Mathf.Max(MaximumBoneLengthError,Mathf.Abs(
                    Vector3.Distance(part.bone.position,part.parent.bone.position)-
                    Vector3.Distance(part.neutralPosition,part.parent.neutralPosition)));
            foreach(var weapon in _weapons)weapon.UpdatePose(!_settled);
            foreach(var skin in _corpseSkins)if(skin.rigidFrames!=null)
            {
                var bones=skin.renderer.bones;
                foreach(var part in _parts)
                {int index=Array.IndexOf(skin.originalBones,part.bone);if(index>=0)bones[index].SetPositionAndRotation(part.position,part.rotation);}
            }
            foreach(var skin in _corpseSkins)if(skin.repairShape>=0)
                skin.renderer.SetBlendShapeWeight(skin.repairShape,100*(1-weight));
            _skin?.UpdatePhysicalAttachments();
            _character?.UpdateCorpseAttachments(true);
            _posedViewMatrix=_view.localToWorldMatrix;
        }

        void Freeze()
        {
            foreach(Part part in _parts){part.position=part.body.position;part.rotation=part.body.rotation;}
#if UNITY_EDITOR
            if(ContactProbe!=null)foreach(Part part in _parts)
                ContactProbe(part.definition.bone,part.surfaceHull!=null?(Collider)part.surfaceHull:part.collider);
#endif
            foreach(Part part in _parts)
            {
                var support=new PartSupport{bone=part.definition.bone,
                    staticContacts=part.contact.StaticSupportContacts,dynamicContacts=part.contact.DynamicSupportContacts,
                    dynamicBody=part.contact.DynamicSupportBody};
                MeasurePartSupport(part,part.collider,support);
                if(part.selfCollider!=null)MeasurePartSupport(part,part.selfCollider,support);
                Supports.Add(support);
            }
            foreach(Part part in _parts)foreach(Collider environment in _environment)
            {
                if(part.collider.enabled && Physics.ComputePenetration(part.collider,part.collider.transform.position,part.collider.transform.rotation,
                    environment,environment.transform.position,environment.transform.rotation,out _,out float depth))
                    AnatomicalPenetration=Mathf.Max(AnatomicalPenetration,depth);
                if(part.surfaceHull!=null && Physics.ComputePenetration(part.surfaceHull,part.surfaceHull.transform.position,
                    part.surfaceHull.transform.rotation,environment,environment.transform.position,environment.transform.rotation,out _,out float hullDepth))
                    AnatomicalPenetration=Mathf.Max(AnatomicalPenetration,hullDepth);
            }
            foreach(var weapon in _weapons)weapon.UpdatePose(true);
            _settled=true; DisposeWorld();
        }

        void MeasurePartSupport(Part part,CapsuleCollider shape,PartSupport support)
        {
            if(!shape.enabled)return;
            // Sleeping rigidbodies do not emit OnCollisionStay. Query the same
            // collision geometry before disposing the isolated scene instead.
            Vector3 center=shape.transform.TransformPoint(shape.center);
            Vector3 axis=shape.transform.up*Mathf.Max(0,shape.height*.5f-shape.radius);
            int count=_physics.OverlapCapsule(center-axis,center+axis,shape.radius+.018f,
                _supportOverlap,~0,QueryTriggerInteraction.Ignore);
            for(int i=0;i<count;i++)
            {
                Collider other=_supportOverlap[i];
                if(other==shape || other.attachedRigidbody==part.body || Physics.GetIgnoreCollision(shape,other))continue;
                if(other.attachedRigidbody==null)
                {
                    // A wall touch is not support from below. Test the local
                    // supporting plane; no convex-only ClosestPoint query is
                    // needed for authored concave terrain/structure meshes.
                    if(other.Raycast(new Ray(center+Vector3.up*.02f,Vector3.down),out RaycastHit hit,
                        Mathf.Abs(axis.y)+shape.radius*2+.04f) && hit.normal.y>.2f &&
                        Vector3.Dot(center-hit.point,hit.normal)-shape.radius-Mathf.Abs(Vector3.Dot(axis,hit.normal))<.018f)
                        support.staticContacts++;
                    continue;
                }
                // An upper paw may rest on another leg. A sideways touch is
                // not support and must not validate a limb hanging in the air.
                Vector3 delta=center-other.ClosestPoint(center);
                if(delta.normalized.y>.2f)
                {support.dynamicContacts++;support.dynamicBody=other.attachedRigidbody.name;}
            }
        }

        void MeasurePartSupport(Part part,Collider shape,PartSupport support)
        {
            if(shape is CapsuleCollider capsule){MeasurePartSupport(part,capsule,support);return;}
            if(!shape.enabled)return;
            Bounds bounds=shape.bounds;Vector3 center=bounds.center;
            int count=_physics.OverlapBox(center,bounds.extents+Vector3.one*.018f,_supportOverlap,Quaternion.identity,~0,QueryTriggerInteraction.Ignore);
            for(int i=0;i<count;i++)
            {
                Collider other=_supportOverlap[i];
                if(other==shape || other.attachedRigidbody==part.body || Physics.GetIgnoreCollision(shape,other))continue;
                if(other.attachedRigidbody==null)
                {
                    if(other.Raycast(new Ray(center+Vector3.up*.02f,Vector3.down),out RaycastHit hit,bounds.extents.y+.05f) && hit.normal.y>.2f)
                        support.staticContacts++;
                }
                else if((center-other.ClosestPoint(center)).normalized.y>.2f)
                {support.dynamicContacts++;support.dynamicBody=other.attachedRigidbody.name;}
            }
        }

        static bool IsTailBodyPair(Part a,Part b)
        {
            // Base joins flesh at the pelvis. Distal segments are separate
            // volumes and must collide even with a grandparent body capsule.
            string tail=a.definition.bone,body=b.definition.bone;
            bool Tail(string name)=>name.StartsWith("Tail") && name!="Tail1";
            bool Trunk(string name)=>name=="Body" || name=="Torso" || name=="Hips" || name.StartsWith("Torso");
            return Tail(tail) && Trunk(body) || Tail(body) && Trunk(tail);
        }

        static void Restore(List<LocalPose> poses)
        {
            foreach(LocalPose pose in poses)if(pose.bone!=null)
            {pose.bone.localPosition=pose.position;pose.bone.localRotation=pose.rotation;}
        }

        void DisposeWorld()
        {
            if(_worldDisposed)return;_worldDisposed=true;
            _surfaceRestSamples.Clear();
            if(_counted){_active=Mathf.Max(0,_active-1);_counted=false;}
            if(_scene.IsValid() && _scene.isLoaded) SceneManager.UnloadSceneAsync(_scene);
            foreach(Object asset in _ownedAssets)if(asset!=null)Object.Destroy(asset);
            _ownedAssets.Clear();
        }

        public void Dispose()
        {
            if(_disposed)return;_disposed=true;
            DisposeWorld();
            foreach(CorpseSkin skin in _corpseSkins)
            {
                if(skin.renderer!=null){skin.renderer.sharedMesh=skin.original;skin.renderer.localBounds=skin.bounds;skin.renderer.quality=skin.quality;
                    if(skin.originalBones!=null){skin.renderer.bones=skin.originalBones;skin.renderer.rootBone=skin.originalRoot;}}
                if(skin.rigidFrames!=null)Object.Destroy(skin.rigidFrames);
                if(skin.originalBones!=null && skin.renderer!=null)
                {
                    skin.renderer.transform.SetParent(skin.originalParent,false);
                    skin.renderer.transform.localPosition=skin.originalLocalPosition;skin.renderer.transform.localRotation=skin.originalLocalRotation;
                    skin.renderer.transform.localScale=skin.originalLocalScale;
                }
                if(skin.mesh!=null)Object.Destroy(skin.mesh);
            }
            _corpseSkins.Clear();
            foreach(var mesh in _handoffSkins.Values)if(mesh!=null)Object.Destroy(mesh);
            _handoffSkins.Clear();
            foreach(var weapon in _weapons)weapon.Dispose();
            _weapons.Clear();
            if(_character!=null)_character.UpdateCorpseAttachments(false);
            Restore(_rest);
            if(_animation!=null && _rest.Count>0)_animation.enabled=_animationWasEnabled;
        }
    }
}
