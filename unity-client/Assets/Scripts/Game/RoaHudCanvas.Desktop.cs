using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaHudCanvas
    {
        private RectTransform _desktopRoot, _desktopHealth, _desktopCompass, _desktopChat, _desktopWeapon, _desktopTray;
        private RectTransform _desktopChatShade;
        private readonly float[] _desktopLineWidths = new float[2];
        private Text _desktopHp, _desktopAmmo, _desktopAp;
        private Image _desktopHpFill, _desktopApFill, _desktopGun;
        private readonly Text[] _desktopBearings = new Text[7];
        private readonly Image[] _desktopItems = new Image[RoaQuickbar.SlotCount];
        private readonly string[] _desktopItemIds = new string[RoaQuickbar.SlotCount];
        private readonly Image[] _desktopSelected = new Image[RoaQuickbar.SlotCount];
        private readonly Text[] _desktopCooldown = new Text[RoaQuickbar.SlotCount];
        private readonly Text[] _desktopNames = new Text[2], _desktopMessages = new Text[2];
        private readonly string[] _desktopLines = new string[2];
        private int _desktopHeading = -1, _desktopPoints = -1, _desktopMaxPoints = -1;
        private int _desktopLastHp = -1, _desktopMaxHp = -1, _desktopLoaded = -1, _desktopReserve = -1;
        private string _desktopWeaponId;
        private static readonly Dictionary<string, Sprite> DesktopSprites = new Dictionary<string, Sprite>();
        private static readonly string[] DesktopDirections = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };

        internal bool DesktopField => !MobileHudMode && !RoaHudLayout.Editing;
        internal static float DesktopUnit(Canvas canvas) =>
            Mathf.Min(Screen.safeArea.width / 1672f, Screen.safeArea.height / 941f) / Mathf.Max(.01f, canvas.scaleFactor);

        internal static Sprite DesktopArt(string id)
        {
            if (!DesktopSprites.TryGetValue(id, out Sprite sprite) || sprite == null)
                DesktopSprites[id] = sprite = Resources.Load<Sprite>("RealmUi/DesktopHud/" + id);
            return sprite;
        }

        private static readonly Vector2 TopLeft = new Vector2(0, 1);
        private static RectTransform DesktopBox(string id, Transform parent, Vector2 anchor, Vector2 pivot,
                                                float x, float y, float width, float height) =>
            Rect(id, parent, anchor, anchor, pivot, new Vector2(x, y), new Vector2(width, height));

        private static Image DesktopImage(RectTransform box, Sprite sprite)
        {
            var image = box.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            return image;
        }

        private static RectTransform DesktopPlate(string id, Transform parent, Vector2 anchor, Vector2 pivot,
                                                  float x, float y, float w, float h)
        {
            var box = DesktopBox(id, parent, anchor, pivot, x, y, w, h);
            DesktopImage(box, DesktopArt(id));
            return box;
        }

        private static Text DesktopText(string id, Transform parent, float x, float y, float w, float h, int size,
                                        TextAnchor align = TextAnchor.MiddleLeft, bool nativeSize = false)
        {
            var position = new Vector2(x, -y);
            var bounds = new Vector2(w, h);
            var t = nativeSize
                ? Label(id, parent, position, bounds, size, align, RoaTouchSkin.Ink)
                : NavigationLabel(id, parent, position, bounds, size, align, RoaTouchSkin.Ink);
            t.GetComponent<Shadow>().enabled = false;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            return t;
        }

        private void BuildDesktopHud()
        {
            _desktopLastHp = _desktopPoints = _desktopLoaded = _desktopHeading = -1;
            _desktopWeaponId = null;
            System.Array.Clear(_desktopLines, 0, _desktopLines.Length);
            _desktopRoot = DesktopBox("DesktopHud", _safeRoot, Vector2.one * .5f, Vector2.one * .5f, 0, 0, 1672, 941);
            _desktopHealth = DesktopPlate("health", _desktopRoot, TopLeft, TopLeft, 24, -27, 363, 50);
            _desktopHp = DesktopText("Hp", _desktopHealth, 59, -1, 95, 47, 25);
            _desktopHpFill = DesktopImage(DesktopBox("HealthFill", _desktopHealth, TopLeft, TopLeft, 162, -19, 179, 12),
                DesktopArt("hp-fill"));
            _desktopHpFill.type = Image.Type.Sliced;
            _desktopCompass = DesktopPlate("compass", _desktopRoot, new Vector2(.5f,1f), new Vector2(.5f,1f), 0,-19,472,49);
            for (int i=0; i<_desktopBearings.Length; i++)
            {
                _desktopBearings[i] = DesktopText("Bearing" + i, _desktopCompass, 14+i*63, 16, 62, 26,
                    i==3 ? 18 : 14, TextAnchor.MiddleCenter);
                if (i==3) _desktopBearings[i].color = ActionAmber;
            }
            _desktopWeapon = DesktopPlate("weapon", _desktopRoot, Vector2.right, Vector2.right, -25,35,276,57);
            _desktopGun = DesktopImage(DesktopBox("WeaponIcon", _desktopWeapon, TopLeft, TopLeft, 12, -4, 74, 50), null);
            _desktopGun.preserveAspect = true;
            _desktopAmmo = DesktopText("Ammo", _desktopWeapon,104,0,112,55,25,TextAnchor.MiddleCenter);
            Image reload = DesktopImage(DesktopBox("Reload", _desktopWeapon,TopLeft,TopLeft,224,0,52,57),null);
            reload.color = Color.clear;
            reload.raycastTarget = true;
            reload.gameObject.AddComponent<Button>().onClick.AddListener(()=>_combat?.TriggerReload());

            _desktopChat = DesktopBox("ChatPreview", _desktopRoot, Vector2.zero,Vector2.zero,44,27,330,103);
            DesktopPlate("chat-shade", _desktopChat, TopLeft, TopLeft, -23, -51, 161, 69);
            _desktopChatShade = DesktopPlate("chat-shade", _desktopChat, TopLeft, TopLeft, -24, 14, 196, 88);
            _desktopChatShade.gameObject.SetActive(false);
            System.Array.Clear(_desktopLineWidths, 0, _desktopLineWidths.Length);
            for (int i=0;i<2;i++)
            {
                _desktopNames[i]=DesktopText("Sender"+i,_desktopChat,1,3+i*29,100,27,20, nativeSize: true);
                _desktopNames[i].color=new Color32(234,191,124,255);
                _desktopMessages[i]=DesktopText("Message"+i,_desktopChat,1,3+i*29,244,27,20, nativeSize: true);
                foreach (Text line in new[]{_desktopNames[i],_desktopMessages[i]})
                {
                    var shadow=line.GetComponent<Shadow>();shadow.enabled=true;
                    shadow.effectColor=new Color(0,0,0,.9f);shadow.effectDistance=new Vector2(.7f,-.7f);
                }
            }
            DesktopPlate("enter",_desktopChat,TopLeft,TopLeft,0,-68,55,35);
            var chatHint=DesktopText("ChatHint",_desktopChat,65,65,76,35,17, nativeSize: true);
            chatHint.text="— Чат";
            var hit=DesktopImage(DesktopBox("OpenDesktopChat",_desktopChat,TopLeft,TopLeft,0,-66,109,37),null);
            hit.color=Color.clear;hit.raycastTarget=true;
            hit.gameObject.AddComponent<Button>().onClick.AddListener(()=>RoaChatCanvas.Active?.OpenFromHud());

            _desktopTray=DesktopBox("DesktopSlots",_quickPanel.transform,Vector2.zero,Vector2.zero,0,0,404,110);
            var ap=DesktopPlate("ap",_desktopTray,TopLeft,TopLeft,0,0,404,35);
            _desktopAp=DesktopText("Points",ap,22,0,80,34,17);
            _desktopApFill=DesktopImage(DesktopBox("ActionPoints",ap,TopLeft,TopLeft,109,-12,273,14),DesktopArt("ap-charge"));
            _desktopApFill.type=Image.Type.Filled;_desktopApFill.fillMethod=Image.FillMethod.Horizontal;
            var row=DesktopPlate("quick",_desktopTray,TopLeft,TopLeft,0,-35,404,75);
            for(int i=0;i<RoaQuickbar.SlotCount;i++)
            {
                int index=i;
                var slot=DesktopBox("Slot"+i,row,TopLeft,TopLeft,11+i*65,-6,61,61);
                var button=DesktopImage(slot,null);button.color=Color.clear;button.raycastTarget=true;
                slot.gameObject.AddComponent<Button>().onClick.AddListener(()=>UseHudSlot(index));
                _desktopItems[i] = DesktopImage(DesktopBox("Item", slot, TopLeft, TopLeft, 6, -14, 55, 47), null);
                _desktopItems[i].preserveAspect=true;
                _desktopItems[i].enabled = false;
                _desktopItemIds[i] = null;
                _desktopSelected[i]=DesktopImage(DesktopBox("Active",slot,TopLeft,TopLeft,7,-55,47,2),null);
                _desktopSelected[i].color=ActionAmber;
                _desktopCooldown[i]=DesktopText("Cooldown",slot,0,16,61,39,16,TextAnchor.MiddleCenter);
            }
        }

        private void RefreshDesktopHud(bool pc, bool visible)
        {
            if (_desktopRoot == null && pc) BuildDesktopHud();
            if (_desktopRoot == null) return;
            _desktopRoot.gameObject.SetActive(pc && visible);
            _desktopTray.gameObject.SetActive(pc);
            if (_apocalypseActionBar != null) _apocalypseActionBar.SetActive(!pc);
            if (!pc || !visible) return;
            float unit=DesktopUnit(_canvas);
            _desktopRoot.localScale=Vector3.one*unit;
            _desktopRoot.sizeDelta=_safeRoot.rect.size/unit;
            _desktopRoot.anchoredPosition=Vector2.zero;
            _desktopHealth.anchoredPosition=new Vector2(24,-27)+RoaHudLayout.CanvasOffset("status")/unit;
            if (_desktopLastHp != _hud.Hp || _desktopMaxHp != _hud.MaxHp)
            {
                _desktopLastHp = _hud.Hp;
                _desktopMaxHp = _hud.MaxHp;
                _desktopHp.text = _desktopLastHp + "/" + _desktopMaxHp;
            }
            float hp=Mathf.Clamp01((float)_hud.Hp/Mathf.Max(1,_hud.MaxHp));
            _desktopHpFill.rectTransform.sizeDelta=new Vector2(179*hp,12);
            _desktopHpFill.color=hp<=.25f ? HpCritical : hp<=.55f ? HpWarning : new Color32(151,191,138,255);
            int heading=Mathf.RoundToInt(Mathf.Repeat(_minimap?.PlayerHeading ?? 0f,360))%360;
            if (heading != _desktopHeading)
            {
                _desktopHeading = heading;
                for (int i = 0; i < _desktopBearings.Length; i++)
                {
                    int angle = i < 3 ? ((heading + 359) / 15 * 15 - (2 - i) * 15) % 360
                        : ((heading / 15 + i - 3) * 15) % 360;
                    _desktopBearings[i].text = i == 3 ? heading + "°"
                        : angle % 45 == 0 ? DesktopDirections[angle / 45] : angle.ToString();
                }
            }
            var tray=(RectTransform)_quickPanel.transform;
            tray.localScale=Vector3.one*unit;tray.sizeDelta=new Vector2(404,110);
            tray.anchoredPosition=new Vector2(0,21)*unit+RoaHudLayout.CanvasOffset("quickbar");
            int tenths = Mathf.RoundToInt(_hud.Ap * 10);
            if (_desktopPoints != tenths || _desktopMaxPoints != _hud.MaxAp)
            {
                _desktopPoints = tenths;
                _desktopMaxPoints = _hud.MaxAp;
                _desktopAp.text = "ОД " + (tenths * .1f).ToString("0.#") + "/" + _desktopMaxPoints;
            }
            _desktopApFill.fillAmount=Mathf.Clamp01(_hud.Ap/Mathf.Max(1,_hud.MaxAp));
            for(int i=0;_quickbar!=null && i<RoaQuickbar.SlotCount;i++)
            {
                string id=_quickbar.SlotItemId(i);
                if (_desktopItemIds[i] != id)
                {
                    _desktopItemIds[i] = id;
                    _desktopItems[i].sprite = RoaApocalypseItemIcons.ForInventory(id);
                    _desktopItems[i].enabled = _desktopItems[i].sprite != null;
                }
                _desktopItems[i].color=_quickbar.IsSlotAvailable(i) ? Color.white : new Color(.6f,.6f,.6f,.85f);
                _desktopSelected[i].enabled=_quickbar.IsSlotActive(i);
                float remaining=_quickbar.SlotCooldownSeconds(i);
                _desktopCooldown[i].text=remaining>0 ? Mathf.CeilToInt(remaining)+" с" : string.Empty;
            }
            string weapon=_hud.WeaponId;
            if (_desktopWeaponId != weapon || _desktopLoaded != _hud.Loaded || _desktopReserve != _hud.ReserveAmmo)
            {
                _desktopWeaponId = weapon;
                _desktopLoaded = _hud.Loaded;
                _desktopReserve = _hud.ReserveAmmo;
                _desktopWeapon.gameObject.SetActive(!string.IsNullOrEmpty(weapon) && weapon != "fists");
                _desktopGun.sprite = RoaApocalypseItemIcons.ForInventory(weapon);
                _desktopGun.enabled = _desktopGun.sprite != null;
                _desktopAmmo.text = _hud.MagSize > 0 ? _desktopLoaded + " / " + _desktopReserve : "—";
            }
            var chat=RoaChatCanvas.Active;
            _desktopChat.gameObject.SetActive(chat!=null && !chat.Expanded);
            bool chatChanged = false;
            for(int i=0;i<2;i++)
            {
                string line=chat?.DesktopPreview(i);
                if (_desktopLines[i]==line) continue;
                _desktopLines[i]=line;
                chatChanged = true;
                int split=line?.IndexOf(": ",System.StringComparison.Ordinal) ?? -1;
                RoaUiFont.FitSingleLine(_desktopNames[i],split<0 ? "" : line.Substring(0,split+1));
                float left = split < 0 ? 1 : 1 + _desktopNames[i].preferredWidth + 5;
                _desktopMessages[i].rectTransform.anchoredPosition=new Vector2(left,-3-i*29);
                RoaUiFont.FitSingleLine(_desktopMessages[i],split<0 ? line ?? "" : line.Substring(split+2));
                _desktopLineWidths[i] = string.IsNullOrEmpty(line) ? 0 : left + _desktopMessages[i].preferredWidth;
            }
            if (chatChanged)
            {
                float width = Mathf.Max(_desktopLineWidths[0], _desktopLineWidths[1]);
                _desktopChatShade.gameObject.SetActive(width > 0);
                bool first = _desktopLineWidths[0] > 0;
                bool second = _desktopLineWidths[1] > 0;
                _desktopChatShade.anchoredPosition = new Vector2(-24, first ? 14 : -15);
                _desktopChatShade.sizeDelta = new Vector2(width + 48, first && second ? 88 : 59);
            }
        }
    }
}
