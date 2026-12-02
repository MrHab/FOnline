#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNativeAnimationBake
    {
        const string Output = "Assets/Resources/RealmOfAshes/NativeHumanoidAnimations.asset";
        const int Rate = 60;
        struct Pose { public Transform Bone; public Vector3 Position; public Quaternion Rotation; }
        public static void Run()
        {
            RoaNativeAnimationLibrary.AuthoringSource = true;
            var library = AssetDatabase.LoadAssetAtPath<RoaNativeAnimationLibrary>(Output);
            if (library == null)
            {
                library = ScriptableObject.CreateInstance<RoaNativeAnimationLibrary>();
                AssetDatabase.CreateAsset(library, Output);
            }
            // Reuse subassets by stable sex/clip key so regeneration preserves GUID/local IDs.
            var previous = library.Sets;
            var sets = new List<RoaNativeAnimationLibrary.Set>();
            try
            {
                foreach (string sex in new[] { "male", "female" })
                {
                    var host = new GameObject("Bake native " + sex);
                    try
                    {
                        // Both model and clip catalog must be local; never turn a
                        // build-time bake into a network/model fallback request.
                        if (!RoaModelPrefabCatalog.TryInstantiate("/assets/models/characters/base/character_" + sex + "_medium.glb", host.transform, out GameObject check))
                            throw new InvalidOperationException("Missing local character prefab: " + sex);
                        UnityEngine.Object.DestroyImmediate(check);
                        if (RoaModelPrefabCatalog.AnimationClips("/assets/models/characters/npc/npc_humanoid_animations.glb").Length == 0)
                            throw new InvalidOperationException("Missing local animation library");
                        var view = host.AddComponent<RoaCharacterView>();
                        var loading = view.Load("", new JObject { ["sex"] = sex });
                        if (!loading.IsCompleted) throw new InvalidOperationException("Native bake unexpectedly requested asynchronous I/O");
                        loading.GetAwaiter().GetResult();
                        var skin = host.GetComponent<RoaApocalypseCharacterSkin>();
                        var source = host.GetComponentInChildren<Animation>();
                        if (skin == null || source == null || !view.Ready) throw new InvalidOperationException("Character binding failed");
                        source.Stop();
                        Transform[] targets = skin.AnimatedNativeBones();
                        var rest = new List<Pose>();
                        foreach (Transform bone in host.GetComponentsInChildren<Transform>(true))
                            rest.Add(new Pose { Bone = bone, Position = bone.localPosition, Rotation = bone.localRotation });
                        var baked = new List<AnimationClip>();
                        var names = new List<string>();
                        foreach (AnimationState item in source) names.Add(item.name);
                        Debug.Log("[NATIVE BAKE SOURCE] " + sex + ": " + string.Join(",",names));
                        foreach (string clipName in names)
                        {
                            AnimationState state = source[clipName];
                            AnimationClip clip = null;
                            foreach (var oldSet in previous)
                                if (oldSet.Body == RoaApocalypseModels.Character(sex + "_medium"))
                                    foreach (var old in oldSet.Clips) if (old != null && old.name == clipName) { clip = old; break; }
                            if (clip == null)
                            {
                                clip = new AnimationClip { name = clipName, legacy = true };
                                AssetDatabase.AddObjectToAsset(clip, library);
                            }
                            clip.ClearCurves(); clip.frameRate = Rate; clip.wrapMode = state.clip.wrapMode;
                            int count = Mathf.Max(1, Mathf.CeilToInt(state.length * Rate));
                            var keys = new Keyframe[targets.Length, 7][];
                            for (int b = 0; b < targets.Length; b++) for (int c = 0; c < 7; c++) keys[b,c] = new Keyframe[count + 1];
                            source.Play(clipName, PlayMode.StopAll);
                            state.wrapMode = WrapMode.ClampForever; state.speed = 0;
                            for (int f = 0; f <= count; f++)
                            {
                                foreach (Pose pose in rest) { pose.Bone.localPosition = pose.Position; pose.Bone.localRotation = pose.Rotation; }
                                float time = state.length * f / count;
                                state.time = time; state.enabled = true; state.weight = 1; source.Sample();
                                skin.SampleRetargetForBake();
                                for (int b = 0; b < targets.Length; b++)
                                {
                                    Vector3 p = targets[b].localPosition; Quaternion q = targets[b].localRotation;
                                    if (f > 0 && keys[b,3][f-1].value*q.x + keys[b,4][f-1].value*q.y + keys[b,5][f-1].value*q.z + keys[b,6][f-1].value*q.w < 0)
                                        q = new Quaternion(-q.x,-q.y,-q.z,-q.w);
                                    float[] values = { p.x,p.y,p.z,q.x,q.y,q.z,q.w };
                                    for (int c = 0; c < 7; c++) keys[b,c][f] = new Keyframe(time, values[c]);
                                }
                            }
                            string[] properties = { "localPosition.x","localPosition.y","localPosition.z","localRotation.x","localRotation.y","localRotation.z","localRotation.w" };
                            for (int b = 0; b < targets.Length; b++)
                            {
                                string path = AnimationUtility.CalculateTransformPath(targets[b], skin.NativeVisualRoot);
                                for (int c = 0; c < 7; c++)
                                {
                                    Keyframe[] values = keys[b,c]; bool constant = true;
                                    for (int f = 1; f < values.Length; f++) if (Mathf.Abs(values[f].value-values[0].value) > .000001f) { constant = false; break; }
                                    var curve = new AnimationCurve(constant ? new[] { values[0], values[values.Length-1] } : values);
                                    for (int f = 0; f < curve.length; f++)
                                    { AnimationUtility.SetKeyLeftTangentMode(curve,f,AnimationUtility.TangentMode.Linear); AnimationUtility.SetKeyRightTangentMode(curve,f,AnimationUtility.TangentMode.Linear); }
                                    clip.SetCurve(path, typeof(Transform), properties[c], curve);
                                }
                            }
                            clip.name = clipName;
                            clip.EnsureQuaternionContinuity(); EditorUtility.SetDirty(clip); baked.Add(clip);
                        }
                        sets.Add(new RoaNativeAnimationLibrary.Set { Body = RoaApocalypseModels.Character(sex + "_medium"), Clips = baked.ToArray() });
                        Debug.Log("[NATIVE BAKE] " + sex + ": " + baked.Count + " clips, " + targets.Length + " mapped bones at " + Rate + " Hz");
                    }
                    finally { UnityEngine.Object.DestroyImmediate(host); }
                }
                library.Sets = sets.ToArray(); EditorUtility.SetDirty(library); AssetDatabase.SaveAssets();
                var used = new HashSet<AnimationClip>(); foreach(var set in sets)foreach(var clip in set.Clips)used.Add(clip);
                foreach(UnityEngine.Object asset in AssetDatabase.LoadAllAssetsAtPath(Output))
                    if(asset is AnimationClip clip && !used.Contains(clip)) UnityEngine.Object.DestroyImmediate(clip,true);
                AssetDatabase.SaveAssets();
            }
            finally { RoaNativeAnimationLibrary.AuthoringSource = false; }
        }
    }
}
#endif
