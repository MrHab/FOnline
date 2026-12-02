using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Диалог с NPC и доска контрактов в структуре web-клиента.
    ///
    /// Диалог (#npc-dialogue-window, 07c_trader_dialogues_quests.js:394):
    /// модальное окно с именем собеседника, репликой и списком вариантов-кнопок:
    /// торговля, поручения с их состоянием и действиями, ограбление каравана
    /// на встречах, «Уйти».
    ///
    /// Доска контрактов: карточка поселения-владельца с кнопкой вступления во
    /// фракцию и список работ пустоши с действиями Взять / Отслеживать /
    /// Доставить / Забрать награду / Отменить.
    ///
    /// Логика и серверные запросы остаются в RoaInteraction; это окно только рисует.
    /// </summary>
    public sealed class RoaDialogueCanvas : MonoBehaviour
    {
        private static readonly Color PanelBg = new Color(0.075f, 0.071f, 0.055f, 0.97f);
        private static readonly Color PanelBorder = new Color(0.82f, 0.694f, 0.404f, 0.58f);
        private static readonly Color Ink = new Color(0.937f, 0.867f, 0.678f, 1f);
        private static readonly Color InkDim = new Color(0.937f, 0.867f, 0.678f, 0.55f);
        private static readonly Color Accent = new Color(1f, 0.82f, 0.42f, 1f);
        private static readonly Color RowBg = new Color(0.13f, 0.12f, 0.09f, 0.9f);
        private static readonly Color OptionBg = new Color(0.16f, 0.28f, 0.12f, 0.95f);

        public RoaInteraction Interaction;

        private Canvas _canvas;
        private GameObject _root;
        private RectTransform _panel;
        private Text _title;
        private Text _line;
        private Text _status;
        private RectTransform _list;
        private readonly List<GameObject> _rows = new List<GameObject>();
        private float _refreshAt;
        private bool _boardMode;
        private bool _serviceMode;
        private RectTransform _scrollArea;
        private ScrollRect _scroll;
        private RectTransform _close;
        private Text _closeLabel;
        private LayoutElement _lineLayout;
        private LayoutElement _statusLayout;
        private Vector2 _layoutViewport;
        private float _layoutScale = 1f;
        private float _rowWidth;
        private float _actionHeight;
        // Сервисы постоянной базы: снимок с сервера запрашивается один раз на
        // открытый диалог и обновляется после каждого действия.
        private string _serviceStateKey = string.Empty;
        private JObject _serviceState;
        private bool _servicePending;
        private string _serviceNote = string.Empty;

        private void Update()
        {
            bool open = Interaction != null && (Interaction.NpcOpen || Interaction.ServiceOpen || Interaction.JobBoardOpen);

            // Аукционер ведёт собственный экран торгов: разговор с ним сразу
            // открывает аукцион, поэтому вариантов диалога у него нет.
            if (open && Interaction.NpcOpen && Interaction.NpcService == "auction")
            {
                RoaAuctionCanvas.Ensure(Interaction, gameObject);
                open = false;
            }

            if (!open)
            {
                if (_root != null && _root.activeSelf) _root.SetActive(false);
                return;
            }

            EnsureBuilt();
            bool board = Interaction.JobBoardOpen;
            bool service = Interaction.ServiceOpen;
            if (!_root.activeSelf || board != _boardMode || service != _serviceMode)
            {
                _boardMode = board;
                _serviceMode = service;
                _line.gameObject.SetActive(!service);
                _root.SetActive(true);
                _layoutViewport = Vector2.zero;
                _scroll.StopMovement();
                _list.anchoredPosition = Vector2.zero;
                _refreshAt = 0f;
            }

            if ((_layoutViewport == Vector2.zero || !RoaUiPointerGesture.Active) && UpdateViewportLayout())
                _refreshAt = 0f;

            // Keep the pressed widget alive through pointer up/click. The
            // periodic data refresh must not replace it during a gesture.
            if (!RoaUiPointerGesture.Active && Time.unscaledTime >= _refreshAt)
            {
                _refreshAt = Time.unscaledTime + 0.35f;
                Refresh();
            }
        }

        // ------------------------------------------------------------------

        private void EnsureBuilt()
        {
            if (_root != null) return;

            var canvasGo = new GameObject("DialogueCanvas", typeof(RectTransform), typeof(Canvas),
                                          typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 42;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            RoaUiScale.Apply(scaler);
            Canvas.ForceUpdateCanvases();

            _root = new GameObject("DialogueWindow", typeof(RectTransform));
            var rootRect = (RectTransform)_root.transform;
            rootRect.SetParent(canvasGo.transform, false);
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            var dim = _root.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, 0.4f);

            _panel = Child("Panel", rootRect);
            _panel.anchorMin = _panel.anchorMax = new Vector2(0.5f, 0.5f);
            _panel.pivot = new Vector2(0.5f, 0.5f);
            _panel.sizeDelta = new Vector2(680f, 560f);
            var back = _panel.gameObject.AddComponent<Image>();
            back.color = PanelBg;
            RoaApocalypseUiKit.StyleWindow(back, true);
            var outline = _panel.gameObject.AddComponent<Outline>();
            outline.effectColor = PanelBorder;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            _title = Label("Title", _panel, 20, TextAnchor.MiddleLeft, Accent, FontStyle.Bold);
            Place(_title.rectTransform, 0f, 1f, 1f, 1f, new Vector2(16f, -44f), new Vector2(-56f, -8f));

            Button close = TextButton("Close", _panel, "×", 24, out Text closeText);
            _close = (RectTransform)close.transform;
            _close.anchorMin = _close.anchorMax = new Vector2(1f, 1f);
            _close.pivot = new Vector2(1f, 1f);
            _closeLabel = closeText;
            closeText.color = Accent;
            close.onClick.AddListener(() => Interaction.DialogueClose());

            // Варианты — как #npc-dialogue-options.
            _scrollArea = Child("Scroll", _panel);
            Place(_scrollArea, 0f, 0f, 1f, 1f, new Vector2(14f, 34f), new Vector2(-14f, -156f));
            _scroll = _scrollArea.gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            RoaUiScroll.Configure(_scroll);
            _scroll.viewport = _scrollArea;
            // Configure already created the raycast surface for touch drags.
            _scrollArea.GetComponent<Graphic>().color = new Color(0f, 0f, 0f, 0.01f);
            _scrollArea.gameObject.AddComponent<RectMask2D>();

            _list = Child("List", _scrollArea);
            _list.anchorMin = new Vector2(0f, 1f);
            _list.anchorMax = new Vector2(1f, 1f);
            _list.pivot = new Vector2(0f, 1f);
            _list.sizeDelta = Vector2.zero; // иначе контейнер на 100 px шире области прокрутки
            var layout = _list.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.padding = new RectOffset(4, 4, 4, 4);
            layout.childForceExpandHeight = false;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childControlWidth = true;
            var fitter = _list.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _list;

            // Speech and status share the scroll area with the choices. Long
            // dialogue remains readable even on a short landscape viewport.
            _line = Label("Line", _list, 15, TextAnchor.UpperLeft, Ink, FontStyle.Italic);
            _line.horizontalOverflow = HorizontalWrapMode.Wrap;
            _lineLayout = _line.gameObject.AddComponent<LayoutElement>();
            _status = Label("Status", _list, 14, TextAnchor.UpperLeft, InkDim);
            _status.horizontalOverflow = HorizontalWrapMode.Wrap;
            _statusLayout = _status.gameObject.AddComponent<LayoutElement>();

            _root.SetActive(false);
        }

        // ------------------------------------------------------------------

        private void Refresh()
        {
            // A short list has no normalized scroll range. Keep the distance read from its top.
            float scrollOffset = _list.anchoredPosition.y;
            _title.text = _serviceMode ? "Услуги: " + Interaction.DialogueTitle : Interaction.DialogueTitle;
            _status.text = Interaction.DialogueStatus;
            LayoutFrame();

            foreach (GameObject row in _rows) { row.SetActive(false); Destroy(row); }
            _rows.Clear();

            if (_boardMode) RefreshBoard();
            else if (_serviceMode) RefreshService();
            else RefreshNpc();

            _lineLayout.preferredHeight = MeasureHeight(_line, _rowWidth) + Pixels(8f);
            _status.gameObject.SetActive(!string.IsNullOrEmpty(_status.text));
            _statusLayout.preferredHeight = MeasureHeight(_status, _rowWidth) + Pixels(8f);
            _status.transform.SetAsLastSibling();

            // Ширина рядов известна только после пересчёта LayoutGroup; без
            // этого перенос строк (Wrap) в свежесозданных карточках не
            // срабатывает и описания уезжают за край.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_list);
            float maxOffset = Mathf.Max(0f, _list.rect.height - _scrollArea.rect.height);
            _list.anchoredPosition = new Vector2(_list.anchoredPosition.x, Mathf.Clamp(scrollOffset, 0f, maxOffset));
        }

        private float Pixels(float value) => value / _layoutScale;

        private int FontPixels(int value) => Mathf.CeilToInt(Mathf.Max(14, value) / _layoutScale);

        private bool UpdateViewportLayout()
        {
            float scale = Mathf.Max(0.01f, _canvas.scaleFactor);
            Vector2 viewport = ((RectTransform)_canvas.transform).rect.size * scale;
            if (viewport.x <= 0f || viewport.y <= 0f) return false;
            if ((viewport - _layoutViewport).sqrMagnitude <= 1f && Mathf.Approximately(scale, _layoutScale))
                return false;
            _layoutViewport = viewport;
            _layoutScale = scale;
            bool compact = Application.isMobilePlatform || RoaGameBootstrap.Active?.Combat?.MobileInputMode == true
                || viewport.x < 1000f || viewport.y < 600f;
            _actionHeight = Pixels(compact ? 44f : 32f);
            float width = _boardMode ? 820f : _serviceMode ? 600f : 720f;
            float height = _boardMode ? 680f : _serviceMode ? 480f : 600f;
            _panel.sizeDelta = new Vector2(Pixels(Mathf.Min(width, Mathf.Max(1f, viewport.x - 24f))),
                Pixels(Mathf.Min(height, Mathf.Max(1f, viewport.y - 24f))));
            var layout = _list.GetComponent<VerticalLayoutGroup>();
            int padding = Mathf.CeilToInt(Pixels(4f));
            layout.padding = new RectOffset(padding, padding, padding, padding);
            layout.spacing = Pixels(6f);
            _rowWidth = Mathf.Max(Pixels(1f), _panel.sizeDelta.x - Pixels(24f) - padding * 2f);
            _title.fontSize = FontPixels(20);
            _line.fontSize = FontPixels(15);
            _status.fontSize = FontPixels(14);
            _closeLabel.fontSize = FontPixels(24);
            Stretch(_closeLabel.rectTransform, Pixels(2f));
            _close.anchoredPosition = new Vector2(-Pixels(8f), -Pixels(8f));
            _close.sizeDelta = new Vector2(_actionHeight, _actionHeight);
            return true;
        }

        private void LayoutFrame()
        {
            float titleWidth = Mathf.Max(Pixels(1f), _panel.sizeDelta.x - _actionHeight - Pixels(36f));
            _title.horizontalOverflow = HorizontalWrapMode.Wrap;
            float titleHeight = Mathf.Max(Pixels(24f), MeasureHeight(_title, titleWidth));
            float header = Mathf.Max(_actionHeight, titleHeight) + Pixels(16f);
            Place(_title.rectTransform, 0f, 1f, 1f, 1f,
                new Vector2(Pixels(12f), -header + Pixels(8f)),
                new Vector2(-_actionHeight - Pixels(20f), -Pixels(8f)));
            Place(_scrollArea, 0f, 0f, 1f, 1f, new Vector2(Pixels(12f), Pixels(12f)),
                new Vector2(-Pixels(12f), -header - Pixels(4f)));
        }

        private static float MeasureHeight(Text text, float width)
        {
            if (string.IsNullOrEmpty(text.text)) return 0f;
            TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(width, 0f));
            settings.horizontalOverflow = HorizontalWrapMode.Wrap;
            settings.verticalOverflow = VerticalWrapMode.Overflow;
            return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / text.pixelsPerUnit);
        }

        private static float MeasureWidth(Text text)
        {
            TextGenerationSettings settings = text.GetGenerationSettings(Vector2.zero);
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredWidth(text.text, settings) / text.pixelsPerUnit);
        }

        private void RefreshNpc()
        {
            string personality = Interaction.NpcPersonality;
            string speech = Interaction.NpcSpeech;
            _line.text = "«" + speech + "»"
                + (string.IsNullOrEmpty(personality) ? string.Empty : "\n\nХарактер: " + personality);

            RoaInteraction.OnboardingDialogueCard onboarding = Interaction.NpcOnboarding();
            if (onboarding != null)
            {
                AddHeading("ТЕКУЩАЯ ЦЕЛЬ");
                var actions = new List<(string, System.Action)>();
                foreach (RoaInteraction.DialogueChoice choice in onboarding.Choices)
                {
                    RoaInteraction.DialogueChoice captured = choice;
                    actions.Add((captured.Label, () => Interaction.NpcOnboardingAction(captured.Id)));
                }
                AddCard(onboarding.Title, onboarding.Description, actions);
            }

            if (Interaction.NpcHasTradeOption)
                AddOption("Показать товары", () => Interaction.NpcRequestTrade());
            if (Interaction.NpcCanRob)
                AddOption("Ограбить караван", () => Interaction.NpcRob());
            AddServiceOptions();

            List<RoaInteraction.QuestOption> quests = Interaction.NpcQuests();
            if (quests.Count > 0)
            {
                AddHeading("ПОРУЧЕНИЯ");
                foreach (RoaInteraction.QuestOption quest in quests)
                {
                    string id = quest.Id;
                    var actions = new List<(string, System.Action)>();
                    if (quest.State == "available")
                        actions.Add(("Принять", () => Interaction.NpcQuestAction(id, "accept")));
                    if (quest.State == "active")
                    {
                        actions.Add(("Сдать", () => Interaction.NpcQuestAction(id, "complete")));
                        actions.Add(("Договориться", () => Interaction.NpcQuestAction(id, "negotiate")));
                        actions.Add(("Отказаться", () => Interaction.NpcQuestAction(id, "cancel")));
                    }
                    AddCard(quest.Name + "  [" + quest.StateLabel + "]", quest.Description, actions);
                }
            }

            List<RoaInteraction.KromkaQuestOption> kromkaQuests = Interaction.NpcKromkaQuests();
            if (kromkaQuests.Count > 0)
            {
                AddHeading("ДЕЛА КРОМКИ");
                foreach (RoaInteraction.KromkaQuestOption quest in kromkaQuests)
                {
                    RoaInteraction.KromkaQuestOption capturedQuest = quest;
                    var actions = new List<(string, System.Action)>();
                    if (quest.State == "available")
                        actions.Add(("Принять дело", () => Interaction.NpcKromkaQuestAction(capturedQuest.Id, "start")));
                    if (quest.State == "active" && quest.CanAdvanceDialogue)
                        actions.Add(("Продолжить разговор", () => Interaction.NpcKromkaQuestAction(capturedQuest.Id, "dialogue")));
                    if (quest.State == "turnin")
                        actions.Add(("Сдать дело", () => Interaction.NpcKromkaQuestAction(capturedQuest.Id, "turnin")));
                    if (quest.State == "choice")
                    {
                        foreach (RoaInteraction.DialogueChoice outcome in quest.Outcomes)
                        {
                            RoaInteraction.DialogueChoice capturedOutcome = outcome;
                            actions.Add((capturedOutcome.Label, () => Interaction.NpcKromkaQuestAction(
                                capturedQuest.Id, "outcome", capturedOutcome.Id)));
                        }
                    }
                    AddCard(quest.Name + "  [" + quest.StateLabel + "]",
                        QuestCardDescription(quest.Description, quest.Dialogue, speech), actions);
                }
            }

            AddOption("Уйти", () => Interaction.DialogueClose(), true);
        }

        // The NPC line already presents this exact authored speech. Keep the
        // card's summary/objective and every different speech intact.
        private static string QuestCardDescription(string description, string dialogue, string visibleSpeech)
        {
            if (string.IsNullOrEmpty(dialogue)
                || !string.Equals(dialogue, visibleSpeech, System.StringComparison.Ordinal))
                return description;
            string quotation = "«" + dialogue + "»";
            if (string.Equals(description, quotation, System.StringComparison.Ordinal))
                return string.Empty;
            string prefix = quotation + "\n\n";
            return description != null && description.StartsWith(prefix, System.StringComparison.Ordinal)
                ? description.Substring(prefix.Length) : description;
        }

        private void RefreshService()
        {
            AddServiceOptions();
            AddOption("Закрыть", () => Interaction.DialogueClose(), true);
        }

        private void RefreshBoard()
        {
            RoaInteraction.JobBoardSiteInfo site = Interaction.JobBoardSite();
            _line.text = site.Name + "\nВладелец: " + site.OwnerLabel
                + (site.IsMember ? " · вы состоите во фракции" : string.Empty);

            if (Interaction.JobBoardLoading)
            {
                AddCard("Получаем актуальные контракты…", string.Empty, null);
                return;
            }

            if (site.Joinable && !site.IsMember)
                AddOption(site.JoinLabel, () => Interaction.JobBoardJoinOwner());

            AddOption("Подобрать вылазку поблизости", () => Interaction.JobBoardQuickActivity());

            AddHeading("КОНТРАКТЫ");
            List<RoaInteraction.JobBoardTask> tasks = Interaction.JobBoardTasks();
            if (tasks.Count == 0) AddCard("На этой доске сейчас нет контрактов", string.Empty, null);

            foreach (RoaInteraction.JobBoardTask task in tasks)
            {
                RoaInteraction.JobBoardTask captured = task;
                var actions = new List<(string, System.Action)>();
                if (task.Status == "active" && !task.Accepted && !task.StatusOnly)
                    actions.Add(("Взять", () => Interaction.JobBoardAction(captured, "accept")));
                if (task.Status == "active" && task.Accepted)
                {
                    actions.Add((task.Tracked ? "Снять метку" : "Отслеживать", () => Interaction.JobBoardAction(captured, "track")));
                    if (task.Type == "deliver_supplies")
                        actions.Add(("Доставить", () => Interaction.JobBoardAction(captured, "deliver")));
                    actions.Add(("Отменить", () => Interaction.JobBoardAction(captured, "cancel")));
                }
                if (task.Status == "completed" && !task.Claimed && task.RewardEligible)
                    actions.Add(("Забрать награду", () => Interaction.JobBoardAction(captured, "claim")));

                string body = task.Text + "\n" + task.RewardText
                    + (task.SlotsLeft >= 0 ? " · мест в группе: " + task.SlotsLeft : string.Empty)
                    + (task.Status == "completed" && task.Claimed ? "\nНаграда уже получена." : string.Empty)
                    + (task.Status == "completed" && !task.RewardEligible ? "\nКонтракт завершён; участие не подтверждено." : string.Empty);

                AddCard((task.Tracked ? "★ " : string.Empty) + task.Title, body.Trim(), actions);
            }

            AddOption(Interaction.JobBoardRefreshing ? "Обновление…" : "Обновить список",
                () => Interaction.JobBoardRefresh(), true);
        }

        // --- Сервисы городских NPC (медик, регистратор, аукцион, исследователь) ---

        private void AddServiceOptions()
        {
            string service = Interaction.NpcService;
            if (string.IsNullOrEmpty(service) || service == "trade") return;
            string key = Interaction.NpcId + ":" + service;
            if (_serviceStateKey != key)
            {
                _serviceStateKey = key;
                _serviceState = null;
                _serviceNote = string.Empty;
                RequestServiceState(service);
            }
            switch (service)
            {
                case "medic": AddMedicOptions(); break;
                case "repair": AddRepairmanOptions(); break;
                case "registrar": AddRegistrarOptions(); break;
                // "auction" сюда не доходит: аукционер открывает RoaAuctionCanvas.
                case "artifactLab": AddArtifactLabOptions(); break;
            }
            if (!string.IsNullOrEmpty(_serviceNote)) AddHeading(_serviceNote);
        }

        private void RequestServiceState(string service)
        {
            if (Interaction.Socket == null) return;
            _servicePending = true;
            System.Action<JObject> completed = ack =>
            {
                _servicePending = false;
                if (ack != null && ack["ok"]?.Value<bool>() == true) _serviceState = ack;
                else _serviceNote = ack?["error"]?.ToString() ?? "Сервис не ответил.";
                _refreshAt = 0f;
            };
            bool sent = service == "medic" ? RoaTerritoryNet.RequestMedicState(Interaction.Socket, completed)
                : service == "repair" ? RoaTerritoryNet.RequestRepairState(Interaction.Socket, completed)
                : service == "registrar" ? RoaTerritoryNet.RequestContractOffer(Interaction.Socket, completed)
                : false;
            if (!sent) _servicePending = false;
        }

        private void AfterServiceAction(JObject ack)
        {
            if (ack != null && ack["ok"]?.Value<bool>() != true) _serviceNote = ack["error"]?.ToString() ?? "Отклонено.";
            else _serviceNote = string.Empty;
            _serviceStateKey = string.Empty; // перечитать снимок сервиса после действия
            _refreshAt = 0f;
        }

        private void AddMedicOptions()
        {
            AddHeading("МЕДИК БАЗЫ");
            if (_serviceState == null) { AddCard("Осмотр", _servicePending ? "Медик осматривает…" : "Нет данных.", null); return; }
            int missing = _serviceState["missingHp"]?.Value<int>() ?? 0;
            int injuries = _serviceState["injuryCount"]?.Value<int>() ?? 0;
            int healCost = _serviceState["healCost"]?.Value<int>() ?? 0;
            int cureCost = _serviceState["cureCost"]?.Value<int>() ?? 0;
            var actions = new List<(string, System.Action)>();
            if (missing > 0) actions.Add(("Вылечить за " + RoaPlural.Marks(healCost), () => RoaTerritoryNet.UseMedic(Interaction.Socket, "heal", AfterServiceAction)));
            if (injuries > 0) actions.Add(("Снять травмы за " + RoaPlural.Marks(cureCost), () => RoaTerritoryNet.UseMedic(Interaction.Socket, "cure", AfterServiceAction)));
            string body = missing > 0 ? "Не хватает здоровья: " + missing : "Здоровье полное.";
            body += injuries > 0 ? "\nТравм: " + injuries : "\nТравм нет.";
            AddCard("Лечение за марки", body, actions);
        }

        /// <summary>
        /// Ремонтник столицы: чинит за марки то, на что в поле нужен ремкомплект
        /// или руда с древесиной. Список изношенного и цены считает сервер.
        /// </summary>
        private void AddRepairmanOptions()
        {
            AddHeading("РЕМОНТНИК");
            if (_serviceState == null)
            {
                AddCard("Осмотр снаряжения", _servicePending ? "Ремонтник смотрит снаряжение…" : "Нет данных.", null);
                return;
            }
            JArray targets = _serviceState["targets"] as JArray ?? new JArray();
            int totalCost = _serviceState["totalCost"]?.Value<int>() ?? 0;
            int silver = _serviceState["silver"]?.Value<int>() ?? 0;
            if (targets.Count == 0)
            {
                AddCard("Снаряжение целое", "Чинить нечего: износ нигде не заметен.\nВ поле дешевле верстак — там платят материалами, здесь марками и сразу до ста процентов.", null);
                return;
            }

            var allActions = new List<(string, System.Action)>();
            if (targets.Count > 1 && totalCost > 0)
            {
                allActions.Add(("Починить всё за " + totalCost, () =>
                    RoaTerritoryNet.UseRepairman(Interaction.Socket, string.Empty, string.Empty, AfterServiceAction)));
            }
            AddCard("Изношено предметов: " + targets.Count,
                "У вас " + RoaPlural.Marks(silver) + "." + (totalCost > silver ? "\nНа всё сразу не хватит — чините по одному." : string.Empty),
                allActions);

            int shown = 0;
            foreach (JToken token in targets)
            {
                JObject row = token as JObject;
                if (row == null || shown >= 8) continue;
                shown += 1;
                string itemId = row["itemId"]?.ToString() ?? string.Empty;
                string runtimeId = row["runtimeId"]?.ToString() ?? string.Empty;
                int cost = row["cost"]?.Value<int>() ?? 0;
                float condition = row["condition"]?.Value<float>() ?? 100f;
                var actions = new List<(string, System.Action)>
                {
                    ("Починить за " + cost, () =>
                        RoaTerritoryNet.UseRepairman(Interaction.Socket, itemId, runtimeId, AfterServiceAction))
                };
                AddCard(RoaItemData.Name(itemId) + " — " + Mathf.RoundToInt(condition) + "%",
                    (row["equipped"]?.Value<bool>() == true ? "Надето. " : string.Empty)
                    + "Ремонт вернёт сто процентов.", actions);
            }
        }

        private void AddRegistrarOptions()
        {
            AddHeading("РЕГИСТРАТОР ФРАКЦИИ");
            JObject offer = _serviceState?["contract"] as JObject;
            string baseFaction = offer?["registrarFactionId"]?.ToString() ?? string.Empty;
            bool canSign = false;
            foreach (JToken token in offer?["factions"] as JArray ?? new JArray())
                if (token?["factionId"]?.ToString() == baseFaction && token?["canSign"]?.Value<bool>() == true)
                    canSign = true;
            JObject membership = _serviceState?["membership"] as JObject;
            string current = membership?["factionId"]?.ToString() ?? string.Empty;
            bool locked = membership?["changeLocked"]?.Value<bool>() == true;
            long changeAllowedAt = membership?["changeAllowedAt"]?.Value<long>() ?? 0;
            long hoursLeft = System.Math.Max(0, (changeAllowedAt - System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 3600000);
            var actions = new List<(string, System.Action)>();
            string body;
            if (_serviceState == null) body = _servicePending ? "Проверяю записи…" : "Нет данных.";
            else if (string.IsNullOrEmpty(current))
            {
                body = "Вы не состоите во фракции. Вступить можно здесь, у городского регистратора.\nВход в Сердцевину находится в её зоне мира; сменить фракцию можно раз в "
                    + System.Math.Max(1, (membership?["changeCooldownMs"]?.Value<long>() ?? 259200000) / 3600000) + " ч.";
                if (canSign)
                    actions.Add(("Вступить: " + baseFaction, () => RoaTerritoryNet.JoinFaction(Interaction.Socket, baseFaction, AfterServiceAction)));
            }
            else
            {
                body = "Ваша фракция: " + current + (locked ? "\nСмена возможна через " + hoursLeft + " ч." : "\nСмена фракции доступна.");
                if (!locked && canSign && baseFaction != current)
                    actions.Add(("Перейти: " + baseFaction, () => RoaTerritoryNet.JoinFaction(Interaction.Socket, baseFaction, AfterServiceAction)));
                if (!locked) actions.Add(("Покинуть фракцию", () => RoaTerritoryNet.LeaveFaction(Interaction.Socket, AfterServiceAction)));
            }
            AddCard("Членство", body, actions);
        }

        // Вариантов рынка в диалоге нет: разговор с аукционером открывает
        // отдельный экран книги ордеров RoaAuctionCanvas с категориями,
        // ордерами на продажу и выкуп, мгновенными сделками и сроком ордера.
        // Состояние артефакта до покупки описывает он же
        // (RoaAuctionCanvas.AuctionArtifactLine).

        private void AddArtifactLabOptions()
        {
            AddHeading("ИССЛЕДОВАТЕЛЬ АРТЕФАКТОВ");
            RoaInventory inventory = FindObjectOfType<RoaInventory>();
            if (inventory == null) { AddCard("Стабилизация", "Инвентарь недоступен.", null); return; }
            int shown = 0;
            foreach (JObject record in inventory.ArtifactRecords())
            {
                if (record == null) continue;
                bool stable = record["stabilized"]?.Value<bool>() == true && record["hot"]?.Value<bool>() != true;
                if (stable || shown >= 8) continue;
                shown += 1;
                string id = record["id"]?.ToString() ?? string.Empty;
                string name = record["displayName"]?.ToString() ?? RoaItemData.Name(record["itemId"]?.ToString());
                var actions = new List<(string, System.Action)>
                {
                    ("Стабилизировать", () => inventory.SubmitArtifactAction("stabilize", id, AfterServiceAction))
                };
                AddCard(name + " · " + (record["tierShort"]?.ToString() ?? string.Empty) + " " + (record["tierName"]?.ToString() ?? string.Empty),
                    "Свойства скрыты до стабилизации.\nЦена: " + RoaPipboyCanvas.ArtifactCostLabel(record["stabilizationCost"] as JObject), actions);
            }
            if (shown == 0) AddCard("Стабилизация", "Сырых артефактов в рюкзаке нет. Найденные артефакты приносите сюда: свойства раскрываются один раз и навсегда.", null);
        }

        // ------------------------------------------------------------------

        private void AddHeading(string caption)
        {
            var row = new GameObject("Heading", typeof(RectTransform));
            row.transform.SetParent(_list, false);
            Text text = Label("Text", (RectTransform)row.transform, 14, TextAnchor.LowerLeft, InkDim, FontStyle.Bold);
            Stretch(text.rectTransform, Pixels(4f));
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.text = caption;
            row.AddComponent<LayoutElement>().preferredHeight = Mathf.Max(Pixels(24f),
                MeasureHeight(text, _rowWidth - Pixels(8f)) + Pixels(8f));
            _rows.Add(row);
        }

        /// <summary>Вариант ответа — полная строка-кнопка, как .npc-dialogue-option.</summary>
        private void AddOption(string caption, System.Action onClick, bool secondary = false)
        {
            var row = new GameObject("Option", typeof(RectTransform));
            row.transform.SetParent(_list, false);
            var back = row.AddComponent<Image>();
            back.color = secondary ? RowBg : OptionBg;
            var button = row.AddComponent<Button>();
            button.targetGraphic = back;
            Text text = Label("Text", (RectTransform)row.transform, 14, TextAnchor.MiddleLeft,
                secondary ? Ink : Accent, FontStyle.Bold);
            Place(text.rectTransform, 0f, 0f, 1f, 1f, new Vector2(Pixels(12f), Pixels(6f)),
                new Vector2(-Pixels(12f), -Pixels(6f)));
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.text = "▸ " + caption;
            row.AddComponent<LayoutElement>().preferredHeight = Mathf.Max(_actionHeight,
                MeasureHeight(text, _rowWidth - Pixels(24f)) + Pixels(12f));
            button.onClick.AddListener(() => { onClick(); _refreshAt = Time.unscaledTime + 0.4f; });
            _rows.Add(row);
        }

        private void AddCard(string title, string body, List<(string, System.Action)> actions)
        {
            var row = new GameObject("Card", typeof(RectTransform));
            row.transform.SetParent(_list, false);
            var element = row.AddComponent<LayoutElement>();
            row.AddComponent<Image>().color = RowBg;
            float inset = Pixels(8f);
            float gap = Pixels(6f);
            float contentWidth = Mathf.Max(Pixels(1f), _rowWidth - inset * 2f);
            float y = inset;

            Text head = Label("Title", (RectTransform)row.transform, 14, TextAnchor.UpperLeft, Ink, FontStyle.Bold);
            head.horizontalOverflow = HorizontalWrapMode.Wrap;
            head.text = title;
            float titleHeight = MeasureHeight(head, contentWidth);
            Place(head.rectTransform, 0f, 1f, 1f, 1f, new Vector2(inset, -y - titleHeight), new Vector2(-inset, -y));
            y += titleHeight + gap;

            if (!string.IsNullOrEmpty(body))
            {
                Text text = Label("Body", (RectTransform)row.transform, 14, TextAnchor.UpperLeft, InkDim);
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
                text.text = body;
                float bodyHeight = MeasureHeight(text, contentWidth);
                Place(text.rectTransform, 0f, 1f, 1f, 1f, new Vector2(inset, -y - bodyHeight), new Vector2(-inset, -y));
                y += bodyHeight + gap;
            }

            if (actions != null && actions.Count > 0)
            {
                // Measure labels in the same font used to draw them. Pack one
                // row at a time; an oversized caption wraps inside the card.
                var buttons = new List<(RectTransform Rect, float Width)>();
                float x = 0f;
                float rowHeight = 0f;
                foreach ((string caption, System.Action onClick) in actions)
                {
                    Button button = TextButton("Action", (RectTransform)row.transform, caption, 14, out Text label);
                    var rect = (RectTransform)button.transform;
                    label.horizontalOverflow = HorizontalWrapMode.Wrap;
                    float width = Mathf.Min(contentWidth, Mathf.Max(Pixels(96f), MeasureWidth(label) + Pixels(24f)));
                    float height = Mathf.Max(_actionHeight, MeasureHeight(label, width - Pixels(24f)) + Pixels(12f));
                    if (buttons.Count > 0 && x + width > contentWidth)
                    {
                        PlaceActionRow(buttons, inset, y, gap, rowHeight);
                        y += rowHeight + gap;
                        buttons.Clear();
                        x = rowHeight = 0f;
                    }
                    buttons.Add((rect, width));
                    x += width + gap;
                    rowHeight = Mathf.Max(rowHeight, height);
                    button.GetComponent<Image>().color = OptionBg;
                    label.color = Accent;
                    System.Action act = onClick;
                    button.onClick.AddListener(() => { act(); _refreshAt = Time.unscaledTime + 0.4f; });
                }
                PlaceActionRow(buttons, inset, y, gap, rowHeight);
                y += rowHeight;
            }

            element.preferredHeight = y + inset;
            _rows.Add(row);
        }

        private static void PlaceActionRow(List<(RectTransform Rect, float Width)> buttons,
            float inset, float top, float gap, float height)
        {
            float x = inset;
            foreach (var button in buttons)
            {
                button.Rect.anchorMin = button.Rect.anchorMax = new Vector2(0f, 1f);
                button.Rect.pivot = new Vector2(0f, 1f);
                button.Rect.anchoredPosition = new Vector2(x, -top);
                button.Rect.sizeDelta = new Vector2(button.Width, height);
                x += button.Width + gap;
            }
        }

        private static RectTransform Child(string name, RectTransform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(RectTransform rect, float inset)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
        }

        private static void Place(RectTransform rect, float minX, float minY, float maxX, float maxY,
                                  Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = new Vector2(minX, minY);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }

        private Text Label(string name, RectTransform parent, int size, TextAnchor anchor,
                                  Color color, FontStyle style = FontStyle.Normal)
        {
            RectTransform rect = Child(name, parent);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = RoaUiFont.Default;
            text.fontSize = FontPixels(size);
            text.alignment = anchor;
            text.color = color;
            text.fontStyle = style;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        private Button TextButton(string name, RectTransform parent, string caption, int size, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0.3f);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            label = Label("Label", (RectTransform)go.transform, size, TextAnchor.MiddleCenter, Ink);
            Place(label.rectTransform, 0f, 0f, 1f, 1f, new Vector2(Pixels(12f), Pixels(6f)),
                new Vector2(-Pixels(12f), -Pixels(6f)));
            label.text = caption;
            return button;
        }
    }
}
