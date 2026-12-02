#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNpcPresentationProbe
    {
        const string Folder="D:/FOnline-work-runtime/stvor-npc-presentation";
        /// <summary>Observe actual full-bootstrap actors; no stand-ins, equipment overrides or visibility changes.</summary>
        public static async Task MeasureRuntime(RoaGameBootstrap game,JObject parentReport,string[] onlyNpcIds=null,bool requireVisible=false)
        {
            Directory.CreateDirectory(Folder);var logs=new JArray();var result=new JObject{{"status","RUNNING"},{"source","actual RoaGameBootstrap/RoaEnemies actors"}};
            Application.LogCallback capture=(message,stack,type)=>{if(type==LogType.Error||type==LogType.Exception||message.Contains("[ROA]")&&(message.Contains("экипировк")||message.Contains("оружи")||message.Contains("Модель")))logs.Add(new JObject{{"type",type.ToString()},{"message",message},{"stack",stack}});};Application.logMessageReceived+=capture;
            try
            {
                var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var rows=city["objects"].OfType<JObject>().Where(r=>r["entity"]?.Value<string>("kind")=="npc"&&(onlyNpcIds==null||onlyNpcIds.Contains(r.Value<string>("id")))).ToArray();
                var dictionary=(IDictionary)typeof(RoaEnemies).GetField("_enemies",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(game.Enemies);
                object Field(object actor,string name)=>actor.GetType().GetField(name).GetValue(actor);
                JObject Snapshot(object actor)=>(JObject)Field(actor,"Snapshot");
                bool Loaded(RoaCharacterView view,JObject snapshot)
                {
                    if(view==null||!view.Ready||view.PendingEquipmentVisuals)return false;var equipment=snapshot["equipment"] as JObject??new JObject();
                    foreach(string slot in new[]{"armor","helmet","boots","backpack"}){string id=equipment.Value<string>(slot)??"";if(!string.IsNullOrEmpty(id)&&!view.HasLoadedEquipment(slot,id))return false;}
                    string weapon=equipment.Value<string>("weapon")??snapshot.Value<string>("weapon")??"fists";return string.IsNullOrEmpty(weapon)||weapon=="fists"||view.WeaponReady;
                }
                double deadline=Time.realtimeSinceStartupAsDouble+60;bool ready=false;
                while(Time.realtimeSinceStartupAsDouble<deadline)
                {
                    var values=dictionary.Values.Cast<object>().ToArray();ready=rows.All(row=>values.Any(a=>Snapshot(a).Value<string>("name")==row.Value<string>("name")&&Loaded(Field(a,"CharacterView") as RoaCharacterView,Snapshot(a))));if(ready)break;await Task.Delay(100);
                }
                // Let the ordinary LateUpdate publish native outfit layers. Do not repair or force a pose in this observer.
                await Task.Delay(150);var measured=new JArray();var failures=new JArray();foreach(var row in rows)
                {
                    var actor=dictionary.Values.Cast<object>().SingleOrDefault(a=>Snapshot(a).Value<string>("name")==row.Value<string>("name"));if(actor==null){failures.Add("Missing actor "+row["id"]);continue;}var snapshot=Snapshot(actor);var view=Field(actor,"CharacterView") as RoaCharacterView;var skin=view?.GetComponent<RoaApocalypseCharacterSkin>();var equipment=snapshot["equipment"] as JObject??new JObject();
                    string expectedBody=RoaCharacterView.ModelKey(snapshot["appearance"] as JObject);var expectedPrefab=RoaApocalypseModels.Character(expectedBody);var visible=skin?.PhysicalRigRoot;var body=visible==null?null:visible.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r=>r.name==expectedPrefab?.name&&r.gameObject.activeInHierarchy);var details=new JObject();
                    foreach(string slot in new[]{"armor","helmet","boots","backpack"}){string item=equipment.Value<string>(slot)??"";bool loaded=string.IsNullOrEmpty(item)||view!=null&&view.HasLoadedEquipment(slot,item);details[slot]=new JObject{{"id",item},{"loaded",loaded}};if(!loaded)failures.Add(row["id"]+" missing equipment "+slot+":"+item);}
                    var gate=Field(actor,"Gate") as RoaVisibilityGate;bool shown=gate?.IsVisible!=false;
                    if(requireVisible&&!shown)failures.Add(row["id"]+" normal fog gate is not visible");
                    string authoredSex=row["entity"]?["appearance"]?.Value<string>("sex");if(!string.IsNullOrEmpty(authoredSex)&&snapshot["appearance"]?.Value<string>("sex")!=authoredSex)failures.Add(row["id"]+" snapshot lost authoritative sex "+authoredSex);
                    bool nativeScale=visible!=null&&expectedPrefab!=null&&Vector3.Distance(visible.lossyScale,expectedPrefab.transform.localScale)<.0001f;
                    if(view==null||!view.Ready||view.BodyKey!=expectedBody||body==null||!nativeScale)failures.Add(row["id"]+" missing/wrong native body "+expectedBody);
                    if(shown&&body!=null&&!body.enabled)failures.Add(row["id"]+" native body hidden inside visible actor");
                    string weapon=equipment.Value<string>("weapon")??snapshot.Value<string>("weapon")??"fists";if(!string.IsNullOrEmpty(weapon)&&weapon!="fists"&&(view==null||!view.WeaponReady||view.WeaponId!=weapon))failures.Add(row["id"]+" missing held weapon "+weapon);
                    if(shown&&weapon!="fists"&&view?.HeldWeapon?.DeathDropVisual is Transform held&&!held.GetComponentsInChildren<Renderer>(true).Any(r=>r.enabled&&r.gameObject.activeInHierarchy))failures.Add(row["id"]+" mounted weapon has no visible renderer");
                    foreach(string slot in new[]{"armor","boots"}){string item=equipment.Value<string>(slot)??"";string active=slot=="armor"?skin?.ActiveArmorId:skin?.ActiveFootwearId;if(!string.IsNullOrEmpty(item)&&active!=RoaItemData.VisualId(item))failures.Add(row["id"]+" loaded item lacks visible native layer "+slot+":"+item);}
                    if(shown&&skin!=null&&!string.IsNullOrEmpty(equipment.Value<string>("armor"))&&!skin.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r=>r.gameObject.name.StartsWith("PolygonApocalypse_Armor:",StringComparison.Ordinal)&&r.enabled&&r.gameObject.activeInHierarchy))failures.Add(row["id"]+" native armor renderer is hidden");
                    var renderers=new JArray(view==null?Enumerable.Empty<JObject>():view.GetComponentsInChildren<Renderer>(true).Where(r=>r.gameObject.activeInHierarchy).Select(r=>new JObject{{"name",r.name},{"enabled",r.enabled},{"parent",r.transform.parent?.name}}));
                    measured.Add(new JObject{{"id",row["id"]},{"serverId",snapshot["id"]},{"appearance",snapshot["appearance"]?.DeepClone()},{"bodyKey",view?.BodyKey},{"expectedBody",expectedBody},{"nativeBody",body?.name},{"nativeScalePreserved",nativeScale},{"ready",view?.Ready},{"pending",view?.PendingEquipmentVisuals},{"weaponId",view?.WeaponId},{"expectedWeapon",weapon},{"weaponReady",view?.WeaponReady},{"equipment",details},{"activeArmorId",skin?.ActiveArmorId},{"activeFootwearId",skin?.ActiveFootwearId},{"fogVisible",gate?.IsVisible},{"activeRenderers",renderers}});
                }
                result["status"]=failures.Count==0?"PASS":"FAIL";result["actors"]=measured;result["failures"]=failures;result["loadWaitCompleted"]=ready;result["logs"]=logs;parentReport["npcPresentation"]=result;File.WriteAllText(Folder+(onlyNpcIds==null?"/runtime.json":"/runtime-"+onlyNpcIds.Single()+".json"),result.ToString());if(failures.Count>0)throw new InvalidOperationException("Actual NPC presentation: "+failures.ToString());
            }
            finally{Application.logMessageReceived-=capture;}
        }
        [MenuItem("Realm of Ashes/Stvor/Measure authoritative NPC presentation (read only)")]
        public static async void RunMenu()
        {
            GameObject holder=null;Directory.CreateDirectory(Folder);var report=new JObject{{"status","RUNNING"}};File.WriteAllText(Folder+"/native.json",report.ToString());
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("NPC diagnostic requires edit mode");
                var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));var packet=JObject.Parse(File.ReadAllText(Folder+"/server-snapshot.json"));
                var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/sluiceCity.json"))));var authored=city["objects"].OfType<JObject>().Where(o=>o["entity"]?.Value<string>("kind")=="npc").ToArray();var names=authored.Select(r=>r.Value<string>("name")).ToHashSet();var rows=packet["enemies"].OfType<JObject>().Where(r=>names.Contains(r.Value<string>("name"))).ToArray();
                if(rows.Length!=authored.Length)throw new InvalidOperationException("Captured NPC composition differs from authored city");
                holder=new GameObject("NPC presentation diagnostic"){hideFlags=HideFlags.HideAndDontSave};var enemies=holder.AddComponent<RoaEnemies>();enemies.enabled=false;enemies.BaseUrl=fixture.Value<string>("baseUrl");foreach(var row in rows)enemies.ApplyPublicEnemy(row);
                double until=EditorApplication.timeSinceStartup+90;while(EditorApplication.timeSinceStartup<until)
                {var views=holder.GetComponentsInChildren<RoaCharacterView>(true);if(views.Length==rows.Length&&views.All(v=>v.Ready&&!v.PendingEquipmentVisuals))break;await Task.Delay(100);}
                var results=new JArray();foreach(var view in holder.GetComponentsInChildren<RoaCharacterView>(true))
                {
                    var actor=rows.Single(r=>view.transform.parent.name=="Enemy:"+r.Value<string>("name"));var equipment=actor["equipment"] as JObject??new JObject();var skin=view.GetComponent<RoaApocalypseCharacterSkin>();skin?.SyncPose();
                    var gate=view.GetComponentInParent<RoaVisibilityGate>();gate.SetVisible(false);gate.Invalidate();gate.SetVisible(true);skin?.SyncPose();
                    var loaded=new JObject();foreach(string slot in new[]{"armor","helmet","boots","backpack"}){string item=equipment.Value<string>(slot)??"";loaded[slot]=new JObject{{"id",item},{"loaded",string.IsNullOrEmpty(item)||view.HasLoadedEquipment(slot,item)}};}
                    results.Add(new JObject{{"name",actor["name"]},{"appearance",actor["appearance"]?.DeepClone()},{"bodyKey",view.BodyKey},{"ready",view.Ready},{"pending",view.PendingEquipmentVisuals},{"weaponId",view.WeaponId},{"weaponReady",view.WeaponReady},{"equipment",loaded},{"visibleArmorId",skin?.ActiveArmorId},{"visibleFootwearId",skin?.ActiveFootwearId},{"renderers",new JArray(view.GetComponentsInChildren<Renderer>(true).Select(r=>new JObject{{"name",r.name},{"enabled",r.enabled},{"active",r.gameObject.activeInHierarchy},{"parent",r.transform.parent?.name}}))}});
                }
                report["actors"]=results;report["status"]="MEASURED_READ_ONLY";File.WriteAllText(Folder+"/native.json",report.ToString());Debug.Log("[NPC PRESENTATION] Measured "+results.Count+" actual server actors; no city or scene writes");
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();File.WriteAllText(Folder+"/native.json",report.ToString());Debug.LogException(error);}
            finally{if(holder!=null)Object.DestroyImmediate(holder);}
        }
    }
}
#endif
