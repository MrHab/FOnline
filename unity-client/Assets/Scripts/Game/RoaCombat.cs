using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Стрельба по врагам.
    ///
    /// Урон считает ТОЛЬКО сервер. Клиент выбирает цель и отправляет авторитетный
    /// запрос. Визуальное реле <c>shoot</c> и эффекты выстрела запускаются только
    /// после принятия атаки сервером.
    /// Никакого локального расчёта урона нет и быть не должно —
    /// docs/wiki/SERVER_AUTHORITATIVE_RULES.md.
    ///
    /// Сервер окончательно проверяет локацию, дистанцию, ОД, магазин и темп.
    /// Клиент использует только последний authoritative ACK, чтобы не рисовать
    /// заранее известный ложный выстрел; любой новый результат всё равно решает сервер.
    /// </summary>
    public sealed class RoaCombat : MonoBehaviour
    {
        [Header("Связи")]
        public RoaSocketClient Socket;
        public RoaEnemies Enemies;
        public RoaRemotePlayers RemotePlayers;
        public RoaPlayerController Player;
        public RoaInteraction Interaction;
        public RoaGameBootstrap Bootstrap;
        public RoaPipboy Pipboy;
        public RoaPipboyCanvas PipboyCanvas;
        public RoaInventory Inventory;
        public RoaCombatFx Fx;
        public RoaAudio Audio;
        public RoaHud Hud;
        public RoaFogOfWar Fog;
        public bool InputEnabled = true;

        [Header("Выбор цели")]
        [Tooltip("Радиус захвата цели вокруг курсора, м.")]
        public float TargetRadius = 2.5f;

        [Tooltip("Пауза между запросами, сек. Сервер всё равно режет по темпу оружия.")]
        public float MinRequestInterval = 0.12f;

        [Tooltip("Перезарядить активное оружие.")]
        public KeyCode ReloadKey = KeyCode.R;

        [Tooltip("Сменить режим: одиночный, прицельный, автоматический или парный.")]
        public KeyCode ModeKey = KeyCode.X;

        /// <summary>Set by RoaMobileControls to avoid synthetic mouse clicks from touch.</summary>
        public bool MobileInputMode { get; set; }

        public string FireMode { get { return _fireMode; } }
        public bool ReloadRequestPending { get { return _reloadRequestInFlight; } }
        public bool AttackRequestPending
        {
            get
            {
                return !string.IsNullOrEmpty(_pendingAttackToken)
                    && Time.unscaledTime < _attackRequestTimeoutAt;
            }
        }
        public int CurrentAttackApCost
        {
            get
            {
                return RoaCombatPreview.EffectiveApCost(
                    Socket?.Session?.Self, Socket?.Session?.Combat, _fireMode);
            }
        }
        public RoaWeaponReadiness.Frame WeaponReadiness
        {
            get { return EvaluateWeaponReadiness(); }
        }
        public float ReloadVisualRemaining
        {
            get { return Mathf.Max(0f, _reloadVisualEndsAt - Time.unscaledTime); }
        }
        public bool CombatPresentationActive
        {
            get { return IsCombatPresentationActive(Time.unscaledTime, _combatPresentationUntil); }
        }
        public bool HasUsableRound
        {
            get
            {
                if (!HasAmmoWeapon()) return true;
                if (_fireMode == "dual" && HasDualPistolPair())
                    return LoadedRoundsForHand("weapon") > 0
                        || LoadedRoundsForHand("offhand") > 0;

                int loaded = LoadedRoundsForHand(ActiveHandSlot());
                return loaded >= 0
                    ? loaded > 0
                    : (Socket?.Session?.Combat?["loaded"]?.ToObject<int>() ?? 0) > 0;
            }
        }

        public void NotifyCombatPresentation(float seconds = CombatPresentationSeconds)
        {
            _combatPresentationUntil = Mathf.Max(_combatPresentationUntil,
                Time.unscaledTime + Mathf.Max(0.25f, seconds));
        }

        public static bool IsCombatPresentationActive(float now, float until)
        {
            return now < until;
        }

        private float _nextRequestAt;
        private string _pendingAttackToken = string.Empty;
        private float _attackRequestTimeoutAt = -100f;
        private const float AttackRequestTimeoutSeconds = 1.5f;
        private string _meleePresentationToken = string.Empty;
        private float _meleeVisualStartedAt = -100f;
        private bool _reloadRequestInFlight;
        private float _reloadVisualEndsAt = -100f;
        private const float ReloadVisualSeconds = 0.82f;
        private float _combatPresentationUntil = -100f;
        private const float CombatPresentationSeconds = 7f;
        private const float BlockedAttackFeedbackSeconds = 1f;
        private float _nextBlockedAttackFeedbackAt = -100f;
        private bool _desktopBlockedAttackHeld;
        private bool _desktopUiPressHeld;
        private readonly List<RaycastResult> _uiRaycastResults = new List<RaycastResult>();
        private bool _gatherClickHeld;
        private int _shotSeq;
        private string _fireMode = "single";
        private string _modeWeapon = string.Empty;
        private JObject _hoverTarget;
        public string ArtifactAimTargetId { get { return _hoverTarget?["id"]?.ToString() ?? string.Empty; } }

        /// <summary>Presentation focus only; never reveals a target hidden by gameplay LOS.</summary>
        public bool TryGetCutawayFocus(out Vector3 feet)
        {
            feet = _hoverPosition;
            return InputEnabled && !RoaGameBootstrap.BlocksWorldHud && _hoverTarget != null
                && _hoverTarget["dead"]?.Value<bool>() != true
                && Fog != null && Fog.Ready
                && Fog.IsVisible(feet, _hoverTarget["crouching"]?.Value<bool>() == true);
        }

        public bool ResolveArtifactTargetAtScreenPoint(Vector2 screen, out string targetId)
        {
            targetId = string.Empty;
            Camera camera = Camera.main;
            if (camera == null || Enemies == null) return false;
            Ray ray = camera.ScreenPointToRay(screen);
            bool enemyFound = Enemies.TryFindTargetUnderCursor(ray,
                out string enemyId, out _, out float enemyDistance);
            PublicPlayer remote = null;
            float remoteDistance = float.PositiveInfinity;
            bool remoteFound = RemotePlayers != null && RemotePlayers.TryFindTargetUnderCursor(ray,
                out remote, out _, out remoteDistance);
            if (remoteFound && (!enemyFound || remoteDistance < enemyDistance))
                targetId = remote.Id ?? string.Empty;
            else if (enemyFound) targetId = enemyId ?? string.Empty;
            return !string.IsNullOrEmpty(targetId);
        }
        private Vector3 _hoverPosition;
        private string _mobileAimTargetId = string.Empty;
        private Vector3 _mobileAimPosition;
        private RoaTargetingFeedback _targetingFeedback;

        /// <summary>Последние строки боевого журнала. Показываются в углу.</summary>
        private readonly List<string> _log = new List<string>();
        private const int LogLimit = 6;
        private string _lastLogRaw = string.Empty;
        private int _lastLogCount;
        public bool CanvasDriven { get; set; }
        public RoaCombatFeedbackCanvas FeedbackCanvas;
        public IReadOnlyList<string> LogLines { get { return _log; } }

        /// <summary>Всплывающий текст над целью: (текст, мир, до какого времени).</summary>
        private readonly List<FloatingText> _floating = new List<FloatingText>();
        private readonly List<HitConfirmation> _hitConfirmations = new List<HitConfirmation>();
        private readonly Dictionary<string, RoaNpcGrenadeFlightVisual> _npcGrenadeFlights =
            new Dictionary<string, RoaNpcGrenadeFlightVisual>();
        private const float RemotePlayerHitRadius = 0.58f;
        private const int HitConfirmationLimit = 12;

        private struct FloatingText
        {
            public string Text;
            public Vector3 World;
            public float Until;
            public Color Color;
        }

        private struct HitConfirmation
        {
            public Vector3 World;
            public float Started;
            public bool Critical;
            public bool Killed;
        }

        public int ActiveHitConfirmationCount
        {
            get
            {
                return CanvasDriven && FeedbackCanvas != null
                    ? FeedbackCanvas.ActiveMarkerCount : _hitConfirmations.Count;
            }
        }

        private void OnEnable()
        {
            if (Socket == null) return;
            Socket.OnEnemyAttack += HandleEnemyAttack;
            Socket.OnEnemyAttackMiss += HandleEnemyAttackMiss;
            Socket.OnEnemyGrenadeTelegraph += HandleEnemyGrenadeTelegraph;
            Socket.OnEnemyGrenadeDetonate += HandleEnemyGrenadeDetonate;
            Socket.OnPlayerDamaged += HandlePlayerDamaged;
            Socket.OnPlayerStatusEffect += HandlePlayerStatusEffect;
            Socket.OnEnemyKilled += HandleEnemyKilled;
            Socket.OnDangerCellNotice += HandleDangerCellNotice;
        }

        private void OnDisable()
        {
            _pendingAttackToken = string.Empty;
            _attackRequestTimeoutAt = -100f;
            _meleePresentationToken = string.Empty;
            _meleeVisualStartedAt = -100f;
            _combatPresentationUntil = -100f;
            foreach (RoaNpcGrenadeFlightVisual flight in _npcGrenadeFlights.Values)
                if (flight != null) Destroy(flight.gameObject);
            _npcGrenadeFlights.Clear();
            if (Socket == null) return;
            Socket.OnEnemyAttack -= HandleEnemyAttack;
            Socket.OnEnemyAttackMiss -= HandleEnemyAttackMiss;
            Socket.OnEnemyGrenadeTelegraph -= HandleEnemyGrenadeTelegraph;
            Socket.OnEnemyGrenadeDetonate -= HandleEnemyGrenadeDetonate;
            Socket.OnPlayerDamaged -= HandlePlayerDamaged;
            Socket.OnPlayerStatusEffect -= HandlePlayerStatusEffect;
            Socket.OnEnemyKilled -= HandleEnemyKilled;
            Socket.OnDangerCellNotice -= HandleDangerCellNotice;
        }

        /// <summary>
        /// A-Life опасных клеток: группа подходит к сцене с края или следует маршруту.
        /// Полный текст — в системный чат и очередь экранных уведомлений.
        /// </summary>
        private void HandleDangerCellNotice(JObject payload)
        {
            string text = payload?["text"]?.ToString();
            if (string.IsNullOrWhiteSpace(text)) return;
            AddLog(text);
            EnsureFeedbackCanvas()?.ShowNotice(text, new Color(0.97f, 0.72f, 0.3f));
        }

        /// <summary>
        /// Событие мира (смена погоды): полный текст в чате и экранном уведомлении.
        /// </summary>
        public void AnnounceWorld(string text, Color color)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            AddLog(text);
            EnsureFeedbackCanvas()?.ShowNotice(text, color);
        }

        private void HandleEnemyAttack(JObject payload)
        {
            if (payload == null || Player == null) return;
            NotifyCombatPresentation();
            int damage = Mathf.Max(0, Mathf.RoundToInt(payload["damage"]?.ToObject<float>() ?? 0f));
            int absorbed = Mathf.Max(0, Mathf.RoundToInt(payload["absorbed"]?.ToObject<float>() ?? 0f));
            string name = payload["enemyName"]?.ToString() ?? "Противник";
            string type = payload["damageType"]?.ToString() ?? "ballistic";
            bool critical = payload["critical"]?.ToObject<bool>() == true;
            bool impactSource = payload["impactX"] != null && payload["impactZ"] != null;
            bool hasSource = impactSource || (payload["x"] != null && payload["z"] != null);
            Vector3 source = hasSource
                ? RoaCoords.ToUnity((impactSource ? payload["impactX"] : payload["x"]).ToObject<float>(),
                    (impactSource ? payload["impactZ"] : payload["z"]).ToObject<float>())
                : Vector3.zero;
            if (hasSource) Player.View?.PlayHit(source, damage, critical);
            else Player.View?.PlayHit();
            Audio?.PlayHurt(damage);
            if (hasSource) Fx?.PlayDamagePulse(damage, Player.transform.position, source);
            else Fx?.PlayDamagePulse(damage);
            Float("-" + damage, Player.transform.position, new Color(1f, 0.36f, 0.29f));
            AddLog(name + " атакует (" + type + "): -" + damage + " HP"
                + (absorbed > 0 ? ", броня " + absorbed : string.Empty));
            if (payload["secondChance"]?.ToObject<bool>() == true)
                AddLog("Второй шанс: смертельный удар оставил 1 HP.");
        }

        private void HandleEnemyGrenadeTelegraph(JObject payload)
        {
            if (payload == null || Player == null || payload["x"] == null || payload["z"] == null) return;
            Vector3 impact = EnemyGrenadeImpact(payload);
            if (Vector3.Distance(Player.transform.position, impact) > 14f) return;
            Float("ГРАНАТА!", impact + Vector3.up * 0.45f, new Color(1f, 0.58f, 0.18f));
            if (Vector3.Distance(Player.transform.position, impact)
                <= Mathf.Max(2f, payload["radius"]?.ToObject<float>() ?? 2.8f) + 3f)
                AddLog((payload["enemyName"]?.ToString() ?? "Налётчик") + " бросает гранату — уходите из зоны взрыва!");
            string enemyId = payload["enemyId"]?.ToString();
            if (string.IsNullOrEmpty(enemyId) || Enemies == null) return;
            if (_npcGrenadeFlights.TryGetValue(enemyId, out RoaNpcGrenadeFlightVisual previous)
                && previous != null) Destroy(previous.gameObject);
            _npcGrenadeFlights.Remove(enemyId);
            RoaNpcGrenadeFlightVisual flight = RoaNpcGrenadeFlightVisual.TryCreate(this,
                Enemies, enemyId, impact, payload["t"]?.ToObject<long>() ?? 0L,
                payload["fuseMs"]?.ToObject<int>() ?? 1100);
            if (flight != null) _npcGrenadeFlights[enemyId] = flight;
        }

        private void HandleEnemyGrenadeDetonate(JObject payload)
        {
            if (payload == null || Player == null || payload["x"] == null || payload["z"] == null) return;
            string enemyId = payload["enemyId"]?.ToString();
            if (!string.IsNullOrEmpty(enemyId)
                && _npcGrenadeFlights.TryGetValue(enemyId, out RoaNpcGrenadeFlightVisual flight))
            {
                if (flight != null) Destroy(flight.gameObject);
                _npcGrenadeFlights.Remove(enemyId);
            }
            Vector3 impact = EnemyGrenadeImpact(payload);
            if (Vector3.Distance(Player.transform.position, impact) > 24f) return;
            float radius = Mathf.Max(0.5f, payload["radius"]?.ToObject<float>() ?? 2.8f);
            Fx?.PlayExplosion(impact, radius);
        }

        private Vector3 EnemyGrenadeImpact(JObject payload)
        {
            Vector3 impact = RoaCoords.ToUnity(payload["x"].ToObject<float>(),
                payload["z"].ToObject<float>());
            impact.y = Player != null ? Player.transform.position.y : 0f;
            Renderer ground = Bootstrap != null && Bootstrap.Loader != null
                ? Bootstrap.Loader.CurrentGroundRenderer : null;
            Collider groundCollider = ground != null ? ground.GetComponent<Collider>() : null;
            if (groundCollider != null && groundCollider.Raycast(
                new Ray(impact + Vector3.up * 100f, Vector3.down), out RaycastHit groundHit, 200f))
                impact.y = groundHit.point.y;
            return impact;
        }

        internal void ForgetNpcGrenadeFlight(string enemyId, RoaNpcGrenadeFlightVisual flight)
        {
            if (!string.IsNullOrEmpty(enemyId)
                && _npcGrenadeFlights.TryGetValue(enemyId, out RoaNpcGrenadeFlightVisual current)
                && current == flight) _npcGrenadeFlights.Remove(enemyId);
        }

        private void HandlePlayerDamaged(JObject payload)
        {
            if (payload == null || Player == null || Socket?.Session == null) return;
            string targetId = payload["playerId"]?.ToString() ?? payload["targetId"]?.ToString();
            if (!string.Equals(targetId, Socket.Session.Id, StringComparison.Ordinal)) return;

            // Урон NPC уже приходит отдельным адресным enemyAttack с координатами.
            // Здесь нужен только PvP/взрыв игрока, иначе feedback проиграется дважды.
            if (!string.IsNullOrEmpty(payload["enemyId"]?.ToString())) return;
            string attackerId = payload["attackerId"]?.ToString();
            if (string.IsNullOrEmpty(attackerId)) return;
            NotifyCombatPresentation();

            int damage = Mathf.Max(0, Mathf.RoundToInt(payload["damage"]?.ToObject<float>() ?? 0f));
            int absorbed = Mathf.Max(0, Mathf.RoundToInt(payload["absorbed"]?.ToObject<float>() ?? 0f));
            string attacker = payload["attackerName"]?.ToString() ?? "Игрок";
            string type = payload["damageType"]?.ToString() ?? "ballistic";
            bool critical = payload["critical"]?.ToObject<bool>() == true;

            bool hasSource = TryDamageSource(payload, attackerId, out Vector3 source);
            if (hasSource) Player.View?.PlayHit(source, damage, critical);
            else Player.View?.PlayHit();
            Audio?.PlayHurt(damage);
            if (hasSource) Fx?.PlayDamagePulse(damage, Player.transform.position, source);
            else Fx?.PlayDamagePulse(damage);
            Float("-" + damage, Player.transform.position,
                critical ? new Color(1f, 0.72f, 0.2f) : new Color(1f, 0.36f, 0.29f));
            AddLog(attacker + (critical ? " наносит критический удар" : " атакует")
                + " (" + DamageTypeLabel(type) + "): -" + damage + " HP"
                + (absorbed > 0 ? ", броня " + absorbed : string.Empty));
            if (payload["secondChance"]?.ToObject<bool>() == true)
                AddLog("Второй шанс: смертельный удар оставил 1 HP.");
        }

        private bool TryDamageSource(JObject payload, string attackerId, out Vector3 source)
        {
            source = Vector3.zero;
            if (payload["sourceX"] != null && payload["sourceZ"] != null)
            {
                source = RoaCoords.ToUnity(payload["sourceX"].ToObject<float>(),
                                           payload["sourceZ"].ToObject<float>());
                return true;
            }
            return RemotePlayers != null && RemotePlayers.TryGetPosition(attackerId, out source);
        }

        private void HandleEnemyAttackMiss(JObject payload)
        {
            if (Player == null) return;
            NotifyCombatPresentation();
            string name = payload?["enemyName"]?.ToString() ?? "Противник";
            Float("Промах", Player.transform.position, new Color(0.85f, 0.82f, 0.7f));
            AddLog(name + " промахивается.");
        }

        private void HandlePlayerStatusEffect(JObject payload)
        {
            if (payload?["effect"]?.ToString() != "infection" || Player == null) return;
            int damage = Mathf.Max(0, payload["damage"]?.ToObject<int>() ?? 0);
            if (damage <= 0) return;
            Audio?.PlayHurt(damage);
            Fx?.PlayDamagePulse(damage);
            Float("-" + damage, Player.transform.position, new Color(0.62f, 0.81f, 0.45f));
            AddLog("Инфекция: -" + damage + " HP. Нужны антибиотики.");
        }

        private void HandleEnemyKilled(JObject payload)
        {
            if (payload == null || payload["killerId"]?.ToString() != Socket?.Session?.Id) return;
            float delay = PeekMeleePresentationDelay();
            if (delay > 0.001f)
            {
                StartCoroutine(PresentEnemyKillAfterDelay((JObject)payload.DeepClone(), delay));
                return;
            }
            PresentEnemyKill(payload);
        }

        private IEnumerator PresentEnemyKillAfterDelay(JObject payload, float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            PresentEnemyKill(payload);
        }

        private void PresentEnemyKill(JObject payload)
        {
            int xp = Mathf.Max(0, payload?["xp"]?.ToObject<int>() ?? 0);
            if (xp <= 0) return;
            Audio?.PlayKillConfirm();
            Vector3 position = RoaCoords.ToUnity(
                payload["x"]?.ToObject<float>() ?? 0f,
                payload["z"]?.ToObject<float>() ?? 0f);
            Float("+" + xp + " XP", position, new Color(0.89f, 0.77f, 0.42f));
        }

        private void Update()
        {
            if (Socket == null || Enemies == null || Player == null) return;
            if (Socket.Phase != RoaSocketClient.ConnectionPhase.Joined) return;

            bool inputAllowed = InputAllowed();
            bool pointerAllowed = WorldPointerAllowed();
            UpdateHoverTarget(pointerAllowed);
            EnsureFireMode();
            if (inputAllowed && Input.GetKeyDown(ModeKey) && !RoaPipboyCanvas.TypingInInputField()) CycleFireMode();
            if (inputAllowed && Input.GetKeyDown(ReloadKey) && !RoaPipboyCanvas.TypingInInputField()) Reload();
            bool mouseHeld = !MobileInputMode && Input.GetMouseButton(0);
            if (!mouseHeld) _desktopBlockedAttackHeld = false;
            if (!mouseHeld) _gatherClickHeld = false;
            if (!mouseHeld) _desktopUiPressHeld = false;
            if (mouseHeld && (!inputAllowed
                || (Input.GetMouseButtonDown(0) && PointerOverInteractiveUi(Input.mousePosition))))
                _desktopUiPressHeld = true;
            // Сбор как в Albion: клик по ресурсу, когда под курсором нет цели,
            // начинает сбор, а не выстрел, и удержание кнопки после него не стреляет.
            // Окна и PIP-ASH отсеиваются в inputAllowed; интерактивный UI
            // проверяется только в начале нажатия, без декоративных HUD-слоёв.
            // Попадание в модель узла — явное намерение и выигрывает даже у цели
            // оружия; близость луча к точке узла — только когда цели нет.
            if (inputAllowed && mouseHeld && !_desktopUiPressHeld && Input.GetMouseButtonDown(0)
                && Interaction != null
                && Interaction.TryGatherAtScreenPoint(Input.mousePosition, _hoverTarget != null))
                _gatherClickHeld = true;
            if (inputAllowed && mouseHeld && !_desktopUiPressHeld && !_gatherClickHeld
                && Time.time >= _nextRequestAt)
            {
                // Выстрел обрывает сбор: руки заняты оружием.
                if (Interaction != null && Interaction.GatherActive) Interaction.StopGather(null);
                Attack();
            }
            UpdateTargetingFeedback(pointerAllowed);

            for (int i = _floating.Count - 1; i >= 0; i--)
                if (Time.time > _floating[i].Until) _floating.RemoveAt(i);
            for (int i = _hitConfirmations.Count - 1; i >= 0; i--)
                if (RoaCombatConfirmation.Expired(
                    Time.unscaledTime - _hitConfirmations[i].Started,
                    _hitConfirmations[i].Killed)) _hitConfirmations.RemoveAt(i);
        }

        private bool InputAllowed()
        {
            return WorldPointerAllowed() && !ArtifactAimBlocksAttack(Inventory != null && Inventory.IsArtifactAiming,
                Inventory != null ? Inventory.ArtifactAimConsumedFrame : -1, Time.frameCount);
        }

        private bool WorldPointerAllowed()
        {
            return InputEnabled && !RoaGameBootstrap.BlocksWorldHud && !RoaHudLayout.Editing
                && RoaGameBootstrap.Active?.PersonalBaseCanvas?.CapturesPlacementInput != true
                && !UiBlocksAttack(
                    Interaction != null && Interaction.IsPanelOpen,
                    PipboyCanvas != null && PipboyCanvas.IsOpen,
                    Pipboy != null && Pipboy.PointerOverUi,
                    Inventory != null && Inventory.IsOpen);
        }

        public static bool ArtifactAimBlocksAttack(bool aiming, int consumedFrame, int currentFrame)
        {
            return aiming || consumedFrame == currentFrame;
        }

        public static bool UiBlocksAttack(bool interactionOpen, bool pipboyCanvasOpen,
                                          bool pipboyOpen, bool inventoryOpen)
        {
            return interactionOpen || pipboyCanvasOpen || pipboyOpen || inventoryOpen;
        }

        public bool PointerOverInteractiveUi(Vector2 screenPoint)
        {
            return PointerOverInteractiveUi(screenPoint, _uiRaycastResults);
        }

        public static bool PointerOverInteractiveUi(Vector2 screenPoint, List<RaycastResult> results)
        {
            EventSystem events = EventSystem.current;
            if (events == null) return false;
            results.Clear();
            events.RaycastAll(new PointerEventData(events) { position = screenPoint }, results);
            for (int i = 0; i < results.Count; i++)
            {
                GameObject hit = results[i].gameObject;
                if (hit == null) continue;
                // Decorative HUD graphics may cover the world. Only controls and
                // panels that actually handle pointer input consume a world click.
                if (hit.GetComponentInParent<Selectable>() != null
                    || ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit) != null
                    || ExecuteEvents.GetEventHandler<IPointerDownHandler>(hit) != null
                    || ExecuteEvents.GetEventHandler<IDragHandler>(hit) != null
                    || ExecuteEvents.GetEventHandler<IScrollHandler>(hit) != null)
                    return true;
            }
            return false;
        }

        private void UpdateHoverTarget(bool enabled)
        {
            UpdateHoverTargetAtScreenPoint(enabled, Input.mousePosition);
        }

        private void UpdateHoverTargetAtScreenPoint(bool enabled, Vector2 screenPoint)
        {
            if (!enabled)
            {
                _hoverTarget = null;
                return;
            }

            if (MobileInputMode)
            {
                RefreshMobileAimTarget();
                return;
            }

            if (PointerOverInteractiveUi(screenPoint))
            {
                _hoverTarget = null;
                return;
            }
            Camera hoverCamera = Camera.main;
            if (hoverCamera == null)
            {
                _hoverTarget = null;
                return;
            }

            // Hover follows the visible actor under the pointer, including a
            // friendly NPC or a model outside weapon range. A nearer actor on
            // the firing line must not steal this actor's hover ring.
            Ray hoverRay = hoverCamera.ScreenPointToRay(screenPoint);
            bool hasEnemy = Enemies.TryFindTargetUnderCursor(hoverRay,
                out string enemyId, out Vector3 enemyPosition, out float enemyCursorDistance);
            PublicPlayer remote = null;
            Vector3 remotePosition = Vector3.zero;
            float remoteCursorDistance = float.PositiveInfinity;
            bool hasRemote = RemotePlayers != null && RemotePlayers.TryFindTargetUnderCursor(hoverRay,
                out remote, out remotePosition, out remoteCursorDistance);

            if (hasRemote && (!hasEnemy || remoteCursorDistance < enemyCursorDistance))
            {
                SetRemoteAimTarget(remote, remotePosition);
                return;
            }

            if (hasEnemy && SetEnemyAimTarget(enemyId, enemyPosition)) return;

            // Retain ground-point aiming assistance when no model is hovered.
            // Actual shots keep their existing first-actor/obstruction checks.
            if (TryScreenPointToWorld(screenPoint, out Vector3 cursor)
                && TryResolvePrimaryTarget(cursor, out string resolvedEnemyId,
                    out Vector3 resolvedEnemyPosition, out PublicPlayer resolvedRemote,
                    out Vector3 resolvedRemotePosition, hoverRay))
            {
                if (resolvedRemote != null)
                {
                    SetRemoteAimTarget(resolvedRemote, resolvedRemotePosition);
                    return;
                }
                if (!string.IsNullOrEmpty(resolvedEnemyId)
                    && SetEnemyAimTarget(resolvedEnemyId, resolvedEnemyPosition)) return;
            }
            _hoverTarget = null;
        }

        /// <summary>
        /// Mobile auto-target supplies its intended point here. Combat resolves
        /// that point through the same line selector as a real shot, so a nearer
        /// actor intercepting the line is shown before the player presses fire.
        /// </summary>
        public void SetMobileAimTarget(string targetId, Vector3 position)
        {
            _mobileAimTargetId = targetId ?? string.Empty;
            _mobileAimPosition = position;
            if (MobileInputMode) RefreshMobileAimTarget();
        }

        public void ClearMobileAimTarget()
        {
            _mobileAimTargetId = string.Empty;
            if (MobileInputMode) _hoverTarget = null;
        }

        private void RefreshMobileAimTarget()
        {
            if (string.IsNullOrEmpty(_mobileAimTargetId))
            {
                _hoverTarget = null;
                return;
            }

            if (TryResolvePrimaryTarget(_mobileAimPosition, out string enemyId,
                out Vector3 enemyPosition, out PublicPlayer remote, out Vector3 remotePosition))
            {
                if (remote != null)
                {
                    SetRemoteAimTarget(remote, remotePosition);
                    return;
                }
                if (!string.IsNullOrEmpty(enemyId) && SetEnemyAimTarget(enemyId, enemyPosition)) return;
            }

            // The selected enemy can still be valid but outside this weapon's
            // range. Keep it visible as an explicit out-of-range target.
            if (!SetEnemyAimTarget(_mobileAimTargetId, _mobileAimPosition)
                && !SetSelectedRemoteAimTarget(_mobileAimTargetId)) _hoverTarget = null;
        }

        /// <summary>Выбранный в мобильном цикле игрок остаётся подсвеченным и вне дальности оружия.</summary>
        private bool SetSelectedRemoteAimTarget(string id)
        {
            string prefix = RoaRemotePlayers.MobileTargetPrefix;
            if (RemotePlayers == null || string.IsNullOrEmpty(id) || !id.StartsWith(prefix, StringComparison.Ordinal)) return false;
            if (!RemotePlayers.TryGetTargetable(id.Substring(prefix.Length), out PublicPlayer remote, out Vector3 position)) return false;
            SetRemoteAimTarget(remote, position);
            return true;
        }

        private bool SetEnemyAimTarget(string enemyId, Vector3 position)
        {
            if (!Enemies.TryGetSnapshot(enemyId, out JObject snapshot)) return false;
            _hoverPosition = position;
            _hoverTarget = snapshot;
            return true;
        }

        private void SetRemoteAimTarget(PublicPlayer remote, Vector3 position)
        {
            _hoverPosition = position;
            _hoverTarget = new JObject
            {
                ["id"] = remote.Id ?? string.Empty,
                ["name"] = remote.Name ?? "Игрок",
                ["hp"] = remote.Hp,
                ["maxHp"] = Mathf.Max(1, remote.MaxHp),
                ["dead"] = remote.Dead,
                ["isRemotePlayer"] = true,
                ["worldFactionId"] = remote.WorldFactionId ?? remote.FactionId ?? string.Empty
            };
        }
        public bool TriggerAttackAt(Vector3 worldTarget)
        {
            if (Socket == null || Enemies == null || Player == null) return false;
            if (Socket.Phase != RoaSocketClient.ConnectionPhase.Joined || !InputAllowed()) return false;
            if (Time.time < _nextRequestAt) return false;
            EnsureFireMode();
            if (BlockForbiddenAttack()) return false;
            Player.AimAtWorld(worldTarget);
            AttackAt(worldTarget);
            return true;
        }

        /// <summary>
        /// Тот же экранный путь, что у аппаратного курсора. Публичный вход нужен
        /// также мобильному/диагностическому слою: экранная точка сначала
        /// проецируется на землю, затем проходит обычный выбор цели и server ack.
        /// </summary>
        public bool TriggerAttackAtScreenPoint(Vector2 screenPoint)
        {
            if (Socket == null || Enemies == null || Player == null) return false;
            if (Socket.Phase != RoaSocketClient.ConnectionPhase.Joined || !InputAllowed()) return false;
            if (Time.time < _nextRequestAt || !TryScreenPointToWorld(screenPoint, out Vector3 cursor)) return false;
            EnsureFireMode();
            if (BlockForbiddenAttack()) return false;
            AttackAt(cursor, Camera.main.ScreenPointToRay(screenPoint));
            return true;
        }

        /// <summary>Read-only проверка основного PvP target-selection для экранной точки.</summary>
        public bool TryResolveRemoteTargetAtScreenPoint(Vector2 screenPoint,
                                                         out PublicPlayer target,
                                                         out Vector3 targetPosition)
        {
            target = null;
            targetPosition = Vector3.zero;
            if (Player == null || !TryScreenPointToWorld(screenPoint, out Vector3 cursor)) return false;
            TryResolvePrimaryTarget(cursor, out _, out _, out target, out targetPosition,
                Camera.main.ScreenPointToRay(screenPoint));
            return target != null;
        }

        public void TriggerReload()
        {
            if (!InputAllowed()) return;
            EnsureFireMode();
            Reload();
        }

        public void TriggerCycleFireMode()
        {
            if (!InputAllowed()) return;
            EnsureFireMode();
            CycleFireMode();
        }

        private void Attack()
        {
            TriggerAttackAtScreenPoint(Input.mousePosition);
        }

        /// <summary>
        /// Known server-side action bans that the client can determine without a
        /// round trip. They must be checked before recoil, muzzle flash, audio and
        /// the volatile shoot/melee relay are started.
        /// </summary>
        public static string ForbiddenAttackReason(bool downed, LocationDefinition location, bool mounted = false)
        {
            if (downed) return "Вы без сознания и не можете атаковать.";
            // Сервер отказывает седоку тем же текстом: руки держат руль.
            if (mounted) return "За рулём не стреляют: B — выйти из транспорта.";
            return string.Empty;
        }

        /// <summary>
        /// Режимы зоны, в которых сервер разрешает PvP. Сервер шлёт канонические id,
        /// неизвестное он считает мирной зоной — и клиент тоже.
        /// </summary>
        public static bool ZoneModeAllowsPvp(string mode)
        {
            return mode == "pvp" || mode == "pvpEvent" || mode == "pvpFullDrop" || mode == "pvpBlack";
        }

        /// <summary>
        /// Клиентское зеркало serverPlayerCanDamagePlayer для мобильной автоцели:
        /// зона с PvP, не союзная фракция, не друг, не соклановец, не спутник по
        /// отряду каравана, а в Сердцевине — не подписавший тот же контракт, не с
        /// платформы фракции и не цель, стоящая на своей платформе (сервер защищает
        /// её вне боя; клиент боя цели не видит и её не предлагает). Сбор клана
        /// по-прежнему называет protectedReason сервера. Зону подтверждают оба
        /// источника: self (сервер присылает его и после переноса) и строка HUD.
        /// Координаты — серверные.
        /// </summary>
        public static bool PvpTargetAllowed(JObject self, JObject social, PublicPlayer remote, string hudPvpMode,
            LocationDefinition location = null, float selfX = 0f, float selfZ = 0f)
        {
            if (remote == null || remote.Dead || remote.Downed || remote.Hp <= 0) return false;
            JToken pvp = self?["zoneRules"]?["pvp"];
            bool selfZone = pvp != null && pvp.Type == JTokenType.Boolean
                ? pvp.Value<bool>()
                : ZoneModeAllowsPvp(self?["pvpMode"]?.ToString());
            if (!selfZone) return false;
            if (hudPvpMode != null && !ZoneModeAllowsPvp(hudPvpMode)) return false;
            string ownFaction = self?["worldFactionId"]?.ToString();
            if (string.IsNullOrEmpty(ownFaction)) ownFaction = self?["factionId"]?.ToString();
            string otherFaction = string.IsNullOrEmpty(remote.WorldFactionId) ? remote.FactionId : remote.WorldFactionId;
            if (CombatFactionsAllied(ownFaction, otherFaction)) return false;
            if (social == null || !social.HasValues) social = self?["socialState"] as JObject;
            string who = string.IsNullOrEmpty(remote.CharacterId) ? remote.Id : remote.CharacterId;
            if (SocialListHas(social?["friends"] as JArray, who)
                || SocialListHas(social?["clan"]?["members"] as JArray, who)) return false;
            string ownParty = (self?["uiSnapshots"]?["world"]?["globalMap"] as JObject)?["attachedPartyId"]?.ToString();
            if (!string.IsNullOrEmpty(ownParty) && string.Equals(ownParty, remote.WorldPartyId, StringComparison.Ordinal)) return false;
            if (string.IsNullOrEmpty((self?["zoneRules"] as JObject)?["territoryId"]?.ToString())) return true;
            string ownContract = (self?["territoryFaction"] as JObject)?["factionId"]?.ToString();
            string otherContract = remote.TerritoryFactionId ?? string.Empty;
            if (!string.IsNullOrEmpty(ownContract) && string.Equals(ownContract, otherContract, StringComparison.Ordinal)) return false;
            if (TerritoryPlatformAt(location, selfX, selfZ) != null) return false;
            WorldZone platform = TerritoryPlatformAt(location, remote.X, remote.Z);
            return platform == null || !string.Equals(platform.FactionId ?? string.Empty, otherContract, StringComparison.Ordinal);
        }

        /// <summary>Платформа фракции под серверной точкой, как serverTerritoryPlatformZoneAt.</summary>
        public static WorldZone TerritoryPlatformAt(LocationDefinition location, float serverX, float serverZ)
        {
            if (location?.WorldZones == null) return null;
            foreach (WorldZone zone in location.WorldZones)
            {
                if (zone == null || zone.Type != "factionPlatform") continue;
                Vector3 center = RoaCoords.TileToWorld(zone.Tx, zone.Tz, location.TileWidth, location.TileDepth);
                RoaCoords.ToServer(center, out float centerX, out float centerZ);
                float dx = serverX - centerX;
                float dz = serverZ - centerZ;
                if (dx * dx + dz * dz <= zone.Radius * zone.Radius) return zone;
            }
            return null;
        }

        /// <summary>Союз фракций как на сервере: одна фракция или пара Управа — Лига Тракта.</summary>
        public static bool CombatFactionsAllied(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
            return left == right
                || (left == "uprava" && right == "tract_league")
                || (left == "tract_league" && right == "uprava");
        }

        private static bool SocialListHas(JArray rows, string id)
        {
            if (rows == null || string.IsNullOrEmpty(id)) return false;
            foreach (JToken row in rows)
                if (string.Equals(row?["id"]?.ToString(), id, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Можно ли предложить игрока мобильной автоцели прямо сейчас.</summary>
        public bool CanOfferRemoteTarget(PublicPlayer remote)
        {
            LocationDefinition location = Bootstrap?.Loader?.Current;
            if (IsFactionCapitalLocation(location)) return false;
            float selfX = 0f, selfZ = 0f;
            if (Player != null) RoaCoords.ToServer(Player.transform.position, out selfX, out selfZ);
            return PvpTargetAllowed(Socket?.Session?.Self, Pipboy != null ? Pipboy.SocialState() : null, remote, Hud?.PvpMode,
                location, selfX, selfZ);
        }

        public static bool IsFactionCapitalLocation(LocationDefinition location)
        {
            string id = location?.Id ?? string.Empty;
            return id == "settlement" || id == "scrapTown"
                || id == "relayStation" || id == "caravanCamp";
        }

        private string CurrentForbiddenAttackReason()
        {
            bool downed = (Player != null && Player.Downed)
                || Socket?.Session?.Self?["downed"]?.ToObject<bool>() == true;
            LocationDefinition location = Bootstrap?.Loader?.Current;
            if (location == null && Bootstrap?.Loader != null)
                location = Bootstrap.Loader.GetDefinition(Socket?.Session?.LocationId);
            return ForbiddenAttackReason(downed, location, Player != null && Player.Mounted);
        }

        private bool BlockForbiddenAttack()
        {
            string reason = CurrentForbiddenAttackReason();
            if (string.IsNullOrEmpty(reason)) return false;

            // Holding the mouse must remain silent after the first denied press.
            // Touch controls can generate repeated pointer events, so they also
            // share a short feedback cooldown.
            bool mayReport = MobileInputMode || !_desktopBlockedAttackHeld;
            if (!MobileInputMode) _desktopBlockedAttackHeld = true;
            if (mayReport && Time.unscaledTime >= _nextBlockedAttackFeedbackAt)
            {
                _nextBlockedAttackFeedbackAt = Time.unscaledTime + BlockedAttackFeedbackSeconds;
                AddLog(reason);
            }

            _nextRequestAt = Time.time + Mathf.Max(MinRequestInterval, 0.18f);
            return true;
        }

        private RoaWeaponReadiness.Frame EvaluateWeaponReadiness()
        {
            JObject combat = Socket?.Session?.Combat;
            JObject self = Socket?.Session?.Self;
            float actionPoints = Hud != null
                ? Hud.Ap : self?["ap"]?.ToObject<float>() ?? 0f;
            int reserveAmmo = Hud != null
                ? Hud.ReserveAmmo : combat?["reserveAmmo"]?.ToObject<int>() ?? 0;
            float cooldown = Hud != null ? Hud.CooldownRemainingSeconds : 0f;
            return RoaWeaponReadiness.Evaluate(
                HasAmmoWeapon(), HasUsableRound, reserveAmmo,
                actionPoints, CurrentAttackApCost, cooldown,
                _reloadRequestInFlight, ReloadVisualRemaining, AttackRequestPending);
        }

        private bool BlockKnownImpossibleAttack()
        {
            RoaWeaponReadiness.Frame readiness = EvaluateWeaponReadiness();
            switch (readiness.Kind)
            {
                case RoaWeaponReadinessKind.AttackPending:
                    _nextRequestAt = Time.time + 0.04f;
                    return true;
                case RoaWeaponReadinessKind.Cooldown:
                    float cooldown = Hud != null ? Hud.CooldownRemainingSeconds : 0.08f;
                    _nextRequestAt = Time.time + Mathf.Clamp(cooldown, 0.035f, 0.12f);
                    return true;
                case RoaWeaponReadinessKind.LowActionPoints:
                    _nextRequestAt = Time.time + 0.24f;
                    AddLog(readiness.Label);
                    return true;
                default:
                    // Reloading is a cosmetic tail after the authoritative ACK:
                    // firing intentionally cancels it below. Empty magazines and
                    // a pending reload have their own tactile feedback above.
                    return false;
            }
        }

        private void BeginAttackRequest(string attackToken, bool melee, float visualStartedAt)
        {
            _pendingAttackToken = attackToken ?? string.Empty;
            _attackRequestTimeoutAt = Time.unscaledTime + AttackRequestTimeoutSeconds;
            _meleePresentationToken = melee ? _pendingAttackToken : string.Empty;
            _meleeVisualStartedAt = melee ? visualStartedAt : -100f;
        }

        /// <summary>
        /// Сколько ещё ждать до контактной позы уже начатого замаха. Серверный
        /// ACK и состояние игрока применяются сразу; задерживается только видимый
        /// результат на цели.
        /// </summary>
        public static float MeleePresentationDelay(float visualStartedAt, float now,
            float swingSeconds = RoaMeleeGrip.DefaultSwingSeconds)
        {
            return Mathf.Max(0f, visualStartedAt
                + RoaMeleeGrip.StrikeContactSeconds(swingSeconds) - now);
        }

        private float PeekMeleePresentationDelay()
        {
            if (string.IsNullOrEmpty(_meleePresentationToken)) return 0f;
            return MeleePresentationDelay(_meleeVisualStartedAt, Time.unscaledTime);
        }

        private bool TryTakeMeleePresentationDelay(string attackToken, out float delay)
        {
            delay = 0f;
            if (string.IsNullOrEmpty(attackToken)
                || !string.Equals(_meleePresentationToken, attackToken, StringComparison.Ordinal))
                return false;

            delay = MeleePresentationDelay(_meleeVisualStartedAt, Time.unscaledTime);
            _meleePresentationToken = string.Empty;
            _meleeVisualStartedAt = -100f;
            return true;
        }

        private void CompleteAttackRequest(string attackToken, JObject ack)
        {
            float retry = AuthoritativeRetrySeconds(ack);
            if (retry > 0f) _nextRequestAt = Mathf.Max(_nextRequestAt, Time.time + retry);
            if (!string.Equals(_pendingAttackToken, attackToken, StringComparison.Ordinal)) return;
            _pendingAttackToken = string.Empty;
            _attackRequestTimeoutAt = -100f;
        }

        public static float AuthoritativeRetrySeconds(JObject ack)
        {
            if (ack == null) return 0f;
            float retryMs = Mathf.Max(0f, ack["retryAfterMs"]?.ToObject<float>() ?? 0f);
            float cooldownMs = Mathf.Max(0f,
                ack["combat"]?["cooldownRemainingMs"]?.ToObject<float>() ?? 0f);
            return Mathf.Clamp(Mathf.Max(retryMs, cooldownMs) / 1000f, 0f, 5f);
        }
        private void AttackAt(Vector3 cursor, Ray? screenRay = null)
        {
            if (TryApplyHeldMedicine(cursor)) return;
            NotifyCombatPresentation();
            string weapon = ActiveWeapon();
            if (_reloadRequestInFlight)
            {
                _nextRequestAt = Time.time + Mathf.Max(MinRequestInterval, 0.16f);
                AddLog("Перезарядка подтверждается сервером.");
                return;
            }
            if (Player != null && Player.View != null && Player.View.FireObstructed)
            {
                // IK уже поднял оружие у стены. Не отправляем заведомо
                // невозможный выстрел: игрок не теряет ОД/патроны, а другие
                // клиенты не увидят трассер сквозь препятствие.
                _nextRequestAt = Time.time + Mathf.Max(MinRequestInterval, 0.16f);
                Player.View.PlayBlockedFireContact();
                Audio?.PlayWeaponBlocked();
                AddLog("Ствол упирается в препятствие.");
                return;
            }

            if (HasAmmoWeapon() && !HasUsableRound)
            {
                _nextRequestAt = Time.time + Mathf.Max(MinRequestInterval, 0.18f);
                Audio?.PlayDryFire();
                int reserve = Hud != null
                    ? Hud.ReserveAmmo : Socket?.Session?.Combat?["reserveAmmo"]?.ToObject<int>() ?? 0;
                string reloadHint = MobileInputMode
                    ? "Магазин пуст. Нажмите перезарядку над кнопкой огня."
                    : "Магазин пуст — нажмите R.";
                AddLog(reserve > 0 ? reloadHint : "Боеприпасы закончились.");
                return;
            }

            if (BlockKnownImpossibleAttack()) return;

            if (_reloadVisualEndsAt > Time.unscaledTime)
            {
                _reloadVisualEndsAt = -100f;
                Player.View?.CancelReload();
            }

            _nextRequestAt = Time.time + MinRequestInterval;

            Vector3 self = Player.transform.position;
            Vector3 targetPosition = cursor;
            RoaCoords.ToServer(self, out float selfX, out float selfZ);
            RoaCoords.ToServer(targetPosition, out float targetX, out float targetZ);

            float angle = RoaCoords.YawDegToAngle(Player.transform.eulerAngles.y);

            // Замах проигрывается сразу, не дожидаясь ответа сервера: иначе
            // удар отставал бы от нажатия на величину задержки. Состояние
            // игрока применяется сразу; HP/смерть выбранной PvE-цели и видимый
            // результат ближнего удара ждут фактического контакта оружия.
            bool meleeAttack = !HasAmmoWeapon();
            string requestFireMode = _fireMode;
            float attackVisualStartedAt = Time.unscaledTime;
            if (meleeAttack && Player.View != null) Player.View.PlayAttack();

            string attackToken = Guid.NewGuid().ToString("N");
            BeginAttackRequest(attackToken, meleeAttack, attackVisualStartedAt);
            if (meleeAttack)
                SendAttackVisual(self, targetPosition, selfX, selfZ, targetX, targetZ,
                    angle, requestFireMode);

            // Вспышка, звук, отдача и реле другим клиентам должны означать
            // потраченный сервером патрон. При отказе (включая поломку) их нет.
            Action<JObject> confirmedShot = null;
            if (!meleeAttack)
                confirmedShot = ack =>
                {
                    if (ack?["ok"]?.ToObject<bool>() != true || Player == null || Socket == null)
                        return;
                    Player.View?.PlayAttack();
                    SendAttackVisual(self, targetPosition, selfX, selfZ, targetX, targetZ,
                        angle, requestFireMode);
                };

            if (RoaApocalypseModels.WeaponCombatId(weapon) == "rocketLauncher")
            {
                SendExplosion(selfX, selfZ, targetX, targetZ, angle, targetPosition,
                    attackToken, confirmedShot);
                return;
            }

            TryResolvePrimaryTarget(cursor, out string enemyId, out Vector3 enemyPosition,
                out PublicPlayer remote, out Vector3 remotePosition, screenRay);

            // The server resolves the first actor along this aim, including actors
            // hidden by fog or standing between us and the selected target.
            if (remote != null) targetPosition = remotePosition;
            else if (!string.IsNullOrEmpty(enemyId)) targetPosition = enemyPosition;
            RoaCoords.ToServer(targetPosition, out targetX, out targetZ);
            if (meleeAttack && !string.IsNullOrEmpty(enemyId))
                Enemies.BeginMeleePresentationHold(enemyId, RoaMeleeGrip.StrikeContactSeconds());
            SendUntargetedAttack(selfX, selfZ, targetX, targetZ, angle,
                targetPosition, enemyId, attackToken, confirmedShot);
        }

        public bool HasHeldMedkit => RoaArmorData.BaseId(
            Socket?.Session?.Self?["equipment"]?["weapon"]?.ToString() ?? string.Empty) == "medkit";

        private bool TryApplyHeldMedicine(Vector3 cursor)
        {
            if (!HasHeldMedkit) return false;
            _nextRequestAt = Time.time + 0.5f;
            string targetId = null;
            if (Enemies.TryFindTarget(cursor, 2.2f, out string npcId, out Vector3 position)
                && Enemies.TryGetSnapshot(npcId, out JObject npc)
                && npc?["hostileToPlayer"]?.Value<bool?>() == false
                && npc?["trainingTarget"]?.Value<bool?>() != true)
                targetId = npcId;
            if (string.IsNullOrEmpty(targetId))
            {
                AddLog("С аптечкой в руке нажмите на раненого персонажа.");
                return true;
            }
            Socket.EmitWithAck("healPlayer", new Dictionary<string, object>
            {
                ["targetId"] = targetId, ["itemId"] = "medkit"
            }, ack =>
            {
                if (ack?["self"] is JObject self) Socket.ApplyAuthoritativeSelf(self);
                if (ack?["enemy"] is JObject healedNpc) Enemies?.ApplyPublicEnemy(healedNpc);
                bool ok = ack?["ok"]?.Value<bool?>() == true;
                if (ok) Player?.View?.PlayAction("pickup", 1.35f);
                AddLog(ok ? "Раненому восстановлено " + ack["healed"] + " HP."
                    : ack?["error"]?.ToString() ?? "Не удалось применить аптечку.");
            });
            return true;
        }

        private bool TryScreenPointToWorld(Vector2 screenPoint, out Vector3 cursor)
        {
            cursor = Vector3.zero;
            Camera camera = Camera.main;
            if (camera == null || Player == null) return false;
            var ground = new Plane(Vector3.up, new Vector3(0f, Player.transform.position.y - 0.9f, 0f));
            Ray ray = camera.ScreenPointToRay(screenPoint);
            if (!ground.Raycast(ray, out float rayDistance)) return false;
            cursor = ray.GetPoint(rayDistance);
            return true;
        }

        /// <summary>
        /// Ближе этого ракета задевает стрелка: радиус ракетницы 4.2 м, навык и
        /// ранги подрывника до +0.85, радиус цели 0.72 и запас на отставание позиции.
        /// </summary>
        public const float RocketSelfSafeDistance = 6.3f;

        /// <summary>
        /// Оружие по площади: на телефоне короткий тап по миру задаёт точку взрыва.
        /// В мирной зоне тап молчит, кнопка ОГОНЬ работает как прежде.
        /// </summary>
        public bool UsesGroundTargeting
        {
            get
            {
                if (RoaApocalypseModels.WeaponCombatId(ActiveWeapon()) != "rocketLauncher") return false;
                JToken safe = Socket?.Session?.Self?["zoneRules"]?["safe"];
                if (safe != null && safe.Type == JTokenType.Boolean && safe.Value<bool>()) return false;
                return Hud == null || Hud.PvpMode != "peaceful";
            }
        }

        /// <summary>Точка взрыва под пальцем: не ближе безопасной дистанции и не дальше дальности оружия.</summary>
        public bool TryGroundPointAtScreen(Vector2 screenPoint, out Vector3 point)
        {
            point = Vector3.zero;
            if (Player == null || !TryScreenPointToWorld(screenPoint, out Vector3 hit)) return false;
            Vector3 from = Player.transform.position;
            Vector3 flat = hit - from;
            flat.y = 0f;
            if (flat.magnitude < RocketSelfSafeDistance) return false;
            float range = RoaCombatPreview.EffectiveRange(Socket?.Session?.Self, Socket?.Session?.Combat, _fireMode);
            point = range > 0f && flat.magnitude > range
                ? new Vector3(from.x, hit.y, from.z) + flat.normalized * range
                : hit;
            return true;
        }

        private bool TryResolvePrimaryTarget(Vector3 cursor,
                                             out string enemyId, out Vector3 enemyPosition,
                                             out PublicPlayer player, out Vector3 playerPosition,
                                             Ray? screenRay = null)
        {
            enemyId = null;
            enemyPosition = Vector3.zero;
            player = null;
            playerPosition = Vector3.zero;
            if (Player == null || Enemies == null) return false;

            Vector3 origin = Player.transform.position;
            Vector3 direction = cursor - origin;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return false;
            float maxRange = RoaCombatPreview.EffectiveRange(
                Socket?.Session?.Self, Socket?.Session?.Combat, _fireMode);
            bool hasEnemy = Enemies.TryFindTargetAlongRay(origin, direction, maxRange,
                out enemyId, out enemyPosition, out _, out _);
            float playerProjection = float.PositiveInfinity;
            bool hasPlayer = RemotePlayers != null && RemotePlayers.TryFindTargetAlongRay(
                origin, direction, maxRange, RemotePlayerHitRadius,
                out player, out playerPosition, out playerProjection, out _);
            Vector3 enemyDelta = enemyPosition - origin;
            enemyDelta.y = 0f;
            float enemyDistance = hasEnemy ? enemyDelta.magnitude : float.PositiveInfinity;

            // Web compares the player's ray projection with the NPC's actual
            // planar distance, not its projection. Preserve that +5 cm tie break.
            if (hasPlayer && playerProjection <= enemyDistance + 0.05f)
            {
                enemyId = null;
                enemyPosition = Vector3.zero;
                return true;
            }
            if (hasEnemy)
            {
                player = null;
                playerPosition = Vector3.zero;
                return true;
            }

            // Курсор над высокой моделью проецируется на землю позади её ног.
            // Подсветка уже использует hit-test модели, но раньше сам выстрел
            // в такой ситуации отправлялся как combatAttack без цели и урона.
            // Ближний бой также терял цель вплотную (along < 0.45 м).
            if (screenRay.HasValue)
            {
                bool cursorEnemy = Enemies.TryFindTargetUnderCursor(screenRay.Value,
                    out string hitEnemyId, out Vector3 hitEnemyPosition, out float enemyCursorDistance);
                PublicPlayer hitPlayer = null;
                Vector3 hitPlayerPosition = Vector3.zero;
                float playerCursorDistance = float.PositiveInfinity;
                bool cursorPlayer = RemotePlayers != null && RemotePlayers.TryFindTargetUnderCursor(
                    screenRay.Value, out hitPlayer, out hitPlayerPosition,
                    out playerCursorDistance);
                if (cursorPlayer && playerCursorDistance < enemyCursorDistance
                    && TargetWithinRange(origin, hitPlayerPosition, maxRange))
                {
                    player = hitPlayer;
                    playerPosition = hitPlayerPosition;
                    return true;
                }
                if (cursorEnemy && TargetWithinRange(origin, hitEnemyPosition, maxRange))
                {
                    enemyId = hitEnemyId;
                    enemyPosition = hitEnemyPosition;
                    return true;
                }
            }

            // Для сенсорного управления и клика рядом с ногами модели берём
            // ближайшую цель в настроенном радиусе. Дальность остаётся
            // ограниченной оружием; окончательное решение принимает сервер.
            if (Enemies.TryFindTarget(cursor, TargetRadius,
                    out string nearbyId, out Vector3 nearbyPosition)
                && TargetWithinRange(origin, nearbyPosition, maxRange))
            {
                enemyId = nearbyId;
                enemyPosition = nearbyPosition;
                return true;
            }

            player = null;
            playerPosition = Vector3.zero;
            return false;
        }

        private static bool TargetWithinRange(Vector3 origin, Vector3 target, float maxRange)
        {
            Vector3 delta = target - origin;
            delta.y = 0f;
            return delta.sqrMagnitude <= maxRange * maxRange;
        }

        /// <summary>
        /// Визуальное реле для остальных клиентов. Урон не наносит и намеренно
        /// volatile: потерянный пакет вспышки ничего не ломает (SOCKET_EVENTS.md).
        /// </summary>
        private void SendAttackVisual(Vector3 self, Vector3 target,
                                      float selfX, float selfZ, float targetX, float targetZ,
                                      float angle, string fireMode)
        {
            JObject combat = Socket.Session?.Combat;
            bool melee = string.IsNullOrEmpty(combat?["ammoType"]?.ToString())
                && (combat?["magSize"]?.ToObject<int>() ?? 0) <= 0;
            string weapon = combat?["weapon"]?.ToString() ?? string.Empty;

            if (melee)
            {
                Audio?.PlayMeleeSwing(Player.transform.position, weapon);
                Socket.Emit("melee", new Dictionary<string, object>
                {
                    ["targetX"] = targetX,
                    ["targetZ"] = targetZ,
                    ["angle"] = angle,
                    ["weapon"] = weapon,
                    ["deviceType"] = MobileInputMode ? "mobile" : "desktop",
                    ["controlType"] = MobileInputMode ? "touch" : "keyboard_mouse"
                });
                return;
            }

            var shots = new List<KeyValuePair<string, string>>();
            JObject equipment = EquipmentSnapshot();
            if (fireMode == "dual" && HasDualPistolPair())
            {
                foreach (string handSlot in new[] { "weapon", "offhand" })
                {
                    if (LoadedRoundsForHand(handSlot) == 0) continue;
                    shots.Add(new KeyValuePair<string, string>(handSlot,
                        BaseItemId(equipment?[handSlot]?.ToString())));
                }
            }
            else
            {
                string handSlot = ActiveHandSlot();
                if (LoadedRoundsForHand(handSlot) != 0)
                {
                    string handWeapon = BaseItemId(equipment?[handSlot]?.ToString());
                    shots.Add(new KeyValuePair<string, string>(handSlot,
                        string.IsNullOrEmpty(handWeapon) ? weapon : handWeapon));
                }
            }

            // Снимок магазина нужен только для выбора руки: принятие выстрела
            // уже подтверждено сервером до вызова этого метода.
            if (shots.Count == 0) return;
            for (int i = 0; i < shots.Count; i++)
            {
                KeyValuePair<string, string> shot = shots[i];
                if (i == 0)
                    PlayRangedVisual(self, target, selfX, selfZ, targetX, targetZ,
                        angle, shot.Key, shot.Value, fireMode, true);
                else
                    StartCoroutine(PlayDelayedRangedVisual(self, target, selfX, selfZ,
                        targetX, targetZ, angle, shot.Key, shot.Value, fireMode));
            }
        }

        private IEnumerator PlayDelayedRangedVisual(Vector3 self, Vector3 target,
                                                     float selfX, float selfZ,
                                                     float targetX, float targetZ, float angle,
                                                     string handSlot, string weaponId,
                                                     string fireMode)
        {
            yield return new WaitForSecondsRealtime(0.09f);
            if (!string.IsNullOrEmpty(CurrentForbiddenAttackReason())) yield break;
            PlayRangedVisual(self, target, selfX, selfZ, targetX, targetZ,
                angle, handSlot, weaponId, fireMode, false);
        }

        private void PlayRangedVisual(Vector3 self, Vector3 target,
                                      float selfX, float selfZ, float targetX, float targetZ,
                                      float angle, string handSlot, string weaponId,
                                      string fireMode, bool addCameraImpulse)
        {
            if (Socket == null || Player == null) return;

            Vector3 dir = target - self;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.0001f) dir.Normalize();
            RoaCoords.ToServer(dir, out float dirX, out float dirZ);

            Vector3 start = Vector3.zero;
            bool exactMuzzle = Player.View != null
                && Player.View.TryGetMuzzle(handSlot, out start);
            if (!exactMuzzle)
            {
                float side = handSlot == "offhand" ? -0.34f : 0.34f;
                start = self + Player.transform.right * side
                    + Player.transform.forward * 0.24f + Vector3.up * 0.23f;
            }
            RoaCoords.ToServer(start, out float startX, out float startZ);

            Socket.Emit("shoot", new Dictionary<string, object>
            {
                ["shotSeq"] = ++_shotSeq,
                ["clientFiredAt"] = Mathf.RoundToInt(Time.realtimeSinceStartup * 1000f),
                ["startX"] = startX,
                ["startY"] = start.y,
                ["startZ"] = startZ,
                ["originX"] = selfX,
                ["originZ"] = selfZ,
                ["dirX"] = dirX,
                ["dirZ"] = dirZ,
                ["endX"] = targetX,
                ["endZ"] = targetZ,
                ["angle"] = angle,
                ["mode"] = fireMode,
                ["handSlot"] = handSlot,
                ["deviceType"] = MobileInputMode ? "mobile" : "desktop",
                ["controlType"] = MobileInputMode ? "touch" : "keyboard_mouse"
            });

            if (Fx == null) return;
            float groundAim = RoaCombatFx.ShotHeightAt(target.x, target.z, start.y - 1.12f,
                Fx.Loader != null ? Fx.Loader.SurfaceOverlay : RoaGameBootstrap.Active?.Loader?.SurfaceOverlay) - 0.1f;
            Vector3 end = new Vector3(target.x, Mathf.Max(groundAim, target.y + 0.23f), target.z);
            Fx.PlayShot(start, end, weaponId, exactMuzzle);
            if (addCameraImpulse)
            {
                float impulse = RoaCombatFx.ImpulseFor(weaponId) * (MobileInputMode ? 0.6f : 1f);
                RoaGameBootstrap.Active?.CameraRig?.AddImpulse(impulse);
            }
        }
        private void SendAuthoritativeHit(string enemyId,
                                          float selfX, float selfZ,
                                          float targetX, float targetZ,
                                          float angle, Vector3 targetPosition,
                                          string attackToken,
                                          bool multiTarget = false,
                                          float conePerp = 0f,
                                          float coneWidth = 0f,
                                          float shotDirX = 0f,
                                          float shotDirZ = 0f)
        {
            Socket.EmitWithAck("enemyHit", new Dictionary<string, object>
            {
                ["attackToken"] = attackToken,
                ["enemyId"] = enemyId,
                ["x"] = selfX,
                ["z"] = selfZ,
                ["targetX"] = targetX,
                ["targetZ"] = targetZ,
                ["angle"] = angle,
                ["mode"] = _fireMode,
                ["handSlot"] = ActiveHandSlot(),
                ["weapon"] = ActiveWeapon(),
                ["weaponRuntimeId"] = ActiveWeaponRuntimeId(),
                ["equipment"] = EquipmentSnapshot(),
                ["multiTarget"] = multiTarget,
                ["conePerp"] = conePerp,
                ["coneWidth"] = coneWidth,
                ["shotDirX"] = shotDirX,
                ["shotDirZ"] = shotDirZ
            }, ack =>
            {
                CompleteAttackRequest(attackToken, ack);
                HandleHitResult(ack, targetPosition, RoaCoords.ToUnity(selfX, selfZ), attackToken);
            });
        }

        private void SendAuthoritativePlayerHit(PublicPlayer target,
                                                float selfX, float selfZ,
                                                float targetX, float targetZ,
                                                float angle, Vector3 targetPosition,
                                                string attackToken)
        {
            if (target == null || string.IsNullOrEmpty(target.Id)) return;
            Socket.EmitWithAck("playerHit", new Dictionary<string, object>
            {
                ["attackToken"] = attackToken,
                ["targetId"] = target.Id,
                ["x"] = selfX,
                ["z"] = selfZ,
                ["targetX"] = targetX,
                ["targetZ"] = targetZ,
                ["angle"] = angle,
                ["mode"] = _fireMode,
                ["handSlot"] = ActiveHandSlot(),
                ["weapon"] = ActiveWeapon(),
                ["weaponRuntimeId"] = ActiveWeaponRuntimeId(),
                ["equipment"] = EquipmentSnapshot()
            }, ack =>
            {
                CompleteAttackRequest(attackToken, ack);
                HandlePlayerHitResult(ack, target, targetPosition,
                    RoaCoords.ToUnity(selfX, selfZ), attackToken);
            });
        }

        private void SendUntargetedAttack(float selfX, float selfZ,
                                          float targetX, float targetZ, float angle,
                                          Vector3 aimedPosition, string intendedEnemyId,
                                          string attackToken, Action<JObject> confirmedShot)
        {
            Socket.EmitWithAck("combatAttack", new Dictionary<string, object>
            {
                ["attackToken"] = attackToken,
                ["x"] = selfX,
                ["z"] = selfZ,
                ["targetX"] = targetX,
                ["targetZ"] = targetZ,
                ["angle"] = angle,
                ["mode"] = _fireMode,
                ["handSlot"] = ActiveHandSlot(),
                ["weapon"] = ActiveWeapon(),
                ["weaponRuntimeId"] = ActiveWeaponRuntimeId(),
                ["equipment"] = EquipmentSnapshot()
            }, ack =>
            {
                CompleteAttackRequest(attackToken, ack);
                confirmedShot?.Invoke(ack);
                HandleUntargetedAttackResult(ack, selfX, selfZ, targetX, targetZ,
                    aimedPosition, intendedEnemyId, attackToken);
            });
        }

        private void HandleUntargetedAttackResult(JObject ack, float selfX, float selfZ,
            float targetX, float targetZ, Vector3 aimedPosition, string intendedEnemyId, string attackToken)
        {
            if (ack == null) return;
            if (!string.IsNullOrEmpty(intendedEnemyId))
                Enemies.CompleteMeleePresentationHold(intendedEnemyId);
            Vector3 sourcePosition = RoaCoords.ToUnity(selfX, selfZ);
            if (ack["enemyResults"] is JArray enemyResults)
            {
                // Death broadcasts may already include every reward. Child
                // results contain intermediate self snapshots, so applying
                // them rolls the wallet back and emits a phantom expense.
                Socket.ApplyGameplayAck(ack);
                foreach (JToken row in enemyResults)
                {
                    if (!(row is JObject result)) continue;
                    JObject struck = result["enemy"] as JObject;
                    Vector3 impact = struck != null
                        ? RoaCoords.ToUnity(struck["x"]?.ToObject<float>() ?? targetX,
                            struck["z"]?.ToObject<float>() ?? targetZ)
                        : aimedPosition;
                    HandleHitResult(result, impact, sourcePosition, attackToken, false);
                }
                return;
            }
            if (ack["enemy"] is JObject enemy)
            {
                Vector3 impact = RoaCoords.ToUnity(
                    enemy["x"]?.ToObject<float>() ?? targetX,
                    enemy["z"]?.ToObject<float>() ?? targetZ);
                HandleHitResult(ack, impact, sourcePosition, attackToken);
                return;
            }
            if (ack["target"] is JObject target)
            {
                Vector3 impact = RoaCoords.ToUnity(
                    target["x"]?.ToObject<float>() ?? targetX,
                    target["z"]?.ToObject<float>() ?? targetZ);
                HandlePlayerHitResult(ack, target.ToObject<PublicPlayer>(), impact,
                    sourcePosition, attackToken);
                return;
            }
            TryTakeMeleePresentationDelay(attackToken, out float unusedPresentationDelay);
            Socket.ApplyGameplayAck(ack);
            if (ack["ok"]?.ToObject<bool>() != true)
            {
                AddLog(ack["error"]?.ToString() ?? "Атака отклонена.");
                return;
            }
            ApplyResolvedMode(ack);
        }

        private void SendExplosion(float selfX, float selfZ, float impactX, float impactZ,
                                   float angle, Vector3 impactPosition, string attackToken,
                                   Action<JObject> confirmedShot)
        {
            Socket.EmitWithAck("explosionAttack", new Dictionary<string, object>
            {
                ["attackToken"] = attackToken,
                ["weapon"] = ActiveWeapon(),
                ["weaponRuntimeId"] = ActiveWeaponRuntimeId(),
                ["handSlot"] = ActiveHandSlot(),
                ["mode"] = _fireMode,
                ["impactX"] = impactX,
                ["impactZ"] = impactZ,
                ["x"] = selfX,
                ["z"] = selfZ,
                ["angle"] = angle,
                ["equipment"] = EquipmentSnapshot()
            }, ack =>
            {
                CompleteAttackRequest(attackToken, ack);
                confirmedShot?.Invoke(ack);
                HandleExplosionResult(ack, impactPosition);
            });
        }

        private void HandleHitResult(JObject ack, Vector3 targetPosition, Vector3 sourcePosition,
                                     string attackToken, bool applyGameplayState = true)
        {
            bool meleePresentation = TryTakeMeleePresentationDelay(
                attackToken, out float presentationDelay);
            if (ack == null) return;
            if (applyGameplayState) Socket.ApplyGameplayAck(ack);
            ApplyResolvedMode(ack);

            bool accepted = ack["ok"]?.ToObject<bool>() == true;
            if (accepted && meleePresentation && presentationDelay > 0.001f)
            {
                StartCoroutine(PresentHitResultAfterDelay((JObject)ack.DeepClone(),
                    targetPosition, sourcePosition, attackToken, presentationDelay));
                return;
            }

            PresentHitResult(ack, targetPosition, sourcePosition, attackToken);
        }

        private IEnumerator PresentHitResultAfterDelay(JObject ack, Vector3 targetPosition,
                                                        Vector3 sourcePosition, string attackToken,
                                                        float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            PresentHitResult(ack, targetPosition, sourcePosition, attackToken);
        }

        private void PresentHitResult(JObject ack, Vector3 targetPosition, Vector3 sourcePosition,
                                      string attackToken)
        {
            bool accepted = ack["ok"]?.ToObject<bool>() == true;
            bool hit = accepted && (ack["hit"]?.ToObject<bool>() ?? true);
            int damage = Mathf.Max(0, Mathf.RoundToInt(ack["damage"]?.ToObject<float>() ?? 0f));
            bool critical = ack["critical"]?.ToObject<bool>() ?? false;
            JObject enemy = ack["enemy"] as JObject;
            string resultWeapon = ack["weapon"]?.ToString() ?? ActiveWeapon();
            string resolvedEnemyId = enemy?["id"]?.ToString();
            if (string.IsNullOrEmpty(RoaWeaponData.Get(resultWeapon).AmmoType)
                && !string.IsNullOrEmpty(resolvedEnemyId))
                Enemies.CompleteMeleePresentationHold(resolvedEnemyId);
            if (enemy != null)
            {
                if (hit) Enemies.ApplyPublicEnemyHit(enemy, sourcePosition, damage, critical);
                else Enemies.ApplyPublicEnemy(enemy);
            }

            if (!accepted)
            {
                // Отказы сервера уже на русском и пригодны для показа игроку:
                // мало ОД, пустой магазин, цель недоступна.
                string error = ack["error"]?.ToString();
                if (!string.IsNullOrEmpty(error)) AddLog(error);
                return;
            }

            // Выстрел приняли, ОД и патрон списаны, а урона нет: сервер
            // называет правило, и без этой строки отказ выглядит промахом.
            if (ack["protected"]?.ToObject<bool>() == true) { LogProtected(ack); return; }

            if (!hit)
            {
                float chance = ack["chance"]?.ToObject<float>() ?? 0f;
                string missWeapon = resultWeapon;
                if (!string.IsNullOrEmpty(RoaWeaponData.Get(missWeapon).AmmoType))
                {
                    float targetScale = Mathf.Max(0.72f, enemy?["scale"]?.ToObject<float>() ?? 1f);
                    Vector3 missPoint = RoaCombatFx.ResolveMissPoint(
                        sourcePosition, targetPosition, attackToken, targetScale);
                    Fx?.PlayMiss(missPoint, sourcePosition, missWeapon);
                }
                Float("мимо", targetPosition, new Color(0.72f, 0.72f, 0.72f));
                AddLog("Промах, шанс был " + Mathf.RoundToInt(chance) + "%");
                return;
            }

            bool dead = enemy?["dead"]?.ToObject<bool>() ?? false;
            string weapon = resultWeapon;
            if (string.IsNullOrEmpty(RoaWeaponData.Get(weapon).AmmoType))
                Audio?.PlayMeleeImpact(targetPosition, weapon, critical);
            Audio?.PlayHitConfirm(critical);
            Fx?.PlayConfirmedHit(targetPosition, sourcePosition, weapon, critical, dead);
            ConfirmHit(targetPosition, critical, dead);

            Float((critical ? "КРИТ " : "") + damage, targetPosition,
                critical ? new Color(1f, 0.85f, 0.25f) : new Color(1f, 0.45f, 0.4f));

            string name = enemy?["name"]?.ToString() ?? "цель";
            AddLog(name + ": " + damage + (critical ? " (крит)" : "") + (dead ? " — убит" : ""));
        }

        private void HandlePlayerHitResult(JObject ack, PublicPlayer target, Vector3 targetPosition,
                                           Vector3 sourcePosition, string attackToken)
        {
            bool meleePresentation = TryTakeMeleePresentationDelay(
                attackToken, out float presentationDelay);
            if (ack == null) return;
            Socket.ApplyGameplayAck(ack);
            ApplyResolvedMode(ack);

            bool accepted = ack["ok"]?.ToObject<bool>() == true;
            if (accepted && meleePresentation && presentationDelay > 0.001f)
            {
                StartCoroutine(PresentPlayerHitResultAfterDelay((JObject)ack.DeepClone(), target,
                    targetPosition, sourcePosition, attackToken, presentationDelay));
                return;
            }

            PresentPlayerHitResult(ack, target, targetPosition, sourcePosition, attackToken);
        }

        private IEnumerator PresentPlayerHitResultAfterDelay(JObject ack, PublicPlayer target,
                                                              Vector3 targetPosition,
                                                              Vector3 sourcePosition,
                                                              string attackToken, float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            PresentPlayerHitResult(ack, target, targetPosition, sourcePosition, attackToken);
        }

        private void PresentPlayerHitResult(JObject ack, PublicPlayer target,
                                            Vector3 targetPosition, Vector3 sourcePosition,
                                            string attackToken)
        {
            if (ack["target"] is JObject targetState)
                RemotePlayers?.ApplyPublicPlayer(targetState.ToObject<PublicPlayer>());

            if (ack["ok"]?.ToObject<bool>() != true)
            {
                AddLog(ack["error"]?.ToString() ?? "PvP-атака отклонена.");
                return;
            }

            bool hit = ack["hit"]?.ToObject<bool>() ?? false;
            if (ack["protected"]?.ToObject<bool>() == true) { LogProtected(ack); return; }
            if (!hit)
            {
                string missWeapon = ack["weapon"]?.ToString() ?? ActiveWeapon();
                if (!string.IsNullOrEmpty(RoaWeaponData.Get(missWeapon).AmmoType))
                {
                    Vector3 missPoint = RoaCombatFx.ResolveMissPoint(
                        sourcePosition, targetPosition, attackToken);
                    Fx?.PlayMiss(missPoint, sourcePosition, missWeapon);
                }
                Float("мимо", targetPosition, new Color(0.72f, 0.72f, 0.72f));
                AddLog("Промах по " + (target?.Name ?? "игроку") + ", шанс "
                    + Mathf.RoundToInt(ack["chance"]?.ToObject<float>() ?? 0f) + "%");
                return;
            }

            int damage = Mathf.Max(0, Mathf.RoundToInt(ack["damage"]?.ToObject<float>() ?? 0f));
            bool critical = ack["critical"]?.ToObject<bool>() ?? false;
            bool killed = ack["killed"]?.ToObject<bool>() ?? false;
            string weapon = ack["weapon"]?.ToString() ?? ActiveWeapon();
            if (string.IsNullOrEmpty(RoaWeaponData.Get(weapon).AmmoType))
                Audio?.PlayMeleeImpact(targetPosition, weapon, critical);
            Audio?.PlayHitConfirm(critical);
            if (killed) Audio?.PlayKillConfirm();
            Fx?.PlayConfirmedHit(targetPosition, sourcePosition, weapon, critical, killed);
            ConfirmHit(targetPosition, critical, killed);
            Float((critical ? "КРИТ " : "") + damage, targetPosition,
                critical ? new Color(1f, 0.85f, 0.25f) : new Color(1f, 0.35f, 0.3f));
            AddLog((target?.Name ?? "Игрок") + ": " + damage
                + (critical ? " (крит)" : "") + (killed ? " — убит" : ""));
        }

        private void HandleExplosionResult(JObject ack, Vector3 impactPosition)
        {
            if (ack == null) return;
            Socket.ApplyGameplayAck(ack);
            ApplyResolvedMode(ack);
            if (ack["ok"]?.ToObject<bool>() != true)
            {
                AddLog(ack["error"]?.ToString() ?? "Взрыв отклонён.");
                return;
            }

            JArray enemyHits = ack["enemyHits"] as JArray;
            if (ack["enemies"] is JArray enemies)
            {
                foreach (JToken token in enemies)
                {
                    if (!(token is JObject enemy)) continue;
                    JObject hit = FindResultRow(enemyHits, "enemyId", enemy["id"]?.ToString());
                    if (hit != null)
                        Enemies.ApplyPublicEnemyHit(enemy, impactPosition,
                            Mathf.Max(0, hit["damage"]?.ToObject<int>() ?? 0),
                            hit["critical"]?.ToObject<bool>() == true);
                    else Enemies.ApplyPublicEnemy(enemy);
                }
            }

            int affected = 0;
            int confirmedTargets = 0;
            bool anyCritical = false;
            bool killedRemotePlayer = false;
            if (enemyHits != null)
            {
                foreach (JToken token in enemyHits)
                {
                    JObject hit = token as JObject;
                    if (hit == null) continue;
                    affected++;
                    confirmedTargets++;
                    string id = hit["enemyId"]?.ToString();
                    Vector3 position = impactPosition;
                    if (!string.IsNullOrEmpty(id)
                        && Enemies.TryGetPosition(id, out Vector3 resolvedEnemyPosition))
                        position = resolvedEnemyPosition;
                    int damage = Mathf.Max(0, hit["damage"]?.ToObject<int>() ?? 0);
                    bool critical = hit["critical"]?.ToObject<bool>() == true;
                    bool killed = hit["killed"]?.ToObject<bool>() == true;
                    anyCritical |= critical;
                    ConfirmHit(position, critical, killed);
                    Float((critical ? "КРИТ " : "") + damage, position,
                        critical ? new Color(1f, 0.85f, 0.25f) : new Color(1f, 0.55f, 0.3f));
                }
            }

            if (ack["playerHits"] is JArray playerHits)
            {
                foreach (JToken token in playerHits)
                {
                    JObject hit = token as JObject;
                    if (hit == null) continue;
                    affected++;
                    string id = hit["playerId"]?.ToString();
                    bool selfHit = string.Equals(id, Socket?.Session?.Id, StringComparison.Ordinal);
                    if (selfHit) continue; // incoming-damage feedback already owns this branch.

                    Vector3 position = impactPosition;
                    if (!string.IsNullOrEmpty(id) && RemotePlayers != null
                        && RemotePlayers.TryGetPosition(id, out Vector3 resolvedPlayerPosition))
                        position = resolvedPlayerPosition;
                    int damage = Mathf.Max(0, hit["damage"]?.ToObject<int>() ?? 0);
                    bool critical = hit["critical"]?.ToObject<bool>() == true;
                    bool killed = hit["killed"]?.ToObject<bool>() == true;
                    confirmedTargets++;
                    anyCritical |= critical;
                    killedRemotePlayer |= killed;
                    ConfirmHit(position, critical, killed);
                    Float((critical ? "КРИТ " : "") + damage, position,
                        critical ? new Color(1f, 0.85f, 0.25f) : new Color(1f, 0.45f, 0.34f));
                }
            }

            if (Fx != null)
                Fx.PlayExplosion(impactPosition, ack["radius"]?.ToObject<float>() ?? 3.6f);
            if (confirmedTargets > 0) Audio?.PlayHitConfirm(anyCritical);
            if (killedRemotePlayer) Audio?.PlayKillConfirm();
            Float("ВЗРЫВ", impactPosition, new Color(1f, 0.65f, 0.22f));
            AddLog(affected > 0 ? "Взрыв задел целей: " + affected : "Взрыв никого не задел.");
        }

        private static JObject FindResultRow(JArray rows, string idKey, string id)
        {
            if (rows == null || string.IsNullOrEmpty(id)) return null;
            foreach (JToken token in rows)
                if (token is JObject row
                    && string.Equals(row[idKey]?.ToString(), id, StringComparison.Ordinal)) return row;
            return null;
        }

        private void EnsureFireMode()
        {
            string weapon = ActiveWeapon();
            if (weapon == _modeWeapon && AvailableModes().Contains(_fireMode)) return;
            _modeWeapon = weapon;
            _fireMode = HasAmmoWeapon() ? "single" : "melee";
        }

        private void CycleFireMode()
        {
            NotifyCombatPresentation(2.5f);
            List<string> modes = AvailableModes();
            if (modes.Count <= 1)
            {
                AddLog(ActiveWeapon() + ": режим не меняется.");
                return;
            }

            int index = modes.IndexOf(_fireMode);
            _fireMode = modes[(Mathf.Max(0, index) + 1) % modes.Count];
            AddLog("X: режим «" + ModeLabel(_fireMode) + "».");
        }

        private List<string> AvailableModes()
        {
            var modes = new List<string>();
            if (!HasAmmoWeapon())
            {
                modes.Add("melee");
                return modes;
            }

            modes.Add("single");
            modes.Add("aimed");
            string weapon = ActiveWeapon();
            if (weapon == "smg" || weapon == "assaultRifle" || weapon == "machineGun" || weapon == "flamethrower")
                modes.Add("auto");
            if (HasDualPistolPair()) modes.Add("dual");
            return modes;
        }

        private bool HasAmmoWeapon()
        {
            return !string.IsNullOrEmpty(Socket?.Session?.Combat?["ammoType"]?.ToString());
        }

        private bool HasDualPistolPair()
        {
            JObject equipment = EquipmentSnapshot();
            string right = BaseItemId(equipment?["weapon"]?.ToString());
            string left = BaseItemId(equipment?["offhand"]?.ToString());
            return IsDualPistol(right) && IsDualPistol(left);
        }

        private int LoadedRoundsForHand(string handSlot)
        {
            if (Socket?.Session == null) return -1;
            string slot = handSlot == "offhand" ? "offhand" : "weapon";
            string expectedRuntime = Socket.Session.Self?["equipmentRuntime"]?[slot]?.ToString() ?? string.Empty;
            JArray combats = Socket.Session.Combats;
            if (combats != null)
            {
                foreach (JToken token in combats)
                {
                    JObject row = token as JObject;
                    if (row?["handSlot"]?.ToString() != slot) continue;
                    if (!string.IsNullOrEmpty(expectedRuntime)
                        && row?["weaponRuntimeId"]?.ToString() != expectedRuntime) continue;
                    return Mathf.Max(0, row["loaded"]?.ToObject<int>() ?? 0);
                }
            }

            JObject active = Socket.Session.Combat;
            if (active?["handSlot"]?.ToString() == slot
                && (string.IsNullOrEmpty(expectedRuntime)
                    || active?["weaponRuntimeId"]?.ToString() == expectedRuntime))
                return Mathf.Max(0, active["loaded"]?.ToObject<int>() ?? 0);
            return -1;
        }

        /// <summary>
        /// Парное одноручное оружие: пистолет, револьвер, обрез, лазерный пистолет —
        /// флаг dualWield в SERVER_WEAPONS (server.js) и в RoaWeaponData. Раньше здесь
        /// стояли два id, и пара револьверов или обрезов бралась в руки и вставала в
        /// парную стойку, но залпа не получала.
        /// </summary>
        private static bool IsDualPistol(string id)
        {
            return !string.IsNullOrEmpty(id) && RoaWeaponData.Get(id).Id == id && RoaWeaponData.Get(id).DualWield;
        }

        private static string ModeLabel(string mode)
        {
            if (mode == "aimed") return "прицельный";
            if (mode == "auto") return "автоматический";
            if (mode == "dual") return "парный залп";
            if (mode == "melee") return "ближний бой";
            return "одиночный";
        }

        private void ApplyResolvedMode(JObject ack)
        {
            string mode = ack?["mode"]?.ToString();
            if (!string.IsNullOrEmpty(mode)) _fireMode = mode;
            if (ack?["fallback"]?.ToObject<bool>() == true)
                AddLog("Сервер переключил атаку на «" + ModeLabel(_fireMode) + "».");
        }

        private string ActiveWeapon()
        {
            return Socket?.Session?.Combat?["weapon"]?.ToString() ?? "fists";
        }

        private string ActiveWeaponRuntimeId()
        {
            return Socket?.Session?.Combat?["weaponRuntimeId"]?.ToString() ?? ActiveWeapon();
        }

        private string ActiveHandSlot()
        {
            return Socket?.Session?.Combat?["handSlot"]?.ToString() == "offhand" ? "offhand" : "weapon";
        }

        private JObject EquipmentSnapshot()
        {
            return Socket?.Session?.Self?["equipment"] as JObject;
        }

        private static string BaseItemId(string runtimeId)
        {
            if (string.IsNullOrEmpty(runtimeId) || !runtimeId.StartsWith("ui_")) return runtimeId ?? string.Empty;
            string[] parts = runtimeId.Split('_');
            return parts.Length == 4 ? parts[1] : runtimeId;
        }

        private void Reload()
        {
            NotifyCombatPresentation(3.5f);
            if (Socket == null || Socket.Session == null) return;
            if (_reloadRequestInFlight)
            {
                AddLog("Перезарядка уже подтверждается сервером.");
                return;
            }

            JObject combat = Socket.Session.Combat;
            string weapon = combat?["weapon"]?.ToString();
            if (string.IsNullOrEmpty(weapon))
            {
                AddLog("Нет активного оружия для перезарядки.");
                return;
            }

            string ammoType = combat?["ammoType"]?.ToString() ?? string.Empty;
            int magSize = combat?["magSize"]?.ToObject<int>() ?? 0;
            int loaded = combat?["loaded"]?.ToObject<int>() ?? 0;
            int reserve = combat?["reserveAmmo"]?.ToObject<int>() ?? 0;
            if (string.IsNullOrEmpty(ammoType) || magSize <= 0)
            {
                AddLog("Это оружие не требует перезарядки.");
                return;
            }
            if (_fireMode != "dual" && loaded >= magSize)
            {
                AddLog("Магазин уже полон.");
                return;
            }
            if (reserve <= 0)
            {
                Audio?.PlayDryFire();
                AddLog("Нет патронов в запасе.");
                return;
            }

            var payload = new Dictionary<string, object> { ["weapon"] = weapon };
            JObject equipment = Socket.Session.Self?["equipment"] as JObject;
            if (equipment != null) payload["equipment"] = equipment;

            _reloadRequestInFlight = true;
            AddLog("Перезарядка…");
            Socket.EmitWithAck("reloadWeapon", payload, ack =>
            {
                _reloadRequestInFlight = false;
                if (ack == null)
                {
                    AddLog("Сервер не ответил на перезарядку.");
                    return;
                }

                Socket.ApplyGameplayAck(ack);
                if (ack["ok"]?.ToObject<bool>() != true)
                {
                    Audio?.PlayDryFire();
                    AddLog(ack["error"]?.ToString() ?? "Перезарядка отклонена.");
                    return;
                }

                int take = ack["take"]?.ToObject<int>() ?? 0;
                float apCost = ack["apCost"]?.ToObject<float>() ?? 0f;
                _reloadVisualEndsAt = Time.unscaledTime + ReloadVisualSeconds;
                Player.View?.StartReload(ReloadVisualSeconds);
                Audio?.PlayReload(ActiveWeapon());
                AddLog("Перезарядка: +" + take + " патр., -" + apCost.ToString("0.#") + " ОД");
            });
        }

        /// <summary>
        /// Причина, по которой принятый выстрел не нанёс урона. Сервер знает
        /// правило и теперь его называет; без имени правила отказ неотличим
        /// от промаха, а ОД и патрон уже потрачены.
        /// </summary>
        public static string ProtectedReason(JObject ack)
        {
            string reason = ack?["protectedReason"]?.ToString();
            return string.IsNullOrWhiteSpace(reason) ? "Цель под защитой: урона нет." : reason;
        }

        private void LogProtected(JObject ack)
        {
            AddLog(ProtectedReason(ack));
        }

        private void AddLog(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            if (_log.Count > 0 && line == _lastLogRaw)
            {
                _lastLogCount++;
                _log[_log.Count - 1] = line + " \u00d7" + _lastLogCount;
                return;
            }
            _lastLogRaw = line;
            _lastLogCount = 1;
            _log.Add(line);
            RoaChatCanvas.WriteSystem(line);
            while (_log.Count > LogLimit) _log.RemoveAt(0);
        }

        private void Float(string text, Vector3 world, Color color)
        {
            if (CanvasDriven)
            {
                RoaCombatFeedbackCanvas feedback = EnsureFeedbackCanvas();
                if (feedback != null)
                {
                    feedback.ShowFloating(text, world + Vector3.up * 1.6f, color);
                    return;
                }
            }

            _floating.Add(new FloatingText
            {
                Text = text,
                World = world + Vector3.up * 1.6f,
                Until = Time.time + 1.1f,
                Color = color
            });
        }

        private void ConfirmHit(Vector3 world, bool critical, bool killed)
        {
            if (CanvasDriven)
            {
                RoaCombatFeedbackCanvas feedback = EnsureFeedbackCanvas();
                if (feedback != null)
                {
                    feedback.ShowHit(world + Vector3.up * 1.08f, critical, killed);
                    return;
                }
            }

            while (_hitConfirmations.Count >= HitConfirmationLimit)
                _hitConfirmations.RemoveAt(0);
            _hitConfirmations.Add(new HitConfirmation
            {
                World = world + Vector3.up * 1.08f,
                Started = Time.unscaledTime,
                Critical = critical,
                Killed = killed
            });
        }

        private RoaCombatFeedbackCanvas EnsureFeedbackCanvas()
        {
            if (FeedbackCanvas == null) FeedbackCanvas = GetComponent<RoaCombatFeedbackCanvas>();
            if (FeedbackCanvas == null) FeedbackCanvas = gameObject.AddComponent<RoaCombatFeedbackCanvas>();
            Camera camera = RoaGameBootstrap.Active?.CameraRig?.GetComponent<Camera>() ?? Camera.main;
            FeedbackCanvas.Configure(camera);
            return FeedbackCanvas;
        }

        /// <summary>Подсказку цели рисует канва (RoaActorNameplates); IMGUI-вариант молчит.</summary>
        public bool TargetHintCanvasDriven { get; set; }

        /// <summary>
        /// Compact compatibility API retained for the existing HUD. The richer
        /// display overload below also exposes blocked/range state and colour.
        /// </summary>
        public bool TryGetTargetHint(out string name, out int chance)
        {
            if (!TryBuildTargetFrame(out name, out chance, out _))
            {
                name = string.Empty;
                chance = 0;
                return false;
            }
            return true;
        }

        public bool TryGetTargetDisplay(out string name, out string label, out Color color)
        {
            name = string.Empty;
            label = string.Empty;
            color = Color.white;
            if (!TryBuildTargetFrame(out name, out _, out RoaTargetingFeedback.Frame frame)) return false;
            label = frame.Label;
            if (frame.State == RoaTargetingFeedback.Status.Ready && _hoverTarget != null
                && Player != null && Socket?.Session?.Self != null)
            {
                RoaCombatPreview.Result preview = RoaCombatPreview.Calculate(
                    Socket.Session.Self, Socket.Session.Combat, _hoverTarget,
                    Player, _hoverPosition, _fireMode);
                label += " · " + preview.ApCost + " ОД · " + preview.ModeLabel;
                if (preview.StrengthMissing > 0)
                    label += " · Мощь " + preview.RequiredStrength
                        + " (не хватает " + preview.StrengthMissing + ")";
                bool awareness = Socket.Session.Self["talentRanks"]?["awareness"]?.ToObject<int>() > 0;
                if (awareness)
                    label += "\nПорог " + preview.Threshold + " · броня "
                        + preview.ProtectionPercent + "% · сопротивление "
                        + preview.ResistancePercent + "%";
            }
            // Keep the requested bright-red percentage; only explicit invalid
            // states use the matching blocked/range colour.
            color = frame.State == RoaTargetingFeedback.Status.Ready
                ? new Color(1f, 0.176f, 0.122f, 1f) : frame.Color;
            return true;
        }

        private bool TryBuildTargetFrame(out string name, out int chance,
                                         out RoaTargetingFeedback.Frame frame)
        {
            name = string.Empty;
            chance = 0;
            frame = default(RoaTargetingFeedback.Frame);
            if (_hoverTarget == null || Player == null || Socket?.Session?.Self == null) return false;
            if (_hoverTarget["dead"]?.ToObject<bool>() == true) return false;

            RoaCombatPreview.Result preview = RoaCombatPreview.Calculate(
                Socket.Session.Self, Socket.Session.Combat, _hoverTarget, Player, _hoverPosition, _fireMode);
            float targetScale = _hoverTarget["isRemotePlayer"]?.ToObject<bool>() == true
                ? 1f : _hoverTarget["scale"]?.ToObject<float>() ?? 1f;
            bool lineBlocked = preview.InRange
                && ((Player.View != null && Player.View.FireObstructed)
                    || AttackLineBlocked(_hoverPosition, targetScale));
            bool remote = _hoverTarget["isRemotePlayer"]?.ToObject<bool>() == true;
            name = _hoverTarget["name"]?.ToString() ?? (remote ? "Игрок" : "Цель");
            chance = lineBlocked ? 0 : preview.Chance;
            frame = RoaTargetingFeedback.Evaluate(Time.unscaledTime, chance,
                preview.InRange, lineBlocked, targetScale);
            return true;
        }

        private void UpdateTargetingFeedback(bool enabled)
        {
            if (!enabled || RoaGameBootstrap.BlocksWorldHud
                || !TryBuildTargetFrame(out _, out _, out RoaTargetingFeedback.Frame frame))
            {
                if (_targetingFeedback != null) _targetingFeedback.Hide();
                return;
            }

            if (_targetingFeedback == null)
            {
                _targetingFeedback = GetComponent<RoaTargetingFeedback>();
                if (_targetingFeedback == null) _targetingFeedback = gameObject.AddComponent<RoaTargetingFeedback>();
            }
            _targetingFeedback.Present(frame, Player.transform.position, _hoverPosition, true);
        }
        private bool AttackLineBlocked(Vector3 target, float targetScale)
        {
            Vector3 start = Player.transform.position + Vector3.up * (Player.Crouching ? 0.62f : 1.16f);
            Vector3 end = target + Vector3.up * (Player.Crouching ? 0.62f : 1.05f);
            Vector3 direction = end - start;
            float distance = direction.magnitude;
            if (distance <= 0.2f) return false;
            direction /= distance;
            float targetPadding = Mathf.Max(0.65f, Mathf.Clamp(targetScale, 0.5f, 2f) * 0.55f);
            if (Fog != null && Fog.TerrainBlocksBallisticLine(Player.transform.position,
                target, Player.Crouching, targetPadding)) return true;
            float checkDistance = Mathf.Max(0.05f, distance - targetPadding);
            RaycastHit[] hits = Physics.RaycastAll(start, direction, checkDistance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null) continue;
                Transform colliderTransform = hit.collider.transform;
                if (colliderTransform == Player.transform || colliderTransform.IsChildOf(Player.transform)) continue;
                return true;
            }
            return false;
        }

        private static string DamageTypeLabel(string type)
        {
            if (type == "explosive") return "взрывной";
            if (type == "energy") return "энергетический";
            if (type == "fire") return "огненный";
            if (type == "electric") return "электрический";
            if (type == "radiation") return "радиационный";
            if (type == "toxic") return "токсичный";
            if (type == "anomalous") return "аномальный";
            return "баллистический";
        }

    }
}
