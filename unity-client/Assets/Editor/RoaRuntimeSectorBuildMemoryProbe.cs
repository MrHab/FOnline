#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using Debug=UnityEngine.Debug;

namespace RealmOfAshes.EditorTools
{
    // Run only through an owned controller with baseline backups and OS sampling.
    public static class RoaRuntimeSectorBuildMemoryProbe
    {
        const string RequestEnvironment="ROA_RUNTIME_SECTOR_BUILD_MEMORY_PROBE_REQUEST";
        const string Authoring="unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json";
        const string Staged="unity-client/Assets/Art/Kromka/BuildOnlySectorSurfaces.json";
        const string Folder="unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors";
        const string PlayReceipt="unity-client/Library/RuntimeSectorPlayCatalog.json";
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Sector build memory probe: "+message);}
        static string Hex(byte[] bytes)=>BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
        static string Hash(string path){using(var hash=SHA256.Create())using(var stream=File.OpenRead(path))return Hex(hash.ComputeHash(stream));}
        static string DocumentHash(string document)
        {
            using(var hash=SHA256.Create())
            {
                using(var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false),16384,true))
                {
                    writer.Write(document);writer.Flush();stream.FlushFinalBlock();
                    return Hex(hash.Hash);
                }
            }
        }
        static string BoundPath(string root,string relative)
        {
            Need(!Path.IsPathRooted(relative),"absolute binding path");
            string path=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
            Need(path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"binding escapes repository");
            return path;
        }
        static string OutputPath(string root,string value)
        {
            Need(!string.IsNullOrEmpty(value),"missing output path");
            string path=Path.GetFullPath(value);
            string output=Path.Combine(root,"output","acceptance")+Path.DirectorySeparatorChar;
            Need(path.StartsWith(output,StringComparison.OrdinalIgnoreCase),"path must be under output/acceptance");
            return path;
        }
        static Dictionary<string,string> Bindings(JObject request,string root)
        {
            Need(request["sourceBindings"] is JObject,"sourceBindings object missing");
            var bindings=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var property in ((JObject)request["sourceBindings"]).Properties())
            {
                string key=property.Name;
                Need(key.IndexOf('\\')<0,"binding paths must use forward slashes");
                BoundPath(root,key);
                bool runtimeLeaf=key.StartsWith(Folder+"/",StringComparison.Ordinal)&&key.Substring(Folder.Length+1).IndexOf('/')<0;
                Need(key==Authoring||key==Authoring+".meta"||key==Staged||key==Staged+".meta"||key==Folder+".meta"||key==PlayReceipt||runtimeLeaf,"binding outside touched scopes "+key);
                if(runtimeLeaf)Need(key.EndsWith(".json",StringComparison.Ordinal)||key.EndsWith(".meta",StringComparison.Ordinal),"unexpected runtime leaf "+key);
                string expected=null;
                if(property.Value.Type!=JTokenType.Null)
                {
                    Need(property.Value.Type==JTokenType.String,"binding must be SHA256 or null "+key);
                    expected=property.Value.Value<string>();
                    Need(expected.Length==64&&expected.All(Uri.IsHexDigit),"invalid binding SHA256 "+key);
                    expected=expected.ToLowerInvariant();
                }
                bindings.Add(key,expected);
            }
            Need(bindings.Count<=512,"binding leaf limit exceeded");
            foreach(string required in new[]{Authoring,Authoring+".meta",Folder+".meta",Folder+"/index.json",Folder+"/index.json.meta"})
                Need(bindings.TryGetValue(required,out var hash)&&hash!=null,"required present binding "+required);
            foreach(string absent in new[]{Staged,Staged+".meta"})
                Need(bindings.ContainsKey(absent)&&bindings[absent]==null,"required absent binding "+absent);
            Need(bindings.ContainsKey(PlayReceipt),"Play receipt present/absent binding missing");
            return bindings;
        }
        static bool CheckBindings(string root,Dictionary<string,string> bindings,JArray rows)
        {
            bool same=true;
            foreach(var binding in bindings.OrderBy(p=>p.Key,StringComparer.Ordinal))
            {
                string path=BoundPath(root,binding.Key);
                string actual=File.Exists(path)?Hash(path):null;
                bool equal=string.Equals(actual,binding.Value,StringComparison.Ordinal);
                rows.Add(new JObject{["path"]=binding.Key,["expectedSHA256"]=binding.Value,["actualSHA256"]=actual,["pass"]=equal});
                same&=equal;
            }
            string folder=BoundPath(root,Folder);
            if(!Directory.Exists(folder)||Directory.GetDirectories(folder).Length!=0)same=false;
            else foreach(string file in Directory.GetFiles(folder))
            {
                string relative=Folder+"/"+Path.GetFileName(file);
                if(!bindings.ContainsKey(relative))
                {
                    rows.Add(new JObject{["path"]=relative,["pass"]=false,["reason"]="unbound runtime leaf preserved"});
                    same=false;
                }
            }
            return same;
        }
        static void RestoreOwnedMove(string root,Dictionary<string,string> bindings)
        {
            string authoring=BoundPath(root,Authoring),staged=BoundPath(root,Staged);
            bool authoringFile=File.Exists(authoring),authoringMeta=File.Exists(authoring+".meta");
            bool stagedFile=File.Exists(staged),stagedMeta=File.Exists(staged+".meta");
            if(authoringFile&&authoringMeta&&!stagedFile&&!stagedMeta)return;
            Need(!authoringFile&&!authoringMeta&&stagedFile&&stagedMeta,"ambiguous authoring move; preserved for controller");
            Need(Hash(staged)==bindings[Authoring]&&Hash(staged+".meta")==bindings[Authoring+".meta"],"staged bytes differ from owned baseline; preserved for controller");
            RoaRuntimeSectorCatalogBuild.RestoreAuthoringCatalog();
        }
        static object Call(string method,params object[] args)
        {
            var entry=typeof(RoaRuntimeSectorCatalogBuild).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static);
            Need(entry!=null,"missing actual build helper "+method);
            try{return entry.Invoke(null,args);}
            catch(TargetInvocationException error){throw error.InnerException??error;}
        }
        static void Pass(JArray rows,string name,Action action)
        {
            action();rows.Add(new JObject{["name"]=name,["status"]="PASS"});
        }
        static void Reject(JArray rows,string name,Action action)
        {
            bool rejected=false;
            try{action();}catch(InvalidOperationException){rejected=true;}
            Need(rejected,"negative accepted "+name);
            rows.Add(new JObject{["name"]=name,["status"]="PASS_REJECTED"});
        }
        static string Profile(string id,string extra="")=>"{\"zoneId\":"+JsonConvert.ToString(id)+",\"locationId\":"+JsonConvert.ToString(id)+",\"mapMinX\":0,\"mapMinY\":0,\"mapSpan\":20,\"width\":320,\"depth\":320,\"gain\":160,\"datum\":0"+extra+"}";
        sealed class ChunkedReader:StringReader
        {
            public ChunkedReader(string text):base(text){}
            public override int Read(char[] buffer,int index,int count)=>base.Read(buffer,index,Math.Min(count,7));
        }
        static Dictionary<string,JObject> Headers(string catalog)
        {
            using(var reader=new ChunkedReader(catalog))return (Dictionary<string,JObject>)Call("ReadHeaders",RoaSectorProfileSplit.Documents(reader));
        }
        static RoaSectorSurface.Profile TypedFixture()=>new RoaSectorSurface.Profile{
            locationId="typed_fixture",width=1,foundations=new[]{new RoaSectorSurface.Foundation{x=1}},
            waterIndices=new[]{1},groundLattice=new RoaSectorSurface.GroundLattice{vertexBits=new[]{1L}},
            soilGrading=new RoaSurveyedSoilGrading.Data{xs=new[]{1f},cutFillDepths=new[]{.1d}},
            solvedDryRoadRetainingMeshes=new[]{new RoaSolvedDryRoadRetaining.MeshData{requiredCutArea=.1d}},
            stvorConcreteTraffic=new RoaStvorConcreteTraffic.Data{id="public_nonserialized",geometrySHA256="exact"}};
        static void FocusedCases(string directory,JArray rows)
        {
            Need(!Directory.Exists(directory),"fixture directory already exists");Directory.CreateDirectory(directory);
            string first=Profile("decimal",",\"ignored\":{\"exact\":0.1000000000000000055511151231257827021181583404541015625,\"signed\":-0,\"text\":"+JsonConvert.ToString("escaped \\\" } ] [ { \n \u263a")+",\"nested\":[{\"profiles\":[1,2]}]}");
            string second=Profile("second",",\"ignored\":[[],{\"quote\":\"\\\"\"}]");
            string catalog="{\"ignored\":[{\"profiles\":[]}],\"profiles\":[\n"+first+",\r\n"+second+"]}";
            var expected=new[]{first,second};
            Pass(rows,"stream-verbatim-decimals-escaped-nesting-buffer-boundaries",()=>{
                using(var reader=new ChunkedReader(catalog))Need(RoaSectorProfileSplit.Documents(reader).SequenceEqual(expected),"stream document characters changed");
                Need(RoaSectorProfileSplit.Documents(catalog).SequenceEqual(expected),"existing string API differs");
                string file=Path.Combine(directory,"catalog.json");File.WriteAllText(file,catalog,new UTF8Encoding(false));
                Need(RoaSectorProfileSplit.FileDocuments(file).SequenceEqual(expected),"file overload differs");
            });
            foreach(var bad in new Dictionary<string,string>{
                ["bad-separator"]="{\"profiles\":["+first+";"+second+"]}",
                ["double-separator"]="{\"profiles\":["+first+",,"+second+"]}",
                ["truncated-document"]="{\"profiles\":["+first.Substring(0,first.Length-1),
                ["missing-profile-array"]="{\"profiles\":{}}"})
                Reject(rows,bad.Key,()=>{using(var reader=new ChunkedReader(bad.Value))RoaSectorProfileSplit.Documents(reader).ToArray();});
            var headers=Headers(catalog);
            Pass(rows,"actual-header-scan",()=>Need(headers.Count==2&&headers.ContainsKey("decimal")&&headers.ContainsKey("second"),"header coverage differs"));
            Reject(rows,"duplicate-id-before-writes",()=>Headers("{\"profiles\":["+first+","+first+"]}"));
            Reject(rows,"unsafe-id-before-writes",()=>Headers("{\"profiles\":["+Profile("bad/name")+"]}"));
            foreach(string invalid in new[]{".","..","InDeX","trailing.","trailing ","bad\\name","bad"+Path.GetInvalidFileNameChars().First(c=>c!='/'&&c!='\\')+"name"})
                Reject(rows,"unsafe-filename-"+JsonConvert.ToString(invalid),()=>Headers("{\"profiles\":["+Profile(invalid)+"]}"));
            Reject(rows,"case-insensitive-filename-collision-before-writes",()=>Headers("{\"profiles\":["+first+","+Profile("DECIMAL")+"]}"));
            Reject(rows,"empty-catalog",()=>Headers("{\"profiles\":[]}"));
            Reject(rows,"unknown-second-pass-id",()=>Call("CheckedHeader",Profile("unknown"),headers,new HashSet<string>(StringComparer.Ordinal)));
            Reject(rows,"duplicate-second-pass-id",()=>Call("CheckedHeader",first,headers,new HashSet<string>(new[]{"decimal"},StringComparer.Ordinal)));
            Reject(rows,"changed-second-pass-header",()=>Call("CheckedHeader",Profile("decimal").Replace("\"width\":320","\"width\":321"),headers,new HashSet<string>(StringComparer.Ordinal)));
            Reject(rows,"missing-profile-coverage",()=>Call("CheckCoverage",new HashSet<string>(new[]{"decimal"},StringComparer.Ordinal),headers.Keys,"fixture coverage"));
            Reject(rows,"extra-profile-coverage",()=>Call("CheckCoverage",new HashSet<string>(new[]{"decimal","second","extra"},StringComparer.Ordinal),headers.Keys,"fixture coverage"));
            string files=Path.Combine(directory,"generated");Directory.CreateDirectory(files);
            File.WriteAllText(Path.Combine(files,"decimal.json"),first);
            Pass(rows,"known-generated-file",()=>Call("CheckFiles",files,headers.Keys));
            File.WriteAllText(Path.Combine(files,"unknown.json"),Profile("unknown"));
            Reject(rows,"unknown-generated-file",()=>Call("CheckFiles",files,headers.Keys));
            Pass(rows,"parameterless-reflection-entry-preserved",()=>Need(typeof(RoaRuntimeSectorCatalogBuild).GetConstructor(Type.EmptyTypes)!=null,"parameterless constructor missing"));
            Pass(rows,"all-public-dto-fields-equal",()=>Call("CompareProfiles",TypedFixture(),TypedFixture()));
            Reject(rows,"nested-float-ieee-change",()=>{var changed=TypedFixture();changed.foundations[0].x=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f)+1);Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"double-ieee-change",()=>{var changed=TypedFixture();changed.solvedDryRoadRetainingMeshes[0].requiredCutArea=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(.1d)+1);Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"float-signed-zero-change",()=>{var left=TypedFixture();var right=TypedFixture();left.width=0;right.width=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));Call("CompareProfiles",left,right);});
            Reject(rows,"public-nonserialized-descriptor-change",()=>{var changed=TypedFixture();changed.stvorConcreteTraffic.geometrySHA256="changed";Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"array-coverage-change",()=>{var changed=TypedFixture();changed.foundations=Array.Empty<RoaSectorSurface.Foundation>();Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"long-array-one-bit-change",()=>{var changed=TypedFixture();changed.groundLattice.vertexBits[0]^=1;Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"int-array-one-bit-change",()=>{var changed=TypedFixture();changed.waterIndices[0]^=1;Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"float-array-one-bit-change",()=>{var changed=TypedFixture();changed.soilGrading.xs[0]=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f)+1);Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"double-array-one-bit-change",()=>{var changed=TypedFixture();changed.soilGrading.cutFillDepths[0]=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(.1d)+1);Call("CompareProfiles",TypedFixture(),changed);});
            Reject(rows,"float-array-negative-zero-change",()=>{var left=TypedFixture();var right=TypedFixture();left.soilGrading.xs[0]=0;right.soilGrading.xs[0]=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));Call("CompareProfiles",left,right);});
            Reject(rows,"double-array-negative-zero-change",()=>{var left=TypedFixture();var right=TypedFixture();left.soilGrading.cutFillDepths[0]=0;right.soilGrading.cutFillDepths[0]=BitConverter.Int64BitsToDouble(long.MinValue);Call("CompareProfiles",left,right);});
            long arrayAllocations=0;
            Pass(rows,"primitive-array-comparison-bounded-allocation",()=>{
                const int count=131072;var left=TypedFixture();var right=TypedFixture();
                left.waterIndices=new int[count];right.waterIndices=new int[count];
                left.groundLattice.vertexBits=new long[count];right.groundLattice.vertexBits=new long[count];
                left.soilGrading.xs=new float[count];right.soilGrading.xs=new float[count];
                left.soilGrading.cutFillDepths=new double[count];right.soilGrading.cutFillDepths=new double[count];
                long before=GC.GetAllocatedBytesForCurrentThread();Call("CompareProfiles",left,right);
                arrayAllocations=GC.GetAllocatedBytesForCurrentThread()-before;
                Need(arrayAllocations<262144,"primitive comparison allocates per numeric element");
            });
            ((JObject)rows[rows.Count-1])["managedAllocatedBytesCurrentThread"]=arrayAllocations;
        }
        static void VerbatimProductionFiles(string root,JArray rows)
        {
            var ids=new HashSet<string>(StringComparer.Ordinal);var headers=new JArray();
            foreach(string document in RoaSectorProfileSplit.FileDocuments(BoundPath(root,Authoring)))
            {
                var header=RoaSectorProfileSplit.Header(document);string id=(string)Call("Identity",header);
                Need(!string.IsNullOrEmpty(id)&&id.IndexOfAny(new[]{'/','\\'})<0&&ids.Add(id),"invalid production split identity");
                string file=BoundPath(root,Folder+"/"+id+".json");string expected=DocumentHash(document);
                Need(File.Exists(file)&&Hash(file)==expected,"production split is not already verbatim "+id);
                headers.Add(header);rows.Add(new JObject{["id"]=id,["bytes"]=new FileInfo(file).Length,["sha256"]=expected,["verbatim"]=true});
            }
            var files=Directory.GetFiles(BoundPath(root,Folder),"*.json").Select(Path.GetFileNameWithoutExtension).Where(id=>id!="index");
            Need(ids.Count>0&&ids.SetEquals(files),"production split file coverage differs");
            string index=new JObject{["profiles"]=headers}.ToString(Formatting.None);
            Need(Hash(BoundPath(root,Folder+"/index.json"))==DocumentHash(index),"production index would change bytes");
        }
        [MenuItem("Realm of Ashes/Checks/Runtime sector build memory")]
        public static void Run()
        {
            string reportPath=null,root=null,rollback=null,rollbackHash=null;Dictionary<string,string> bindings=null;
            bool reportOwned=false,constructorAttempted=false;
            var timer=Stopwatch.StartNew();var report=new JObject{["schema"]="roa.runtimeSectorBuildMemoryProbe.v1",["status"]="RUNNING_NOT_ACCEPTED",
                ["focusedCases"]=new JArray(),["phases"]=new JArray(),["productionVerbatimFiles"]=new JArray(),["bindingsBefore"]=new JArray(),["bindingsAfterFixtures"]=new JArray(),["bindingsAfter"]=new JArray(),
                ["constructorReturned"]=false,["disposed"]=false,["forcedGarbageCollection"]=false,["runtimeCodecChanged"]=false,
                ["externalOsPeaks"]="MEASURED_BY_OWNED_CONTROLLER_NOT_THIS_PROBE"};
            Action<string,string,int> observe=null;
            try
            {
                Need(!AssetDatabase.IsAssetImportWorkerProcess()&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer,"owned idle Edit session required");
                root=Directory.GetParent(Directory.GetParent(Application.dataPath).FullName).FullName;
                string requestPath=OutputPath(root,Environment.GetEnvironmentVariable(RequestEnvironment));
                var request=JObject.Parse(File.ReadAllText(requestPath));
                Need(request.Value<string>("schema")=="roa.runtimeSectorBuildMemoryProbeRequest.v1","request schema differs");
                reportPath=OutputPath(root,request.Value<string>("reportPath"));
                rollback=OutputPath(root,request.Value<string>("rollbackManifestPath"));
                Need(reportPath!=requestPath&&reportPath!=rollback&&!File.Exists(reportPath)&&!File.Exists(reportPath+".phases.ndjson"),"output exists or aliases immutable input");
                Need(File.Exists(rollback),"owned rollback manifest missing");rollbackHash=Hash(rollback);
                bindings=Bindings(request,root);
                report["requestPath"]=requestPath;report["requestSHA256"]=Hash(requestPath);report["rollbackManifestPath"]=rollback;report["rollbackManifestSHA256"]=rollbackHash;
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                using(var output=new StreamWriter(new FileStream(reportPath,FileMode.CreateNew,FileAccess.Write,FileShare.Read)))output.Write(report.ToString());
                reportOwned=true;
                using(var phases=new FileStream(reportPath+".phases.ndjson",FileMode.CreateNew,FileAccess.Write,FileShare.Read)){}
                observe=(phase,id,verified)=>{
                    var row=new JObject{["utc"]=DateTime.UtcNow.ToString("O"),["phase"]=phase,["id"]=id,["verified"]=verified,["elapsedMs"]=timer.Elapsed.TotalMilliseconds,
                        ["managedLiveBytes"]=GC.GetTotalMemory(false),["unityAllocatedBytes"]=Profiler.GetTotalAllocatedMemoryLong(),
                        ["unityReservedBytes"]=Profiler.GetTotalReservedMemoryLong(),["unityUnusedReservedBytes"]=Profiler.GetTotalUnusedReservedMemoryLong()};
                    ((JArray)report["phases"]).Add(row);
                    File.AppendAllText(reportPath+".phases.ndjson",row.ToString(Formatting.None)+Environment.NewLine);
                    Debug.Log("[SECTOR BUILD MEMORY] "+row.ToString(Formatting.None));
                };
                Need(CheckBindings(root,bindings,(JArray)report["bindingsBefore"]),"input bindings differ before work");
                FocusedCases(reportPath+".fixtures",(JArray)report["focusedCases"]);
                Need(CheckBindings(root,bindings,(JArray)report["bindingsAfterFixtures"]),"focused controls changed production source bytes");
                observe("production-verbatim-before",null,0);
                VerbatimProductionFiles(root,(JArray)report["productionVerbatimFiles"]);
                observe("production-verbatim-after",null,0);
                File.WriteAllText(reportPath,report.ToString());
                constructorAttempted=true;
                using(var build=new RoaRuntimeSectorCatalogBuild(observe))
                {
                    report["constructorReturned"]=true;observe("constructor-returned",null,((JArray)report["productionVerbatimFiles"]).Count);
                    Need(!File.Exists(BoundPath(root,Authoring))&&File.Exists(BoundPath(root,Staged)),"constructor did not stage authoring");
                    Need(Hash(BoundPath(root,Staged))==bindings[Authoring]&&Hash(BoundPath(root,Staged+".meta"))==bindings[Authoring+".meta"],"staged authoring bytes/meta differ");
                }
                report["disposed"]=true;observe("disposed",null,((JArray)report["productionVerbatimFiles"]).Count);
                report["status"]="PASS_SCOPED_EDITOR_SECTOR_BUILD";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                bool restored=false;
                if(bindings!=null)
                {
                    try
                    {
                        if(constructorAttempted)RestoreOwnedMove(root,bindings);
                        restored=CheckBindings(root,bindings,(JArray)report["bindingsAfter"]);
                        Need(restored,"source bytes/absence/inventory changed; preserved for controller");
                        Need(Hash(rollback)==rollbackHash,"rollback manifest changed");
                    }
                    catch(Exception error){report["status"]="FAIL";report["cleanupError"]=error.ToString();Debug.LogException(error);}
                }
                report["cleanup"]=new JObject{["sourceExactRestored"]=restored,["unknownChangesOverwrittenOrDeleted"]=false,["sceneOrProjectSettingsModified"]=false};
                report["measurementLimits"]="Managed live and Unity tracked phase snapshots are not native/RSS peaks. Correlate UTC phase NDJSON with the owned controller's sampled OS/process telemetry; sampled maxima can miss shorter spikes. This is scoped Editor build verification, not Full WebGL/player acceptance.";
                report["finishedUtc"]=DateTime.UtcNow.ToString("O");
                if(reportOwned)File.WriteAllText(reportPath,report.ToString());
                Debug.Log("[SECTOR BUILD MEMORY] "+report["status"]+" "+reportPath);
                if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS_SCOPED_EDITOR_SECTOR_BUILD"?0:1);
            }
        }
    }
}
#endif
