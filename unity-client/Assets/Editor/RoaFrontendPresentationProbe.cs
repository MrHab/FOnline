#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real login, local character selection and explicit admission against an isolated fixture.</summary>
    public static class RoaFrontendPresentationProbe
    {
        private const string Output = "D:/FOnline-work-runtime/frontend-3d";
        private static readonly string[] EnvironmentKeys =
        {
            "ROA_UNITY_AUTOMATION", "ROA_UNITY_BASE_URL", "ROA_UNITY_LOGIN",
            "ROA_UNITY_PASSWORD", "ROA_UNITY_FORCE_MOBILE"
        };
        private static readonly (int width, int height, bool mobile, string label)[] Screens =
        {
            (1920, 1080, false, "desktop-1920x1080"),
            (844, 390, true, "mobile-844x390"),
            (915, 412, true, "mobile-915x412")
        };
        private static string[] _oldEnvironment;
        private static bool _oldOptions, _running, _runtimeFinished, _visualRecapture;
        private static EnterPlayModeOptions _oldMode;
        private static SceneAsset _oldStart;
        private static SceneSetup[] _oldSetup;
        private static JArray _sceneCopies;
        private static JObject _fixture, _report;
        private static string _acceptedBehaviourHash;
        private static int _exitCode;

        [MenuItem("Realm of Ashes/Frontend/Check real login and character selection")]
        public static void Run() => RunBatch();

        public static void RunBatch() => Start(false);

        [MenuItem("Realm of Ashes/Frontend/Recapture approved account scenes")]
        public static void RecaptureApproved() => Start(true);

        private static void Start(bool visualRecapture)
        {
            Need(!_running && !EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play Mode before the frontend probe.");
            _visualRecapture = visualRecapture;
            string fixturePath = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/StvorPopulationProbe/server.json"));
            _fixture = JObject.Parse(File.ReadAllText(fixturePath));
            Need(Uri.TryCreate(_fixture.Value<string>("baseUrl"), UriKind.Absolute, out Uri uri)
                && (uri.Scheme == "http" || uri.Scheme == "https") && IsLoopback(uri.Host),
                "Frontend probe requires an isolated loopback fixture.");
            Need(!string.IsNullOrEmpty(_fixture.Value<string>("login"))
                && !string.IsNullOrEmpty(_fixture.Value<string>("password")), "Fixture credentials are missing.");
            Need(AssetDatabase.LoadAssetAtPath<SceneAsset>(RoaFrontendStage.LoginScenePath) != null
                && AssetDatabase.LoadAssetAtPath<SceneAsset>(RoaFrontendStage.SelectionScenePath) != null,
                "Build the two frontend scenes before running the probe.");
            SceneAsset start = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");
            Need(start != null, "The Wasteland bootstrap scene is missing.");

            Directory.CreateDirectory(Output);
            JObject retained = _visualRecapture ? PreserveAcceptedBehaviour() : null;
            _oldSetup = EditorSceneManager.GetSceneManagerSetup();
            _sceneCopies = PreserveScenes();
            _oldEnvironment = EnvironmentKeys.Select(Environment.GetEnvironmentVariable).ToArray();
            _oldOptions = EditorSettings.enterPlayModeOptionsEnabled;
            _oldMode = EditorSettings.enterPlayModeOptions;
            _oldStart = EditorSceneManager.playModeStartScene;
            // Normal player flow is the subject of this probe. No automatic
            // login, quick start, joining or credentials in environment logs.
            foreach (string key in EnvironmentKeys) Environment.SetEnvironmentVariable(key, null);
            Environment.SetEnvironmentVariable("ROA_UNITY_AUTOMATION", "0");
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = start;
            _report = new JObject { ["status"] = "STARTING", ["screens"] = new JArray(), ["characters"] = new JArray(),
                ["mode"] = _visualRecapture ? "visualRecapture" : "fullBehaviour" };
            if (retained != null) _report["retainedBehaviour"] = retained;
            _exitCode = 1; _running = true; _runtimeFinished = false;
            WriteReport();
            EditorApplication.playModeStateChanged += Changed;
            try { EditorApplication.EnterPlaymode(); }
            catch
            {
                RestoreSettings(); _fixture = null; _running = false;
                EditorApplication.playModeStateChanged -= Changed;
                throw;
            }
        }

        private static bool IsLoopback(string host) => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out IPAddress address) && IPAddress.IsLoopback(address));

        private static JObject PreserveAcceptedBehaviour()
        {
            string accepted = Path.Combine(Output, "accepted-behaviour.json");
            if (!File.Exists(accepted))
            {
                string original = Path.Combine(Output, "runtime-report.json");
                Need(File.Exists(original), "A successful complete behaviour report is required before visual recapture.");
                ValidateAcceptedBehaviour(JObject.Parse(File.ReadAllText(original)));
                // An exact first copy is retained permanently; a later visual
                // pass never replaces either this receipt or the original.
                File.Copy(original, accepted, false);
            }
            JObject evidence = JObject.Parse(File.ReadAllText(accepted));
            ValidateAcceptedBehaviour(evidence);
            _acceptedBehaviourHash = Hash(accepted);
            return new JObject
            {
                ["source"] = "accepted-behaviour.json", ["sha256"] = _acceptedBehaviourHash,
                ["scope"] = "Previously accepted explicit Play, frontend unload and editor restoration; these assertions are retained, not rerun by visual recapture.",
                ["selectionStayedLocal"] = evidence["selectionStayedLocal"].DeepClone(),
                ["explicitPlayEnteredGame"] = evidence["explicitPlayEnteredGame"].DeepClone(),
                ["frontendUnloadedAfterJoin"] = evidence["frontendUnloadedAfterJoin"].DeepClone(),
                ["editorStatePreserved"] = evidence["editorStatePreserved"].DeepClone(),
                ["characters"] = evidence["characters"].DeepClone(),
                ["screenCount"] = ((JArray)evidence["screens"]).Count
            };
        }

        private static void ValidateAcceptedBehaviour(JObject evidence)
        {
            Need(evidence.Value<string>("status") == "PASS"
                && evidence.Value<bool?>("selectionStayedLocal") == true
                && evidence.Value<bool?>("explicitPlayEnteredGame") == true
                && evidence.Value<bool?>("frontendUnloadedAfterJoin") == true
                && evidence.Value<bool?>("editorStatePreserved") == true
                && (evidence["screens"] as JArray)?.Count == 9
                && (evidence["characters"] as JArray)?.Count == 2,
                "The immutable behaviour receipt does not contain the accepted complete audit.");
        }

        private static JArray PreserveScenes()
        {
            string folder = "Library/FrontendPresentationProbe/" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetFullPath(Path.Combine(Application.dataPath, "..", folder)));
            var copies = new JArray();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                Need(!string.IsNullOrEmpty(scene.path), "Save untitled scenes before the frontend probe; no user scene was changed.");
                string copy = folder + "/before-" + i + ".unity";
                Need(EditorSceneManager.SaveScene(scene, copy, true), "Cannot preserve the current editor scene.");
                copies.Add(new JObject { ["path"] = scene.path, ["dirty"] = scene.isDirty, ["copy"] = copy,
                    ["copyHash"] = Hash(copy), ["savedHash"] = Hash(scene.path) });
            }
            return copies;
        }

        private static async void Changed(PlayModeStateChange state)
        {
            if (!_running) return;
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                EditorApplication.playModeStateChanged -= Changed;
                try
                {
                    RestoreSettings();
                    Need(_runtimeFinished, "Play Mode ended before the frontend audit completed.");
                    // SceneManager restoration completes after this callback.
                    float deadline = Time.realtimeSinceStartup + 30f;
                    while (_oldSetup.Any(row => row.isLoaded && !SceneManager.GetSceneByPath(row.path).isLoaded)
                        && Time.realtimeSinceStartup < deadline) await Task.Delay(50);
                    await Task.Delay(500);
                    VerifyRestoredScenes();
                    if (_visualRecapture)
                        Need(Hash(Path.Combine(Output, "accepted-behaviour.json")) == _acceptedBehaviourHash,
                            "The accepted behaviour receipt changed during visual recapture.");
                    _report["editorStatePreserved"] = true;
                    if (_exitCode == 0) _report["status"] = "PASS";
                }
                catch (Exception error) { Fail(error); }
                finally
                {
                    WriteReport(); _fixture = null; _running = false;
                    Debug.Log(_exitCode == 0 ? (_visualRecapture
                        ? "[FRONTEND PROBE] PASS: approved scenes recaptured; complete behaviour evidence retained unchanged; editor restored."
                        : "[FRONTEND PROBE] PASS: real login, two saved characters, desktop/mobile UI, explicit Play and editor restoration.")
                        : "[FRONTEND PROBE] FAIL: see the sanitized report in " + Output);
                    if (Application.isBatchMode) EditorApplication.Exit(_exitCode);
                }
                return;
            }
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            try
            {
                _report["status"] = "RUNNING";
                await Audit();
                _report["status"] = "PASS_RUNTIME_RESTORE_PENDING";
                _exitCode = 0;
            }
            catch (Exception error) { Fail(error); }
            finally
            {
                _runtimeFinished = true;
                RestoreEnvironment(); WriteReport();
                if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            }
        }

        private static async Task Audit()
        {
            await Wait(() => RoaGameBootstrap.Active != null, "Wasteland bootstrap did not start.", 40);
            RoaGameBootstrap game = RoaGameBootstrap.Active;
            if (_visualRecapture) game.WorldOverview?.StopAllCoroutines();
            Need(!game.AutoLoginOnStart && !game.InGame && game.AuthStep == "login", "Automatic admission bypassed the initial login screen.");
            game.AuthServerUrl = _fixture.Value<string>("baseUrl");
            RoaAuthCanvas auth = game.GetComponent<RoaAuthCanvas>();
            Need(auth != null, "The live authentication canvas is missing.");
            bool? oldTouch = auth.TouchLayoutOverride, oldServer = auth.ServerFieldOverride;
            bool oldForce = game.MobileControls != null && game.MobileControls.ForceVisible;
            try
            {
                auth.ServerFieldOverride = false;
                await Wait(() => auth.Presentation != null && auth.Presentation.Ready, "The real login stage did not load.", 60);
                Need(Loaded(RoaFrontendStage.LoginScenePath) && !Loaded(RoaFrontendStage.SelectionScenePath), "Login loaded the wrong stage.");
                Need(game.Loader == null || game.Loader.Current == null, "A gameplay location was loaded before login.");
                foreach (var screen in Screens) await Capture(game, auth, screen, "login", null);

                // Submit only after the blank login screenshots: credentials
                // remain process-local and never enter a screenshot or receipt.
                game.AuthLogin = _fixture.Value<string>("login");
                game.AuthPassword = _fixture.Value<string>("password");
                game.AuthSubmitLogin();
                await Wait(() => game.AuthStep == "select" || game.AuthFailed, "Manual fixture login timed out.", 60);
                Need(!game.AuthFailed && game.AuthStep == "select" && !game.InGame, "Manual login failed to stop at character selection.");
                game.AuthPassword = string.Empty;
                await Wait(() => auth.Presentation.Ready && Loaded(RoaFrontendStage.SelectionScenePath)
                    && !Loaded(RoaFrontendStage.LoginScenePath), "Selection scene replacement failed.", 60);

                CharacterSummary[] characters = game.AuthCharacters.ToArray();
                Need(characters.Length >= 2, "Fixture prerequisite: provide at least two real saved characters.");
                CharacterSummary male = characters.FirstOrDefault(c => c.Appearance?.Value<string>("sex") == "male");
                CharacterSummary female = characters.FirstOrDefault(c => c.Appearance?.Value<string>("sex") == "female");
                Need(male != null && female != null, "Fixture prerequisite: saved male and female characters are required.");
                Need(new[] { male, female }.Any(FullEquipment), "Fixture prerequisite: one saved character needs armor, helmet, boots, backpack and a held weapon.");
                Need(new[] { male, female }.Any(c => (c.Equipment?.Value<string>("weapon") ?? "").StartsWith("ui_", StringComparison.Ordinal)),
                    "Fixture prerequisite: include a real runtime weapon id to verify its visual lookup.");

                foreach (CharacterSummary character in new[] { male, female })
                {
                    int index = Array.IndexOf(characters, character);
                    await Wait(() => RowButtons(auth).Length == characters.Length, "Real character rows did not appear.", 15);
                    Button row = RowButtons(auth)[index];
                    Need(row.GetComponentsInChildren<Text>().Any(text => text.name == "Name" && text.text == character.Name), "Character UI order does not match the server list.");
                    row.onClick.Invoke();
                    Need(auth.SelectedCharacterId == character.CharacterId && game.AuthStep == "select" && !game.InGame,
                        "A local row selection joined a game or selected another character.");
                    await Wait(() => auth.Presentation.PreviewCharacterId == character.CharacterId
                        && auth.Presentation.PreviewView != null && !auth.Presentation.LoadingPreview,
                        "The selected saved character did not finish loading.", 75);
                    JObject receipt = CheckCharacter(auth.Presentation, character);
                    ((JArray)_report["characters"]).Add(receipt);
                    foreach (var screen in Screens)
                        await Capture(game, auth, screen, "select-" + character.Appearance.Value<string>("sex"), character);
                    Need(!game.InGame && game.StageName == "PickCharacter" && (game.Loader == null || game.Loader.Current == null),
                        "Preview interaction loaded a gameplay location before explicit Play.");
                }

                _report["selectionStayedLocal"] = true;
                if (_visualRecapture)
                {
                    Need(!game.InGame && game.StageName == "PickCharacter" && (game.Loader == null || game.Loader.Current == null),
                        "A gameplay location was loaded during visual-only recapture.");
                    _report["explicitPlayRetested"] = false;
                    _report["gameplayLocationLoaded"] = false;
                    WriteReport();
                    return;
                }
                // Exercise the actual row's Play listener, not a private join.
                int chosen = Array.FindIndex(characters, c => c.CharacterId == auth.SelectedCharacterId);
                Button play = RowButtons(auth)[chosen].GetComponentsInChildren<Button>().Single(button => button.name == "Play");
                Need(play.interactable, "The explicit Play action is disabled.");
                play.onClick.Invoke();
                await Wait(() => game.InGame && !game.LoadingVisible && game.PlayerView != null && game.PlayerView.Ready,
                    "Explicit Play did not enter the isolated game.", 180);
                game.WorldOverview?.StopAllCoroutines();
                await Wait(() => !Loaded(RoaFrontendStage.LoginScenePath) && !Loaded(RoaFrontendStage.SelectionScenePath)
                    && auth.Presentation.PreviewView == null && auth.Presentation.Texture == null,
                    "Frontend stage, model or render target survived admission.", 30);
                _report["explicitPlayEnteredGame"] = true;
                _report["frontendUnloadedAfterJoin"] = true;
                WriteReport();
            }
            finally
            {
                if (auth != null) { auth.TouchLayoutOverride = oldTouch; auth.ServerFieldOverride = oldServer; }
                if (game != null && game.MobileControls != null) game.MobileControls.ForceVisible = oldForce;
            }
        }

        private static bool FullEquipment(CharacterSummary row) => row.Equipment != null
            && new[] { "armor", "helmet", "boots", "backpack", "weapon" }.All(slot =>
                !string.IsNullOrEmpty(row.Equipment.Value<string>(slot)) && row.Equipment.Value<string>(slot) != "fists");

        private static JObject CheckCharacter(RoaFrontendPresentation presentation, CharacterSummary character)
        {
            RoaCharacterView view = presentation.PreviewView;
            Need(view.Ready && view.BodyKey == RoaCharacterView.ModelKey(character.Appearance), "Preview body differs from saved appearance.");
            Need(!view.PendingEquipmentVisuals, "Preview equipment is still loading.");
            var slots = new JObject();
            foreach (string slot in new[] { "armor", "helmet", "boots", "backpack" })
            {
                string item = character.Equipment?.Value<string>(slot);
                if (string.IsNullOrEmpty(item)) continue;
                Need(view.EquippedItemId(slot) == RoaInventory.BaseId(item) && view.HasLoadedEquipment(slot, item),
                    "Saved equipment has no matching loaded geometry in slot " + slot + ".");
                slots[slot] = RoaInventory.BaseId(item);
            }
            string weapon = RoaItemData.VisualId(character.Equipment?.Value<string>("weapon"));
            if (!string.IsNullOrEmpty(weapon) && weapon != "fists")
                Need(view.WeaponReady && view.WeaponId == weapon, "Saved runtime weapon did not resolve to its real visual.");
            string offhand = RoaItemData.VisualId(character.Equipment?.Value<string>("offhand"));
            if (!string.IsNullOrEmpty(offhand) && RoaOffhandWeaponView.CanRender(offhand))
                Need(view.OffhandWeaponReady && RoaItemData.VisualId(view.OffhandWeaponId) == offhand, "Saved offhand weapon is missing.");
            Renderer[] renderers = view.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            Need(renderers.Length > 0 && renderers.All(r => r.gameObject.layer == RoaFrontendStage.PresentationLayer), "Preview geometry leaks out of the presentation layer.");
            return new JObject { ["sex"] = character.Appearance.Value<string>("sex"), ["body"] = view.BodyKey,
                ["equipment"] = slots, ["weaponVisual"] = weapon, ["visibleRenderers"] = renderers.Length };
        }

        private static async Task Capture(RoaGameBootstrap game, RoaAuthCanvas auth,
            (int width, int height, bool mobile, string label) screen, string step, CharacterSummary character)
        {
            auth.TouchLayoutOverride = screen.mobile;
            string file = (_visualRecapture ? "recapture-" : string.Empty) + step + "-" + screen.label + ".png";
            Camera camera = auth.Presentation.Camera;
            Need(camera != null, "Physical frontend camera missing.");
            var target = new RenderTexture(screen.width, screen.height, 24, RenderTextureFormat.ARGB32);
            RenderTexture previous = camera.targetTexture; float aspect = camera.aspect;
            try
            {
                target.Create(); camera.targetTexture = target; camera.aspect = screen.width / (float)screen.height;
                await Task.Delay(350); Canvas.ForceUpdateCanvases();
                Canvas canvas = AuthRoot(auth).GetComponent<Canvas>();
                Need(canvas.renderMode == RenderMode.WorldSpace && canvas.worldCamera == camera,
                    "Account controls are detached from the physical stage.");
                var targets = new JArray();
                foreach (Selectable control in AuthRoot(auth).GetComponentsInChildren<Selectable>().Where(control => control.gameObject.activeInHierarchy))
                {
                    Rect rect = PixelRect((RectTransform)control.transform, camera);
                    if (screen.mobile) Need(rect.width >= 43.75f && rect.height >= 43.75f, "Touch target below 44 pixels: " + control.name);
                    targets.Add(new JObject { ["name"] = control.name, ["width"] = Math.Round(rect.width, 2), ["height"] = Math.Round(rect.height, 2) });
                }
                Need(targets.Count > 0, "No real interactive UI was measured.");
                if (character != null) CheckCharacter(auth.Presentation, character);
                camera.Render(); RenderTexture active = RenderTexture.active; RenderTexture.active = target;
                var image = new Texture2D(screen.width, screen.height, TextureFormat.RGB24, false);
                try
                {
                    image.ReadPixels(new Rect(0, 0, screen.width, screen.height), 0, 0); image.Apply();
                    File.WriteAllBytes(Path.Combine(Output, file), image.EncodeToPNG());
                }
                finally { RenderTexture.active = active; UnityEngine.Object.Destroy(image); }
                ((JArray)_report["screens"]).Add(new JObject { ["file"] = file, ["width"] = screen.width, ["height"] = screen.height,
                    ["touch"] = screen.mobile, ["worldSpace"] = true, ["stageWidth"] = target.width, ["stageHeight"] = target.height, ["controls"] = targets });
            }
            finally { camera.targetTexture = previous; camera.aspect = aspect; target.Release(); UnityEngine.Object.Destroy(target); }
            Need(File.Exists(Path.Combine(Output, file)), "The runtime screenshot was not saved.");
            WriteReport();
        }

        private static Rect PixelRect(RectTransform rect, Camera camera)
        {
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector3 corner in corners)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corner);
                min = Vector2.Min(min, point); max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static Transform AuthRoot(RoaAuthCanvas auth)
        {
            Transform root = auth.transform.Find("AuthCanvas");
            Need(root != null, "Live authentication canvas root is missing.");
            return root;
        }
        private static Button[] RowButtons(RoaAuthCanvas auth) => AuthRoot(auth).GetComponentsInChildren<Button>().Where(button => button.name == "Row").ToArray();
        private static bool Loaded(string path) { Scene scene = SceneManager.GetSceneByPath(path); return scene.IsValid() && scene.isLoaded; }
        private static async Task Wait(Func<bool> ready, string message, float seconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!ready())
            {
                Need(EditorApplication.isPlaying && Time.realtimeSinceStartup < deadline, message);
                await Task.Delay(50);
            }
        }

        private static void VerifyRestoredScenes()
        {
            SceneSetup[] current = EditorSceneManager.GetSceneManagerSetup();
            Need(current.Length == _oldSetup.Length && current.Select((row, i) => row.path == _oldSetup[i].path
                && row.isLoaded == _oldSetup[i].isLoaded && row.isActive == _oldSetup[i].isActive).All(value => value),
                "The original editor scene setup was not restored.");
            foreach (JObject row in _sceneCopies.OfType<JObject>())
            {
                Scene scene = SceneManager.GetSceneByPath(row.Value<string>("path"));
                Need(scene.isLoaded && scene.isDirty == row.Value<bool>("dirty"), "Original scene loading or dirty state changed.");
                string after = Path.ChangeExtension(row.Value<string>("copy"), ".after.unity");
                Need(EditorSceneManager.SaveScene(scene, after, true), "Could not inspect the restored editor scene copy.");
                Need(Hash(after) == row.Value<string>("copyHash") && Hash(scene.path) == row.Value<string>("savedHash"),
                    "An original editor scene changed during runtime verification.");
            }
        }

        private static void RestoreEnvironment()
        {
            if (_oldEnvironment == null) return;
            for (int i = 0; i < EnvironmentKeys.Length; i++) Environment.SetEnvironmentVariable(EnvironmentKeys[i], _oldEnvironment[i]);
        }
        private static void RestoreSettings()
        {
            RestoreEnvironment();
            EditorSettings.enterPlayModeOptionsEnabled = _oldOptions;
            EditorSettings.enterPlayModeOptions = _oldMode;
            EditorSceneManager.playModeStartScene = _oldStart;
        }
        private static string Hash(string path)
        {
            string absolute = Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(absolute))).Replace("-", "").ToLowerInvariant();
        }
        private static void Fail(Exception error)
        {
            _exitCode = 1; _report["status"] = "FAIL";
            string message = error.GetType().Name + ": " + error.Message;
            foreach (string key in new[] { "login", "password" })
            {
                string secret = _fixture?.Value<string>(key);
                if (!string.IsNullOrEmpty(secret)) message = message.Replace(secret, "[redacted]");
            }
            _report["error"] = message;
        }
        private static void WriteReport() => File.WriteAllText(Path.Combine(Output,
            _visualRecapture ? "visual-recapture-report.json" : "runtime-report.json"), _report.ToString());
        private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
