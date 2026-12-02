#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // One existing two-role overlay bake, consumer preflight and unfinished native pair retry.
    // No ground paint, height publication regeneration or player build.
    public static class RoaHeightMetadataConsumerAdmissionRunner
    {
        const string Receipt = "Assets/Art/Kromka/WorldMapHeightIndices/static-overlay-receipt.json";
        const string Success = "PASS_HEIGHT_METADATA_CONSUMERS_NATIVE_ONLY";
        const string PreparedInputs = "Logs/game-quality-goal/height-metadata-consumer-resume-draft/resume-inputs.json";
        const string PreparedInputsSHA = "dee924f6548d14c74d92e47d2c6afcc17cec14c7742d780d1251b99fe6c36f7e";
        static readonly FieldInfo Job = typeof(RoaWorldMapStaticOverlayAuthoring).GetField("_job", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly Dictionary<string,string> Fixed = new Dictionary<string,string>(StringComparer.Ordinal);
        static readonly RoaWorldMapStaticOverlay[] Before = new RoaWorldMapStaticOverlay[2];
        static readonly string[] BeforeDigest = new string[2];
        static JObject _report; static string _path, _folder, _bakeReport; static object _job;
        static bool _fixture, _finished; static double _deadline;
        static long _loads, _opens, _fallbacks; static Scene _active; static (Scene scene,bool loaded,bool dirty)[] _scenes;
        static Object[] _selection; static Object _selected;
        static void Need(bool valid,string message) { if(!valid) throw new InvalidOperationException(message); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
        static string Hash(string path) { if(!File.Exists(path))return null; using var sha=SHA256.Create();using var file=File.OpenRead(path);return Hex(sha.ComputeHash(file)); }
        static void Write() => File.WriteAllText(_path,_report.ToString()+"\n");
        static JObject Snapshot(string label,string path)
        {
            string saved=_folder+"/"+label;Need(!File.Exists(saved),"Evidence snapshot exists.");File.Copy(path,saved,false);
            Need(Hash(saved)==Hash(path),"Input changed during snapshot: "+path);
            ((JArray)_report["snapshots"]).Add(new JObject{["source"]=path,["path"]=saved,["sha256"]=Hash(saved)});Write();
            return path.EndsWith(".json",StringComparison.Ordinal)?JObject.Parse(File.ReadAllText(saved)):null;
        }
        static string Payload(RoaWorldMapStaticOverlay data)
        {
            Need(data!=null&&data.Validate(out _),"Invalid overlay data.");
            string[] fields={"Version","WorldWidth","WorldHeight","ZoneKm","Mobile","ProducerFingerprint","InputsFingerprint","SourceFingerprint","Vertices","Indices","Cells"};
            Need(typeof(RoaWorldMapStaticOverlay).GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly)
                .Select(f=>f.Name).OrderBy(n=>n,StringComparer.Ordinal).SequenceEqual(fields.OrderBy(n=>n,StringComparer.Ordinal)),"Overlay gained an unreviewed payload field.");
            using var sha=SHA256.Create();using var sink=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write);
            using(var writer=new BinaryWriter(sink,Encoding.UTF8,true))
            {
                void F(float value)=>writer.Write(BitConverter.SingleToInt32Bits(value));
                void B(RoaWorldMapStaticOverlay.Block b){writer.Write(b.VertexStart);writer.Write(b.VertexCount);writer.Write(b.IndexStart);writer.Write(b.IndexCount);}
                writer.Write(data.Version);F(data.WorldWidth);F(data.WorldHeight);F(data.ZoneKm);writer.Write(data.Mobile);writer.Write(data.SourceFingerprint);
                writer.Write(data.Vertices.Length);foreach(var v in data.Vertices){F(v.x);F(v.y);F(v.z);}
                writer.Write(data.Indices.Length);foreach(int value in data.Indices)writer.Write(value);
                writer.Write(data.Cells.Length);foreach(var c in data.Cells){writer.Write(c.Col);writer.Write(c.Row);B(c.Fill);
                    writer.Write(c.Closed.Length);foreach(var b in c.Closed)B(b);writer.Write(c.Open.Length);foreach(var b in c.Open)B(b);}
                writer.Flush();
            }
            sink.FlushFinalBlock();return Hex(sha.Hash);
        }
        public static void RunConsumers() => Start(false);
        public static void RunConsumersFromPreparedOverlay() => Start(true);
        static void Start(bool prepared)
        {
            Need(_report==null&&Application.isBatchMode&&!AssetDatabase.IsAssetImportWorkerProcess()&&!EditorApplication.isPlayingOrWillChangePlaymode
                &&!EditorApplication.isCompiling&&!BuildPipeline.isBuildingPlayer,"Use an idle root-owned primary batch Editor.");
            Need(EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64,"Start this native consumer process with -buildTarget Win64.");
            string id=Guid.NewGuid().ToString("N");_path="Logs/game-quality-goal/prepared-height-metadata-consumer-admission-"+id+".json";
            _folder=Path.ChangeExtension(_path,null);Directory.CreateDirectory(_folder);
            _report=new JObject{["status"]="RUNNING",["schema"]="roa.heightMetadataConsumerAdmission.v1",["startedUtc"]=DateTime.UtcNow.ToString("o"),
                ["snapshots"]=new JArray(),["payloads"]=new JArray(),["groundBakes"]=0,["heightRepacks"]=0,["nativePairRetryRequested"]=true,
                ["overlayBakesRequested"]=prepared?0:1,["continuationFromInterruptedProcess"]=prepared,
                ["browserOrMobileAccepted"]=false,["productionMapAccepted"]=false,["fpsMeasured"]=false};
            _active=SceneManager.GetActiveScene();_scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Select(s=>(s,s.isLoaded,s.isDirty)).ToArray();
            _selection=Selection.objects;_selected=Selection.activeObject;
            try
            {
                Need(_scenes.All(s=>!s.dirty)&&Job!=null&&Job.GetValue(null)==null,"Dirty scene or another overlay bake is active.");
                foreach(string file in new[]{Kromka.KromkaLocationSceneCatalog.WorldMapScenePath,Kromka.KromkaLocationSceneCatalog.WorldMapScenePath+".meta",
                    "Assets/Scenes/Kromka/Locations/settlement.unity","Assets/Scenes/Kromka/Locations/settlement.unity.meta",
                    "Assets/Art/Kromka/PreparedGround/settlement/paint-receipt.json","Assets/Art/Kromka/PreparedGround/settlement/paint-receipt.json.meta",
                    RoaWorldMapHeightCatalog.CatalogAssetPath,RoaWorldMapHeightCatalog.CatalogAssetPath+".meta",
                    "Assets/Art/Kromka/WorldMapHeightIndices/catalog-receipt.json","Assets/Art/Kromka/WorldMapHeightIndices/catalog-receipt.json.meta",
                    RoaWorldMapPackedHeightCatalog.CatalogAssetPath,RoaWorldMapPackedHeightCatalog.CatalogAssetPath+".meta",
                    "Assets/Art/Kromka/PackedMapHeights/publication.json","Assets/Art/Kromka/PackedMapHeights/publication.json.meta",Receipt+".meta"})Fixed.Add(file,Hash(file));
                var ground=JObject.Parse(File.ReadAllText("Assets/Art/Kromka/PreparedGround/settlement/paint-receipt.json"));
                foreach(var output in ((JObject)ground["outputs"]).Properties())
                {Need(Hash(output.Name)==(string)output.Value,"Prepared ground output changed before consumer work.");Fixed.Add(output.Name,(string)output.Value);}
                if(prepared){VerifyPreparedOverlay();BeginFixture();return;}
                var oldReceipt=Snapshot("before-overlay-receipt.json",Receipt);var oldRows=(JArray)oldReceipt["outputs"];
                Need((string)oldReceipt["schema"]=="roa.worldMapStaticOverlay.v1"&&oldRows!=null&&oldRows.Count==2,"Expected the accepted two-output overlay receipt.");
                for(int i=0;i<2;i++)
                {
                    string asset=RoaWorldMapStaticOverlayAuthoring.AssetPath(i==1);var row=oldRows.OfType<JObject>().Single(r=>(string)r["path"]==asset);
                    Need(Hash(asset)==(string)row["sha256"]&&Hash(asset+".meta")== (string)row["metaSHA256"],"Old overlay output differs from its accepted receipt.");
                    Snapshot("before-"+i+".asset",asset);Snapshot("before-"+i+".asset.meta",asset+".meta");Fixed.Add(asset+".meta",Hash(asset+".meta"));
                    var original=AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(asset);Need(original!=null&&!EditorUtility.IsDirty(original),"Old saved overlay is missing or dirty.");
                    Need(original.ProducerFingerprint==(string)oldReceipt["producerFingerprint"]&&original.InputsFingerprint==(string)oldReceipt["inputsFingerprint"],"Old overlay header is not bound to its receipt.");
                    Before[i]=Object.Instantiate(original);Before[i].hideFlags=HideFlags.DontSave;BeforeDigest[i]=Payload(Before[i]);
                }
                _loads=RoaWorldMapHeightCache.AsyncResourceLoadCount;_opens=RoaWorldMapHeightCache.IndexedOpenCount;_fallbacks=RoaWorldMapHeightCache.FallbackQueryCount;
                _report["stage"]="existing-static-overlay-bake-once";Write();RoaWorldMapStaticOverlayAuthoring.Bake();_job=Job.GetValue(null);
                Need(_job!=null,"Existing overlay bake did not start.");_bakeReport=(string)_job.GetType().GetField("ReportPath").GetValue(_job);
                _report["ownedBakeReport"]=_bakeReport;_deadline=EditorApplication.timeSinceStartup+1260;EditorApplication.update+=Tick;Write();
            }
            catch(Exception error)when(!(error is OutOfMemoryException)){Finish(error);}
        }
        static void VerifyPreparedOverlay()
        {
            Need(Hash(PreparedInputs)==PreparedInputsSHA,"Frozen continuation inputs changed.");
            var proof=Snapshot("inherited-overlay-bindings.json",PreparedInputs);
            string phasePath=(string)proof["phasePath"],terminalPath=(string)proof["terminalPath"];
            Need(Hash(phasePath)==(string)proof["phaseSHA256"]&&Hash(terminalPath)==(string)proof["terminalSHA256"],"Interrupted actual evidence changed.");
            var phase=Snapshot("inherited-interrupted-root.json",phasePath);var terminal=Snapshot("inherited-interruption-terminal.json",terminalPath);
            Need((string)phase["status"]=="RUNNING"&&(string)phase["stage"]=="focused-metadata-consumers-and-unfinished-native-pair"
                &&(int?)terminal["pid"]==10824&&(int?)terminal["exitCode"]==-1&&(bool?)terminal["processMissing"]==true
                &&(string)terminal["interruption"]=="owned-memory-floor"&&(bool?)terminal["projectSettingsUnchanged"]==true
                &&(bool?)terminal["sourceFilesUnchanged"]==true&&(bool?)terminal["controllerUnchanged"]==true,"Prior interruption must remain an incomplete run.");
            var rows=phase["snapshots"] as JArray;Need(rows!=null&&rows.Count==9,"Frozen overlay phase snapshot coverage changed.");
            string Saved(string name)
            {
                var row=rows.OfType<JObject>().Single(r=>Path.GetFileName((string)r["path"])==name);string path=(string)row["path"];
                Need(Hash(path)==(string)row["sha256"],"Historical raw overlay oracle changed: "+name);return path;
            }
            var baked=JObject.Parse(File.ReadAllText(Saved("actual-overlay-bake-report.json")));
            Need((string)baked["status"]=="PASS"&&(int?)baked["cellsPerRole"]==197&&(bool?)baked["reloadFloatBitsExact"]==true
                &&(bool?)baked["allDeclaredDataFieldsExact"]==true&&(bool?)baked["sourceSceneSaved"]==false,"Inherited actual Bake did not pass.");
            Need(Hash((string)phase["ownedBakeReport"])==Hash(Saved("actual-overlay-bake-report.json")),"Original actual Bake report changed.");
            string priorReceiptPath=Saved("before-overlay-receipt.json"),afterReceiptPath=Saved("after-overlay-receipt.json");
            var prior=JObject.Parse(File.ReadAllText(priorReceiptPath));var after=JObject.Parse(File.ReadAllText(afterReceiptPath));
            Need(Hash(Receipt)==(string)proof["currentReceiptSHA256"]&&Hash(Receipt)==Hash(afterReceiptPath),"Prepared overlay receipt no longer matches actual outputs.");
            RoaWorldMapStaticOverlayAuthoring.ValidateFresh();
            string RawOracle(string path)
            {
                byte[] bytes=File.ReadAllBytes(path);string text=new UTF8Encoding(false,true).GetString(bytes);
                Need(Encoding.UTF8.GetBytes(text).SequenceEqual(bytes),"Raw overlay oracle is not reversible UTF8.");
                var regex=new System.Text.RegularExpressions.Regex(@"^  (?:ProducerFingerprint|InputsFingerprint): [0-9a-f]{64}\r?\n",System.Text.RegularExpressions.RegexOptions.Multiline);
                Need(regex.Matches(text).Count==2,"Expected exactly the two excluded producer/input header lines.");return regex.Replace(text,"");
            }
            for(int i=0;i<2;i++)
            {
                string role=i==1?"mobile":"desktop",asset=RoaWorldMapStaticOverlayAuthoring.AssetPath(i==1),old=Saved("before-"+i+".asset"),saved=Saved("after-"+i+".asset");
                var oldRow=((JArray)prior["outputs"]).OfType<JObject>().Single(r=>(string)r["path"]==asset);
                var newRow=((JArray)after["outputs"]).OfType<JObject>().Single(r=>(string)r["path"]==asset);
                Need(Hash(old)==(string)oldRow["sha256"]&&Hash(saved)==(string)newRow["sha256"]&&Hash(asset)==Hash(saved),"Old or current raw overlay bytes changed.");
                string meta=Saved("before-"+i+".asset.meta");Need(Hash(meta)==(string)oldRow["metaSHA256"]&&Hash(meta)==(string)newRow["metaSHA256"]&&Hash(asset+".meta")==Hash(meta),"Overlay GUID/import metadata changed.");
                Need(RawOracle(old)==RawOracle(saved),"Old/new raw oracle differs beyond the two producer/input fields.");
                var current=AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(asset);var observed=((JArray)phase["payloads"]).OfType<JObject>().Single(r=>(string)r["role"]==role);
                Need(current!=null&&!EditorUtility.IsDirty(current)&&(bool?)observed["oldNewExact"]==true
                    &&Payload(current)==(string)observed["payloadSHA256ExcludingOnlyProducerAndInput"]&&current.SourceFingerprint==(string)observed["sourceFingerprint"],"Current loaded data differs from the exact actual old/new oracle.");
                Fixed.Add(asset+".meta",Hash(asset+".meta"));((JArray)_report["payloads"]).Add(observed.DeepClone());
            }
            var frozen=proof["fixed"] as JObject;Need(frozen!=null&&frozen.Count==Fixed.Count&&Fixed.All(p=>(string)frozen[p.Key]==p.Value),"Fixed scene/ground/height/meta inputs changed since the completed overlay phase.");
            Fixed.Add(Receipt,Hash(Receipt));for(int i=0;i<2;i++){string asset=RoaWorldMapStaticOverlayAuthoring.AssetPath(i==1);Fixed.Add(asset,Hash(asset));}
            _report["inheritedOverlayPhase"]=new JObject{["path"]=phasePath,["sha256"]=Hash(phasePath),["statusRemains"]="RUNNING_INTERRUPTED",
                ["actualBakeStatus"]="PASS",["rawOldNewEqualExcludingOnlyProducerAndInput"]=true,["reexecutedBake"]=false,["v4IndexedBake"]=phase["v4IndexedBake"]?.DeepClone()};
            Write();
        }
        static void BeginFixture()
        {
            _report["stage"]="focused-metadata-consumers-and-unfinished-native-pair";Write();
            RoaWorldMapPackedHeightMetadataProbe.BeginConsumersAndNativePair(Hash(RoaWorldMapPackedHeightCatalog.CatalogAssetPath),Hash("Assets/Art/Kromka/PackedMapHeights/publication.json"));
            _fixture=true;_deadline=EditorApplication.timeSinceStartup+900;EditorApplication.update-=Tick;EditorApplication.update+=Tick;
        }
        static void Tick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup<_deadline,"Owned overlay/consumer deadline expired; incomplete cleanup is not accepted.");
                if(!_fixture)
                {
                    object current=Job.GetValue(null);if(current!=null){Need(ReferenceEquals(current,_job),"Another overlay job replaced the owned bake.");return;}
                    var baked=Snapshot("actual-overlay-bake-report.json",_bakeReport);
                    Need((string)baked["status"]=="PASS"&&(int?)baked["cellsPerRole"]==197&&(bool?)baked["reloadFloatBitsExact"]==true
                        &&(bool?)baked["allDeclaredDataFieldsExact"]==true&&(bool?)baked["sourceSceneSaved"]==false,"Existing overlay bake did not pass its actual reload gate.");
                    RoaWorldMapStaticOverlayAuthoring.ValidateFresh();Snapshot("after-overlay-receipt.json",Receipt);
                    for(int i=0;i<2;i++)
                    {
                        string path=RoaWorldMapStaticOverlayAuthoring.AssetPath(i==1);var actual=AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(path);
                        string digest=Payload(actual);Need(Payload(Before[i])==BeforeDigest[i]&&digest==BeforeDigest[i],"Old/new overlay payload or SourceFingerprint changed.");
                        Need(actual.SourceFingerprint==Before[i].SourceFingerprint,"Real overlay source fingerprint changed.");Snapshot("after-"+i+".asset",path);
                        ((JArray)_report["payloads"]).Add(new JObject{["role"]=i==1?"mobile":"desktop",["payloadSHA256ExcludingOnlyProducerAndInput"]=digest,
                            ["sourceFingerprint"]=actual.SourceFingerprint,["vertices"]=actual.Vertices.Length,["indices"]=actual.Indices.Length,["oldNewExact"]=true});
                    }
                    Need(RoaWorldMapHeightCache.AsyncResourceLoadCount>_loads&&RoaWorldMapHeightCache.IndexedOpenCount>_opens
                        &&RoaWorldMapHeightCache.FallbackQueryCount==_fallbacks,"Overlay bake did not use actual async indexed V4 IO exclusively.");
                    _report["v4IndexedBake"]=new JObject{["asyncLoads"]=RoaWorldMapHeightCache.AsyncResourceLoadCount-_loads,
                        ["indexedOpens"]=RoaWorldMapHeightCache.IndexedOpenCount-_opens,["fallbackQueries"]=0};
                    Need(Fixed.All(p=>Hash(p.Key)==p.Value),"Overlay bake changed fixed scene/ground/height/meta files.");
                    BeginFixture();return;
                }
                if(RoaWorldMapPackedHeightMetadataProbe.IsRunning)return;
                string childPath=RoaWorldMapPackedHeightMetadataProbe.CurrentReportPath;var child=Snapshot("actual-consumer-fixture.json",childPath);
                _report["fixture"]=new JObject{["path"]=childPath,["sha256"]=Hash(childPath),["status"]=child["status"]?.DeepClone()};
                Need(RoaWorldMapPackedHeightMetadataProbe.LastSucceeded&&(string)child["status"]=="PASS_METADATA32_CONSUMERS_AND_ONE_NATIVE_SERIALIZED_OWNER_ONLY","Focused consumer fixture failed.");
                Need((int?)child["completeGeometryPreflightRuns"]==1,"Consumer fixture did not perform exactly its single complete preflight.");
                var cleanup=child["cleanup"] as JObject;Need(cleanup!=null,"Focused consumer cleanup missing.");
                foreach(string name in new[]{"nativeAssetsDestroyed","foreignBundlesUnchanged","previewClosedOwnedClonesDisposed","catalogProbeOverrideRemoved","bundleRootRestored",
                    "ownedPrefabAndNativeOutputsRemoved","sourceFilesAndImportsUnchanged","originalSceneStateAndSelectionRestored"})Need((bool?)cleanup[name]==true,"Consumer cleanup failed: "+name);
                var state=cleanup["state"] as JObject;Need(state!=null,"Consumer cleanup counters missing.");
                foreach(string name in new[]{"entries","accountedBytes","retiringBytes","loads","unloads","readers","geometryLeases","borrowedLeases","legacyReaders","residentOwners"})
                    Need((long?)state[name]==0,"Consumer resources did not drain: "+name);
                RoaWorldMapStaticOverlayAuthoring.ValidateFresh();Finish(null);
            }
            catch(Exception error)when(!(error is OutOfMemoryException)){Finish(error);}
        }
        static void Finish(Exception error)
        {
            if(_finished)return;_finished=true;EditorApplication.update-=Tick;
            _report["status"]=error==null?Success:"FAIL";if(error!=null){_report["error"]=error.ToString();Debug.LogException(error);}
            try
            {
                for(int i=0;i<Before.Length;i++)if(Before[i]!=null){Object.DestroyImmediate(Before[i]);Before[i]=null;}
                bool scenes=SceneManager.sceneCount==_scenes.Length&&SceneManager.GetActiveScene()==_active
                    &&_scenes.All(s=>s.scene.IsValid()&&s.scene.isLoaded==s.loaded&&s.scene.isDirty==s.dirty);
                bool selection=Selection.activeObject==_selected&&Selection.objects.SequenceEqual(_selection);bool files=Fixed.All(p=>Hash(p.Key)==p.Value);
                _report["wrapperCleanup"]=new JObject{["beforeClonesDestroyed"]=Before.All(d=>d==null),["scenesAndDirtyUnchanged"]=scenes,["selectionUnchanged"]=selection,["fixedFilesUnchanged"]=files};
                Need(scenes&&selection&&files,"Consumer wrapper changed an original scene/selection/fixed file.");
            }
            catch(Exception cleanup){_report["status"]="FAIL";_report["cleanupError"]=cleanup.ToString();}
            _report["finishedUtc"]=DateTime.UtcNow.ToString("o");Write();EditorApplication.Exit((string)_report["status"]==Success?0:1);
        }
    }
}
#endif
