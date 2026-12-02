#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual additive scenes in Play Mode; preserves the user's editor setup.</summary>
    [InitializeOnLoad]
    public static partial class RoaSeamlessTransitionProbe
    {
        const string Key = "Roa.SeamlessTransitionProbe";
        // An explicit target selects the current saved player catalog. The legacy
        // default fixture remains available for its original comparison runs.
        static string Target => Environment.GetEnvironmentVariable("ROA_SEAMLESS_PROBE_TARGET") ?? "z_10_13";
        static bool CurrentCatalog => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_SEAMLESS_PROBE_TARGET"));
        static string Work => Path.Combine(Environment.GetEnvironmentVariable("ROA_SEAMLESS_PROBE_WORK") ?? "D:/FOnline-work-runtime/seamless-transitions", ConfiguredCamera ? "configured-camera" : "");
        static IEnumerator routine;
        static JObject report;
        static bool PassiveGroundAttribution => Environment.GetEnvironmentVariable("ROA_SEAMLESS_PASSIVE_GROUND_ATTRIBUTION") == "1";
        static readonly List<GroundObservation> GroundObservations = new List<GroundObservation>(2);
        static readonly FieldInfo ActiveGround = typeof(RoaSectorSurface).GetField("_active", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly FieldInfo FloorRegistry = typeof(RoaAuthoredWalkFloor).GetField("ActiveFloors", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly FieldInfo FloorSurface = typeof(RoaAuthoredWalkFloor).GetField("surface", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo FloorVertices = FloorSurface?.FieldType.GetField("vertices", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo FloorReader = FloorSurface?.FieldType.GetField("packedReader", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo FloorFallback = FloorSurface?.FieldType.GetField("fallback", BindingFlags.Instance | BindingFlags.NonPublic);
        struct GroundCounters
        {
            public int SurfaceIndexBuilds, SurfaceCacheBuilds, FloorCount, Snapshots, VertexSnapshots, PackedReaders, Fallbacks;
            public long SurfaceOwnedNativeBytes;
        }
        sealed class GroundObservation
        {
            public string Location;
            public float X, Z;
            public long QueryStart, QueryEnd;
            public bool Completed;
            public RoaSectorSurface Ground;
            public GroundCounters Before, After;
        }
        static GroundCounters ReadGroundCounters(RoaSectorSurface ground)
        {
            var counts = new GroundCounters { SurfaceIndexBuilds = ground.SurfaceIndexBuildCount,
                SurfaceCacheBuilds = ground.SurfaceCacheBuildCount, SurfaceOwnedNativeBytes = ground.SurfaceOwnedNativeBytes };
            foreach (RoaAuthoredWalkFloor floor in (IEnumerable)FloorRegistry.GetValue(null))
            {
                if (floor == null || !floor.isActiveAndEnabled) continue;
                counts.FloorCount++;
                object snapshot = FloorSurface.GetValue(floor);
                if (snapshot == null) continue;
                counts.Snapshots++;
                if (FloorVertices.GetValue(snapshot) != null) counts.VertexSnapshots++;
                if (FloorReader.GetValue(snapshot) is RoaWorldMapPackedHeightIndex reader && !reader.IsDisposed) counts.PackedReaders++;
                if (FloorFallback.GetValue(snapshot) != null) counts.Fallbacks++;
            }
            return counts;
        }
        static object BeforeGround(RoaLocationLoader loader, float x, float z)
        {
            Need(GroundObservations.Count < 2, "Unexpected extra default-ground observation");
            var ground = loader.CurrentGroundRenderer.GetComponent<RoaSectorSurface>();
            Need(ground != null && ReferenceEquals(ActiveGround.GetValue(null), ground)
                && ground.Sector?.locationId == loader.Current.Id, "Active height provider is not the adopted loader ground");
            var observation = new GroundObservation { Location = loader.Current.Id, X = x, Z = z,
                Ground = ground, Before = ReadGroundCounters(ground) };
            GroundObservations.Add(observation);
            return observation;
        }
        static void AfterGround(RoaLocationLoader loader, object state, long start, long end)
        {
            var observation = (GroundObservation)state;
            Need(observation.Ground != null && ReferenceEquals(ActiveGround.GetValue(null), observation.Ground)
                && ReferenceEquals(loader.CurrentGroundRenderer.GetComponent<RoaSectorSurface>(), observation.Ground)
                && loader.Current.Id == observation.Location, "Ground provider changed within original query");
            observation.QueryStart = start; observation.QueryEnd = end;
            observation.After = ReadGroundCounters(observation.Ground);
            observation.Completed = true; observation.Ground = null;
        }
        static JArray GroundObservationReport()
        {
            var rows = new JArray();
            foreach (var observation in GroundObservations)
                rows.Add(new JObject { ["location"] = observation.Location, ["x"] = observation.X, ["z"] = observation.Z,
                    ["completed"] = observation.Completed,
                    ["originalCoordsToUnityElapsedMs"] = observation.Completed
                        ? (JToken)((observation.QueryEnd - observation.QueryStart) * 1000d / System.Diagnostics.Stopwatch.Frequency) : JValue.CreateNull(),
                    ["before"] = JObject.FromObject(observation.Before),
                    ["after"] = observation.Completed ? JObject.FromObject(observation.After) : JValue.CreateNull(),
                    ["scope"] = "Unmodified original RoaCoords.ToUnity call. Passive counter reads and exact active-ground identity checks are outside elapsed interval. No split, replacement, warmup, extra height query or invalidation. Index-count change proves construction occurred during the call, not that all elapsed time belongs to it. Editor wall time, not WebGL FPS."
                });
            return rows;
        }
        static RoaSeamlessTransitionProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            AssemblyReloadEvents.beforeAssemblyReload += StopOwnedProbeForExit;
            EditorApplication.quitting += StopOwnedProbeForExit;
            AssemblyReloadEvents.beforeAssemblyReload += GroundObservations.Clear;
            EditorApplication.quitting += GroundObservations.Clear;
            EditorApplication.playModeStateChanged += state =>
            {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.ExitingPlayMode) { StopOwnedProbeForExit(); GroundObservations.Clear(); }
                if (state == PlayModeStateChange.EnteredPlayMode) { routine = Audit(); EditorApplication.update += Tick; }
                if (state != PlayModeStateChange.EnteredEditMode) return;
                SessionState.SetBool(Key, false);
                SessionState.SetBool(ConfiguredKey, false);
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key + ".start", ""));
                var setup = JArray.Parse(SessionState.GetString(Key + ".setup", "[]")).OfType<JObject>()
                    .Select(row => new SceneSetup { path = row.Value<string>("path"), isLoaded = row.Value<bool>("loaded"), isActive = row.Value<bool>("active") }).ToArray();
                if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup);
                if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
            };
        }
        [MenuItem("Realm of Ashes/Checks/Seamless transitions (Play Mode)")]
        public static void Run() => RunScenario(false);
        static void RunScenario(bool configured)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor is already playing");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty || string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                    throw new InvalidOperationException("Save open scenes before this Play probe; no unsaved edits will be discarded");
            if (configured) Need(CurrentCatalog && Environment.GetEnvironmentVariable("ROA_SEAMLESS_ROOF_ATTRIBUTION") == "1",
                "Configured scenario requires an explicit current target and roof attribution");
            SessionState.SetBool(ConfiguredKey, configured);
            var setup = new JArray(EditorSceneManager.GetSceneManagerSetup().Select(s => new JObject { ["path"] = s.path, ["loaded"] = s.isLoaded, ["active"] = s.isActive }));
            SessionState.SetString(Key + ".setup", setup.ToString(Formatting.None));
            SessionState.SetString(Key + ".start", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            Directory.CreateDirectory(Work);
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch entry point only");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Batch scene is dirty");
            EditorSceneManager.OpenScene("Assets/Scenes/Wasteland.unity", OpenSceneMode.Single);
            Run();
        }
        static void Tick() { try { if (!routine.MoveNext()) Finish(null); } catch (Exception e) { Finish(e); } }
        static void Finish(Exception error)
        {
            EditorApplication.update -= Tick; routine = null;
            CleanupConfiguredCamera();
            RoaTransitionPhaseTrace.Stop();
            if (report == null) report = new JObject();
            if (PassiveGroundAttribution) report["passiveGroundAttribution"] = GroundObservationReport();
            GroundObservations.Clear();
            report["productPhaseTrace"] = RoaTransitionPhaseTrace.Snapshot();
            report["status"] = error == null ? "PASS" : "FAIL"; report["error"] = error?.ToString();
            File.WriteAllText(Work + "/report.json", report.ToString(Formatting.Indented));
            if (error != null) Debug.LogException(error); else Debug.Log("[SEAMLESS TRANSITIONS] PASS " + Work);
            SessionState.SetInt(Key + ".exit", error == null ? 0 : 1); EditorApplication.isPlaying = false;
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static object Read(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        static void Write(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        static void Stage(RoaGameBootstrap bootstrap, string name)
        {
            var field = typeof(RoaGameBootstrap).GetField("_stage", BindingFlags.Instance | BindingFlags.NonPublic);
            field.SetValue(bootstrap, Enum.Parse(field.FieldType, name));
        }
        static IEnumerator Audit()
        {
            report = new JObject { ["scope"] = "Native additive Play scenes, hidden preload, ground isolation, server snapshot adoption and loading canvas; excludes network latency and initial catalog decode", ["cases"] = new JArray() };
            report["scenario"] = ConfiguredCamera ? "configured-camera-real-late-update" : "baseline-inactive-camera";
            string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string destination = Target;
            Need(!string.IsNullOrWhiteSpace(destination) && destination != "sluiceCity" && destination.IndexOfAny(new[] { '/', '\\', '.' }) < 0, "Invalid destination ID");
            report["target"] = destination;
            report["profileSource"] = CurrentCatalog ? "current Resources/RealmOfAshes/RuntimeSectors; no external dictionary injection" : "legacy external profiles fixture";
            report["limitations"] = new JArray("Synthetic travel acknowledgement and player facade; no server or network roundtrip", "Rendered scene captures at desktop/mobile landscape dimensions, not a physical mobile device or complete gameplay HUD", "Low-memory handler is invoked directly; this is not an operating-system memory-pressure test");
            if (CurrentCatalog)
            {
                Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")), "Current-catalog probe must not use a preview surface override");
                RoaSectorSurface.ReloadAuthoredCatalog();
            }
            else
            {
                var input = JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/location-performance/profiles.json"));
                var profiles = ((JArray)input["profiles"]).OfType<JObject>().Select(p => RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p => p.locationId);
                typeof(RoaSectorSurface).GetField("_profiles", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, profiles);
            }
            var definitions = new Dictionary<string, LocationDefinition>();
            var inputs = new JArray(); report["inputs"] = inputs;
            foreach (string id in new[] { "sluiceCity", destination })
            {
                string definitionPath = Path.Combine(repo, id.StartsWith("z_") ? "data/zones/authored/" + id + ".json" : "data/locations/" + id + ".json");
                definitions[id] = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definitionPath));
                Need(definitions[id]?.Id == id, "Authored definition identity mismatch: " + id);
                var inputRow = new JObject { ["id"] = id, ["definitionSHA256"] = FileHash(definitionPath) };
                if (CurrentCatalog)
                {
                    string resource = Path.Combine(Application.dataPath, "Resources", RoaRuntimeSectorCatalog.ResourceFolder, id + ".json");
                    inputRow["profilePath"] = resource; inputRow["profileSHA256"] = FileHash(resource);
                    // Do not eagerly decode the destination: preparation must exercise
                    // its normal first access through the per-sector Play catalog.
                    Need(typeof(RoaSectorSurface).GetField("_profiles", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null, "Probe unexpectedly substituted the editor profile dictionary");
                }
                inputs.Add(inputRow);
            }
            var host = new GameObject("SeamlessTransitionProbe"); var loader = host.AddComponent<RoaLocationLoader>();
            Write(loader, "_locations", definitions);
            bool loaded = false; string failure = null;
            loader.StartCoroutine(loader.LoadLocation("sluiceCity", (ok, summary) => { loaded = true; if (!ok) failure = summary; }));
            float deadline = Time.realtimeSinceStartup + 120;
            while (!loaded) { Need(Time.realtimeSinceStartup < deadline, "Initial scene timeout"); yield return null; }
            Need(failure == null, failure);
            var bootstrapHost = new GameObject("InactiveBootstrapFacade"); bootstrapHost.SetActive(false);
            var bootstrap = bootstrapHost.AddComponent<RoaGameBootstrap>(); bootstrap.Loader = loader;
            var player = new GameObject("SeamlessProbePlayer");
            player.AddComponent<CharacterController>().height = RoaGameBootstrap.PlayerHeight;
            var controller = player.AddComponent<RoaPlayerController>(); controller.enabled = false;
            Write(bootstrap, "_player", player); Write(bootstrap, "_controller", controller);
            var cameraHost = new GameObject("SeamlessProbeCamera"); cameraHost.SetActive(false);
            if (ConfiguredCamera) PreserveConfiguredPrefs();
            cameraHost.AddComponent<Camera>(); var rig = cameraHost.AddComponent<RoaCameraRig>();
            rig.ZoomPersistenceEnabled = false; rig.YawDeg = 37; rig.Distance = 14; bootstrap.CameraRig = rig;
            bootstrap.Fog = host.AddComponent<RoaFogOfWar>(); bootstrap.Fog.Loader = loader;
            bootstrap.RoofCutaway = host.AddComponent<RoaRoofCutaway>();
            if (ConfiguredCamera) ConfigureGameplayView(bootstrap, cameraHost, controller);
            var canvas = host.AddComponent<RoaLoadingCanvas>(); canvas.Bootstrap = bootstrap;
            Stage(bootstrap, "Joining"); Need(bootstrap.LoadingVisible, "Initial login lost its loading screen");
            yield return null;
            Need(Read(canvas, "_root") is GameObject login && login.activeSelf, "Initial loading canvas is missing");
            Write(bootstrap, "_loadingStartup", false); Stage(bootstrap, "InWorld");
            if (ConfiguredCamera)
            {
                int setupFrame = Time.frameCount; float setupDeadline = Time.realtimeSinceStartup + 30;
                while (Time.frameCount <= setupFrame) { Need(Time.realtimeSinceStartup < setupDeadline, "Configured camera setup frame timeout"); yield return null; }
                report["configuredInitialState"] = ConfiguredState(bootstrap, controller);
            }
            GroundObservations.Clear();
            RoaTransitionPhaseTrace.Begin(bootstrap, loader);
            if (PassiveGroundAttribution)
            {
                Need(CurrentCatalog && ActiveGround != null && FloorRegistry != null && FloorSurface != null
                    && FloorVertices != null && FloorReader != null && FloorFallback != null, "Passive ground observation contracts unavailable");
                RoaTransitionPhaseTrace.ObserveDefaultGround(bootstrap,
                    (x, z) => BeforeGround(loader, x, z), (state, start, end) => AfterGround(loader, state, start, end));
            }
            foreach (string target in new[] { destination, "sluiceCity" })
            {
                string origin = loader.Current.Id; var source = loader.CurrentGroundRenderer;
                var collider = source.GetComponent<MeshCollider>();
                Need(collider.Raycast(new Ray(new Vector3(0, 1000, 0), Vector3.down), out var before, 2000), "Source ground ray failed");
                float height = RoaZoneReliefProjection.GroundHeightAt(0, 0);
                bool prepared = false, ended = false; int frames = 0;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var frameIntervals = new List<double>(); double previousFrameMs = 0; int previousFrame = Time.frameCount;
                loader.StartCoroutine(loader.PrepareTransition(target, ok => { prepared = ok; ended = true; }));
                deadline = Time.realtimeSinceStartup + 120;
                while (!ended)
                {
                    Need(Time.realtimeSinceStartup < deadline, "Neighbour preparation timeout");
                    Need(loader.Current.Id == origin && loader.CurrentGroundRenderer == source && source.gameObject.activeInHierarchy, "Preload replaced current location");
                    Need(Mathf.Abs(RoaZoneReliefProjection.GroundHeightAt(0, 0) - height) < .001f, "Preload changed the current height provider");
                    Need(Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Length == 1, "Preload exposed neighbour objects/colliders");
                    if (Time.frameCount != previousFrame)
                    {
                        double nowMs = timer.Elapsed.TotalMilliseconds; frameIntervals.Add(nowMs - previousFrameMs);
                        previousFrameMs = nowMs; previousFrame = Time.frameCount;
                    }
                    frames++; yield return null;
                }
                double prepareMs = timer.Elapsed.TotalMilliseconds;
                Need(prepared && loader.HasPreparedLocation(target), "Native destination was not prepared: " + target);
                if (CurrentCatalog)
                {
                    Need(RoaSectorSurface.Find(target)?.locationId == target, "Current sector profile is missing: " + target);
                    Need(typeof(RoaSectorSurface).GetField("_profiles", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null, "Warmup substituted the editor profile dictionary");
                }
                var state = Read(loader, "_preparedTransition");
                var roots = (GameObject[])state.GetType().GetField("Roots").GetValue(state);
                Need(roots.Length > 0 && roots.All(root => root != null && !root.activeInHierarchy), "Standby scene roots are missing or visible");
                var preparedScene = (Scene)state.GetType().GetField("Scene").GetValue(state);
                var sourceScene = source.gameObject.scene;
                string scenePath = preparedScene.path;
                string sceneHash = CurrentCatalog ? FileHash(Path.Combine(Application.dataPath, "..", scenePath)) : null;
                var preparedSampler = state.GetType().GetField("Sampler").GetValue(state);
                // A current authority snapshot arrives only with the travel ack.
                var map = new JArray();
                for (int z = 0; z < definitions[target].TileDepth; z++) { var row = new JArray(); for (int x = 0; x < definitions[target].TileWidth; x++) row.Add(0); map.Add(row); }
                map[0][0] = 5;
                bootstrap.BeginSeamlessCrossing(); Write(bootstrap, "_seamless", true); Stage(bootstrap, "LoadingLocation");
                Need(!bootstrap.LoadingVisible && !bootstrap.ShowsFrontendBackdrop && bootstrap.SeamlessVeilAlpha == 0, "Prepared switch still has a loading screen/backdrop");
                typeof(RoaLoadingCanvas).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(canvas, null);
                Need(!(Read(canvas, "_root") as GameObject).activeSelf, "Loading canvas retained its blocking veil");
                timer.Restart();
                var ack = new JoinAck { Ok = true, LocationId = target, RoomId = "probe:" + target, X = 0, Z = 0, WorldState = new JObject { ["map"] = map } };
                var load = (IEnumerator)typeof(RoaGameBootstrap).GetMethod("EnterWorld", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(bootstrap, new object[] { ack });
                double moveNextStartMs = timer.Elapsed.TotalMilliseconds;
                bool yieldedIntermediateFrame = load.MoveNext();
                double moveNextEndMs = timer.Elapsed.TotalMilliseconds;
                Need(!yieldedIntermediateFrame, "Prepared adoption yielded an intermediate world frame");
                Need(loader.LastLoadUsedPreparedScene && loader.Current.Id == target, "Wrong adopted location");
                Need(rig.Target == player.transform && rig.YawDeg == 37 && rig.Distance == 14, "Transition reset the camera or omitted player placement");
                Need(ReferenceEquals(loader.SurfaceOverlay, preparedSampler), "Prepared surface index was rebuilt at the boundary");
                Need(loader.CurrentTerrain.AuthoritativeMapWidth == definitions[target].TileWidth && !loader.ApplyWorldMap(map), "Prepared scene missed the latest authority map");
                Physics.SyncTransforms();
                var ground = loader.CurrentGroundRenderer.GetComponent<MeshCollider>();
                Need(ground.Raycast(new Ray(new Vector3(0, 1000, 0), Vector3.down), out var hit, 2000), "Adopted collider is inactive");
                Need(Mathf.Abs(loader.SurfaceOverlay.HeightAt(0, 0) - hit.point.y) < .12f, "Adopted sampler disagrees with physics");
                Need(Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Length == 1, "Old scene still active after adoption");
                Stage(bootstrap, "InWorld");
                double verificationEndMs = timer.Elapsed.TotalMilliseconds;
                ((JArray)report["cases"]).Add(new JObject { ["from"] = origin, ["to"] = target, ["prepareMs"] = prepareMs, ["backgroundFrames"] = frames, ["observedPlayFrameIntervalsMs"] = JArray.FromObject(frameIntervals), ["maxObservedPlayFrameIntervalMs"] = frameIntervals.Count > 0 ? frameIntervals.Max() : 0, ["adoptMs"] = timer.Elapsed.TotalMilliseconds, ["loadMs"] = loader.LastLoadMilliseconds, ["sceneMs"] = loader.LastSceneMilliseconds, ["objectsMs"] = loader.LastObjectsMilliseconds, ["surfaceMs"] = loader.LastSurfaceMilliseconds, ["intermediateFrames"] = 0, ["savedScene"] = scenePath, ["savedSceneSHA256"] = sceneHash, ["standbyRootCount"] = roots.Length, ["hiddenPreload"] = true, ["heightProviderIsolated"] = true, ["preparedSamplerReused"] = true, ["latestAuthorityMapApplied"] = true });
                ((JObject)((JArray)report["cases"]).Last)["adoptionTiming"] = new JObject
                {
                    ["clock"] = "Elapsed wall milliseconds from the existing adoption Stopwatch.Restart; not CPU, GPU or rendered-frame time",
                    ["ackAndIteratorSetupMs"] = moveNextStartMs,
                    ["enterWorldMoveNextMs"] = moveNextEndMs - moveNextStartMs,
                    ["postMoveNextAssertionsPhysicsAndStageMs"] = verificationEndMs - moveNextEndMs,
                    ["legacyAdoptMsScope"] = "adoptMs retains its original total: ack/iterator setup, MoveNext, all verification, Stage and report-field setup up to the original stopwatch read; excludes capture and file IO"
                };
                if (PassiveGroundAttribution) report["passiveGroundAttribution"] = GroundObservationReport();
                report["productPhaseTrace"] = RoaTransitionPhaseTrace.Snapshot();
                File.WriteAllText(Work + "/progress.json", report.ToString(Formatting.Indented));
                if (ConfiguredCamera)
                {
                    var configuredUpdate = WaitForConfiguredUpdate(bootstrap, controller, target);
                    while (configuredUpdate.MoveNext()) yield return configuredUpdate.Current;
                    CaptureConfiguredView(target);
                    report["productPhaseTrace"] = RoaTransitionPhaseTrace.Snapshot();
                    File.WriteAllText(Work + "/progress.json", report.ToString(Formatting.Indented));
                }
                else Capture(loader, hit.point, target);
                deadline = Time.realtimeSinceStartup + 120;
                while (sourceScene.IsValid() && sourceScene.isLoaded) { Need(Time.realtimeSinceStartup < deadline, "Adoption retained old scene in memory"); yield return null; }
                yield return null;
            }
            if (ConfiguredCamera)
            {
                var roofReport = (JObject)RoaTransitionPhaseTrace.Snapshot()["roofAttribution"];
                Need(roofReport.Value<int>("builds") == 2 && roofReport.Value<int>("droppedBuilds") == 0
                    && ((JArray)report["configuredTransitions"]).Count == 2, "Configured transition coverage incomplete");
                report["configuredCameraResult"] = "PASS: two natural focused first LateUpdates; origin need not have a roof obstruction. Interior hiding is a separate untested case.";
            }
            bool cancelledEnded = false;
            loader.StartCoroutine(loader.PrepareTransition(destination, ok => { Need(!ok, "Cancelled warmup still reported ready"); cancelledEnded = true; }));
            loader.CancelPreparedTransition(); deadline = Time.realtimeSinceStartup + 120;
            while (!cancelledEnded) { Need(Time.realtimeSinceStartup < deadline, "Cancelled warmup never terminated"); yield return null; }
            Need(loader.Current.Id == "sluiceCity" && loader.PreparedLocationId == null, "Cancel replaced the source room or retained standby");
            report["cancelDuringPreparation"] = "PASS";
            loader.StartCoroutine(loader.PrepareTransition(destination, null));
            host.SetActive(false); yield return null; host.SetActive(true);
            deadline = Time.realtimeSinceStartup + 120;
            while (Read(loader, "_transitionWarmup") != null) { Need(Time.realtimeSinceStartup < deadline, "Re-enable stranded a cancelled coroutine"); yield return null; }
            Need(loader.Current.Id == "sluiceCity" && loader.PreparedLocationId == null, "Disabled loader retained a standby scene");
            report["disableAndReenable"] = "PASS";
            bool memoryReady = false;
            loader.StartCoroutine(loader.PrepareTransition(destination, ok => memoryReady = ok));
            deadline = Time.realtimeSinceStartup + 120;
            while (!memoryReady) { Need(Time.realtimeSinceStartup < deadline, "Memory-pressure fixture did not prepare"); yield return null; }
            typeof(RoaLocationLoader).GetMethod("SuspendTransitionWarmup", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(loader, null);
            Need(loader.PreparedLocationId == null && !loader.HasPreparedLocation(destination), "Low memory retained the standby scene");
            bool suspendedReady = true;
            var suspended = loader.PrepareTransition(destination, ok => suspendedReady = ok);
            Need(!suspended.MoveNext() && !suspendedReady, "Low-memory suspension immediately restarted speculation");
            report["lowMemoryReleaseAndSuspension"] = "PASS";
            Write(loader, "_prefetchSuspendedUntil", 0f);
            yield return null;
            loader.StartCoroutine(loader.PrepareTransition(destination, null));
            loader.ClearLocation(); deadline = Time.realtimeSinceStartup + 120;
            while (Read(loader, "_transitionWarmup") != null) { Need(Time.realtimeSinceStartup < deadline, "Logout stranded warmup"); yield return null; }
            yield return null;
            Need(loader.Current == null && loader.PreparedLocationId == null, "Logout retained a destination");
            Write(bootstrap, "_seamless", false); Stage(bootstrap, "Joining");
            Need(bootstrap.LoadingVisible, "Login after travel has no loading UI");
            report["cancellationAndLogout"] = "PASS";
            Object.Destroy(bootstrapHost); Object.Destroy(host); Object.Destroy(player); Object.Destroy(cameraHost);
        }
        static string FileHash(string path)
        {
            using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static void Capture(RoaLocationLoader loader, Vector3 focus, string id)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Need(pipeline != null && Mathf.Abs(pipeline.renderScale - 1f) < .001f, "Scene capture must use 100% render scale");
            // Water-heavy zones need a shore in view to reveal overlapping scenes,
            // misplaced props or a black transition frame in the visual evidence.
            var profile = RoaSectorSurface.Find(id);
            if (profile?.gates != null && profile.gates.Length > 0 && RoaSectorSurface.ContainsWater(focus.x, focus.z))
            {
                var gate = profile.gates.FirstOrDefault(g => g.entry != null);
                if (gate != null) focus = new Vector3(gate.entry.x, loader.SurfaceOverlay.HeightAt(gate.entry.x, gate.entry.z), gate.entry.z);
            }
            var host = new GameObject("SeamlessEvidenceCamera"); var camera = host.AddComponent<Camera>();
            camera.orthographic = true; camera.orthographicSize = 22; camera.farClipPlane = 2000;
            camera.transform.rotation = Quaternion.Euler(55, 0, 0); camera.transform.position = focus - camera.transform.forward * 150;
            var lighting = host.AddComponent<RoaWorldLighting>(); lighting.FollowServerWorldHour = false; lighting.FixedWorldHour = RoaWorldLighting.WebFixedWorldHour;
            lighting.SetLocation(loader.Current, loader.CurrentGroundRenderer); lighting.SetLocalWorldActive(true);
            var materials = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).SelectMany(r => r.sharedMaterials).Where(m => m != null && m.shader != null && m.shader.name == RoaGroundTextures.ShaderName).Distinct().ToArray();
            foreach (bool mobile in new[] { false, true })
            {
                int w = mobile ? 1280 : 1920, h = mobile ? 720 : 1080;
                var rt = new RenderTexture(w, h, 24); var texture = new Texture2D(w, h, TextureFormat.RGB24, false);
                var previous = RenderTexture.active; var keywords = materials.ToDictionary(m => m, m => m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));
                try
                {
                    foreach (var material in materials) if (mobile) material.EnableKeyword(RoaGroundTextures.LiteKeyword); else material.DisableKeyword(RoaGroundTextures.LiteKeyword);
                    camera.aspect = w / (float)h; camera.targetTexture = rt; rt.Create(); camera.Render(); camera.Render();
                    RenderTexture.active = rt; texture.ReadPixels(new Rect(0, 0, w, h), 0, 0); texture.Apply();
                    string path = Work + "/" + id + (mobile ? "-mobile.png" : "-desktop.png");
                    File.WriteAllBytes(path, texture.EncodeToPNG());
                    if (report["captures"] == null) report["captures"] = new JArray();
                    ((JArray)report["captures"]).Add(new JObject { ["location"] = id, ["path"] = path, ["width"] = w, ["height"] = h, ["renderScale"] = pipeline.renderScale, ["groundLiteKeyword"] = mobile, ["focus"] = JArray.FromObject(new[] { focus.x, focus.y, focus.z }), ["scope"] = "native scene render; no gameplay HUD or physical mobile device" });
                }
                finally
                {
                    foreach (var pair in keywords) if (pair.Value) pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword); else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);
                    camera.targetTexture = null; RenderTexture.active = previous; rt.Release(); Object.Destroy(rt); Object.Destroy(texture);
                }
            }
            Object.Destroy(host);
        }
    }
}
#endif
