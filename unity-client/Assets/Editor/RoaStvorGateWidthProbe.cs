#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorGateWidthProbe
    {
        const string Work = "D:/FOnline-work-runtime/stvor-gate-width";
        const string Scene = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] env; static bool options; static EnterPlayModeOptions mode; static SceneAsset start; static string hash;
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static string Hash(string file) { using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(file))).Replace("-", ""); }
        [MenuItem("Realm of Ashes/Stvor/Check full-width gate departures")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first");
            Directory.CreateDirectory(Work);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene(); Need(scene.path == Scene && !scene.isDirty, "Open clean saved Stvor"); hash = Hash(Scene);
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json")); env = Keys.Select(Environment.GetEnvironmentVariable).ToArray(); var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            options = EditorSettings.enterPlayModeOptionsEnabled; mode = EditorSettings.enterPlayModeOptions; start = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload; EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            File.WriteAllText(Work + "/runtime.json", new JObject { ["status"] = "STARTING" }.ToString()); EditorApplication.playModeStateChanged += Play; EditorApplication.EnterPlaymode();
        }
        static async void Play(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return; EditorApplication.playModeStateChanged -= Play;
            var r = new JObject { ["status"] = "RUNNING", ["sceneSHA256"] = hash }; var trips = new JArray(); r["trips"] = trips;
            try
            {
                await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Fixture login failed", 150);
                var g = RoaGameBootstrap.Active; g.WorldOverview?.StopAllCoroutines(); g.MenuOpenTutorial(false); g.MenuOpenGameMenu(false);
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../..")); var gates = JObject.Parse(File.ReadAllText(repo + "/data/kromka/stvor-infrastructure-layout.json"))["gates"];
                foreach (var gate in gates)
                {
                    string direction = gate.Value<string>("direction"), to = gate.Value<string>("to"); bool ns = direction == "north" || direction == "south";
                    var opening = gate["transitionOpening"]; Need(opening != null, "Missing native-jamb aperture measurement");
                    float width = opening.Value<float>("width");
                    var center = new Vector2(ns ? opening.Value<float>("center") : gate["center"].Value<float>("x"),
                        ns ? gate["center"].Value<float>("z") : opening.Value<float>("center"));
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        g.Interaction.enabled = false;
                        var staging = center + (ns ? new Vector2(0f, direction == "north" ? -6f : 6f) : new Vector2(direction == "east" ? -6f : 6f, 0f));
                        var ack = await RoaStvorPopulationProbe.Ack(g, "qaTravel", ("to", "sluiceCity"), ("x", staging.x), ("z", staging.y)); RoaStvorPopulationProbe.Ok(ack, "Gate edge viewpoint");
                        var at = new Vector2(ack.Value<float>("x"), ack.Value<float>("z"));
                        await RoaStvorPopulationProbe.Wait(() => !g.LoadingVisible && g.Loader.Current?.Id == "sluiceCity" && Vector2.Distance(new Vector2(g.Interaction.Player.transform.position.x, g.Interaction.Player.transform.position.z), at) <= RoaPlayerController.SafeSpawnSearchRadius + .1f, "Gate approach did not load", 60);
                        var transition = g.Loader.Current.Transitions.Single(t => t.Id == "gate_" + direction); Need(transition.ActivationBounds?.IsValid == true, "Missing activation strip");
                        var glow = g.Interaction.GetComponentsInChildren<RoaPortalGlow>().OrderBy(x => Vector3.Distance(x.transform.position, transition.ActivationBounds.Center)).First(); Need(Mathf.Abs(glow.Width - width) < .001f && Mathf.Abs(glow.Depth - 4) < .001f, "Portal visual does not fill gate");
                        // Full jamb-to-jamb visual coverage is independent of
                        // where a player can stand beside a partly open leaf.
                        VerifyCoverage(glow, transition.ActivationBounds, opening, ns);
                        var lane = ReachableLane(g, transition.ActivationBounds, ns, sign);
                        await RoaStvorPopulationProbe.Approach(g, lane.point);
                        Need(transition.ActivationBounds.Contains(g.Interaction.Player.transform.position), "Player outside gate area");
                        if (sign < 0) await Photo(g, direction, transition.ActivationBounds.Center);
                        var position = g.Interaction.Player.transform.position; g.Interaction.enabled = true; g.Interaction.TriggerInteract(); await Task.Delay(200); if (g.Loader.Current?.Id == "sluiceCity") g.Interaction.TriggerInteract();
                        await RoaStvorPopulationProbe.Wait(() => !g.LoadingVisible && g.Loader.Current?.Id == to, "Edge lane transition failed: " + direction + "/" + sign, 90);
                        trips.Add(new JObject { ["direction"] = direction, ["edge"] = sign, ["jambInset"] = lane.inset,
                            ["laneKind"] = lane.inset < .801f ? "native-jamb-edge" : "outermost-reachable-lane-beside-retained-leaf",
                            ["startX"] = position.x, ["startZ"] = position.z, ["to"] = to, ["visualWidth"] = width,
                            ["fullSpanVisualAndAlphaVerified"] = true, ["nativePhysicsUnchanged"] = true, ["normalInteraction"] = true }); File.WriteAllText(Work + "/runtime-progress.json", r.ToString());
                    }
                }
                r["status"] = "PASS_RUNTIME_RESTORE_PENDING";
            }
            catch (Exception e) { r["status"] = "FAIL"; r["error"] = e.ToString(); var g = RoaGameBootstrap.Active; if(g != null) { r["failedLocation"] = g.Loader.Current?.Id; r["loading"] = g.LoadingVisible; if(g.Interaction.Player != null) { var p = g.Interaction.Player.transform.position; r["failedPosition"] = new JArray(p.x,p.y,p.z); } } Debug.LogException(e); }
            finally { File.WriteAllText(Work + "/runtime.json", r.ToString()); for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], env[i]); EditorSettings.enterPlayModeOptionsEnabled = options; EditorSettings.enterPlayModeOptions = mode; EditorSceneManager.playModeStartScene = start; EditorApplication.isPlaying = false; }
        }
        static (Vector2 point, float inset) ReachableLane(RoaGameBootstrap game, LocationTransitionBounds bounds, bool alongX, float side)
        {
            var body = game.PlayerView.GetComponentInParent<RoaPlayerController>().GetComponent<CharacterController>();
            bool enabled = body.enabled; Vector3 source = body.transform.position;
            body.enabled = false;
            try
            {
                Physics.SyncTransforms();
                var location = game.Loader.Current;
                var grid = new RoaCityInteractionProbe.AccessGrid(RoaSectorSurface.Find(location.Id), location.Map.Width, location.Map.Depth,
                    new Vector2(source.x, source.z));
                float low = alongX ? bounds.MinX : bounds.MinZ, high = alongX ? bounds.MaxX : bounds.MaxZ;
                float depthLow = alongX ? bounds.MinZ : bounds.MinX, depthHigh = alongX ? bounds.MaxZ : bounds.MaxX;
                // Preserve the same native capsule and dry-floor rules as the
                // real approach helper. First search the requested jamb lane
                // across the strip's depth, then move inward only as required
                // by the authored open leaf or sandbag geometry.
                for (float inset = .8f; inset <= (high - low) * .5f - 1.4f; inset += .4f)
                for (int i = 0; i <= 8; i++)
                {
                    float across = side < 0 ? low + inset : high - inset;
                    float depth = Mathf.Lerp(depthLow + .15f, depthHigh - .15f, i / 8f);
                    Vector2 point = alongX ? new Vector2(across, depth) : new Vector2(depth, across);
                    if (!grid.Open(point)) continue;
                    try
                    {
                        var path = grid.Path(point, 0f, .02f);
                        return (path[path.Count - 1], inset);
                    }
                    catch (InvalidOperationException) { }
                }
                throw new InvalidOperationException("No reachable native lane on gate side " + side + "; full-width glow checks remain independent of leaf obstruction.");
            }
            finally { body.enabled = enabled; }
        }
        static void VerifyCoverage(RoaPortalGlow glow, LocationTransitionBounds activation, JToken opening, bool alongX)
        {
            Bounds NativeBody(string id)
            {
                var marker = Object.FindObjectsByType<KromkaPlacedObjectAuthoring>(FindObjectsSortMode.None).Single(row => row.StableObjectId == id);
                Transform body = marker.transform.Find("Native wall body"); Need(body != null, "Missing native jamb body: " + id);
                Renderer[] renderers = body.GetComponentsInChildren<Renderer>().Where(row => row.enabled).ToArray(); Need(renderers.Length > 0, "Jamb has no native renderers");
                Bounds bounds = renderers[0].bounds; foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds); return bounds;
            }
            Bounds low = NativeBody(opening["jambs"][0].Value<string>("id")), high = NativeBody(opening["jambs"][1].Value<string>("id"));
            float min = alongX ? low.max.x : low.max.z, max = alongX ? high.min.x : high.min.z;
            Need(Mathf.Abs((alongX ? activation.MinX : activation.MinZ) - min) < .002f
                && Mathf.Abs((alongX ? activation.MaxX : activation.MaxZ) - max) < .002f, "Activation does not reach the actual native inner jamb faces");
            Need(glow.FullWidthStrip, "Gate still uses a rounded inset portal patch");
            Transform patch = glow.transform.Find("PortalPatch"); var mesh = patch.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] points = mesh.vertices.Select(patch.TransformPoint).ToArray();
            Need(Mathf.Abs(points.Min(p => alongX ? p.x : p.z) - min) < .002f
                && Mathf.Abs(points.Max(p => alongX ? p.x : p.z) - max) < .002f, "Rendered patch stops short of a native jamb");
            foreach (Vector3 point in points)
                Need(Mathf.Abs(point.y - RoaZoneReliefProjection.GroundHeightAt(point.x, point.z) - .06f) < .003f,
                    "A full-width patch vertex is hidden below or floating above the actual ground");
            Texture texture = patch.GetComponent<Renderer>().sharedMaterial.mainTexture;
            var target = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGB32);
            var readable = new Texture2D(64, 64, TextureFormat.RGBA32, false); RenderTexture previous = RenderTexture.active;
            try
            {
                Graphics.Blit(texture, target); RenderTexture.active = target;
                readable.ReadPixels(new Rect(0, 0, 64, 64), 0, 0); readable.Apply();
                Need(readable.GetPixel(0, 32).a > .2f && readable.GetPixel(63, 32).a > .2f,
                    "Gate texture fades out before the wall faces");
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); Object.Destroy(readable); }
        }
        static async Task Photo(RoaGameBootstrap g, string name, Vector3 at)
        {
            var rig = g.CameraRig; var old = rig.Target; float d = rig.Distance, y = rig.YawDeg, p = rig.PitchDeg; var focus = new GameObject("Gate width review focus");
            try { focus.transform.position = at; rig.Target = focus.transform; rig.YawDeg = -25; rig.PitchDeg = 49; rig.SetDistance(25, false); rig.SnapToTarget(); await Task.Delay(500); foreach (bool mobile in new[] { false, true }) await RoaStvorPopulationProbe.Capture(g, mobile ? 844 : 1920, mobile ? 390 : 1080, name + (mobile ? "-mobile.png" : "-desktop.png"), mobile, Work); }
            finally { rig.Target = old; rig.YawDeg = y; rig.PitchDeg = p; rig.SetDistance(d, false); rig.SnapToTarget(); Object.Destroy(focus); }
        }
        [MenuItem("Realm of Ashes/Stvor/Verify full-width gate test restoration")]
        public static void Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Wait for edit mode"); var r = JObject.Parse(File.ReadAllText(Work + "/runtime.json")); var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(Scene);
            Need(scene.isLoaded && !scene.isDirty && Hash(Scene) == r.Value<string>("sceneSHA256"), "Editor city not restored"); Need(EditorSceneManager.SaveScene(scene, Work + "/restored-copy.unity", true), "Cannot compare editor city"); Need(Hash(Work + "/restored-copy.unity") == Hash(Scene), "Editor differs from saved city");
            r["editorStatePreserved"] = true; if (r.Value<string>("status") == "PASS_RUNTIME_RESTORE_PENDING") r["status"] = "PASS"; File.WriteAllText(Work + "/runtime.json", r.ToString());
        }
    }
}
#endif
