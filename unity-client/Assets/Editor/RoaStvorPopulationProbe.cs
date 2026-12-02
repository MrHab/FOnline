using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorPopulationProbe
    {
        static readonly string Folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/StvorPopulationProbe"));
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly string[] Env = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD" };
        static string[] oldEnv; static bool oldOptions; static EnterPlayModeOptions oldMode; static SceneAsset oldStart;
        static bool interactionsOnly, photosOnly, remainingOnly, presentationOnly, housingOnly, infrastructureOnly, infrastructureContinuation, infrastructureLightingOnly;
        static bool interactiveGuardRepair;
        [MenuItem("Realm of Ashes/Stvor/Check repaired guard structures (keep editor open)")]
        public static void RunGuardRepairInteractive()
        {
            interactionsOnly = photosOnly = remainingOnly = presentationOnly = housingOnly = infrastructureContinuation = infrastructureLightingOnly = false;
            infrastructureOnly = interactiveGuardRepair = true;
            RunBatch();
        }
        public static void RunInfrastructureBatch() { infrastructureOnly = true; RunBatch(); }
        public static void RunInfrastructureContinuationBatch() { infrastructureOnly = true; infrastructureContinuation = true; RunBatch(); }
        public static void RunInfrastructureLightingBatch() { infrastructureLightingOnly = true; RunBatch(); }
        public static void RunInteractionsBatch() { interactionsOnly = true; RunBatch(); }
        public static void RunPhotosBatch() { interactionsOnly = true; photosOnly = true; RunBatch(); }
        public static void RunRemainingBatch() { interactionsOnly = true; remainingOnly = true; RunBatch(); }
        public static void RunPresentationBatch() { presentationOnly = true; RunBatch(); }
        public static void RunFinalHousingBatch() { presentationOnly = true; housingOnly = true; RunBatch(); }
        static JArray FunctionalRows(JObject city) => new JArray(((JArray)city["objects"]).OfType<JObject>().OrderBy(o=>o.Value<string>("id"),StringComparer.Ordinal)
            .Select(o=>new JObject(new[]{"id","position","rotation","scale","collision","collisionParts","entity","interactive"}.Where(k=>o[k]!=null).Select(k=>new JProperty(k,o[k].DeepClone())))));
        static object Read(object obj, string field) => obj.GetType().GetField(field, Private).GetValue(obj);
        static void Call(object obj, string method, params object[] args) => obj.GetType().GetMethod(method, Private).Invoke(obj, args);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        public static void RunBatch()
        {
            Need((Application.isBatchMode || interactiveGuardRepair) && !EditorApplication.isPlayingOrWillChangePlaymode, "Use the explicit guard repair menu or a separate batch editor");
            if (interactiveGuardRepair)
                for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                    Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "Save the open scene before native guard checks");
            var fixture = JObject.Parse(File.ReadAllText(Folder + "/server.json"));
            oldEnv = Env.Select(Environment.GetEnvironmentVariable).ToArray();
            var values = new[] { "1", fixture.Value<string>("baseUrl"), fixture.Value<string>("login"), fixture.Value<string>("password") };
            for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], values[i]);
            oldOptions = EditorSettings.enterPlayModeOptionsEnabled; oldMode = EditorSettings.enterPlayModeOptions;
            oldStart = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            EditorApplication.playModeStateChanged += OnPlay; EditorApplication.EnterPlaymode();
        }
        static async void OnPlay(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnPlay;
            var report = new JObject(); if (interactiveGuardRepair) report["guardStructuresRepair"] = true; int code = 1;
            try { await Audit(report); report["status"] = "PASS"; code = 0; Debug.Log("[STVOR POPULATION PROBE] PASS " + Folder); }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally
            {
                File.WriteAllText(Folder + "/report.json", report.ToString());
                for (int i = 0; i < Env.Length; i++) Environment.SetEnvironmentVariable(Env[i], oldEnv[i]);
                EditorSettings.enterPlayModeOptionsEnabled = oldOptions; EditorSettings.enterPlayModeOptions = oldMode;
                EditorSceneManager.playModeStartScene = oldStart;
                if (Application.isBatchMode) EditorApplication.Exit(code);
                else EditorApplication.isPlaying = false;
            }
        }
        internal static async Task Wait(Func<bool> ready, string message, float seconds = 60)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!ready()) { Need(Time.realtimeSinceStartup < end, message); await Task.Delay(50); }
        }
        internal static async Task<JObject> Ack(RoaGameBootstrap game, string eventName, params (string, object)[] fields)
        {
            var result = new TaskCompletionSource<JObject>();
            game.Socket.EmitWithAck(eventName, fields.ToDictionary(f => f.Item1, f => f.Item2), eventName == "qaTravel" ? 45f : 8f, row => result.TrySetResult(row));
            Need(await Task.WhenAny(result.Task, Task.Delay(eventName == "qaTravel" ? 60000 : 15000)) == result.Task, "Socket acknowledgement timeout: " + eventName);
            return await result.Task;
        }
        internal static void Ok(JObject ack, string action) => Need(ack?.Value<bool?>("ok") == true, action + ": " + ack?.Value<string>("error"));
        internal static List<JObject> Actors(RoaGameBootstrap game)
        {
            return ((IDictionary)Read(game.Enemies, "_enemies")).Values.Cast<object>()
                .Select(e => (JObject)e.GetType().GetField("Snapshot").GetValue(e)).Where(s => s != null).ToList();
        }
        internal static async Task Approach(RoaGameBootstrap game, Vector2 endpoint)
        {
            var controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
            var body = controller.GetComponent<CharacterController>();
            controller.enabled = false;
            try
            {
                var source = new Vector2(body.transform.position.x, body.transform.position.z);
                body.enabled = false;
                var current = game.Loader.Current;
                var grid = new RoaCityInteractionProbe.AccessGrid(RoaSectorSurface.Find(current.Id), current.Map.Width, current.Map.Depth, source);
                // Keep a clear straight approach instead of unnecessarily
                // skimming an NPC along rounded one-metre grid nodes.
                int samples = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(source, endpoint) / .15f));
                bool direct = Enumerable.Range(0, samples + 1).All(i => grid.Open(Vector2.Lerp(source, endpoint, i / (float)samples)));
                var path = direct ? new List<Vector2> { source, endpoint } : grid.Path(endpoint, 0, .02f);
                body.enabled = true;
                foreach (var target in path.Skip(1))
                {
                    int limit = 200;
                    while (Vector2.Distance(new Vector2(body.transform.position.x, body.transform.position.z), target) > .04f)
                    {
                        Need(--limit > 0, "Native player blocked while approaching " + endpoint);
                        var delta = target - new Vector2(body.transform.position.x, body.transform.position.z);
                        var step = Vector2.ClampMagnitude(delta, .15f);
                        body.Move(new Vector3(step.x, -.04f, step.y));
                        await Task.Delay(75);
                        var response = new TaskCompletionSource<JObject>();
                        game.Socket.SendStateImmediately(body.transform.position, body.transform.eulerAngles.y, new Vector3(step.x, 0, step.y) / .075f, true, false, false, ack => response.TrySetResult(ack));
                        Need(await Task.WhenAny(response.Task, Task.Delay(15000)) == response.Task, "Approach state timeout");
                        var ack = await response.Task; Ok(ack, "Native approach");
                        var self = ack["self"] as JObject ?? ack;
                        Need(Vector2.Distance(new Vector2(self.Value<float>("x"), self.Value<float>("z")), new Vector2(body.transform.position.x, body.transform.position.z)) < .25f, "Server rejected native approach: " + endpoint + " local=" + body.transform.position + " authoritative=" + self["x"] + "," + self["z"]);
                    }
                }
                game.Socket.SendStateImmediately(body.transform.position, body.transform.eulerAngles.y, Vector3.zero, false, false, false);
            }
            finally { body.enabled = true; controller.enabled = true; }
            await Task.Delay(300);
        }
        static async Task Audit(JObject report)
        {
            await Wait(() =>
            {
                // NPC composition photos do not exercise the world map. Its
                // large Editor-only scene prewarm was tested separately above.
                if (photosOnly || presentationOnly) RoaGameBootstrap.Active?.WorldOverview?.StopAllCoroutines();
                return RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible;
            }, "Initial native login failed", 180);
            var game = RoaGameBootstrap.Active;
            game.MenuOpenTutorial(false); game.MenuOpenGameMenu(false);
            if (infrastructureLightingOnly) { await RoaStvorInfrastructureProbe.LightingOnly(game, report); return; }
            if(housingOnly)
            {
                var accepted=JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-civic-buildings/accepted-presentation-progress.json"));
                Need((accepted["walks"] as JArray)?.Count==6&&(accepted["interactions"] as JArray)?.Count==6&&(accepted["publicWorkshops"] as JArray)?.Count==6,"Accepted civic and workshop evidence missing");
                foreach(string key in new[]{"walks","interactions","publicWorkshops","residentialCities"})report[key]=accepted[key].DeepClone();
                report["retainedEvidence"]="accepted-presentation-progress.json; visual text fixes only; missing sixth-city receipt captured independently";
                await HousingPhotos(game,report);Need((report["residentialCities"] as JArray)?.Count==6,"Incomplete residential receipt");return;
            }
            string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations/sluiceCity.json"));
            var city = JObject.Parse(File.ReadAllText(file));
            var rows = ((JArray)city["objects"]).OfType<JObject>().Where(o => o["entity"]?.Value<string>("kind") == "npc").ToList();
            await Wait(() => rows.All(r => Actors(game).Any(a => a.Value<string>("name") == r.Value<string>("name"))), "Authored NPCs missing from actual server snapshot");
            var actors = Actors(game);
            Need(!actors.Any(a => (a.Value<string>("name") ?? "").Contains("Снабженец") || a.Value<string>("traderProfile") == "artifactOutfitter"), "Removed supplier respawned");
            // The live world may materialize visiting A-Life groups. Verify city
            // ownership by authored identity, not a global head count or role.
            var names = new HashSet<string>(rows.Select(r => r.Value<string>("name")));
            var humans = actors.Where(a => names.Contains(a.Value<string>("name")) || a.Value<string>("service") == "fastTravel").ToList();
            report["otherWorldActors"] = new JArray(actors.Where(a => !humans.Contains(a)).Select(a => new JObject { ["name"] = a["name"], ["role"] = a["role"], ["modelKey"] = a["modelKey"], ["faction"] = a["faction"] }));
            Need(!actors.Any(a => (a.Value<string>("name") ?? "").StartsWith("Створ:")), "Generated local crowd returned");
            report["observedHumans"] = new JArray(humans.Select(a => new JObject { ["name"] = a["name"], ["role"] = a["role"], ["service"] = a["service"], ["x"] = a["x"], ["z"] = a["z"] }));
            Need(humans.Count == 16, "Expected 15 authored humans plus conductor; got " + humans.Count);
            foreach (var row in rows)
            {
                var actor = actors.Single(a => a.Value<string>("name") == row.Value<string>("name"));
                float distance = Vector2.Distance(new Vector2(actor.Value<float>("x"), actor.Value<float>("z")), new Vector2(row["position"].Value<float>("x"), row["position"].Value<float>("z")));
                Need(distance < .3f, "Authored actor moved away from work point: " + row.Value<string>("id") + " gap=" + distance);
                if (row.Value<string>("id").StartsWith("stvor_")) Need(actor.Value<bool?>("canDialogue") != true && actor.Value<bool?>("tradeOpen") != true, "Background NPC exposes unsupported interaction");
            }
            report["serverPopulation"] = new JArray(humans.Select(a => new JObject { ["name"] = a["name"], ["service"] = a["service"], ["x"] = a["x"], ["z"] = a["z"], ["activity"] = a["activityType"] }));
            report["scope"] = "Real isolated Socket.IO room and native Wasteland client; saved scene; original CharacterController round trips; qaTravel used only to exercise UI at independently walked endpoints";
            if (interactiveGuardRepair)
            {
                try { await RoaNpcPresentationProbe.MeasureRuntime(game, report); }
                catch (Exception error) { report["npcPresentationError"] = error.Message; }
            }
            if (infrastructureOnly && !infrastructureContinuation && !interactiveGuardRepair) await RoaStvorInfrastructureProbe.Photos(game, report);
            if (infrastructureContinuation)
            {
                const string evidence = "D:/FOnline-work-runtime/stvor-infrastructure/";
                var accepted = JObject.Parse(File.ReadAllText(evidence + "accepted-service-workshop-progress.json"));
                var acceptedCity = JObject.Parse(File.ReadAllText(evidence + "accepted-service-definition.json"));
                Need(JToken.DeepEquals(FunctionalRows(city), FunctionalRows(acceptedCity)), "Services, actors or authoritative blocking geometry changed after accepted interaction walks");
                JArray PhysicsRows(JObject document) => new JArray(((JArray)document["artifacts"]).OfType<JObject>().Where(a => a.Value<bool?>("passable") == false)
                    .OrderBy(a => a.Value<string>("id"), StringComparer.Ordinal).Select(a => new JObject { ["id"] = a["id"], ["bounds"] = a["colliderBounds"], ["solids"] = a["solidFootprintsXZ"] }));
                Need(JToken.DeepEquals(PhysicsRows(JObject.Parse(File.ReadAllText(evidence + "accepted-service-native-geometry.json"))), PhysicsRows(JObject.Parse(File.ReadAllText(evidence + "native-built.json")))), "Native physical blockers changed after accepted service walks");
                Need((accepted["walks"] as JArray)?.Count == 6 && (accepted["interactions"] as JArray)?.Count == 6 && (accepted["publicWorkshops"] as JArray)?.Count == 6, "Incomplete service/workshop continuation evidence");
                foreach (string key in new[] { "walks", "interactions", "publicWorkshops" }) report[key] = accepted[key].DeepClone();
                report["retainedServiceEvidence"] = "Fresh native service/workshop walks and real Socket.IO interactions; identical actor/service definitions and exact native blocking colliders; unchanged saved terrain. Nonblocking pavement receives fresh direct controller walks below.";
                await RoaStvorInfrastructureProbe.Audit(game, report);
                Need(report["npcPresentationError"] == null, report.Value<string>("npcPresentationError")); return;
            }
            if(presentationOnly)
            {
                var accepted=JObject.Parse(File.ReadAllText(housingOnly?Folder+"/report.json":"D:/FOnline-work-runtime/stvor-civic-buildings/accepted-workshops-progress.json"));
                Need((accepted["walks"] as JArray)?.Count==6&&(accepted["interactions"] as JArray)?.Count==6&&(accepted["publicWorkshops"] as JArray)?.Count==6,"Completed service/workshop acceptance required before presentation continuation");
                var acceptedCity=JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-civic-buildings/accepted-service-definition.json"));
                Need(JToken.DeepEquals(FunctionalRows(city),FunctionalRows(acceptedCity)),"Functional city changed after accepted walks");
                foreach(string key in new[]{"walks","interactions","publicWorkshops","retainedServiceEvidence"})if(accepted[key]!=null)report[key]=accepted[key].DeepClone();
                if(housingOnly){report["residentialCities"]=accepted["residentialCities"].DeepClone();await HousingPhotos(game,report);Need((report["residentialCities"] as JArray)?.Count==6,"Incomplete residential receipt");return;}
                await WorldPhotos(game,report);await HousingPhotos(game,report);return;
            }
            if (photosOnly)
            {
                var accepted = JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-civic-buildings/accepted-presentation-progress.json"));
                Need(accepted["interactions"] is JArray acceptedInteractions && acceptedInteractions.Count == 6 && acceptedInteractions.OfType<JObject>().All(i => i.Value<string>("status") == "PASS") && (accepted["walks"] as JArray)?.Count == 6, "Six functional acceptances required before photos-only run");
                Need(JToken.DeepEquals(FunctionalRows(city),FunctionalRows(JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-civic-buildings/accepted-service-definition.json")))),"Functional geometry changed after accepted service walks");
                foreach(string key in new[]{"walks","interactions","publicWorkshops","residentialCities"})report[key]=accepted[key].DeepClone();
                await CaptureMunicipalFee(game);await WorldPhotos(game, report);await HousingPhotos(game,report);return;
            }
            var controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
            controller.enabled = false; var playerBody = controller.GetComponent<CharacterController>(); playerBody.enabled = false;
            Physics.SyncTransforms();
            var p = RoaSectorSurface.Find("sluiceCity");
            var spawn = new Vector2(city["spawn"].Value<float>("x"), city["spawn"].Value<float>("z"));
            RoaCityInteractionProbe.AccessGrid grid = null;
            var prior = interactionsOnly ? JObject.Parse(File.ReadAllText(remainingOnly ? "D:/FOnline-work-runtime/stvor-civic-buildings/accepted-service-progress.json" : Folder + "/progress.json")) : null;
            if (remainingOnly)
            {
                var acceptedCity=JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-civic-buildings/accepted-service-definition.json"));
                Need(JToken.DeepEquals(FunctionalRows(city),FunctionalRows(acceptedCity)),"Functional city geometry changed after passing service walks");
                Need((prior["walks"] as JArray)?.Count==6&&(prior["interactions"] as JArray)?.Count==6,"Six accepted services required for continuation");
                report["retainedServiceEvidence"]="accepted-service-progress.json; identical poses, collision, actors and interaction definitions; only facade graphics changed";
            }
            else if (interactionsOnly) Need(File.GetLastWriteTimeUtc("Assets/Scenes/Kromka/Locations/sluiceCity.unity") < File.GetLastWriteTimeUtc(Folder + "/progress.json"), "Scene changed after passing walks");
            var walks = new JArray(); report["walks"] = walks;
            var endpoints = new Dictionary<string, Vector2>();
            foreach (string id in interactiveGuardRepair ? new[] { "auctioneer", "repairman", "marina_velskaya", "faction_registrar", "conductor" } : new[] { "marina_velskaya", "faction_registrar", "auctioneer", "medic", "repairman", "conductor" })
            {
                var actor = id == "conductor" ? humans.Single(a => a.Value<string>("service") == "fastTravel")
                    : humans.Single(a => a.Value<string>("name") == rows.Single(r => r.Value<string>("id") == id).Value<string>("name"));
                var target = new Vector2(actor.Value<float>("x"), actor.Value<float>("z"));
                // Choose an actually open approach in the NPC's interaction
                // annulus; civic desks need not face the historic bank counters.
                Vector2? counter = null;
                if (interactiveGuardRepair && (id == "auctioneer" || id == "repairman")) counter = target + Vector2.down * 1.8f;
                if (interactionsOnly)
                {
                    var previousWalk = ((JArray)prior["walks"]).OfType<JObject>().Single(w => w.Value<string>("id") == id);
                    var previousPoint = new Vector2(previousWalk["endpoint"].Value<float>("x"), previousWalk["endpoint"].Value<float>("z"));
                    if (!counter.HasValue || Vector2.Distance(counter.Value, previousPoint) < .04f)
                    {
                        endpoints[id] = previousPoint;
                        walks.Add(previousWalk.DeepClone());
                        continue;
                    }
                }
                if (grid == null) grid = new RoaCityInteractionProbe.AccessGrid(p, 160, 160, spawn);
                var path = counter.HasValue ? grid.Path(counter.Value, 0, .02f) : grid.Path(target, .95f, 1.5f);
                var walk = await RoaCityInteractionProbe.WalkRoundTripAsync(p, id, path);
                endpoints[id] = new Vector2(walk.outward.x, walk.outward.z);
                walks.Add(new JObject { ["id"] = id, ["points"] = path.Count, ["outwardSteps"] = walk.outwardSteps, ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples, ["maxFootGap"] = walk.maximumFootGap, ["endpoint"] = new JObject { ["x"] = walk.outward.x, ["z"] = walk.outward.z } });
                File.WriteAllText(Folder + "/progress.json", report.ToString());
            }
            playerBody.enabled = true; controller.enabled = true;
            var interactions = interactionsOnly && prior["interactions"] is JArray priorInteractions
                ? new JArray(priorInteractions.OfType<JObject>().Where(i => i.Value<string>("status") == "PASS").Select(i => i.DeepClone())) : new JArray();
            report["interactions"] = interactions;
            foreach (var pair in endpoints)
            {
                if (interactions.OfType<JObject>().Any(i => i.Value<string>("id") == pair.Key)) continue;
                Call(game.Interaction, "ClosePanel", false); game.WorldOverview.Close();
                // Heavy Editor map deserialization can suspend the main thread
                // beyond a socket ack timeout. Finish that unrelated prewarm
                // before exercising the conductor's normal interaction request.
                if (pair.Key == "conductor")
                    await Wait(() => game.WorldOverview.Map3D != null && game.WorldOverview.Map3D.Ready && !game.WorldOverview.Map3D.IsLoading, "Editor world-map prewarm failed", 180);
                var approach = pair.Value;
                var travel = await Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", approach.x), ("z", approach.y)); Ok(travel, "Test endpoint transfer");
                // qaTravel selects a safe spawn cell around the requested point.
                // It does not promise sub-tile coordinates like normal walking.
                var transferred = new Vector2(travel.Value<float>("x"), travel.Value<float>("z"));
                // The native controller may additionally depenetrate this cell
                // from a live visiting actor. The following approach still has
                // to reach the exact endpoint via real CC steps and server acks.
                await Task.Delay(200);
                await Wait(() => game.InGame && !game.LoadingVisible && Vector2.Distance(new Vector2(game.Interaction.Player.transform.position.x, game.Interaction.Player.transform.position.z), transferred) <= RoaPlayerController.SafeSpawnSearchRadius + .1f, "Native endpoint placement failed: " + pair.Key);
                await Task.Delay(400);
                await Approach(game, approach);
                var actual = Actors(game);
                var actor = pair.Key == "conductor" ? actual.Single(a => a.Value<string>("service") == "fastTravel")
                    : actual.Single(a => a.Value<string>("name") == rows.Single(r => r.Value<string>("id") == pair.Key).Value<string>("name"));
                JObject available; Vector3 point;
                bool selected = game.Enemies.TryFindInteractable(game.Interaction.Player.transform.position, game.Interaction.ActorRange, out available, out point);
                Need(selected && available.Value<string>("id") == actor.Value<string>("id"), "NPC not selected from reached native endpoint: " + pair.Key + " selected=" + available?.Value<string>("name") + " position=" + game.Interaction.Player.transform.position);
                typeof(RoaInteraction).GetField("_candidate", Private).SetValue(game.Interaction, available);
                var kind = typeof(RoaInteraction).GetField("_candidateKind", Private); kind.SetValue(game.Interaction, Enum.Parse(kind.FieldType, "Actor"));
                Call(game.Interaction, "Interact");
                await Task.Delay(300);
                string service = actor.Value<string>("service") ?? "";
                if (service == "registrar") Need(game.Interaction.ServiceOpen && game.Interaction.NpcService == service, "Registrar service window did not open");
                if (service == "auction" || service == "medic" || service == "repair") Need(game.Interaction.NpcOpen && game.Interaction.NpcService == service, "Service dialogue did not open: " + service);
                if (pair.Key == "marina_velskaya")
                {
                    Need(game.Interaction.NpcOpen && game.Interaction.NpcId == actor.Value<string>("id"), "Velskaya quest dialogue did not open");
                    var focus = await Ack(game, "npcDialogueFocus", ("enemyId", actor.Value<string>("id")), ("active", true)); Ok(focus, "Velskaya authoritative dialogue");
                    Need(actor.Value<string>("kromkaNamedNpcId") == "marina_velskaya", "Quest identity changed");
                }
                else if (service == "fastTravel")
                {
                    // TravelMode is populated only by the successful server
                    // response to Interact(); do not send a duplicate list call.
                    await Wait(() => game.WorldOverview.TravelMode, "Conductor UI did not open", 30);
                }
                else if (service == "registrar") Ok(await Ack(game, "territoryFactionAction", ("action", "offer")), "Registration offer");
                else if (service == "auction") Ok(await Ack(game, "auctionAction", ("action", "state")), "Auction state");
                else if (service == "medic" || service == "repair")
                {
                    var serviceState = await Ack(game, "baseServiceAction", ("service", service), ("action", "state")); Ok(serviceState, service + " state");
                    if (service == "medic")
                    {
                        if (serviceState.Value<int?>("missingHp") > 0) Ok(await Ack(game, "baseServiceAction", ("service", service), ("action", "heal"), ("requestId", "stvor-heal")), "Paid healing");
                        if (serviceState.Value<int?>("injuryCount") > 0) Ok(await Ack(game, "baseServiceAction", ("service", service), ("action", "cure"), ("requestId", "stvor-cure")), "Paid injury treatment");
                    }
                    else Ok(await Ack(game, "baseServiceAction", ("service", service), ("action", "repairAll"), ("requestId", "stvor-repair")), "Paid repair");
                }
                interactions.Add(new JObject { ["id"] = pair.Key, ["service"] = service, ["status"] = "PASS", ["approach"] = new JObject { ["x"] = game.Interaction.Player.transform.position.x, ["z"] = game.Interaction.Player.transform.position.z } });
                File.WriteAllText(Folder + "/progress.json", report.ToString());
                string prefix = pair.Key == "marina_velskaya" ? "office" : pair.Key;
                await Capture(game, 1920, 1080, prefix + "-desktop.png", false);
                await Capture(game, 1280, 720, prefix + "-mobile.png", true);
                File.WriteAllText(Folder + "/progress.json", report.ToString());
            }
            if (!interactiveGuardRepair) await AuditWorkshops(game, report, p, spawn);
            if (infrastructureOnly)
            {
                Call(game.Interaction, "ClosePanel", false); game.WorldOverview.Close();
                await Task.Delay(300);
                await RoaStvorInfrastructureProbe.Audit(game, report);
                Need(report["npcPresentationError"] == null, report.Value<string>("npcPresentationError")); return;
            }
            await WorldPhotos(game, report);
            await HousingPhotos(game,report);
        }
        static async Task HousingPhotos(RoaGameBootstrap game,JObject report)
        {
            var evidence=report["residentialCities"] as JArray;
            if(evidence==null){evidence=new JArray();report["residentialCities"]=evidence;}
            foreach(string cityId in new[]{"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"})
            {
                if(evidence.OfType<JObject>().Any(row=>row.Value<string>("id")==cityId))continue;
                var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/"+cityId+".json"))));
                var homes=((JArray)city["objects"]).OfType<JObject>().Where(o=>(o.Value<string>("id")??"").StartsWith("home_",StringComparison.Ordinal)).ToArray();
                Need(homes.Length==4,"Expected four relocated homes in "+cityId);
                if(game.Loader.Current?.Id!=cityId){var arrival=await Ack(game,"qaTravel",("to",cityId));Ok(arrival,"Residential city entry "+cityId);}
                await Wait(()=>game.InGame&&!game.LoadingVisible&&game.Loader.Current.Id==cityId,"Residential city failed to load "+cityId,120);
                var focus=new GameObject("ResidentialEvidenceFocus");var target=game.CameraRig.Target;
                try
                {
                    float x=homes.Average(o=>o["position"].Value<float>("x")),z=homes.Average(o=>o["position"].Value<float>("z"));
                    focus.transform.position=new Vector3(x,RoaZoneReliefProjection.GroundHeightAt(x,z),z);game.CameraRig.Target=focus.transform;game.CameraRig.SnapToTarget();
                    await Capture(game,1920,1080,cityId+"-housing-desktop.png",false);
                    await Capture(game,1280,720,cityId+"-housing-mobile.png",true);
                    evidence.Add(new JObject{{"id",cityId},{"homes",4},{"desktop",true},{"mobileLandscape",true}});
                }
                finally{game.CameraRig.Target=target;UnityEngine.Object.Destroy(focus);game.CameraRig.SnapToTarget();}
                File.WriteAllText(Folder+"/progress.json",report.ToString());
            }
        }
        static async Task CaptureMunicipalFee(RoaGameBootstrap game)
        {
            var actor=Actors(game).Single(a=>a.Value<string>("stationObjectId")=="station_plot_14");
            var target=new Vector2(actor.Value<float>("x"),actor.Value<float>("z"));
            var travel=await Ack(game,"qaTravel",("to","sluiceCity"),("x",target.x),("z",target.y+1.2f));Ok(travel,"Municipal fee view");
            await Wait(()=>game.InGame&&!game.LoadingVisible,"Municipal fee viewpoint did not load");await Task.Delay(400);
            Need(game.Enemies.TryFindInteractable(game.Interaction.Player.transform.position,game.Interaction.ActorRange,out JObject selected,out Vector3 point)&&selected.Value<string>("stationObjectId")=="station_plot_14","Municipal master not selected for fee view");
            typeof(RoaInteraction).GetField("_candidate",Private).SetValue(game.Interaction,selected);
            var kind=typeof(RoaInteraction).GetField("_candidateKind",Private);kind.SetValue(game.Interaction,Enum.Parse(kind.FieldType,"Actor"));Call(game.Interaction,"Interact");
            await Wait(()=>game.Interaction.CraftingOpen&&game.Interaction.CraftingPlot?.Value<bool?>("municipal")==true,"Municipal crafting window did not open");
            await Capture(game,1920,1080,"municipal-fee-desktop.png",false);await Capture(game,1280,720,"municipal-fee-mobile.png",true);
            Call(game.Interaction,"ClosePanel",false);
        }
        static async Task AuditWorkshops(RoaGameBootstrap game, JObject report, RoaSectorSurface.Profile profile, Vector2 spawn)
        {
            Call(game.Interaction, "ClosePanel", false); game.WorldOverview.Close();
            var workshopRows = game.Loader.Current.Objects.Where(o => o.HasTag("municipal-workshop")).ToArray();
            Need(workshopRows.Length == 6, "Expected six public production buildings");
            var result = new JArray(); report["publicWorkshops"] = result;
            var controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
            var body = controller.GetComponent<CharacterController>();
            foreach (var station in workshopRows)
            {
                var actor = Actors(game).Single(a => a.Value<string>("stationObjectId") == station.Id);
                var target = new Vector2(actor.Value<float>("x"), actor.Value<float>("z"));
                controller.enabled = false; body.enabled = false;
                RoaCityInteractionProbe.WalkEvidence walk;
                try
                {
                    var grid = new RoaCityInteractionProbe.AccessGrid(profile, 160, 160, spawn, .2f);
                    var path = grid.Path(target, .95f, 1.35f);
                    walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, station.Id, path);
                }
                finally { body.enabled = true; controller.enabled = true; }
                Vector2 endpoint = new Vector2(walk.outward.x, walk.outward.z);
                var travel = await Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", endpoint.x), ("z", endpoint.y)); Ok(travel, "Workshop viewpoint");
                await Wait(() => game.InGame && !game.LoadingVisible, "Workshop entry failed");
                await Task.Delay(400); await Approach(game, endpoint);
                Need(game.Enemies.TryFindInteractable(game.Interaction.Player.transform.position, game.Interaction.ActorRange, out JObject selected, out Vector3 at)
                    && selected.Value<string>("stationObjectId") == station.Id, "Workshop master cannot be selected: " + station.Id);
                typeof(RoaInteraction).GetField("_candidate", Private).SetValue(game.Interaction, selected);
                var kind = typeof(RoaInteraction).GetField("_candidateKind", Private); kind.SetValue(game.Interaction, Enum.Parse(kind.FieldType, "Actor"));
                Call(game.Interaction, "Interact");
                await Wait(() => game.Interaction.CraftingOpen && game.Interaction.CraftingPlot != null, "Public workshop UI did not open: " + station.Id);
                var plot = game.Interaction.CraftingPlot;
                Need(plot.Value<bool?>("municipal") == true && plot.Value<int>("buildingTier") == 5 && plot["effects"].Value<int>("craftMaxTier") == 5, "Public workshop lost T5: " + station.Id);
                result.Add(new JObject { ["id"] = station.Id, ["station"] = game.Interaction.CraftingStation, ["tier"] = 5, ["outwardSteps"] = walk.outwardSteps, ["returnSteps"] = walk.returnSteps, ["maxFootGap"] = walk.maximumFootGap, ["interaction"] = "PASS" });
                await Capture(game, 1920, 1080, station.Id + "-desktop.png", false);
                await Capture(game, 1280, 720, station.Id + "-mobile.png", true);
                Call(game.Interaction, "ClosePanel", false);
                File.WriteAllText(Folder + "/progress.json", report.ToString());
            }
        }
        static async Task WorldPhotos(RoaGameBootstrap game, JObject report)
        {
            Call(game.Interaction, "ClosePanel", false); game.WorldOverview.Close();
            var visuals = new JArray(); report["visuals"] = visuals;
            foreach (var shot in new[] { ("office-world", -25f, 40f), ("warehouse-world", 38f, 45f), ("clinic-world", -20f, 28f), ("technical", -59f, -5f), ("courtyard", 40f, -31f), ("bank", 32f, 42f), ("north", 4f, 69f), ("south", 1f, -69f), ("west", -69f, 3f), ("east", 69f, 0f) })
            {
                if (photosOnly && shot.Item1 != "office-world" && shot.Item1 != "warehouse-world" && shot.Item1 != "clinic-world") continue;
                var arrival = await Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", shot.Item2), ("z", shot.Item3)); Ok(arrival, "Viewpoint");
                var point = new Vector2(arrival.Value<float>("x"), arrival.Value<float>("z"));
                await Task.Delay(200);
                try
                {
                    await Wait(() => game.InGame && !game.LoadingVisible && Vector2.Distance(new Vector2(game.Interaction.Player.transform.position.x, game.Interaction.Player.transform.position.z), point) <= RoaPlayerController.SafeSpawnSearchRadius + .1f, "World view did not finish loading: " + shot.Item1);
                }
                catch (Exception e) { throw new InvalidOperationException("World view " + shot.Item1 + " requested=" + point + " actual=" + game.Interaction.Player.transform.position + " inGame=" + game.InGame + " loading=" + game.LoadingVisible, e); }
                await Task.Delay(300);
                Need(!game.LoadingVisible, "World view still loading: " + shot.Item1);
                game.MenuOpenTutorial(false); game.MenuOpenGameMenu(false);
                var originalTarget = game.CameraRig.Target;
                try
                {
                    if (shot.Item1 == "workshop" || shot.Item1 == "technical")
                    {
                        string worker = shot.Item1 == "technical" ? "Слесарь технического двора" : "Рабочий мастерской";
                        var entry = ((IDictionary)Read(game.Enemies, "_enemies")).Values.Cast<object>()
                            .Single(e => ((JObject)e.GetType().GetField("Snapshot").GetValue(e))?.Value<string>("name") == worker);
                        game.CameraRig.Target = ((GameObject)entry.GetType().GetField("Root").GetValue(entry)).transform;
                    }
                    game.CameraRig.SnapToTarget();
                    await Capture(game, 1280, 720, shot.Item1 + ".png", false);
                }
                finally { game.CameraRig.Target = originalTarget; game.CameraRig.SnapToTarget(); }
                visuals.Add(new JObject { ["view"] = shot.Item1, ["loadingVisible"] = game.LoadingVisible });
            }
        }
        internal static async Task Capture(RoaGameBootstrap game, int width, int height, string name, bool mobile, string outputFolder = null, Action afterLayout = null)
        {
            if (game.WorldOverview.IsOpen)
            {
                await Wait(() => game.WorldOverview.Uses3D && game.WorldOverview.Map3D != null && game.WorldOverview.Map3D.Ready && game.WorldOverview.Map3D.IsOpen, "Conductor map preparation failed", 120);
                // The world map hides the gameplay camera's culling mask.
                // Use the existing map probe's real map/UI camera compositor.
                typeof(RoaConductorPlayProbe).GetMethod("CaptureMap", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { game.WorldOverview, (outputFolder ?? Folder) + "/" + name, width, height, mobile, new List<string>() });
                return;
            }
            if (game.MobileControls != null) game.MobileControls.ForceVisible = mobile;
            // Batch Editor's Game view ignores Screen.SetResolution. Render the
            // live scene and its actual overlay canvases through the same camera.
            var camera = game.CameraRig.GetComponent<Camera>();
            var oldTarget = camera.targetTexture; float aspect = camera.aspect;
            var overlays = UnityEngine.Object.FindObjectsByType<Canvas>().Where(c => c.isRootCanvas && c.renderMode == RenderMode.ScreenSpaceOverlay).ToArray();
            var rt = new RenderTexture(width, height, 24); var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            var active = RenderTexture.active;
            try
            {
                rt.Create(); camera.targetTexture = rt; camera.aspect = width / (float)height;
                foreach (var canvas in overlays) { canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = .5f; }
                foreach (var scaler in UnityEngine.Object.FindObjectsByType<UnityEngine.UI.CanvasScaler>()) RoaUiScale.Apply(scaler, mobile);
                await Task.Delay(100); Canvas.ForceUpdateCanvases();
                afterLayout?.Invoke();
                foreach (var label in overlays.SelectMany(c => c.GetComponentsInChildren<TMPro.TMP_Text>(true))) label.ForceMeshUpdate(true, true);
                camera.Render(); RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                File.WriteAllBytes((outputFolder ?? Folder) + "/" + name, image.EncodeToPNG());
            }
            finally
            {
                foreach (var canvas in overlays) if (canvas != null) { canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.worldCamera = null; }
                camera.targetTexture = oldTarget; camera.aspect = aspect; RenderTexture.active = active;
                rt.Release(); UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(image);
            }
        }
    }
}
