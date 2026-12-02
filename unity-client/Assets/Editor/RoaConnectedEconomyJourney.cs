#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using HeightCache = RealmOfAshes.World.RoaWorldMapHeightCache;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    // Opt-in integration runner. Every gameplay value comes from the actual
    // HTTP/Socket.IO server; reflection only reads widgets and runtime state.
    [InitializeOnLoad]
    public static class RoaConnectedEconomyJourney
    {
        const string Key = "Roa.ConnectedEconomyJourney";
        internal static string Project => Directory.GetParent(Application.dataPath).FullName;
        internal static string Request => Path.Combine(Project, "Library", "roa-connected-economy-request.json");
        static readonly string[] Variables = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD", "ROA_UNITY_FORCE_MOBILE" };
        [MenuItem("Realm of Ashes/Checks/Trade instance quantities")]
        public static void CheckTradeInstanceQuantities()
        {
            string bag = "ui_rifle_bag_one", worn = "ui_rifle_worn_one", stored = "ui_rifle_store_one";
            var self = new JObject {
                ["inventory"] = new JArray(new JObject { ["id"] = "rifle", ["qty"] = 2 }, new JObject { ["id"] = "food", ["qty"] = 3 }),
                ["equipmentRuntime"] = new JObject { ["weapon"] = worn },
                ["weaponInventoryRuntime"] = new JArray(new JObject { ["id"] = bag, ["baseId"] = "rifle", ["qty"] = 2 },
                    new JObject { ["id"] = worn, ["baseId"] = "rifle", ["qty"] = 1 }),
                ["itemRuntime"] = new JObject { [stored] = new JObject { ["baseId"] = "rifle" } }
            };
            Action<string, int> require = (id, count) => {
                if (RoaInteraction.InventoryRuntimeQuantityFromSelf(self, id) != count)
                    throw new InvalidOperationException("Incorrect trade ownership for " + id);
            };
            require(bag, 1); require(worn, 0); require(stored, 0); require("ui_rifle_unknown_one", 0); require("food", 3);
            ((JArray)self["weaponInventoryRuntime"]).Add(((JArray)self["weaponInventoryRuntime"])[0].DeepClone()); require(bag, 1);
            self["equipmentRuntime"]["weapon"] = new JObject { ["itemRuntimeId"] = bag }; require(bag, 0);
            self["equipmentRuntime"]["weapon"] = new JObject { ["id"] = bag }; require(bag, 0);
            self["weaponInventoryRuntime"] = new JArray(); require(bag, 0);
            JObject prefs = SnapshotPrefs();
            JObject roundTrip = JObject.Parse(prefs.ToString());
            if (!PreferencesMatch(roundTrip)) throw new InvalidOperationException("Preference serialization did not preserve typed values.");
            Debug.Log("[CONNECTED ECONOMY] Preference JSON roundtrip: " + PreferenceDiagnostics(roundTrip, prefs).ToString(Newtonsoft.Json.Formatting.None));
            Debug.Log("[CONNECTED ECONOMY] Trade instance ownership PASS: bag-only runtime1, equipment/storage/unknown0, duplicate1, ordinary stack preserved.");
        }
        static RoaConnectedEconomyJourney()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += Changed;
            EditorApplication.update += Watchdog;
        }
        [MenuItem("Realm of Ashes/Checks/Connected economy journey")]
        public static void Run()
        {
            JObject request = JObject.Parse(File.ReadAllText(Request));
            string output = ValidOutput(request);
            bool ownsSession = false;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || SessionState.GetBool(Key, false))
                    throw new InvalidOperationException("Editor already has an active Play Mode session.");
                if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                    throw new InvalidOperationException("Editor is compiling or importing.");
                bool useStartScene = request["useWastelandStartScene"]?.Type == JTokenType.Boolean && request["useWastelandStartScene"].Value<bool>();
                SceneAsset isolatedStartScene = useStartScene ? AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity") : null;
                if (useStartScene && isolatedStartScene == null) throw new InvalidOperationException("Known Wasteland scene asset is missing.");
                if (!useStartScene && SceneManager.GetActiveScene().path != "Assets/Scenes/Wasteland.unity")
                    throw new InvalidOperationException("The working Wasteland scene must already be open.");
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    if (SceneManager.GetSceneAt(i).isDirty || !useStartScene && string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                        throw new InvalidOperationException("Unsaved Unity scenes prevent this isolated runner; no scenes were changed.");
                foreach (string other in new[] { "RoaWorldMapOpeningProbe", "Roa.AuctionMarketProbe", "roa.mechanics.visual-probe" })
                    if (SessionState.GetBool(other, false)) throw new InvalidOperationException("Another editor probe is active: " + other);
                if (File.Exists(Path.Combine(Project, "Library", "RoaStartPlayMode.request")))
                    throw new InvalidOperationException("Another Play Mode request is queued.");
                Uri url;
                if (!Uri.TryCreate(request["baseUrl"]?.ToString(), UriKind.Absolute, out url)
                    || url.Scheme != "http" || !url.IsLoopback || url.Port == 3000 || url.Port <= 0)
                    throw new InvalidOperationException("The runner accepts only an isolated loopback HTTP port other than 3000.");
                if (string.IsNullOrEmpty(request["login"]?.ToString()) || string.IsNullOrEmpty(request["password"]?.ToString()))
                    throw new InvalidOperationException("The disposable account credentials are missing.");
                bool onboardingFixture = request["stage"]?.ToString() == "onboardingFirstStep";
                string fixtureDeviceId = onboardingFixture ? request["fixtureDeviceId"]?.ToString() : null;
                if (onboardingFixture && (string.IsNullOrWhiteSpace(fixtureDeviceId)
                    || !fixtureDeviceId.StartsWith("combat_device_unityjourney_", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Fresh onboarding requires the disposable fixture's owned device identifier.");
                var environment = new JObject();
                foreach (string name in Variables) environment[name] = Environment.GetEnvironmentVariable(name);
                SessionState.SetString(Key + ".environment", environment.ToString());
                SessionState.SetString(Key + ".output", output);
                SessionState.SetString(Key + ".runId", request["runId"]?.ToString() ?? "");
                SessionState.SetString(Key + ".startScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                SessionState.SetString(Key + ".prefs", SnapshotPrefs().ToString());
                SessionState.SetInt(Key + ".quality", QualitySettings.GetQualityLevel());
                SessionState.SetFloat(Key + ".deadline", (float)EditorApplication.timeSinceStartup + 300f);
                File.WriteAllText(Path.Combine(output, "restore-snapshot.json"), new JObject {
                    ["schema"] = "roa.connectedJourneyRestoreSnapshot.v1", ["runId"] = request["runId"],
                    ["at"] = DateTime.UtcNow.ToString("o"), ["environment"] = environment,
                    ["preferences"] = JObject.Parse(SessionState.GetString(Key + ".prefs", "{}")),
                    ["quality"] = SessionState.GetInt(Key + ".quality", -1),
                    ["playModeStartScene"] = SessionState.GetString(Key + ".startScene", ""),
                    ["savedActiveScene"] = SceneManager.GetActiveScene().path }.ToString());
                SessionState.SetBool(Key, true);
                ownsSession = true;
                SessionState.SetBool(Key + ".profileLoading", request["profileLoading"]?.Value<bool>() == true);
                Directory.CreateDirectory(output);
                if (request["profileLoading"]?.Value<bool>() == true)
                    RoaStartupCoroutineObserver.Arm(output, request["runId"]?.ToString());
                File.WriteAllText(Path.Combine(output, "status.json"), new JObject { ["stage"] = request["stage"], ["status"] = "starting" }.ToString());
                Environment.SetEnvironmentVariable(Variables[0], "1");
                Environment.SetEnvironmentVariable(Variables[1], url.ToString().TrimEnd('/'));
                Environment.SetEnvironmentVariable(Variables[2], request["login"]?.ToString());
                Environment.SetEnvironmentVariable(Variables[3], request["password"]?.ToString());
                Environment.SetEnvironmentVariable(Variables[4], request["forceMobile"]?.Value<bool>() == true ? "1" : "0");
                if (onboardingFixture)
                {
                    // SnapshotPrefs + SessionState and the persisted restoration
                    // snapshot above already own the original value/presence.
                    // The normal Restore path also runs if this pre-Play arm fails.
                    PlayerPrefs.SetString("roa.deviceId", fixtureDeviceId);
                    PlayerPrefs.Save();
                    if (PlayerPrefs.GetString("roa.deviceId", string.Empty) != fixtureDeviceId)
                        throw new InvalidOperationException("Could not arm the disposable onboarding device preference.");
                }
                EditorSceneManager.playModeStartScene = useStartScene ? isolatedStartScene : null;
                EditorApplication.isPlaying = true;
            }
            catch (Exception error)
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "report.json"), new JObject { ["status"] = "BLOCKED", ["error"] = error.Message, ["stage"] = request["stage"] }.ToString());
                if (ownsSession) Restore();
                Debug.LogWarning("[CONNECTED ECONOMY] " + error.Message);
            }
        }
        static string ValidOutput(JObject request)
        {
            string output = Path.GetFullPath(request["output"]?.ToString() ?? "");
            string allowed = Path.GetFullPath(Path.Combine(Project, "Library", "ConnectedEconomyJourney")) + Path.DirectorySeparatorChar;
            if (!output.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Output must be inside this project's Library/ConnectedEconomyJourney.");
            return output;
        }
        static JObject SnapshotPrefs()
        {
            var prefs = new JObject();
            foreach (string key in new[] { "roa.deviceId", "roa.craft.useFocus", "roa.firstRunCoach.v1", "roa.cameraDistance.v4" })
                prefs[key] = new JObject { ["present"] = PlayerPrefs.HasKey(key),
                    ["value"] = key == "roa.deviceId" ? (JToken)PlayerPrefs.GetString(key) : key == "roa.cameraDistance.v4" ? (JToken)PlayerPrefs.GetFloat(key) : PlayerPrefs.GetInt(key) };
            return prefs;
        }
        static bool PreferencesMatch(JObject before)
        {
            return before.Properties().All(pair => {
                if (PlayerPrefs.HasKey(pair.Name) != pair.Value["present"].Value<bool>()) return false;
                if (!PlayerPrefs.HasKey(pair.Name)) return true;
                if (pair.Name == "roa.deviceId") return PlayerPrefs.GetString(pair.Name) == pair.Value["value"].Value<string>();
                if (pair.Name == "roa.cameraDistance.v4")
                    return BitConverter.SingleToInt32Bits(PlayerPrefs.GetFloat(pair.Name)) == BitConverter.SingleToInt32Bits(pair.Value["value"].Value<float>());
                return PlayerPrefs.GetInt(pair.Name) == pair.Value["value"].Value<int>();
            });
        }
        static JArray PreferenceDiagnostics(JObject before, JObject after)
        {
            var rows = new JArray();
            foreach (JProperty pair in before.Properties()) {
                JToken actual = after[pair.Name];
                var row = new JObject { ["key"] = pair.Name, ["presentBefore"] = pair.Value["present"], ["presentAfter"] = actual?["present"],
                    ["beforeClrType"] = (pair.Value["value"] as JValue)?.Value?.GetType().Name,
                    ["afterClrType"] = (actual?["value"] as JValue)?.Value?.GetType().Name,
                    ["typedEqual"] = PreferencesMatch(new JObject { [pair.Name] = pair.Value.DeepClone() }) };
                if (pair.Name == "roa.cameraDistance.v4") {
                    row["beforeSingleBits"] = BitConverter.SingleToInt32Bits(pair.Value["value"].Value<float>());
                    row["afterSingleBits"] = BitConverter.SingleToInt32Bits(actual["value"].Value<float>());
                }
                rows.Add(row);
            }
            return rows;
        }
        static void Changed(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
                EditorApplication.delayCall += () => new GameObject("ConnectedEconomyJourneyDriver").AddComponent<RoaConnectedEconomyJourneyDriver>().Begin();
            if (state == PlayModeStateChange.EnteredEditMode) Restore();
        }
        static void Watchdog()
        {
            if (!SessionState.GetBool(Key, false)) return;
            string cancel = Path.Combine(Project, "Library", "roa-connected-economy-cancel.json");
            if (File.Exists(cancel) && JObject.Parse(File.ReadAllText(cancel))["runId"]?.ToString() == SessionState.GetString(Key + ".runId", ""))
            {
                File.Delete(cancel); Finish(new OperationCanceledException("The owning isolated runner cancelled this session."), new JObject()); return;
            }
            if (EditorApplication.timeSinceStartup <= SessionState.GetFloat(Key + ".deadline", float.MaxValue)) return;
            Finish(new InvalidOperationException("Connected journey timed out."), new JObject());
        }
        internal static void Finish(Exception error, JObject report)
        {
            // Keep the bounded opt-in capture alive through the action, including post-entry work.
            // This also closes it on watchdog/cancellation paths that bypass Driver.Guard.
            if (SessionState.GetBool(Key + ".profileLoading", false))
            {
                try { report["loadingProfiler"] = RoaConnectedLoadStallCapture.Finish(); }
                catch (Exception captureError) { report["loadingProfiler"] = new JObject { ["status"] = "FAIL_CAPTURE_EXPORT", ["error"] = captureError.ToString() }; }
            }
            // Stop the early observer even if its later heartbeat capture never began.
            report["startupCoroutines"] = RoaStartupCoroutineObserver.StopAndExport(error == null ? "journey-finished" : "journey-failed");
            report["status"] = error == null ? "PASS" : "FAIL";
            if (error != null) report["error"] = error.ToString();
            report["at"] = DateTime.UtcNow.ToString("o");
            string output = SessionState.GetString(Key + ".output", "");
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, "report.json"), report.ToString());
            if (EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying = false;
            else Restore();
        }
        static void Restore()
        {
            // Retire/clear before environment, preferences or file restoration can throw.
            // Finish is idempotent and persists the actual final bounded capture on external Play exit.
            if (SessionState.GetBool(Key + ".profileLoading", false))
            {
                try { RoaConnectedLoadStallCapture.Finish(); }
                catch (Exception captureError) { Debug.LogWarning("[CONNECTED ECONOMY] Final load capture export failed: " + captureError.Message); }
            }
            RoaStartupCoroutineObserver.StopAndExport("journey-restore");
            string original = SessionState.GetString(Key + ".environment", "");
            if (!string.IsNullOrEmpty(original)) foreach (JProperty pair in JObject.Parse(original).Properties())
                Environment.SetEnvironmentVariable(pair.Name, pair.Value.Type == JTokenType.Null ? null : pair.Value.ToString());
            string prefs = SessionState.GetString(Key + ".prefs", "");
            if (!string.IsNullOrEmpty(prefs)) foreach (JProperty pair in JObject.Parse(prefs).Properties())
            {
                if (pair.Value["present"]?.Value<bool>() != true) PlayerPrefs.DeleteKey(pair.Name);
                else if (pair.Name == "roa.deviceId") PlayerPrefs.SetString(pair.Name, pair.Value["value"]?.ToString());
                else if (pair.Name == "roa.cameraDistance.v4") PlayerPrefs.SetFloat(pair.Name, pair.Value["value"].Value<float>());
                else PlayerPrefs.SetInt(pair.Name, pair.Value["value"].Value<int>());
            }
            PlayerPrefs.Save();
            QualitySettings.SetQualityLevel(SessionState.GetInt(Key + ".quality", QualitySettings.GetQualityLevel()), true);
            string startScene = SessionState.GetString(Key + ".startScene", "");
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(startScene) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(startScene);
            string output = SessionState.GetString(Key + ".output", "");
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, "restored.json"), new JObject {
                ["environmentRestored"] = string.IsNullOrEmpty(original) || JObject.Parse(original).Properties().All(pair =>
                    Environment.GetEnvironmentVariable(pair.Name) == (pair.Value.Type == JTokenType.Null ? null : pair.Value.ToString())),
                ["preferencesRestored"] = string.IsNullOrEmpty(prefs) || PreferencesMatch(JObject.Parse(prefs)),
                ["preferenceDiagnostics"] = string.IsNullOrEmpty(prefs) ? new JArray() : PreferenceDiagnostics(JObject.Parse(prefs), SnapshotPrefs()),
                ["qualityRestored"] = QualitySettings.GetQualityLevel() == SessionState.GetInt(Key + ".quality", -1),
                ["scene"] = SceneManager.GetActiveScene().path, ["sceneDirty"] = SceneManager.GetActiveScene().isDirty,
                ["at"] = DateTime.UtcNow.ToString("o") }.ToString());
            foreach (string suffix in new[] { ".environment", ".prefs", ".output", ".startScene", ".runId" }) SessionState.EraseString(Key + suffix);
            SessionState.EraseBool(Key + ".profileLoading");
            SessionState.SetBool(Key, false);
        }
    }

    public sealed partial class RoaConnectedEconomyJourneyDriver : MonoBehaviour
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        JObject request, report = new JObject();
        readonly JArray steps = new JArray(), captures = new JArray();
        RoaGameBootstrap bootstrap;
        JObject ack;
        bool background;
        bool profilingLoad;
        RoaPlayerController pointerPlayer;
        bool pointerAimBefore;
        Action<JObject> guideTransferObserver;
        RectTransform captureFocus;
        string captureFocusTitle;
        const int MaximumHarnessSpanTypes = 128, MaximumLongHarnessSpans = 64;
        const double LongHarnessSpanMilliseconds = 100;
        sealed class HarnessSpan
        {
            public long Calls, TotalTicks, MaximumTicks;
            public int MaximumStartFrame, MaximumEndFrame;
            public double MaximumStartWallMilliseconds, MaximumEndWallMilliseconds;
        }
        readonly Dictionary<string, HarnessSpan> harnessSpans = new Dictionary<string, HarnessSpan>();
        readonly JArray longHarnessSpans = new JArray();
        long harnessOrigin, guardYields, guardNullYields, guardNestedEnumerators, guardCompletedEnumerators;
        long guardResumes, droppedHarnessSpanTypes, droppedLongHarnessSpans;
        int guardMaximumStackDepth;
        string waitingFor, harnessOutput;
        static long HarnessNow() => System.Diagnostics.Stopwatch.GetTimestamp();
        static double HarnessMilliseconds(long ticks) => ticks * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
        void RecordHarnessSpan(string name, long began, int beganFrame, string waiting)
        {
            if (!profilingLoad) return;
            long ended = HarnessNow(), elapsed = ended - began;
            if (!harnessSpans.TryGetValue(name, out HarnessSpan span))
            {
                if (harnessSpans.Count == MaximumHarnessSpanTypes) { droppedHarnessSpanTypes++; return; }
                harnessSpans[name] = span = new HarnessSpan();
            }
            span.Calls++; span.TotalTicks += elapsed;
            if (elapsed > span.MaximumTicks)
            {
                span.MaximumTicks = elapsed; span.MaximumStartFrame = beganFrame; span.MaximumEndFrame = Time.frameCount;
                span.MaximumStartWallMilliseconds = HarnessMilliseconds(began - harnessOrigin);
                span.MaximumEndWallMilliseconds = HarnessMilliseconds(ended - harnessOrigin);
            }
            if (HarnessMilliseconds(elapsed) <= LongHarnessSpanMilliseconds) return;
            if (longHarnessSpans.Count == MaximumLongHarnessSpans) { droppedLongHarnessSpans++; return; }
            longHarnessSpans.Add(new JObject { ["name"] = name, ["durationMilliseconds"] = HarnessMilliseconds(elapsed),
                ["startFrame"] = beganFrame, ["endFrame"] = Time.frameCount,
                ["startWallMilliseconds"] = HarnessMilliseconds(began - harnessOrigin),
                ["endWallMilliseconds"] = HarnessMilliseconds(ended - harnessOrigin), ["waitingFor"] = waiting });
        }
        JObject HarnessTimingReport()
        {
            var rows = new JArray(harnessSpans.OrderByDescending(pair => pair.Value.MaximumTicks).Select(pair => new JObject {
                ["name"] = pair.Key, ["calls"] = pair.Value.Calls, ["totalMilliseconds"] = HarnessMilliseconds(pair.Value.TotalTicks),
                ["maximumMilliseconds"] = HarnessMilliseconds(pair.Value.MaximumTicks),
                ["maximumStartFrame"] = pair.Value.MaximumStartFrame, ["maximumEndFrame"] = pair.Value.MaximumEndFrame,
                ["maximumStartWallMilliseconds"] = pair.Value.MaximumStartWallMilliseconds,
                ["maximumEndWallMilliseconds"] = pair.Value.MaximumEndWallMilliseconds }));
            return new JObject { ["scope"] = "Owned Guard scenario through termination; failure screenshot enumeration is excluded. MoveNext spans are nested within activeBetweenYields; LoadingDiagnostics also runs during failure reporting. These totals must not be added together.",
                ["elapsedWallMilliseconds"] = HarnessMilliseconds(HarnessNow() - harnessOrigin),
                ["maximumSpanTypes"] = MaximumHarnessSpanTypes, ["droppedSpanTypes"] = droppedHarnessSpanTypes,
                ["longSpanThresholdMilliseconds"] = LongHarnessSpanMilliseconds, ["maximumLongSpans"] = MaximumLongHarnessSpans,
                ["droppedLongSpans"] = droppedLongHarnessSpans, ["guardYields"] = guardYields, ["guardNullYields"] = guardNullYields,
                ["guardResumes"] = guardResumes, ["nestedEnumerators"] = guardNestedEnumerators,
                ["completedEnumerators"] = guardCompletedEnumerators, ["maximumStackDepth"] = guardMaximumStackDepth,
                ["spans"] = rows, ["longSpans"] = longHarnessSpans.DeepClone(),
                ["limitations"] = "Stopwatch elapsed time includes preemption. yieldResumeGap measures time after returning control to Unity and before this coroutine resumes; it does not identify the external work. No per-iteration files or profiler samples are written." };
        }
        public void Begin()
        {
            background = Application.runInBackground; Application.runInBackground = true;
            try
            {
                var spec = JObject.Parse(File.ReadAllText(RoaConnectedEconomyJourney.Request));
                if (spec["profileLoading"]?.Value<bool>() == true)
                {
                    RoaConnectedLoadStallCapture.Begin(spec["output"].Value<string>());
                    profilingLoad = true;
                    harnessOutput = spec["output"].Value<string>();
                    harnessOrigin = HarnessNow();
                }
                StartCoroutine(Guard());
            }
            catch (Exception error) { RoaConnectedEconomyJourney.Finish(error, new JObject()); }
        }
        void OnDestroy() {
            if (profilingLoad) RoaConnectedLoadStallCapture.Finish();
            if (profilingLoad && !string.IsNullOrEmpty(harnessOutput))
            {
                // One final fallback artifact also covers owner cancellation
                // and external Play exit before Guard reaches its normal end.
                try { File.WriteAllText(Path.Combine(harnessOutput, "harness-timing.json"), HarnessTimingReport().ToString()); }
                catch (Exception error) { Debug.LogWarning("[CONNECTED ECONOMY] Harness timing export failed: " + error.Message); }
            }
            StopCombatScenarioRecording();
            CleanupOnboardingProbe();
            if (guideTransferObserver != null && bootstrap?.Socket != null)
                bootstrap.Socket.OnServerWorldTransfer -= guideTransferObserver;
            guideTransferObserver = null;
            if (pointerPlayer != null) pointerPlayer.SetPointerAimEnabled(pointerAimBefore);
            Application.runInBackground = background;
        }
        IEnumerator Guard()
        {
            var stack = new Stack<IEnumerator>(); stack.Push(Audit()); Exception error = null;
            long activeBegan = profilingLoad ? HarnessNow() : 0;
            int activeFrame = Time.frameCount;
            while (stack.Count > 0)
            {
                if (profilingLoad) guardMaximumStackDepth = Math.Max(guardMaximumStackDepth, stack.Count);
                bool moved = false; object next = null;
                IEnumerator current = stack.Peek();
                long began = profilingLoad ? HarnessNow() : 0; int beganFrame = Time.frameCount;
                try { moved = current.MoveNext(); if (moved) next = current.Current; }
                catch (Exception failure) { error = failure; break; }
                finally { if (profilingLoad) RecordHarnessSpan("MoveNext:" + current.GetType().FullName, began, beganFrame, waitingFor); }
                if (!moved) { stack.Pop(); if (profilingLoad) guardCompletedEnumerators++; continue; }
                if (next is IEnumerator nested) { stack.Push(nested); if (profilingLoad) guardNestedEnumerators++; continue; }
                if (profilingLoad)
                {
                    RecordHarnessSpan("Guard.activeBetweenYields", activeBegan, activeFrame, waitingFor);
                    guardYields++; if (next == null) guardNullYields++;
                }
                long yieldedAt = profilingLoad ? HarnessNow() : 0; int yieldedFrame = Time.frameCount;
                yield return next;
                if (profilingLoad)
                {
                    guardResumes++; RecordHarnessSpan("Guard.yieldResumeGap", yieldedAt, yieldedFrame, waitingFor);
                    activeBegan = HarnessNow(); activeFrame = Time.frameCount;
                }
            }
            if (profilingLoad) RecordHarnessSpan("Guard.activeBetweenYields", activeBegan, activeFrame, waitingFor);
            if (bootstrap?.LocalView != null) bootstrap.LocalView.GetComponentInParent<RoaPlayerController>()?.SetVirtualMove(Vector2.zero);
            if (error != null && bootstrap != null) {
                report["failureLoading"] = LoadingDiagnostics();
                report["failureSelf"] = bootstrap.Socket.Session.Self?.DeepClone();
                var visible = new List<JObject>(); bootstrap.Enemies.CollectPublicSnapshots(visible);
                report["failureVisibleActors"] = new JArray(visible);
                var player = bootstrap.LocalView?.GetComponentInParent<RoaPlayerController>();
                report["failureInput"] = new JObject { ["stage"] = bootstrap.StageName, ["inputEnabled"] = player?.InputEnabled,
                    ["movementBlocked"] = RoaGameBootstrap.BlocksPlayerMovement, ["inventoryOpen"] = bootstrap.Inventory.IsOpen,
                    ["pipboyOpen"] = bootstrap.Pipboy.IsOpen, ["colliding"] = player?.Colliding,
                    ["playerX"] = player?.transform.position.x, ["playerZ"] = player?.transform.position.z,
                    ["virtualMove"] = player == null ? "" : typeof(RoaPlayerController).GetField("_virtualMove", Hidden).GetValue(player).ToString() };
                IEnumerator capture = Capture("failure");
                while (true) {
                    bool moved = false; object next = null;
                    try { moved = capture.MoveNext(); if (moved) next = capture.Current; } catch { break; }
                    if (!moved) break;
                    yield return next;
                }
            }
            report["steps"] = steps; report["captures"] = captures;
            if (bootstrap != null) report["terminalLoading"] = LoadingDiagnostics();
            if (profilingLoad) report["harnessTiming"] = HarnessTimingReport();
            RoaConnectedEconomyJourney.Finish(error, report);
        }
        IEnumerator Audit()
        {
            request = JObject.Parse(File.ReadAllText(RoaConnectedEconomyJourney.Request));
            report["stage"] = request["stage"]; report["setup"] = "Disposable saved fixture; offline placement is not travel coverage.";
            if (request["stage"]?.ToString() == "guide") report["openingFixture"] = request["openingFixture"]?.DeepClone();
            yield return Wait(() => RoaGameBootstrap.Active != null, "bootstrap", 30);
            bootstrap = RoaGameBootstrap.Active;
            Require(bootstrap.BaseUrl == request["baseUrl"]?.ToString(), "Bootstrap did not use the isolated server.");
            yield return Wait(() => bootstrap.Socket?.Phase == RoaSocketClient.ConnectionPhase.Joined && bootstrap.LocalView != null, "real login, Socket.IO join and player model", 150);
            var loadingTimeline = new JArray(); report["loadingTimeline"] = loadingTimeline;
            float loadingSampleAt = -1f;
            yield return Wait(() => {
                if (!bootstrap.InGame && Time.realtimeSinceStartup >= loadingSampleAt) {
                    loadingSampleAt = Time.realtimeSinceStartup + 2f;
                    loadingTimeline.Add(LoadingDiagnostics());
                    File.WriteAllText(Path.Combine(request["output"].ToString(), "loading-timeline.json"), loadingTimeline.ToString());
                }
                return bootstrap.InGame;
            }, "actual loaded gameplay scene", 60);
            if (profilingLoad)
            {
                // InGame is a checkpoint, not the end of observation: delayed scene activation,
                // first map presentation and the broker request can still run after admission.
                var entry = new JObject { ["status"] = "INGAME_CHECKPOINT_CAPTURE_CONTINUES",
                    ["atUtc"] = DateTime.UtcNow.ToString("o"), ["gameFrame"] = Time.frameCount,
                    ["harnessWallMilliseconds"] = HarnessMilliseconds(HarnessNow() - harnessOrigin),
                    ["scope"] = "HEARTBEAT_ONLY and bounded startup observation continue through terminal journey Finish; failure screenshots, if any, precede that terminal boundary." };
                report["loadingCaptureAtEntry"] = entry;
                try { File.WriteAllText(Path.Combine(request["output"].ToString(), "loading-entry-checkpoint.json"), entry.ToString()); }
                catch (Exception checkpointError) { report["loadingCaptureEntryCheckpointError"] = checkpointError.ToString(); }
                RoaStartupCoroutineObserver.Checkpoint();
            }
            if (request["stage"]?.ToString() == "caravan" || request["stage"]?.ToString() == "guide"
                || request["stage"]?.ToString() == "onboardingFirstStep") {
                pointerPlayer = bootstrap.LocalView.GetComponentInParent<RoaPlayerController>();
                pointerAimBefore = pointerPlayer.PointerAimEnabled;
                pointerPlayer.SetPointerAimEnabled(false);
                report["movementInput"] = "Existing touch movement/aim public APIs; desktop pointer aim temporarily disabled and restored.";
            }
            Require(bootstrap.Socket.Session.Self["characterId"]?.ToString() == request["characterId"]?.ToString(), "A different character joined.");
            Require(bootstrap.Socket.Session.LocationId == request["expectedLocationId"]?.ToString(), "Authoritative admission selected a different location: " + bootstrap.Socket.Session.LocationId);
            report["locationId"] = bootstrap.Socket.Session.LocationId;
            report["transport"] = "actual RoaSocketIoConnection/WebSocket";
            Step("login/join", "actual Bootstrap HTTP login and Socket.IO join");
            yield return Request("state", new JObject { ["profileOnly"] = true });
            report["marksBefore"] = Marks();
            switch (request["stage"]?.ToString())
            {
                case "broker": yield return Broker(); break;
                case "worldMap": yield return WorldMap(); break;
                case "guide": yield return Guide(); break;
                case "onboardingFirstStep": yield return OnboardingFirstStep(); break;
                case "caravan": yield return Caravan(); break;
                case "kitchenBid": yield return KitchenBid(); break;
                case "kitchen": yield return Kitchen(); break;
                case "cache": yield return Cache(false); break;
                case "cacheReplay": yield return Cache(true); break;
                case "pve": yield return Pve(); break;
                case "npcCombat": yield return NpcCombat(); break;
                case "npcScenario": yield return CombatScenario(); break;
                case "refiningAccess": yield return RefiningAccess(); break;
                case "buildingPersonal": yield return BuildingPersonal(); break;
                case "buildingPlot": yield return BuildingPlot(); break;
                case "buildingClan": yield return BuildingClan(); break;
                default: throw new InvalidOperationException("Unknown journey stage.");
            }
            yield return Request("state", new JObject { ["profileOnly"] = true });
            report["marksAfter"] = Marks(); report["self"] = bootstrap.Socket.Session.Self.DeepClone();
        }
        void Step(string name, string path)
        {
            steps.Add(new JObject { ["name"] = name, ["path"] = path });
            File.WriteAllText(Path.Combine(request["output"].ToString(), "status.json"), new JObject { ["stage"] = request["stage"], ["step"] = name, ["status"] = "running" }.ToString());
        }
        JObject LoadingDiagnostics()
        {
            long began = profilingLoad ? HarnessNow() : 0; int beganFrame = Time.frameCount;
            try { return ReadLoadingDiagnostics(); }
            finally { if (profilingLoad) RecordHarnessSpan("LoadingDiagnostics", began, beganFrame, waitingFor); }
        }
        JObject ReadLoadingDiagnostics()
        {
            object Read(Type type, object owner, string name) => type.GetField(name,
                BindingFlags.Public | BindingFlags.NonPublic | (owner == null ? BindingFlags.Static : BindingFlags.Instance))?.GetValue(owner);
            JToken TaskState(object value) => value is System.Threading.Tasks.Task task
                ? new JObject { ["status"] = task.Status.ToString(), ["completed"] = task.IsCompleted,
                    ["exception"] = task.Exception?.GetBaseException().Message } : JValue.CreateNull();
            RoaCharacterView view = bootstrap?.LocalView;
            var map = bootstrap?.WorldOverview?.Map3D;
            var root = view != null ? Read(typeof(RoaCharacterView), view, "_modelRoot") as Transform : null;
            var skin = view != null ? view.GetComponent<RoaApocalypseCharacterSkin>() : null;
            var agents = UnityEngine.Object.FindObjectsByType<GLTFast.TimeBudgetPerFrameDeferAgent>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            return new JObject { ["at"] = DateTime.UtcNow.ToString("O"), ["frame"] = Time.frameCount,
                ["realtime"] = Time.realtimeSinceStartup, ["timeScale"] = Time.timeScale,
                ["targetFrameRate"] = Application.targetFrameRate, ["focused"] = Application.isFocused,
                ["runInBackground"] = Application.runInBackground, ["stage"] = bootstrap?.StageName,
                ["loader"] = bootstrap?.Loader == null ? JValue.CreateNull() : new JObject {
                    ["isLoading"] = bootstrap.Loader.IsLoading, ["step"] = bootstrap.Loader.StepText,
                    ["currentLocationId"] = bootstrap.Loader.Current?.Id, ["lastLoadMilliseconds"] = bootstrap.Loader.LastLoadMilliseconds,
                    ["lastSceneMilliseconds"] = bootstrap.Loader.LastSceneMilliseconds, ["lastGroundMilliseconds"] = bootstrap.Loader.LastGroundMilliseconds,
                    ["lastObjectsMilliseconds"] = bootstrap.Loader.LastObjectsMilliseconds, ["lastSurfaceMilliseconds"] = bootstrap.Loader.LastSurfaceMilliseconds,
                    ["lastLoadUsedPreparedScene"] = bootstrap.Loader.LastLoadUsedPreparedScene },
                ["playerVisualTask"] = bootstrap == null ? JValue.CreateNull() : TaskState(Read(typeof(RoaGameBootstrap), bootstrap, "_playerVisualTask")),
                ["viewExists"] = view != null, ["viewReady"] = view?.Ready,
                ["usesProjectPrefab"] = view?.UsesProjectPrefab, ["viewActive"] = view != null && view.gameObject.activeInHierarchy,
                ["modelRootExists"] = root != null, ["nativeAnimation"] = skin != null && skin.NativeAnimation,
                ["weaponId"] = view?.WeaponId, ["weaponLoadingId"] = view?.WeaponLoadingId,
                ["pendingEquipmentVisuals"] = view?.PendingEquipmentVisuals, ["gripReady"] = RoaWeaponGrip.Ready,
                ["gripLoadPhase"] = RoaWeaponGrip.DiagnosticLoadPhase,
                ["gripLoad"] = TaskState(Read(typeof(RoaWeaponGrip), null, "_loading")),
                ["animationLibraryLoad"] = TaskState(Read(typeof(RoaCharacterView), null, "_animationLibraryLoad")),
                ["worldMap"] = map == null ? JValue.CreateNull() : new JObject {
                    ["mobileGeometry"] = JToken.FromObject(Read(typeof(RoaWorldMap3D), map, "_mobile") ?? "field-unavailable"),
                    ["loading"] = map.IsLoading, ["ready"] = map.Ready, ["stage"] = map.PreparationStage,
                    ["sceneLoadMs"] = map.SceneLoadMilliseconds, ["sceneActivationMs"] = map.SceneActivationMilliseconds,
                    ["sceneReachedActivation"] = map.SceneReachedActivation, ["hasZones"] = map.HasZones,
                    ["buildingZones"] = map.IsBuildingZones, ["staticOverlayBuilds"] = map.StaticOverlayBuildCount,
                    ["staticOverlayIssue"] = map.LastStaticOverlayIssue },
                ["worldMapHeights"] = new JObject {
                    ["entries"] = HeightCache.Count, ["indexedEntries"] = HeightCache.IndexedCount,
                    ["retainedBytes"] = HeightCache.RetainedBytes, ["reservedPrefetchBytes"] = HeightCache.ReservedPrefetchBytes,
                    ["legacySamplerBuilds"] = HeightCache.SamplerBuildCount, ["pressureCollections"] = HeightCache.PressureCollectionCount,
                    ["indexedOpens"] = HeightCache.IndexedOpenCount, ["fallbackQueries"] = HeightCache.FallbackQueryCount,
                    ["lastFallbackReason"] = HeightCache.LastFallbackReason,
                    ["totalLoads"] = HeightCache.ResourceLoadCount, ["totalLoadMs"] = HeightCache.ResourceLoadMilliseconds,
                    ["synchronousLoads"] = HeightCache.ResourceLoadCount - HeightCache.AsyncResourceLoadCount,
                    ["synchronousLoadMs"] = HeightCache.ResourceLoadMilliseconds - HeightCache.AsyncResourceLoadMilliseconds,
                    ["asynchronousLoads"] = HeightCache.AsyncResourceLoadCount, ["asynchronousLoadMs"] = HeightCache.AsyncResourceLoadMilliseconds,
                    ["readerOpenMs"] = HeightCache.ReaderOpenMilliseconds, ["maximumReaderOpenMs"] = HeightCache.MaximumReaderOpenMilliseconds,
                    ["cancelledPrefetches"] = HeightCache.CancelledPrefetchCount },
                ["deferAgents"] = new JArray(agents.Select(agent => new JObject { ["name"] = agent.name,
                    ["enabled"] = agent.enabled, ["active"] = agent.gameObject.activeInHierarchy })) };
        }
        IEnumerator NpcCombat()
        {
            yield return new WaitForSecondsRealtime(5f);
            yield return Request("requestWorldState", new JObject { ["reason"] = "npcPositioningBefore" });
            var before = (ack?["state"]?["enemies"] as JArray)?.OfType<JObject>()
                .Where(row => row["dead"]?.Value<bool>() != true).ToArray();
            Require(before != null && before.Length >= 5, "Combat fixture NPCs did not materialize.");
            yield return Capture("npc-approach");
            yield return new WaitForSecondsRealtime(6f);
            yield return Request("requestWorldState", new JObject { ["reason"] = "npcPositioningAfter" });
            var after = (ack?["state"]?["enemies"] as JArray)?.OfType<JObject>()
                .Where(row => row["dead"]?.Value<bool>() != true).ToArray();
            Require(after != null && after.Length >= 5, "Combat fixture disappeared.");
            Require(after.Any(row => row["aiState"]?.ToString() == "attack"
                || row["aiState"]?.ToString() == "pressure"), "No observed NPC engaged the player.");
            report["npcBefore"] = new JArray(before.Select(row => row.DeepClone()));
            report["npcAfter"] = new JArray(after.Select(row => row.DeepClone()));
            yield return Capture("npc-engaged");
            Step("NPC combat", "Actual authoritative enemies and live desktop/mobile scene; navigation fixtures are tested separately on the server.");
        }
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        IEnumerator Wait(Func<bool> condition, string what, float seconds = 20)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            if (profilingLoad) waitingFor = what;
            while (!condition()) { if (Time.realtimeSinceStartup > deadline) throw new TimeoutException(what); yield return null; }
            if (profilingLoad) waitingFor = null;
        }
        IEnumerator Request(string name, JObject payload)
        {
            ack = null; bootstrap.Socket.EmitWithAck(name, payload, 20, result => ack = result);
            yield return Wait(() => ack != null, name, 22);
            bootstrap.Socket.ApplyGameplayAck(ack);
        }
        long Marks() => bootstrap.Socket.Session.Self?["account"]?["marks"]?.Value<long>() ?? 0;
        int Qty(string id) => bootstrap.Inventory.CountOf(id);
        JObject Weapon(string id) => (bootstrap.Socket.Session.Self?["weaponInventoryRuntime"] as JArray)?.OfType<JObject>().FirstOrDefault(row => row["id"]?.ToString() == id);
        JObject Actor(Func<JObject, bool> match)
        {
            var rows = new List<JObject>(); bootstrap.Enemies.CollectPublicSnapshots(rows); return rows.FirstOrDefault(match);
        }
        IEnumerator OpenActor(Func<JObject, bool> match, JObject knownActor = null)
        {
            if (knownActor == null) yield return Wait(() => Actor(match) != null, "visible authoritative NPC", 40);
            JObject actor = knownActor ?? Actor(match); report["npcService"] = actor["service"]?.ToString() ?? "";
            report["npcId"] = actor["id"]; report["npcName"] = actor["name"];
            bool caravan = actor["caravanMerchant"]?.Value<bool>() == true;
            JObject movementAck = null;
            if (caravan) {
                var player = bootstrap.Interaction.Player;
                float deadline = Time.realtimeSinceStartup + 60;
                while (true) {
                    Require(bootstrap.Enemies.TryGetPosition(actor["id"].ToString(), out Vector3 at), "Moving merchant disappeared.");
                    Vector3 delta = at - player.transform.position; delta.y = 0;
                    player.AimAtWorld(at);
                    bool visible = bootstrap.Enemies.TryFindInteractable(player.transform.position, bootstrap.Interaction.ActorRange,
                        out JObject selected, out Vector3 selectedAt) && selected["id"]?.ToString() == actor["id"]?.ToString();
                    if (visible) {
                        player.SetVirtualMove(Vector2.zero);
                        player.SendStateImmediately(value => { movementAck = value; report["approachMovementAck"] = value?.DeepClone(); });
                        report["interactionBeforeTrigger"] = new JObject { ["selectable"] = true, ["candidate"] = selected.DeepClone(),
                            ["distance"] = Vector3.Distance(selectedAt, player.transform.position) };
                        bootstrap.Interaction.TriggerInteract();
                        if (bootstrap.Interaction.NpcId == actor["id"].ToString() || bootstrap.Interaction.TradeOpen) break;
                    }
                    if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Actual visible caravan interaction while approaching");
                    Vector3 direction = delta.magnitude > 1.9f ? delta.normalized : Vector3.zero;
                    player.SetVirtualMove(new Vector2(Vector3.Dot(direction, bootstrap.CameraRig.PlanarRight()), Vector3.Dot(direction, bootstrap.CameraRig.PlanarForward())));
                    yield return null;
                }
                Step("caravan approached", "real movement, fog-gated TryFindInteractable, immediate TriggerInteract and state flush without RPC wait");
            } else {
                yield return MoveNear(() => Actor(match), 2.5f);
                bootstrap.Interaction.Player.SendStateImmediately(value => { movementAck = value; report["approachMovementAck"] = value?.DeepClone(); });
            }
            // Press E at the current position, before waiting for diagnostics.
            // A moving caravan can cover 20+ metres during sequential RPC waits.
            if (!caravan) yield return Wait(() => movementAck != null, "actual movement flush ACK");
            if (!caravan) {
                bool selectable = bootstrap.Enemies.TryFindInteractable(bootstrap.Interaction.Player.transform.position,
                    bootstrap.Interaction.ActorRange, out JObject candidate, out Vector3 position);
                report["interactionBeforeTrigger"] = new JObject { ["selectable"] = selectable, ["candidate"] = candidate,
                    ["distance"] = Vector3.Distance(position, bootstrap.Interaction.Player.transform.position) };
                bootstrap.Interaction.TriggerInteract();
            }
            report["interactionAfterTrigger"] = new JObject { ["npcId"] = bootstrap.Interaction.NpcId,
                ["status"] = bootstrap.Interaction.StatusLine, ["tradeOpen"] = bootstrap.Interaction.TradeOpen };
            yield return Wait(() => bootstrap.Interaction.NpcId == actor["id"]?.ToString() || bootstrap.Interaction.TradeOpen, "NPC interaction");
            if (bootstrap.Interaction.NpcOpen && !bootstrap.Interaction.TradeOpen) bootstrap.Interaction.NpcRequestTrade();
            float tradeDeadline = Time.realtimeSinceStartup + 22;
            while (!bootstrap.Interaction.TradeOpen || bootstrap.Interaction.TradeMarket == null) {
                string status = bootstrap.Interaction.StatusLine;
                if (!string.IsNullOrEmpty(status) && !status.Contains("Получаем ассортимент"))
                    throw new InvalidOperationException("Actual trade request refused: " + status);
                if (Time.realtimeSinceStartup > tradeDeadline) throw new TimeoutException("authoritative trade quote");
                if (caravan && bootstrap.Enemies.TryGetPosition(actor["id"].ToString(), out Vector3 at)) {
                    var player = bootstrap.Interaction.Player;
                    Vector3 delta = at - player.transform.position; delta.y = 0;
                    player.AimAtWorld(at);
                    Vector3 direction = delta.magnitude > 2.1f ? delta.normalized : Vector3.zero;
                    player.SetVirtualMove(new Vector2(Vector3.Dot(direction, bootstrap.CameraRig.PlanarRight()), Vector3.Dot(direction, bootstrap.CameraRig.PlanarForward())));
                }
                yield return null;
            }
            bootstrap.Interaction.Player.SetVirtualMove(Vector2.zero);
            JObject positionAck = null;
            bootstrap.Interaction.Player.SendStateImmediately(value => positionAck = value);
            yield return Wait(() => positionAck != null, "stopped trade position ACK");
            yield return Request("requestWorldState", new JObject { ["reason"] = "journey-open-trade-distance" });
            var serverActor = (ack["state"]?["enemies"] as JArray)?.FirstOrDefault(row => row["id"]?.ToString() == actor["id"]?.ToString());
            if (bootstrap.Enemies.TryGetPosition(actor["id"].ToString(), out Vector3 rendered))
                report["interactionRenderedPosition"] = new JObject { ["x"] = rendered.x, ["z"] = rendered.z };
            report["interactionServerActor"] = serverActor?.DeepClone(); report["tradePositionAck"] = positionAck.DeepClone();
            var serverSelf = positionAck["self"] as JObject;
            if (serverActor != null && serverSelf != null)
                report["interactionServerDistance"] = Vector2.Distance(new Vector2(serverActor["x"].Value<float>(), serverActor["z"].Value<float>()),
                    new Vector2(serverSelf["x"].Value<float>(), serverSelf["z"].Value<float>()));
            report["approachPolicy"] = "State flush and real interaction sent without waiting; moving merchant followed until trade ACK. Earlier 23m race was RPC waiting, not prediction drift.";
            yield return Wait(() => {
                var canvas = bootstrap.GetComponent<RoaBarterCanvas>();
                var root = canvas == null ? null : (GameObject)typeof(RoaBarterCanvas).GetField("_root", Hidden).GetValue(canvas);
                return root != null && root.activeInHierarchy;
            }, "actual trade canvas widgets");
            yield return null;
        }
        IEnumerator MoveNear(Func<JObject> target, float radius)
        {
            var player = bootstrap.LocalView.GetComponentInParent<RoaPlayerController>();
            Require(player != null, "Live player controller missing.");
            float deadline = Time.realtimeSinceStartup + 25;
            while (true)
            {
                JObject row = target(); Require(row != null, "Target disappeared during movement.");
                Vector3 goal = new Vector3(row["x"].Value<float>(), player.transform.position.y, row["z"].Value<float>());
                if (row["id"] != null && bootstrap.Enemies.TryGetPosition(row["id"].ToString(), out Vector3 actual)) goal = actual;
                Vector3 delta = goal - player.transform.position; delta.y = 0;
                // A real pointer/touch approach also looks at the NPC. Without
                // this the external desktop cursor can aim behind the player and
                // hide the target through the normal field-of-view gate.
                player.AimAtWorld(goal);
                if (delta.magnitude <= radius) break;
                if (Time.realtimeSinceStartup > deadline) { player.SetVirtualMove(Vector2.zero); throw new TimeoutException("Authoritative walking to target"); }
                Vector3 direction = delta.normalized;
                player.SetVirtualMove(new Vector2(Vector3.Dot(direction, bootstrap.CameraRig.PlanarRight()), Vector3.Dot(direction, bootstrap.CameraRig.PlanarForward())));
                yield return null;
            }
            player.SetVirtualMove(Vector2.zero); yield return null;
        }
        IEnumerator ConfirmTrade()
        {
            yield return new WaitForSecondsRealtime(.35f);
            var canvas = bootstrap.GetComponent<RoaBarterCanvas>();
            var button = (Button)typeof(RoaBarterCanvas).GetField("_confirm", Hidden).GetValue(canvas);
            Require(button != null && button.gameObject.activeInHierarchy && button.interactable, "Actual trade confirmation widget is disabled.");
            button.onClick.Invoke();
            yield return Wait(() => !bootstrap.Interaction.TradePending, "trade ACK");
            Require(bootstrap.Interaction.TradeStatus.Contains("подтверждён"), "Trade failed: " + bootstrap.Interaction.TradeStatus);
            Step("trade confirmed", "actual Button.onClick -> Interaction.TradeConfirm -> real Socket.IO ACK");
        }
        IEnumerator WorldMap()
        {
            var overview = bootstrap.WorldOverview;
            Require(overview != null, "The actual world-map controller is missing.");
            var button = bootstrap.GetComponent<RoaHudCanvas>().GetComponentsInChildren<Button>(false)
                .SingleOrDefault(row => row.name == "WorldMap");
            Require(button != null && button.interactable, "The actual HUD world-map button is unavailable.");
            string location = bootstrap.Socket.Session.LocationId;
            double began = Time.realtimeSinceStartupAsDouble;
            button.onClick.Invoke();
            yield return Wait(() => overview.Uses3D && overview.Map3D.HasZones && !overview.Map3D.IsBuildingZones,
                "actual full 3D map and saved overlay readiness", 60);
            var map = overview.Map3D;
            Require(map.StaticOverlayBuildCount > 0 && string.IsNullOrEmpty(map.LastStaticOverlayIssue),
                "The actual map did not use its saved static overlay: " + map.LastStaticOverlayIssue);
            report["worldMapFirstOpenMilliseconds"] = (Time.realtimeSinceStartupAsDouble - began) * 1000;
            report["worldMapReady"] = LoadingDiagnostics();
            Require(report["worldMapReady"]?["worldMap"]?["mobileGeometry"]?.Value<bool>()
                == (request["forceMobile"]?.Value<bool>() == true), "Actual map geometry role differs from the requested scenario.");
            Step("full world map ready", "actual HUD Button.onClick; saved overlay selected; live server map; no state injection");
            yield return Capture("world-map-ready");
            overview.Close();
            yield return null;
            Require(!overview.IsOpen && !map.IsOpen, "The actual map did not close.");
            began = Time.realtimeSinceStartupAsDouble;
            button.onClick.Invoke();
            yield return Wait(() => overview.Uses3D && map.HasZones && !map.IsBuildingZones,
                "actual 3D map reopen readiness", 60);
            report["worldMapReopenMilliseconds"] = (Time.realtimeSinceStartupAsDouble - began) * 1000;
            report["worldMapReopened"] = LoadingDiagnostics();
            yield return Capture("world-map-reopened");
            overview.Close();
            Require(bootstrap.Socket.Session.LocationId == location, "Inspecting the map changed the authoritative location.");
            var mobileHud = bootstrap.GetComponent<RoaMobileControlsCanvas>();
            if (bootstrap.MobileControls != null && bootstrap.MobileControls.ControlsEnabled)
                yield return Wait(() => mobileHud != null && mobileHud.Visible, "mobile gameplay HUD restored after map close", 5);
            report["mobileHudAfterMapClose"] = new JObject { ["controlsEnabled"] = bootstrap.MobileControls?.ControlsEnabled == true,
                ["visible"] = mobileHud != null && mobileHud.Visible };
            Step("world map closed and reopened", "actual overview close and HUD reopen; authoritative location preserved");
        }
        IEnumerator Guide()
        {
            var overview = bootstrap.WorldOverview;
            Require(overview != null, "Actual guide world-map controller missing.");
            string from = bootstrap.Socket.Session.LocationId;
            Require(from == "settlement", "Guide opening fixture did not enter Keys.");
            yield return Wait(() => Actor(row => row["service"]?.ToString() == "fastTravel") != null,
                "existing visible settlement conductor", 40);
            JObject actor = Actor(row => row["service"]?.ToString() == "fastTravel");
            string actorId = actor["id"]?.ToString();
            Require(!string.IsNullOrEmpty(actorId) && actor["dead"]?.Value<bool>() != true
                && actor["hostileToPlayer"]?.Value<bool>() != true, "Actual conductor is unavailable.");
            report["npcService"] = "fastTravel"; report["npcId"] = actorId; report["npcName"] = actor["name"];
            report["guideActorBeforeApproach"] = actor.DeepClone();
            yield return MoveNear(() => Actor(row => row["id"]?.ToString() == actorId), 2.5f);
            JObject movementAck = null;
            bootstrap.Interaction.Player.SendStateImmediately(value => movementAck = value);
            yield return Wait(() => movementAck != null, "actual conductor approach movement flush ACK");
            Require(movementAck["ok"]?.Value<bool>() != false && movementAck["self"] is JObject,
                "Server did not acknowledge the actual guide approach.");
            report["approachMovementAck"] = movementAck.DeepClone();
            bool selectable = bootstrap.Enemies.TryFindInteractable(bootstrap.Interaction.Player.transform.position,
                bootstrap.Interaction.ActorRange, out JObject candidate, out Vector3 position);
            report["interactionBeforeTrigger"] = new JObject { ["selectable"] = selectable,
                ["candidate"] = candidate?.DeepClone(),
                ["distance"] = Vector3.Distance(position, bootstrap.Interaction.Player.transform.position) };
            Require(selectable && candidate?["id"]?.ToString() == actorId,
                "The actually reached conductor is not the current interactable actor.");
            bootstrap.Interaction.TriggerInteract();
            // OpenConductor invokes OpenForTravel only after its real fastTravel
            // list ACK. Do not inject a list or send a duplicate test RPC.
            yield return Wait(() => overview.TravelMode && overview.Uses3D && overview.Map3D.HasZones
                && !overview.Map3D.IsBuildingZones, "real conductor list and saved 3D guide map", 90);
            var map = overview.Map3D;
            Require(map.StaticOverlayBuildCount > 0 && string.IsNullOrEmpty(map.LastStaticOverlayIssue),
                "Actual guide map did not use its saved static overlay: " + map.LastStaticOverlayIssue);
            object GuideField(string name) => typeof(RoaWorldOverviewCanvas).GetField(name, Hidden)?.GetValue(overview);
            var targets = GuideField("_travelTargets") as IDictionary<string, JObject>;
            string blocked = GuideField("_travelBlocked") as string;
            string actualFrom = GuideField("_travelFrom") as string;
            Require(targets != null && targets.Count > 0 && actualFrom == from && string.IsNullOrEmpty(blocked),
                "The actual server guide list refused the empty-pack fixture: " + blocked);
            report["guideTravelList"] = new JObject { ["from"] = actualFrom, ["blocked"] = blocked ?? "",
                ["destinations"] = new JArray(targets.Values.Select(row => row.DeepClone())),
                ["source"] = "Read-only snapshot of live OpenConductor fastTravel list ACK-backed widgets; no injected list" };
            report["guideMapReady"] = LoadingDiagnostics();
            Require(report["guideMapReady"]?["worldMap"]?["mobileGeometry"]?.Value<bool>()
                == (request["forceMobile"]?.Value<bool>() == true), "Guide map geometry role differs from request.");
            Step("guide list opened", "actual MoveNear -> state flush ACK -> TriggerInteract -> live fastTravel list -> saved map");
            yield return Capture("world-map-guide-ready");

            string target = targets.Keys.Where(id => id != from).OrderBy(id => id, StringComparer.Ordinal).First();
            report["guideTargetLocationId"] = target;
            // Capture restoration returns to the actual window viewport. Let
            // ordinary UI layout settle before clicking its real destination.
            yield return null; overview.LayoutTravelForProbe(); Canvas.ForceUpdateCanvases();
            var button = overview.GetComponentsInChildren<Button>(false)
                .SingleOrDefault(row => row.name == "Travel:" + target);
            Require(button != null && button.interactable, "Actual guide destination button is unavailable.");
            float normalMapFieldOfView = (float)GuideField("_travelOriginalFieldOfView");
            report["guideFieldOfViewBeforeTrip"] = map.MapCamera.fieldOfView;
            JObject transfer = null;
            guideTransferObserver = payload => { transfer = (JObject)payload.DeepClone(); report["guideTravelTransfer"] = transfer; };
            bootstrap.Socket.OnServerWorldTransfer += guideTransferObserver;
            try
            {
                button.onClick.Invoke();
                Require(overview.LastTravelTarget == target, "Guide button did not dispatch the requested destination.");
                yield return Wait(() => transfer != null && bootstrap.Socket.Session.LocationId == target
                    && bootstrap.Loader.Current?.Id == target && bootstrap.InGame && !bootstrap.LoadingVisible
                    && !bootstrap.Loader.IsLoading, "actual guide Socket.IO transfer and destination loader", 90);
                Require(transfer["ok"]?.Value<bool>() == true && transfer["reason"]?.ToString() == "fastTravel"
                    && transfer["locationId"]?.ToString() == target, "Unexpected real guide transfer payload.");
                Require(!overview.IsOpen && !map.IsOpen, "Guide map remained open after the successful trip.");
                Require(Mathf.Abs(map.MapCamera.fieldOfView - normalMapFieldOfView) < .0001f,
                    "Guide trip did not restore the ordinary map projection.");
                report["guideProjectionRestored"] = true;
                report["guideFieldOfViewAfterTrip"] = map.MapCamera.fieldOfView;
                bool leadersCleared = overview.GetComponentsInChildren<Image>(true)
                    .Where(image => image.name == "TravelLeader").All(image => !image.gameObject.activeSelf);
                Require(leadersCleared, "Guide connector lines remained active after leaving travel mode.");
                report["guideLeadersClearedAfterTrip"] = leadersCleared;
                report["guideTerminalLocationId"] = bootstrap.Socket.Session.LocationId;
                report["guideTerminalLoaderLocationId"] = bootstrap.Loader.Current.Id;
                report["guideMapClosed"] = !overview.IsOpen && !map.IsOpen;
                Step("guide arrived", "actual destination Button.onClick -> fastTravel go -> serverWorldTransfer -> authoritative location/loader");
            }
            finally
            {
                if (guideTransferObserver != null) bootstrap.Socket.OnServerWorldTransfer -= guideTransferObserver;
                guideTransferObserver = null;
            }
        }
        IEnumerator Broker()
        {
            string weaponId = request["weaponRuntimeId"].ToString();
            yield return Capture("broker-world");
            yield return OpenActor(row => row["service"]?.ToString() == "blackMarket");
            JObject beforeWeapon = (JObject)Weapon(weaponId)?.DeepClone();
            Require(beforeWeapon != null && beforeWeapon["condition"].Value<float>() < 100, "Worn physical weapon fixture missing.");
            JObject market = bootstrap.Interaction.TradeMarket;
            yield return Capture("broker-worn");
            // The UI filters ineligible worn items. Exercise the server's refusal
            // through the same real transport and report this negative-path fallback.
            yield return Request("npcTradeExchange", new JObject { ["requestId"] = "journey_worn_sale", ["enemyId"] = report["npcId"],
                ["marketRevision"] = market["blackMarket"]?["revision"],
                ["buys"] = new JArray(), ["sells"] = new JArray(new JObject { ["id"] = request["weaponBaseId"], ["itemRuntimeId"] = weaponId, ["qty"] = 1 }) });
            Require(ack["ok"]?.Value<bool>() != true, "Server purchased an unrepaired weapon.");
            Require(ack["error"]?.ToString().Contains("100%") == true || ack["error"]?.ToString().Contains("отремонт") == true,
                "Worn sale was rejected for the wrong reason: " + ack["error"]);
            report["wornSaleError"] = ack["error"];
            Step("worn sale refused", "transport fallback: actual RoaSocketClient.EmitWithAck, no client state injection");
            bootstrap.Interaction.TradeClose();
            int kits = Qty("repairKit"); bootstrap.Inventory.ItemAction("repair", weaponId);
            yield return Wait(() => bootstrap.Inventory.ConditionOf(weaponId) >= 99.995f, "repair to 100%");
            Require(Qty("repairKit") == kits - 1, "Repair did not consume one real kit.");
            Require(JToken.DeepEquals(beforeWeapon["weaponMods"], Weapon(weaponId)["weaponMods"]), "Repair changed physical modules.");
            Step("repair100", "actual Inventory.ItemAction -> real inventoryItemAction ACK");
            yield return OpenActor(row => row["service"]?.ToString() == "blackMarket");
            report["bagSnapshot"] = bootstrap.Interaction.TradeSelf.DeepClone();
            bootstrap.Interaction.TradeQueueAdd(weaponId, false, 1);
            Require(bootstrap.Interaction.TradeQueuedQuantity(weaponId, false) == 1, "Physical repaired weapon cannot enter the trade basket.");
            bootstrap.Interaction.TradeQueueAdd(weaponId, false, 10);
            Require(bootstrap.Interaction.TradeQueuedQuantity(weaponId, false) == 1, "One runtime ID entered the basket more than once.");
            report["soldRecord"] = Weapon(weaponId).DeepClone();
            report["quotedSale"] = bootstrap.Interaction.TradeMarket["sellPricesByItem"]?[weaponId]
                ?? bootstrap.Interaction.TradeMarket["sellPrices"]?[request["weaponBaseId"].ToString()];
            yield return Wait(() => {
                var canvas = bootstrap.GetComponent<RoaBarterCanvas>();
                var button = canvas == null ? null : (Button)typeof(RoaBarterCanvas).GetField("_confirm", Hidden).GetValue(canvas);
                return button != null && button.gameObject.activeInHierarchy && button.interactable;
            }, "actual basket rendered and confirmation enabled");
            yield return Capture("broker-repaired");
            yield return Capture("broker-scrolled", true);
            long marks = Marks(); int ammo = Qty("ammo556");
            yield return ConfirmTrade();
            Require(!bootstrap.Inventory.OwnsItem(weaponId), "Sold weapon still belongs to the player.");
            Require(Marks() > marks, "Confirmed sale did not credit the account.");
            Require(Qty("ammo556") == ammo + report["soldRecord"]["loaded"].Value<int>(), "Loaded ammunition was not returned exactly once.");
        }
        IEnumerator Caravan()
        {
            yield return Request("requestWorldState", new JObject { ["reason"] = "journey-caravan-approach" });
            var actors = ack["state"]?["enemies"] as JArray ?? new JArray();
            report["authoritativeActorsAtStart"] = actors.DeepClone();
            var merchant = actors.OfType<JObject>().FirstOrDefault(row => row["caravanMerchant"]?.Value<bool>() == true);
            Require(merchant != null, "Server did not materialize the authored travelling caravan: " + actors.ToString(Newtonsoft.Json.Formatting.None));
            // The real caravan keeps walking during client loading. Approach its
            // authoritative position before requiring its fog-gated UI candidate.
            yield return OpenActor(row => row["caravanMerchant"]?.Value<bool>() == true, merchant);
            Require(bootstrap.Interaction.CaravanTradeOpen, "Caravan opened dialogue instead of trade.");
            Require(bootstrap.Interaction.CaravanTradeSecondsLeft > 0 && bootstrap.Interaction.CaravanTradeSecondsLeft <= 60, "Missing authoritative 60-second countdown.");
            JObject market = bootstrap.Interaction.TradeMarket;
            JObject supply = (market["stock"] as JArray)?.OfType<JObject>().FirstOrDefault(row => row["qty"]?.Value<int>() > 0);
            Require(supply != null, "Caravan has no real warehouse supply.");
            string supplyId = supply["id"].ToString(), trophy = "trophy";
            Require(Qty(trophy) > 0, "Trophy fixture missing.");
            int initial = Qty(supplyId), initialTrophies = Qty(trophy);
            report["supply"] = supply.DeepClone(); report["trophyQuote"] = market["sellPrices"]?[trophy];
            report["buyCoefficient"] = market["buyCoefficient"]; report["sellCoefficient"] = market["sellCoefficient"];
            bootstrap.Interaction.TradeQueueAdd(supplyId, true, 1); bootstrap.Interaction.TradeQueueAdd(trophy, false, 1);
            yield return Capture("caravan");
            yield return ConfirmTrade();
            Require(Qty(supplyId) == initial + 1 && Qty(trophy) == initialTrophies - 1, "Caravan exchange did not apply actual item deltas.");
            bootstrap.Interaction.TradeClose(); Step("caravan closed", "actual Interaction.TradeClose; real close lease");
        }
        IEnumerator BuildingPersonal()
        {
            yield return Request("requestPersonalBaseState", new JObject());
            Require(ack?["ok"]?.Value<bool>() == true, "Personal base state refused.");
            JObject before = (JObject)ack["state"].DeepClone();
            JObject placed = (before["objects"] as JArray)?.OfType<JObject>().First(row => row["typeId"]?.ToString() == "generator_small");
            JObject quote = placed?["nextUpgrade"] as JObject;
            Require(quote?["ok"]?.Value<bool>() == true, "Generator has no confirmed upgrade.");
            long marks = Marks();
            bootstrap.PersonalBaseCanvas.Open();
            yield return new WaitForSecondsRealtime(.5f);
            string generatorName = (before["catalog"]?["objects"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(row => row["id"]?.ToString() == "generator_small")?["displayName"]?.ToString();
            if (string.IsNullOrEmpty(generatorName)) generatorName = "Малый генератор";
            int fromTier = placed?["buildingTier"]?.Value<int>() ?? 1;
            var button = bootstrap.PersonalBaseCanvas.GetComponentsInChildren<Button>(false)
                .FirstOrDefault(row => row.GetComponentInChildren<Text>()?.text.StartsWith(generatorName + " T" + fromTier + " · УЛУЧШИТЬ") == true);
            Require(button != null && button.interactable, "Live generator upgrade button missing.");
            yield return Capture("base-upgrade-before");
            button.onClick.Invoke();
            yield return Wait(() => ((JObject)typeof(RoaPersonalBaseCanvas).GetField("_state", Hidden).GetValue(bootstrap.PersonalBaseCanvas))
                ["objects"].OfType<JObject>().Any(row => row["id"]?.ToString() == placed["id"]?.ToString()
                    && row["buildingTier"]?.Value<int>() == quote["toTier"]?.Value<int>()), "actual base upgrade ACK");
            yield return Request("requestPersonalBaseState", new JObject());
            Require(Marks() == marks - quote["cost"]["silver"].Value<long>(), "Base upgrade did not debit the quoted fee once.");
            Require(ack["state"]["energy"].Value<float>() > before["energy"].Value<float>(), "Upgraded generator output did not increase.");
            report["buildingState"] = ack["state"].DeepClone();
            yield return Capture("base-upgrade-after");
            bootstrap.PersonalBaseCanvas.Close();
            Step("personal building upgrade", "actual PersonalBaseCanvas button → real Socket.IO upgradeObject → quote, materials and energy");
        }

        IEnumerator BuildingPlot()
        {
            bootstrap.Interaction.TriggerInteract();
            yield return Wait(() => bootstrap.Interaction.CraftingOpen || bootstrap.Interaction.PlotBoardOpen, "actual station or plot interaction");
            if (bootstrap.Interaction.CraftingOpen)
            {
                yield return new WaitForSecondsRealtime(.5f);
                var crafting = bootstrap.GetComponent<RoaCraftingCanvas>();
                var manage = crafting.GetComponentsInChildren<Button>(false).FirstOrDefault(row =>
                    row.GetComponentInChildren<Text>()?.text == "УЧАСТОК И УЛУЧШЕНИЯ");
                Require(manage != null && manage.interactable, "Built station has no live plot-management entry.");
                yield return Capture("station-management-entry");
                manage.onClick.Invoke();
                Step("station management entry", "actual CraftingCanvas button opens the current station's plot board");
            }
            yield return Wait(() => bootstrap.Interaction.PlotBoardOpen && bootstrap.Interaction.PlotBoardPlot != null, "owned plot board");
            yield return new WaitForSecondsRealtime(.5f);
            var panel = bootstrap.GetComponent<RoaPlotCanvas>();
            var button = (Button)typeof(RoaPlotCanvas).GetField("_upgradeButton", Hidden).GetValue(panel);
            JObject before = (JObject)bootstrap.Interaction.PlotBoardPlot.DeepClone();
            Require(button != null && button.interactable && before["buildingTier"]?.Value<int>() == 1, "Live T1 station upgrade disabled.");
            long marks = Marks();
            yield return Capture("plot-upgrade-before"); button.onClick.Invoke();
            yield return Wait(() => !bootstrap.Interaction.PlotBoardBusy && bootstrap.Interaction.PlotBoardPlot?["buildingTier"]?.Value<int>() == 2, "actual plot upgrade ACK");
            Require(Marks() == marks - before["nextUpgrade"]["cost"]["silver"].Value<long>(), "Station fee differs from quote.");
            report["buildingState"] = bootstrap.Interaction.PlotBoardPlot.DeepClone();
            yield return Capture("plot-upgrade-after"); bootstrap.Interaction.PlotBoardClose();
            Step("city station upgrade", "actual PlotCanvas button → real craftingPlotAction → T2 with frozen material compensation");
        }

        IEnumerator BuildingClan()
        {
            bootstrap.PipboyCanvas.Open(RoaPipboyCanvas.Page.Clan);
            yield return Request("requestKromkaClanState", new JObject());
            Require(ack?["ok"]?.Value<bool>() == true, "Clan state refused.");
            JObject before = (JObject)ack["state"].DeepClone();
            long marks = Marks();
            yield return new WaitForSecondsRealtime(.6f);
            int targetTier = request["targetTier"]?.Value<int>() ?? 2;
            string caption = "УЛУЧШИТЬ ДО T" + targetTier;
            var button = bootstrap.PipboyCanvas.GetComponentsInChildren<Button>(false)
                .FirstOrDefault(row => row.GetComponentInChildren<Text>()?.text == caption);
            Require(button != null && button.interactable, "Live clan module upgrade button missing.");
            captureFocus = button.transform.parent as RectTransform;
            string cardTitle = captureFocus.Find("Title")?.GetComponent<Text>()?.text;
            captureFocusTitle = cardTitle;
            yield return Capture("clan-upgrade-before");
            if (request["reviewOnly"]?.Value<bool>() == true)
            {
                report["reviewOnly"] = true; report["buildingState"] = before.DeepClone();
                bootstrap.PipboyCanvas.Close(); captureFocus = null; captureFocusTitle = null;
                Step("clan visual review", "actual current server module card; no upgrade requested");
                yield break;
            }
            RevealCaptureFocus();
            button = captureFocus.GetComponentsInChildren<Button>(false).First(row => row.GetComponentInChildren<Text>()?.text == caption);
            button.onClick.Invoke();
            yield return new WaitForSecondsRealtime(1f);
            yield return Request("requestKromkaClanState", new JObject());
            var changed = new List<string>();
            foreach (JObject profile in (ack["state"]?["bases"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                JObject oldProfile = (before["bases"] as JArray)?.OfType<JObject>().FirstOrDefault(row => row["id"]?.ToString() == profile["id"]?.ToString());
                foreach (JProperty row in (profile["runtime"]?["moduleTiers"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                {
                    JObject old = oldProfile?["runtime"]?["moduleTiers"]?[row.Name] as JObject;
                    if (old == null || row.Value["buildingTier"]?.Value<int>() == old["buildingTier"]?.Value<int>()) continue;
                    Require(old["buildingTier"]?.Value<int>() == targetTier - 1 && row.Value["buildingTier"]?.Value<int>() == targetTier,
                        "Unexpected clan module tier change.");
                    Require(Marks() == marks - old["nextUpgrade"]["cost"]["silver"].Value<long>(), "Clan fee differs from the changed module's quote.");
                    changed.Add(profile["id"] + ":" + row.Name);
                }
            }
            Require(changed.Count == 1, "Exactly one module must reach the quoted tier through the clicked real button.");
            report["upgradedModule"] = changed[0];
            report["buildingState"] = ack["state"].DeepClone();
            string afterTitle = cardTitle?.Replace("· T" + (targetTier - 1), "· T" + targetTier);
            captureFocusTitle = afterTitle;
            Text newTitle = bootstrap.PipboyCanvas.GetComponentsInChildren<Text>(false)
                .FirstOrDefault(row => row.name == "Title" && row.text == afterTitle);
            captureFocus = newTitle?.transform.parent as RectTransform;
            yield return Capture("clan-upgrade-after"); bootstrap.PipboyCanvas.Close();
            captureFocus = null;
            captureFocusTitle = null;
            Step("clan module upgrade", "actual Pip-Boy button → real upgradeModule ACK → persisted module tier");
        }

        IEnumerator KitchenBid()
        {
            bootstrap.Interaction.TriggerInteract(); yield return Wait(() => bootstrap.Interaction.PlotBoardOpen && bootstrap.Interaction.PlotBoardPlot != null, "plot board");
            yield return new WaitForSecondsRealtime(.5f); var panel = bootstrap.GetComponent<RoaPlotCanvas>();
            var button = (Button)typeof(RoaPlotCanvas).GetField("_bidButton", Hidden).GetValue(panel);
            Require(button != null && button.interactable, "Plot bid widget disabled.");
            yield return Capture("plot-bid"); button.onClick.Invoke();
            yield return Wait(() => !bootstrap.Interaction.PlotBoardBusy && bootstrap.Interaction.PlotBoardPlot?["auction"]?["leading"]?.Value<bool>() == true, "real plot bid");
            report["plot"] = bootstrap.Interaction.PlotBoardPlot.DeepClone(); Step("plot bid", "actual PlotCanvas Button -> real craftingPlotAction ACK");
        }
        bool RefiningCardsReady(string recipeId)
        {
            var canvas = bootstrap.GetComponent<RoaCraftingCanvas>();
            var rows = canvas == null ? null : (System.Collections.IEnumerable)typeof(RoaCraftingCanvas).GetField("_cards", Hidden).GetValue(canvas);
            if (rows == null) return false;
            foreach (object card in rows)
                if (((List<RoaCraftRecipe>)card.GetType().GetField("Variants").GetValue(card)).Any(row => row.Id == recipeId)) return true;
            return false;
        }
        object RefiningCard(string recipeId)
        {
            var canvas = bootstrap.GetComponent<RoaCraftingCanvas>();
            var rows = (System.Collections.IEnumerable)typeof(RoaCraftingCanvas).GetField("_cards", Hidden).GetValue(canvas);
            foreach (object card in rows)
            {
                var variants = (List<RoaCraftRecipe>)card.GetType().GetField("Variants").GetValue(card);
                int index = variants.FindIndex(row => row.Id == recipeId);
                if (index < 0) continue;
                var buttons = (Button[])card.GetType().GetField("TierButtons").GetValue(card);
                if (buttons != null) buttons[index].onClick.Invoke();
                captureFocus = ((Text)card.GetType().GetField("Head").GetValue(card)).transform.parent as RectTransform;
                return card;
            }
            throw new InvalidOperationException("Actual recipe card missing: " + recipeId);
        }
        IEnumerator RefiningAccess()
        {
            bootstrap.Interaction.TriggerInteract();
            yield return Wait(() => bootstrap.Interaction.CraftingOpen, "native T1 station interaction");
            Require(bootstrap.Interaction.CraftingStation == "tool_bench", "A different station opened.");
            Require(bootstrap.Interaction.CraftingPlot?["effects"]?["craftMaxTier"]?.Value<int>() == 1, "Fixture is not an actual T1 plot.");
            bool skilled = request["expectProfessionAllowed"]?.Value<bool>() == true;
            string mainId = request["recipeId"].ToString();
            yield return Wait(() => RefiningCardsReady(mainId), "actual native recipe widgets", 12);
            var observed = new JArray();
            foreach (string recipeId in new[] { mainId }.Concat(skilled ? request["blockedRecipeIds"].Values<string>() : Enumerable.Empty<string>()))
            {
                object card = RefiningCard(recipeId); yield return new WaitForSecondsRealtime(.45f);
                var recipe = (RoaCraftRecipe)card.GetType().GetField("Recipe").GetValue(card);
                var button = (Button)card.GetType().GetField("Craft").GetValue(card);
                var cost = (Text)card.GetType().GetField("Cost").GetValue(card);
                var missing = (Text)card.GetType().GetField("Missing").GetValue(card);
                Require(recipe.Id == recipeId, "Tier button did not select the native recipe.");
                bool expected = skilled && recipeId == mainId;
                Require(bootstrap.Interaction.ProfessionAllows(recipe) == skilled, "Profession gate is not independent of station access.");
                Require(RoaCraftingPlots.TierAllows(recipe) == (recipeId == mainId), "Unexpected station gate.");
                Require(button.interactable == expected, "Actual craft widget state is wrong: " + recipeId);
                Require(recipe.Fee > 0 && cost.text.Contains("комиссия:"), "Actual foreign-station fee is not visible.");
                if (!expected) Require(missing.gameObject.activeInHierarchy, "Refusal is hidden.");
                observed.Add(new JObject { ["recipeId"] = recipe.Id, ["tier"] = recipe.Tier,
                    ["requiredStationTier"] = recipe.StationTierRequirement, ["professionAllowed"] = skilled,
                    ["buttonEnabled"] = button.interactable, ["fee"] = recipe.Fee, ["costText"] = cost.text, ["missingText"] = missing.text });
                yield return Capture("refining-" + recipeId + (skilled ? "-skilled" : "-novice"));
            }
            if (skilled)
            {
                object card = RefiningCard(mainId); yield return new WaitForSecondsRealtime(.45f);
                var recipe = (RoaCraftRecipe)card.GetType().GetField("Recipe").GetValue(card);
                int before = Qty(recipe.OutputId), fee = recipe.Fee; long marks = Marks();
                ((Button)card.GetType().GetField("Craft").GetValue(card)).onClick.Invoke();
                yield return Wait(() => !bootstrap.Interaction.CraftPending && Qty(recipe.OutputId) > before, "native refine button ACK");
                Require(Marks() == marks - fee, "Displayed fee and actual account debit differ.");
                report["actualCraft"] = new JObject { ["recipeId"] = mainId, ["outputDelta"] = Qty(recipe.OutputId) - before, ["feeDebited"] = marks - Marks() };
                yield return Capture("refining-completed");
            }
            report["refiningCards"] = observed; Step("refining access", "Actual Bootstrap DTO, native station, tier widgets, fee and real button ACK; no fake client state");
        }
        IEnumerator Kitchen()
        {
            bootstrap.Interaction.TriggerInteract(); yield return Wait(() => bootstrap.Interaction.PlotBoardOpen && bootstrap.Interaction.PlotBoardPlot != null, "owned plot board");
            yield return new WaitForSecondsRealtime(.5f); var panel = bootstrap.GetComponent<RoaPlotCanvas>();
            var buttons = (Button[])typeof(RoaPlotCanvas).GetField("_buildButtons", Hidden).GetValue(panel);
            Require(buttons.Length > 6 && buttons[6].interactable, "Actual kitchen build widget disabled.");
            yield return Capture("kitchen-build"); buttons[6].onClick.Invoke();
            yield return Wait(() => bootstrap.Interaction.PlotBoardPlot?["station"]?.ToString() == "cooking_station", "server kitchen construction");
            Step("kitchen built", "actual PlotCanvas build Button -> real craftingPlotAction ACK");
            bootstrap.Interaction.PlotBoardClose(); yield return new WaitForSecondsRealtime(1);
            bootstrap.Interaction.TriggerInteract(); yield return Wait(() => bootstrap.Interaction.CraftingOpen, "new kitchen interaction");
            var recipe = RoaCraftingData.Recipes.First(row => row.Id == request["recipeId"].ToString());
            long cookingXp = (bootstrap.Socket.Session.Self?["professions"] as JArray)?.FirstOrDefault(row => row["id"]?.ToString() == "craftCooking")?["xp"]?.Value<long>() ?? 0;
            int before = Qty(recipe.OutputId); yield return Capture("kitchen-cook");
            bootstrap.Interaction.CraftRecipe(recipe); yield return Wait(() => Qty(recipe.OutputId) > before, "authoritative cooking");
            var profession = (bootstrap.Socket.Session.Self?["professions"] as JArray)?.FirstOrDefault(row => row["id"]?.ToString() == "craftCooking");
            Require(profession?["xp"]?.Value<long>() > cookingXp, "Cooking did not grant actual profession XP.");
            report["cookingProfession"] = profession?.DeepClone();
            bootstrap.Interaction.CraftingClose(); bootstrap.Inventory.ItemAction("eat", recipe.OutputId);
            yield return Wait(() => Qty(recipe.OutputId) == before && bootstrap.Socket.Session.Self?["foodBuff"] != null, "server food consumption and buff");
            Step("cook/eat", "actual Interaction.CraftRecipe and Inventory.ItemAction -> real ACKs");
        }
        IEnumerator Cache(bool replay)
        {
            yield return Request("requestWorldState", new JObject { ["reason"] = "journey-cache" });
            var rows = ack["state"]?["containers"] as JArray;
            var cache = rows?.OfType<JObject>().FirstOrDefault(row => row["defId"]?.ToString() == request["cacheId"]?.ToString());
            if (replay) { Require(cache == null, "Claimed personal cache returned after restart."); Step("cache absent", "real requestWorldState after cold restart"); yield return Capture("cache-restart"); yield break; }
            Require(cache != null, "Authored personal cache is not visible at the fixture point.");
            yield return MoveNear(() => cache, 1.5f); bootstrap.Interaction.TriggerInteract();
            yield return Wait(() => bootstrap.Interaction.LootOpen, "personal cache open");
            yield return Capture("personal-cache"); bootstrap.Interaction.TakeAllLoot();
            yield return new WaitForSecondsRealtime(.5f);
            yield return Request("requestWorldState", new JObject { ["reason"] = "journey-cache-cleared" });
            Require(!(ack["state"]?["containers"] as JArray ?? new JArray()).Any(row => row["defId"]?.ToString() == request["cacheId"]?.ToString()), "Fully claimed cache did not disappear.");
            Step("cache claimed", "actual TriggerInteract/TakeAllLoot -> real open and loot ACKs");
        }
        IEnumerator Pve()
        {
            yield return Wait(() => Actor(row => row["hostileToPlayer"]?.Value<bool>() == true) != null, "authored hostile NPC", 40);
            var enemy = Actor(row => row["hostileToPlayer"]?.Value<bool>() == true);
            string id = enemy["id"].ToString(); long before = Marks();
            float deadline = Time.realtimeSinceStartup + 60;
            while (Actor(row => row["id"]?.ToString() == id) != null)
            {
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Authoritative PvE kill");
                var snapshot = Actor(row => row["id"]?.ToString() == id);
                bootstrap.Combat.TriggerAttackAt(new Vector3(snapshot["x"].Value<float>(), 0, snapshot["z"].Value<float>()));
                yield return new WaitForSecondsRealtime(.6f);
            }
            yield return Wait(() => Marks() > before, "immediate PvE account credit");
            Step("PvE paid before pickup", "actual Combat.TriggerAttackAt -> real attack, reward and self events");
            yield return Request("requestWorldState", new JObject { ["reason"] = "journey-pve-bag" });
            foreach (JToken row in ack["state"]?["containers"] as JArray ?? new JArray())
                Require(!(row["loot"] as JArray ?? new JArray()).Any(item => item["id"]?.ToString() == "silver"), "PvE marks remain physical loot.");
            yield return Capture("pve-immediate-balance");
        }
        IEnumerator Capture(string label, bool scrollTradeLists = false)
        {
            // UI state is published before its canvas Update builds widgets.
            // Allow that real canvas frame before enumerating overlay surfaces.
            yield return new WaitForSecondsRealtime(.35f);
            // Render the actual loaded world and live UI, without replacing its
            // market/self data. Overlay conversion and layout config are restored.
            bool mapCapture = bootstrap.WorldOverview?.Uses3D == true;
            var camera = mapCapture ? bootstrap.WorldOverview.Map3D.MapCamera
                : bootstrap.CameraRig.GetComponent<Camera>() ?? Camera.main;
            Require(camera != null, "Live scene camera missing.");
            Require(!mapCapture || camera.enabled, "The actual map camera is disabled.");
            foreach (bool mobile in new[] { false, true })
            {
                int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
                var canvases = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                    .Select(canvas => (canvas, mode: canvas.renderMode, camera: canvas.worldCamera, distance: canvas.planeDistance,
                        scaler: canvas.GetComponent<CanvasScaler>(), resolution: canvas.GetComponent<CanvasScaler>()?.referenceResolution ?? Vector2.zero,
                        scaleMode: canvas.GetComponent<CanvasScaler>()?.uiScaleMode ?? CanvasScaler.ScaleMode.ConstantPixelSize,
                        screenMatch: canvas.GetComponent<CanvasScaler>()?.screenMatchMode ?? CanvasScaler.ScreenMatchMode.MatchWidthOrHeight,
                        match: canvas.GetComponent<CanvasScaler>()?.matchWidthOrHeight ?? .5f,
                        pixelsPerUnit: canvas.GetComponent<CanvasScaler>()?.referencePixelsPerUnit ?? 100f,
                        pixel: canvas.pixelPerfect)).ToArray();
                // The real map camera draws only MapLayer; the local camera's
                // mask is deliberately zero while the overview is open. Give
                // captured UI its own temporary layer instead of admitting the
                // local world's layers into the map image.
                var uiLayers = mapCapture ? new Dictionary<GameObject, int>() : null;
                void CaptureUiLayer()
                {
                    if (uiLayers == null) return;
                    foreach (var state in canvases)
                        foreach (var rect in state.canvas.GetComponentsInChildren<RectTransform>(true))
                        {
                            var node = rect.gameObject;
                            if (!uiLayers.ContainsKey(node)) uiLayers.Add(node, node.layer);
                            node.layer = 31;
                        }
                }
                var target = new RenderTexture(width, height, 24); var pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                var oldTarget = camera.targetTexture; var oldActive = RenderTexture.active;
                int oldMask = camera.cullingMask;
                Camera stableUiCamera = null;
                bool captureRestored = false;
                bool holdOnboardingPose = !mapCapture && request["stage"]?.ToString() == "onboardingFirstStep"
                    && bootstrap.CameraRig != null;
                bool followWasEnabled = bootstrap.CameraRig != null && bootstrap.CameraRig.enabled;
                try
                {
                    // Production HUD is screen-space overlay. Its temporary
                    // camera projection must not inherit a moving follow-camera
                    // between LateUpdate layout and the render submission.
                    if (holdOnboardingPose) bootstrap.CameraRig.enabled = false;
                    target.Create(); camera.targetTexture = target;
                    if (uiLayers != null)
                    {
                        CaptureUiLayer();
                        camera.cullingMask = oldMask | (1 << 31);
                    }
                    foreach (var state in canvases)
                    {
                        // Pixel-positioned actor nameplates must keep their
                        // original scale, as they do in ordinary runtime play.
                        if (state.scaleMode != CanvasScaler.ScaleMode.ConstantPixelSize)
                            RoaUiScale.Apply(state.scaler, mobile);
                        if (state.mode == RenderMode.ScreenSpaceOverlay) {
                            state.canvas.renderMode = RenderMode.ScreenSpaceCamera;
                            state.canvas.worldCamera = camera;
                            state.canvas.planeDistance = camera.nearClipPlane + .1f;
                        }
                    }
                    Canvas.ForceUpdateCanvases(); RevealCaptureFocus(); yield return null;
                    // Allow responsive contents and the late actor projection
                    // to settle in the unchanged live canvas before rendering.
                    yield return null;
                    if (scrollTradeLists)
                    {
                        var barter = bootstrap.GetComponent<RoaBarterCanvas>();
                        var tradeRoot = (GameObject)typeof(RoaBarterCanvas).GetField("_root", Hidden).GetValue(barter);
                        var lists = tradeRoot.GetComponentsInChildren<ScrollRect>(false)
                            .Where(s => s.transform.parent.name == "Player" || s.transform.parent.name == "Vendor").ToArray();
                        Require(lists.Length == 2, "Both actual trade item lists must expose scrolling.");
                        Canvas.ForceUpdateCanvases();
                        foreach (var scroll in lists)
                        {
                            Require(scroll.content.rect.height > scroll.viewport.rect.height + 1f,
                                "The actual trade list fixture does not cover offscreen rows.");
                            scroll.OnScroll(new PointerEventData(EventSystem.current) { scrollDelta = new Vector2(0f, -1000f) });
                        }
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        foreach (var scroll in lists)
                            Require(scroll.verticalNormalizedPosition < .01f, "The actual trade scroll handler did not reach the bottom rows.");
                        report[mobile ? "mobileTradeListScroll" : "desktopTradeListScroll"] = new JArray(lists.Select(s => new JObject {
                            ["column"] = s.transform.parent.name, ["position"] = s.verticalNormalizedPosition,
                            ["contentHeight"] = s.content.rect.height, ["viewportHeight"] = s.viewport.rect.height,
                            ["path"] = "Actual ScrollRect.OnScroll; no inventory/market injection" }));
                    }
                    RevealCaptureFocus();
                    CaptureUiLayer(); // Includes labels created during the settled capture frames.
                    if (mapCapture)
                    {
                        var overview = bootstrap.WorldOverview;
                        // The coroutine resumes before LateUpdate. Use the ordinary
                        // presentation pass before comparing the live warning or
                        // measuring labels whose cold anchors are budgeted per frame.
                        if (overview.TravelMode)
                        {
                            int expected = ((IDictionary<string, JObject>)typeof(RoaWorldOverviewCanvas)
                                .GetField("_travelTargets", Hidden).GetValue(overview)).Count;
                            float deadline = Time.realtimeSinceStartup + 30f;
                            int waited = 0;
                            var readiness = report["guideCaptureAnchorReadiness"] as JArray;
                            if (readiness == null) report["guideCaptureAnchorReadiness"] = readiness = new JArray();
                            var readinessRow = new JObject { ["label"] = label, ["mobileCapture"] = mobile, ["expected"] = expected };
                            readiness.Add(readinessRow);
                            while (true)
                            {
                                overview.LayoutTravelForProbe();
                                Canvas.ForceUpdateCanvases();
                                int visible = overview.GetComponentsInChildren<Button>(false)
                                    .Count(value => value.name.StartsWith("Travel:", StringComparison.Ordinal));
                                readinessRow["visible"] = visible;
                                readinessRow["waitedFrames"] = waited;
                                if (visible == expected) break;
                                Require(Time.realtimeSinceStartup < deadline, "Actual guide destination anchors did not become visible before capture.");
                                waited++;
                                yield return null;
                            }
                            // The final ordinary fit can move the camera used
                            // temporarily by this capture Canvas. Let its native
                            // pose settle before measuring or saving the picture.
                            yield return null;
                            yield return null;
                            overview.LayoutTravelForProbe();
                        }
                        CaptureUiLayer(); // Destination widgets may be created while cold anchors settle.
                        Canvas.ForceUpdateCanvases();
                        MeasureMapCaptureUi(label, mobile, width, height);
                        CaptureUiLayer();
                    }
                    if (GraphicsSettings.currentRenderPipeline != null)
                        RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                    else camera.Render();
                    RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                    MeasureOnboardingCaptureUi(label, mobile, width, height, camera);
                    if (mapCapture)
                    {
                        var colors = pixels.GetPixels32(); Color32 first = colors[0]; int different = 0;
                        for (int i = 0; i < colors.Length; i += Math.Max(1, colors.Length / 4096))
                        {
                            Color32 color = colors[i];
                            if (Math.Abs(color.r - first.r) + Math.Abs(color.g - first.g) + Math.Abs(color.b - first.b) > 10) different++;
                        }
                        Require(different > 64, "The actual world-map capture is blank; visual acceptance is unavailable.");
                    }
                    string file = Path.Combine(request["output"].ToString(), label + (mobile ? "-mobile.png" : "-desktop.png"));
                    File.WriteAllBytes(file, pixels.EncodeToPNG());
                    captures.Add(new JObject { ["file"] = file, ["width"] = width, ["height"] = height,
                        ["source"] = "actual live " + (mapCapture ? "map" : "world") + " camera and canvases; RenderTexture",
                        ["camera"] = camera.name, ["mapCameraSelected"] = mapCapture,
                        ["normalVisualCapture"] = true, ["cameraFollowHeldAtActualPose"] = holdOnboardingPose });
                    if (mapCapture && bootstrap.WorldOverview.TravelMode)
                    {
                        // The saved PNG above uses the proven world+UI render.
                        // Subsequent synthetic chrome fixtures measure geometry
                        // and event delivery, not their rendered pixels. Keep
                        // their event camera independent of the moving map,
                        // as production ScreenSpaceOverlay already is.
                        var mapCanvas = bootstrap.WorldOverview.GetComponentsInChildren<Canvas>(false)
                            .Single(value => value.name == "WorldOverviewCanvas");
                        float visualScale = mapCanvas.scaleFactor;
                        var visualDestinations = bootstrap.WorldOverview.GetComponentsInChildren<Button>(false)
                            .Where(value => value.name.StartsWith("Travel:", StringComparison.Ordinal))
                            .Select(value => value.name).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        stableUiCamera = new GameObject("OwnedGuideGeometryEventCamera").AddComponent<Camera>();
                        stableUiCamera.enabled = false;
                        stableUiCamera.transform.SetPositionAndRotation(new Vector3(0f, 0f, -10f), Quaternion.identity);
                        stableUiCamera.orthographic = true; stableUiCamera.orthographicSize = 1f;
                        stableUiCamera.nearClipPlane = .1f; stableUiCamera.farClipPlane = 100f;
                        stableUiCamera.cullingMask = 1 << 31; stableUiCamera.targetTexture = target;
                        foreach (var state in canvases)
                            if (state.mode == RenderMode.ScreenSpaceOverlay) {
                                state.canvas.worldCamera = stableUiCamera; state.canvas.planeDistance = 1f;
                            }
                        Canvas.ForceUpdateCanvases();
                        yield return null; yield return null;
                        bootstrap.WorldOverview.LayoutTravelForProbe(); Canvas.ForceUpdateCanvases();
                        var fixtureDestinations = bootstrap.WorldOverview.GetComponentsInChildren<Button>(false)
                            .Where(value => value.name.StartsWith("Travel:", StringComparison.Ordinal))
                            .Select(value => value.name).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        Require(visualDestinations.SequenceEqual(fixtureDestinations)
                            && Mathf.Abs(mapCanvas.scaleFactor - visualScale) < .00001f
                            && Mathf.Abs(((RectTransform)mapCanvas.transform).rect.width * visualScale - width) <= 1f
                            && Mathf.Abs(((RectTransform)mapCanvas.transform).rect.height * visualScale - height) <= 1f,
                            "Synthetic fixture changed the visual capture's destination set or physical scale.");
                        var evidence = report["guideChromeFit"] as JArray;
                        if (evidence == null) report["guideChromeFit"] = evidence = new JArray();
                        RoaTravelChromeFitProbe.Run(bootstrap.WorldOverview, bootstrap.ShiftAndDetector,
                            label + (mobile ? "-mobile" : "-desktop"), evidence);
                    }
                }
                finally
                {
                    try
                    {
                        foreach (var state in canvases)
                        {
                            if (state.canvas == null) continue;
                            state.canvas.renderMode = state.mode; state.canvas.worldCamera = state.camera; state.canvas.planeDistance = state.distance; state.canvas.pixelPerfect = state.pixel;
                            if (state.scaler != null) {
                                state.scaler.referenceResolution = state.resolution; state.scaler.uiScaleMode = state.scaleMode;
                                state.scaler.screenMatchMode = state.screenMatch; state.scaler.matchWidthOrHeight = state.match;
                                state.scaler.referencePixelsPerUnit = state.pixelsPerUnit;
                            }
                        }
                    }
                    finally
                    {
                        try { if (uiLayers != null) foreach (var state in uiLayers) if (state.Key != null) state.Key.layer = state.Value; }
                        finally
                        {
                            if (stableUiCamera != null)
                            {
                                stableUiCamera.gameObject.SetActive(false);
                                UnityEngine.Object.Destroy(stableUiCamera.gameObject);
                            }
                            if (camera != null) { camera.cullingMask = oldMask; camera.targetTexture = oldTarget; }
                            if (holdOnboardingPose && bootstrap.CameraRig != null)
                                bootstrap.CameraRig.enabled = followWasEnabled;
                            RenderTexture.active = oldActive;
                            if (target != null) { target.Release(); UnityEngine.Object.Destroy(target); }
                            if (pixels != null) UnityEngine.Object.Destroy(pixels);
                            captureRestored = (camera == null || camera.cullingMask == oldMask && camera.targetTexture == oldTarget)
                                && (!holdOnboardingPose || bootstrap.CameraRig == null || bootstrap.CameraRig.enabled == followWasEnabled)
                                && (uiLayers == null || uiLayers.All(state => state.Key == null || state.Key.layer == state.Value))
                                && (stableUiCamera == null || !stableUiCamera.gameObject.activeSelf)
                                && canvases.All(state => state.canvas == null || state.canvas.renderMode == state.mode
                                    && state.canvas.worldCamera == state.camera && state.canvas.planeDistance == state.distance
                                    && state.canvas.pixelPerfect == state.pixel && (state.scaler == null
                                    || state.scaler.referenceResolution == state.resolution && state.scaler.uiScaleMode == state.scaleMode
                                    && state.scaler.screenMatchMode == state.screenMatch && state.scaler.matchWidthOrHeight == state.match
                                    && state.scaler.referencePixelsPerUnit == state.pixelsPerUnit));
                            var restorations = report["captureRestorations"] as JArray;
                            if (restorations == null) report["captureRestorations"] = restorations = new JArray();
                            restorations.Add(new JObject { ["label"] = label, ["width"] = width, ["height"] = height,
                                ["survivingCameraAndUiLayersRestored"] = captureRestored, ["cameraSurvived"] = camera != null,
                                ["canvasBindingsAndScalerRestored"] = captureRestored,
                                ["ownedGeometryCameraRetired"] = stableUiCamera == null || !stableUiCamera.gameObject.activeSelf });
                            Require(captureRestored, "The capture did not restore the actual camera/UI layers.");
                        }
                    }
                }
                ((JObject)captures.Last)["cameraAndUiLayersRestored"] = captureRestored;
            }
        }

        // Read the actual settled widgets, not the production layout formulas. Called only for real map-camera captures.
        void MeasureMapCaptureUi(string label, bool mobile, int width, int height)
        {
            var measurements = report["mapUiMeasurements"] as JArray;
            if (measurements == null) report["mapUiMeasurements"] = measurements = new JArray();
            var observed = new JObject { ["label"] = label, ["mobileCapture"] = mobile,
                ["captureWidth"] = width, ["captureHeight"] = height,
                ["source"] = "Actual active Text/Button/RectTransform/Canvas values after settled frames; no layout-formula oracle" };
            measurements.Add(observed); // Preserve failing measurements in the normal journey error report too.
            var overview = bootstrap.WorldOverview;
            Require(overview != null && overview.Uses3D && overview.IsOpen, "Actual 3D map UI is not open during capture.");
            var mapCanvas = overview.GetComponentsInChildren<Canvas>(false)
                .SingleOrDefault(value => value.name == "WorldOverviewCanvas");
            Require(mapCanvas != null && mapCanvas.isActiveAndEnabled, "Actual world-map canvas is not active.");
            var canvasRect = (RectTransform)mapCanvas.transform;
            float scale = mapCanvas.scaleFactor;
            Require(scale > 0f, "Actual world-map canvas scale is invalid.");
            observed["canvasScale"] = scale;
            observed["canvasPhysicalWidth"] = canvasRect.rect.width * scale;
            observed["canvasPhysicalHeight"] = canvasRect.rect.height * scale;
            var mobileHud = bootstrap.GetComponent<RoaMobileControlsCanvas>();
            observed["mobileGameplayHudVisible"] = mobileHud != null && mobileHud.Visible;
            Require(mobileHud == null || !mobileHud.Visible, "Mobile gameplay controls remain visible over the full world map.");
            Require(Mathf.Abs(canvasRect.rect.width * scale - width) <= 1f
                && Mathf.Abs(canvasRect.rect.height * scale - height) <= 1f,
                "Actual map canvas physical bounds differ from the capture viewport.");
            var view = mapCanvas.transform.Find("WorldOverview/View3D");
            Require(view != null && view.gameObject.activeInHierarchy, "Actual world-map3D UI view is not active.");
            var texts = new JArray(); observed["text"] = texts;
            void MeasureText(string path, float minimum, bool mustFit)
            {
                var widget = view.Find(path)?.GetComponent<Text>();
                Require(widget != null && widget.isActiveAndEnabled, "Actual map text is missing or hidden: " + path);
                float renderedFont = widget.resizeTextForBestFit ? widget.cachedTextGenerator.fontSizeUsedForBestFit : widget.fontSize;
                float physicalFont = renderedFont * scale;
                float preferred = widget.preferredHeight;
                float actual = widget.rectTransform.rect.height;
                bool fits = preferred <= actual + 0.01f;
                texts.Add(new JObject { ["path"] = path, ["characters"] = widget.text?.Length ?? 0,
                    ["physicalFontPixels"] = physicalFont, ["preferredPhysicalHeight"] = preferred * scale,
                    ["actualPhysicalHeight"] = actual * scale, ["fullTextFitsHeight"] = fits });
                Require(physicalFont + 0.01f >= minimum, "Actual map text is below the physical font minimum: " + path + " = " + physicalFont);
                if (mustFit) Require(fits, "Actual map text does not fit its height: " + path + " preferred=" + preferred + " actual=" + actual);
            }
            MeasureText("Bottom/Legend", 14f, true);
            MeasureText("Bottom/Controls", 14f, true);
            MeasureText("Top/Subtitle", 12f, false);

            var buttons = new JArray(); observed["buttons"] = buttons;
            foreach (string path in new[] { "Top/FocusPlayer", "Top/Close" })
            {
                var button = view.Find(path)?.GetComponent<Button>();
                Require(button != null && button.isActiveAndEnabled && button.interactable, "Actual map action is unavailable: " + path);
                var rect = (RectTransform)button.transform;
                var corners = new Vector3[4]; rect.GetWorldCorners(corners);
                Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                foreach (Vector3 corner in corners)
                {
                    Vector3 local = canvasRect.InverseTransformPoint(corner);
                    min = Vector2.Min(min, new Vector2(local.x, local.y));
                    max = Vector2.Max(max, new Vector2(local.x, local.y));
                }
                float physicalHeight = (max.y - min.y) * scale;
                bool inside = min.x >= canvasRect.rect.xMin - 0.01f && min.y >= canvasRect.rect.yMin - 0.01f
                    && max.x <= canvasRect.rect.xMax + 0.01f && max.y <= canvasRect.rect.yMax + 0.01f;
                buttons.Add(new JObject { ["path"] = path, ["physicalHeight"] = physicalHeight,
                    ["physicalWidth"] = (max.x - min.x) * scale, ["insideCanvas"] = inside,
                    ["physicalLeft"] = (min.x - canvasRect.rect.xMin) * scale,
                    ["physicalBottom"] = (min.y - canvasRect.rect.yMin) * scale });
                Require(physicalHeight + 0.01f >= 44f, "Actual map action is below44 physical pixels high: " + path);
                Require((max.x - min.x) * scale + 0.01f >= 44f, "Actual map action is below44 physical pixels wide: " + path);
                Require(inside, "Actual map action extends outside the current canvas: " + path);
            }
            var source = bootstrap.ShiftAndDetector;
            bool expectedWarning = source != null && !string.IsNullOrEmpty(source.WarningText);
            observed["liveSourceHasWarning"] = expectedWarning;
            observed["mirrorsLiveWarning"] = overview.PresentsShiftWarning;
            Require(overview.PresentsShiftWarning == expectedWarning, "Actual map warning presence differs from its live source.");
            if (expectedWarning)
            {
                Require(source != null, "Actual shift-warning source is missing.");
                var warning = view.Find("ShiftWarning/Text")?.GetComponent<Text>();
                Require(warning != null && warning.isActiveAndEnabled, "Actual mirrored map warning text is missing.");
                var sourceCanvas = source.GetComponentsInChildren<Canvas>(true)
                    .SingleOrDefault(value => value.name == "KromkaShiftCanvas");
                bool sameText = warning.text == source.WarningText;
                bool originalDisabled = sourceCanvas != null && !sourceCanvas.enabled;
                observed["warning"] = new JObject { ["text"] = warning.text, ["matchesLiveSource"] = sameText,
                    ["liveSourceText"] = source.WarningText,
                    ["originalWarningCanvasDisabled"] = originalDisabled };
                MeasureText("ShiftWarning/Text", 14f, true);
                Require(sameText, "Actual map warning differs from its live shift-warning source.");
                Require(originalDisabled, "Actual source warning canvas is still enabled behind the map.");
            }
            observed["status"] = "PASS";
        }

        void RevealCaptureFocus()
        {
            if (!string.IsNullOrEmpty(captureFocusTitle))
            {
                Text title = bootstrap.PipboyCanvas.GetComponentsInChildren<Text>(false)
                    .FirstOrDefault(row => row.name == "Title" && row.text == captureFocusTitle);
                captureFocus = title?.transform.parent as RectTransform;
                Require(captureFocus != null, "Current module card is not present in the live clan view.");
            }
            if (captureFocus == null) return;
            ScrollRect scroll = captureFocus.GetComponentInParent<ScrollRect>();
            if (scroll?.content == null) return;
            RectTransform viewport = scroll.viewport ?? (RectTransform)scroll.transform;
            float overflow = scroll.content.rect.height - viewport.rect.height;
            if (overflow <= 0) return;
            Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.content, captureFocus);
            float top = -bounds.max.y;
            scroll.StopMovement();
            scroll.verticalNormalizedPosition = 1f - Mathf.Clamp01((top - viewport.rect.height * .12f) / overflow);
            Canvas.ForceUpdateCanvases();
        }
    }
}
#endif
