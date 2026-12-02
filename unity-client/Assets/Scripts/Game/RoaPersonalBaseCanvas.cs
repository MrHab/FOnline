using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>Личный, невидимый на карте мира дом и серверный режим строительства.</summary>
    [DisallowMultipleComponent]
    public sealed partial class RoaPersonalBaseCanvas : MonoBehaviour
    {
        private readonly Dictionary<string, GameObject> _worldObjects = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, GameObject> _residentViews = new Dictionary<string, GameObject>();
        private RoaGameBootstrap _bootstrap;
        private RoaSocketClient _socket;
        private JObject _state;
        private Canvas _canvas;
        private GameObject _window;
        private RectTransform _list;
        private ScrollRect _scroll;
        private Button _residentsShortcut;
        private int _residentsHeader = -1;
        private Text _summary;
        private Text _status;
        private GameObject _preview;
        private JObject _selectedBuild;
        private float _rotation;
        private bool _pending;
        private readonly ActionFeedback _actionFeedback = new ActionFeedback();

        private sealed class ActionFeedback
        {
            private long _version;
            private string _sessionId, _originRoom, _action, _expectedRoom;
            private bool _timedOut, _hasSessionContext;
            public bool Pending { get; private set; }
            public string Message { get; private set; } = string.Empty;

            public void Reset()
            {
                _version++;
                _sessionId = _originRoom = _action = _expectedRoom = null;
                _timedOut = _hasSessionContext = false;
                Pending = false;
                Message = string.Empty;
            }

            public long Begin(string sessionId, string originRoom, string action, string expectedRoom)
            {
                _version++;
                _sessionId = sessionId;
                _originRoom = originRoom;
                _action = action;
                _expectedRoom = expectedRoom;
                _timedOut = false;
                _hasSessionContext = true;
                Pending = true;
                Message = "Сервер проверяет…";
                return _version;
            }

            public bool Complete(long version, bool ok, bool timeout, string error)
            {
                if (version != _version || _action == null) return false;
                Pending = false;
                Message = ok ? "Готово." : error ?? "Действие отклонено.";
                _timedOut = !ok && timeout;
                // An explicit server refusal is final, even if another room transfer follows.
                if (!_timedOut) _action = null;
                return true;
            }

            public bool ObserveLocation(string sessionId, string roomId, string locationId)
            {
                if (_hasSessionContext && _sessionId != sessionId)
                {
                    Reset();
                    return true;
                }
                // Only own enter has a destination instance known before the request.
                // Guest-account resolution and leave-room selection are server-only: ACK wins.
                if (_action != "enter" || !_timedOut || string.IsNullOrEmpty(_originRoom)
                    || string.IsNullOrEmpty(_expectedRoom) || roomId != _expectedRoom
                    || roomId == _originRoom || locationId != "personalBase") return false;
                _version++;
                Pending = false;
                Message = "Вход в убежище подтверждён.";
                _action = null;
                return true;
            }
        }

        private bool _mobileScale;
        private GameObject _placementOverlay;
        private RectTransform _placementBar;
        private Text _placementHint;
        private Button _placementConfirm;
        private bool _buildPositionSelected;
        private int _placementPointerId = int.MinValue;
        private PointerEventData _placementPointer;
        private EventSystem _placementEventSystem;
        private readonly List<RaycastResult> _placementHits = new List<RaycastResult>();

        private bool MobileLayout => _bootstrap?.MobileControls?.ControlsEnabled ?? Application.isMobilePlatform;

        public bool IsOpen => _window != null && _window.activeInHierarchy;
        private int _placementConsumedFrame = -1;
        internal bool CapturesPlacementInput => _preview != null || _placementConsumedFrame == Time.frameCount;

        public string Summary
        {
            get
            {
                if (_state == null) return "Запись убежища ещё не получена.";
                if (_state["available"]?.Value<bool>() != true) return "Получите участок по заданию Актова в Ключах или оплатите оформление в безопасном поселении.";
                string tier = _state["tierProfile"]?["displayName"]?.ToString() ?? "Схрон";
                return tier + " · объектов " + (_state["objectCount"]?.Value<int>() ?? 0)
                    + " · энергия " + Signed(_state["energy"]?.Value<int>() ?? 0)
                    + " · вода " + Signed(_state["water"]?.Value<int>() ?? 0);
            }
        }

        public void Configure(RoaGameBootstrap bootstrap, RoaSocketClient socket)
        {
            CancelBuild();
            if (_socket != null) Unsubscribe();
            _actionFeedback.Reset();
            _pending = false;
            if (_status != null) _status.text = string.Empty;
            if (_socket != socket)
            {
                _state = null;
                _rowsDirty = true;
            }
            _bootstrap = bootstrap;
            _socket = socket;
            BuildUi();
            Subscribe();
        }

        public void Open()
        {
            BuildUi();
            RoaGameBootstrap.FocusGameplayWindow(this);
            _window.SetActive(true);
            RequestState();
            RefreshUi();
        }

        public void Close()
        {
            CancelBuild();
            if (_window != null) _window.SetActive(false);
        }

        private void Subscribe()
        {
            if (_socket == null) return;
            _socket.OnPersonalBaseState += ApplyState;
            _socket.OnJoined += HandleJoined;
        }

        private void Unsubscribe()
        {
            if (_socket == null) return;
            _socket.OnPersonalBaseState -= ApplyState;
            _socket.OnJoined -= HandleJoined;
        }

        private void OnDestroy()
        {
            _actionFeedback.Reset();
            CancelBuild();
            Unsubscribe();
            ClearWorldObjects();
        }

        private void OnDisable() { CancelBuild(); }
        private void OnApplicationFocus(bool focused) { if (!focused) CancelBuild(); }
        private void OnApplicationPause(bool paused) { if (paused) CancelBuild(); }

        private void HandleJoined(JoinAck _)
        {
            CancelBuild();
            if (_state != null && (_stateRoom != _socket?.Session?.RoomId || _stateSession != _socket?.Session?.Id))
            {
                _state = null;
                _rowsDirty = true;
                _occupiedPlots.Clear();
                ClearWorldObjects();
                if (IsOpen) RefreshUi();
            }
            ReconcileActionFeedback();
            RequestState();
        }

        private void RequestState()
        {
            if (_socket == null || _socket.Phase != RoaSocketClient.ConnectionPhase.Joined) return;
            RoaSocketClient socket = _socket;
            string sessionId = socket.Session?.Id, roomId = socket.Session?.RoomId;
            socket.EmitWithAck("requestPersonalBaseState", new Dictionary<string, object>(), ack =>
            {
                if (this == null || _socket != socket || socket.Session?.Id != sessionId || socket.Session?.RoomId != roomId) return;
                JObject state = ack?["state"] as JObject;
                if (state != null) ApplyState(state);
            });
        }

        private void ApplyState(JObject state)
        {
            if (state == null) return;
            ReconcileActionFeedback();
            string room = _socket?.Session?.RoomId;
            string session = _socket?.Session?.Id;
            if (_stateRoom == room && _stateSession == session && JToken.DeepEquals(_state, state))
            {
                if (IsOpen) RefreshUi();
                return;
            }
            _state = state;
            _stateRoom = room;
            _stateSession = session;
            _rowsDirty = true;
            if (IsOpen) RefreshUi();
            else if (_rows.Count != 0)
            {
                _rows.Clear();
                foreach (RowView view in _rowViews) view.Click = null;
            }
            RenderWorldObjects();
            if (_preview != null)
            {
                if (AtPersonalBase() && HasAccess("build")) RefreshParcel();
                else CancelBuild();
            }
            RenderResidents();
        }

        private bool AtPersonalBase()
        {
            return _socket?.Session != null && _socket.Session.LocationId == "personalBase";
        }

        private bool IsOwner() { return _state?["isOwner"]?.Value<bool>() == true; }
        private bool HasAccess(string key) { return _state?["access"]?[key]?.Value<bool>() == true; }

        private void LateUpdate()
        {
            if (_canvas == null || _window == null) return;
            bool placing = _preview != null && _selectedBuild != null;
            if (!_window.activeSelf && !placing) return;
            bool mobile = MobileLayout;
            if (mobile != _mobileScale)
            {
                ApplyUiScale(_canvas.GetComponent<CanvasScaler>(), mobile);
                ((RectTransform)_window.transform.Find("Close")).SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, mobile ? 48f : 42f);
                _mobileScale = mobile;
            }
            if (placing) SetMobilePlacementVisible(mobile);
            if (_placementOverlay != null && _placementOverlay.activeSelf) LayoutMobilePlacement();
            if (!_window.activeSelf) return;
            // Keep the title/close button inside short landscape screens while
            // the existing scroll view retains every construction row.
            Rect available = ((RectTransform)_canvas.transform).rect;
            RectTransform window = (RectTransform)_window.transform;
            window.sizeDelta = new Vector2(Mathf.Min(720f, Mathf.Max(0f, available.width - 32f)),
                Mathf.Min(720f, Mathf.Max(0f, available.height - 32f)));
            if (_summary != null) _summary.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                Mathf.Max(0f, window.rect.width - (_residentsShortcut.gameObject.activeSelf ? 198f : 110f)));
            if (_status != null) _status.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                Mathf.Max(0f, window.rect.width - 24f));
            RefreshUi();
        }

        private void Update()
        {
            if (_preview == null || _selectedBuild == null)
            {
                if (_placementOverlay != null && _placementOverlay.activeSelf) CancelBuild();
                return;
            }
            if (!AtPersonalBase() || !HasAccess("build")) { CancelBuild(); return; }
            SetMobilePlacementVisible(MobileLayout);
            // Touch chooses a position through the UI surface. In particular,
            // pressing an action button must not move the preview under it.
            if (MobileLayout) return;
            MoveBuildPreview(Input.mousePosition, false);
            if (Input.GetKeyDown(KeyCode.R)) RotateBuild();
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)) CancelBuild();
            else if (Input.GetMouseButtonDown(0) && (EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject())) ConfirmBuild();
        }

        private bool MoveBuildPreview(Vector2 screenPoint, bool selected)
        {
            Camera camera = _bootstrap?.CameraRig != null ? _bootstrap.CameraRig.GetComponent<Camera>() : Camera.main;
            if (camera != null)
            {
                Ray ray = camera.ScreenPointToRay(screenPoint);
                var plane = new Plane(Vector3.up, Vector3.zero);
                float distance;
                if (plane.Raycast(ray, out distance))
                {
                    Vector3 point = ray.GetPoint(distance);
                    point.x = Mathf.Floor(point.x + 0.5f);
                    point.y = 0f;
                    point.z = Mathf.Floor(point.z + 0.5f);
                    bool changed = _preview.transform.position != point;
                    _preview.transform.position = point;
                    if (selected) _buildPositionSelected = true;
                    if (selected || changed) RefreshFootprint();
                    return true;
                }
            }
            return false;
        }

        private void RotateBuild()
        {
            if (_preview == null || _selectedBuild == null || _pending) return;
            _rotation = (_rotation + 90f) % 360f;
            _preview.transform.rotation = Quaternion.Euler(0f, _rotation, 0f);
            RefreshFootprint();
        }

        private void BeginBuild(JObject profile)
        {
            if (_pending) return;
            if (!AtPersonalBase() || !HasAccess("build")) { _status.text = "Для строительства нужен доступ владельца."; return; }
            CancelBuild();
            _selectedBuild = (JObject)profile.DeepClone();
            _rotation = 0f;
            _preview = CreateBaseObject(profile, true);
            if (_preview == null) { _status.text = "Модель постройки не найдена."; _selectedBuild = null; return; }
            _preview.name = "BaseBuildPreview:" + profile["id"];
            BeginPlacementGuides(profile);
            _window.SetActive(false);
            if (MobileLayout)
            {
                _bootstrap?.MobileControls?.Clear();
                SetMobilePlacementVisible(true);
                MoveBuildPreview(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
            }
        }

        private void ConfirmBuild()
        {
            if (_pending || _preview == null || _selectedBuild == null) return;
            if (!AtPersonalBase() || !HasAccess("build")) { CancelBuild(); return; }
            bool mobile = MobileLayout;
            if (mobile && !_buildPositionSelected) return;
            if (_placementProblem != null)
            {
                _bootstrap.GetComponent<RoaCombatFeedbackCanvas>()?.ShowNotice(_placementProblem, BlockedOutline);
                return;
            }
            Vector3 point = _preview.transform.position;
            SendAction(new Dictionary<string, object>
            {
                ["action"] = "build", ["typeId"] = _selectedBuild["id"]?.ToString() ?? string.Empty,
                ["x"] = point.x, ["z"] = point.z, ["rotation"] = _rotation
            }, true);
            CancelBuild();
            // Keep the real server's acceptance/refusal visible on touch.
            if (mobile && _window != null) _window.SetActive(true);
        }

        private void CancelBuild()
        {
            if (_preview != null) _placementConsumedFrame = Time.frameCount;
            EndPlacementGuides();
            if (_preview != null) Destroy(_preview);
            _preview = null;
            _selectedBuild = null;
            _buildPositionSelected = false;
            _placementPointerId = int.MinValue;
            _placementHits.Clear();
            if (_placementOverlay != null) _placementOverlay.SetActive(false);
            if (_placementConfirm != null) _placementConfirm.interactable = false;
        }

        private void SetMobilePlacementVisible(bool visible)
        {
            if (visible && _placementOverlay == null) BuildMobilePlacementUi();
            if (_placementOverlay == null || _placementOverlay.activeSelf == visible) return;
            _placementPointerId = int.MinValue;
            if (visible)
            {
                _buildPositionSelected = false;
                _placementConfirm.interactable = false;
                _placementHint.text = "Коснитесь земли или потяните макет · затем «Построить»";
            }
            _placementOverlay.SetActive(visible);
        }

        private void BuildMobilePlacementUi()
        {
            _placementOverlay = new GameObject("MobileBasePlacement", typeof(RectTransform), typeof(Image), typeof(EventTrigger));
            _placementOverlay.transform.SetParent(_canvas.transform, false);
            RectTransform surface = (RectTransform)_placementOverlay.transform;
            surface.anchorMin = Vector2.zero; surface.anchorMax = Vector2.one;
            surface.offsetMin = surface.offsetMax = Vector2.zero;
            _placementOverlay.GetComponent<Image>().color = Color.clear;
            EventTrigger trigger = _placementOverlay.GetComponent<EventTrigger>();
            var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(data => BeginPlacementPointer((PointerEventData)data)); trigger.triggers.Add(down);
            var drag = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
            drag.callback.AddListener(data => MovePlacementPointer((PointerEventData)data)); trigger.triggers.Add(drag);
            var up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
            up.callback.AddListener(data => { if (((PointerEventData)data).pointerId == _placementPointerId) _placementPointerId = int.MinValue; }); trigger.triggers.Add(up);
            _placementBar = new GameObject("PlacementActions", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            _placementBar.SetParent(surface, false); _placementBar.GetComponent<Image>().color = new Color(0.035f, 0.075f, 0.055f, 0.98f);
            _placementBar.anchorMin = _placementBar.anchorMax = new Vector2(0.5f, 0f); _placementBar.pivot = new Vector2(0.5f, 0f);
            _placementHint = Label(_placementBar, "PlacementHint", 14, TextAnchor.MiddleCenter);
            _placementHint.rectTransform.anchorMin = new Vector2(0f, 1f); _placementHint.rectTransform.anchorMax = Vector2.one;
            _placementHint.rectTransform.pivot = new Vector2(0.5f, 1f); _placementHint.rectTransform.offsetMin = new Vector2(8f, -32f); _placementHint.rectTransform.offsetMax = new Vector2(-8f, 0f);
            var buttons = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup)).GetComponent<RectTransform>(); buttons.SetParent(_placementBar, false);
            buttons.anchorMin = Vector2.zero; buttons.anchorMax = new Vector2(1f, 0f); buttons.pivot = new Vector2(0.5f, 0f); buttons.offsetMin = new Vector2(8f, 8f); buttons.offsetMax = new Vector2(-8f, 56f);
            var layout = buttons.GetComponent<HorizontalLayoutGroup>(); layout.spacing = 8f; layout.childControlWidth = true; layout.childForceExpandWidth = true; layout.childControlHeight = true; layout.childForceExpandHeight = true;
            Button rotate = Button(buttons, "RotateBuild", "ПОВОРОТ 90°", out _); rotate.onClick.AddListener(RotateBuild);
            _placementConfirm = Button(buttons, "ConfirmBuild", "ПОСТРОИТЬ", out _); _placementConfirm.onClick.AddListener(ConfirmBuild);
            Button cancel = Button(buttons, "CancelBuild", "ОТМЕНА", out _); cancel.onClick.AddListener(CancelBuild);
            foreach (Button button in new[] { rotate, _placementConfirm, cancel }) button.gameObject.AddComponent<LayoutElement>().minWidth = 0f;
            _placementOverlay.SetActive(false);
        }

        private void LayoutMobilePlacement()
        {
            Rect rect = ((RectTransform)_canvas.transform).rect;
            Rect safe = Screen.safeArea;
            float left = safe.xMin / Mathf.Max(1, Screen.width) * rect.width;
            float right = safe.xMax / Mathf.Max(1, Screen.width) * rect.width;
            _placementBar.sizeDelta = new Vector2(Mathf.Min(660f, Mathf.Max(0f, right - left - 24f)), 96f);
            _placementBar.anchoredPosition = new Vector2((left + right - rect.width) * 0.5f, safe.yMin / Mathf.Max(1, Screen.height) * rect.height + 16f);
        }

        private void BeginPlacementPointer(PointerEventData pointer)
        {
            if (_placementPointerId != int.MinValue || pointer.button != PointerEventData.InputButton.Left) return;
            _placementPointerId = pointer.pointerId;
            MovePlacementPointer(pointer);
        }

        private void MovePlacementPointer(PointerEventData pointer)
        {
            if (!MobileLayout || _preview == null || _selectedBuild == null || pointer.pointerId != _placementPointerId) return;
            EventSystem events = EventSystem.current;
            if (events == null) return;
            if (_placementPointer == null || _placementEventSystem != events)
            {
                _placementEventSystem = events;
                _placementPointer = new PointerEventData(events);
            }
            _placementPointer.Reset(); _placementPointer.position = pointer.position; _placementHits.Clear(); events.RaycastAll(_placementPointer, _placementHits);
            // A drag may cross the action bar; never reinterpret its buttons as ground.
            if (_placementHits.Count == 0 || _placementHits[0].gameObject != _placementOverlay) return;
            MoveBuildPreview(pointer.position, true);
        }

        private void SendAction(Dictionary<string, object> payload, bool reopen = false)
        {
            if (_pending || _socket == null) return;
            if (!payload.ContainsKey("requestId")) payload["requestId"] = Guid.NewGuid().ToString("N");
            RoaSocketClient socket = _socket;
            string action = payload["action"]?.ToString();
            string ownerAccountId = _state?["isOwner"]?.Value<bool>() == true ? _state["ownerAccountId"]?.ToString() : null;
            string expectedRoom = action == "enter" && !string.IsNullOrEmpty(ownerAccountId)
                ? "personalBase#" + ownerAccountId.Substring(0, Math.Min(80, ownerAccountId.Length)) : null;
            long version = _actionFeedback.Begin(socket.Session?.Id, socket.Session?.RoomId, action, expectedRoom);
            _pending = true;
            if (_status != null) _status.text = _actionFeedback.Message;
            socket.EmitWithAck("personalBaseAction", payload, ack =>
            {
                if (this == null || _socket != socket) return;
                bool ok = ack?["ok"]?.Value<bool>() == true;
                if (!_actionFeedback.Complete(version, ok, ack?["timeout"]?.Value<bool>() == true, ack?["error"]?.ToString())) return;
                _pending = _actionFeedback.Pending;
                if (_status != null) _status.text = _actionFeedback.Message;
                if (ok)
                {
                    JObject state = ack["state"] as JObject;
                    if (state != null) ApplyState(state);
                    if (reopen) Open();
                }
                else if (ack?["timeout"]?.Value<bool>() == true) ReconcileActionFeedback();
            });
        }

        private void ReconcileActionFeedback()
        {
            if (!_actionFeedback.ObserveLocation(_socket?.Session?.Id, _socket?.Session?.RoomId, _socket?.Session?.LocationId)) return;
            _pending = _actionFeedback.Pending;
            if (_status != null) _status.text = _actionFeedback.Message;
        }

        private void RefreshUi()
        {
            if (!IsOpen) return;
            bool atBase = AtPersonalBase(), mobile = MobileLayout;
            if (!_rowsDirty && _listAtBase == atBase && _listMobile == mobile && BagMatches())
            {
                UpdateVisibleRows();
                return;
            }
            _listAtBase = atBase;
            _listMobile = mobile;
            _rowsDirty = false;
            RememberBag();
            _summary.text = Summary;
            _rows.Clear();
            _residentsHeader = -1;
            CollectRows();
            _residentsShortcut.gameObject.SetActive(_residentsHeader >= 0);
            SetListHeight();
            UpdateVisibleRows(true);
        }

        private void CollectRows()
        {
            if (_state == null) return;
            bool available = _state["available"]?.Value<bool>() == true;
            if (!available)
            {
                AddHeader("ПРАВО НА ВОЗДУХ");
                JArray outcomes = _state["catalog"]?["rightsQuest"]?["outcomes"] as JArray;
                foreach (JToken token in outcomes ?? new JArray())
                {
                    if (!(token is JObject outcome)) continue;
                    AddAction(outcome["displayName"]?.ToString() ?? "Оформить",
                        "Цена: " + RoaBuildingTierUi.Cost(outcome["cost"] as JObject) + "\n"
                        + (outcome["consequence"]?.ToString() ?? string.Empty),
                        () => SendAction(new Dictionary<string, object> { ["action"] = "resolveRights", ["outcomeId"] = outcome["id"]?.ToString() ?? "official" }), 112f);
                }
                return;
            }
            if (!AtPersonalBase())
            {
                AddAction("ВОЙТИ В УБЕЖИЩЕ", "Доступно только из спокойного безопасного поселения.",
                    () => SendAction(new Dictionary<string, object> { ["action"] = "enter" }));
                return;
            }
            bool isOwner = IsOwner();
            AddAction("ВЫЙТИ К ТРАКТУ", "Возвращение в последнее безопасное поселение.",
                () => SendAction(new Dictionary<string, object> { ["action"] = "leave" }));
            AddHeader(isOwner ? "ВЫ — ВЛАДЕЛЕЦ" : "ГОСТЕВОЙ ДОСТУП"
                + " · стройка " + (HasAccess("build") ? "да" : "нет")
                + " · склад " + (HasAccess("storage") ? "да" : "нет")
                + " · станции " + (HasAccess("stations") ? "да" : "нет"));
            if (isOwner)
            {
                int tier = _state["tier"]?.Value<int>() ?? 1;
                if (_state["nextBaseUpgrade"] is JObject next)
                    AddAction("УБЕЖИЩЕ T" + tier + " → T" + next["level"],
                        "Нужно: " + RoaBuildingTierUi.Cost(next["upgradeCost"] as JObject)
                        + "\nПостройки: " + next["objectLimit"] + " · станции: " + next["stationLimit"] + " · жители: " + next["residentLimit"],
                        () => SendAction(new Dictionary<string, object> { ["action"] = "upgrade", ["expectedFromTier"] = tier }), 92f);
                else AddNote("УБЕЖИЩЕ T5 · достигнут максимальный уровень");
                AddHeader("УЛУЧШЕНИЯ ПОСТРОЕК");
                var names = new Dictionary<string, string>();
                if (_state["catalog"]?["objects"] is JArray profiles)
                    foreach (JObject profile in profiles.Children<JObject>())
                    {
                        string key = profile.Value<string>("id");
                        if (key != null) names[key] = profile.Value<string>("displayName") ?? key;
                    }
                if (_state["objects"] is JArray objects)
                    foreach (JObject placed in objects.Children<JObject>())
                    {
                        string typeId = placed.Value<string>("typeId") ?? string.Empty;
                        AddBuildingRow(placed, names.TryGetValue(typeId, out string name) ? name : typeId);
                    }
            }
            if (HasAccess("build"))
            {
                AddHeader(MobileLayout ? "СТРОИТЕЛЬСТВО · коснитесь места, затем «Построить»" : "СТРОИТЕЛЬСТВО · ЛКМ поставить · R повернуть · ПКМ отменить");
                foreach (JToken token in (_state["catalog"]?["objects"] as JArray) ?? new JArray())
                {
                    if (!(token is JObject profile)) continue;
                    string cost = RoaBuildingTierUi.Cost(profile["cost"] as JObject);
                    string details = ConstructionCategory(profile["category"]?.ToString()) + " · "
                        + (cost.Length == 0 ? "без материалов" : cost);
                    AddAction(profile["displayName"]?.ToString() ?? profile["id"]?.ToString(), details, () => BeginBuild(profile));
                }
            }
            if (HasAccess("stations"))
            {
                int activeJobs = 0;
                foreach (JToken token in (_state["jobs"] as JArray) ?? new JArray())
                    if (token is JObject row && row["claimed"]?.Value<bool>() != true) activeJobs++;
                AddHeader("ПРОИЗВОДСТВО · очередь " + activeJobs + "/" + (_state["jobQueueLimit"]?.Value<int>() ?? 4));
                foreach (JToken token in (_state["catalog"]?["jobs"] as JArray) ?? new JArray())
                {
                    if (!(token is JObject job)) continue;
                    AddAction(job["displayName"]?.ToString() ?? "Работа", "Выполняется офлайн по серверному времени.",
                        () => SendAction(new Dictionary<string, object> { ["action"] = "startJob", ["typeId"] = job["id"]?.ToString() ?? string.Empty }));
                }
                foreach (JToken token in (_state["jobs"] as JArray) ?? new JArray())
                {
                    if (!(token is JObject job) || job["ready"]?.Value<bool>() != true) continue;
                    AddAction("ЗАБРАТЬ ГОТОВОЕ", job["typeId"]?.ToString() ?? string.Empty,
                        () => SendAction(new Dictionary<string, object> { ["action"] = "claimJob", ["jobId"] = job["id"]?.ToString() ?? string.Empty }));
                }
            }
            if (HasAccess("storage"))
            {
                AddHeader("СКЛАД БАЗЫ · " + (_state["storageUsed"]?.Value<int>() ?? 0)
                    + "/" + (_state["storageCapacity"]?.Value<int>() ?? 500));
                if (_state["inventory"] is JObject baseInventory)
                    foreach (JProperty entry in baseInventory.Properties())
                    {
                        string itemId = entry.Name;
                        int qty = entry.Value.Value<int>();
                        AddAction("ЗАБРАТЬ · " + RoaItemData.Name(itemId), "На складе: " + qty,
                            () => SendAction(new Dictionary<string, object> { ["action"] = "withdraw", ["itemId"] = itemId, ["qty"] = 1 }));
                    }
                if (_bootstrap?.Inventory != null)
                    foreach (RoaInventory.Row row in _bootstrap.Inventory.Items)
                    {
                        string itemId = row.Id;
                        int qty = row.Qty;
                        if (string.IsNullOrEmpty(itemId) || itemId == "fists" || qty <= 0) continue;
                        AddAction("ПОЛОЖИТЬ · " + RoaItemData.Name(itemId), "В рюкзаке: " + qty,
                            () => SendAction(new Dictionary<string, object> { ["action"] = "deposit", ["itemId"] = itemId, ["qty"] = 1 }));
                    }
            }
            if (isOwner)
            {
                _residentsHeader = _rows.Count;
                AddHeader("ЖИТЕЛИ · ОСТАЮТСЯ НА БАЗЕ И НЕ ХОДЯТ С ИГРОКОМ");
                JObject residentPopulation = _state["residentPopulation"] as JObject;
                JObject residentStates = residentPopulation?["states"] as JObject;
                // Что база даёт сейчас: сумма вклада работающих жителей.
                string contribution = ResidentBonusLabel(residentPopulation?["bonuses"] as JObject);
                AddNote("ВКЛАД БАЗЫ: " + (string.IsNullOrEmpty(contribution) ? "пока ничего — назначьте жителей" : contribution));
                var activeResidents = new HashSet<string>();
                foreach (JToken id in (residentPopulation?["bonuses"]?["activeResidentIds"] as JArray) ?? new JArray())
                    activeResidents.Add(id?.ToString() ?? string.Empty);
                foreach (JToken token in (residentPopulation?["candidates"] as JArray) ?? new JArray())
                {
                    if (!(token is JObject resident)) continue;
                    string residentId = resident["id"]?.ToString() ?? string.Empty;
                    JObject residentState = residentStates?[residentId] as JObject;
                    bool recruited = residentState?["recruited"]?.Value<bool>() == true;
                    bool assigned = residentState?["assigned"]?.Value<bool>() == true;
                    string nextAction = !recruited ? "recruit" : assigned ? "unassign" : "assign";
                    string verb = !recruited ? "ПРИНЯТЬ" : assigned ? "ОСВОБОДИТЬ МЕСТО" : "НАЗНАЧИТЬ";
                    AddAction(verb + " · " + (resident["displayName"]?.ToString() ?? residentId),
                        ResidentRowText(resident, residentState, activeResidents.Contains(residentId)),
                        () => SendAction(new Dictionary<string, object> { ["action"] = "resident", ["residentAction"] = nextAction, ["residentId"] = residentId }),
                        ResidentRowHeight);
                    if (recruited && residentState?["personalQuestStarted"]?.Value<bool>() != true)
                        AddAction("ОТКРЫТЬ ЛИЧНОЕ ДЕЛО · " + (resident["personalQuestName"]?.ToString() ?? string.Empty), resident["bark"]?.ToString() ?? string.Empty,
                            () => SendAction(new Dictionary<string, object> { ["action"] = "resident", ["residentAction"] = "startQuest", ["residentId"] = residentId }));
                    else if (recruited && residentState?["personalQuestCompleted"]?.Value<bool>() != true)
                        AddAction("ЗАВЕРШИТЬ ЛИЧНОЕ ДЕЛО · " + (resident["personalQuestName"]?.ToString() ?? string.Empty),
                            PersonalQuestTaskText(resident),
                            () => SendAction(new Dictionary<string, object> { ["action"] = "resident", ["residentAction"] = "completeQuest", ["residentId"] = residentId }),
                            ResidentRowHeight);
                }
            }
        }

        private void RenderWorldObjects()
        {
            _occupiedPlots.Clear();
            if (!AtPersonalBase()) { ClearWorldObjects(); return; }
            var present = new HashSet<string>();
            JObject[] catalog = ((_state?["catalog"]?["objects"] as JArray) ?? new JArray()).ToObject<JObject[]>();
            var profiles = new Dictionary<string, JObject>();
            foreach (JObject row in catalog) profiles[row["id"]?.ToString() ?? string.Empty] = row;
            foreach (JToken token in (_state?["objects"] as JArray) ?? new JArray())
            {
                if (!(token is JObject row)) continue;
                string id = row["id"]?.ToString();
                string typeId = row["typeId"]?.ToString();
                if (string.IsNullOrEmpty(id) || !profiles.TryGetValue(typeId ?? string.Empty, out JObject profile)) continue;
                _occupiedPlots.Add(PlacementRect(row.Value<float>("x"), row.Value<float>("z"),
                    FootprintSize(profile), row.Value<float>("rotation")));
                present.Add(id);
                if (!_worldObjects.TryGetValue(id, out GameObject view))
                {
                    view = CreateBaseObject(profile, false);
                    if (view == null) continue;
                    view.name = "PersonalBaseObject:" + id;
                    _worldObjects[id] = view;
                }
                view.transform.position = new Vector3(row["x"]?.Value<float>() ?? 0f, 0f, row["z"]?.Value<float>() ?? 0f);
                view.transform.rotation = Quaternion.Euler(0f, row["rotation"]?.Value<float>() ?? 0f, 0f);
            }
            foreach (string id in new List<string>(_worldObjects.Keys))
                if (!present.Contains(id)) { Destroy(_worldObjects[id]); _worldObjects.Remove(id); }
        }

        private void ClearWorldObjects()
        {
            foreach (GameObject view in _worldObjects.Values) if (view != null) Destroy(view);
            _worldObjects.Clear();
            foreach (GameObject view in _residentViews.Values) if (view != null) Destroy(view);
            _residentViews.Clear();
        }

        private void RenderResidents()
        {
            if (!AtPersonalBase()) return;
            var present = new HashSet<string>();
            JArray assigned = _state?["residentPopulation"]?["assigned"] as JArray;
            JArray candidates = _state?["residentPopulation"]?["candidates"] as JArray;
            int index = 0;
            foreach (JToken idToken in assigned ?? new JArray())
            {
                string id = idToken?.ToString() ?? string.Empty;
                JObject profile = null;
                foreach (JToken candidate in candidates ?? new JArray()) if (candidate?["id"]?.ToString() == id) { profile = candidate as JObject; break; }
                if (string.IsNullOrEmpty(id) || profile == null) continue;
                present.Add(id);
                if (!_residentViews.TryGetValue(id, out GameObject view))
                {
                    view = new GameObject("BaseResident:" + id);
                    view.name = "BaseResident:" + id;
                    var collider = view.AddComponent<CapsuleCollider>();
                    collider.radius = 0.36f; collider.height = 1.8f; collider.center = Vector3.up * 0.9f;
                    GameObject modelRoot = new GameObject("View"); modelRoot.transform.SetParent(view.transform, false);
                    RoaCharacterView characterView = modelRoot.AddComponent<RoaCharacterView>();
                    _ = LoadResidentModel(characterView, id, index);
                    GameObject nameGo = new GameObject("Name"); nameGo.transform.SetParent(view.transform, false); nameGo.transform.localPosition = Vector3.up * 1.35f;
                    TextMesh name = nameGo.AddComponent<TextMesh>(); name.text = (profile["displayName"]?.ToString() ?? id) + "\n" + (profile["roleName"]?.ToString() ?? string.Empty); name.fontSize = 36; name.characterSize = 0.055f; name.anchor = TextAnchor.MiddleCenter; name.alignment = TextAlignment.Center; name.color = new Color(0.8f, 0.92f, 0.72f);
                    _residentViews[id] = view;
                }
                JObject workObject = null;
                JArray requiredObjects = profile["requiredObjectTypeIds"] as JArray;
                foreach (JToken placedToken in (_state?["objects"] as JArray) ?? new JArray())
                {
                    if (!(placedToken is JObject placed) || requiredObjects == null) continue;
                    foreach (JToken required in requiredObjects)
                        if (placed["typeId"]?.ToString() == required?.ToString()) { workObject = placed; break; }
                    if (workObject != null) break;
                }
                if (workObject != null)
                {
                    float side = index % 2 == 0 ? 1.15f : -1.15f;
                    view.transform.position = new Vector3((workObject["x"]?.Value<float>() ?? 0f) + side, 0f, (workObject["z"]?.Value<float>() ?? 0f) + 0.7f);
                    view.transform.rotation = Quaternion.Euler(0f, index % 2 == 0 ? 225f : 135f, 0f);
                }
                else
                {
                    float angle = index * Mathf.PI * 2f / Mathf.Max(1, assigned.Count);
                    view.transform.position = new Vector3(Mathf.Cos(angle) * 5.5f, 0f, Mathf.Sin(angle) * 5.5f + 2f);
                }
                index++;
            }
            foreach (string id in new List<string>(_residentViews.Keys)) if (!present.Contains(id)) { Destroy(_residentViews[id]); _residentViews.Remove(id); }
        }

        private async Task LoadResidentModel(RoaCharacterView view, string id, int index)
        {
            if (view == null) return;
            bool female = index % 3 == 0;
            var appearance = new JObject
            {
                ["sex"] = female ? "female" : "male",
                ["hairId"] = female ? "tied_back" : (index % 2 == 0 ? "short_crop" : "shaved"),
                ["skinToneId"] = "skin_03",
                ["hairColorId"] = index % 2 == 0 ? "hair_02" : "hair_03"
            };
            try { await view.Load(_bootstrap?.BaseUrl ?? "http://127.0.0.1:3000", appearance); }
            catch (Exception error) { Debug.LogWarning("[ROA] Не удалось загрузить модель жителя " + id + ": " + error.Message); }
        }

        private static GameObject CreateBaseObject(JObject profile, bool preview)
        {
            string personalPrefab = profile?.Value<string>("personalPrefab");
            GameObject prefab = string.IsNullOrEmpty(personalPrefab) ? null
                : Resources.Load<GameObject>("RealmOfAshes/PersonalBase/" + personalPrefab);
            if (prefab == null) prefab = RoaApocalypseModels.Environment(profile?["model"]?.ToString());
            if (prefab == null) return null;
            var root = new GameObject("BaseObject:" + profile["id"]);
            GameObject visual = RoaApocalypseVisuals.CreateGrounded(root.transform, prefab);
            if (visual == null) { Destroy(root); return null; }
            if (!preview)
            {
                Vector2 size = FootprintSize(profile);
                float height = profile.Value<float?>("height") ?? (profile["category"]?.ToString() == "structure" ? 2.4f : 1.2f);
                var collider = root.AddComponent<BoxCollider>();
                collider.size = new Vector3(size.x, height, size.y);
                collider.center = Vector3.up * (height * 0.5f);
            }
            else
            {
                var tint = new MaterialPropertyBlock();
                tint.SetColor("_BaseColor", new Color(0.28f, 0.92f, 0.65f, 0.7f));
                foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true)) renderer.SetPropertyBlock(tint);
            }
            return root;
        }

        private void BuildUi()
        {
            if (_canvas != null) return;
            GameObject canvasGo = new GameObject("PersonalBaseCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>(); _canvas.renderMode = RenderMode.ScreenSpaceOverlay; _canvas.sortingOrder = 245;
            _mobileScale = MobileLayout;
            ApplyUiScale(canvasGo.GetComponent<CanvasScaler>(), _mobileScale);
            _window = new GameObject("PersonalBaseWindow", typeof(RectTransform), typeof(Image));
            _window.transform.SetParent(canvasGo.transform, false);
            RectTransform window = (RectTransform)_window.transform;
            window.anchorMin = new Vector2(0.5f, 0.5f); window.anchorMax = window.anchorMin; window.pivot = window.anchorMin;
            window.sizeDelta = new Vector2(720f, 720f); window.anchoredPosition = Vector2.zero;
            _window.GetComponent<Image>().color = new Color(0.035f, 0.075f, 0.055f, 0.98f);
            _summary = Label(window, "Summary", 18, TextAnchor.MiddleLeft); Anchor(_summary.rectTransform, new Vector2(0f, 1f), new Vector2(12f, -12f), new Vector2(610f, 54f));
            Button close = Button(window, "Close", "×", out _); Anchor((RectTransform)close.transform, new Vector2(1f, 1f), new Vector2(-12f, -12f), new Vector2(52f, _mobileScale ? 48f : 42f)); close.onClick.AddListener(Close);
            _residentsShortcut = Button(window, "ResidentsShortcut", "К жителям", out _);
            Anchor((RectTransform)_residentsShortcut.transform, new Vector2(1f, 1f), new Vector2(-72f, -12f), new Vector2(104f, 48f));
            _residentsShortcut.onClick.AddListener(ShowResidents);
            _residentsShortcut.gameObject.SetActive(false);
            _status = Label(window, "Status", 14, TextAnchor.MiddleLeft); Anchor(_status.rectTransform, new Vector2(0f, 0f), new Vector2(12f, 8f), new Vector2(690f, StatusHeight));
            GameObject scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(Image), typeof(Mask), typeof(ScrollRect));
            scrollGo.transform.SetParent(window, false); RectTransform sr = (RectTransform)scrollGo.transform;
            sr.anchorMin = Vector2.zero; sr.anchorMax = Vector2.one; sr.offsetMin = new Vector2(12f, 50f); sr.offsetMax = new Vector2(-12f, -72f);
            scrollGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.24f); scrollGo.GetComponent<Mask>().showMaskGraphic = false;
            _list = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
            _list.SetParent(sr, false); _list.anchorMin = new Vector2(0f, 1f); _list.anchorMax = new Vector2(1f, 1f); _list.pivot = new Vector2(0.5f, 1f);
            _list.sizeDelta = Vector2.zero; // иначе контейнер на 100 px шире области прокрутки и маска режет края строк
            _scroll = scrollGo.GetComponent<ScrollRect>();
            _scroll.content = _list;
            RoaUiScroll.Configure(_scroll);
            _scroll.onValueChanged.AddListener(_ => UpdateVisibleRows());
            _window.SetActive(false);
        }

        /// <summary>Локальная читаемая панель под активное сенсорное управление; мировой render scale не меняется.</summary>
        public static void ApplyUiScale(CanvasScaler scaler, bool mobile)
        {
            RoaUiScale.Apply(scaler, mobile);
            if (mobile && scaler != null) scaler.referenceResolution = new Vector2(720f, 405f);
        }

        // --- вклад жителей: чистые форматтеры, их проверяет проба -------------------

        /// <summary>Ширина подписи строки списка: окно 720 минус прокрутка, отступы списка и подписи.</summary>
        public const float RowLabelWidth = 720f - 24f - 16f - 24f;
        /// <summary>Строка жителя — четыре строки текста (имя, роль, «Даёт», «Нужно») по 19 ед. в Noto Sans 14 пт.</summary>
        public const float ResidentRowHeight = 88f;
        /// <summary>Вклад всей базы — до пяти строк по 19 ед.</summary>
        public const float NoteHeight = 100f;
        /// <summary>Строка статуса под списком вмещает две строки ответа сервера; прокрутка начинается на 50.</summary>
        public const float StatusHeight = 40f;

        /// <summary>
        /// Что даёт житель или вся база. Подписаны только ключи, которые сервер
        /// действительно применяет; служебные поля вроде activeResidentIds пропускаются.
        /// </summary>
        public static string ResidentBonusLabel(JObject bonus)
        {
            if (bonus == null) return string.Empty;
            var parts = new List<string>();
            foreach (JProperty entry in bonus.Properties())
            {
                if (entry.Value.Type != JTokenType.Integer && entry.Value.Type != JTokenType.Float) continue;
                float value = entry.Value.Value<float>();
                if (Mathf.Approximately(value, 0f)) continue;
                string part = ResidentBonusPart(entry.Name, value);
                if (!string.IsNullOrEmpty(part)) parts.Add(part);
            }
            return string.Join(" · ", parts);
        }

        private static string ResidentBonusPart(string key, float value)
        {
            switch (key)
            {
                case "repairCostPct": return "ремонт дома " + Percent(-value);
                case "weaponWearPct": return "износ оружия при стрельбе " + Percent(value);
                case "medicineOutputPct": return "выход лекарств " + Percent(value);
                case "filterOutputPct": return "выход реагентов базы " + Percent(value);
                case "foodOutputPct": return "выход еды " + Percent(value);
                case "injuryRecoveryPct": return "сумка врача дома " + Percent(value);
                case "maxHpFlat": return "макс. ОЗ " + SignedNumber(Mathf.RoundToInt(value));
                case "artifactPenaltyPct": return "недостатки артефактов " + Percent(value);
                case "shiftWarningLeadSeconds": return "прогноз сдвига +" + Mathf.Max(1, Mathf.RoundToInt(value / 60f)) + " мин";
                case "commonTradePricePct": return "цены у торговцев выгоднее на " + Mathf.RoundToInt(value * 100f) + "%";
                case "extraOrders": return "очередь производства " + SignedNumber(Mathf.RoundToInt(value));
                case "storageCapacityPct": return "склад " + Percent(value);
                case "productionSpeedPct": return "скорость станков " + Percent(value);
                case "guestPermissionSlots": return "гостевые записи " + SignedNumber(Mathf.RoundToInt(value));
                case "herbInputSavingPct": return "экономия трав " + Percent(value) + " (не меньше 1 за цикл)";
                case "orePerHour": return "руда " + SignedNumber(Mathf.RoundToInt(value)) + "/ч";
                default: return string.Empty;
            }
        }

        /// <summary>
        /// Строка жителя под именем: роль, лояльность, работает ли он сейчас,
        /// что даёт и что ему нужно. Назначенный, но неактивный житель
        /// простаивает — без этого снос нужной постройки проходил незаметно.
        /// </summary>
        public static string ResidentRowText(JObject resident, JObject state, bool active)
        {
            if (resident == null) return string.Empty;
            bool recruited = state?["recruited"]?.Value<bool>() == true;
            bool assigned = state?["assigned"]?.Value<bool>() == true;
            var sb = new System.Text.StringBuilder(resident["roleName"]?.ToString() ?? string.Empty);
            if (recruited) sb.Append(" · лояльность ").Append(state?["loyalty"]?.Value<int>() ?? 0);
            if (assigned) sb.Append(active ? " · РАБОТАЕТ" : " · ПРОСТАИВАЕТ");
            string gives = ResidentBonusLabel(resident["bonus"] as JObject);
            if (!string.IsNullOrEmpty(gives)) sb.Append("\nДаёт: ").Append(gives);
            string need = resident["need"]?.ToString();
            if (!string.IsNullOrEmpty(need)) sb.Append("\nНужно: ").Append(need);
            return sb.ToString();
        }

        /// <summary>
        /// Задание личного дела: цель и что принести. С заголовком строки это
        /// три строки текста, поэтому строка списка высотой как у жителя.
        /// </summary>
        public static string PersonalQuestTaskText(JObject resident)
        {
            JObject requirement = resident?["questRequirement"] as JObject ?? new JObject();
            string requiredItemId = requirement["itemId"]?.ToString() ?? string.Empty;
            int requiredQty = requirement["qty"]?.Value<int>() ?? 0;
            string requiredName = RoaItemData.Name(requiredItemId);
            if (string.IsNullOrWhiteSpace(requiredName)) requiredName = requiredItemId;
            string objective = resident?["questObjective"]?.ToString() ?? "Выполнить просьбу специалиста.";
            return objective + "\nНужно: " + requiredName + " ×" + requiredQty;
        }

        private static string Percent(float value)
        {
            int rounded = Mathf.RoundToInt(value * 100f);
            return (rounded > 0 ? "+" : rounded < 0 ? "−" : string.Empty) + Mathf.Abs(rounded) + "%";
        }

        private static string SignedNumber(int value)
        {
            return (value > 0 ? "+" : value < 0 ? "−" : string.Empty) + Mathf.Abs(value);
        }

        private static string ConstructionCategory(string category)
        {
            switch (category)
            {
                case "structure": return "Конструкция";
                case "furniture": return "Мебель";
                case "utility": return "Оборудование";
                case "generator": return "Генератор";
                case "water": return "Водоснабжение";
                case "storage": return "Хранилище";
                case "station": return "Станция";
                case "production": return "Производство";
                default: return "Постройка";
            }
        }
        private static string Signed(int value) { return value > 0 ? "+" + value : value.ToString(); }
        private static Text Label(Transform parent, string name, int size, TextAnchor align) { var go = new GameObject(name, typeof(RectTransform), typeof(Text)); go.transform.SetParent(parent, false); var text = go.GetComponent<Text>(); text.font = RoaUiFont.Default; text.fontSize = size; text.alignment = align; text.color = new Color(0.72f, 0.92f, 0.68f); return text; }
        private static Button Button(Transform parent, string name, string value, out Text label, Type buttonType = null) { var go = new GameObject(name, typeof(RectTransform), typeof(Image), buttonType ?? typeof(Button)); go.transform.SetParent(parent, false); go.GetComponent<Image>().color = new Color(0.1f, 0.2f, 0.14f, 0.98f); label = Label(go.transform, "Label", 14, TextAnchor.MiddleCenter); label.text = value; label.rectTransform.anchorMin = Vector2.zero; label.rectTransform.anchorMax = Vector2.one; label.rectTransform.offsetMin = new Vector2(4f, 2f); label.rectTransform.offsetMax = new Vector2(-4f, -2f); return go.GetComponent<Button>(); }
        private static void Anchor(RectTransform rect, Vector2 anchor, Vector2 pos, Vector2 size) { rect.anchorMin = rect.anchorMax = anchor; rect.pivot = anchor; rect.anchoredPosition = pos; rect.sizeDelta = size; }
    }
}
