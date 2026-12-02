using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Six persistent quick-access slots in the character save, read and written
    /// through the authenticated character endpoint. Item actions use authoritative
    /// Socket.IO events through RoaInventory/RoaCombat.
    /// </summary>
    public sealed class RoaQuickbar : MonoBehaviour
    {
        public const int SlotCount = 6;

        private readonly string[] _slots = new string[SlotCount];
        private RoaAuthClient _auth;
        private RoaSocketClient _socket;
        private RoaInventory _inventory;
        private RoaCombat _combat;
        private RoaMobileControls _mobile;
        private RoaInteraction _interaction;
        private RoaSocketClient _subscribedSocket;

        private string _characterId = string.Empty;
        private string _leaseId = string.Empty;
        private string _assignItem = string.Empty;
        private string _status = string.Empty;
        private bool _clearMode;
        private bool _loaded;
        private bool _dirty;
        private bool _saving;
        private bool _worldActive;
        private bool _artifactStatus;
        private string _cooldownFeedbackRecord;
        private bool _loadPending;
        private readonly bool[] _editedDuringLoad = new bool[SlotCount];
        private int _loadVersion;
        private bool _eHeld;
        private float _ePressedAt;
        private bool _radialOpen;
        private bool _assignRadial;
        private int _radialSelected = -1;
        private Vector2 _radialCenter;

        public const float RadialHoldSeconds = 0.21f;

        public bool IsMobileVisible
        {
            get { return _worldActive && _mobile != null && _mobile.ControlsEnabled; }
        }

        public IReadOnlyList<string> Slots { get { return _slots; } }
        public bool CanvasDriven { get; set; }
        public bool InputEnabled = true;
        public bool IsRadialOpen { get { return _radialOpen || _assignRadial; } }

        // --- Фасад для канва-круга (RoaHudCanvas.QuickRadial). ---

        /// <summary>Канва рисует круг сама; IMGUI-вариант молчит.</summary>
        public bool RadialCanvasDriven { get; set; }
        /// <summary>Слот под курсором в открытом круге; −1 — курсор в мёртвой зоне.</summary>
        public int RadialSelected { get { return _radialSelected; } }
        /// <summary>Центр круга в экранных пикселях, начало координат — левый верхний угол.</summary>
        public Vector2 RadialCenter { get { return _radialCenter; } }

        /// <summary>Сколько штук предмета слота в рюкзаке; надетое без стопки — за одно.</summary>
        public int SlotQuantity(int index)
        {
            string item = ValidIndex(index) ? _slots[index] : string.Empty;
            return !string.IsNullOrEmpty(item) && _inventory != null ? _inventory.QuickItemQuantity(item) : 0;
        }
        public string CanvasStatus
        {
            get
            {
                if (_artifactStatus && _inventory != null)
                {
                    if (!string.IsNullOrEmpty(_cooldownFeedbackRecord))
                    {
                        float remaining = _inventory.ArtifactCooldownSeconds(_cooldownFeedbackRecord);
                        return remaining > 0f ? "Восстановление умения: " + Mathf.CeilToInt(remaining) + " с." : "Умение готово.";
                    }
                    return _inventory.ActionStatus;
                }
                return _saving ? "Сохранение…" : _status;
            }
        }
        public bool CanvasVisible
        {
            get
            {
                if (!InputEnabled || !_worldActive) return false;
                bool pipboyOpen = CanvasPipboyOpen() || (_combat != null && _combat.Pipboy != null && _combat.Pipboy.IsOpen);
                bool interactionOpen = _interaction != null && _interaction.IsPanelOpen;
                if (pipboyOpen || interactionOpen) return false;

                // Пустая панель не показывается — как #quickbar в web,
                // который остаётся display:none, пока нет ни одного слота.
                foreach (string slot in Slots)
                    if (!string.IsNullOrEmpty(slot)) return true;

                return false;
            }
        }

        public bool IsSlotActive(int index)
        {
            string item = index >= 0 && index < _slots.Length ? _slots[index] : string.Empty;
            return !string.IsNullOrEmpty(item) && _inventory != null &&
                (_inventory.ArtifactRecord(item) != null ? _inventory.ArtifactEquipped(item) : _inventory.IsEquipped(item));
        }

        public bool IsSlotAvailable(int index)
        {
            string item = index >= 0 && index < _slots.Length ? _slots[index] : string.Empty;
            return !string.IsNullOrEmpty(item) && _inventory != null &&
                (_inventory.ArtifactRecord(item) != null ? string.IsNullOrEmpty(_inventory.ArtifactAbilityProblem(item)) : _inventory.OwnsItem(item));
        }

        public float SlotCooldownSeconds(int index)
        {
            string item = ValidIndex(index) ? _slots[index] : string.Empty;
            return _inventory != null && _inventory.ArtifactRecord(item) != null ? _inventory.ArtifactCooldownSeconds(item) : 0f;
        }

        public void TriggerSlot(int index)
        {
            if (index < 0 || index >= SlotCount) return;
            if (!string.IsNullOrEmpty(_assignItem)) Assign(index, _assignItem);
            else if (_clearMode) ClearSlot(index);
            else Activate(index);
        }

        public void Configure(RoaAuthClient auth, RoaSocketClient socket, RoaInventory inventory,
                              RoaCombat combat, RoaMobileControls mobile, RoaInteraction interaction)
        {
            _auth = auth;
            _inventory = inventory;
            _combat = combat;
            _mobile = mobile;
            _interaction = interaction;
            if (_interaction != null) _interaction.KeyboardInputEnabled = false;
            Subscribe(socket);
        }

        public void SetWorldActive(bool active)
        {
            _worldActive = active;
            if (!active)
            {
                _inventory?.CancelArtifactAim(false);
                _assignItem = string.Empty;
                _clearMode = false;
            }
        }

        public void BeginAssign(string itemRuntimeId)
        {
            if (_inventory == null || !_inventory.IsQuickAssignable(itemRuntimeId))
            {
                _status = "Этот предмет нельзя назначить в быстрый слот.";
                return;
            }
            _assignItem = itemRuntimeId;
            _clearMode = false;
            _status = "Выберите слот 1–6.";
            if (_mobile == null || !_mobile.ControlsEnabled) OpenAssignRadial();
        }

        public bool Assign(int index, string itemRuntimeId)
        {
            if (!ValidIndex(index) || _inventory == null || !_inventory.IsQuickAssignable(itemRuntimeId))
                return false;
            if (_slots[index] == itemRuntimeId)
            {
                _assignItem = string.Empty;
                _status = "Предмет уже назначен в этот слот.";
                return false;
            }

            _slots[index] = itemRuntimeId;
            if (_loadPending) _editedDuringLoad[index] = true;
            _artifactStatus = false;
            _assignItem = string.Empty;
            _clearMode = false;
            _status = "Быстрый слот " + (index + 1) + " обновлён.";
            MarkDirty();
            return true;
        }

        public bool ClearSlot(int index)
        {
            if (!ValidIndex(index) || string.IsNullOrEmpty(_slots[index])) return false;
            _slots[index] = string.Empty;
            if (_loadPending) _editedDuringLoad[index] = true;
            _artifactStatus = false;
            _clearMode = false;
            _status = "Быстрый слот " + (index + 1) + " очищен.";
            MarkDirty();
            return true;
        }

        public bool Activate(int index)
        {
            if (!ValidIndex(index) || _inventory == null) return false;
            if (string.IsNullOrEmpty(_slots[index]))
            {
                _status = "Быстрый слот " + (index + 1) + " пуст.";
                return false;
            }
            _artifactStatus = _inventory.ArtifactRecord(_slots[index]) != null;
            _cooldownFeedbackRecord = null;
            bool activated = _inventory.ActivateQuickItem(_slots[index], _combat);
            if (_artifactStatus && !activated && _inventory.ArtifactCooldownSeconds(_slots[index]) > 0f)
                _cooldownFeedbackRecord = _slots[index];
            if (!activated && !_artifactStatus) _status = "Предмет в слоте сейчас недоступен.";
            return activated;
        }

        private void OnEnable()
        {
            if (_interaction != null) _interaction.KeyboardInputEnabled = false;
            Subscribe(_socket);
        }

        private void Update()
        {
            if (!InputEnabled)
            {
                if (_radialOpen || _assignRadial) CloseRadial();
                else ResetHeldRadial();
                return;
            }
            if (_assignRadial)
            {
                for (int i = 0; i < SlotCount; i++)
                {
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i))
                    {
                        Assign(i, _assignItem);
                        CloseRadial();
                        return;
                    }
                }
                if (Input.GetKeyDown(KeyCode.Escape)) CloseRadial();
                return;
            }

            bool desktopWorld = _worldActive && (_mobile == null || !_mobile.ControlsEnabled);
            if (!desktopWorld || AnyPanelOpen() || RoaPipboyCanvas.TypingInInputField())
            {
                if (_eHeld || _radialOpen) ResetHeldRadial();
                return;
            }

            // Цифры применяют слот сразу — так обещают обучение и README.
            // Пока открыт круг, выбор ведёт он: иначе цифра и отпускание E применили бы
            // два предмета за одно нажатие.
            if (!_radialOpen)
            {
                for (int i = 0; i < SlotCount; i++)
                {
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i))
                    {
                        Activate(i);
                        break;
                    }
                }
            }

            if (Input.GetKeyDown(KeyCode.E))
            {
                _eHeld = true;
                _ePressedAt = Time.unscaledTime;
                _radialCenter = ClampRadialCenter(MouseGuiPoint(), Screen.width, Screen.height);
            }
            if (_eHeld && !_radialOpen && Input.GetKey(KeyCode.E)
                && Time.unscaledTime - _ePressedAt >= RadialHoldSeconds)
            {
                _radialOpen = true;
                _radialSelected = -1;
                _radialCenter = ClampRadialCenter(MouseGuiPoint(), Screen.width, Screen.height);
            }
            if (_radialOpen) UpdateRadialSelection();
            if (_eHeld && Input.GetKeyUp(KeyCode.E))
            {
                bool wasOpen = _radialOpen;
                int selected = _radialSelected;
                ResetHeldRadial();
                if (wasOpen)
                {
                    if (selected >= 0) Activate(selected);
                }
                else _interaction?.TriggerInteract();
            }
        }

        private void OnDisable()
        {
            ResetHeldRadial();
            if (_interaction != null) _interaction.KeyboardInputEnabled = true;
            Subscribe(null);
        }

        private void Subscribe(RoaSocketClient socket)
        {
            _socket = socket;
            if (_subscribedSocket == socket) return;
            if (_subscribedSocket != null) _subscribedSocket.OnJoined -= HandleJoined;
            _subscribedSocket = socket;
            if (_subscribedSocket != null) _subscribedSocket.OnJoined += HandleJoined;
        }

        private void HandleJoined(JoinAck ack)
        {
            if (ack == null || string.IsNullOrEmpty(ack.CharacterId) || string.IsNullOrEmpty(ack.CharacterLeaseId))
                return;
            if (_loaded && ack.CharacterId == _characterId && ack.CharacterLeaseId == _leaseId) return;

            _characterId = ack.CharacterId;
            _leaseId = ack.CharacterLeaseId;
            _loaded = false;
            _loadPending = true;
            _dirty = false;
            _artifactStatus = false;
            System.Array.Clear(_slots, 0, SlotCount);
            System.Array.Clear(_editedDuringLoad, 0, SlotCount);
            _assignItem = string.Empty;
            _clearMode = false;
            int version = ++_loadVersion;
            StartCoroutine(Load(version, _characterId, _leaseId));
        }

        private IEnumerator Load(int version, string characterId, string leaseId)
        {
            if (_auth == null)
            {
                _loadPending = false;
                _status = "Сессия сохранения недоступна.";
                yield break;
            }

            JObject state = null;
            string error = null;
            yield return _auth.FetchCharacterState(characterId, leaseId, (ok, loaded, message) =>
            {
                if (ok) state = loaded;
                else error = message;
            });
            if (version != _loadVersion || characterId != _characterId || leaseId != _leaseId) yield break;
            if (state == null)
            {
                _loadPending = false;
                _status = error ?? "Быстрые слоты не загружены.";
                yield break;
            }

            MergeLoadedSlots(state["quickbarSlots"] as JArray);
            _loaded = true;
            _loadPending = false;
            _status = string.Empty;
            if (_dirty && !_saving) StartCoroutine(SaveLoop());
        }

        private void MergeLoadedSlots(JArray saved)
        {
            var loaded = new string[SlotCount];
            if (saved != null)
            {
                for (int i = 0; i < Mathf.Min(SlotCount, saved.Count); i++)
                {
                    JToken token = saved[i];
                    if (token != null && token.Type != JTokenType.Null)
                        loaded[i] = token.ToString().Trim();
                }
                // Older characters may still have items in slots 7–8. Keep them
                // in any empty visible slot when loading the six-slot bar.
                for (int i = SlotCount; i < saved.Count; i++)
                {
                    string item = saved[i]?.ToString().Trim();
                    if (string.IsNullOrEmpty(item)) continue;
                    for (int target = 0; target < SlotCount; target++)
                    {
                        if (!string.IsNullOrEmpty(loaded[target])) continue;
                        loaded[target] = item;
                        break;
                    }
                }
            }
            for (int i = 0; i < SlotCount; i++)
                if (!_editedDuringLoad[i]) _slots[i] = loaded[i] ?? string.Empty;
        }

        private void MarkDirty()
        {
            _dirty = true;
            if (!_saving && !_loadPending) StartCoroutine(SaveLoop());
        }

        private IEnumerator SaveLoop()
        {
            _saving = true;
            int version = _loadVersion;
            string character = _characterId, lease = _leaseId;
            while (_dirty && version == _loadVersion && !_loadPending)
            {
                _dirty = false;
                var snapshot = new string[SlotCount];
                System.Array.Copy(_slots, snapshot, SlotCount);
                bool ok = false;
                string error = null;
                if (_auth != null && !string.IsNullOrEmpty(_characterId) && !string.IsNullOrEmpty(_leaseId))
                {
                    yield return _auth.SaveQuickbar(character, lease, snapshot, (saved, message) =>
                    {
                        ok = saved;
                        error = message;
                    });
                }
                else error = "Нет активной сессии персонажа.";

                if (version != _loadVersion) break;

                if (!ok)
                {
                    _status = error ?? "Быстрые слоты не сохранены.";
                    break;
                }
                if (!_dirty) _status = string.Empty;
            }
            _saving = false;
            if (version != _loadVersion && _dirty && !_loadPending) StartCoroutine(SaveLoop());
        }

        private void OpenAssignRadial()
        {
            _assignRadial = true;
            _radialOpen = true;
            _radialSelected = -1;
            _radialCenter = ClampRadialCenter(MouseGuiPoint(), Screen.width, Screen.height);
        }

        private void CloseRadial()
        {
            _radialOpen = false;
            _assignRadial = false;
            _radialSelected = -1;
            _eHeld = false;
            if (_mobile == null || !_mobile.ControlsEnabled) _assignItem = string.Empty;
        }

        private void ResetHeldRadial()
        {
            _eHeld = false;
            if (!_assignRadial)
            {
                _radialOpen = false;
                _radialSelected = -1;
            }
        }

        private bool AnyPanelOpen()
        {
            return RoaGameBootstrap.Active?.AnyGameplayPanelOpen(includeQuickbar: false) == true
                || CanvasPipboyOpen() || (_inventory != null && _inventory.IsOpen)
                || (_interaction != null && _interaction.IsPanelOpen)
                || (_mobile != null && _mobile.ControlsEnabled)
                || (_combat != null && _combat.Pipboy != null && _combat.Pipboy.IsOpen);
        }

        private bool CanvasPipboyOpen()
        {
            return (_combat != null && _combat.PipboyCanvas != null && _combat.PipboyCanvas.IsOpen)
                || GetComponent<RoaPipboyCanvas>()?.IsOpen == true;
        }

        private void UpdateRadialSelection()
        {
            // Keep all six directions fixed even when only one or no item is
            // assigned. Compressing the populated entries around the circle made
            // slot numbers move and reduced an empty quickbar to a lone center box.
            _radialSelected = RadialSelection(MouseGuiPoint() - _radialCenter, SlotCount);
        }

        private static Vector2 MouseGuiPoint()
        {
            return new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        }

        public static int RadialSelection(Vector2 delta, int entryCount, float deadzone = 28f)
        {
            if (entryCount <= 0 || delta.magnitude < deadzone) return -1;
            float angle = Mathf.Atan2(delta.y, delta.x) + Mathf.PI * 0.5f;
            while (angle < 0f) angle += Mathf.PI * 2f;
            while (angle >= Mathf.PI * 2f) angle -= Mathf.PI * 2f;
            return Mathf.RoundToInt(angle / (Mathf.PI * 2f / entryCount)) % entryCount;
        }

        public static float RadialRadius(int width, int height)
        {
            return Mathf.Clamp(Mathf.Min(width, height) * 0.16f, 66f, 96f);
        }

        public static Vector2 ClampRadialCenter(Vector2 point, int width, int height)
        {
            float margin = RadialRadius(width, height) + 42f;
            return new Vector2(Mathf.Clamp(point.x, margin, width - margin),
                               Mathf.Clamp(point.y, margin, height - margin));
        }

        public string SlotItemId(int index)
        {
            string item = ValidIndex(index) ? _slots[index] : string.Empty;
            return _inventory != null ? _inventory.QuickItemId(item) : item;
        }

        public string SlotName(int index)
        {
            string item = ValidIndex(index) ? _slots[index] : string.Empty;
            return _inventory != null ? _inventory.QuickItemName(item) : RoaItemData.Name(item);
        }

        public string SlotLabel(int index, string itemRuntimeId)
        {
            if (string.IsNullOrEmpty(itemRuntimeId)) return (index + 1) + "\n—";
            string baseId = _inventory != null ? _inventory.QuickItemName(itemRuntimeId) : RoaItemData.Name(itemRuntimeId);
            if (baseId.Length > 10) baseId = baseId.Substring(0, 9) + "…";
            int qty = _inventory != null ? _inventory.QuickItemQuantity(itemRuntimeId) : 0;
            float cooldown = SlotCooldownSeconds(index);
            return (index + 1) + "\n" + baseId + (cooldown > 0f ? "\n" + Mathf.CeilToInt(cooldown) + " с" : qty > 1 ? " ×" + qty : string.Empty);
        }

        private static bool ValidIndex(int index)
        {
            return index >= 0 && index < SlotCount;
        }

        public static Rect BarRect(int width, int height)
        {
            float available = Mathf.Max(320f, width - 316f);
            float barWidth = Mathf.Min(760f, available);
            float x = Mathf.Max(304f, (width - barWidth) * 0.5f);
            return new Rect(x, 10f, Mathf.Min(barWidth, width - x - 12f),
                            Mathf.Clamp(height * 0.14f, 52f, 68f));
        }

        public static Rect DesktopBarRect(int width, int height)
        {
            float barWidth = Mathf.Min(760f, Mathf.Max(320f, width - 24f));
            return new Rect((width - barWidth) * 0.5f, 10f, barWidth,
                            Mathf.Clamp(height * 0.09f, 52f, 68f));
        }

        public static Rect DesktopInventoryBarRect(int width, int height)
        {
            float inventoryWidth = Mathf.Min(500f, width - 24f);
            float inventoryLeft = width - inventoryWidth - 12f;
            float available = Mathf.Max(160f, inventoryLeft - 24f);
            float barWidth = Mathf.Min(760f, available);
            return new Rect(12f, 10f, barWidth, Mathf.Clamp(height * 0.09f, 52f, 68f));
        }
    }
}
