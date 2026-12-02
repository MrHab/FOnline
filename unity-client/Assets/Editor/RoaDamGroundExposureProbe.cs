#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Focused real-client walking and views of the saved exposed dam.</summary>
    public static class RoaDamGroundExposureProbe
    {
        private const string Output = "D:/FOnline-work-runtime/dam-ground-exposure";
        private static readonly string[] Zones = { "z_09_13", "z_10_13" };
        private static readonly string[] Keys = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD", "ROA_UNITY_FORCE_MOBILE" };
        private static string[] _environment;
        private static SceneSetup[] _setup;
        private static JObject _fixture, _report, _routes, _sceneHashes;
        private static bool _options, _running, _finished;
        private static EnterPlayModeOptions _mode;
        private static SceneAsset _start;
        private static int _code;

        public static void RunBatch()
        {
            Need(Application.isBatchMode, "Use Run for an interactive editor.");
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("sluiceCity"));
            Run();
        }

        [MenuItem("Realm of Ashes/Stvor/Check exposed dam in real client")]
        public static void Run()
        {
            Need(!_running && !EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before the dam runtime probe.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Need(!SceneManager.GetSceneAt(i).isDirty && !string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path), "Save open editor scenes before the dam runtime probe.");
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            _fixture = JObject.Parse(File.ReadAllText(Path.Combine(project, "Library/StvorPopulationProbe/server.json")));
            Need(Uri.TryCreate(_fixture.Value<string>("baseUrl"), UriKind.Absolute, out Uri uri)
                && (uri.Host == "localhost" || IPAddress.TryParse(uri.Host, out IPAddress address) && IPAddress.IsLoopback(address)),
                "Use the isolated loopback fixture for dam runtime verification.");
            Need(!string.IsNullOrEmpty(_fixture.Value<string>("login")) && !string.IsNullOrEmpty(_fixture.Value<string>("password")), "Fixture credentials are missing.");
            string routeFile = Path.Combine(project, "Library/ShandorRepair/routes.json");
            _routes = JObject.Parse(File.ReadAllText(routeFile));
            Need(Zones.All(id => _routes["routes"].OfType<JObject>().Any(row => row.Value<string>("zoneId") == id)), "Both saved Shandor walking routes are required.");
            SceneAsset bootstrap = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            Need(bootstrap != null, "The Wasteland bootstrap scene is missing.");
            Directory.CreateDirectory(Output);
            _setup = EditorSceneManager.GetSceneManagerSetup();
            _sceneHashes = new JObject();
            foreach (string path in _setup.Where(row => row.isLoaded).Select(row => row.path).Concat(Zones.Select(KromkaLocationSceneCatalog.ScenePath)).Distinct())
                _sceneHashes[path] = Hash(path);
            _environment = Keys.Select(Environment.GetEnvironmentVariable).ToArray();
            string[] values = { "1", _fixture.Value<string>("baseUrl"), _fixture.Value<string>("login"), _fixture.Value<string>("password"), "0" };
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], values[i]);
            _options = EditorSettings.enterPlayModeOptionsEnabled; _mode = EditorSettings.enterPlayModeOptions; _start = EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled = true; EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = bootstrap;
            _report = new JObject { ["status"] = "STARTING", ["routeSHA256"] = Hash(routeFile), ["zones"] = new JArray(), ["photos"] = new JArray() };
            _code = 1; _running = true; _finished = false; Save();
            EditorApplication.playModeStateChanged += Changed;
            try { EditorApplication.EnterPlaymode(); }
            catch { Restore(); _running = false; EditorApplication.playModeStateChanged -= Changed; throw; }
        }

        private static async void Changed(PlayModeStateChange state)
        {
            if (!_running) return;
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                EditorApplication.playModeStateChanged -= Changed;
                try
                {
                    Restore(); Need(_finished, "The dam probe stopped before runtime verification completed.");
                    float end = Time.realtimeSinceStartup + 30f;
                    while (_setup.Any(row => row.isLoaded && !SceneManager.GetSceneByPath(row.path).isLoaded) && Time.realtimeSinceStartup < end) await Task.Delay(50);
                    await Task.Delay(500);
                    SceneSetup[] current = EditorSceneManager.GetSceneManagerSetup();
                    Need(current.Length == _setup.Length && current.Select((row, i) => row.path == _setup[i].path && row.isLoaded == _setup[i].isLoaded && row.isActive == _setup[i].isActive).All(value => value), "Editor scene setup was not restored.");
                    foreach (SceneSetup row in _setup.Where(row => row.isLoaded)) Need(!SceneManager.GetSceneByPath(row.path).isDirty, "The editor returned with a modified scene.");
                    foreach (JProperty row in _sceneHashes.Properties()) Need(Hash(row.Name) == row.Value.Value<string>(), "A saved scene changed during dam runtime verification.");
                    _report["editorStatePreserved"] = true; if (_code == 0) _report["status"] = "PASS";
                }
                catch (Exception error) { Fail(error); }
                finally
                {
                    Save(); _running = false; _fixture = null;
                    Debug.Log(_code == 0 ? "[DAM EXPOSURE PROBE] PASS: real crest/approach walks, desktop/mobile views and editor restoration."
                        : "[DAM EXPOSURE PROBE] FAIL: " + Output + "/runtime.json");
                    if (Application.isBatchMode) EditorApplication.Exit(_code);
                }
                return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            try { await Audit(); _code = 0; _report["status"] = "PASS_RUNTIME_RESTORE_PENDING"; }
            catch (Exception error) { Fail(error); }
            finally { _finished = true; Save(); if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode(); }
        }

        private static async Task Audit()
        {
            await RoaStvorPopulationProbe.Wait(() => RoaGameBootstrap.Active?.InGame == true && !RoaGameBootstrap.Active.LoadingVisible, "Isolated fixture admission timed out.", 180);
            RoaGameBootstrap game = RoaGameBootstrap.Active;
            game.WorldOverview?.StopAllCoroutines(); game.MenuOpenTutorial(false); game.MenuOpenGameMenu(false);
            bool interaction = game.Interaction.enabled, mobile = game.MobileControls != null && game.MobileControls.ForceVisible;
            var player=game.Interaction.Player;bool input=player.InputEnabled;player.InputEnabled=false;
            try
            {
                game.Interaction.enabled = false;
                foreach (string id in Zones)
                {
                    Vector2[] route = _routes["routes"].OfType<JObject>().Single(row => row.Value<string>("zoneId") == id)["points"]
                        .OfType<JObject>().Select(row => new Vector2(row.Value<float>("x"), row.Value<float>("z"))).ToArray();
                    // Load this actual saved sector before selecting points on
                    // its real cap; no copied preview terrain enters the test.
                    await Travel(game, id, route[0]);
                    RoaUnityLocationScene location = Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(row => row.LocationId == id);
                    MeshFilter cap = location.GetComponentsInChildren<MeshFilter>().Single(row => row.name == "StvorDamCrestWalkSurface");
                    Bounds capBounds = cap.GetComponent<Renderer>().bounds;
                    Vector3[] vertices = cap.sharedMesh.vertices.Select(cap.transform.TransformPoint).ToArray();
                    var heights = new RoaMeshSurfaceHeight(vertices, cap.sharedMesh.triangles);
                    int[] crest = Enumerable.Range(0, route.Length).Where(i => heights.TryHeight(route[i].x, route[i].y, out _)).ToArray();
                    Need(crest.Length >= 2 && crest[0] > 0, "Saved route does not contain an approach and traversable crest in " + id);
                    var walks = new JArray(); var receipt = new JObject { ["zoneId"] = id, ["capMesh"] = AssetDatabase.GetAssetPath(cap.sharedMesh), ["walks"] = walks };
                    ((JArray)_report["zones"]).Add(receipt);
                    int first = crest[0], next = crest[1];
                    await Travel(game, id, route[first - 1]);
                    await Walk(game, route[first], heights, "approach-to-crest", walks);
                    Vector2 along = Vector2.MoveTowards(route[first], route[next], 4f);
                    await Walk(game, along, heights, "crest", walks);
                    // Keep seam-side samples inside the sector so this probe
                    // cannot accidentally become a boundary-travel audit.
                    int seam = crest.Length >= 3 ? crest[crest.Length - 2] : crest[crest.Length - 1];
                    await Travel(game, id, route[seam]);
                    Vector2 inward = Vector2.MoveTowards(route[seam], route[first], 3f);
                    if (Vector2.Distance(inward, route[seam]) > .5f) await Walk(game, inward, heights, "seam-side-crest", walks);
                    // qaTravel reloads the scene even within the same sector;
                    // retain value geometry, not its destroyed component.
                    receipt["safetyCollision"]=AuditSafetyCollision(game,id);
                    await Photos(game, id, capBounds, vertices);
                    Save();
                }
            }
            finally
            {
                if (game.Interaction != null) player.InputEnabled=input; game.Interaction.enabled = interaction;
                if (game.MobileControls != null) game.MobileControls.ForceVisible = mobile;
            }
        }

        private static JObject AuditSafetyCollision(RoaGameBootstrap game,string zone)
        {
            var source=game.PlayerView.GetComponentInParent<RoaPlayerController>().GetComponent<CharacterController>();
            var catalogue=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-dam-railings.json"))));
            var scene=Object.FindObjectsByType<RoaUnityLocationScene>().Single(row=>row.LocationId==zone);
            var stamp=scene.GetComponent<RoaDamSafetySource>();
            Need(stamp!=null&&stamp.Revision==2,"Saved dam safety finish missing in actual client: "+zone);
            var hydraulic=scene.transform.Find(RoaStvorHydraulicInfrastructure.RootName);
            var filters=hydraulic.GetComponentsInChildren<MeshFilter>();
            var guard=filters.Single(f=>f.name=="StvorCrestGuards");
            Need(guard.sharedMesh==stamp.PreparedGuards&&guard.GetComponent<MeshCollider>().sharedMesh==stamp.PreparedGuards,"Runtime replaced prepared guard geometry: "+zone);
            var banks=filters.Where(f=>f.name.StartsWith("StvorAbutment_",StringComparison.Ordinal)).OrderBy(f=>f.name,StringComparer.Ordinal).ToArray();
            Need(banks.Length==stamp.PreparedAbutments.Length&&banks.Select((f,i)=>f.sharedMesh==stamp.PreparedAbutments[i]).All(v=>v),"Runtime replaced prepared concrete finish: "+zone);
            var cap=scene.GetComponentsInChildren<MeshFilter>().Single(f=>f.name=="StvorDamCrestWalkSurface");float floor=cap.sharedMesh.vertices.Max(v=>v.y);
            foreach(JObject segment in catalogue["zones"][zone])
            {
                Vector2 a=new Vector2(segment.Value<float>("ax"),segment.Value<float>("az")),b=new Vector2(segment.Value<float>("bx"),segment.Value<float>("bz"));
                if(Vector2.Distance(a,b)<2)continue;Vector2 mid=(a+b)*.5f,along=(b-a).normalized;
                foreach(float side in new[]{-1f,1f})
                {
                    Vector2 inward=new Vector2(-along.y,along.x)*side,start=mid+inward*1.2f;
                    var support=Physics.RaycastAll(new Vector3(start.x,floor+3,start.y),Vector3.down,4,~0,QueryTriggerInteraction.Ignore).FirstOrDefault(h=>Mathf.Abs(h.point.y-floor)<.03f&&(h.collider.name=="StvorDamCrestWalkSurface"||h.collider.name.StartsWith("StvorAbutment_")));
                    if(support.collider==null)continue;
                    var go=new GameObject("Native dam railing collision probe");var cc=go.AddComponent<CharacterController>();
                    try
                    {
                        cc.enabled=false;cc.height=source.height;cc.radius=source.radius;cc.center=source.center;cc.skinWidth=source.skinWidth;cc.stepOffset=source.stepOffset;cc.slopeLimit=source.slopeLimit;
                        go.transform.position=new Vector3(start.x,floor+.08f,start.y);cc.enabled=true;Physics.SyncTransforms();CollisionFlags flags=CollisionFlags.None;
                        for(int step=0;step<20;step++)flags|=cc.Move(new Vector3(-inward.x*.1f,-.015f,-inward.y*.1f));
                        Vector2 end=new Vector2(go.transform.position.x,go.transform.position.z);float retained=Vector2.Dot(end-mid,inward);
                        Need((flags&CollisionFlags.Sides)!=0&&retained>.3f,"Native player capsule crossed exterior safety rail: "+zone);
                        return new JObject{["nativeCapsuleRadius"]=cc.radius,["guardHeld"]=true,["insideClearance"]=retained,["railMidpoint"]=new JArray(mid.x,mid.y),["savedGuardMesh"]=AssetDatabase.GetAssetPath(guard.sharedMesh),["savedConcreteMeshes"]=new JArray(banks.Select(f=>AssetDatabase.GetAssetPath(f.sharedMesh))),["finishRevision"]=stamp.Revision};
                    }
                    finally{Object.DestroyImmediate(go);}
                }
            }
            throw new InvalidOperationException("No safe saved railing collision sample in "+zone);
        }
        private static async Task Travel(RoaGameBootstrap game, string zone, Vector2 point)
        {
            // Admission spawns the client at the centre of its two-metre
            // navigation tile. Seed that same centre instead of starting a
            // movement audit with a sub-tile teleport discrepancy.
            var profile=RoaSectorSurface.Find(zone);
            point=new Vector2(Mathf.Round((point.x+profile.width*.5f-1)*.5f)*2-profile.width*.5f+1,
                Mathf.Round((point.y+profile.depth*.5f-1)*.5f)*2-profile.depth*.5f+1);
            var rootField=typeof(RoaLocationLoader).GetField("_currentRoot",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
            var oldRoot=rootField.GetValue(game.Loader);
            // qaTravel is an administrative fixture relocation, not a walked
            // transition. InputEnabled=false still sends idle state packets.
            // Suspend those old-position packets until the new spawn is ready;
            // otherwise they race the fixture relocation and correct it back.
            var controller=game.Interaction.Player;bool enabled=controller.enabled;
            controller.enabled=false;
            Vector2 at;
            try
            {
            await Task.Delay(200);
            JObject ack = await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", zone), ("x", point.x), ("z", point.y));
            RoaStvorPopulationProbe.Ok(ack, "Dam fixture transfer");
            at = new Vector2(ack.Value<float>("x"), ack.Value<float>("z"));
            try { await RoaStvorPopulationProbe.Wait(() => !ReferenceEquals(rootField.GetValue(game.Loader),oldRoot) && game.InGame && !game.Loader.IsLoading && !game.LoadingVisible && game.Loader.Current?.Id == zone && game.PlayerView != null && game.PlayerView.Ready
                && Vector2.Distance(new Vector2(game.Interaction.Player.transform.position.x, game.Interaction.Player.transform.position.z), at) <= RoaPlayerController.SafeSpawnSearchRadius + .1f,
                "The actual dam sector did not finish loading: " + zone, 120); }
            catch(Exception error)
            {
                throw new InvalidOperationException("Dam transfer "+zone+" acknowledged="+at+" actual="+game.Interaction.Player.transform.position+
                    " rootChanged="+!ReferenceEquals(rootField.GetValue(game.Loader),oldRoot)+" inGame="+game.InGame+" loaderBusy="+game.Loader.IsLoading+
                    " loadingVisible="+game.LoadingVisible+" current="+game.Loader.Current?.Id+" modelReady="+game.PlayerView?.Ready,error);
            }
            }
            finally{controller.enabled=enabled;}
            // Admission may choose a nearby safe cell. Reach the acknowledged
            // fixture coordinate through actual CC steps and server acks rather
            // than assuming that the admission and travel response coincide.
            if(Vector2.Distance(new Vector2(game.Interaction.Player.transform.position.x,game.Interaction.Player.transform.position.z),at)>=.1f)
                await RoaStvorPopulationProbe.Approach(game,at);
        }

        private static async Task Walk(RoaGameBootstrap game, Vector2 target, RoaMeshSurfaceHeight cap, string kind, JArray report)
        {
            Need(cap.TryHeight(target.x, target.y, out float top), "Requested crest endpoint is outside saved concrete.");
            Vector3 start = game.Interaction.Player.transform.position;
            await RoaStvorPopulationProbe.Approach(game, target);
            CharacterController body = game.PlayerView.GetComponentInParent<RoaPlayerController>().GetComponent<CharacterController>();
            Vector3 end = body.transform.position;
            Need(Vector2.Distance(new Vector2(end.x, end.z), target) < .12f, "Real controller did not reach the crest endpoint.");
            float gap = body.bounds.min.y - top;
            Need(Mathf.Abs(gap) < .2f, "The native controller is not supported by the dam cap: " + gap);
            report.Add(new JObject { ["segment"] = kind, ["from"] = new JArray(start.x, start.y, start.z),
                ["to"] = new JArray(end.x, end.y, end.z), ["capHeight"] = top, ["feetGap"] = gap, ["realControllerAndServerAcks"] = true });
            Save();
        }

        private static async Task Photos(RoaGameBootstrap game, string id, Bounds bounds, Vector3[] vertices)
        {
            var rig = game.CameraRig; Camera camera = rig.GetComponent<Camera>();
            Transform oldTarget = rig.Target; float distance = rig.Distance, minimum = rig.MinDistance, maximum = rig.MaxDistance, yaw = rig.YawDeg, pitch = rig.PitchDeg, far = camera.farClipPlane;
            bool persist = rig.ZoomPersistenceEnabled; var focus = new GameObject("Dam exposure runtime viewpoint");
            try
            {
                rig.Target = focus.transform; rig.ZoomPersistenceEnabled = false; rig.MinDistance = 8f;
                Vector3 Endpoint(bool high)
                {
                    float edge = high ? bounds.max.x : bounds.min.x;
                    Vector3[] end = vertices.Where(v => Mathf.Abs(v.x - edge) < .15f).ToArray();
                    return end.Aggregate(Vector3.zero, (sum, v) => sum + v) / end.Length;
                }
                foreach (var shot in new[] { ("whole-crest", bounds.center, Mathf.Max(35f, bounds.size.magnitude * 1.15f)),
                    ("abutment-west", Endpoint(false), 30f), ("abutment-east", Endpoint(true), 30f) })
                {
                    focus.transform.position = shot.Item2; rig.MaxDistance = Mathf.Max(maximum, shot.Item3);
                    rig.YawDeg = 30f; rig.PitchDeg = 48f; camera.farClipPlane = Mathf.Max(far, shot.Item3 * 3f);
                    rig.SetDistance(shot.Item3, false); rig.SnapToTarget(); await Task.Delay(350);
                    foreach (bool mobile in new[] { false, true })
                    {
                        string file = id + "-runtime-" + shot.Item1 + (mobile ? "-mobile.png" : "-desktop.png");
                        await RoaStvorPopulationProbe.Capture(game, mobile ? 844 : 1920, mobile ? 390 : 1080, file, mobile, Output);
                        ((JArray)_report["photos"]).Add(new JObject { ["file"] = file, ["actualLocation"] = game.Loader.Current.Id,
                            ["width"] = mobile ? 844 : 1920, ["height"] = mobile ? 390 : 1080 });
                    }
                }
            }
            finally
            {
                rig.Target = oldTarget; rig.MinDistance = minimum; rig.MaxDistance = maximum; rig.YawDeg = yaw; rig.PitchDeg = pitch;
                rig.ZoomPersistenceEnabled = persist; camera.farClipPlane = far; rig.SetDistance(distance, false); rig.SnapToTarget(); Object.Destroy(focus);
            }
        }

        private static void Restore()
        {
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], _environment[i]);
            EditorSettings.enterPlayModeOptionsEnabled = _options; EditorSettings.enterPlayModeOptions = _mode; EditorSceneManager.playModeStartScene = _start;
        }
        private static string Hash(string path)
        {
            string absolute = Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
            using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(absolute))).Replace("-", "").ToLowerInvariant();
        }
        private static void Fail(Exception error)
        {
            _code = 1; _report["status"] = "FAIL"; string message = error.GetType().Name + ": " + error.Message;
            foreach (string key in new[] { "login", "password" }) { string value = _fixture?.Value<string>(key); if (!string.IsNullOrEmpty(value)) message = message.Replace(value, "[redacted]"); }
            _report["error"] = message;
        }
        private static void Save() => File.WriteAllText(Output + "/runtime.json", _report.ToString());
        private static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
#endif

