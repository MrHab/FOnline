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
