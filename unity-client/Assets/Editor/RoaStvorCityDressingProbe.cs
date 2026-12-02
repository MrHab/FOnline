#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exercises the saved dressing in the real client against an isolated server.</summary>
    public static partial class RoaStvorCityDressingProbe
    {
        const string Folder = "D:/FOnline-work-runtime/stvor-city-dressing/runtime";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly string[] Env = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnv;
        static bool oldOptions;
        static EnterPlayModeOptions oldMode;
        static SceneAsset oldStart;
        static string CityPath => Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations/sluiceCity.json"));
        static string PlanPath => Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/stvor-city-dressing.json"));
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static string Sha(string path) { using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        static Vector2 Xz(JToken p) => new Vector2(p.Value<float>("x"), p.Value<float>("z"));

        [MenuItem("Realm of Ashes/Stvor/Check city dressing in game (keep editor open)")]
        public static void RunMenu()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before native dressing checks");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Save the open scene before native dressing checks");
            var fixture = JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));
            Directory.CreateDirectory(Folder);
            string previous = Folder + "/report.json";
            if (File.Exists(previous)) File.Copy(previous, Folder + "/previous-report.json", true);
            File.WriteAllText(previous, new JObject { ["status"] = "STARTING" }.ToString());
            oldEnv = Env.Select(Environment.GetEnvironmentVariable).ToArray();
            var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            EditorApplication.playModeStateChanged += OnPlay;
            EditorApplication.EnterPlaymode();
        }
        static async void OnPlay(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnPlay;
            string previous = Folder + "/previous-report.json";
            var report = File.Exists(previous) ? JObject.Parse(File.ReadAllText(previous)) : new JObject();
            if (report.Value<string>("citySHA256") != Sha(CityPath) || report.Value<string>("planSHA256") != Sha(PlanPath)) report = RetainUnchangedExterior();
            report["status"] = "RUNNING"; report["citySHA256"] = Sha(CityPath); report["planSHA256"] = Sha(PlanPath); report.Remove("error");
            try { await Audit(report); report["status"] = "PASS"; Debug.Log("[STVOR DRESSING] Native gameplay acceptance PASS"); }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                Save(report);
                for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], oldEnv[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                EditorApplication.isPlaying = false;
            }
        }
        static JObject RetainUnchangedExterior()
        {
            string admissionPath = Folder + "/retention-admission.json", previousPath = Folder + "/retained-before-hydraulics.json";
            if (!File.Exists(admissionPath) || !File.Exists(previousPath)) return new JObject();
            var admission = JObject.Parse(File.ReadAllText(admissionPath));
            if (admission.Value<string>("status") != "PASS_UNCHANGED_WALKING_UNION" || admission.Value<string>("citySHA256") != Sha(CityPath) || admission.Value<string>("planSHA256") != Sha(PlanPath)) return new JObject();
            Need(admission.Value<string>("sourceRuntimeSHA256") == Sha(previousPath), "Retained actual controller evidence changed");
            Need(admission.Value<string>("savedNativeSHA256") == Sha("D:/FOnline-work-runtime/stvor-city-dressing/saved.json"), "Retained exterior admission no longer matches saved geometry");
            var report = JObject.Parse(File.ReadAllText(previousPath));
            Need(report.Value<string>("citySHA256") == admission.Value<string>("beforeCitySHA256"), "Retained native walks belong to another city revision");
            report["retention"] = admission;
            report["normalHudUnobscured"] = false;
            return report;
        }
        static void Save(JObject report) => File.WriteAllText(Folder + "/report.json", report.ToString());
        static async Task Stage(RoaGameBootstrap game, Vector2 at)
        {
            RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", at.x), ("z", at.y)), "Dressing fixture staging");
            await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible && game.Loader.Current?.Id == "sluiceCity", "Saved Stvor did not load", 120);
            await Task.Delay(250);
        }
        static async Task Audit(JObject report)
        {
            await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Dressing fixture login failed", 180);
            var game = RoaGameBootstrap.Active;
            game.MenuOpenTutorial(false); game.MenuOpenGameMenu(false); game.WorldOverview?.StopAllCoroutines();
            var city = JObject.Parse(File.ReadAllText(CityPath)); var plan = JObject.Parse(File.ReadAllText(PlanPath));
            var spawn = Xz(city["spawn"]);
            if (game.Loader.Current?.Id != "sluiceCity") await Stage(game, spawn);
            var poses = new JArray(); report["nativeItems"] = poses;
            foreach (var row in city["objects"].OfType<JObject>().Where(r => r.Value<string>("id").StartsWith("stvor_dress_", StringComparison.Ordinal)))
            {
                string id = row.Value<string>("id");
                Need(game.Loader.TryGetObjectRoot(id, out var root), "Runtime native dressing missing: " + id);
                var p = row["position"];
                Need(Vector3.Distance(root.transform.position, new Vector3(p.Value<float>("x"), p.Value<float>("y"), p.Value<float>("z"))) < .002f, "Runtime changed saved dressing pose: " + id);
                Need(Vector3.Distance(root.transform.lossyScale, Vector3.one) < .0001f, "Runtime resized native placement frame: " + id);
                Need(root.GetComponentsInChildren<MeshRenderer>(true).Any(r => r.sharedMaterial != null), "Runtime native renderers/materials missing: " + id);
                poses.Add(new JObject { ["id"] = id, ["savedPosePreserved"] = true });
            }
            Need(poses.Count == plan["groups"].Sum(g => g["items"].Count()), "Native dressing count differs from authored plan");
            await CaptureAreas(game, plan, spawn, report);
            if (plan.Value<int?>("semanticRevision") >= 2) await CheckFunctionalPlacement(game, report);
            var profile = RoaSectorSurface.Find("sluiceCity");
            var controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
            var body = controller.GetComponent<CharacterController>();
            bool controllerEnabled = controller.enabled, bodyEnabled = body.enabled;
            if (!(report["roundTripWalks"] is JArray)) report["roundTripWalks"] = new JArray();
            var walks = (JArray)report["roundTripWalks"];
            var failures = new JArray(); report["failures"] = failures;
            try
            {
                controller.enabled = false; body.enabled = false;
                foreach (var group in plan["groups"].OfType<JObject>())
                {
                    string id = group.Value<string>("id");
                    if (walks.OfType<JObject>().Any(w => w.Value<string>("id") == id)) continue;
                    try
                    {
                        var origin = GroupOrigin(id, spawn);
                        var grid = new RoaCityInteractionProbe.AccessGrid(profile, 160, 160, origin);
                        var path = grid.Path(Xz(group["access"]), 0, .04f);
                        var walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, id, path);
                        walks.Add(new JObject { ["id"] = id, ["origin"] = new JObject { ["x"] = origin.x, ["z"] = origin.y }, ["outwardSteps"] = walk.outwardSteps, ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples, ["maximumFootGap"] = walk.maximumFootGap });
                    }
                    catch (Exception error) { failures.Add(new JObject { ["id"] = id, ["error"] = error.Message }); }
                    Save(report);
                }
                if (!walks.OfType<JObject>().Any(w => w.Value<string>("id") == "warehouse-both-doorways"))
                {
                    var warehouse = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, "warehouse-both-doorways", new List<Vector2> { new Vector2(25, 45), new Vector2(51, 45) });
                    walks.Add(new JObject { ["id"] = "warehouse-both-doorways", ["outwardSteps"] = warehouse.outwardSteps, ["returnSteps"] = warehouse.returnSteps, ["supportSamples"] = warehouse.supportSamples });
                }
                foreach (string resident in new[] { "stvor_resident_courtyard_a", "stvor_resident_courtyard_b", "stvor_resident_workshop" })
                {
                    if (walks.OfType<JObject>().Any(w => w.Value<string>("id") == resident)) continue;
                    var row = city["objects"].OfType<JObject>().Single(r => r.Value<string>("id") == resident);
                    var grid = new RoaCityInteractionProbe.AccessGrid(profile, 160, 160, resident.Contains("courtyard") ? new Vector2(11, -33) : new Vector2(-31, -51));
                    var walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, resident, grid.Path(Xz(row["position"]), .95f, 1.5f));
                    walks.Add(new JObject { ["id"] = resident, ["outwardSteps"] = walk.outwardSteps, ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples });
                }
            }
            finally { body.enabled = bodyEnabled; controller.enabled = controllerEnabled; }
            if (!(report["adjacentServices"] is JArray)) report["adjacentServices"] = new JArray();
            var services = (JArray)report["adjacentServices"];
            foreach (string service in new[] { "medic", "auction", "repair" })
            {
                if (services.OfType<JObject>().Any(s => s.Value<string>("service") == service)) continue;
                var actor = RoaStvorPopulationProbe.Actors(game).Single(a => a.Value<string>("service") == service);
                var at = new Vector2(actor.Value<float>("x"), actor.Value<float>("z"));
                controller.enabled = false; body.enabled = false; List<Vector2> path;
                try
                {
                    var grid = new RoaCityInteractionProbe.AccessGrid(profile, 160, 160, service == "medic" ? new Vector2(-14, 23) : new Vector2(25, 45));
                    path = service == "medic" ? grid.Path(at, .95f, 1.5f) : grid.Path(at + Vector2.down * 1.8f, 0, .02f);
                    await RoaCityInteractionProbe.WalkRoundTripAsync(profile, "adjacent-service-" + service, path);
                }
                finally { body.enabled = bodyEnabled; controller.enabled = controllerEnabled; }
                var endpoint = path[path.Count - 1]; await Stage(game, endpoint); await RoaStvorPopulationProbe.Approach(game, endpoint);
                Need(game.Enemies.TryFindInteractable(game.Interaction.Player.transform.position, game.Interaction.ActorRange, out var selected, out _) && selected.Value<string>("id") == actor.Value<string>("id"), "Service cannot be selected at reached endpoint: " + service);
                typeof(RoaInteraction).GetField("_candidate", Private).SetValue(game.Interaction, selected);
                var kind = typeof(RoaInteraction).GetField("_candidateKind", Private); kind.SetValue(game.Interaction, Enum.Parse(kind.FieldType, "Actor"));
                typeof(RoaInteraction).GetMethod("Interact", Private).Invoke(game.Interaction, null); await Task.Delay(300);
                Need(game.Interaction.NpcOpen && game.Interaction.NpcService == service, "Service UI did not open: " + service);
                if (service != "auction") RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game, "baseServiceAction", ("service", service), ("action", "state")), service + " authoritative service state");
                services.Add(new JObject { ["service"] = service, ["actualWalkAndSelectionAndUI"] = true });
                typeof(RoaInteraction).GetMethod("ClosePanel", Private).Invoke(game.Interaction, new object[] { false }); Save(report);
            }
            Need(Sha(CityPath) == report.Value<string>("citySHA256") && Sha(PlanPath) == report.Value<string>("planSHA256"), "Authored dressing changed during runtime acceptance");
            Need(failures.Count == 0, "Affected dressing approaches failed: " + failures);
        }
        static async Task CaptureAreas(RoaGameBootstrap game, JObject plan, Vector2 spawn, JObject report)
        {
            if (report.Value<bool?>("normalHudUnobscured") == true && report["photos"] is JArray retained && retained.Count >= 20 && retained.OfType<JObject>().All(p => File.Exists(Folder + "/" + p.Value<string>("file")))) return;
            // Close the fixture's first-run coach only in this play session.
            // Do not call Skip(), which would change the user's persistent prefs.
            if (game.FirstRunCoach != null)
            {
                typeof(RoaFirstRunCoach).GetField("_skipped", Private).SetValue(game.FirstRunCoach, true);
                var canvas = typeof(RoaFirstRunCoach).GetField("_canvas", Private).GetValue(game.FirstRunCoach) as Canvas;
                if (canvas != null) canvas.gameObject.SetActive(false);
            }
            game.MenuOpenTutorial(false);
            if (RoaChatCanvas.Active != null) typeof(RoaChatCanvas).GetMethod("CollapseChat", Private).Invoke(RoaChatCanvas.Active, null);
            var photos = new JArray();
            var unchangedGroups = report["retention"]?["retainedVisualGroups"]?.Values<string>().ToArray() ?? Array.Empty<string>();
            if (report["photos"] is JArray previousPhotos)
                foreach (var previous in previousPhotos.OfType<JObject>().Where(p => unchangedGroups.Any(id => p.Value<string>("file").StartsWith(id + "-", StringComparison.Ordinal))))
                {
                    var retainedPhoto = (JObject)previous.DeepClone(); retainedPhoto["sourceCitySHA256"] = report["retention"]["beforeCitySHA256"].DeepClone();
                    retainedPhoto["retainedUnchangedNativeGroup"] = true; photos.Add(retainedPhoto);
                }
            report["photos"] = photos;
            foreach (var group in plan["groups"].OfType<JObject>())
            {
                if (unchangedGroups.Contains(group.Value<string>("id"))) continue;
                await Stage(game, Xz(group["access"]));
                await Photo(game, group.Value<string>("id"), (JObject)group["photo"], photos); Save(report);
                if (group.Value<string>("id") == "water-treatment")
                {
                    Need(game.Loader.TryGetObjectRoot("stvor_dress_water_service_trailer", out var housing), "Saved water housing missing");
                    var assembly = housing.transform.Find("PressureFiltrationAssembly"); Need(assembly != null, "Actual runtime pressure filtration assembly missing");
                    Need(assembly.GetComponentsInChildren<MeshRenderer>(true).Count() > 40, "Runtime pressure equipment renderers missing");
                    var detail = assembly.TransformPoint(new Vector3(.2f, .654f + .8f, .85f));
                    await Photo(game, "water-filter-detail", new JObject { ["x"] = detail.x, ["y"] = detail.y, ["z"] = detail.z, ["distance"] = 1.7, ["minimumDistance"] = .2, ["yaw"] = 0, ["pitch"] = 10 }, photos);
                    foreach (bool mobile in new[] { false, true })
                    {
                        if (RoaChatCanvas.Active != null) typeof(RoaChatCanvas).GetMethod("CollapseChat", Private).Invoke(RoaChatCanvas.Active, null);
                        var onboarding = Object.FindAnyObjectByType<RoaKromkaOnboarding>();
                        Need(onboarding == null || !onboarding.IsActive, "Experienced review fixture still has an active tutorial overlay");
                        Need(RoaChatCanvas.Active == null || !(bool)typeof(RoaChatCanvas).GetField("_expanded", Private).GetValue(RoaChatCanvas.Active), "Review chat did not collapse");
                        string file = "water-normal-gameplay" + (mobile ? "-mobile.png" : "-desktop.png");
                        await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, file, mobile, Folder);
                        photos.Add(new JObject { ["file"] = file, ["mobileLandscape"] = mobile, ["normalPlayerCameraAndUI"] = true });
                    }
                }
            }
            await Stage(game, spawn);
            await Photo(game, "city-overview", new JObject { ["x"] = 0, ["z"] = 0, ["distance"] = 180, ["yaw"] = 25, ["pitch"] = 65 }, photos);
            report["normalHudUnobscured"] = true;
            Save(report);
        }
        static Vector2 GroupOrigin(string id, Vector2 spawn)
        {
            // Connect new pockets to existing accepted streets, rather than testing
            // arbitrary diagonal shortcuts across unrelated old rough terrain.
            switch (id)
            {
                case "technical-yard": return new Vector2(-65.7f, 4.8f);
                case "warehouse-unloading": return new Vector2(25, 45);
                case "shift-courtyard": return new Vector2(11, -41);
                case "household-corner": return new Vector2(-53, -21.1f);
                case "clinic-waiting": return new Vector2(-24.11477f, 15.61213f);
                case "workshop-supply": return new Vector2(-28.7f, -51);
                default: return spawn;
            }
        }
        static async Task Photo(RoaGameBootstrap game, string name, JObject spec, JArray photos)
        {
            var rig = game.CameraRig; var target = rig.Target;
            float distance = rig.Distance, min = rig.MinDistance, max = rig.MaxDistance, yaw = rig.YawDeg, pitch = rig.PitchDeg;
            var focus = new GameObject("City dressing photograph");
            var canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include).Where(c => c.isRootCanvas).Select(c => (canvas: c, enabled: c.enabled)).ToArray();
            try
            {
                foreach (var c in canvases) c.canvas.enabled = false;
                float x = spec.Value<float>("x"), z = spec.Value<float>("z");
                focus.transform.position = new Vector3(x, spec.Value<float?>("y") ?? RoaZoneReliefProjection.GroundHeightAt(x, z) + 1, z);
                rig.Target = focus.transform; rig.MinDistance = spec.Value<float?>("minimumDistance") ?? 4; rig.MaxDistance = 220; rig.YawDeg = spec.Value<float>("yaw"); rig.PitchDeg = spec.Value<float>("pitch");
                rig.SetDistance(spec.Value<float>("distance"), false); rig.SnapToTarget(); await Task.Delay(150);
                foreach (bool mobile in new[] { false, true })
                {
                    string file = name + (mobile ? "-mobile.png" : "-desktop.png");
                    await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, file, mobile, Folder);
                    photos.Add(new JObject { ["file"] = file, ["mobileLandscape"] = mobile, ["normalWorldLightingAndFog"] = true, ["uiHiddenForPhoto"] = true, ["cameraInsideServiceHousing"] = name == "water-filter-detail" });
                }
            }
            finally
            {
                foreach (var c in canvases) if (c.canvas != null) c.canvas.enabled = c.enabled;
                rig.Target = target; rig.MinDistance = min; rig.MaxDistance = max; rig.YawDeg = yaw; rig.PitchDeg = pitch; rig.SetDistance(distance, false); rig.SnapToTarget(); Object.Destroy(focus);
            }
        }
    }
}
#endif
