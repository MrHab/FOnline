using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaHudCanvas
    {
        private enum ContextPage { Closed, Rules, Activity }
        private ContextPage _contextPage;
        private string _contextMode, _contextRoom, _lastActivityTitle;
        private float _rulesExpire;
        private bool _lastWarning;
        private RectTransform _activityButton, _pinnedButton, _zoneDetails, _detailViewport;
        private RectTransform _modeFace, _activityFace, _pinFace, _closeDetails, _trackAction, _chestAction;
        private Text _activityTitle, _rulesText, _trackCaption, _chestCaption;
        private RectTransform _meterTrack, _meterFill;
        private RoaContextIcon _modeIcon, _activityIcon;
        private ScrollRect _detailScroll;
        private RoaWorldEventsPresentation _contextEvents;
        private float _previousDetailWidth, _previousActivityWidth;
        private static readonly Color DockInk = new Color(.94f,.92f,.83f);
        private static readonly Color DockRed = new Color(1f,.44f,.41f);
        private static readonly Color DockGold = new Color(.95f,.73f,.35f);

        private RectTransform ContextButton(string name, UnityAction click, Transform parent=null)
        {
            var rect=Rect(name,parent??_safeRoot,Vector2.one,Vector2.one,Vector2.one,Vector2.zero,Vector2.one);
            var hit=rect.gameObject.AddComponent<Image>();
            hit.color=Color.clear;
            var button=rect.gameObject.AddComponent<Button>();
            button.targetGraphic=hit;
            button.onClick.AddListener(click);
            return rect;
        }

        private RectTransform ContextFace(RectTransform button,float width,float height)
        {
            var center=new Vector2(.5f,.5f);
            var face=PanelRect("Face",button,center,center,Vector2.zero,new Vector2(width,height));
            face.GetComponent<Image>().color=new Color(.085f,.096f,.093f,.92f);
            face.GetComponent<Outline>().effectColor=new Color(.58f,.52f,.40f,.72f);
            return face;
        }

        private static RoaContextIcon ContextIcon(RectTransform face)
        {
            var pos=new Vector2(0f,.5f);
            var icon=Rect("Symbol",face,pos,pos,pos,new Vector2(5,0),new Vector2(14,14)).gameObject.AddComponent<RoaContextIcon>();
            icon.raycastTarget=false;
            return icon;
        }

        private void BuildPvpStatus()
        {
            var badge=ContextButton("PvpStatus",()=>ToggleContext(ContextPage.Rules));
            _pvpPanel=badge.gameObject;
            _modeFace=ContextFace(badge,55,22);
            _modeIcon=ContextIcon(_modeFace);
            _pvpText=NavigationLabel("Mode",_modeFace,new Vector2(22,0),new Vector2(31,22),12,TextAnchor.MiddleLeft,DockInk,FontStyle.Bold);
            _activityButton=ContextButton("ZoneActivity",()=>ToggleContext(ContextPage.Activity));
            _activityFace=ContextFace(_activityButton,140,25);
            _activityIcon=ContextIcon(_activityFace);
            _activityTitle=NavigationLabel("ActivitySummary",_activityFace,new Vector2(23,0),new Vector2(112,22),12,TextAnchor.MiddleLeft,DockInk,FontStyle.Bold);
            _meterTrack=Rect("Track",_activityFace,Vector2.zero,Vector2.right,Vector2.zero,new Vector2(5,2),new Vector2(-10,2));
            _meterTrack.gameObject.AddComponent<Image>().color=new Color(.30f,.29f,.23f);
            _meterTrack.GetComponent<Image>().raycastTarget=false;
            _meterFill=Rect("ActivityMeter",_meterTrack,Vector2.zero,Vector2.one,Vector2.zero,Vector2.zero,Vector2.zero);
            _meterFill.gameObject.AddComponent<Image>().raycastTarget=false;
            _meterFill.GetComponent<Image>().color=DockGold;

            _pinnedButton=ContextButton("PinnedObjective",OpenQuestJournal);
            _pinFace=ContextFace(_pinnedButton,190,22);
            _touchObjective=NavigationLabel("Objective",_pinFace,new Vector2(7,0),new Vector2(176,22),12,TextAnchor.MiddleLeft,DockInk);

            _zoneDetails=PanelRect("ZoneDetails",_safeRoot,Vector2.one,Vector2.one,Vector2.zero,new Vector2(230,80));
            _zoneDetails.GetComponent<Image>().raycastTarget=true;
            _zoneDetails.GetComponent<Image>().color=new Color(.075f,.083f,.08f,.97f);
            _closeDetails=ContextButton("CloseDetails",CloseContext,_zoneDetails);
            _closeDetails.sizeDelta=new Vector2(36,36);
            NavigationLabel("Close",_closeDetails,Vector2.zero,new Vector2(36,36),20,TextAnchor.MiddleCenter,DockInk).text="×";
            _detailViewport=Rect("Viewport",_zoneDetails,TopLeft,TopLeft,TopLeft,new Vector2(9,-6),Vector2.one);
            _detailViewport.gameObject.AddComponent<RectMask2D>();
            _detailViewport.gameObject.AddComponent<Image>().color=Color.clear;
            _rulesText=Label("ZoneRulesText",_detailViewport,Vector2.zero,Vector2.one,13,TextAnchor.UpperLeft,DockInk);
            _rulesText.verticalOverflow=VerticalWrapMode.Overflow;
            _detailScroll=_detailViewport.gameObject.AddComponent<ScrollRect>();
            _detailScroll.horizontal=false;
            _detailScroll.movementType=ScrollRect.MovementType.Clamped;
            _detailScroll.viewport=_detailViewport;
            _detailScroll.content=_rulesText.rectTransform;
            _trackAction=DetailAction("SearchTracks",()=>_contextEvents?.TracksAction.onClick.Invoke(),out _trackCaption);
            _chestAction=DetailAction("OpenChest",()=>_contextEvents?.ChestAction.onClick.Invoke(),out _chestCaption);
            _zoneDetails.gameObject.SetActive(false);
            _activityButton.gameObject.SetActive(false);
            _pinnedButton.gameObject.SetActive(false);
            _pvpPanel.SetActive(false);
        }

        private RectTransform DetailAction(string name,UnityAction click,out Text caption)
        {
            var button=ContextButton(name,click,_zoneDetails);
            button.GetComponent<Image>().color=new Color(.27f,.29f,.22f,.9f);
            caption=Label("Caption",button,new Vector2(4,0),new Vector2(205,30),12,TextAnchor.MiddleCenter,DockInk);
            return button;
        }

        private void OpenQuestJournal()
        {
            CloseContext();
            RoaGameBootstrap.Active?.PipboyCanvas?.Open(RoaPipboyCanvas.Page.Quests);
        }

        private void ToggleContext(ContextPage requested)
        {
            _contextPage=_contextPage==requested?ContextPage.Closed:requested;
            _rulesExpire=0f;
            _detailScroll.verticalNormalizedPosition=1f;
        }

        private void CloseContext()
        {
            _contextPage=ContextPage.Closed;
            _rulesExpire=0f;
        }

        private static void SetDockRect(RectTransform target,Vector2 offset,Vector2 size,float unit)
        {
            target.anchoredPosition=offset;
            target.sizeDelta=size;
            target.localScale=Vector3.one*unit;
        }

        private void RefreshContextDock(bool world,float now)
        {
            var events=_minimap?.WorldEvents;
            if(_contextEvents!=events)
            {
                _contextEvents?.UseCompactCanvas(false);
                _contextEvents=events;
            }
            _contextEvents?.UseCompactCanvas(true);
            bool visible=world && _mapPanel.activeInHierarchy && !RoaHudLayout.Editing;
            _pvpPanel.SetActive(visible);
            _touchJournal.gameObject.SetActive(visible);
            if(!visible)
            {
                _pinnedButton.gameObject.SetActive(false);
                _activityButton.gameObject.SetActive(false);
                _zoneDetails.gameObject.SetActive(false);
                CloseContext();
                return;
            }
            string mode=_hud.PvpMode;
            string room=RoaGameBootstrap.Active?.Socket?.Session?.RoomId ?? _minimap.LocationId;
            bool pvp=mode=="pvpBlack" || mode=="pvpFullDrop" || mode=="pvp" || mode=="pvpEvent";
            bool warning=events!=null && events.ActivityWarning;
            if(_contextMode!=mode || _contextRoom!=room)
            {
                CloseContext();
                _contextMode=mode; _contextRoom=room;
                if(pvp){_contextPage=ContextPage.Rules;_rulesExpire=now+4.5f;}
            }
            if(_rulesExpire>0f && now>=_rulesExpire)CloseContext();
            if(warning && !_lastWarning && _contextPage==ContextPage.Rules)CloseContext();
            _lastWarning=warning;

            bool mobile=MobileHudMode;
            float unit=1f/Mathf.Max(.01f,HudCssPixelsPerUnit);
            var map=(RectTransform)_mapPanel.transform;
            Vector2 topRight=(Vector2)_safeRoot.InverseTransformPoint(map.TransformPoint(map.rect.max))-_safeRoot.rect.max;
            Vector2 bottomRight=(Vector2)_safeRoot.InverseTransformPoint(map.TransformPoint(new Vector2(map.rect.xMax,map.rect.yMin)))-_safeRoot.rect.max;
            float mapWidth=map.rect.width*map.localScale.x;
            float hit=mobile?44f:30f;
            float badge=mode=="peaceful" ? 58f:52f;
            _modeFace.sizeDelta=new Vector2(badge,22);
            _pvpText.text=pvp?"PvP":mode=="pve"?"PvE":"Мир";
            _modeIcon.SetSymbol(pvp?RoaContextIcon.Shape.Swords:RoaContextIcon.Shape.Shield,pvp?DockRed:new Color(.61f,.84f,.75f));
            SetDockRect((RectTransform)_pvpPanel.transform,topRight-new Vector2(mapWidth+3*unit,-(hit-22)*.5f*unit),new Vector2(badge,hit),unit);

            string summary=events?.ActivitySummary;
            bool activity=!string.IsNullOrEmpty(summary);
            if(!activity && _contextPage==ContextPage.Activity)CloseContext();
            _activityButton.gameObject.SetActive(activity);
            float width=warning?(mobile?200:226):(mobile?132:156);
            Vector2 row=bottomRight+Vector2.down*(2f*unit);
            if(activity)
            {
                SetDockRect(_activityButton,row,new Vector2(width,hit),unit);
                _activityFace.sizeDelta=new Vector2(width,25);
                if(_lastActivityTitle!=summary || _previousActivityWidth!=width)
                {
                    SetNavigationLabelRect(_activityTitle,new Vector2(23,0),new Vector2(width-28,22));
                    RoaUiFont.FitSingleLine(_activityTitle,summary);
                    _previousActivityWidth=width;
                    _lastActivityTitle=summary;
                }
                _activityTitle.color=warning?DockRed:DockInk;
                _activityIcon.SetSymbol(warning?RoaContextIcon.Shape.Warning:RoaContextIcon.Shape.Bolt,warning?DockRed:DockGold);
                float progress=events.ActivityMeter;
                _meterTrack.gameObject.SetActive(progress>=0f);
                _meterFill.anchorMax=new Vector2(Mathf.Clamp01(progress),1);
            }
            SetDockRect(_touchJournal,row+Vector2.left*((activity?width+3f:0f)*unit),new Vector2(mobile?44:36,hit),unit);
            string objective=PinnedObjectiveText();
            bool pinned=!string.IsNullOrWhiteSpace(objective);
            _pinnedButton.gameObject.SetActive(pinned);
            if(pinned)
            {
                SetDockRect(_pinnedButton,row+Vector2.down*hit*unit,new Vector2(190,hit),unit);
                if(_touchFullObjective!=objective){_touchFullObjective=objective;RoaUiFont.FitSingleLine(_touchObjective,objective);}
            }
            _zoneDetails.gameObject.SetActive(_contextPage!=ContextPage.Closed);
            if(_contextPage!=ContextPage.Closed)
                RefreshContextDetails(row+Vector2.down*(hit*(pinned?2:1)*unit),unit,events);
        }

        private void RefreshContextDetails(Vector2 origin,float unit,RoaWorldEventsPresentation events)
        {
            bool activity=_contextPage==ContextPage.Activity && events!=null;
            string details=activity?events.ActivityDetails:ZoneModeBannerText(_contextMode);
            float width=Mathf.Min(MobileHudMode?238f:280f,_safeRoot.rect.width/unit-12f);
            float textWidth=width-47f;
            bool changed=_rulesText.text!=details || !Mathf.Approximately(textWidth,_previousDetailWidth);
            if(changed)
            {
                _rulesText.text=details;
                _previousDetailWidth=textWidth;
                _rulesText.rectTransform.sizeDelta=new Vector2(textWidth,10);
                _rulesText.rectTransform.sizeDelta=new Vector2(textWidth,Mathf.Ceil(_rulesText.preferredHeight)+2);
            }
            float content=_rulesText.rectTransform.rect.height;
            float h=Mathf.Clamp(content+3f,27f,Mathf.Min(146f,_safeRoot.rect.height/unit*.27f));
            _detailViewport.sizeDelta=new Vector2(textWidth,h);
            float height=h+12f;
            LayoutAction(_trackAction,_trackCaption,activity?events.TracksAction:null,activity?events.TracksCaption:null,width,ref height);
            LayoutAction(_chestAction,_chestCaption,activity?events.ChestAction:null,activity?events.ChestCaption:null,width,ref height);
            SetDockRect(_zoneDetails,origin,new Vector2(width,height),unit);
        }

        private static void LayoutAction(RectTransform target,Text label,Button action,string caption,float width,ref float height)
        {
            bool active=action!=null && action.gameObject.activeSelf;
            target.gameObject.SetActive(active);
            if(!active)return;
            target.anchoredPosition=new Vector2(-5,-height);
            target.sizeDelta=new Vector2(width-10,34);
            target.GetComponent<Button>().interactable=action.interactable;
            label.rectTransform.sizeDelta=new Vector2(width-18,34);
            label.text=caption;
            height+=38;
        }
    }

    // Small silhouettes remain legible with the bundled Cyrillic HUD font on WebGL.
    public sealed class RoaContextIcon : MaskableGraphic
    {
        public enum Shape { Swords, Shield, Bolt, Warning }
        private Shape _shape;
        public void SetSymbol(Shape shape,Color tint)
        {
            if(_shape!=shape){_shape=shape;SetVerticesDirty();}
            color=tint;
        }
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            float x=rectTransform.rect.xMin,y=rectTransform.rect.yMin;
            void Triangle(Vector2 a,Vector2 b,Vector2 c)
            {
                int n=mesh.currentVertCount;
                void V(Vector2 p)=>mesh.AddVert(new Vector3(x+p.x,y+p.y),color,Vector2.zero);
                V(a);V(b);V(c);mesh.AddTriangle(n,n+1,n+2);
            }
            void Stroke(Vector2 a,Vector2 b,float w)
            {
                Vector2 d=(b-a).normalized;
                Vector2 v=new Vector2(-d.y,d.x)*w*.5f;
                Triangle(a-v,a+v,b+v);Triangle(a-v,b+v,b-v);
            }
            if(_shape==Shape.Swords)
            {
                Stroke(new Vector2(1,1),new Vector2(12,12),1.9f);Stroke(new Vector2(13,1),new Vector2(2,12),1.9f);
                Stroke(new Vector2(1,5),new Vector2(5,1),1.5f);Stroke(new Vector2(9,1),new Vector2(13,5),1.5f);
            }
            else if(_shape==Shape.Shield)
            {
                Vector2 a=new Vector2(1,12), b=new Vector2(13,12), c=new Vector2(12,6), d=new Vector2(7,1), e=new Vector2(2,6);
                Stroke(a,b,1.7f);Stroke(b,c,1.7f);Stroke(c,d,1.7f);Stroke(d,e,1.7f);Stroke(e,a,1.7f);
            }
            else if(_shape==Shape.Bolt)
            {
                Triangle(new Vector2(9,14),new Vector2(2,6),new Vector2(8,6));
                Triangle(new Vector2(6,9),new Vector2(12,9),new Vector2(4,0));
            }
            else
            {
                Vector2 a=new Vector2(7,13),b=new Vector2(1,2),c=new Vector2(13,2);
                Stroke(a,b,1.5f);Stroke(b,c,1.5f);Stroke(c,a,1.5f);Stroke(new Vector2(7,5),new Vector2(7,9),1.6f);
            }
        }
    }
}
