using System;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaContextHudProbe
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        [MenuItem("Realm of Ashes/Verify minimap status controls")]
        public static void Run()
        {
            RoaRadiationStormProbe.Run();
            RoaPipboyQuestSurfacesProbe.Run();
            var host = new GameObject("ContextHudProbe");
            try
            {
                var socket=host.AddComponent<RoaSocketClient>();
                var session=new JoinAck { RoomId="coreLabCircuit",LocationId="coreLabCircuit" };
                typeof(RoaSocketClient).GetProperty("Session").SetValue(socket,session);
                typeof(RoaSocketClient).GetProperty("Phase").SetValue(socket,RoaSocketClient.ConnectionPhase.Joined);
                var events=host.AddComponent<RoaWorldEventsPresentation>();
                events.Configure(socket);
                var map=host.AddComponent<RoaMinimap>();
                map.WorldEvents=events;
                var hud=host.AddComponent<RoaHud>();
                typeof(RoaHud).GetField("_pvpMode",Private).SetValue(hud,"pvpBlack");
                var view=host.AddComponent<RoaHudCanvas>();
                var canvas=new GameObject("Canvas",typeof(RectTransform),typeof(Canvas)).GetComponent<Canvas>();
                canvas.transform.SetParent(host.transform,false);
                var safe=new GameObject("Safe",typeof(RectTransform)).GetComponent<RectTransform>();
                safe.SetParent(canvas.transform,false);safe.sizeDelta=new Vector2(844,390);
                var mapFace=new GameObject("Minimap",typeof(RectTransform)).GetComponent<RectTransform>();
                mapFace.SetParent(safe,false);mapFace.anchorMin=mapFace.anchorMax=mapFace.pivot=Vector2.one;
                mapFace.sizeDelta=new Vector2(100,90);mapFace.anchoredPosition=new Vector2(-10,-10);
                void Bind(string name,object value)=>typeof(RoaHudCanvas).GetField(name,Private).SetValue(view,value);
                void Invoke(string name,params object[] args)=>typeof(RoaHudCanvas).GetMethod(name,Private).Invoke(view,args);
                Bind("_canvas",canvas);Bind("_safeRoot",safe);Bind("_mapPanel",mapFace.gameObject);
                Bind("_minimap",map);Bind("_hud",hud);
                Invoke("BuildTouchJournal");Invoke("BuildPvpStatus");
                var hall=JObject.Parse("{'locationId':'coreLabCircuit','roomId':'coreLabCircuit','meterLabel':'Перегрузка','meter':0.51,'nodes':[]}");
                void Present(JObject payload)=>typeof(RoaWorldEventsPresentation).GetMethod("ApplyLabHall",Private).Invoke(events,new object[]{payload});
                Present(hall);
                float now=100f;
                void Draw()=>Invoke("RefreshContextDock",true,now);
                bool On(string name)=>safe.Find(name).gameObject.activeSelf;
                void Click(string name)=>safe.Find(name).GetComponent<Button>().onClick.Invoke();
                void Check(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);}
                Draw();
                Check(On("ZoneDetails") && On("PvpStatus") && On("ZoneActivity"),"Missing arrival details or either status");
                var rules=safe.Find("ZoneDetails/Viewport/ZoneRulesText").GetComponent<Text>();
                Check(rules.text==RoaHudCanvas.ZoneModeBannerText("pvpBlack"),"Wrong loss rule");
                Check(safe.Find("ZoneActivity/Face/ActivitySummary").GetComponent<Text>().text.Contains("51%"),"Meter label incorrect");
                now+=4.6f;Draw();Check(!On("ZoneDetails"),"Arrival notice persisted");
                Click("ZoneActivity");Draw();
                Check(On("ZoneDetails") && rules.text.Contains("распределительного щита"),"Activity button did not open its instructions");
                Click("ZoneActivity");Draw();Check(!On("ZoneDetails"),"Repeat click did not collapse details");
                Click("PvpStatus");Draw();Check(rules.text==RoaHudCanvas.ZoneModeBannerText("pvpBlack"),"Badge did not reopen rules");
                hall["telegraph"]=true;hall["hazardName"]="Разряд";Present(hall);Draw();
                Check(!On("ZoneDetails") && safe.Find("ZoneActivity/Face/ActivitySummary").GetComponent<Text>().text.Contains("Разряд"),"Hazard lost priority");
                typeof(RoaHud).GetField("_pvpMode",Private).SetValue(hud,"pve");
                session.RoomId="personalBase";session.WorldState=null;
                typeof(RoaWorldEventsPresentation).GetMethod("ApplyJoinedWorldState",Private).Invoke(events,null);
                Draw();
                Check(!On("ZoneActivity") && safe.Find("PvpStatus/Face/Mode").GetComponent<Text>().text=="PvE","Previous room leaked into PvE");
                Invoke("RefreshContextDock",false,now);
                Check(!On("PvpStatus")&&!On("TouchJournal")&&!On("ZoneDetails"),"Controls stayed on modal screen");
                Debug.Log("[CONTEXT HUD] PASS: room rules, live meter, toggle, warning, PvE transfer and modal visibility.");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }
    }
}
