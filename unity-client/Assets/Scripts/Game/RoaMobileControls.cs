using System;
using System.Collections.Generic;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.EventSystems;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Landscape touch controls: floating direction stick, auto-target, fire,
    /// interaction, crouch, reload and panel shortcuts. The stick supplies a
    /// direction, not analogue speed, matching 08a_mobile_controls_panels.js.
    /// </summary>
    public sealed class RoaMobileControls : MonoBehaviour
    {
        [Tooltip("Show touch controls in the editor for landscape verification.")]
        public bool ForceVisible;

        public float TargetRange = 28f;
        public bool InputSuppressed;
        public Action MenuRequested;
        public Action PingRequested;
        public bool PingAvailable;

        private RoaCombat _combat;
        private RoaInteraction _interaction;
        private RoaInventory _inventory;
        private RoaPipboy _pipboy;
        private RoaPipboyCanvas _terminal;
        private RoaKromkaShiftAndDetector _artifacts;
        private RoaEnemies _enemies;
        private RoaGroundItems _groundItems;
        private RoaPlayerController _player;

        private readonly List<RoaEnemies.MobileTarget> _targets = new List<RoaEnemies.MobileTarget>();
        private readonly List<RaycastResult> _touchUiHits = new List<RaycastResult>();
        private EventSystem _touchEventSystem;
        private PointerEventData _touchPointer;
        private string _selectedId = string.Empty;
        // Фильтр игроков для автоцели кешируется: список обновляется восемь раз в секунду.
        private Func<PublicPlayer, bool> _remoteTargetFilter;

        // Короткий тап по миру задаёт точку взрыва ракетницы. Он короче удержания,
        // которым ставится метка активности (0,40 с), и почти без сдвига.
        public const float WorldTapMaxSeconds = 0.35f;
        public const float WorldTapMoveTolerance = 18f;
        private int _worldTapFinger = -1;
        private Vector2 _worldTapStart;
        private float _worldTapStartedAt;
        private int _joystickFinger = -1;
        private Vector2 _joystickBase;
        private Vector2 _joystickPoint;
        private float _joystickRadius = 54f;
        private bool _crouching;
        private bool _fireHeld;
        private bool _lastEnabled;
        private float _targetRefreshAt;


        public bool ControlsEnabled { get { return Application.isMobilePlatform || ForceVisible; } }
        public bool CanvasDriven { get; set; }
        public bool JoystickActive { get { return _joystickFinger >= 0; } }
        public string SelectedTargetId { get { return _selectedId; } }
        public bool PlayerReady
        {
            get { return _player != null && _player.gameObject.activeInHierarchy; }
        }
        public bool PanelOpen { get { return IsPanelOpen(); } }
        public bool PipboyOpen { get { return TerminalOpen || (_pipboy != null && _pipboy.IsOpen); } }
        public bool InventoryOpen
        {
            get
            {
                if (TerminalOnPage(RoaPipboyCanvas.Page.Items)) return true;
                return _inventory != null && _inventory.IsOpen;
            }
        }
        public bool TargetSelected { get { return !string.IsNullOrEmpty(_selectedId); } }
        public bool Crouching { get { return _crouching; } }
        public string CurrentFireMode
        {
            get { return _combat != null ? _combat.FireMode : "Режим"; }
        }
        public bool FireHeldForCanvas { get { return _fireHeld; } }
        public string FireLabel { get { return _combat != null && _combat.HasHeldMedkit ? "ЛЕЧИТЬ" : "ОГОНЬ"; } }

        public void Configure(RoaCombat combat, RoaInteraction interaction, RoaInventory inventory,
                              RoaPipboy pipboy, RoaEnemies enemies,
                              RoaGroundItems groundItems = null)
        {
            _combat = combat;
            _interaction = interaction;
            _inventory = inventory;
            _pipboy = pipboy;
            _enemies = enemies;
            _groundItems = groundItems;
            _remoteTargetFilter = combat != null ? (Func<PublicPlayer, bool>)combat.CanOfferRemoteTarget : null;
            ApplyMode();
        }

        /// <summary>
        /// Терминал ПУТНИК, который реально рисуется в игре. Кнопки сумки, ПУТНИКа и
        /// игрока обязаны открывать именно его: старые IMGUI-панели в бою отключены
        /// флагом CanvasDriven, поэтому их открытие гасило HUD, движение и сам слой
        /// сенсорных кнопок, не показав ни одного окна.
        /// </summary>
        public void SetTerminal(RoaPipboyCanvas terminal)
        {
            _terminal = terminal;
        }

        public void SetPlayer(RoaPlayerController player)
        {
            if (_player != null && _player != player)
            {
                _player.SetVirtualMove(Vector2.zero);
                _player.SetVirtualCrouch(false);
                _player.SetPointerAimEnabled(true);
            }
            _player = player;
            ResetJoystick();
            _crouching = false;
            _fireHeld = false;
            if (_player != null) _player.SetVirtualCrouch(false);
            _selectedId = string.Empty;
            _combat?.ClearMobileAimTarget();
            ApplyMode();
        }

        public void Clear()
        {
            ResetJoystick();
            _crouching = false;
            _fireHeld = false;
            if (_player != null) _player.SetVirtualCrouch(false);
            _selectedId = string.Empty;
            _targets.Clear();
            _worldTapFinger = -1;
            PingAvailable = false;
            _combat?.ClearMobileAimTarget();
        }

        private void OnDisable()
        {
            if (_player != null)
            {
                _player.SetVirtualMove(Vector2.zero);
                _player.SetVirtualCrouch(false);
                _player.SetPointerAimEnabled(true);
            }
            if (_combat != null) _combat.MobileInputMode = false;
            Clear();
        }

        private void Update()
        {
            if (_lastEnabled != ControlsEnabled) ApplyMode();
            if (!ControlsEnabled || InputSuppressed || _player == null || !_player.gameObject.activeInHierarchy)
            {
                if (_joystickFinger >= 0) ResetJoystick();
                SetFireHeld(false);
                _worldTapFinger = -1;
                _combat?.ClearMobileAimTarget();
                return;
            }

            if (Time.unscaledTime >= _targetRefreshAt)
            {
                _targetRefreshAt = Time.unscaledTime + 0.12f;
                RefreshTargets();
            }

            bool panelOpen = IsPanelOpen();
            if (panelOpen)
            {
                if (_joystickFinger >= 0) ResetJoystick();
                SetFireHeld(false);
                _worldTapFinger = -1;
            }
            else
            {
                ReadJoystickTouches();
                ReadWorldTap();
                if (_fireHeld || (!CanvasDriven && TouchHeld(FireRect(Screen.width, Screen.height))))
                    Fire();
            }

            UpdateTargetRing(panelOpen);
        }

        private void ApplyMode()
        {
            _lastEnabled = ControlsEnabled;
            if (_combat != null) _combat.MobileInputMode = ControlsEnabled;
            if (_player != null) _player.SetPointerAimEnabled(!ControlsEnabled);
            if (!ControlsEnabled) ResetJoystick();
        }

        private bool TerminalOpen
        {
            get { return _terminal != null && _terminal.IsOpen; }
        }

        private bool TerminalOnPage(RoaPipboyCanvas.Page page)
        {
            return TerminalOpen && _terminal.ActivePage == page;
        }

        /// <summary>Открыт диалог, торговля или другое окно взаимодействия с миром.</summary>
        private bool DialogueOpen()
        {
            return _interaction != null && _interaction.IsPanelOpen;
        }

        private bool IsPanelOpen()
        {
            return DialogueOpen() || TerminalOpen
                || (_inventory != null && _inventory.IsOpen)
                || (_pipboy != null && _pipboy.IsOpen);
        }

        /// <summary>
        /// Открывает или закрывает страницу ПУТНИКа. Старые панели используются только
        /// как запасной путь редакторских проб: если они переведены на канву и рисовать
        /// ничего не будут, лучше не делать ничего, чем запереть игрока в пустом экране.
        /// </summary>
        private void ToggleTerminalPage(RoaPipboyCanvas.Page page, Action legacyFallback,
                                        bool legacyDraws)
        {
            if (_terminal != null)
            {
                if (_inventory != null && _inventory.IsOpen) _inventory.Toggle();
                if (_pipboy != null && _pipboy.IsOpen) _pipboy.Toggle();
                _terminal.TogglePage(page);
                return;
            }

            if (legacyDraws) legacyFallback?.Invoke();
        }

        private void ReadJoystickTouches()
        {
            bool found = false;
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                Vector2 gui = new Vector2(touch.position.x, Screen.height - touch.position.y);
                if (touch.fingerId == _joystickFinger)
                {
                    found = touch.phase != TouchPhase.Ended && touch.phase != TouchPhase.Canceled;
                    if (found)
                    {
                        _joystickPoint = gui;
                        _player.SetVirtualMove(NormalizeJoystick(_joystickPoint - _joystickBase,
                                                                   _joystickRadius));
                    }
                    continue;
                }

                if (_joystickFinger < 0 && touch.phase == TouchPhase.Began
                    && !TouchHitsUi(touch.position)
                    && IsJoystickStart(gui, Screen.width, Screen.height, Screen.safeArea))
                {
                    _joystickFinger = touch.fingerId;
                    float ratio = RoaUiViewport.PixelsPerCssPixel();
                    _joystickRadius = Mathf.Clamp(Mathf.Min(Screen.width, Screen.height) * 0.09f, 42f * ratio, 68f * ratio);
                    Rect safe = Screen.safeArea;
                    float art = RoaTouchSkin.Factor(safe.height / ratio) * ratio;
                    Vector2 rest = new Vector2(safe.xMin + 136f * art, Screen.height - safe.yMin - 147f * art);
                    _joystickBase = Vector2.Distance(rest, gui) <= 111f * art ? rest : gui;
                    _joystickPoint = gui;
                    found = true;
                    _player.SetVirtualMove(NormalizeJoystick(_joystickPoint - _joystickBase,
                                                               _joystickRadius));
                }
            }

            if (_joystickFinger >= 0 && !found) ResetJoystick();
        }

        private bool TouchHitsUi(Vector2 screenPosition)
        {
            var events = EventSystem.current;
            if (events == null) return false;
            if (_touchEventSystem != events || _touchPointer == null)
            {
                _touchEventSystem = events;
                _touchPointer = new PointerEventData(events);
            }
            // Query this new touch now. The input module may not yet have
            // processed its finger ID when this component's Update runs.
            _touchPointer.Reset();
            _touchPointer.position = screenPosition;
            _touchUiHits.Clear();
            events.RaycastAll(_touchPointer, _touchUiHits);
            foreach (RaycastResult hit in _touchUiHits)
                if (hit.module is UnityEngine.UI.GraphicRaycaster) return true;
            return false;
        }

        /// <summary>
        /// Короткий тап по миру с ракетницей стреляет в точку под пальцем. Тап над
        /// кнопками, в зоне стика, во время броска болта или длиннее удержания
        /// метки активности игнорируется.
        /// </summary>
        private void ReadWorldTap()
        {
            RoaBoltThrower bolt = RoaGameBootstrap.Active != null ? RoaGameBootstrap.Active.BoltThrower : null;
            bool boltBusy = bolt != null && (bolt.IsAiming || bolt.Pending);
            if (_combat == null || boltBusy || !_combat.UsesGroundTargeting)
            {
                _worldTapFinger = -1;
                return;
            }
            bool found = false;
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                if (touch.fingerId == _joystickFinger) continue;
                Vector2 gui = new Vector2(touch.position.x, Screen.height - touch.position.y);
                if (_worldTapFinger < 0)
                {
                    // Над интерфейсом проверяется только в начале касания: на отпускании
                    // данные указателя уже удалены.
                    if (touch.phase != TouchPhase.Began) continue;
                    if (TouchHitsUi(touch.position)) continue;
                    // Тап, закрывающий меню меток, — не выстрел. Флаг читается в
                    // начале касания: к отпусканию меню уже может закрыться.
                    RoaWorldActivityCanvas activity = RoaGameBootstrap.Active != null ? RoaGameBootstrap.Active.WorldActivityCanvas : null;
                    if (activity != null && activity.PingMenuOpen) continue;
                    if (IsJoystickStart(gui, Screen.width, Screen.height, Screen.safeArea)) continue;
                    _worldTapFinger = touch.fingerId;
                    _worldTapStart = touch.position;
                    _worldTapStartedAt = Time.unscaledTime;
                    found = true;
                    continue;
                }
                if (touch.fingerId != _worldTapFinger) continue;
                found = true;
                bool tooLong = Time.unscaledTime - _worldTapStartedAt > WorldTapMaxSeconds;
                bool moved = (touch.position - _worldTapStart).magnitude > WorldTapMoveTolerance * RoaUiViewport.PixelsPerCssPixel();
                if (touch.phase == TouchPhase.Canceled || tooLong || moved)
                {
                    _worldTapFinger = -1;
                    continue;
                }
                if (touch.phase != TouchPhase.Ended) continue;
                _worldTapFinger = -1;
                if (_combat.TryGroundPointAtScreen(touch.position, out Vector3 point)) _combat.TriggerAttackAt(point);
            }
            if (!found) _worldTapFinger = -1;
        }

        private void ResetJoystick()
        {
            _joystickFinger = -1;
            _joystickPoint = _joystickBase;
            if (_player != null) _player.SetVirtualMove(Vector2.zero);
        }

        private bool TouchHeld(Rect guiRect)
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled) continue;
                Vector2 gui = new Vector2(touch.position.x, Screen.height - touch.position.y);
                if (guiRect.Contains(gui)) return true;
            }
            return false;
        }

        private void Fire()
        {
            if (_combat == null || _player == null) return;
            Vector3 target;
            if (!TrySelectedTarget(out target))
                target = _player.transform.position + _player.transform.forward * 18f;
            _combat.TriggerAttackAt(target);
        }

        private void CycleTarget()
        {
            RefreshTargets();
            if (_targets.Count == 0)
            {
                _selectedId = string.Empty;
                return;
            }
            int current = -1;
            for (int i = 0; i < _targets.Count; i++)
                if (_targets[i].Id == _selectedId) { current = i; break; }
            RoaEnemies.MobileTarget next = _targets[(current + 1) % _targets.Count];
            _selectedId = next.Id;
            _player?.AimAtWorld(next.Position);
        }

        private void RefreshTargets()
        {
            if (_enemies == null || _player == null)
            {
                _targets.Clear();
                _selectedId = string.Empty;
                return;
            }
            bool medical = _combat != null && _combat.HasHeldMedkit;
            _enemies.CollectMobileTargets(_player.transform.position, TargetRange, _targets, medical);
            // Игроки в PvP-зоне — тоже цели; аптечка из руки лечит только NPC,
            // игроков лечат из ПУТНИКА с их согласия.
            if (!medical && _combat != null && _combat.RemotePlayers != null)
            {
                _combat.RemotePlayers.CollectMobileTargets(_player.transform.position, TargetRange, _targets, _remoteTargetFilter);
                _targets.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            }
            if (string.IsNullOrEmpty(_selectedId)) return;
            for (int i = 0; i < _targets.Count; i++) if (_targets[i].Id == _selectedId) return;
            _selectedId = string.Empty;
        }

        private bool TrySelectedTarget(out Vector3 position)
        {
            position = Vector3.zero;
            if (string.IsNullOrEmpty(_selectedId) || _enemies == null) return false;
            for (int i = 0; i < _targets.Count; i++)
            {
                if (_targets[i].Id != _selectedId) continue;
                position = _targets[i].Position;
                // Игрок бежит до 7 м/с, а список обновляется раз в 0,12 с: стрелять
                // надо в живую позицию, иначе луч проходит мимо.
                string prefix = RoaRemotePlayers.MobileTargetPrefix;
                if (_selectedId.StartsWith(prefix, StringComparison.Ordinal) && _combat != null && _combat.RemotePlayers != null
                    && _combat.RemotePlayers.TryGetPosition(_selectedId.Substring(prefix.Length), out Vector3 live))
                    position = live;
                return true;
            }
            _selectedId = string.Empty;
            return false;
        }

        private void UpdateTargetRing(bool panelOpen)
        {
            Vector3 position;
            if (panelOpen || !TrySelectedTarget(out position))
            {
                _combat?.ClearMobileAimTarget();
                return;
            }

            // Rendering and target resolution now belong to RoaCombat. Both
            // desktop and mobile therefore preview the exact same shot line.
            _combat?.SetMobileAimTarget(_selectedId, position);
        }
        public bool TryGetJoystickVisual(out Vector2 guiBase, out Vector2 guiPoint,
                                         out float radius)
        {
            guiBase = _joystickBase;
            guiPoint = _joystickPoint;
            radius = _joystickRadius;
            return _joystickFinger >= 0;
        }

        public void SetFireHeld(bool held)
        {
            if (_fireHeld == held) return;
            _fireHeld = held;
            if (held && ControlsEnabled && !InputSuppressed && !IsPanelOpen()) Fire();
        }

        public void TriggerMenu()
        {
            MenuRequested?.Invoke();
        }

        public void TriggerInventory()
        {
            if (InputSuppressed || DialogueOpen()) return;
            ToggleTerminalPage(RoaPipboyCanvas.Page.Items, () =>
            {
                if (_pipboy != null && _pipboy.IsOpen) _pipboy.Toggle();
                _inventory?.Toggle();
            }, _inventory != null && !_inventory.CanvasDriven);
        }

        public void TriggerPipboy()
        {
            if (InputSuppressed || DialogueOpen()) return;
            ToggleTerminalPage(RoaPipboyCanvas.Page.Status, () =>
            {
                if (_inventory != null && _inventory.IsOpen) _inventory.Toggle();
                _pipboy?.Toggle();
            }, _pipboy != null && !_pipboy.CanvasDriven);
        }

        public void TriggerMap()
        {
            if (InputSuppressed || IsPanelOpen()) return;
            // Карта мира: зоны, их цвета и где вы стоите.
            RoaGameBootstrap.Active?.WorldOverview?.Toggle();
        }

        public void TriggerTargetCycle()
        {
            if (!InputSuppressed && !IsPanelOpen()) CycleTarget();
        }

        public void TriggerCrouch()
        {
            if (InputSuppressed || IsPanelOpen() || _player == null) return;
            _crouching = !_crouching;
            _player.SetVirtualCrouch(_crouching);
        }

        public void TriggerReload()
        {
            if (!InputSuppressed && !IsPanelOpen()) _combat?.TriggerReload();
        }

        public void TriggerFireMode()
        {
            if (!InputSuppressed && !IsPanelOpen()) _combat?.TriggerCycleFireMode();
        }

        public void TriggerPlayerPanel()
        {
            if (InputSuppressed || DialogueOpen()) return;
            ToggleTerminalPage(RoaPipboyCanvas.Page.Friends, () => _pipboy?.OpenSocial(),
                               _pipboy != null && !_pipboy.CanvasDriven);
        }

        public void TriggerPlayerOrPing()
        {
            if (InputSuppressed || IsPanelOpen()) return;
            if (PingAvailable && PingRequested != null) PingRequested.Invoke();
            else TriggerPlayerPanel();
        }

        /// <summary>Uses desktop E priority: an interaction target first, then nearby ground loot.</summary>
        public void TriggerInteract()
        {
            if (InputSuppressed || IsPanelOpen()) return;
            _interaction?.TriggerInteract();
            if (_interaction != null && _interaction.BlocksGroundPickup) return;
            // Проявленный артефакт подбирается той же кнопкой: на телефоне клавиши G,
            // на которой висел единственный путь подбора, просто нет.
            if (_artifacts != null && _artifacts.TryPickupRevealedArtifact()) return;
            _groundItems?.RequestPickupNearest();
        }

        /// <summary>Детектор и подбор артефактов; связывается в RoaGameBootstrap.</summary>
        public void SetArtifacts(RoaKromkaShiftAndDetector artifacts)
        {
            _artifacts = artifacts;
        }

        public static Vector2 NormalizeJoystick(Vector2 delta, float radius)
        {
            radius = Mathf.Max(1f, radius);
            float length = delta.magnitude;
            float deadzone = Mathf.Max(8f * RoaUiViewport.PixelsPerCssPixel(), radius * 0.14f);
            if (length < deadzone) return Vector2.zero;
            Vector2 direction = delta / Mathf.Max(0.001f, length);
            return new Vector2(direction.x, -direction.y);
        }

        public static bool IsJoystickStart(Vector2 guiPoint, int width, int height)
        {
            return IsJoystickStart(guiPoint, width, height, new Rect(0f, 0f, width, height));
        }

        public static bool IsJoystickStart(Vector2 guiPoint, int width, int height, Rect safeArea)
        {
            Vector2 screenPoint = new Vector2(guiPoint.x, height - guiPoint.y);
            RoaMobileControlsCanvas.Layout layout =
                RoaMobileControlsCanvas.CalculateLayout(width, height, safeArea);
            if (!layout.SafeArea.Contains(screenPoint)) return false;
            RoaMobileControlsCanvas canvas = RoaMobileControlsCanvas.Active;
            if (canvas != null && canvas.Visible)
            {
                if (canvas.ContainsVisibleControl(screenPoint)) return false;
            }
            else if (layout.Menu.Contains(screenPoint) || layout.Extra.Contains(screenPoint)
                || layout.Fire.Contains(screenPoint) || layout.Reload.Contains(screenPoint) || layout.Interact.Contains(screenPoint)) return false;
            float ratio = RoaUiViewport.PixelsPerCssPixel();
            return guiPoint.x >= Mathf.Max(8f * ratio, safeArea.xMin)
                && guiPoint.x <= Mathf.Min(width * 0.46f, 380f * ratio)
                && guiPoint.y >= Mathf.Max(80f * ratio, height * 0.18f)
                && guiPoint.y <= height - 18f * ratio;
        }

        public static Rect FireRect(int width, int height)
        {
            Rect screen = RoaMobileControlsCanvas.CalculateLayout(width, height,
                new Rect(0f, 0f, width, height)).Fire;
            return new Rect(screen.x, height - screen.yMax, screen.width, screen.height);
        }

    }
}
