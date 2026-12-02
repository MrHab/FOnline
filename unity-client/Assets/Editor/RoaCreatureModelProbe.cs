#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Imports the shipped files with the runtime importer and samples actual skinned clips.</summary>
    public static class RoaCreatureModelProbe
    {
        static readonly string[] Species = { "listener", "mourner", "fold", "gari", "rykhlyak", "dustling", "lantern", "burned" };
        static readonly string[] Actions = { "idle", "walk", "run", "attack", "hurt", "death" };
        static bool running;

        [MenuItem("Realm of Ashes/Checks/Creature model package")]
        public static void Run() => RunModels(Species, false);

        [MenuItem("Realm of Ashes/Checks/Burned Polygon pilot")]
        public static void RunBurned() => RunModels(new[] { "burned" }, true);

        [MenuItem("Realm of Ashes/Checks/Listener reference model")]
        public static void RunListener() => RunModels(new[] { "listener" }, true);

        [MenuItem("Realm of Ashes/Checks/Dustling reference model")]
        public static void RunDustling() => RunModels(new[] { "dustling" }, true);

        [MenuItem("Realm of Ashes/Checks/Rykhlyak reference model")]
        public static void RunRykhlyak() => RunModels(new[] { "rykhlyak" }, true);

        [MenuItem("Realm of Ashes/Checks/Gari reference model")]
        public static void RunGari() => RunModels(new[] { "gari" }, true);

        [MenuItem("Realm of Ashes/Checks/Mourner waterworks model")]
        public static void RunMourner() => RunModels(new[] { "mourner" }, true);

        static async void RunModels(string[] selected, bool portrait)
        {
            if (running || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run the asset probe in an idle editor.");
            running = true;
            var imports = new List<GltfImport>();
            var actors = new List<GameObject>();
            var preview = new PreviewRenderUtility();
            string project = Directory.GetParent(Application.dataPath).FullName;
            bool listener = portrait && selected[0] == "listener";
            bool dustling = portrait && selected[0] == "dustling";
            bool rykhlyak = portrait && selected[0] == "rykhlyak";
            bool gari = portrait && selected[0] == "gari";
            bool mourner = portrait && selected[0] == "mourner";
            string[] selectedActions = mourner ? Actions.Concat(new[] { "lure" }).ToArray() : Actions;
            string output = Path.Combine(project, "Library", mourner ? "MournerWaterworksProbe" : gari ? "GariReferenceProbe" : rykhlyak ? "RykhlyakReferenceProbe" : dustling ? "DustlingReferenceProbe" : listener ? "ListenerReferenceProbe" : portrait ? "BurnedPolygonProbe" : "CreatureModelProbe");
            Directory.CreateDirectory(output);
            var report = new JObject { ["status"] = "RUNNING", ["models"] = new JArray() };
            try
            {
                if (mourner)
                {
                    var audioRows = new JArray();
                    foreach (string cue in new[] { "idle", "step", "lure", "attack", "hurt", "death" })
                    {
                        AudioClip clip = Resources.Load<AudioClip>("Audio/Creatures/Mourner/" + cue);
                        Require(clip != null && clip.channels == 1 && clip.length > .15f, "Missing Mourner audio: " + cue);
                        Require(clip.LoadAudioData(), "Cannot load audio PCM: " + cue);
                        var pcm = new float[clip.samples * clip.channels];
                        Require(clip.GetData(pcm, 0), "Cannot read audio PCM: " + cue);
                        Require(pcm.All(v => !float.IsNaN(v) && !float.IsInfinity(v)), "Invalid PCM: " + cue);
                        float peak = pcm.Max(v => Mathf.Abs(v));
                        Require(peak > .05f && peak < .99f, "Silent or clipped audio: " + cue);
                        audioRows.Add(new JObject { ["cue"] = cue, ["seconds"] = clip.length, ["peak"] = peak });
                    }
                    Require(RoaEnemies.CreatureAttackClip(new JObject { ["creatureTypeId"] = "mourner" }, "borrowed_voice") == "lure", "Voice must animate the paired vocal sacs");
                    Require(RoaEnemies.CreatureAttackClip(new JObject { ["creatureTypeId"] = "mourner" }, "spillway_bite") == "attack", "Bite must use the ground attack");
                    Require(RoaEnemies.CreatureAttackClip(new JObject { ["creatureTypeId"] = "listener" }, "borrowed_voice") == "attack", "Other species must retain their attack");
                    report["audioAssets"] = audioRows;
                }
                preview.camera.orthographic = true;
                preview.camera.orthographicSize = 5.4f;
                preview.camera.nearClipPlane = .1f;
                preview.camera.farClipPlane = 100f;
                preview.camera.transform.position = new Vector3(2f, 10f, 15f);
                preview.camera.transform.LookAt(new Vector3(0f, .6f, 0f));
                preview.camera.clearFlags = CameraClearFlags.Color;
                preview.camera.backgroundColor = new Color(.12f, .14f, .16f);
                preview.lights[0].intensity = 1.25f;
                preview.lights[0].transform.rotation = Quaternion.Euler(35f, 25f, 0f);
                preview.lights[1].intensity = .65f;
                preview.ambientColor = new Color(.4f, .4f, .4f);
                if (portrait)
                {
                    preview.lights[0].transform.rotation = Quaternion.Euler(35f, 205f, 0f);
                    preview.lights[1].transform.rotation = Quaternion.Euler(25f, 125f, 0f);
                    preview.camera.orthographicSize = 1.08f;
                    preview.camera.transform.position = new Vector3(0f, 1.5f, 3.5f);
                    preview.camera.transform.LookAt(new Vector3(0f, .90f, 0f));
                    if (listener)
                    {
                        preview.camera.orthographicSize = 1.05f;
                        preview.camera.transform.position = new Vector3(1.8f, 1.7f, 3.4f);
                        preview.camera.transform.LookAt(new Vector3(0f, .70f, 0f));
                    }
                    if (dustling)
                    {
                        preview.camera.orthographicSize = 1.0f;
                        preview.camera.transform.position = new Vector3(1.8f, 1.8f, 3.4f);
                        preview.camera.transform.LookAt(new Vector3(0f, .60f, 0f));
                    }
                }
                for (int i = 0; i < selected.Length; i++)
                {
                    string species = selected[i];
                    string key = "kromka" + char.ToUpperInvariant(species[0]) + species.Substring(1);
                    Require(RoaEnemyModels.OwnsVisual(key), key + " still uses a placeholder.");
                    string file = Path.GetFullPath(Path.Combine(project, "..", "public", RoaEnemyModels.Url(key).TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
                    var import = new GltfImport(deferAgent: new UninterruptedDeferAgent()); imports.Add(import);
                    Require(await import.Load(new Uri(file).AbsoluteUri,
                        new ImportSettings { AnimationMethod = AnimationMethod.Legacy }), "Cannot import " + file);
                    var actor = new GameObject("Probe:" + species);
                    actor.hideFlags = HideFlags.HideAndDontSave;
                    preview.AddSingleGO(actor); actors.Add(actor);
                    Require(await import.InstantiateMainSceneAsync(actor.transform), "Cannot instantiate " + species);
                    RoaEnemyModels.RestoreApprovedScale(key, actor.transform);
                    actor.transform.position = portrait ? Vector3.zero : new Vector3((i % 4 - 1.5f) * 3.2f, 0f, i / 4 == 0 ? 2f : -2f);
                    actor.transform.rotation = Quaternion.Euler(0f, (portrait ? 0f : -20f) + RoaEnemyModels.YawOffset(key), 0f);
                    var animation = actor.GetComponentInChildren<Animation>(true);
                    Require(animation != null, species + " has no legacy animation component.");
                    foreach (string action in selectedActions)
                        Require(animation.GetClip(action) != null, species + " lacks " + action);
                    var renderers = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    Require(renderers.Length > 0 && renderers.All(r => r.sharedMesh != null && r.bones.Length >= 12), species + " lacks a skin.");
                    foreach (string action in selectedActions)
                    {
                        AnimationClip clip = animation.GetClip(action);
                        Require(clip.length > .3f, species + "/" + action + " is empty.");
                        Transform[] bones = renderers.SelectMany(r => r.bones).Where(b => b != null).Distinct().ToArray();
                        Vector3[] initialPositions = null;
                        Quaternion[] initialRotations = null;
                        bool moved = false;
                        foreach (float fraction in new[] { 0f, .25f, .5f, .75f, 1f })
                        {
                            SamplePose(animation, clip, clip.length * fraction);
                            if (initialPositions == null)
                            {
                                initialPositions = bones.Select(b => b.localPosition).ToArray();
                                initialRotations = bones.Select(b => b.localRotation).ToArray();
                            }
                            else
                                moved |= bones.Where((b, j) => Vector3.Distance(b.localPosition, initialPositions[j]) > .0001f
                                    || Quaternion.Angle(b.localRotation, initialRotations[j]) > .05f).Any();
                            foreach (SkinnedMeshRenderer renderer in renderers)
                            {
                                var baked = new Mesh(); renderer.BakeMesh(baked);
                                Require(baked.vertexCount > 0 && baked.vertices.All(v =>
                                    !float.IsNaN(v.x + v.y + v.z) && !float.IsInfinity(v.x + v.y + v.z)), species + "/" + action + " has invalid deformed vertices.");
                                UnityEngine.Object.DestroyImmediate(baked);
                            }
                        }
                        Require(moved, species + "/" + action + " does not move its imported Unity bones.");
                    }
                    actor.AddComponent<RoaKromkaMutantPresentation>().Configure(species, key, "model-probe-" + species);
                    Require(actor.GetComponentsInChildren<MeshFilter>(true).Length == 0,
                        species + " has an attached primitive placeholder.");
                    if (species == "burned") Require(actor.GetComponentsInChildren<Transform>(true).Any(t => t.name == "hand_r"), "Burned weapon socket lost.");
                    ((JArray)report["models"]).Add(new JObject { ["species"] = species, ["renderers"] = renderers.Length,
                        ["bones"] = renderers[0].bones.Length, ["animations"] = new JArray(selectedActions) });
                }
                foreach (string action in selectedActions)
                {
                    foreach (GameObject actor in actors)
                    {
                        Animation animation = actor.GetComponentInChildren<Animation>(true);
                        AnimationClip clip = animation.GetClip(action);
                        SamplePose(animation, clip, clip.length * (action == "death" ? 1f : .55f));
                    }
                    using (var snapshot = new SkinPreviewSnapshot(actors))
                    {
                        if (dustling || rykhlyak || gari || mourner) FrameCompactCreature(preview, actors);
                        foreach (Vector2Int size in new[] { new Vector2Int(1280, 720), new Vector2Int(896, 414) })
                        {
                            preview.BeginStaticPreview(new Rect(0, 0, size.x, size.y));
                            preview.Render(true);
                            Texture2D frame = preview.EndStaticPreview();
                            File.WriteAllBytes(Path.Combine(output, action + "-" + size.x + "x" + size.y + ".png"), frame.EncodeToPNG());
                            UnityEngine.Object.DestroyImmediate(frame);
                        }
                    }
                }
                if (portrait)
                {
                    GameObject actor = actors[0];
                    Animation animation = actor.GetComponentInChildren<Animation>(true);
                    SamplePose(animation, animation.GetClip("idle"), 0f);
                    using (var snapshot = new SkinPreviewSnapshot(actors))
                    {
                        if (dustling || rykhlyak || gari || mourner) FrameCompactCreature(preview, actors);
                        for (int yaw = 0; yaw < 360; yaw += 90)
                        {
                            actor.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                            preview.BeginStaticPreview(new Rect(0, 0, 1280, 720)); preview.Render(true);
                            Texture2D frame = preview.EndStaticPreview();
                            File.WriteAllBytes(Path.Combine(output, "facing-" + yaw + ".png"), frame.EncodeToPNG());
                            UnityEngine.Object.DestroyImmediate(frame);
                        }
                    }
                }
                report["status"] = "PASS";
                Debug.Log("[CREATURE MODELS] PASS: " + selected.Length + " real GLBs, sampled skinned actions, no primitive overlays; " + output);
            }
            catch (Exception error)
            {
                report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error);
            }
            finally
            {
                preview.Cleanup();
                foreach (GltfImport import in imports) import.Dispose();
                report["at"] = DateTime.UtcNow.ToString("o");
                File.WriteAllText(Path.Combine(output, "report.json"), report.ToString());
                running = false;
            }
        }
        static void FrameCompactCreature(PreviewRenderUtility preview, List<GameObject> actors)
        {
            // Frame the sampled CPU skin, including the taller side-fall pose.
            var renderers = actors.SelectMany(a => a.GetComponentsInChildren<MeshRenderer>(true)).Where(r => r.enabled).ToArray();
            if (renderers.Length == 0) return;
            Bounds bounds = renderers[0].bounds;
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            preview.camera.transform.position = bounds.center + new Vector3(1.8f, 1.2f, 3.4f);
            preview.camera.transform.LookAt(bounds.center);
            float extent = 0f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = bounds.center + Vector3.Scale(bounds.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 point = preview.camera.transform.InverseTransformPoint(corner);
                extent = Mathf.Max(extent, Mathf.Abs(point.y), Mathf.Abs(point.x) * 9f / 16f);
            }
            preview.camera.orthographicSize = Mathf.Max(1f, extent * 1.1f);
        }
        sealed class SkinPreviewSnapshot : IDisposable
        {
            readonly List<GameObject> objects = new List<GameObject>();
            readonly List<Mesh> meshes = new List<Mesh>();
            readonly List<SkinnedMeshRenderer> originals = new List<SkinnedMeshRenderer>();

            public SkinPreviewSnapshot(IEnumerable<GameObject> actors)
            {
                // StaticPreview can reuse a GPU skin from the preceding render.
                // Bake the currently sampled bones for this frame, as validated
                // above, and render that exact geometry in the preview scene.
                foreach (var actor in actors)
                foreach (var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!skin.enabled) continue;
                    var mesh = new Mesh(); skin.BakeMesh(mesh); meshes.Add(mesh);
                    var frozen = new GameObject("SampledSkin:" + skin.name);
                    frozen.hideFlags = HideFlags.HideAndDontSave;
                    frozen.layer = skin.gameObject.layer;
                    frozen.transform.SetParent(skin.transform, false);
                    frozen.AddComponent<MeshFilter>().sharedMesh = mesh;
                    frozen.AddComponent<MeshRenderer>().sharedMaterials = skin.sharedMaterials;
                    objects.Add(frozen); originals.Add(skin); skin.enabled = false;
                }
            }

            public void Dispose()
            {
                foreach (var obj in objects) UnityEngine.Object.DestroyImmediate(obj);
                foreach (var mesh in meshes) UnityEngine.Object.DestroyImmediate(mesh);
                foreach (var skin in originals) if (skin != null) skin.enabled = true;
            }
        }
        static void SamplePose(Animation animation, AnimationClip clip, float time)
        {
            // Sample one Legacy state exactly as the client does. Otherwise an
            // enabled previous state can overwrite subsequent clip samples.
            animation.Stop();
            foreach (AnimationState other in animation) other.enabled = false;
            AnimationState state = animation[clip.name];
            Require(state != null, "Missing Legacy state " + clip.name);
            state.wrapMode = WrapMode.ClampForever;
            state.weight = 1f; state.time = time; state.enabled = true;
            animation.Sample(); state.enabled = false;
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
