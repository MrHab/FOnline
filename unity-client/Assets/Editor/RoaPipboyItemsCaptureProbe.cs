#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Снимок экрана персонажа ПУТНИКа в edit mode — единственный способ увидеть
    /// вёрстку, не запуская игру: ни одна из 25 автопроверок не смотрит на геометрию.
    ///
    /// Три ловушки edit mode, из-за которых наивный снимок выходит пустым:
    ///   * ScreenSpaceOverlay камерой не снимается — канвас переводится в
    ///     ScreenSpaceCamera с выключенной камерой;
    ///   * повторный Refresh должен переиспользовать карточки без активных
    ///     дубликатов, в том числе после выбора предмета перед снимком;
    ///   * appearance в фикстуре уводит RefreshItemsPanel в сеть за GLB — его тут нет.
    /// Рецепт съёмки повторяет RoaHudReadabilityProbe.Capture, фикстура — RoaProgressionProbe.
    /// </summary>
    public static class RoaPipboyItemsCaptureProbe
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly string OutputDir = Path.Combine("Library", "PipboyScreen");
        /// <summary>Тот же слой, что у превью персонажа: в edit mode он свободен.</summary>
        private const int CaptureLayer = 31;
        private static JObject _fixtureCatalog;

        [MenuItem("Realm of Ashes/Проверить экран ПУТНИКА с каталогом сервера")]
        public static void RunWithServerCatalog()
        {
            using var client = new System.Net.Http.HttpClient { Timeout = System.TimeSpan.FromSeconds(5) };
            JObject response = JObject.Parse(client.GetStringAsync("http://127.0.0.1:3000/api/kromka/items").GetAwaiter().GetResult());
            if (response.Value<bool?>("ok") != true || !(response["catalog"] is JObject catalog))
                throw new System.InvalidOperationException("Local server did not return its public item catalog.");
            JObject previous = _fixtureCatalog;
            try { _fixtureCatalog = catalog; Run(); }
            finally { _fixtureCatalog = previous; }
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform) SetLayerRecursively(child.gameObject, layer);
        }

        [MenuItem("Realm of Ashes/Probe/Account marks screens")]
        public static void CaptureAccountMarks()
        {
            Directory.CreateDirectory(OutputDir);
            Capture(RoaPipboyCanvas.Page.Items, Path.Combine(OutputDir, "marks-desktop.png"), false, 1440, 810);
            Capture(RoaPipboyCanvas.Page.Items, Path.Combine(OutputDir, "marks-mobile.png"), true, 844, 390);
            Debug.Log("[PIPBOY MARKS] account-only balance screens captured.");
        }

        [MenuItem("Realm of Ashes/Проверить экран ПУТНИКА")]
        public static void Run()
        {
            Directory.CreateDirectory(OutputDir);
            JObject sources = CaptureSources();
            var captures = new JArray();
            Directory.CreateDirectory("Logs/game-quality-goal");
            File.WriteAllText("Logs/game-quality-goal/inventory-capture-manifest.json", new JObject {
                ["status"] = "RUNNING", ["startedUtc"] = System.DateTime.UtcNow.ToString("O"), ["sourceSHA256AtStart"] = sources
            }.ToString());
            void Shot(string name, bool mobile, int width, int height, bool quantity = false, float ratio = 1f)
            {
                string file = Path.Combine(OutputDir, name);
                Capture(RoaPipboyCanvas.Page.Items, file, mobile, width, height, quantity, ratio);
                captures.Add(new JObject { ["file"] = Path.GetFullPath(file), ["sha256"] = Hash(File.ReadAllBytes(file)),
                    ["width"] = width, ["height"] = height, ["pixelsPerCssPixel"] = ratio, ["quantityDialog"] = quantity });
            }
            string desktop = Path.Combine(OutputDir, "items-desktop.png");
            string mobile = Path.Combine(OutputDir, "items-mobile.png");
            string portrait = Path.Combine(OutputDir, "items-portrait.png");
            string dropDesktop = Path.Combine(OutputDir, "drop-quantity-desktop.png");
            string dropMobile = Path.Combine(OutputDir, "drop-quantity-mobile.png");

            Shot("items-desktop.png", false, 1440, 810);
            Shot("items-mobile.png", true, 844, 390);
            // Портрет — худший случай по масштабу: именно ради него существует компакт-режим.
            Shot("items-portrait.png", true, 390, 844);
            Shot("drop-quantity-desktop.png", false, 1440, 810, true);
            Shot("drop-quantity-mobile.png", true, 844, 390, true);
            Shot("items-mobile-dpr2.png", true, 1688, 780, false, 2f);
            Shot("drop-quantity-mobile-dpr2.png", true, 1688, 780, true, 2f);
            JObject after = CaptureSources();
            bool unchanged = JToken.DeepEquals(sources, after);
            Directory.CreateDirectory("Logs/game-quality-goal");
            File.WriteAllText("Logs/game-quality-goal/inventory-capture-manifest.json", new JObject {
                ["status"] = unchanged ? "PASS_CAPTURED" : "FAIL_SOURCE_CHANGED_DURING_CAPTURE",
                ["capturedUtc"] = System.DateTime.UtcNow.ToString("O"), ["sourceSHA256AtStart"] = sources,
                ["sourceSHA256AtEnd"] = after, ["sourcesUnchangedDuringCapture"] = unchanged,
                ["gameAssemblySHA256"] = Hash(File.ReadAllBytes(typeof(RoaPipboyCanvas).Assembly.Location)),
                ["captureAssemblySHA256"] = Hash(File.ReadAllBytes(typeof(RoaPipboyItemsCaptureProbe).Assembly.Location)),
                ["catalogSHA256"] = Hash(System.Text.Encoding.UTF8.GetBytes((_fixtureCatalog ?? JObject.Parse(File.ReadAllText(
                    Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/items.json"))))).ToString(Newtonsoft.Json.Formatting.None))),
                ["catalogSource"] = _fixtureCatalog != null ? "http://127.0.0.1:3000/api/kromka/items" : "data/kromka/items.json",
                ["captures"] = captures, ["scope"] = "Editor diagnostic canvas with fixture and public server catalog; not live account or WebGL acceptance"
            }.ToString());
            if (!unchanged) throw new System.InvalidOperationException("UI sources changed during capture; images require a fresh coordinated checkpoint.");

            Debug.Log("[PIPBOY SCREEN] снимки готовы: " + desktop + " | " + mobile + " | " + portrait
                + " | " + dropDesktop + " | " + dropMobile);
        }

        private static string Hash(byte[] bytes)
        { using var sha = System.Security.Cryptography.SHA256.Create(); return System.BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static JObject CaptureSources()
        {
            var result = new JObject();
            foreach (string file in new[] { "Assets/Scripts/Game/RoaPipboyCanvas.cs", "Assets/Scripts/Game/RoaQuantityCanvas.cs",
                "Assets/Scripts/Game/RoaUiViewport.cs", "Assets/Plugins/WebGL/RoaUiViewport.jslib", "Assets/Scripts/Game/RoaUiFont.cs",
                "Assets/Scripts/Game/RoaUiScale.cs", "Assets/Editor/RoaPipboyItemsCaptureProbe.cs" })
                result[file] = Hash(File.ReadAllBytes(file));
            return result;
        }

        /// <summary>
        /// Фикстура игрока. Намеренно без appearance: модель персонажа тянется по сети,
        /// и проба зависла бы на загрузке GLB.
        /// </summary>
        private static JObject Self()
        {
            return new JObject
            {
                ["name"] = "Странник",
                ["level"] = 12,
                ["equipmentRevision"] = 4,
                ["special"] = JObject.Parse("{'str':6,'per':6,'end':5,'cha':4,'int':6,'agi':7,'luck':5}"),
                ["skillPoints"] = 3,
                ["talentPoints"] = 1,
                ["taggedSkills"] = new JArray("lightWeapons"),
                ["skillRanks"] = new JObject { ["lightWeapons"] = 62 },
                ["talentRanks"] = new JObject { ["toughness"] = 1 },
                ["worldFactionId"] = "tract_league",
                ["socialState"] = new JObject
                {
                    ["clan"] = new JObject { ["name"] = "Завет" }
                },
                ["account"] = new JObject { ["marks"] = 15320 },
                ["inventory"] = new JArray
                {
                    new JObject { ["id"] = "smg", ["qty"] = 1 },
                    new JObject { ["id"] = "polygonKatana01", ["qty"] = 1 },
                    new JObject { ["id"] = "pickaxe", ["qty"] = 1 },
                    new JObject { ["id"] = "axe", ["qty"] = 1 },
                    new JObject { ["id"] = "handPump", ["qty"] = 1 },
                    new JObject { ["id"] = "pistol", ["qty"] = 1 },
                    new JObject { ["id"] = "knife", ["qty"] = 1 },
                    new JObject { ["id"] = "combatArmor", ["qty"] = 1 },
                    new JObject { ["id"] = "tacticalHelmet", ["qty"] = 1 },
                    new JObject { ["id"] = "scoutBoots", ["qty"] = 1 },
                    new JObject { ["id"] = "backpack", ["qty"] = 1 },
                    new JObject { ["id"] = "medkit", ["qty"] = 4 },
                    new JObject { ["id"] = "stim", ["qty"] = 2 },
                    new JObject { ["id"] = "antibiotics", ["qty"] = 1 },
                    new JObject { ["id"] = "ammo556", ["qty"] = 120 },
                    new JObject { ["id"] = "ammo9", ["qty"] = 64 },
                    new JObject { ["id"] = "shotgunShell", ["qty"] = 18 },
                    new JObject { ["id"] = "ore", ["qty"] = 23 },
                    new JObject { ["id"] = "electronics", ["qty"] = 6 },
                    new JObject { ["id"] = "oil", ["qty"] = 3 },
                    new JObject { ["id"] = "food", ["qty"] = 5 },
                    new JObject { ["id"] = "culinaryHerbs", ["qty"] = 4 },
                    new JObject { ["id"] = "repairKit", ["qty"] = 1 }
                },
                ["equipmentRuntime"] = new JObject
                {
                    ["weapon"] = "smg",
                    ["offhand"] = "knife",
                    ["armor"] = "combatArmor",
                    ["helmet"] = "tacticalHelmet",
                    ["boots"] = "scoutBoots",
                    ["backpack"] = "backpack",
                    ["detector"] = string.Empty,
                    ["artifactBelt"] = string.Empty,
                    ["vehicle"] = "motorcycle"
                },
                ["itemConditions"] = new JObject
                {
                    ["smg"] = 72f,
                    ["pistol"] = 99f,
                    ["combatArmor"] = 86.6f,
                    ["tacticalHelmet"] = 94f,
                    ["scoutBoots"] = 61f,
                    ["backpack"] = 100f
                },
                ["artifactEffects"] = new JObject
                {
                    ["carryKg"] = 12f,
                    ["medkitEffectPct"] = 11.53f
                },
                ["artifactBeltCapacity"] = 2,
                ["injuries"] = new JObject
                {
                    ["brokenArm"] = false,
                    ["brokenLeg"] = false,
                    ["concussion"] = true,
                    ["infection"] = false
                },
                ["combatProtection"] = new JObject
                {
                    ["bullet"] = new JObject { ["threshold"] = 4, ["protection"] = 28, ["resistance"] = 28 },
                    ["explosion"] = new JObject { ["threshold"] = 3, ["protection"] = 22, ["resistance"] = 22 },
                    ["energy"] = new JObject { ["threshold"] = 1, ["protection"] = 10, ["resistance"] = 10 },
                    ["fire"] = new JObject { ["threshold"] = 2, ["protection"] = 14, ["resistance"] = 14 },
                    ["electric"] = new JObject { ["threshold"] = 0, ["protection"] = 0, ["resistance"] = 0 },
                    ["toxin"] = new JObject { ["threshold"] = 1, ["protection"] = 8, ["resistance"] = 8 },
                    ["radiation"] = new JObject { ["threshold"] = 2, ["protection"] = 18, ["resistance"] = 18 },
                    ["anomaly"] = new JObject { ["threshold"] = 0, ["protection"] = 0, ["resistance"] = 0 }
                }
            };
        }

        private static RoaPipboyCanvas CreateFixture(out GameObject host)
        {
            JObject self = Self();
            host = new GameObject("PipboyItemsCaptureProbe");

            var socket = host.AddComponent<RoaSocketClient>();
            socket.enabled = false;
            typeof(RoaSocketClient).GetProperty("Session")
                .SetValue(socket, new JoinAck { Self = self, LocationId = "Развилка" });

            var pipboy = host.AddComponent<RoaPipboy>();
            pipboy.enabled = false;
            pipboy.Socket = socket;
            typeof(RoaPipboy).GetMethod("ApplySelf", Private).Invoke(pipboy, new object[] { self });

            var inventory = host.AddComponent<RoaInventory>();
            inventory.enabled = false;
            inventory.Socket = socket;
            typeof(RoaInventory).GetMethod("ApplySelf", Private).Invoke(inventory, new object[] { self });

            var hud = host.AddComponent<RoaHud>();
            hud.enabled = false;
            hud.Socket = socket;
            SetPrivate(hud, "_hp", 82);
            SetPrivate(hud, "_maxHp", 134);
            SetPrivate(hud, "_ap", 7f);
            SetPrivate(hud, "_maxAp", 9);
            SetPrivate(hud, "_level", 12);
            SetPrivate(hud, "_armorThreshold", 4);
            SetPrivate(hud, "_loaded", 6);
            SetPrivate(hud, "_magSize", 6);
            SetPrivate(hud, "_reserveAmmo", 29);

            var quickbar = host.AddComponent<RoaQuickbar>();
            quickbar.enabled = false;

            var canvas = host.AddComponent<RoaPipboyCanvas>();
            canvas.enabled = false;
            canvas.Socket = socket;
            canvas.Pipboy = pipboy;
            canvas.Inventory = inventory;
            canvas.Hud = hud;
            canvas.Quickbar = quickbar;
            return canvas;
        }

        /// <summary>Тихо пропускает поле, которого нет: проба не должна падать из-за переименования.</summary>
        private static void SetPrivate(object target, string field, object value)
        {
            FieldInfo info = target.GetType().GetField(field, Private);
            if (info != null) info.SetValue(target, value);
        }

        private static void Capture(RoaPipboyCanvas.Page page, string path, bool mobile, int width, int height, bool dropQuantity = false, float pixelRatio = 1f)
        {
            GameObject host = null;
            GameObject cameraObject = null;
            RenderTexture target = null;
            Texture2D readback = null;
            RenderTexture previous = RenderTexture.active;
            var definitions = (Dictionary<string, RoaItemData.Definition>)typeof(RoaItemData)
                .GetField("ById", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var previousDefinitions = new Dictionary<string, RoaItemData.Definition>(definitions);
            int previousCatalogVersion = RoaItemData.CatalogVersion;
            var ratioProperty = typeof(RoaUiViewport).GetProperty("DiagnosticPixelRatio", BindingFlags.Static | BindingFlags.NonPublic);
            object previousRatio = ratioProperty.GetValue(null);
            try
            {
                ratioProperty.SetValue(null, (float?)pixelRatio);
                // Fresh Editor defaults only contain emergency labels/weights.
                // Use the same slot and category data as the running client.
                JObject catalog = _fixtureCatalog ?? JObject.Parse(File.ReadAllText(
                    Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/items.json"))));
                if (!RoaItemData.ApplyCatalog(catalog, out string catalogError))
                    throw new System.InvalidOperationException(catalogError);
                RoaPipboyCanvas terminal = CreateFixture(out host);
                terminal.Open(page);

                Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                if (canvas == null)
                {
                    Debug.LogError("[PIPBOY SCREEN] канвас не построился для страницы " + page);
                    return;
                }
                RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(), mobile);

                // Снимаем ТОЛЬКО интерфейс: открытая сцена проекта живёт своей жизнью
                // (соседняя сессия авторит карту), и её геометрия ближе плоскости
                // канваса перекрывала бы экран. Отодвигать камеру от мира нельзя —
                // на больших координатах у float не хватает точности и глифы плывут.
                SetLayerRecursively(canvas.gameObject, CaptureLayer);

                cameraObject = new GameObject("PipboyCaptureCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << CaptureLayer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                // Размытый мир за окном в игре — здесь ровный тёмный фон, чтобы
                // затемнение _root читалось как затемнение, а не как пустота.
                camera.backgroundColor = new Color(0.16f, 0.14f, 0.11f, 1f);
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;

                target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
                {
                    name = "PipboyScreen_" + page,
                    antiAliasing = 4
                };
                target.Create();
                camera.targetTexture = target;

                // Порядок важен: масштабер меняет размер канваса, а вписывание рамки
                // и выбор компакт-режима считаются от него. В игре это делает Update
                // каждый кадр, здесь компонент выключен — зовём руками.
                Canvas.ForceUpdateCanvases();
                MethodInfo fit = typeof(RoaPipboyCanvas).GetMethod("FitFrameToViewport", Private);
                if (fit != null) fit.Invoke(terminal, null);

                // Ряд действий живёт только при выбранном предмете — без этого
                // снимок показывал бы пустое место там, где у игрока четыре кнопки.
                FieldInfo selected = typeof(RoaPipboyCanvas).GetField("_selectedItemId", Private);
                if (selected != null && page == RoaPipboyCanvas.Page.Items)
                    selected.SetValue(terminal, "medkit");
                var oldCards = page == RoaPipboyCanvas.Page.Items
                    ? new List<GameObject>((List<GameObject>)typeof(RoaPipboyCanvas)
                        .GetField("_itemCards", Private).GetValue(terminal))
                    : null;
                typeof(RoaPipboyCanvas).GetMethod("Refresh", Private).Invoke(terminal, null);
                if (oldCards != null)
                {
                    var currentCards = (List<GameObject>)typeof(RoaPipboyCanvas)
                        .GetField("_itemCards", Private).GetValue(terminal);
                    var currentRoots = new HashSet<GameObject>();
                    var currentKeys = new HashSet<string>(System.StringComparer.Ordinal);
                    var grid = (RectTransform)typeof(RoaPipboyCanvas)
                        .GetField("_itemsGrid", Private).GetValue(terminal);
                    foreach (GameObject card in currentCards)
                        if (card == null || !card.activeSelf || card.transform.parent != grid
                            || !currentRoots.Add(card) || !currentKeys.Add(card.name))
                            throw new System.InvalidOperationException(
                                "Current item cards have a duplicate root/key or an inactive/detached card");
                    foreach (GameObject card in oldCards)
                        if (card != null && card.activeSelf && !currentRoots.Contains(card))
                            throw new System.InvalidOperationException(
                                "A previous item card still renders over its replacement");
                    foreach (Transform child in grid)
                        if (child.gameObject.activeSelf && !currentRoots.Contains(child.gameObject))
                            throw new System.InvalidOperationException(
                                "An orphan item card still renders outside the current item list");
                }
                Canvas.ForceUpdateCanvases();
                if (dropQuantity)
                {
                    var interaction = host.AddComponent<RoaInteraction>();
                    interaction.enabled = false;
                    terminal.Interaction = interaction;
                    typeof(RoaPipboyCanvas).GetMethod("OnDropClicked", Private).Invoke(terminal, null);
                    if (!interaction.QuantityOpen || interaction.QuantityMax != 4)
                        throw new System.InvalidOperationException("Inventory drop did not open the four-item quantity selector");
                    var quantity = host.AddComponent<RoaQuantityCanvas>();
                    quantity.enabled = false;
                    quantity.Interaction = interaction;
                    typeof(RoaQuantityCanvas).GetMethod("Update", Private).Invoke(quantity, null);
                    Canvas quantityCanvas = (Canvas)typeof(RoaQuantityCanvas)
                        .GetField("_canvas", Private).GetValue(quantity);
                    if (quantityCanvas == null || !quantity.IsOpen)
                        throw new System.InvalidOperationException("Drop quantity canvas did not open");
                    RoaUiScale.Apply(quantityCanvas.GetComponent<CanvasScaler>(), mobile);
                    SetLayerRecursively(quantityCanvas.gameObject, CaptureLayer);
                    quantityCanvas.renderMode = RenderMode.ScreenSpaceCamera;
                    quantityCanvas.worldCamera = camera;
                    quantityCanvas.planeDistance = 0.5f;
                    quantityCanvas.overrideSorting = true;
                    quantityCanvas.sortingOrder = 100;
                    Canvas.ForceUpdateCanvases();
                    typeof(RoaQuantityCanvas).GetMethod("FitPanelToViewport", Private).Invoke(quantity, null);
                    Canvas.ForceUpdateCanvases();
                    // In Edit mode uGUI assigns raycast depth during the first
                    // actual render, not merely while laying out transforms.
                    if (GraphicsSettings.currentRenderPipeline != null)
                        RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                    else camera.Render();
                    CheckQuantityControls(quantity, interaction, camera, width, height, mobile, pixelRatio);
                    // Reopen the real inventory action after the isolated UI
                    // transaction checks, so the image still shows its actual state.
                    typeof(RoaPipboyCanvas).GetMethod("OnDropClicked", Private).Invoke(terminal, null);
                    typeof(RoaQuantityCanvas).GetMethod("Update", Private).Invoke(quantity, null);
                    Canvas.ForceUpdateCanvases();
                }
                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else camera.Render();

                RenderTexture.active = target;
                readback = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0f, 0f, target.width, target.height), 0, 0);
                readback.Apply(false, false);
                File.WriteAllBytes(path, readback.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (readback != null) Object.DestroyImmediate(readback);
                if (target != null)
                {
                    target.Release();
                    Object.DestroyImmediate(target);
                }
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (host != null) Object.DestroyImmediate(host);
                definitions.Clear();
                foreach (var entry in previousDefinitions) definitions.Add(entry.Key, entry.Value);
                typeof(RoaItemData).GetProperty("CatalogVersion").SetValue(null, previousCatalogVersion);
                ratioProperty.SetValue(null, previousRatio);
            }
        }

        private static void CheckQuantityControls(RoaQuantityCanvas quantity, RoaInteraction interaction,
                                                   Camera camera, int width, int height, bool mobile, float pixelRatio)
        {
            void Need(bool condition, string message)
            { if (!condition) throw new System.InvalidOperationException("Quantity UI: " + message); }
            Canvas canvas = (Canvas)typeof(RoaQuantityCanvas).GetField("_canvas", Private).GetValue(quantity);
            var panel = (RectTransform)typeof(RoaQuantityCanvas).GetField("_panel", Private).GetValue(quantity);
            var buttons = (Button[])typeof(RoaQuantityCanvas).GetField("_quantityButtons", Private).GetValue(quantity);
            var raycaster = canvas.GetComponent<GraphicRaycaster>();
            EventSystem previousEvents = EventSystem.current;
            var eventsObject = new GameObject("QuantityUiPointerProbe", typeof(EventSystem));
            eventsObject.transform.SetParent(quantity.transform, false);
            var events = eventsObject.GetComponent<EventSystem>();
            var hits = new List<RaycastResult>();
            var corners = new Vector3[4];
            Rect Pixels(RectTransform rect)
            {
                rect.GetWorldCorners(corners);
                Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                Vector2 max = min;
                for (int i = 1; i < 4; i++)
                {
                    Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                    min = Vector2.Min(min, point); max = Vector2.Max(max, point);
                }
                return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
            GameObject Click(Vector2 position)
            {
                hits.Clear(); var pointer = new PointerEventData(events) { position = position, button = PointerEventData.InputButton.Left };
                raycaster.Raycast(pointer, hits);
                Need(hits.Count > 0, "control did not receive a raycast at " + position);
                return ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.pointerClickHandler);
            }
            void ClickButton(int index)
            {
                Need(Click(Pixels((RectTransform)buttons[index].transform).center) == buttons[index].gameObject,
                    "another control intercepted button " + index);
            }
            try
            {
                Rect bounds = Pixels(panel);
                Need(bounds.xMin >= 0 && bounds.yMin >= 0 && bounds.xMax <= width && bounds.yMax <= height,
                    "dialog extends beyond the viewport");
                float minimumButtonHeight = float.MaxValue;
                foreach (Button button in buttons)
                {
                    Rect control = Pixels((RectTransform)button.transform);
                    minimumButtonHeight = Mathf.Min(minimumButtonHeight, control.height);
                    Need(bounds.Contains(control.min) && bounds.Contains(control.max - Vector2.one * .01f), "button leaves the dialog");
                    if (mobile) Need(control.width / pixelRatio >= 40f && control.height / pixelRatio >= 40f, "mobile button is smaller than 40 CSS pixels");
                }
                int confirmed = 0, confirmedQuantity = 0;
                interaction.QuantityCancel();
                interaction.DropRequest("medkit", 4, q => { confirmed++; confirmedQuantity = q; });
                typeof(RoaQuantityCanvas).GetMethod("Update", Private).Invoke(quantity, null);
                Canvas.ForceUpdateCanvases();
                Need(Click(Pixels((RectTransform)panel.Find("Title")).center) == null && interaction.QuantityOpen,
                    "a title tap cancelled the dialog");
                Need(Click(Pixels((RectTransform)panel.Find("Value")).center) == null && interaction.QuantityOpen,
                    "a value tap cancelled the dialog");
                ClickButton(0); Need(interaction.QuantityValue == 1, "minus bypassed lower bound");
                ClickButton(1); Need(interaction.QuantityValue == 2, "plus did not increment");
                ClickButton(4); Need(interaction.QuantityValue == 4, "all preset failed");
                ClickButton(3); Need(interaction.QuantityValue == 2, "half preset failed");
                ClickButton(2); Need(interaction.QuantityValue == 1, "one preset failed");
                var slider = (Slider)typeof(RoaQuantityCanvas).GetField("_slider", Private).GetValue(quantity);
                Rect sliderBounds = Pixels((RectTransform)slider.transform);
                Rect thumbBounds = Pixels(slider.handleRect);
                Need(thumbBounds.xMin >= sliderBounds.xMin - .05f && thumbBounds.xMax <= sliderBounds.xMax + .05f
                    && thumbBounds.yMin >= sliderBounds.yMin - .05f && thumbBounds.yMax <= sliderBounds.yMax + .05f,
                    "slider thumb overlaps neighboring rows");
                var drag = new PointerEventData(events) { position = new Vector2(sliderBounds.xMin + 5f, sliderBounds.center.y),
                    button = PointerEventData.InputButton.Left };
                hits.Clear(); raycaster.Raycast(drag, hits); Need(hits.Count > 0, "slider does not receive a pointer");
                drag.pointerPressRaycast = hits[0];
                Need(ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, drag, ExecuteEvents.pointerDownHandler) == slider.gameObject,
                    "another control intercepted the slider");
                drag.position = new Vector2(sliderBounds.xMax - 5f, sliderBounds.center.y);
                ExecuteEvents.Execute(slider.gameObject, drag, ExecuteEvents.dragHandler);
                ExecuteEvents.Execute(slider.gameObject, drag, ExecuteEvents.pointerUpHandler);
                Need(interaction.QuantityValue == 4, "slider drag did not change quantity");
                ClickButton(5); Need(!interaction.QuantityOpen && confirmed == 1 && confirmedQuantity == 4, "confirm did not commit once");
                interaction.QuantityConfirm(); Need(confirmed == 1, "repeated confirm duplicated the transaction");
                interaction.DropRequest("medkit", 4, _ => confirmed++);
                ClickButton(6); Need(!interaction.QuantityOpen && confirmed == 1, "cancel committed a transaction");
                interaction.DropRequest("medkit", 4, _ => confirmed++);
                Need(Click(new Vector2(2f, 2f)) != null && !interaction.QuantityOpen && confirmed == 1, "backdrop did not cancel safely");
                Directory.CreateDirectory("Logs/game-quality-goal");
                File.WriteAllText("Logs/game-quality-goal/quantity-ui-" + (mobile ? pixelRatio > 1f ? "mobile-dpr2" : "mobile" : "desktop") + ".json",
                    new JObject { ["status"] = "PASS", ["width"] = width, ["height"] = height,
                        ["pixelsPerCssPixel"] = pixelRatio,
                        ["panelPixelWidth"] = bounds.width, ["panelPixelHeight"] = bounds.height,
                        ["minimumButtonPixelHeight"] = minimumButtonHeight, ["actualPointerRaycasts"] = true,
                        ["sliderThumbWithinRange"] = true, ["sliderPointerDrag"] = true,
                        ["labelsKeepOpen"] = true, ["presetsAndSlider"] = true, ["confirmOnceAndCancel"] = true,
                        ["scope"] = "Isolated quantity UI with actual inventory control geometry; no network transaction" }.ToString());
            }
            catch (System.Exception error)
            {
                Directory.CreateDirectory("Logs/game-quality-goal");
                File.WriteAllText("Logs/game-quality-goal/quantity-ui-" + (mobile ? "mobile" : "desktop") + "-failure.json",
                    new JObject { ["status"] = "FAIL", ["width"] = width, ["height"] = height, ["error"] = error.ToString() }.ToString());
                throw;
            }
            finally
            {
                Object.DestroyImmediate(eventsObject);
                if (previousEvents != null && previousEvents.isActiveAndEnabled && EventSystem.current != previousEvents)
                    EventSystem.current = previousEvents;
            }
        }
    }
}
#endif
