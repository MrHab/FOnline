#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        static readonly string[] Env={"ROA_UNITY_AUTOMATION","ROA_UNITY_BASE_URL","ROA_UNITY_LOGIN","ROA_UNITY_PASSWORD"};
        static string[] oldEnv;static bool oldOptions;static EnterPlayModeOptions oldMode;static SceneAsset oldStart;
        static JArray copies;
        static JArray acceptedWalks;
        static JArray hudCaptures;
        static JArray photoPlayerPositions;
        const string BankBatchKey="Roa.StvorBank.Batch";
        [InitializeOnLoadMethod]
        static void ResumeBankBatch()
        {
            if(!SessionState.GetBool(BankBatchKey,false))return;
            EditorApplication.playModeStateChanged-=BankBatchChanged;
            EditorApplication.playModeStateChanged+=BankBatchChanged;
        }
        // Use -batchmode -executeMethod without -quit or -nographics.
        public static void RunBankBatch()
        {
            try{
                Need(Application.isBatchMode,"RunBankBatch requires a separate batch Editor");
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Unsaved scene prevents bank batch");
                EditorSceneManager.OpenScene(CityScene,OpenSceneMode.Single);
                SessionState.SetBool(BankBatchKey,true);ResumeBankBatch();CheckBank();
            }catch(Exception error){FailBankBatch(error);}
        }
        static void BankBatchChanged(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredEditMode||!SessionState.GetBool(BankBatchKey,false))return;
            EditorApplication.playModeStateChanged-=BankBatchChanged;
            EditorApplication.delayCall+=FinishBankBatch;
        }
        static void FinishBankBatch()
        {
            try{
                RestoreSavedBankBatchScene();
                VerifyBankRestoration();
                var report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
                SessionState.SetBool(BankBatchKey,false);
                bool passed=report.Value<string>("status")=="PASS";
                Debug.Log("[STVOR BANK BATCH] "+(passed?"PASS":"FAIL")+" "+Work+"/runtime.json");
                EditorApplication.Exit(passed?0:1);
            }catch(Exception error){FailBankBatch(error);}
        }
        static void RestoreSavedBankBatchScene()
        {
            Need(Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode,"Restore only the owned batch Editor");
            var report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
            foreach(var copy in report["copies"].OfType<JObject>())Need(!copy.Value<bool>("dirty")&&Hash(copy.Value<string>("path"))==copy.Value<string>("savedHash"),"Saved bank batch scene changed");
            EditorSceneManager.OpenScene(CityScene,OpenSceneMode.Single);
        }
        public static void AcceptCompletedBankBatch()
        {
            var report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
            Need(report["error"]==null&&new[]{"normalEntrance","storageOpenedByDoor","uiDepositWithdraw","normalReturn"}.All(k=>report.Value<bool>(k)),"Bank gameplay verification incomplete");
            RestoreSavedBankBatchScene();report.Remove("batchError");report["batchSceneReloaded"]=true;report["status"]="PASS_RUNTIME_RESTORE_PENDING";
            File.WriteAllText(Work+"/runtime.json",report.ToString());VerifyBankRestoration();
        }
        static void FailBankBatch(Exception error)
        {
            SessionState.SetBool(BankBatchKey,false);EditorApplication.playModeStateChanged-=BankBatchChanged;
            Directory.CreateDirectory(Work);
            var report=new JObject();
            if(File.Exists(Work+"/runtime.json"))try{report=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));}catch{ }
            report["status"]="FAIL";report["batchError"]=error.ToString();File.WriteAllText(Work+"/runtime.json",report.ToString());
            Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);
        }
        static string Hash(string file){using var h=SHA256.Create();return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(file))).Replace("-","");}
        [MenuItem("Realm of Ashes/Stvor/Check bank in game (preserve scene)")]
        public static void CheckBank()
        {
            // Validate before changing editor options or registering Play callbacks.
            // A rejected ExitingEditMode transition need not emit EnteredEditMode,
            // so the batch completion callback cannot report that failure itself.
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
            RoaPreparedSettlementGroundBaker.ValidateFresh();
            RoaWorldMapStaticOverlayAuthoring.ValidateFresh();
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");Directory.CreateDirectory(Work);acceptedWalks=new JArray();if(File.Exists(Work+"/runtime.json")){var previous=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));if(previous["copies"]?.First?.Value<string>("savedHash")==Hash(CityScene)){acceptedWalks=(JArray)(previous["walks"]?.DeepClone()??new JArray());File.WriteAllText(Work+"/previous-runtime.json",previous.ToString());}}var fixture=JObject.Parse(File.ReadAllText("Library/StvorPopulationProbe/server.json"));copies=new JArray();string folder=Work+"/before-play-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");Directory.CreateDirectory(folder);
            for(int i=0;i<SceneManager.sceneCount;i++){var s=SceneManager.GetSceneAt(i);Need(!string.IsNullOrEmpty(s.path),"Untitled scene");string copy=folder+"/scene-"+i+".unity";Need(EditorSceneManager.SaveScene(s,copy,true),"Cannot preserve editor scene");copies.Add(new JObject{["path"]=s.path,["copy"]=copy,["dirty"]=s.isDirty,["copyHash"]=Hash(copy),["savedHash"]=Hash(s.path)});}
            oldEnv=Env.Select(Environment.GetEnvironmentVariable).ToArray();var values=new[]{"1",fixture.Value<string>("baseUrl"),fixture.Value<string>("login"),fixture.Value<string>("password")};for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],values[i]);oldOptions=EditorSettings.enterPlayModeOptionsEnabled;oldMode=EditorSettings.enterPlayModeOptions;oldStart=EditorSceneManager.playModeStartScene;
            EditorSettings.enterPlayModeOptionsEnabled=true;EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Wasteland.unity");EditorApplication.playModeStateChanged+=BankPlay;File.WriteAllText(Work+"/runtime.json",new JObject{["status"]="STARTING"}.ToString());EditorApplication.EnterPlaymode();
        }
        static async void BankPlay(PlayModeStateChange state)
        {
            if(state!=PlayModeStateChange.EnteredPlayMode)return;EditorApplication.playModeStateChanged-=BankPlay;var report=new JObject{["status"]="RUNNING",["copies"]=copies};
            try{await RoaStvorPopulationProbe.Wait(()=>RoaGameBootstrap.Active?.InGame==true&&!RoaGameBootstrap.Active.LoadingVisible,"Fixture login failed",150);var player=RoaGameBootstrap.Active.Interaction.Player;bool input=player.InputEnabled;player.InputEnabled=false;try{await AuditBank(RoaGameBootstrap.Active,report);}finally{player.InputEnabled=input;}report["status"]="PASS_RUNTIME_RESTORE_PENDING";}
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally{File.WriteAllText(Work+"/runtime.json",report.ToString());for(int i=0;i<Env.Length;i++)Environment.SetEnvironmentVariable(Env[i],oldEnv[i]);EditorSettings.enterPlayModeOptionsEnabled=oldOptions;EditorSettings.enterPlayModeOptions=oldMode;EditorSceneManager.playModeStartScene=oldStart;EditorApplication.isPlaying=false;}
        }
        [MenuItem("Realm of Ashes/Stvor/Verify bank test restoration (copy only)")]
        public static void VerifyBankRestoration()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Wait for edit mode");var r=JObject.Parse(File.ReadAllText(Work+"/runtime.json"));
            foreach(var c in r["copies"].OfType<JObject>()){var s=SceneManager.GetSceneByPath(c.Value<string>("path"));Need(s.isLoaded&&s.isDirty==c.Value<bool>("dirty"),"Editor scene state changed");string after=c.Value<string>("copy")+".verified.unity";Need(EditorSceneManager.SaveScene(s,after,true),"Cannot verify editor copy");Need(Hash(after)==c.Value<string>("copyHash")&&Hash(s.path)==c.Value<string>("savedHash"),"Editor content changed");}
            r["editorStatePreserved"]=true;if(r.Value<string>("status")=="PASS_RUNTIME_RESTORE_PENDING")r["status"]="PASS";File.WriteAllText(Work+"/runtime.json",r.ToString());
        }
        static async Task Travel(RoaGameBootstrap g,string to,float x,float z){var rootField=typeof(RoaLocationLoader).GetField("_currentRoot",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);var oldRoot=rootField.GetValue(g.Loader);var ack=await RoaStvorPopulationProbe.Ack(g,"qaTravel",("to",to),("x",x),("z",z));RoaStvorPopulationProbe.Ok(ack,"Position bank review");var actual=new Vector2(ack.Value<float>("x"),ack.Value<float>("z"));await RoaStvorPopulationProbe.Wait(()=>!ReferenceEquals(rootField.GetValue(g.Loader),oldRoot)&&g.InGame&&!g.Loader.IsLoading&&!g.LoadingVisible&&g.Loader.Current?.Id==to&&Vector2.Distance(new Vector2(g.Interaction.Player.transform.position.x,g.Interaction.Player.transform.position.z),actual)<=RoaPlayerController.SafeSpawnSearchRadius+.1f,"Bank positioning failed: "+actual,60);await RoaStvorPopulationProbe.Approach(g,new Vector2(x,z));}
        static async Task NormalTransition(RoaGameBootstrap g,string target){g.Interaction.TriggerInteract();var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;File.WriteAllText(Work+"/transition-progress.json",new JObject{["target"]=target,["player"]=V(g.Interaction.Player.transform.position),["candidate"]=g.Interaction.GetType().GetField("_candidateKind",flags).GetValue(g.Interaction).ToString()}.ToString());await RoaStvorPopulationProbe.Wait(()=>g.InGame&&!g.LoadingVisible&&g.Loader.Current?.Id==target,"Normal door interaction failed: "+target,60);await Task.Delay(400);}
        static async Task AuditBank(RoaGameBootstrap g,JObject report)
        {
            g.WorldOverview?.StopAllCoroutines();g.MenuOpenTutorial(false);g.MenuOpenGameMenu(false);var walks=acceptedWalks??new JArray();report["walks"]=walks;
            hudCaptures=new JArray();report["hudCaptures"]=hudCaptures;
            photoPlayerPositions=new JArray();report["photoPlayerPositions"]=photoPlayerPositions;
            await Travel(g,"sluiceCity",-29,31);
            if(Environment.GetEnvironmentVariable("ROA_STREET_DUST_COVER_REVIEW")=="1"){await StreetDustCoverReview(g);report["streetDustCoverOnly"]=true;return;}
            if(Environment.GetEnvironmentVariable("ROA_STREET_AIR_DETAIL")=="1"){await StreetAirDetails(g);report["streetAirDetailsOnly"]=true;return;}
            report["entranceMarker"]=AuditPortal(g,"stvor_bank_entry");
            await BankPhoto(g,"entrance",new Vector3(-28.75f,1.7f,33.75f),15,0,48);
            if(Environment.GetEnvironmentVariable("ROA_BANK_ENTRANCE_REVIEW")=="1")await EntranceShellPhotos(g);
            if(Environment.GetEnvironmentVariable("ROA_STREET_FINISH_REVIEW")=="1")await StreetPhotos(g);
            if(Environment.GetEnvironmentVariable("ROA_STREET_ATMOSPHERE_REVIEW")=="1")await AtmospherePhotos(g);
            async Task Walk(string id,List<Vector2> path,RoaSectorSurface.Profile p){var body=g.PlayerView.GetComponentInParent<RoaPlayerController>();var cc=body.GetComponent<CharacterController>();bool active=body.enabled,colliding=cc.enabled;try{body.enabled=false;cc.enabled=false;var w=await RoaCityInteractionProbe.WalkRoundTripAsync(p,id,path);walks.Add(new JObject{["id"]=id,["outwardSteps"]=w.outwardSteps,["returnSteps"]=w.returnSteps,["maximumFootGap"]=w.maximumFootGap,["maximumUpwardStep"]=w.maximumUpwardStep});}finally{body.enabled=active;cc.enabled=colliding;}}
            if(!walks.OfType<JObject>().Any(w=>w.Value<string>("id")=="city-bank-approach"))await Walk("city-bank-approach",new List<Vector2>{new Vector2(-29,28),new Vector2(-29,31)},RoaSectorSurface.Find("sluiceCity"));
            await NormalTransition(g,"stvorBank");report["normalEntrance"]=true;report["exitMarker"]=AuditPortal(g,"stvor_bank_exit");Need(g.Loader.TryGetObjectRoot("stvor_bank_vault",out var door)&&door!=null,"Saved vault not loaded");Need(g.Loader.Current.Objects.Count(o=>o.Interactive?.Value<string>("role")=="storage")==1,"Duplicate/missing vault storage target");await RoaStvorPopulationProbe.Wait(()=>g.GetComponent<RoaWeather>().Target.Sheltered,"Bank weather not sheltered",10);report["sheltered"]=true;
            report["opticalLighting"]=RoaBankOpticalLighting.AssertRuntime(door.GetComponentInParent<RoaUnityLocationScene>());
            if(!walks.OfType<JObject>().Any(w=>w.Value<string>("id")=="bank-vault-and-return"))await Walk("bank-vault-and-return",new List<Vector2>{new Vector2(0,-6),new Vector2(0,6)},null);
            var vaultCollision=door.GetComponentsInChildren<BoxCollider>(true).Single(c=>c.name=="Vault door collision");
            var gear=door.GetComponentsInChildren<Renderer>(true).Single(r=>r.name=="Bevelled toothed door");
            Need(Mathf.Abs(gear.bounds.center.y-RoaStvorReferenceFinish.VaultCenterY)<.01f
                && gear.bounds.min.y>.1f && gear.bounds.min.y<.3f,"Vault door is floating above the reference clearance");
            Need(Mathf.Abs(vaultCollision.bounds.center.y-gear.bounds.center.y)<.01f
                && Mathf.Abs(vaultCollision.size.y-3.46f)<.01f,"Vault collider does not follow the lowered door");
            report["vaultPlacement"]=new JObject { ["centerY"]=gear.bounds.center.y,["clearance"]=gear.bounds.min.y,["colliderAligned"]=true };
            report["furniturePlacement"]=RoaStvorBankReferenceLayout.Audit(door.GetComponentInParent<RoaUnityLocationScene>(),g.Loader.Current.Objects);
            await Travel(g,"stvorBank",0,3.8f);await BankPhoto(g,"hall",new Vector3(0,1.7f,2.5f),26,0,53);
            await Travel(g,"stvorBank",0,6);await BankPhoto(g,"vault",new Vector3(0,RoaStvorReferenceFinish.VaultCenterY,9.2f),11,0,18);
            g.Interaction.TriggerInteract();var diagnosticFlags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;var interactionType=g.Interaction.GetType();report["vaultInteraction"]=new JObject{["player"]=V(g.Interaction.Player.transform.position),["candidateKind"]=interactionType.GetField("_candidateKind",diagnosticFlags).GetValue(g.Interaction).ToString(),["candidate"]=(JToken)interactionType.GetField("_candidate",diagnosticFlags).GetValue(g.Interaction),["panel"]=interactionType.GetField("_panel",diagnosticFlags).GetValue(g.Interaction).ToString(),["location"]=g.Loader.Current.Id};await RoaStvorPopulationProbe.Wait(()=>g.Interaction.StorageOpen,"Vault did not open actual storage UI",10);report["storageOpenedByDoor"]=true;
            int Q(JArray rows)=>rows?.OfType<JObject>().Where(r=>r.Value<string>("id")=="culinaryHerbs").Sum(r=>r.Value<int>("qty"))??0;int before=Q(g.Interaction.StorageRows);g.Interaction.StorageDeposit("culinaryHerbs",1);await RoaStvorPopulationProbe.Wait(()=>Q(g.Interaction.StorageRows)==before+1,"Actual UI deposit failed",12);g.Interaction.StorageWithdraw("culinaryHerbs",1);await RoaStvorPopulationProbe.Wait(()=>Q(g.Interaction.StorageRows)==before,"Actual UI withdrawal failed",12);report["uiDepositWithdraw"]=true;
            await AuditStorageRefresh(g,report);
            await BankPhoto(g,"storage-ui",new Vector3(0,3,9.2f),13,0,25);g.Interaction.LootClose();await Travel(g,"stvorBank",0,-8);await NormalTransition(g,"sluiceCity");report["normalReturn"]=true;
            await AuditBankPipboyLocation(g,report);Need(!g.Interaction.StorageOpen,"Bank UI remained open after exit");report["photos"]=new JArray("entrance-desktop.png","entrance-mobile.png","hall-desktop.png","hall-mobile.png","vault-desktop.png","vault-mobile.png","storage-ui-desktop.png","storage-ui-mobile.png");
        }
        static async Task AuditStorageRefresh(RoaGameBootstrap game,JObject report)
        {
            var storage=game.GetComponent<RoaStorageCanvas>();
            await RoaStvorPopulationProbe.Wait(()=>storage!=null&&storage.IsOpen,"Storage window did not build",10);
            await Task.Delay(750);
            var root=storage.transform.Find("StorageCanvas/StorageWindow");
            var grids=new[]{root.Find("Backpack/Viewport/Grid"),root.Find("Box/Viewport/Grid")};
            GameObject[] Cards()=>grids.SelectMany(grid=>grid.Cast<Transform>()).Where(t=>t.gameObject.activeSelf).Select(t=>t.gameObject).ToArray();
            var before=Cards();Need(before.Length==40,"Expected two populated storage grids");
            var herb=grids[0].Find("Item:culinaryHerbs").gameObject;
            var events=UnityEngine.EventSystems.EventSystem.current;
            events.SetSelectedGameObject(herb);
            var pointer=new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
            UnityEngine.EventSystems.ExecuteEvents.Execute(herb,pointer,UnityEngine.EventSystems.ExecuteEvents.pointerEnterHandler);
            await Task.Delay(1050);
            var after=Cards();int retained=before.Count(card=>card!=null&&after.Contains(card));
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var popup=RoaItemPopups.Instance;
            bool hoverRetained=popup!=null&&ReferenceEquals(typeof(RoaItemPopups).GetField("_hoverSource",flags).GetValue(popup),herb);
            bool selectionRetained=events.currentSelectedGameObject==herb;
            popup?.Hide();
            var sample=new JObject{["cardsBefore"]=before.Length,["retainedAfterIdle"]=retained,["idleMilliseconds"]=1050,["hoverRetained"]=hoverRetained,["selectionRetained"]=selectionRetained};
            report["storageRefresh"]=sample;
            var refresh=typeof(RoaStorageCanvas).GetMethod("Refresh",flags);
            var timings=new List<double>();var allocations=new List<long>();bool enabled=storage.enabled;
            try{
                storage.enabled=false;
                long check=GC.GetAllocatedBytesForCurrentThread();var allocationCheck=new byte[1024];bool allocationAvailable=GC.GetAllocatedBytesForCurrentThread()>check;GC.KeepAlive(allocationCheck);
                sample["allocationCounterAvailable"]=allocationAvailable;
                for(int i=0;i<12;i++){
                    await Task.Delay(40);
                    long allocated=GC.GetAllocatedBytesForCurrentThread(),start=System.Diagnostics.Stopwatch.GetTimestamp();
                    refresh.Invoke(storage,null);
                    double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000d/System.Diagnostics.Stopwatch.Frequency;
                    allocations.Add(GC.GetAllocatedBytesForCurrentThread()-allocated);timings.Add(ms);
                }
            }finally{storage.enabled=enabled;}
            sample["refreshCpuMilliseconds"]=new JArray(timings);sample["refreshAllocatedBytes"]=new JArray(allocations);
            sample["measurementScope"]="Synchronous Refresh invocation,12 samples; excludes deferred layout/render and unrelated frame work";
            File.WriteAllText(Work+"/storage-refresh.json",sample.ToString());
            Need(retained==before.Length&&hoverRetained&&selectionRetained,"Unchanged storage refresh destroys card identity, hover or selection");
            await AuditStorageControls(game,root,sample);
            events.SetSelectedGameObject(null);
            File.WriteAllText(Work+"/storage-refresh.json",sample.ToString());
        }
        static async Task AuditStorageControls(RoaGameBootstrap game,Transform root,JObject sample)
        {
            var events=UnityEngine.EventSystems.EventSystem.current;
            void Click(Transform target){
                var button=target?.GetComponent<UnityEngine.UI.Button>();Need(button!=null&&button.IsInteractable()&&target.gameObject.activeInHierarchy,"Unavailable storage control: "+target?.name);
                var pointer=new UnityEngine.EventSystems.PointerEventData(events){button=UnityEngine.EventSystems.PointerEventData.InputButton.Left};
                UnityEngine.EventSystems.ExecuteEvents.Execute(target.gameObject,pointer,UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            }
            Transform Grid(string column)=>root.Find(column+"/Viewport/Grid");
            Transform Item(string column)=>Grid(column).Find("Item:culinaryHerbs");
            var boot=Grid("Backpack").Find("Item:boots");
            var herb=Item("Backpack");var boxHerb=Item("Box");
            var scroll=root.Find("Backpack/Viewport").GetComponent<UnityEngine.UI.ScrollRect>();
            scroll.StopMovement();scroll.verticalNormalizedPosition=.5f;await Task.Delay(700);
            Need(Mathf.Abs(scroll.verticalNormalizedPosition-.5f)<.01f,"Storage refresh resets scroll position");
            sample["idleScrollRetained"]=true;scroll.verticalNormalizedPosition=1f;
            foreach(string column in new[]{"Backpack","Box"})Click(root.Find(column+"/Tabs/Tab:materials"));
            await Task.Delay(700);
            foreach(string column in new[]{"Backpack","Box"}){
                var active=Grid(column).Cast<Transform>().Where(t=>t.gameObject.activeSelf).ToArray();
                Need(active.Length==1&&active[0].name=="Item:culinaryHerbs","Storage category did not filter actual cards");
            }
            Need(Item("Backpack")==herb&&Item("Box")==boxHerb,"Filtering replaced retained material cards");
            foreach(string column in new[]{"Backpack","Box"})Click(root.Find(column+"/Tabs/Tab:all"));
            await Task.Delay(700);
            Need(Grid("Backpack").Find("Item:boots")==boot&&boot.gameObject.activeSelf,"Returning to all categories replaced or lost gear");
            var sort=root.Find("Backpack").GetComponentsInChildren<UnityEngine.UI.Button>().Single(b=>b.name.StartsWith("Btn:Сортировать"));
            Click(sort.transform);await Task.Delay(700);
            Need(sort.GetComponentInChildren<UnityEngine.UI.Text>().text.Contains("по весу"),"Storage sort control did not switch to weight");
            Need(Item("Backpack")==herb&&Grid("Backpack").Find("Item:boots")==boot,"Sort replaced unchanged item cards");
            Click(sort.transform);await Task.Delay(700);
            Need(sort.GetComponentInChildren<UnityEngine.UI.Text>().text.Contains("по типу"),"Storage sort control did not restore type order");
            int Qty(JArray rows)=>rows.OfType<JObject>().Where(r=>r.Value<string>("id")=="culinaryHerbs").Sum(r=>r.Value<int>("qty"));
            int bag=Qty(game.Interaction.InventoryRows),box=Qty(game.Interaction.StorageRows);
            Click(Item("Backpack"));Need(game.Interaction.QuantityOpen&&game.Interaction.QuantityMax==bag,"Storage card did not open current stack quantity");
            game.Interaction.QuantityValue=1;game.Interaction.QuantityConfirm();
            await RoaStvorPopulationProbe.Wait(()=>Qty(game.Interaction.InventoryRows)==bag-1&&Qty(game.Interaction.StorageRows)==box+1,"Card deposit did not reach authoritative state",12);
            await Task.Delay(700);
            Need(Grid("Backpack").Find("Item:boots")==boot,"A stack transfer replaced unrelated gear");
            Need(Item("Backpack").Find("Count").GetComponent<UnityEngine.UI.Text>().text==(bag-1).ToString(),"Deposited stack label stayed stale");
            Click(Item("Backpack"));Need(game.Interaction.QuantityMax==bag-1,"Retained storage button captured stale stack quantity");game.Interaction.QuantityCancel();
            Click(Item("Box"));Need(game.Interaction.QuantityOpen&&game.Interaction.QuantityMax==box+1,"Withdrawal card captured stale stack quantity");
            game.Interaction.QuantityValue=1;game.Interaction.QuantityConfirm();
            await RoaStvorPopulationProbe.Wait(()=>Qty(game.Interaction.InventoryRows)==bag&&Qty(game.Interaction.StorageRows)==box,"Card withdrawal did not restore authoritative quantities",12);
            await Task.Delay(700);
            Need(Item("Box").Find("Count").GetComponent<UnityEngine.UI.Text>().text==box.ToString(),"Withdrawn stack label stayed stale");
            sample["categoryControls"]=true;sample["sortControls"]=true;sample["cardQuantityDepositWithdraw"]=true;sample["unrelatedGearRetainedDuringTransfer"]=true;
            sample["inputScope"]="Unity pointer-click handlers and quantity API, not OS mouse/touch or browser input";
            await AuditStorageTouchControls(game,root,sample);
        }
        static async Task AuditStorageTouchControls(RoaGameBootstrap game,Transform root,JObject sample)
        {
            var events=UnityEngine.EventSystems.EventSystem.current;
            Need(events!=null&&game.MobileControls!=null,"Actual touch UI controls missing");
            var selected=events.currentSelectedGameObject;bool oldMobile=game.MobileControls.ForceVisible;
            var taps=new JArray();
            int Qty(JArray rows)=>rows.OfType<JObject>().Where(r=>r.Value<string>("id")=="culinaryHerbs").Sum(r=>r.Value<int>("qty"));
            int bag=Qty(game.Interaction.InventoryRows),box=Qty(game.Interaction.StorageRows);
            Need(bag>1&&box>0,"Touch quantity fixture requires populated herb stacks");
            void Tap(Transform target){
                Need(target!=null&&target.gameObject.activeInHierarchy,"Missing live touch target");
                var rect=target as RectTransform;Need(rect!=null,"Touch target needs actual rect");
                var point=HudScreenRect(rect).center;
                var pointer=new UnityEngine.EventSystems.PointerEventData(events){position=point,pressPosition=point,pointerId=7,button=UnityEngine.EventSystems.PointerEventData.InputButton.Left,eligibleForClick=true};
                var hits=new List<UnityEngine.EventSystems.RaycastResult>();events.RaycastAll(pointer,hits);
                Need(hits.Count>0,"Touch target did not receive a live EventSystem raycast: "+target.name);
                var handler=UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(hits[0].gameObject);
                Need(handler==target.gameObject,"Another UI intercepted the touch target: "+target.name+" / "+handler?.name);
                UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hits[0].gameObject,pointer,UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hits[0].gameObject,pointer,UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                var clicked=UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hits[0].gameObject,pointer,UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                Need(clicked==target.gameObject,"Touch handler identity changed");
                taps.Add(new JObject{["target"]=target.name,["x"]=point.x,["y"]=point.y,["raycastTop"]=hits[0].gameObject.name,["handler"]=clicked.name,["controlsEnabled"]=game.MobileControls.ControlsEnabled});
            }
            async Task AtTouchViewport(Action action)=>await RoaStvorPopulationProbe.Capture(game,1280,720,"storage-touch-step-mobile.png",true,Work,action);
            Transform Item(string column)=>root.Find(column+"/Viewport/Grid/Item:culinaryHerbs");
            Transform Q(string caption)=>game.GetComponent<RoaQuantityCanvas>().transform.Find("QuantityCanvas/QuantitySidePanel/Panel/Btn:"+caption);
            try{
                game.MobileControls.ForceVisible=true;
                await AtTouchViewport(()=>{Tap(root.Find("Backpack/Tabs/Tab:materials"));Tap(root.Find("Box/Tabs/Tab:materials"));});
                await Task.Delay(400);
                await AtTouchViewport(()=>Tap(Item("Backpack")));
                await RoaStvorPopulationProbe.Wait(()=>game.Interaction.QuantityOpen&&game.GetComponent<RoaQuantityCanvas>().IsOpen,"Touch stack did not open actual quantity modal",5);
                Need(game.Interaction.QuantityMax==bag,"Touch stack maximum differs from authoritative bag");
                await AtTouchViewport(()=>{Tap(Q("Все"));Need(game.Interaction.QuantityValue==bag,"Touch All did not select maximum");});
                await Task.Delay(400);
                var titleBounds=new JArray();sample["quantityTitleBounds"]=titleBounds;
                await RoaStvorPopulationProbe.Capture(game,1280,720,"storage-touch-all-mobile.png",true,Work,()=>{
                    var hint=root.Find("Hint").GetComponent<UnityEngine.UI.Text>();Need(StorageHintMatches(hint,true),"Touch hint wrong while quantity is open");
                    Need(game.Interaction.QuantityOpen&&game.Interaction.QuantityValue==bag,"Touch maximum lost before confirmation");
                    titleBounds.Add(AuditQuantityTitleBounds(game,1280,720));
                });
                await RoaStvorPopulationProbe.Capture(game,1920,1080,"storage-quantity-desktop.png",false,Work,()=>titleBounds.Add(AuditQuantityTitleBounds(game,1920,1080)));
                await RoaStvorPopulationProbe.Capture(game,844,390,"storage-touch-all-compact-mobile.png",true,Work,()=>titleBounds.Add(AuditQuantityTitleBounds(game,844,390)));
                await AtTouchViewport(()=>Tap(Q("ОК")));
                await RoaStvorPopulationProbe.Wait(()=>!game.Interaction.QuantityOpen&&Qty(game.Interaction.InventoryRows)==0&&Qty(game.Interaction.StorageRows)==box+bag,"Touch OK did not reach authoritative storage state",12);
                await Task.Delay(400);
                await AtTouchViewport(()=>Tap(Item("Box")));
                await RoaStvorPopulationProbe.Wait(()=>game.Interaction.QuantityOpen&&game.GetComponent<RoaQuantityCanvas>().IsOpen,"Touch withdrawal did not open actual modal",5);
                await AtTouchViewport(()=>{
                    Tap(Q("Все"));Need(game.Interaction.QuantityValue==box+bag,"Withdrawal All selected wrong maximum");
                    for(int i=0;i<box;i++)Tap(Q("−"));
                    Need(game.Interaction.QuantityValue==bag,"Touch minus controls did not select exact rollback quantity");Tap(Q("ОК"));
                });
                await RoaStvorPopulationProbe.Wait(()=>!game.Interaction.QuantityOpen&&Qty(game.Interaction.InventoryRows)==bag&&Qty(game.Interaction.StorageRows)==box,"Touch round trip did not restore both authoritative stacks",12);
                await AtTouchViewport(()=>{Tap(root.Find("Backpack/Tabs/Tab:all"));Tap(root.Find("Box/Tabs/Tab:all"));});
                await Task.Delay(400);
                await RoaStvorPopulationProbe.Capture(game,1280,720,"storage-touch-restored-mobile.png",true,Work,()=>AuditStorageReadability(game,true));
                sample["touchControls"]=new JObject{["status"]="PASS_ACTUAL_CANVAS_RAYCAST_HANDLERS_AND_SERVER_ROUNDTRIP",["viewportWidth"]=1280,["viewportHeight"]=720,["bagBeforeAfter"]=bag,["boxBeforeAfter"]=box,["allAndOkButtons"]=true,["tapEvents"]=taps,["physicalDeviceTouchVerified"]=false,["browserInputVerified"]=false};
            }finally{if(game.Interaction.QuantityOpen)game.Interaction.QuantityCancel();game.MobileControls.ForceVisible=oldMobile;events.SetSelectedGameObject(selected);}
        }
        static JObject AuditQuantityTitleBounds(RoaGameBootstrap game,int width,int height)
        {
            var quantity=game.GetComponent<RoaQuantityCanvas>();Need(quantity!=null&&quantity.IsOpen,"Real quantity modal required");
            var panel=quantity.transform.Find("QuantityCanvas/QuantitySidePanel/Panel") as RectTransform;
            var title=panel?.Find("Title")?.GetComponent<UnityEngine.UI.Text>();var sub=panel?.Find("Sub")?.GetComponent<UnityEngine.UI.Text>();
            var frame=panel?.Find("ApocalypseHudFrame")?.GetComponent<UnityEngine.UI.Image>();
            Need(title!=null&&sub!=null&&frame!=null&&frame.sprite!=null&&frame.type==UnityEngine.UI.Image.Type.Sliced,"Actual quantity title/frame missing");
            Rect GlyphQuads(UnityEngine.UI.Text label){
                // GetMesh returns the existing CanvasRenderer mesh. Borrow it;
                // never destroy, mutate, or retain the UI-owned Mesh.
                var mesh=label.canvasRenderer.GetMesh();Need(mesh!=null&&mesh.vertexCount>0&&mesh.vertexCount<=16384,"Live rendered title/subtitle mesh unavailable");
                var canvas=label.GetComponentInParent<Canvas>().rootCanvas;
                var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera;
                var lo=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var hi=-lo;
                foreach(var vertex in mesh.vertices){var point=RectTransformUtility.WorldToScreenPoint(camera,label.rectTransform.TransformPoint(vertex));lo=Vector2.Min(lo,point);hi=Vector2.Max(hi,point);}
                return Rect.MinMaxRect(lo.x,lo.y,hi.x,hi.y);
            }
            var frameRect=(RectTransform)frame.transform;var screen=HudScreenRect(frameRect);
            float ppu=frame.pixelsPerUnit*frame.pixelsPerUnitMultiplier;Need(ppu>0,"Frame pixels-per-unit unavailable");
            var border=frame.sprite.border/ppu;
            Need(frameRect.rect.width>border.x+border.z&&frameRect.rect.height>border.y+border.w,"Unexpected compressed sliced frame");
            float innerLeft=screen.xMin+border.x*screen.width/frameRect.rect.width;
            float innerTop=screen.yMax-border.w*screen.height/frameRect.rect.height;
            var titleGlyphs=GlyphQuads(title);var subGlyphs=GlyphQuads(sub);
            Need(titleGlyphs.xMin>=innerLeft+.5f&&titleGlyphs.yMax<=innerTop-.5f,"Quantity title glyph quads overlap actual sliced frame border");
            Need(titleGlyphs.yMin>=subGlyphs.yMax+1f,"Quantity title and subtitle glyph quads overlap");
            Need(title.preferredHeight<=title.rectTransform.rect.height+.5f,"Quantity title height clipped");
            JObject R(Rect r)=>new JObject{["x"]=r.x,["y"]=r.y,["width"]=r.width,["height"]=r.height};
            return new JObject{["viewportWidth"]=width,["viewportHeight"]=height,["title"]=title.text,["titleRect"]=R(HudScreenRect(title.rectTransform)),["titleRenderedGlyphQuadBounds"]=R(titleGlyphs),["subtitleRenderedGlyphQuadBounds"]=R(subGlyphs),["frameInnerLeft"]=innerLeft,["frameInnerTop"]=innerTop,["topGapPixels"]=innerTop-titleGlyphs.yMax,["leftGapPixels"]=titleGlyphs.xMin-innerLeft,["subtitleGapPixels"]=titleGlyphs.yMin-subGlyphs.yMax,["actualCanvasMeshReadOnly"]=true};
        }
        static async Task AuditBankPipboyLocation(RoaGameBootstrap game,JObject report)
        {
            var terminal=game.GetComponent<RoaPipboyCanvas>();Need(terminal!=null&&!terminal.IsOpen,"Expected closed real PIP-ASH");
            var definition=game.Loader.GetDefinition(game.Socket.Session.LocationId);Need(definition!=null&&definition.Name.Contains("Створ"),"Expected actual Stvor definition after bank return");
            bool mobile=game.MobileControls.ForceVisible;
            try{
                terminal.Open(RoaPipboyCanvas.Page.Status);await RoaStvorPopulationProbe.Wait(()=>terminal.IsOpen&&terminal.ActivePage==RoaPipboyCanvas.Page.Items,"Actual PIP-ASH status did not open",5);
                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var label=(UnityEngine.UI.Text)typeof(RoaPipboyCanvas).GetField("_locationLine",flags).GetValue(terminal);
                await RoaStvorPopulationProbe.Capture(game,1920,1080,"pip-stvor-desktop.png",false,Work,()=>Need(label!=null&&label.text==definition.Name,"PIP-ASH exposes technical location id"));
                report["pipStvorLocation"]=new JObject{["id"]=game.Socket.Session.LocationId,["definitionName"]=definition.Name,["desktopLabel"]=label.text,["realStatusPage"]=true};
                await RoaStvorPopulationProbe.Capture(game,1280,720,"pip-stvor-mobile.png",true,Work);
            }finally{terminal.Close();game.MobileControls.ForceVisible=mobile;}
        }
        static async Task BankPhoto(RoaGameBootstrap g,string name,Vector3 at,float distance,float yaw,float pitch)
        {
            var rig=g.CameraRig;var old=rig.Target;float d=rig.Distance,y=rig.YawDeg,p=rig.PitchDeg;
            var body=g.PlayerView.GetComponentInParent<RoaPlayerController>();bool wasEnabled=body.enabled;body.enabled=false;
            bool oldMobile=g.MobileControls!=null&&g.MobileControls.ForceVisible;
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var chat=g.GetComponent<RoaChatCanvas>();
            int oldChannel=chat!=null?(int)typeof(RoaChatCanvas).GetField("_selected",flags).GetValue(chat):0;
            bool oldExpanded=chat!=null&&(bool)typeof(RoaChatCanvas).GetField("_expanded",flags).GetValue(chat);
            var events=UnityEngine.EventSystems.EventSystem.current;var oldSelection=events?.currentSelectedGameObject;
            var positions=new JObject{["name"]=name,["before"]=V(g.Interaction.Player.transform.position)};
            photoPlayerPositions.Add(positions);
            var focus=new GameObject("Bank review focus");
            try{
                focus.transform.position=at;rig.Target=focus.transform;rig.YawDeg=yaw;rig.PitchDeg=pitch;
                rig.SetDistance(distance,false);rig.SnapToTarget();await Task.Delay(700);
                if(name=="entrance"){
                    Need(g.Loader.TryGetObjectRoot("stvor_bank_entrance",out var entry),"Entrance root missing for glazing audit");
                    var finish=entry.transform.Find(RoaStvorReferenceFinish.RootName);
                    var glazing=RoaStvorGlazingSections.InspectRuntime(finish.gameObject,rig.GetComponent<Camera>(),g.Interaction.Player.transform.position);
                    File.WriteAllText(Work+"/glazing-runtime.json",glazing.ToString());
                    Need(glazing.Value<string>("status")=="PASS","Unoccluded bank/civic glazing faded in runtime");
                    var groundMaterial=entry.GetComponentInParent<RoaUnityLocationScene>().GroundRenderer.sharedMaterial;
                    var savedGround=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/StvorVisualPilot/StvorGroundFinish.mat");
                    Need(groundMaterial!=null && savedGround!=null && groundMaterial.shader==savedGround.shader
                        && Mathf.Abs(groundMaterial.GetFloat("_FineGrainStrength")-.32f)<.001f
                        && Mathf.Abs(groundMaterial.GetFloat("_GroundTiling")-8.4f)<.001f
                        && groundMaterial.GetTexture("_BaseMap")==savedGround.GetTexture("_BaseMap")
                        && groundMaterial.GetTexture("_SurfaceMask")==savedGround.GetTexture("_SurfaceMask"),
                        "Runtime ground replaced the saved finish or route masks");
                }
                foreach(bool mobile in new[]{false,true}){
                    if(name=="storage-ui"){
                        var hint=g.GetComponent<RoaStorageCanvas>().transform.Find("StorageCanvas/StorageWindow/Hint")?.GetComponent<UnityEngine.UI.Text>();
                        Need(hint!=null&&g.MobileControls!=null,"Storage hint and controls required");
                        g.MobileControls.ForceVisible=mobile;
                        // Change controls while the same panel and viewport are still on screen.
                        await RoaStvorPopulationProbe.Wait(()=>StorageHintMatches(hint,mobile),"Open storage hint did not follow control mode",4);
                    }
                    if(name=="entrance"){
                        Need(chat!=null,"Actual HUD chat missing");
                        typeof(RoaChatCanvas).GetMethod("SelectChannel",flags).Invoke(chat,new object[]{0});
                        typeof(RoaChatCanvas).GetMethod("OpenChat",flags).Invoke(chat,null);
                    }
                    await RoaStvorPopulationProbe.Capture(g,mobile?1280:1920,mobile?720:1080,name+(mobile?"-mobile.png":"-desktop.png"),mobile,Work,
                        ()=>{if(name=="entrance")AuditHudBaseline(g,mobile);AuditHudSeparation(g,name,mobile);if(name=="storage-ui")AuditStorageReadability(g,mobile);});
                }
                if(name=="entrance"||name=="hall") await CaptureReferenceView(g,name);
                if(name=="vault"){
                    // Restore the live game's follow target/pose before these two
                    // additional views. The historical close vault shots above
                    // remain explicitly staged review camera evidence.
                    Need(old!=null,"Normal follow target missing");
                    rig.Target=old;rig.YawDeg=y;rig.PitchDeg=p;rig.SetDistance(d,false);rig.SnapToTarget();await Task.Delay(700);
                    positions["normalFollow"]=new JObject{["targetIsOriginal"]=rig.Target==old,["distance"]=rig.Distance,["yaw"]=rig.YawDeg,["pitch"]=rig.PitchDeg,["player"]=V(g.Interaction.Player.transform.position)};
                    foreach(bool mobile in new[]{false,true})
                        await RoaStvorPopulationProbe.Capture(g,mobile?1280:1920,mobile?720:1080,"vault-follow"+(mobile?"-mobile.png":"-desktop.png"),mobile,Work);
                }
            }finally{
                body.enabled=wasEnabled;
                if(g.MobileControls!=null)g.MobileControls.ForceVisible=oldMobile;
                if(name=="entrance"&&chat!=null){
                    typeof(RoaChatCanvas).GetMethod("SelectChannel",flags).Invoke(chat,new object[]{oldChannel});
                    typeof(RoaChatCanvas).GetMethod(oldExpanded?"OpenChat":"CollapseChat",flags).Invoke(chat,null);
                    if(events!=null)events.SetSelectedGameObject(oldSelection);
                }
                rig.Target=old;rig.YawDeg=y;rig.PitchDeg=p;rig.SetDistance(d,false);rig.SnapToTarget();Object.Destroy(focus);
                positions["after"]=V(g.Interaction.Player.transform.position);
            }
        }
        static async Task CaptureReferenceView(RoaGameBootstrap game,string name)
        {
            // Actual running scene/light. Omit HUD and interaction VFX only in the
            // explicitly labelled reference frame; standard screenshots retain both.
            var camera=game.CameraRig.GetComponent<Camera>();
            var rig=game.CameraRig;bool rigEnabled=rig.enabled;
            Vector3 oldPosition=camera.transform.position;Quaternion oldRotation=camera.transform.rotation;
            var canvases=Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude,FindObjectsSortMode.None).Where(c=>c.enabled).ToArray();
            var portalRenderers=Object.FindObjectsByType<RoaPortalGlow>(FindObjectsInactive.Exclude,FindObjectsSortMode.None)
                .SelectMany(p=>p.GetComponentsInChildren<Renderer>()).Where(r=>r.enabled).ToArray();
            var oldTarget=camera.targetTexture;var oldActive=RenderTexture.active;float oldAspect=camera.aspect,oldFov=camera.fieldOfView;
            var target=new RenderTexture(1920,540,24);var image=new Texture2D(1920,540,TextureFormat.RGB24,false);
            try{
                foreach(var canvas in canvases)canvas.enabled=false;
                foreach(var renderer in portalRenderers)renderer.enabled=false;
                rig.enabled=false;camera.transform.rotation=Quaternion.Euler(name=="entrance"?42:38,0,0);
                var aim=name=="entrance"?new Vector3(-28.75f,2.4f,34.5f):new Vector3(0,1.7f,3.6f);
                camera.transform.position=aim-camera.transform.forward*(name=="entrance"?18:22);
                target.Create();camera.targetTexture=target;camera.aspect=1920f/540;camera.fieldOfView=30;
                await Task.Delay(500);camera.Render();RenderTexture.active=target;
                image.ReadPixels(new Rect(0,0,1920,540),0,0);image.Apply();File.WriteAllBytes(Work+"/"+name+"-reference-no-hud.png",image.EncodeToPNG());
            }finally{
                camera.targetTexture=oldTarget;camera.aspect=oldAspect;camera.fieldOfView=oldFov;RenderTexture.active=oldActive;
                camera.transform.SetPositionAndRotation(oldPosition,oldRotation);rig.enabled=rigEnabled;
                foreach(var canvas in canvases)if(canvas!=null)canvas.enabled=true;
                foreach(var renderer in portalRenderers)if(renderer!=null)renderer.enabled=true;
                target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(image);
            }
        }
        static JObject AuditPortal(RoaGameBootstrap game,string id)
        {
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var targets=(System.Collections.IEnumerable)typeof(RoaInteraction).GetField("_staticTargets",flags).GetValue(game.Interaction);
            GameObject marker=null;
            foreach(var target in targets){var type=target.GetType();var row=type.GetField("Data").GetValue(target) as JObject;if(row?.Value<string>("id")==id)marker=type.GetField("Marker").GetValue(target) as GameObject;}
            Need(marker!=null&&marker.activeInHierarchy,"Visible bank transition marker missing: "+id);
            var patch=marker.transform.Find("PortalPatch");var mesh=patch?.GetComponent<MeshFilter>()?.sharedMesh;
            Need(mesh!=null&&patch.GetComponent<MeshRenderer>()?.enabled==true,"Bank transition patch missing: "+id);
            float minimum=float.PositiveInfinity,maximum=float.NegativeInfinity;
            foreach(var vertex in mesh.vertices){var p=patch.TransformPoint(vertex);float clearance=p.y-RoaZoneReliefProjection.GroundHeightAt(p.x,p.z);minimum=Mathf.Min(minimum,clearance);maximum=Mathf.Max(maximum,clearance);}
            Need(minimum>=.025f&&maximum<=.1f,"Bank transition glow is buried or floating: "+id+" "+minimum+".."+maximum);
            return new JObject{["id"]=id,["vertices"]=mesh.vertexCount,["minimumGroundClearance"]=minimum,["maximumGroundClearance"]=maximum};
        }
        static Rect HudScreenRect(RectTransform rect)
        {
                Need(rect!=null,"Missing measured HUD rect");
                var corners=new Vector3[4];rect.GetWorldCorners(corners);
                var canvas=rect.GetComponentInParent<Canvas>().rootCanvas;
                Camera camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera;
                var min=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var max=-min;
                foreach(var corner in corners){var p=RectTransformUtility.WorldToScreenPoint(camera,corner);min=Vector2.Min(min,p);max=Vector2.Max(max,p);}
                return Rect.MinMaxRect(min.x,min.y,max.x,max.y);
        }
        static void AuditHudSeparation(RoaGameBootstrap game,string shot,bool mobile)
        {
            Rect ScreenRect(RectTransform rect)=>HudScreenRect(rect);
            var chat=game.GetComponent<RoaChatCanvas>();
            var chatPanel=chat.transform.Find("ApocalypseChatCanvas/ApocalypseChat") as RectTransform;
            var controls=Object.FindAnyObjectByType<RoaMobileControlsCanvas>();
            if(mobile)Need(controls!=null&&controls.Visible,"Mobile controls missing from capture");
            var rows=new JArray();
            foreach(string id in mobile?new[]{"Inventory","Map","Pipboy","Menu"}:Array.Empty<string>()){
                var button=controls.transform.Find("MobileControlsCanvas/MobileControlsLayer/"+id) as RectTransform;
                Need(button!=null,"Mobile navigation button missing: "+id);
                if(!button.gameObject.activeInHierarchy)continue;
                var actual=ScreenRect(button);
                Need(controls.TryGetButtonScreenRect(id,out var planned),"Mobile control layout missing: "+id);
                Need(Mathf.Abs(actual.width-planned.width)<1f&&Mathf.Abs(actual.height-planned.height)<1f,"Rendered mobile control size differs from its input layout: "+id);
                if(chatPanel!=null&&chatPanel.gameObject.activeInHierarchy)Need(!actual.Overlaps(ScreenRect(chatPanel)),"Expanded chat obscures mobile navigation: "+id);
                rows.Add(new JObject{["id"]=id,["x"]=actual.x,["y"]=actual.y,["width"]=actual.width,["height"]=actual.height});
            }
            var measurement=new JObject{["shot"]=shot,["mobile"]=mobile,["navigation"]=rows};
            if(game.HudCanvas.InteractionPromptVisible){
                var prompt=game.HudCanvas.transform.Find("AdaptiveGameplayHud/SafeArea/InteractionPrompt/Content/SPR_Background") as RectTransform;
                var hint=ScreenRect(prompt);var bar=ScreenRect(game.HudCanvas.QuickbarRect);
                var zone=ScreenRect(game.HudCanvas.transform.Find("AdaptiveGameplayHud/SafeArea/PvpStatus") as RectTransform);
                Need(!hint.Overlaps(bar)&&hint.yMax<zone.yMin&&zone.yMin-hint.yMax<24f,"Interaction prompt must sit below top notices without covering the quickbar");
                if(chatPanel!=null&&chatPanel.gameObject.activeInHierarchy)Need(!hint.Overlaps(ScreenRect(chatPanel)),"Expanded chat obscures interaction prompt");
                var body=game.PlayerView.GetComponentInParent<CharacterController>().bounds;
                var camera=game.CameraRig.GetComponent<Camera>();var actorMin=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var actorMax=-actorMin;
                for(int i=0;i<8;i++){var world=new Vector3((i&1)==0?body.min.x:body.max.x,(i&2)==0?body.min.y:body.max.y,(i&4)==0?body.min.z:body.max.z);Vector2 point=camera.WorldToScreenPoint(world);actorMin=Vector2.Min(actorMin,point);actorMax=Vector2.Max(actorMax,point);}
                Need(!hint.Overlaps(Rect.MinMaxRect(actorMin.x,actorMin.y,actorMax.x,actorMax.y)),"Interaction prompt covers the player body");
                measurement["promptTop"]=hint.yMax;measurement["zoneBottom"]=zone.yMin;measurement["actorClear"]=true;
            }
            hudCaptures.Add(measurement);
        }
        static bool StorageHintMatches(UnityEngine.UI.Text hint,bool mobile)
        {
            return mobile
                ? hint.text.Contains("«Все»") && hint.text.Contains("«ОК»") && !hint.text.Contains("Shift")
                : hint.text.Contains("Shift+клик");
        }
        static void AuditStorageReadability(RoaGameBootstrap game,bool mobile)
        {
            var storage=game.GetComponent<RoaStorageCanvas>();
            Need(storage!=null&&storage.IsOpen,"Storage UI missing from readability capture");
            var root=storage.transform.Find("StorageCanvas/StorageWindow") as RectTransform;
            var hint=root.Find("Hint")?.GetComponent<UnityEngine.UI.Text>();
            Need(hint!=null&&hint.isActiveAndEnabled&&StorageHintMatches(hint,mobile),"Wrong storage hint in runtime capture");
            Need(hint.preferredHeight<=hint.rectTransform.rect.height+.5f,"Storage hint text clipped");
            var panel=HudScreenRect(root);
            var camera=game.CameraRig.GetComponent<Camera>();var output=camera.pixelRect;
            Need(panel.xMin>=output.xMin&&panel.xMax<=output.xMax&&panel.yMin>=output.yMin&&panel.yMax<=output.yMax,"Storage window extends outside output");
            var measurements=new JArray();
            foreach(string column in new[]{"Backpack","Box"}){
                var tabs=root.Find(column+"/Tabs");Need(tabs.childCount==8,"Storage category missing");
                var rectangles=new List<Rect>();
                foreach(Transform child in tabs){
                    var rect=(RectTransform)child;var screen=HudScreenRect(rect);rectangles.Add(screen);
                    var label=child.GetComponentInChildren<UnityEngine.UI.Text>();
                    Need(label!=null&&label.fontSize>=14,"Unreadable storage category font");
                    Need(screen.height>=43.5f,"Storage category touch target too short");
                    Need(label.preferredWidth<=label.rectTransform.rect.width+.5f&&label.preferredHeight<=label.rectTransform.rect.height+.5f,"Storage category text clipped: "+label.text);
                    measurements.Add(new JObject{["column"]=column,["category"]=label.text,["height"]=screen.height,["fontSize"]=label.fontSize});
                }
                for(int i=0;i<rectangles.Count;i++)for(int j=i+1;j<rectangles.Count;j++)Need(!rectangles[i].Overlaps(rectangles[j]),"Storage category controls overlap");
                var view=(RectTransform)root.Find(column+"/Viewport");
                Need(view.rect.height>=240f,"Storage items have insufficient visible space");
                foreach(Transform card in view.Find("Grid")){
                    if(!card.gameObject.activeSelf)continue;
                    var r=(RectTransform)card;Need(r.anchoredPosition.x+r.rect.width<=view.rect.width+.5f,"Storage card clipped horizontally");
                    foreach(var label in card.GetComponentsInChildren<UnityEngine.UI.Text>()){
                        Need(label.fontSize>=14,"Unreadable storage item label");
                        if(label.name=="Name"){
                            Need(label.preferredHeight<=label.rectTransform.rect.height+.5f,"Storage item name clipped: "+label.text);
                            measurements.Add(new JObject{["column"]=column,["itemName"]=label.text,["requiredHeight"]=label.preferredHeight,["availableHeight"]=label.rectTransform.rect.height});
                        }
                    }
                }
            }
            foreach(var button in root.GetComponentsInChildren<UnityEngine.UI.Button>()){
                var label=button.GetComponentInChildren<UnityEngine.UI.Text>();
                if(label==null||!button.gameObject.activeInHierarchy)continue;
                var rect=HudScreenRect((RectTransform)button.transform);
                Need(rect.height>=43.5f,"Storage button touch target too short: "+button.name);
                if(button.name.StartsWith("Item:"))continue;
                Need(label.preferredHeight<=label.rectTransform.rect.height+.5f,"Storage button text clipped: "+label.text);
            }
            hudCaptures.Add(new JObject{["shot"]="storage-readability",["mobile"]=mobile,["hint"]=hint.text,["width"]=panel.width,["height"]=panel.height,["categories"]=measurements});
        }
        static void AuditHudBaseline(RoaGameBootstrap game,bool mobile)
        {
            var chat=game.GetComponent<RoaChatCanvas>();
            var panel=chat.transform.Find("ApocalypseChatCanvas/ApocalypseChat") as RectTransform;
            var messages=panel?.Find("ScrollRect") as RectTransform;
            var quickbar=game.HudCanvas?.QuickbarRect;
            Need(messages!=null&&messages.gameObject.activeInHierarchy&&quickbar!=null,"Live chat/hotbar missing from bank capture");
            float Bottom(RectTransform rect){var canvas=rect.GetComponentInParent<Canvas>();return RectTransformUtility.WorldToScreenPoint(canvas.worldCamera,rect.TransformPoint(new Vector3(0,rect.rect.yMin,0))).y;}
            float chatBottom=Bottom(messages),quickbarBottom=Bottom(quickbar);
            Need(Mathf.Abs(chatBottom-quickbarBottom)<=2f,"Chat and quickbar baselines differ: "+chatBottom+" / "+quickbarBottom);
            Need(Mathf.Approximately(messages.offsetMin.y,0f),"System feed has blank input reserve");
            hudCaptures.Add(new JObject{["mobile"]=mobile,["chatBottom"]=chatBottom,["quickbarBottom"]=quickbarBottom});
        }
    }
}
#endif

