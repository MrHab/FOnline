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
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Opt-in actual Play Mode contract check. It never starts a game Bootstrap,
    // account, socket or server. The mobile variant is explicit platform simulation.
    [InitializeOnLoad]
    public static class RoaPreparedGroundPlayProbe
    {
        const string Key = "Roa.PreparedGroundPlayProbe";
        internal const string LocationScene = "Assets/Scenes/Kromka/Locations/settlement.unity";
        internal const string Receipt = "Assets/Art/Kromka/PreparedGround/settlement/paint-receipt.json";
        const string Wasteland = "Assets/Scenes/Wasteland.unity";
        internal static string Project => Directory.GetParent(Application.dataPath).FullName;
        internal static string Full(string relative) => Path.GetFullPath(Path.Combine(Project, relative));
        internal static string Output => SessionState.GetString(Key + ".output", "");
        internal static string RunId => SessionState.GetString(Key + ".runId", "");
        static readonly string[] Variables = { "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN", "ROA_UNITY_PASSWORD", "ROA_UNITY_FORCE_MOBILE", "ROA_SURFACE_PREVIEW_INPUT" };
        static CatalogScope catalogs;
        static bool finishing;
        static RoaPreparedGroundPlayProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += Changed;
            EditorApplication.update += Watchdog;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
        }
        internal static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        internal static string Hash(byte[] data) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }
        internal static string FileHash(string path) { using (var stream = File.OpenRead(path)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        internal static void Write(string name, JObject data) { File.WriteAllText(Path.Combine(Output, name), data.ToString(Formatting.Indented)); }
        [MenuItem("Realm of Ashes/Checks/Prepared Klyuchi ground actual Play variants")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !SessionState.GetBool(Key, false), "A Play session or owned probe is already active");
            Need(!EditorApplication.isCompiling && !EditorApplication.isUpdating, "Import/compilation is active");
            Need(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == Wasteland && !SceneManager.GetActiveScene().isDirty, "One clean saved Wasteland scene is required; no scene was changed");
            foreach (string other in new[] { "Roa.ConnectedEconomyJourney", "RoaWorldMapOpeningProbe", "Roa.AuctionMarketProbe", "roa.mechanics.visual-probe" })
                Need(!SessionState.GetBool(other, false), "Another Editor probe is active: " + other);
            Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")), "A surface authoring preview override is active");
            Need(File.Exists(Full(Receipt)), "Bake and ValidateFresh must precede this probe");
            RoaPreparedSettlementGroundBaker.ValidateFresh();
            Need(AssetDatabase.LoadAssetAtPath<SceneAsset>(LocationScene) != null, "Saved location scene is absent");
            string runId = "run_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string output = Full("Library/PreparedGroundProbe/" + runId); Directory.CreateDirectory(output);
            var environment = new JObject(); foreach (string name in Variables) environment[name] = Environment.GetEnvironmentVariable(name);
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var snapshot = new JObject {
                ["schema"] = "roa.preparedGroundPlayRestore.v1", ["runId"] = runId, ["at"] = DateTime.UtcNow.ToString("o"),
                ["savedActiveScene"] = Wasteland, ["sceneSHA256"] = FileHash(Full(Wasteland)),
                ["playModeStartScene"] = AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene),
                ["environment"] = environment, ["preferences"] = SnapshotPrefs(), ["quality"] = QualitySettings.GetQualityLevel(),
                ["vSyncCount"] = QualitySettings.vSyncCount, ["targetFrameRate"] = Application.targetFrameRate,
                ["pipelinePath"] = pipeline == null ? "" : AssetDatabase.GetAssetPath(pipeline),
                ["renderScale"] = pipeline == null ? JValue.CreateNull() : (JToken)pipeline.renderScale,
                ["enterPlayModeOptionsEnabled"] = EditorSettings.enterPlayModeOptionsEnabled,
                ["enterPlayModeOptions"] = (int)EditorSettings.enterPlayModeOptions,
                ["assets"] = AssetHashes(), ["scope"] = "No environment/preferences/quality/catalog settings are intentionally changed. Normal project Play preparation is retained." };
            // Durable recovery exists BEFORE any scene or Play state is changed.
            File.WriteAllText(Path.Combine(output, "restore-snapshot.json"), snapshot.ToString(Formatting.Indented));
            File.WriteAllText(Path.Combine(output, "request.json"), new JObject { ["schema"] = "roa.preparedGroundPlayRequest.v1", ["runId"] = runId,
                ["output"] = output, ["locationScene"] = LocationScene, ["sceneLoadDeadlineSeconds"] = 60, ["overallDeadlineSeconds"] = 120,
                ["platforms"] = new JArray("desktop", "mobile-simulated"), ["serverUsed"] = false }.ToString(Formatting.Indented));
            SessionState.SetString(Key + ".output", output); SessionState.SetString(Key + ".runId", runId);
            SessionState.SetFloat(Key + ".deadline", (float)EditorApplication.timeSinceStartup + 120f);
            SessionState.SetBool(Key, true); finishing = false;
            try
            {
                catalogs = new CatalogScope();
                Write("status.json", new JObject { ["status"] = "ENTERING_PLAY", ["runId"] = runId });
                File.WriteAllText(Full("Library/prepared-ground-probe-latest.json"), new JObject { ["runId"] = runId, ["output"] = output }.ToString());
                // An unsaved EMPTY entry scene avoids every Wasteland game object.
                // Its creation discards only the already checked clean scene state.
                EditorSceneManager.playModeStartScene = null;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Need(SceneManager.GetActiveScene().GetRootGameObjects().Length == 0, "Owned entry scene is not empty");
                EditorApplication.isPlaying = true;
            }
            catch (Exception error) { Finish(error, new JObject()); }
        }
        static JObject AssetHashes()
        {
            var paths = new HashSet<string>(StringComparer.Ordinal) { Wasteland, LocationScene, Receipt,
                "Assets/Scripts/World/RoaPreparedGroundSurface.cs", "Assets/Scripts/World/RoaLocalTerrain.cs",
                "Assets/Editor/RoaPreparedGroundPlayProbe.cs", "../data/locations/settlement.json" };
            string folder = Full("Assets/Art/Kromka/PreparedGround/settlement");
            if (Directory.Exists(folder)) foreach (string path in Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly))
                paths.Add(path.Substring(Project.Length + 1).Replace('\\', '/'));
            foreach (string path in new[] { "Assets/Resources/RealmOfAshes/RuntimeSectors/index.json", "Assets/Resources/RealmOfAshes/RuntimeSectors/settlement.json" })
                if (File.Exists(Full(path))) paths.Add(path);
            var result = new JObject(); foreach (string path in paths.OrderBy(x => x, StringComparer.Ordinal))
            { Need(File.Exists(Full(path)), "Probe source/asset absent: " + path); result[path] = FileHash(Full(path)); }
            return result;
        }
        static JObject SnapshotPrefs()
        {
            var result = new JObject();
            foreach (string key in new[] { "roa.deviceId", "roa.craft.useFocus", "roa.firstRunCoach.v1", "roa.cameraDistance.v4" })
                result[key] = new JObject { ["present"] = PlayerPrefs.HasKey(key), ["value"] = key == "roa.deviceId" ? (JToken)PlayerPrefs.GetString(key)
                    : key == "roa.cameraDistance.v4" ? (JToken)PlayerPrefs.GetFloat(key) : PlayerPrefs.GetInt(key) };
            return result;
        }
        static bool PrefsEqual(JObject expected)
        {
            foreach (var p in expected.Properties())
            {
                bool present = p.Value["present"].Value<bool>(); if (PlayerPrefs.HasKey(p.Name) != present) return false; if (!present) continue;
                if (p.Name == "roa.deviceId") { if (PlayerPrefs.GetString(p.Name) != p.Value["value"].Value<string>()) return false; }
                else if (p.Name == "roa.cameraDistance.v4") { if (BitConverter.SingleToInt32Bits(PlayerPrefs.GetFloat(p.Name)) != BitConverter.SingleToInt32Bits(p.Value["value"].Value<float>())) return false; }
                else if (PlayerPrefs.GetInt(p.Name) != p.Value["value"].Value<int>()) return false;
            }
            return true;
        }
        static void Changed(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.delayCall += () => {
                if (SessionState.GetBool(Key, false) && !finishing && EditorApplication.isPlaying)
                    new GameObject("Owned prepared ground Play driver").AddComponent<RoaPreparedGroundPlayDriver>().Begin(); };
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                if (!string.IsNullOrEmpty(Output) && !File.Exists(Path.Combine(Output, "report.json")))
                    Write("report.json", new JObject { ["runId"] = RunId, ["status"] = "FAIL", ["error"] = "Owned Play session ended before the actual variant checks completed", ["at"] = DateTime.UtcNow.ToString("o") });
                Restore();
            }
        }
        static void BeforeReload()
        {
            if (SessionState.GetBool(Key, false) && EditorApplication.isPlaying)
                Finish(new InvalidOperationException("Unexpected script reload during owned actual Play probe"), new JObject());
        }
        static void Watchdog()
        {
            if (!SessionState.GetBool(Key, false) || finishing) return;
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + ".deadline", 0))
                Finish(new TimeoutException("Owned prepared-ground actual Play probe exceeded 120 seconds"), new JObject());
        }
        internal static void Finish(Exception error, JObject report)
        {
            if (!SessionState.GetBool(Key, false) || finishing) return; finishing = true;
            report["runId"] = RunId; report["status"] = error == null ? "PASS_ACTUAL_PLAY_PREPARED_GROUND_BOTH_EXPLICIT_PLATFORM_VARIANTS" : "FAIL";
            report["at"] = DateTime.UtcNow.ToString("o"); if (error != null) report["error"] = error.ToString();
            report["scope"] = "Actual Editor Play Mode and saved additive settlement; desktop/mobile material selection explicitly simulated. No connected gameplay, rendered desktop/mobile UI, mobile hardware or WebGL claim.";
            Write("report.json", report);
            if (EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying = false; else Restore();
        }
        static void Restore()
        {
            string output = Output; if (string.IsNullOrEmpty(output)) return;
            var restored = new JObject { ["runId"] = RunId, ["at"] = DateTime.UtcNow.ToString("o") };
            try
            {
                var before = JObject.Parse(File.ReadAllText(Path.Combine(output, "restore-snapshot.json")));
                bool catalogsAvailable = catalogs != null;
                if (catalogs != null)
                {
                    try { catalogs.Dispose(); restored["catalogCachesRestored"] = catalogs.Matches(); }
                    catch (Exception error) { restored["catalogCachesRestored"] = false; restored["catalogRestoreError"] = error.ToString(); }
                    finally { catalogs = null; }
                }
                else { restored["catalogCachesRestored"] = JValue.CreateNull(); restored["catalogRestorationLimit"] = "Managed domain was reloaded; original in-memory cache references no longer exist. Asset bytes are still checked."; }
                restored["catalogSnapshotSurvived"] = catalogsAvailable;
                var environment = (JObject)before["environment"];
                restored["environmentUnchanged"] = environment.Properties().All(p => Environment.GetEnvironmentVariable(p.Name) == (p.Value.Type == JTokenType.Null ? null : p.Value.Value<string>()));
                restored["preferencesUnchanged"] = PrefsEqual((JObject)before["preferences"]);
                restored["qualityUnchanged"] = QualitySettings.GetQualityLevel() == before["quality"].Value<int>()
                    && QualitySettings.vSyncCount == before["vSyncCount"].Value<int>() && Application.targetFrameRate == before["targetFrameRate"].Value<int>();
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                restored["renderScaleUnchanged"] = (pipeline == null ? "" : AssetDatabase.GetAssetPath(pipeline)) == before["pipelinePath"].Value<string>()
                    && (pipeline == null ? before["renderScale"].Type == JTokenType.Null : BitConverter.SingleToInt32Bits(pipeline.renderScale) == BitConverter.SingleToInt32Bits(before["renderScale"].Value<float>()));
                restored["assetsUnchanged"] = ((JObject)before["assets"]).Properties().All(p => File.Exists(Full(p.Name)) && FileHash(Full(p.Name)) == p.Value.Value<string>());
                // Restore only the state deliberately changed by this probe.
                string start = before["playModeStartScene"].Value<string>();
                EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(start) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(start);
                EditorSceneManager.OpenScene(before["savedActiveScene"].Value<string>(), OpenSceneMode.Single);
                restored["scene"] = SceneManager.GetActiveScene().path; restored["sceneDirty"] = SceneManager.GetActiveScene().isDirty;
                restored["sceneSetupRestored"] = SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == Wasteland && !SceneManager.GetActiveScene().isDirty;
                restored["savedWastelandBytesUnchanged"] = FileHash(Full(Wasteland)) == before["sceneSHA256"].Value<string>();
                restored["playModeStartSceneRestored"] = AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene) == start;
                restored["playModeOptionsUnchanged"] = EditorSettings.enterPlayModeOptionsEnabled == before["enterPlayModeOptionsEnabled"].Value<bool>()
                    && (int)EditorSettings.enterPlayModeOptions == before["enterPlayModeOptions"].Value<int>();
                restored["status"] = restored["sceneDirty"].Value<bool>() == false
                    && restored.Properties().Where(p => p.Name != "sceneDirty" && p.Value.Type == JTokenType.Boolean).All(p => p.Value.Value<bool>()) ? "RESTORED" : "RESTORATION_REQUIRES_REVIEW";
            }
            catch (Exception error) { restored["status"] = "RESTORATION_FAILED"; restored["error"] = error.ToString(); }
            finally
            {
                File.WriteAllText(Path.Combine(output, "restored.json"), restored.ToString(Formatting.Indented));
                SessionState.SetBool(Key, false); SessionState.EraseString(Key + ".output"); SessionState.EraseString(Key + ".runId");
                finishing = false;
            }
        }
        // The project currently disables domain reload. Preserve catalog/cache
        // contents around normal Play preparation without injecting a profile.
        sealed class CatalogScope : IDisposable
        {
            readonly List<Action> restore = new List<Action>(); readonly List<Func<bool>> matches = new List<Func<bool>>();
            public CatalogScope()
            {
                foreach (Type type in new[] { typeof(RoaSectorSurface), typeof(RoaRoadPresentation), typeof(RoaRoomSurface), typeof(RoaGroundTextures), typeof(RoaStvorShoreSand), typeof(RoaSurfaceCellPatches), typeof(RoaDamGroundExcavation) })
                    foreach (var f in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (f.IsLiteral || typeof(Object).IsAssignableFrom(f.FieldType)) continue;
                        object prior = f.GetValue(null);
                        if (prior is IDictionary dictionary) CaptureDictionary(dictionary);
                        else if (prior is HashSet<string> set) { var values = set.ToArray(); restore.Add(() => { set.Clear(); foreach (string x in values) set.Add(x); }); matches.Add(() => set.SetEquals(values)); }
                        else if (prior is RoaRuntimeSectorCatalog catalog)
                            foreach (var nested in typeof(RoaRuntimeSectorCatalog).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)) if (nested.GetValue(catalog) is IDictionary data) CaptureDictionary(data);
                        if (!f.IsInitOnly) { restore.Add(() => f.SetValue(null, prior)); matches.Add(() => ReferenceEquals(f.GetValue(null), prior) || Equals(f.GetValue(null), prior)); }
                    }
            }
            void CaptureDictionary(IDictionary data)
            {
                var rows = new List<DictionaryEntry>(); foreach (DictionaryEntry row in data) rows.Add(row);
                restore.Add(() => { data.Clear(); foreach (var row in rows) data.Add(row.Key, row.Value); });
                matches.Add(() => data.Count == rows.Count && rows.All(row => data.Contains(row.Key) && (ReferenceEquals(data[row.Key], row.Value) || Equals(data[row.Key], row.Value))));
            }
            public void Dispose() { for (int i = restore.Count - 1; i >= 0; i--) restore[i](); }
            public bool Matches() => matches.All(check => check());
        }
    }

    public sealed class RoaPreparedGroundPlayDriver : MonoBehaviour
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly string[] Maps = { "_BaseMap", "_SurfaceMask", "_RiverBankMask" };
        JObject report = new JObject { ["variants"] = new JArray() };
        public void Begin() { StartCoroutine(Guard()); }
        IEnumerator Guard()
        {
            var stack = new Stack<IEnumerator>(); stack.Push(Audit()); Exception error = null;
            while (stack.Count != 0)
            {
                bool moved = false; object current = null;
                try { moved = stack.Peek().MoveNext(); if (moved) current = stack.Peek().Current; } catch (Exception ex) { error = ex; break; }
                if (!moved) { stack.Pop(); continue; }
                if (current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current;
            }
            while (stack.Count != 0) try { (stack.Pop() as IDisposable)?.Dispose(); } catch (Exception cleanup) { if (error == null) error = cleanup; }
            RoaPreparedGroundPlayProbe.Finish(error, report);
        }
        static void Need(bool value, string message) => RoaPreparedGroundPlayProbe.Need(value, message);
        static T Private<T>(object owner, string name) { var field = owner.GetType().GetField(name, Hidden); Need(field != null, "Runtime contract field absent: " + name); return (T)field.GetValue(owner); }
        static byte[] Bytes(Texture2D texture)
        {
            Need(texture != null && texture.isReadable, "Prepared producer map must retain exact readable RGBA evidence");
            Color32[] pixels = texture.GetPixels32(); var bytes = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++) { int j = i * 4; bytes[j] = pixels[i].r; bytes[j + 1] = pixels[i].g; bytes[j + 2] = pixels[i].b; bytes[j + 3] = pixels[i].a; } return bytes;
        }
        static void Equal(byte[] left, byte[] right, string description) { Need(left.Length == right.Length, description + " byte length"); for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) throw new InvalidOperationException(description + " RGBA byte " + i); }
        IEnumerator Audit()
        {
            Need(Application.isPlaying, "The test must run in actual Play Mode");
            Need(Object.FindObjectsByType<RoaGameBootstrap>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == 0, "Empty entry unexpectedly started game/auth Bootstrap");
            Need(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().GetRootGameObjects().All(x => x == gameObject), "Owned entry contains unexpected objects");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            AsyncOperation load = EditorSceneManager.LoadSceneAsyncInPlayMode(RoaPreparedGroundPlayProbe.LocationScene, new LoadSceneParameters(LoadSceneMode.Additive));
            Need(load != null, "Saved additive scene loading did not start"); float deadline = Time.realtimeSinceStartup + 60;
            while (!load.isDone) { Need(Time.realtimeSinceStartup <= deadline, "Saved additive scene exceeded 60 seconds"); yield return null; }
            watch.Stop(); report["sceneLoadMilliseconds"] = watch.Elapsed.TotalMilliseconds;
            Scene scene = SceneManager.GetSceneByPath(RoaPreparedGroundPlayProbe.LocationScene); Need(scene.IsValid() && scene.isLoaded, "Saved scene did not load");
            Need(Object.FindObjectsByType<RoaGameBootstrap>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == 0, "Saved location unexpectedly contains a game Bootstrap");
            var location = scene.GetRootGameObjects().SelectMany(x => x.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single(x => x.LocationId == "settlement");
            Renderer ground = location.GroundRenderer; Need(ground != null, "Saved ground renderer is absent");
            var definition = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(RoaPreparedGroundPlayProbe.Full("../data/locations/settlement.json")));
            var binding = ground.GetComponent<RoaPreparedGroundSurface>(); Need(binding != null, "Saved binding component is absent");
            var receipt = JObject.Parse(File.ReadAllText(RoaPreparedGroundPlayProbe.Full(RoaPreparedGroundPlayProbe.Receipt)));
            Need(receipt["status"]?.Value<string>() == "SAVED_RELOADED_EQUIVALENT", "Baker receipt is not accepted");
            string physical = Physical(location); report["physicalBeforeSHA256"] = physical;
            report["physicalScope"] = "Actual ground renderer and descendant mesh/collider nodes; authored walk-floor and terrain surface nodes; their complete ancestor TRS chain. Animated NPC previews and unrelated props are outside this runtime physical comparison; the Baker owns full saved-scene acceptance.";
            foreach (bool mobile in new[] { false, true }) yield return Variant(location, definition, binding, receipt, mobile, physical);
            report["negativeBindings"] = NegativeBindings(binding, definition);
            Need(Physical(location) == physical, "Probe changed saved scene mesh/collider/TRS state");
            foreach (Material persistent in new[] { binding.DesktopMaterial, binding.MobileMaterial })
            {
                Need(persistent != null && AssetDatabase.Contains(persistent), "A persistent variant material was destroyed");
                foreach (string property in Maps) Need(persistent.GetTexture(property) != null && AssetDatabase.Contains(persistent.GetTexture(property)), "A persistent variant map was destroyed");
            }
            report["physicalAfterSHA256"] = physical; report["gameBootstrapAbsent"] = true; report["actualPlayMode"] = Application.isPlaying;
            AsyncOperation unload = SceneManager.UnloadSceneAsync(scene); if (unload != null) yield return unload;
        }
        IEnumerator Variant(RoaUnityLocationScene location, LocationDefinition definition, RoaPreparedGroundSurface binding, JObject receipt, bool mobile, string physical)
        {
            Renderer target = location.GroundRenderer; string label = mobile ? "mobile" : "desktop"; int expectedSize = mobile ? 512 : 1024;
            Need(binding.TrySelect(definition, mobile, out Material source, out int expectedPaths), "Saved binding rejected " + label);
            Need(source == (mobile ? binding.MobileMaterial : binding.DesktopMaterial) && AssetDatabase.Contains(source), "Selected variant is not its persistent material");
            JObject baked = ((JArray)receipt["variants"]).OfType<JObject>().Single(x => x["label"].Value<string>() == label);
            Need(expectedPaths == baked["pathConnections"].Value<int>() && baked["size"].Value<int>() == expectedSize, "Receipt/binding variant mismatch");
            var mapRefs = Maps.ToDictionary(x => x, x => source.GetTexture(x) as Texture2D); var raw = Maps.ToDictionary(x => x, x => Bytes(mapRefs[x]));
            foreach (string property in Maps) Need(mapRefs[property] != null && AssetDatabase.Contains(mapRefs[property]) && mapRefs[property].width == expectedSize && mapRefs[property].height == expectedSize, "Persistent variant map size mismatch " + property);
            string[] keywords = source.shaderKeywords.OrderBy(x => x, StringComparer.Ordinal).ToArray(); Vector4 mean = source.GetVector("_MacroMean");
            var renderers = location.GetComponentsInChildren<Renderer>(true).ToDictionary(x => x, x => x.sharedMaterials);
            var host = new GameObject("Owned " + label + " prepared surface painter"); SceneManager.MoveGameObjectToScene(host, gameObject.scene);
            RoaLocalTerrain painter = null; Material clone = null; Texture2D maskCopy = null;
            try
            {
                painter = host.AddComponent<RoaLocalTerrain>(); var overrideField = typeof(RoaLocalTerrain).GetField("_editorSurfaceMobile", Hidden);
                Need(overrideField != null && overrideField.FieldType == typeof(bool?), "Explicit Editor platform override is absent"); overrideField.SetValue(painter, (bool?)mobile);
                var selector = typeof(RoaLocalTerrain).GetMethod("TryPreparedSource", BindingFlags.Static | BindingFlags.NonPublic);
                Need(selector != null, "Prepared source selector is absent"); object[] args = { definition, target, mobile, null, 0 };
                Need((bool)selector.Invoke(null, args) && ReferenceEquals(args[3], source) && (int)args[4] == expectedPaths, "Actual runtime selector rejected the positive binding; no expensive fallback was invoked");
                var timer = System.Diagnostics.Stopwatch.StartNew(); painter.InitializeAuthoredSurface(definition, new JArray(new JArray(0, 5), new JArray(3, 4)), target); timer.Stop();
                clone = Private<Material>(painter, "_material"); maskCopy = painter.SurfaceMaskTexture;
                Need(painter.UsesPreparedSurface && painter.AlbedoTextureSize == expectedSize, "Actual InitializeAuthoredSurface did not reuse the selected prepared variant");
                Need(clone != null && !AssetDatabase.Contains(clone) && clone != source && target.sharedMaterial == clone, "Runtime material clone ownership failed");
                Need(Private<Texture2D>(painter, "_albedo") == mapRefs["_BaseMap"] && clone.GetTexture("_BaseMap") == mapRefs["_BaseMap"], "Base map was copied or replaced instead of borrowed");
                foreach (string property in Maps) Need(clone.GetTexture(property) == mapRefs[property], "Clone replaced borrowed map " + property);
                Need(maskCopy != null && maskCopy != mapRefs["_SurfaceMask"] && !AssetDatabase.Contains(maskCopy) && !maskCopy.isDataSRGB, "Footprint surface mask must be an owned linear copy");
                Need(Private<Texture2D>(painter, "_microDetail") == null && Private<Texture2D>(painter, "_riverBankMask") == null, "Prepared variant unnecessarily generated owned microdetail or river-bank textures");
                Equal(raw["_SurfaceMask"], Bytes(maskCopy), "Full prepared CPU surface mask");
                Need(clone.IsKeywordEnabled(RoaGroundTextures.LiteKeyword) == mobile && clone.GetVector("_MacroMean").Equals(mean), "Runtime keyword or MacroMean changed incorrectly");
                Need(painter.PathConnectionCount == expectedPaths && painter.AuthoritativeMapWidth == 2 && painter.AuthoritativeMapDepth == 2, "Prepared route count or initial authoritative dimensions failed");
                // The normal Edit-mode producer recorded these flags before any
                // metadata was configured. Do not derive this oracle from painter.
                Need(baked["legacyMirrorX"]?.Type == JTokenType.Boolean && baked["legacyMirrorZ"]?.Type == JTokenType.Boolean,
                    "Independent normal-producer UV mirror flags are absent");
                bool mirrorX = baked.Value<bool>("legacyMirrorX"), mirrorZ = baked.Value<bool>("legacyMirrorZ");
                Need(Private<bool>(painter, "_mirrorAlbedoX") == mirrorX && Private<bool>(painter, "_mirrorAlbedoZ") == mirrorZ,
                    "Runtime mirror flags differ from the independent producer");
                var sector = target.GetComponent<RoaSectorSurface>();
                Need(painter.UsesPreparedUvMirror && painter.LegacyUvMirrorScanCount == 0 && sector != null
                    && sector.PreparedUvMirrorHashBuildCount == 1 && sector.PreparedUvMirrorHashedBytes == 31702908,
                    "Actual saved-scene initialization did not use one qualified native UV fingerprint");
                int samples = 0;
                foreach (float u in new[] { 0f, .0001f, .125f, .5f, .777f, .9999f, 1f }) foreach (float v in new[] { 0f, .03125f, .5f, .91f, 1f })
                {
                    Vector3 point = new Vector3((u - .5f) * definition.WorldWidth, 0, (v - .5f) * definition.WorldDepth); Vector2 uv = painter.SurfaceUv(point);
                    // Independently reproduce the documented world-coordinate
                    // normalization and saved authored UV mirrors. Sampling the
                    // persistent LINEAR source catches a gamma-altered CPU copy.
                    float expectedU = point.x / definition.WorldWidth + .5f, expectedV = point.z / definition.WorldDepth + .5f;
                    if (mirrorX) expectedU = 1f - expectedU; if (mirrorZ) expectedV = 1f - expectedV;
                    Need(BitConverter.SingleToInt32Bits(uv.x) == BitConverter.SingleToInt32Bits(expectedU)
                        && BitConverter.SingleToInt32Bits(uv.y) == BitConverter.SingleToInt32Bits(expectedV), "SurfaceUv does not match authored world coordinates");
                    Color expected = mapRefs["_SurfaceMask"].GetPixelBilinear(expectedU, expectedV), actual = painter.SurfaceAt(point);
                    Need(ColorBits(expected, actual), "Linear SurfaceAt/SurfaceUv sample mismatch at " + u + "," + v); samples++;
                }
                Need(painter.SurfaceAt(new Vector3(definition.WorldWidth, 0, 0)) == Color.clear, "Out-of-range surface mask sample is not clear");
                Need(painter.ApplyMap(new JArray(new JArray(5, 5), new JArray(3, 4))), "Changed tile contents were not observed");
                var changed = new JArray(new JArray(9, 7, 6), new JArray(4, 3, 1), new JArray(0, 5, 2), new JArray(0, 0, 0));
                Need(painter.ApplyMap(changed) && painter.AuthoritativeMapWidth == 3 && painter.AuthoritativeMapDepth == 4, "Changed tile dimensions were not observed");
                Need(!painter.ApplyMap((JArray)changed.DeepClone()), "Identical authoritative content repainted/reported a change");
                Need(painter.PathConnectionCount == expectedPaths && painter.SurfaceMaskTexture == maskCopy && Private<Texture2D>(painter, "_albedo") == mapRefs["_BaseMap"] && Private<Material>(painter, "_material") == clone, "Prepared ApplyMap replaced owned/borrowed resources or route count");
                Equal(raw["_SurfaceMask"], Bytes(maskCopy), "Prepared ApplyMap changed CPU mask pixels");
                foreach (string property in Maps) { Need(clone.GetTexture(property) == mapRefs[property], "ApplyMap changed material texture reference"); Equal(raw[property], Bytes(mapRefs[property]), "Borrowed map modified " + property); }
                Need(painter.UsesPreparedUvMirror && painter.LegacyUvMirrorScanCount == 0
                    && sector.PreparedUvMirrorHashBuildCount == 1 && sector.PreparedUvMirrorHashedBytes == 31702908,
                    "Prepared ApplyMap repeated the UV scan/fingerprint");
                Need(Physical(location) == physical, "Actual initialization changed native mesh/collider/TRS state");
                ((JArray)report["variants"]).Add(new JObject { ["label"] = label, ["explicitPlatformSimulation"] = true, ["size"] = expectedSize,
                    ["initializeMilliseconds"] = timer.Elapsed.TotalMilliseconds, ["usesPreparedSurface"] = true, ["borrowedBaseMapReference"] = true,
                    ["usesPreparedUvMirror"] = true, ["legacyUvMirrorScanCount"] = painter.LegacyUvMirrorScanCount,
                    ["preparedUvMirrorHashBuildCount"] = sector.PreparedUvMirrorHashBuildCount, ["preparedUvMirrorHashedBytes"] = sector.PreparedUvMirrorHashedBytes,
                    ["mirrorOracle"] = "normal-Edit-mode-producer receipt legacyMirrorX/Z before metadata",
                    ["fullMaskRGBAEqual"] = true, ["linearUvSamples"] = samples, ["authoredMirrorX"] = mirrorX, ["authoredMirrorZ"] = mirrorZ, ["pathConnections"] = expectedPaths, ["changedContentsObserved"] = true,
                    ["changedDimensionsObserved"] = true, ["identicalMapNoChange"] = true, ["resourcesAndPixelsUnchanged"] = true,
                    ["sourceMaskSHA256"] = RoaPreparedGroundPlayProbe.Hash(raw["_SurfaceMask"]), ["physicalUnchanged"] = true });
            }
            finally
            {
                foreach (var pair in renderers) if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
                if (host != null) Object.Destroy(host);
            }
            // Destroy is deferred in Play. Observe the actual Unity lifetime.
            yield return null; yield return null;
            Need(painter == null && clone == null && maskCopy == null, "Owned painter, cloned material or private mask survived deferred destruction");
            Need(source != null && AssetDatabase.Contains(source), "Destroying painter destroyed persistent source material");
            foreach (string property in Maps) { Need(mapRefs[property] != null && AssetDatabase.Contains(mapRefs[property]), "Destroying painter destroyed borrowed map " + property); Equal(raw[property], Bytes(mapRefs[property]), "Persistent map changed after destruction"); }
            Need(source.shaderKeywords.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(keywords) && source.GetVector("_MacroMean").Equals(mean), "Persistent material was modified");
            var row = (JObject)((JArray)report["variants"]).Last; row["ownedResourcesDestroyed"] = true; row["persistentResourcesAlive"] = true;
            RoaPreparedGroundPlayProbe.Write("progress.json", report);
        }
        static bool ColorBits(Color a, Color b) => BitConverter.SingleToInt32Bits(a.r) == BitConverter.SingleToInt32Bits(b.r)
            && BitConverter.SingleToInt32Bits(a.g) == BitConverter.SingleToInt32Bits(b.g) && BitConverter.SingleToInt32Bits(a.b) == BitConverter.SingleToInt32Bits(b.b) && BitConverter.SingleToInt32Bits(a.a) == BitConverter.SingleToInt32Bits(b.a);
        static JArray NegativeBindings(RoaPreparedGroundSurface actual, LocationDefinition definition)
        {
            var host = new GameObject("Owned invalid binding metadata cases"); var copy = host.AddComponent<RoaPreparedGroundSurface>(); var rows = new JArray();
            try
            {
                Need(actual.TrySelect(definition, false, out _, out int paths), "Positive binding invalid before negative cases");
                copy.ConfigureForBake(definition, actual.DesktopMaterial, actual.MobileMaterial, paths);
                var cases = new KeyValuePair<string, object>[] { new KeyValuePair<string, object>("_version", -1), new KeyValuePair<string, object>("_locationId", "not-settlement"),
                    new KeyValuePair<string, object>("_revision", (definition.Revision ?? "") + "-stale"), new KeyValuePair<string, object>("_seed", definition.Seed ^ 1L),
                    new KeyValuePair<string, object>("_width", definition.WorldWidth + 1), new KeyValuePair<string, object>("_depth", definition.WorldDepth + 1),
                    new KeyValuePair<string, object>("_preset", (definition.Ground?.Preset ?? "") + "-stale"), new KeyValuePair<string, object>("_pathConnections", -1),
                    new KeyValuePair<string, object>("_desktop", null), new KeyValuePair<string, object>("_mobile", null) };
                foreach (var test in cases)
                {
                    var field = typeof(RoaPreparedGroundSurface).GetField(test.Key, Hidden); Need(field != null, "Binding negative contract field absent " + test.Key); object original = field.GetValue(copy);
                    try
                    {
                        field.SetValue(copy, test.Value);
                        foreach (bool mobile in new[] { false, true })
                        {
                            bool affected = test.Key != "_desktop" && test.Key != "_mobile" || (test.Key == "_mobile") == mobile;
                            bool selected = copy.TrySelect(definition, mobile, out Material material, out int count);
                            Need(affected ? !selected && material == null && count == 0 : selected && material != null && count == paths, "Fail-closed selection failed for " + test.Key + "/" + mobile);
                        }
                        rows.Add(new JObject { ["field"] = test.Key, ["status"] = "PASS_TRY_SELECT_ONLY", ["fallbackPaintInvoked"] = false });
                    }
                    finally { field.SetValue(copy, original); }
                }
                Need(copy.TrySelect(definition, false, out _, out _) && copy.TrySelect(definition, true, out _, out _), "Negative cases failed to restore owned binding");
            }
            finally { Object.Destroy(host); }
            return rows;
        }
        static string Physical(RoaUnityLocationScene location)
        {
            using (var bytes = new MemoryStream())
            {
                using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
                {
                    void V(Vector3 value) { writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); }
                    void Mesh(Mesh mesh)
                    {
                        if (mesh == null) { writer.Write(0); return; } writer.Write(mesh.GetEntityId().ToString()); writer.Write(mesh.vertexCount); writer.Write(mesh.subMeshCount);
                        if (mesh.isReadable) { foreach (Vector3 p in mesh.vertices) V(p); foreach (Vector3 n in mesh.normals) V(n); foreach (Vector2 uv in mesh.uv) { writer.Write(uv.x); writer.Write(uv.y); } foreach (int i in mesh.triangles) writer.Write(i); }
                        else for (int i = 0; i < mesh.subMeshCount; i++) { writer.Write((int)mesh.GetTopology(i)); writer.Write(mesh.GetIndexCount(i)); }
                    }
                    var nodes = new HashSet<Transform>();
                    void Include(Transform node) { for (Transform at = node; at != null; at = at.parent) nodes.Add(at); }
                    Include(location.GroundRenderer.transform);
                    foreach (Transform node in location.GroundRenderer.GetComponentsInChildren<Transform>(true))
                        if (node.GetComponent<MeshFilter>() != null || node.GetComponent<Collider>() != null) Include(node);
                    foreach (var surface in location.GetComponentsInChildren<RoaSectorSurface>(true)) Include(surface.transform);
                    foreach (var floor in location.GetComponentsInChildren<RoaAuthoredWalkFloor>(true)) Include(floor.transform);
                    // Stable object identities expose added/removed static ground
                    // nodes; NPC skeleton motion is unrelated to ground paint.
                    foreach (Transform t in nodes.OrderBy(x => x.GetEntityId().ToString(), StringComparer.Ordinal))
                    {
                        writer.Write(t.GetEntityId().ToString()); writer.Write(t.gameObject.activeSelf); V(t.localPosition); V(t.localScale); Quaternion q = t.localRotation; writer.Write(q.x); writer.Write(q.y); writer.Write(q.z); writer.Write(q.w);
                        foreach (MeshFilter mesh in t.GetComponents<MeshFilter>()) Mesh(mesh.sharedMesh);
                        foreach (Collider c in t.GetComponents<Collider>())
                        {
                            writer.Write(c.GetType().FullName); writer.Write(c.GetEntityId().ToString()); writer.Write(c.enabled); writer.Write(c.isTrigger); writer.Write(c.contactOffset);
                            if (c is MeshCollider m) { Mesh(m.sharedMesh); writer.Write(m.convex); writer.Write((int)m.cookingOptions); }
                            else if (c is BoxCollider box) { V(box.center); V(box.size); }
                            else if (c is SphereCollider sphere) { V(sphere.center); writer.Write(sphere.radius); }
                            else if (c is CapsuleCollider capsule) { V(capsule.center); writer.Write(capsule.radius); writer.Write(capsule.height); writer.Write(capsule.direction); }
                            else if (c is CharacterController controller) { V(controller.center); writer.Write(controller.radius); writer.Write(controller.height); writer.Write(controller.slopeLimit); writer.Write(controller.stepOffset); writer.Write(controller.skinWidth); }
                            else Need(false, "Unreviewed physical collider " + c.GetType().FullName);
                        }
                    }
                }
                return RoaPreparedGroundPlayProbe.Hash(bytes.ToArray());
            }
        }
    }
}
#endif
