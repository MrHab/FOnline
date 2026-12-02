using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Один простой цикл: предупреждение о Сдвиге, сигнал отдельного детектора,
    /// проявление артефакта вблизи и серверный подбор. Аномалии сюда намеренно
    /// не передаются — они всегда читаются собственным рендерером.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RoaKromkaShiftAndDetector : MonoBehaviour
    {
        private sealed class ArtifactView
        {
            public string Id;
            public GameObject Root;
            public float Signal;
            public bool Revealed;
            public bool Trace;
            public float TraceUntil;
            public string ModelId;
            // Предварительное определение до подбора: тир приходит с Mk2,
            // вид с названием — только с Mk3. Клиент их только показывает.
            public int Tier;
            public string TierColor;
            public string DisplayName;
            public GameObject Model;
            public int ModelRequest;
            public bool ModelLoading;
            public float ModelRetryAt;
        }

        private readonly Dictionary<string, ArtifactView> _views = new Dictionary<string, ArtifactView>();
        private RoaGameBootstrap _bootstrap;
        private RoaSocketClient _socket;
        private AudioSource _audio;
        private AudioClip _beep;
        private Canvas _canvas;
        private Image _shiftPanel;
        private Text _shiftText;
        private RectTransform _layoutCompass;
        private Canvas _layoutHudCanvas;
        private float _shiftTextHeightLimit = ShiftBannerMaxHeight;
        private string _roomId = string.Empty;
        private string _nearestRevealedId = string.Empty;
        private float _nextBeepAt;
        private float _strongestSignal;
        private string _shiftPhase = "calm";
        private bool _sheltered;
        private bool _hasDetector;
        private Material _artifactRingMaterial;
        private RoaRadiationStorm _storm;

        /// <summary>Буря выброса: путь, рамка сцены, свет, звук и объёмная пыль в зоне.</summary>
        public RoaRadiationStorm Storm { get { return _storm; } }
        /// <summary>The existing server warning, reused verbatim by map chrome.</summary>
        private Color _warningPlateColor;
        private string _fullWarning = string.Empty;
        private float _phaseDeadline;
        private int _touchWarningSecond = -1;
        private bool _touchWarning, _localStormInside, _localStormPassed, _hasStormPath;
        private const double StormPassedSeconds = 10d;
        private double _passedNoticeUntil;
        private string _noticeShiftId = string.Empty;
        private RoaWorldEventsPresentation _worldEvents;
        public string WarningText => _shiftPanel != null && _shiftPanel.gameObject.activeSelf && _shiftText != null
            ? _fullWarning : string.Empty;
        public Color WarningColor => _shiftPanel != null ? _warningPlateColor : Color.clear;

        private readonly Vector3[] _noticeOccupiedCorners = new Vector3[4];
        // Same top-left screen coordinate contract as RoaHudCanvas.
        public int CollectOccupiedScreenRects(List<Rect> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (_canvas == null || !_canvas.isActiveAndEnabled || _shiftPanel == null
                || !_shiftPanel.gameObject.activeInHierarchy) return 0;
            _shiftPanel.rectTransform.GetWorldCorners(_noticeOccupiedCorners);
            Camera camera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[0]);
            Vector2 b = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[2]);
            if (b.x <= a.x || b.y <= a.y) return 0;
            output.Add(new Rect(a.x, Screen.height - b.y, b.x - a.x, b.y - a.y));
            return 1;
        }


        public void Configure(RoaGameBootstrap bootstrap, RoaSocketClient socket)
        {
            _bootstrap = bootstrap;
            if (_socket != null) Unsubscribe();
            _socket = socket;
            BuildAudio();
            BuildUi();
            if (_storm == null)
            {
                _storm = GetComponent<RoaRadiationStorm>();
                if (_storm == null) _storm = gameObject.AddComponent<RoaRadiationStorm>();

            }
            _storm.Configure(bootstrap);
            Subscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            foreach (ArtifactView view in _views.Values) if (view.Root != null) Destroy(view.Root);
            _views.Clear();
            if (_artifactRingMaterial != null) Destroy(_artifactRingMaterial);
        }

        private void Subscribe()
        {
            if (_socket == null) return;
            _socket.OnArtifactState += ApplyArtifactState;
            _socket.OnAuthoritativeSelf += ApplySelf;
            _socket.OnJoined += HandleJoined;
        }

        private void Unsubscribe()
        {
            if (_socket == null) return;
            _socket.OnArtifactState -= ApplyArtifactState;
            _socket.OnAuthoritativeSelf -= ApplySelf;
            _socket.OnJoined -= HandleJoined;
        }

        private void HandleJoined(JoinAck ack)
        {
            _roomId = ack?.RoomId ?? string.Empty;
            ClearViews();
            if (ack?.Self != null) ApplySelf(ack.Self);
            ApplyShift(ack?.WorldState?["shift"] as JObject, null);
            RequestState();
        }

        private void RequestState()
        {
            if (_socket == null || _socket.Phase != RoaSocketClient.ConnectionPhase.Joined || string.IsNullOrEmpty(_roomId)) return;
            _socket.EmitWithAck("requestArtifactState", new Dictionary<string, object>(), ack =>
            {
                JObject state = ack?["state"] as JObject;
                if (state != null) ApplyArtifactState(state);
            });
        }

        private void ApplySelf(JObject self)
        {
            JObject equipment = self?["equipment"] as JObject;
            _hasDetector = !string.IsNullOrEmpty(equipment?["detector"]?.ToString());
            // Пояс и находки живут в ПУТНИКе: там их видно, стабилизируют и
            // ставят на пояс. Здесь остаётся только детектор в мире.
            if (!_hasDetector) ClearViews();
        }







        private void ApplyArtifactState(JObject state)
        {
            if (state == null) return;
            string roomId = state["roomId"]?.ToString() ?? string.Empty;
            if (!string.IsNullOrEmpty(_roomId) && roomId != _roomId) return;
            _roomId = roomId;
            _hasDetector = state["detector"] is JObject;
            ApplyShift(state["shift"] as JObject, state["locationId"]?.ToString());

            var present = new HashSet<string>();
            _strongestSignal = 0f;
            _nearestRevealedId = string.Empty;
            if (state["artifacts"] is JArray artifacts)
            {
                foreach (JToken token in artifacts)
                {
                    if (!(token is JObject row)) continue;
                    string id = row["id"]?.ToString();
                    if (string.IsNullOrEmpty(id)) continue;
                    present.Add(id);
                    float signal = Mathf.Clamp01(Value(row, "signal"));
                    bool revealed = row["revealed"]?.Value<bool>() == true;
                    _strongestSignal = Mathf.Max(_strongestSignal, signal);
                    ArtifactView view;
                    if (!_views.TryGetValue(id, out view))
                    {
                        view = new ArtifactView { Id = id };
                        _views[id] = view;
                    }
                    view.Signal = signal;
                    view.Revealed = revealed;
                    view.Trace = row["trace"]?.Value<bool>() == true;
                    view.Tier = row["tier"]?.Value<int>() ?? 0;
                    view.TierColor = row["tierColor"]?.ToString() ?? string.Empty;
                    view.DisplayName = row["displayName"]?.ToString() ?? string.Empty;
                    view.TraceUntil = Time.unscaledTime + Value(row, "traceSeconds");
                    if (revealed && row["x"] != null && row["z"] != null)
                    {
                        if (view.Root == null) view.Root = CreateArtifactView(id);
                        view.Root.transform.position = RoaCoords.ToUnity(Value(row, "x"), Value(row, "z")) + Vector3.up * 0.42f;
                        view.Root.SetActive(true);
                        SetArtifactModel(view, RoaItemModelCatalog.ArtifactItemId(row["typeId"]?.ToString()));
                        if (!view.Trace && (string.IsNullOrEmpty(_nearestRevealedId) || signal > _views[_nearestRevealedId].Signal))
                            _nearestRevealedId = id;
                    }
                    else if (view.Root != null) view.Root.SetActive(false);
                }
            }
            foreach (string id in new List<string>(_views.Keys))
            {
                if (present.Contains(id)) continue;
                if (_views[id].Root != null) Destroy(_views[id].Root);
                _views.Remove(id);
            }
        }

        /// <summary>
        /// Строка панели сдвига. После выброса поля какое-то время рождают
        /// артефакты чаще обычного — сервер присылает и остаток окна, и во
        /// сколько раз сейчас выше шанс; без этого игрок не знал, что именно
        /// сейчас стоит обходить аномалии с детектором.
        /// </summary>
        public static string ShiftLine(JObject shift)
        {
            if (shift == null) return string.Empty;
            string phase = shift["phase"]?.ToString() ?? "calm";
            bool excited = shift["fieldsExcited"]?.Value<bool>() == true;
            // Радист и разведчик базы (или клановая база) предупреждают о сдвиге
            // раньше: без этой строки их вклад был невидим.
            bool early = shift["earlyWarning"]?.Value<bool>() == true;
            if (phase == "calm" && !excited && !early) return string.Empty;
            bool sheltered = shift["sheltered"]?.Value<bool>() == true;
            long remainingMs = shift["remainingMs"]?.Value<long>() ?? 0;
            int strength = shift["strength"]?.Value<int>() ?? 1;
            var sb = new StringBuilder();
            if (phase == "calm" && early)
            {
                long untilShift = (shift["nextShiftAt"]?.Value<long>() ?? 0L) - (shift["serverNow"]?.Value<long>() ?? 0L);
                sb.Append("СДВИГ СКОРО  •  через ").Append(Mathf.Max(1, Mathf.CeilToInt(untilShift / 60000f)))
                  .Append(" мин  •  ранний прогноз");
            }
            JObject storm = shift["storm"] as JObject;
            JObject here = storm?["here"] as JObject;
            if (phase == "calm" && early && storm != null) sb.Append("  •  буря ").Append(StormSide(storm));
            if (phase != "calm" && storm != null) AppendStormLine(sb, phase, strength, sheltered, storm, here);
            else if (phase != "calm")
            {
                // Без бури в ответе (старый сервер, состояние без игрока) — прежняя строка фазы.
                string title = phase == "warning" ? "СДВИГ ПРИБЛИЖАЕТСЯ"
                    : phase == "active" ? "СДВИГ ИДЁТ"
                    : "СВЕЖИЕ ПЯТНА";
                sb.Append(title).Append("  •  сила ").Append(strength).Append("  •  ")
                  .Append(Mathf.CeilToInt(remainingMs / 1000f)).Append(" с");
                if (sheltered) sb.Append("  •  УКРЫТИЕ");
                else if (phase == "active") sb.Append("  •  ИЩИТЕ УКРЫТИЕ");
            }
            if (excited)
            {
                if (sb.Length > 0) sb.Append("  •  ");
                int minutes = Mathf.Max(1, Mathf.CeilToInt((shift["fieldsExcitedSeconds"]?.Value<int>() ?? 0) / 60f));
                sb.Append("ПОЛЯ АКТИВНЫ: ещё ").Append(minutes).Append(" мин");
                float multiplier = shift["fieldsChanceMultiplier"]?.Value<float>() ?? 0f;
                if (multiplier > 1.05f) sb.Append(" (находки ×").Append(multiplier.ToString("0.#")).Append(')');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Строка бури для точки игрока: над ним — «ищите укрытие» (или «укрытие»),
        /// впереди — откуда идёт, сколько километров карты до стены и через сколько
        /// она будет здесь, позади — «прошла».
        /// </summary>
        private static void AppendStormLine(StringBuilder sb, string phase, int strength, bool sheltered, JObject storm, JObject here)
        {
            if (here == null)
            {
                // Состояние без игрока (снимок мира при входе): где буря — придёт следующим пакетом.
                if (phase == "afterglow") sb.Append("БУРЯ ПРОШЛА  •  сила ").Append(strength);
                else sb.Append(phase == "warning" ? "БУРЯ ИДЁТ " : "БУРЯ ").Append(StormSide(storm).ToUpperInvariant())
                    .Append("  •  сила ").Append(strength);
                return;
            }
            bool inside = here["inside"]?.Value<bool>() == true;
            bool passed = here["passed"]?.Value<bool>() == true;
            if (inside)
            {
                sb.Append(sheltered ? "БУРЯ НАД УКРЫТИЕМ" : "РАДИАЦИОННАЯ БУРЯ").Append("  •  сила ").Append(strength)
                  .Append(sheltered ? "  •  УКРЫТИЕ" : "  •  ИЩИТЕ УКРЫТИЕ");
                return;
            }
            if (passed || phase == "afterglow")
            {
                sb.Append("БУРЯ ПРОШЛА  •  сила ").Append(strength);
                return;
            }
            sb.Append(phase == "warning" ? "БУРЯ ИДЁТ " : "БУРЯ ").Append(StormSide(storm).ToUpperInvariant())
              .Append("  •  сила ").Append(strength);
            float aheadKm = here["aheadKm"]?.Value<float>() ?? -1f;
            int eta = here["etaSeconds"]?.Value<int>() ?? -1;
            if (aheadKm >= 0f) sb.Append("  •  ").Append(Mathf.Max(1, Mathf.RoundToInt(aheadKm))).Append(" км");
            if (eta >= 0) sb.Append("  •  через ").Append(RoaRadiationStorm.EtaText(eta));
            if (sheltered) sb.Append("  •  УКРЫТИЕ");
        }

        /// <summary>«с запада» — откуда идёт буря (по её направлению на карте).</summary>
        private static string StormSide(JObject storm)
        {
            double dirX = storm?["dirX"]?.Value<double>() ?? 1d;
            double dirY = storm?["dirY"]?.Value<double>() ?? 0d;
            float bearing = (float)(System.Math.Atan2(-dirX, dirY) * 180d / System.Math.PI);
            return RoaRadiationStormPath.FromSideText(bearing);
        }

        private void ApplyShift(JObject shift, string locationId)
        {
            if (shift == null) return;
            _shiftPhase = shift["phase"]?.ToString() ?? "calm";
            if (!string.IsNullOrEmpty(locationId)) _sheltered = shift["sheltered"]?.Value<bool>() == true;
            if (_storm != null) _storm.ApplyShift(shift, locationId);
            JObject here = (shift["storm"] as JObject)?["here"] as JObject;
            if (_shiftPanel != null)
            {
                JObject storm = shift["storm"] as JObject;
                string shiftId = shift.Value<string>("shiftId") ?? storm?.Value<string>("id") ?? string.Empty;
                // A join snapshot may precede the player-specific position for the
                // same storm. Keep its original expiry until that position arrives.
                if (here == null && locationId == null && _localStormPassed && shiftId == _noticeShiftId
                    && (_shiftPhase == "active" || _shiftPhase == "afterglow")) return;
                string line = ShiftLine(shift);
                _fullWarning = line;
                _phaseDeadline = Time.unscaledTime + (shift.Value<long?>("remainingMs") ?? 0L) / 1000f;
                _hasStormPath = storm != null;
                _localStormInside = here?.Value<bool?>("inside") == true;
                bool passed = !_localStormInside && (_shiftPhase == "active" && here?.Value<bool?>("passed") == true
                    || _shiftPhase == "afterglow" && storm != null);
                double now = Time.realtimeSinceStartupAsDouble;
                if (passed && (!_localStormPassed || _noticeShiftId != shiftId))
                {
                    double age = 0d;
                    if (_shiftPhase == "afterglow" && shift.Value<long?>("phaseStartedAt") is long start && shift.Value<long?>("serverNow") is long serverNow)
                        age = Math.Max(0d, (serverNow - start) / 1000d);
                    _passedNoticeUntil = now + Math.Max(0d, StormPassedSeconds - age);
                }
                _localStormPassed = passed;
                _noticeShiftId = shiftId;
                if (!_localStormInside && here?.Value<int?>("etaSeconds") is int eta && eta >= 0)
                    _phaseDeadline = Time.unscaledTime + eta;
                _touchWarningSecond = -1;
                RefreshShiftVisibility(now);
                if (!string.IsNullOrEmpty(line))
                {
                    _shiftText.text = line;
                    ResizeShiftBanner();
                    // Красная — когда бьёт: буря над игроком вне укрытия (без бури в
                    // ответе — активная фаза, как раньше).
                    bool danger = here != null
                        ? here["inside"]?.Value<bool>() == true && !_sheltered
                        : _shiftPhase == "active" && shift["storm"] == null;
                    _warningPlateColor = danger
                        ? new Color(0.48f, 0.08f, 0.12f, 0.92f)
                        : new Color(0.42f, 0.28f, 0.08f, 0.9f);
                    _shiftPanel.color = _warningPlateColor;
                }
            }
        }

        private void RefreshShiftVisibility(double now)
        {
            bool visible = _fullWarning.Length != 0 && (!_localStormPassed || now < _passedNoticeUntil)
                && _worldEvents?.CurrentLabHall?.Value<bool?>("telegraph") != true;
            if (_shiftPanel.gameObject.activeSelf != visible) _shiftPanel.gameObject.SetActive(visible);
        }

        /// <summary>
        /// Баннер Сдвига вверху по центру, в единицах своей канвы 1600×900. Сдвиг
        /// или буря вместе с разбуженными полями не помещаются в одну строку, а у
        /// подписи обрезание, и хвост «ПОЛЯ АКТИВНЫ: …» пропадал или ужимался до
        /// 15 пт. Поэтому баннер растёт до двух строк (около 55 ед. Noto Sans в
        /// 20 пт). Верх поднят с 18 до 10: выросший баннер обязан кончиться выше
        /// баннера режима зоны HUD (RoaHudCanvas.ZoneBannerTop) — это меряет
        /// RoaMobileLayoutProbe.
        /// </summary>
        public const float ShiftBannerTop = 10f;
        public const float ShiftBannerMinHeight = 48f;
        public const float ShiftBannerMaxHeight = 70f;
        private const float ShiftTextInsetX = 12f;
        private const float ShiftTextInsetY = 5f;

        private void ResizeShiftBanner()
        {
            RectTransform panel = _shiftPanel.rectTransform;
            // Высота в полном кегле: с подгонкой preferredHeight считал бы уже
            // ужатую строку, и баннер не рос бы никогда.
            TextGenerationSettings settings = _shiftText.GetGenerationSettings(new Vector2(_shiftText.rectTransform.rect.width, 0f));
            settings.resizeTextForBestFit = false;
            settings.fontSize = _shiftText.resizeTextForBestFit ? _shiftText.resizeTextMaxSize : _shiftText.fontSize;
            float lines = _shiftText.cachedTextGeneratorForLayout.GetPreferredHeight(_shiftText.text, settings) / _shiftText.pixelsPerUnit;
            float needed = Mathf.Ceil(lines) + ShiftTextInsetY * 2f;
            panel.sizeDelta = new Vector2(panel.sizeDelta.x, Mathf.Clamp(needed, ShiftBannerMinHeight, _shiftTextHeightLimit));
        }

        private static readonly Color ActionWarningInk = new Color32(247, 187, 92, 255);

        private void LateUpdate()
        {
            if (_canvas == null || !_canvas.isActiveAndEnabled || _shiftPanel == null || !_shiftPanel.gameObject.activeInHierarchy) return;
            bool desktop = _bootstrap?.HudCanvas?.DesktopField == true;
            if (desktop || _bootstrap?.MobileControls?.ControlsEnabled == true)
            {
                _touchWarning = true;
                _shiftPanel.sprite = desktop ? RoaHudCanvas.DesktopArt("warning") : RoaTouchSkin.Art("warning");
                _shiftPanel.type = Image.Type.Simple;
                _shiftPanel.color = _localStormInside && !_sheltered ? new Color(1f,.65f,.58f) : Color.white;
                _shiftText.color = RoaTouchSkin.Ink;
                int second = Mathf.Max(0, Mathf.CeilToInt(_phaseDeadline - Time.unscaledTime));
                if (_touchWarningSecond != second)
                {
                    _touchWarningSecond = second;
                    _shiftText.text = _localStormPassed ? "Буря прошла" : !_localStormInside && (_shiftPhase == "warning" || (_shiftPhase == "active" && _hasStormPath)) ? $"Сдвиг · {second / 60:00}:{second % 60:00}"
                        : _shiftPhase == "active" ? (_sheltered ? "Сдвиг · в укрытии" : "Сдвиг · в укрытие!")
                        : _fullWarning.Split('•')[0].Trim();
                }
                float factor = Mathf.Max(.01f, _canvas.scaleFactor);
                float unit = RoaUiViewport.PixelsPerCssPixel(_canvas) / factor;
                Rect area = Screen.safeArea;
                RectTransform plate = _shiftPanel.rectTransform;
                plate.anchorMin = plate.anchorMax = plate.pivot = new Vector2(.5f, 1f);
                float art = RoaTouchSkin.CanvasUnit(_canvas);
                plate.anchoredPosition = new Vector2(area.center.x - Screen.width * .5f, area.yMax - Screen.height) / factor
                    + new Vector2(-15f, -RoaTouchSkin.TopInset) * art;
                plate.sizeDelta = new Vector2(318f, 49f) * art;
                _shiftText.rectTransform.offsetMin = new Vector2(88f, 1.5f) * art;
                _shiftText.rectTransform.offsetMax = new Vector2(-20f, 5.5f) * art;
                _shiftText.resizeTextForBestFit = true;
                _shiftText.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(24f * art));
                _shiftText.resizeTextMaxSize = Mathf.Max(_shiftText.resizeTextMinSize, Mathf.RoundToInt(31f * art));
                _shiftText.fontSize = _shiftText.resizeTextMaxSize;
                if (desktop)
                {
                    art = RoaHudCanvas.DesktopUnit(_canvas);
                    plate.anchoredPosition = new Vector2(area.center.x-Screen.width*.5f,area.yMax-Screen.height)/factor + new Vector2(0,-80)*art;
                    plate.sizeDelta = new Vector2(212,41)*art;
                    _shiftText.rectTransform.offsetMin = new Vector2(50,0)*art;
                    _shiftText.rectTransform.offsetMax = new Vector2(-12,2)*art;
                    _shiftText.resizeTextMinSize = Mathf.Max(1,Mathf.RoundToInt(13*art));
                    _shiftText.resizeTextMaxSize = Mathf.Max(_shiftText.resizeTextMinSize,Mathf.RoundToInt(21*art));
                    _shiftText.fontSize = _shiftText.resizeTextMaxSize;
                    _shiftText.color = ActionWarningInk;
                }
                return;
            }
            if (_touchWarning)
            {
                _touchWarning = false;
                _shiftPanel.sprite = null;
                _shiftPanel.type = Image.Type.Simple;
                _shiftPanel.color = _warningPlateColor;
                _shiftText.color = Color.white;
                Stretch(_shiftText.rectTransform, ShiftTextInsetX, ShiftTextInsetY);
                _shiftText.resizeTextMinSize = 15;
                _shiftText.resizeTextMaxSize = 20;
                _shiftText.text = _fullWarning;
                _shiftText.resizeTextForBestFit = true;
                ResizeShiftBanner();
            }
            var hud = _bootstrap?.HudCanvas;
            RectTransform status = hud?.PlayerStatusRect;
            RectTransform compass = hud?.NavigationCompassRect;
            if (status == null || compass == null || !status.gameObject.activeInHierarchy
                || !compass.gameObject.activeInHierarchy) return;

            // These panels are on the camera HUD while the warning uses its own overlay.
            // Map the visible edges into the overlay before measuring wrapped text.
            if (_layoutCompass != compass)
            {
                _layoutCompass = compass;
                _layoutHudCanvas = compass.GetComponentInParent<Canvas>()?.rootCanvas;
            }
            Camera camera = _layoutHudCanvas != null && _layoutHudCanvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? _layoutHudCanvas.worldCamera : null;
            status.GetWorldCorners(_noticeOccupiedCorners);
            float statusRight = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[2]).x;
            compass.GetWorldCorners(_noticeOccupiedCorners);
            Vector2 compassLeft = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[0]);
            float ratio = RoaUiViewport.PixelsPerCssPixel(_canvas);
            float scale = Mathf.Max(.01f, _canvas.scaleFactor);
            Rect safe = Screen.safeArea;
            float left = Mathf.Max(safe.xMin, statusRight) + 6f * ratio;
            float right = Mathf.Min(safe.xMax, compassLeft.x) - 6f * ratio;
            float top = safe.yMax - 6f * ratio;
            if (right - left < 96f * ratio)
            {
                // A moved or very narrow compass can consume the entire gap.
                // Keep the warning in the left column below the status panel.
                left = safe.xMin + 6f * ratio;
                right = Mathf.Clamp(statusRight, left + 96f * ratio, safe.xMax - 6f * ratio);
                status.GetWorldCorners(_noticeOccupiedCorners);
                top = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[0]).y - 6f * ratio;
            }
            float width = Mathf.Min(760f, (right - left) / scale);
            RectTransform panel = _shiftPanel.rectTransform;
            Vector2 position = new Vector2((left - _canvas.pixelRect.center.x) / scale + width * .5f,
                (top - _canvas.pixelRect.yMax) / scale);
            int fontSize = Mathf.Max(20, Mathf.CeilToInt(11f * ratio / scale));
            _shiftTextHeightLimit = Mathf.Max(ShiftBannerMaxHeight, 104f * ratio / scale);
            if (panel.anchoredPosition != position) panel.anchoredPosition = position;
            if (Mathf.Abs(panel.sizeDelta.x - width) < .05f && _shiftText.resizeTextMaxSize == fontSize) return;
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            _shiftText.resizeTextMaxSize = fontSize;
            ResizeShiftBanner();
        }

        private void Update()
        {
            // The map mirrors the same text/color in its own strip. Do not leave a second warning behind its header.
            // Only the presentation canvas changes; detector updates, shift state and server events continue unchanged.
            if (_canvas != null)
            {
                if (_worldEvents == null && _bootstrap != null) _worldEvents = _bootstrap.GetComponent<RoaWorldEventsPresentation>();
                RefreshShiftVisibility(Time.realtimeSinceStartupAsDouble);
                bool urgent = _shiftPhase == "warning" || _shiftPhase == "active" || _localStormPassed;
                bool details = _bootstrap?.HudCanvas == null || _bootstrap.HudCanvas.DetailsVisible;
                _canvas.enabled = (urgent || details && _bootstrap?.HudCanvas?.DesktopField != true) && !(_bootstrap?.WorldOverview?.PresentsShiftWarning ?? false);
            }
            if (_hasDetector && _strongestSignal > 0.001f && Time.unscaledTime >= _nextBeepAt)
            {
                _nextBeepAt = Time.unscaledTime + Mathf.Lerp(1.35f, 0.16f, _strongestSignal);
                if (_audio != null && _beep != null)
                {
                    _audio.pitch = Mathf.Lerp(0.78f, 1.55f, _strongestSignal);
                    _audio.PlayOneShot(_beep, Mathf.Lerp(0.15f, 0.5f, _strongestSignal));
                }
            }
            foreach (ArtifactView view in _views.Values)
            {
                if (view.Root == null || !view.Root.activeSelf) continue;
                if (view.Trace && Time.unscaledTime >= view.TraceUntil) { view.Root.SetActive(false); continue; }
                if (view.Model == null && !view.ModelLoading && Time.unscaledTime >= view.ModelRetryAt)
                    SetArtifactModel(view, view.ModelId);
                float pulse = 1f + Mathf.Sin(Time.time * 5.2f + view.Signal * 4f) * 0.04f;
                view.Root.transform.localScale = Vector3.one * pulse * (view.Trace ? 0.65f : 1f);
                view.Root.transform.Rotate(Vector3.up, 28f * Time.deltaTime, Space.World);
            }
            if (Input.GetKeyDown(KeyCode.G) && !string.IsNullOrEmpty(_nearestRevealedId)) PickupNearest();
        }



        /// <summary>
        /// Подсказка подбора для HUD: что именно лежит под ногами. Mk2 называет
        /// тир, Mk3 — ещё и вид; Mk1 говорит только «находка». Постоянной
        /// панели детектора в клиенте нет, поэтому предварительное определение
        /// игрок видит здесь — в той же строке, которой поднимает находку.
        /// </summary>
        public string PickupHint
        {
            get
            {
                if (string.IsNullOrEmpty(_nearestRevealedId) || !_views.ContainsKey(_nearestRevealedId)) return string.Empty;
                ArtifactView view = _views[_nearestRevealedId];
                return PickupHintText("G", view.Tier, view.TierColor, view.DisplayName);
            }
        }

        /// <summary>Строка подсказки подбора: «G — забрать: Жила · Т4».</summary>
        public static string PickupHintText(string key, int tier, string tierColor, string displayName)
        {
            var sb = new StringBuilder(string.IsNullOrEmpty(key) ? "G" : key).Append(" — забрать");
            if (!string.IsNullOrEmpty(displayName)) sb.Append(": ").Append(displayName);
            else sb.Append(" находку");
            if (tier >= 1 && tier <= 5)
            {
                string hex = string.IsNullOrEmpty(tierColor)
                    ? ColorUtility.ToHtmlStringRGB(RoaGearData.TierTint(tier))
                    : tierColor.TrimStart('#');
                sb.Append(" · <color=#").Append(hex).Append('>').Append(RoaGearData.TierShortLabel(tier)).Append("</color>");
            }
            return sb.ToString();
        }

        /// <summary>Последний отказ сервера на подбор: HUD показывает его в журнале.</summary>
        public string PickupFailed { get; private set; } = string.Empty;

        /// <summary>Журнал забрал сообщение: больше его показывать не нужно.</summary>
        public string ConsumePickupFailure()
        {
            string message = PickupFailed;
            PickupFailed = string.Empty;
            return message;
        }

        /// <summary>Рядом лежит проявленный артефакт, который можно поднять.</summary>
        public bool HasRevealedArtifactInRange
        {
            get { return !string.IsNullOrEmpty(_nearestRevealedId); }
        }

        /// <summary>
        /// Поднимает ближайшую находку: клавишей G на ПК и кнопкой взаимодействия на
        /// телефоне, где клавиши G нет вовсе.
        /// </summary>
        public bool TryPickupRevealedArtifact()
        {
            if (!HasRevealedArtifactInRange) return false;
            PickupNearest();
            return true;
        }

        private void PickupNearest()
        {
            string id = _nearestRevealedId;
            if (string.IsNullOrEmpty(id) || _socket == null) return;
            _socket.EmitWithAck("pickupArtifact", new Dictionary<string, object> { ["artifactId"] = id }, ack =>
            {
                if (ack?["ok"]?.Value<bool>() == true)
                {
                    if (ack["self"] is JObject self) ApplySelf(self);
                    RequestState();
                }
                // Отказ уходит в системный журнал HUD: отдельной панели
                // детектора в клиенте нет.
                else PickupFailed = ack?["error"]?.ToString() ?? "Артефакт не поднят";
            });
        }

        private GameObject CreateArtifactView(string id)
        {
            GameObject root = new GameObject("RevealedArtifact:" + id);
            Color glow = new Color(0.45f, 0.88f, 1f, 1f);
            var ring = root.AddComponent<LineRenderer>();
            ring.useWorldSpace = false;
            ring.loop = true;
            ring.positionCount = 25;
            ring.startWidth = ring.endWidth = 0.035f;
            if (_artifactRingMaterial == null)
                _artifactRingMaterial = new Material(Shader.Find("Sprites/Default")) { name = "ArtifactDetectionRing" };
            ring.sharedMaterial = _artifactRingMaterial;
            ring.startColor = ring.endColor = glow;
            for (int i = 0; i < ring.positionCount; i++)
            {
                float angle = i / (float)ring.positionCount * Mathf.PI * 2f;
                ring.SetPosition(i, new Vector3(Mathf.Cos(angle) * 0.65f, -0.3f, Mathf.Sin(angle) * 0.65f));
            }
            return root;
        }

        private void SetArtifactModel(ArtifactView view, string modelId)
        {
            if (view.Root == null || string.IsNullOrEmpty(modelId)) return;
            if (view.ModelId != modelId)
            {
                view.ModelRequest++;
                view.ModelId = modelId;
                view.ModelLoading = false;
                view.ModelRetryAt = 0f;
                // Hide synchronously: a downgraded detector must not retain the identified shape.
                if (view.Model != null) { view.Model.SetActive(false); Destroy(view.Model); }
                view.Model = null;
            }
            if (view.Model != null || view.ModelLoading || Time.unscaledTime < view.ModelRetryAt) return;
            view.ModelLoading = true;
            _ = LoadArtifactModel(view, modelId, view.ModelRequest);
        }

        private async Task LoadArtifactModel(ArtifactView view, string modelId, int request)
        {
            GameObject model = await RoaItemModelCatalog.InstantiateInactive(
                _socket != null ? _socket.ServerOrigin : string.Empty, modelId, view.Root.transform);
            bool current = this != null && view.Root != null && view.ModelRequest == request
                && _views.TryGetValue(view.Id, out ArtifactView live) && ReferenceEquals(live, view);
            if (!current)
            {
                if (model != null) Destroy(model);
                return;
            }
            view.ModelLoading = false;
            if (model == null) { view.ModelRetryAt = Time.unscaledTime + 5f; return; }
            view.Model = model;
            model.SetActive(true);
        }



        private void ClearViews()
        {
            foreach (ArtifactView view in _views.Values) if (view.Root != null) Destroy(view.Root);
            _views.Clear();
            _nearestRevealedId = string.Empty;
            _strongestSignal = 0f;
        }

        private void BuildAudio()
        {
            if (_audio == null) _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            if (_beep != null) return;
            const int sampleRate = 22050;
            const int sampleCount = 1323;
            float[] samples = new float[sampleCount];
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)sampleRate;
                float envelope = Mathf.Clamp01(1f - t / 0.06f);
                samples[i] = Mathf.Sin(t * Mathf.PI * 2f * 820f) * envelope * 0.35f;
            }
            _beep = AudioClip.Create("ArtifactDetectorBeep", sampleCount, 1, sampleRate, false);
            _beep.SetData(samples, 0);
        }

        private void BuildUi()
        {
            if (_canvas != null) return;
            GameObject canvasObject = new GameObject("KromkaShiftCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);
            _canvas = canvasObject.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Keep world warnings visible in play and below modal windows.
            _canvas.sortingOrder = 35;
            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600f, 900f);
            scaler.matchWidthOrHeight = 0.5f;

            _shiftPanel = Panel(canvasObject.transform, "ShiftWarning", new Vector2(0.5f, 1f), new Vector2(0f, -ShiftBannerTop), new Vector2(760f, ShiftBannerMinHeight), new Color(0.42f, 0.28f, 0.08f, 0.9f));
            _shiftText = Label(_shiftPanel.transform, "ShiftText", 20, TextAnchor.MiddleCenter, Color.white);
            _shiftPanel.raycastTarget = false;
            _shiftText.raycastTarget = false;
            // Строка Noto Sans в 20 пт — 27–28 ед.: прежний отступ 12 со всех
            // сторон оставлял ей 24 ед., и обрезание гасило её целиком.
            Stretch(_shiftText.rectTransform, ShiftTextInsetX, ShiftTextInsetY);
            // Строка бури длиннее прежней (откуда, сколько км, через сколько):
            // баннер сперва растёт до двух строк (ResizeShiftBanner), а если не
            // хватит и их — лучше чуть мельче, чем обрезанный хвост.
            _shiftText.resizeTextForBestFit = true;
            _shiftText.resizeTextMinSize = 15;
            _shiftText.resizeTextMaxSize = 20;
            _shiftPanel.gameObject.SetActive(false);

            // Detector signal is communicated by sound and the revealed object in
            // the world. Equipment and the artifact belt live in the inventory;
            // no permanent detector bar or artifact button covers gameplay.
        }






        private static string Percent(JObject row, string key) => Signed(Value(row, key) * 100f) + "%";
        private static string Signed(float value) => value > 0.005f ? "+" + value.ToString("0.#") : value.ToString("0.#");
        private static float Value(JObject row, string key) => row?[key]?.Value<float>() ?? 0f;

        private static Image Panel(Transform parent, string name, Vector2 anchor, Vector2 position, Vector2 size, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = anchor;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            Image image = go.GetComponent<Image>();
            image.color = color;
            return image;
        }

        private static Text Label(Transform parent, string name, int size, TextAnchor alignment, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            Text text = go.GetComponent<Text>();
            // В WebGL у встроенного шрифта нет кириллицы: панель сдвига показывала одни цифры.
            text.font = RoaUiFont.Default;
            text.fontSize = size;
            text.alignment = alignment;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        private static Button Button(Transform parent, string name, Vector2 anchor, Vector2 position, Vector2 size, out Text label)
        {
            Image image = Panel(parent, name, anchor, position, size, new Color(0.12f, 0.28f, 0.27f, 0.98f));
            Button button = image.gameObject.AddComponent<Button>();
            label = Label(image.transform, "Label", 14, TextAnchor.MiddleCenter, Color.white);
            Stretch(label.rectTransform, 2f);
            return button;
        }

        private static void Stretch(RectTransform rect, float inset)
        {
            Stretch(rect, inset, inset);
        }

        private static void Stretch(RectTransform rect, float insetX, float insetY)
        {
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(insetX, insetY); rect.offsetMax = new Vector2(-insetX, -insetY);
        }
    }
}
