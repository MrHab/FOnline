#if UNITY_EDITOR
using System;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNativeAnimationProbe
    {
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static void Load(RoaCharacterView view, string sex)
        {
            var task = view.Load("", new JObject { ["sex"] = sex });
            Need(task.IsCompleted, "Unexpected external model I/O"); task.GetAwaiter().GetResult();
            Need(view.Ready, "Model failed to load");
        }
        static void CheckGait(Animation animation, AnimationState state, Transform[] bones, string sex)
        {
            animation.Play(state.name, PlayMode.StopAll);
            var wrap = state.wrapMode;
            state.wrapMode = WrapMode.ClampForever;
            state.time = 0f;
            animation.Sample();
            var rotations = Array.ConvertAll(bones, bone => bone.localRotation);
            var positions = Array.ConvertAll(bones, bone => bone.localPosition);
            state.time = state.length;
            animation.Sample();
            state.wrapMode = wrap;
            for (int i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                Need(Quaternion.Angle(rotations[i], bone.localRotation) < 0.3f
                    && Vector3.Distance(positions[i], bone.localPosition) < 0.001f,
                    $"Open gait loop: {sex}/{state.name}/{bone.name}");
            }
        }

        static void CheckTransition(RoaCharacterView view, Animation animation,
            Vector3 from, Vector3 to, bool crouch, string start, string end)
        {
            view.UpdateLocomotion(from, 0f, true, crouch);
            Need(view.CurrentClip == start, $"Expected {start}, got {view.CurrentClip}");
            animation[start].normalizedTime = 0.61f;
            float phase = RoaCharacterView.SyncedLocomotionPhase(start, end, 0.61f);
            view.UpdateLocomotion(to, 0f, true, crouch);
            Need(view.CurrentClip == end && Mathf.Abs(animation[end].normalizedTime - phase) < 0.001f,
                $"Lost foot phase on {start} -> {end}");

            // Compare the actual supporting feet across a whole cycle. Simply
            // copying the normalized time is wrong for mirrored sidesteps.
            Transform left = RoaBoneSpace.Find(view.transform, "foot_l");
            Transform right = RoaBoneSpace.Find(view.transform, "foot_r");
            float HeightDifference(string name, float at)
            {
                animation.Play(name, PlayMode.StopAll);
                animation[name].normalizedTime = at;
                animation.Sample();
                return left.position.y - right.position.y;
            }
            float restart = HeightDifference(end, 0), resetError = 0, syncedError = 0;
            for (int i = 0; i < 24; i++)
            {
                float t = i / 24f;
                float before = HeightDifference(start, t);
                float after = HeightDifference(end, RoaCharacterView.SyncedLocomotionPhase(start, end, t));
                resetError += (before - restart) * (before - restart);
                syncedError += (before - after) * (before - after);
            }
            Need(syncedError < resetError, $"Foot phase no better than restart on {start} -> {end}");
        }

        public static void Run()
        {
            int comparisons = 0; float maxAngle = 0, maxPosition = 0;
            foreach (string sex in new[] { "male", "female" })
            {
                var a = new GameObject("Reference retarget"); var b = new GameObject("Native direct");
                try
                {
                    RoaNativeAnimationLibrary.AuthoringSource = true; var oldView = a.AddComponent<RoaCharacterView>(); Load(oldView, sex);
                    RoaNativeAnimationLibrary.AuthoringSource = false; var view = b.AddComponent<RoaCharacterView>(); Load(view, sex);
                    var oldSkin = a.GetComponent<RoaApocalypseCharacterSkin>(); var skin = b.GetComponent<RoaApocalypseCharacterSkin>();
                    Need(skin.NativeAnimation, "Native clips did not replace source rig: " + sex + "; " + skin.NativeAnimationFallback);
                    Need(RoaBoneSpace.Find(b.transform,"character_root") == null && RoaBoneSpace.Find(b.transform,"npc_humanoid_root") == null,
                        "Legacy humanoid hierarchy survived conversion");
                    Need(b.GetComponentsInChildren<Animation>(true).Length == 1, "Duplicate animation components survived conversion");
                    var source = a.GetComponentInChildren<Animation>(); var direct = b.GetComponentInChildren<Animation>();
                    Transform[] oldBones = oldSkin.AnimatedNativeBones(), bones = skin.AnimatedNativeBones();
                    var clipNames = new System.Collections.Generic.List<string>();
                    foreach (AnimationState state in source) clipNames.Add(state.name);
                    foreach (string name in clipNames)
                    {
                        AnimationState state = source[name];
                        if (name.Contains("walk") || name.Contains("run") || name.StartsWith("strafe_"))
                            CheckGait(direct, direct[name], bones, sex);
                        foreach (float phase in new[] { 0f, .137f, .413f, .719f, .97f })
                        {
                            source.Play(state.name,PlayMode.StopAll); direct.Play(state.name,PlayMode.StopAll);
                            state.time = state.length * phase; state.wrapMode = WrapMode.ClampForever;
                            var next = direct[state.name]; next.time = state.time; next.wrapMode = WrapMode.ClampForever;
                            source.Sample(); oldSkin.SampleRetargetForBake(); direct.Sample();
                            for (int i = 0; i < bones.Length; i++)
                            {
                                float angle = Quaternion.Angle(oldBones[i].rotation,bones[i].rotation);
                                float position = Vector3.Distance(oldBones[i].position,bones[i].position);
                                maxAngle = Mathf.Max(maxAngle,angle); maxPosition = Mathf.Max(maxPosition,position); comparisons++;
                                Need(angle < 2.0f && position < .012f, $"Native clip mismatch: {sex}/{state.name}/{phase}/{bones[i].name}: {angle} degrees, {position} m");
                            }
                        }
                    }
                    // Conjugating an additive source rotation must produce the
                    // same native world pose as the former runtime retarget.
                    source.Play("idle"); source["idle"].time = .2f; source.Sample(); oldSkin.SampleRetargetForBake();
                    direct.Play("idle"); direct["idle"].time = .2f; direct.Sample();
                    Transform src = RoaBoneSpace.Find(a.transform,"spine_02");
                    Transform native = RoaBoneSpace.Find(b.transform,"spine_02");
                    // Find() prefers the legacy branch in the reference actor.
                    src.localRotation *= Quaternion.Euler(7,13,-4); oldSkin.SampleRetargetForBake();
                    RoaBoneSpace.AddLocal(native, Quaternion.Euler(7,13,-4));
                    Need(Quaternion.Angle(oldSkin.PhysicalBone("spine_02").rotation,native.rotation) < .3f, "Procedural bone axes changed");
                    CheckTransition(view, direct, Vector3.forward, Vector3.forward * 3f, true, "crouch_walk", "crouch_run");
                    CheckTransition(view, direct, Vector3.back, Vector3.back * 3f, true, "crouch_walk_back", "crouch_run_back");
                    CheckTransition(view, direct, Vector3.left * .8f, Vector3.left * 2f, false, "strafe_left", "strafe_run_left");
                    CheckTransition(view, direct, Vector3.right * .8f, Vector3.right * 2f, false, "strafe_right", "strafe_run_right");
                    view.UpdateLocomotion(Vector3.zero, 0f, false, false);
                    view.SetPresentationLod(RoaActorPresentationTier.Far); view.SetPresentationLod(RoaActorPresentationTier.Near);
                    Need(direct.cullingType == AnimationCullingType.BasedOnRenderers, "Native animation still uses hidden-source culling workaround");
                    view.SetDead(true); Need(view.Dead, "Native death state failed"); view.SetDead(false);
                    Need(view.PlayGatherAction("gather",2f) || view.PlayGatherAction("kneel_work",2f), "Native gathering unavailable");
                }
                finally { RoaNativeAnimationLibrary.AuthoringSource = false; UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
            }
            Debug.Log($"[NATIVE ANIMATION] PASS: {comparisons} bone poses; max error {maxAngle:F4} degrees / {maxPosition:F5} m; single rig, procedural axes, culling, death and gathering.");
        }
    }
}
#endif
