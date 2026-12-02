#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Explicit Edit-only diagnostic: exact old-production Height bits, no rendering or scene load.</summary>
    public static class RoaBankPaintHeightVerifier
    {
        const string TerrainPath = "Assets/Scripts/World/RoaLocalTerrain.cs";
        const string SurfacePath = "Assets/Scripts/World/RoaSectorSurface.cs";
        const string ProbePath = "Assets/Editor/RoaBankPaintOptimizationProbe.cs";
        const string VerifierPath = "Assets/Editor/RoaBankPaintHeightVerifier.cs";
        const string OriginalTerrain = "ceebb64e94b614b3d4e6075a242ed1fc974cfb5f72a2b643829680bc7fdffec6";
        const string OriginalSurface = "9cdec688aee9a2f7374d43be975e3c15e04d4f53550fe1311a9273d4064e2234";
        const string OriginalProbe = "014f193cdbac638e2821c50fca80177d7f35f8a48ce07610e0ec33ed92492616";
        const string ApprovedTerrain = "839e170135a677e6adc094a3e81a1cccb89643ededdc314a8284308c8dc5f12a";
        const string ApprovedSurface = "9446fa9f2453a26004fcff7ab1fe94aa3ab6384164c22d4f908ff01c41d4cde9";
        static readonly string Work = Path.GetFullPath(Path.Combine(Application.dataPath,"../Logs/game-quality-goal/bank-paint-focused-v1"));
        static void Need(bool ok,string message) { if(!ok)throw new InvalidOperationException("Bank Height verifier: "+message); }
        static string Full(string relative) => Path.GetFullPath(Path.Combine(Application.dataPath,"..",relative));
        static string FileSHA(string file) { using(var h=SHA256.Create())using(var stream=File.OpenRead(file))return BitConverter.ToString(h.ComputeHash(stream)).Replace("-","").ToLowerInvariant(); }
        static string SHA(byte[] bytes) { using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
        static string InsideWork(string file)
        {
            string full=Path.GetFullPath(file??string.Empty);
            Need(full.StartsWith(Work+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"baseline sample path escapes owned output");return full;
        }
        static JObject Sources(JObject baselineSources)
        {
            var result=new JObject();foreach(var p in baselineSources.Properties())result[p.Name]=FileSHA(Full(p.Name));
            result[VerifierPath]=FileSHA(Full(VerifierPath));return result;
        }
        static void CheckProvenance(JObject baseline,JObject current)
        {
            Need((string)baseline[TerrainPath]==OriginalTerrain && (string)baseline[SurfacePath]==OriginalSurface && (string)baseline[ProbePath]==OriginalProbe,"baseline was not captured from approved original sources");
            foreach(var p in baseline.Properties()) {
                string expected=p.Name==TerrainPath?ApprovedTerrain:p.Name==SurfacePath?ApprovedSurface:(string)p.Value;
                Need((string)current[p.Name]==expected,"unapproved source/resource change: "+p.Name);
            }
            Need(current.Properties().Count()==baseline.Properties().Count()+1,"unexpected provenance field set");
        }
        static JArray Assemblies() => new JArray(new[]{typeof(RoaLocalTerrain).Assembly,typeof(RoaBankPaintHeightVerifier).Assembly}.Distinct().Select(a=>new JObject {
            ["name"]=a.FullName,["loadedModuleVersionId"]=a.ManifestModule.ModuleVersionId.ToString(),["path"]=a.Location,["diskSha256"]=FileSHA(a.Location)}));
        static JObject SceneState() { var s=SceneManager.GetActiveScene();return new JObject{["path"]=s.path,["dirty"]=s.isDirty,["sceneCount"]=SceneManager.sceneCount}; }
        static void RemoveOwnedProfileKeys(IEnumerable<RoaSectorSurface.Profile> owned)
        {
            var set=new HashSet<RoaSectorSurface.Profile>(owned);
            foreach(var field in typeof(RoaSectorSurface).GetFields(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic))
                if(typeof(IDictionary).IsAssignableFrom(field.FieldType)&&field.GetValue(null) is IDictionary dictionary) {
                    var remove=new List<object>();foreach(object key in dictionary.Keys)if(key is RoaSectorSurface.Profile p&&set.Contains(p))remove.Add(key);
                    foreach(object key in remove)dictionary.Remove(key);
                }
        }
        static object Field(object instance,string name)
        {
            var field=instance.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);Need(field!=null,"frozen fixture field absent: "+name);return field.GetValue(instance);
        }
        static float Call(MethodInfo method,RoaSectorSurface.Profile p,RoaGlobalMapRelief relief,float x,float z,object query)
        {
            try { return (float)method.Invoke(null,new object[]{p,relief,x,z,query}); }
            catch(TargetInvocationException e) { throw e.InnerException??e; }
        }
        [MenuItem("Realm of Ashes/Diagnostics/Bank paint/Verify immutable Height bits")]
        public static void Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Edit mode required");
            string baselineFile=Path.Combine(Work,"baseline.json");string baselineSHA=FileSHA(baselineFile);
            var baseline=JObject.Parse(File.ReadAllText(baselineFile));
            Need((string)baseline["schema"]=="roa.bankPaintFocused.v1"&&(string)baseline["mode"]=="BASELINE"&&(string)baseline["status"]=="PASS","complete successful immutable baseline required");
            Need(baseline.Value<bool>("sourceUnchangedDuringProbe")&&baseline.Value<bool>("sceneUnchanged"),"baseline source/restoration failure");
            var baselineSources=(JObject)baseline["sourceSha256Before"];Need(JToken.DeepEquals(baselineSources,baseline["sourceSha256After"]),"baseline before/after source mismatch");
            var before=Sources(baselineSources);CheckProvenance(baselineSources,before);
            var sceneBefore=SceneState();var owned=new List<RoaSectorSurface.Profile>();var rows=new JArray();var sampleHashes=new Dictionary<string,string>();
            string output=Path.Combine(Work,"height-verification-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff")+".json");Need(!File.Exists(output),"refusing report overwrite");
            var report=new JObject{["schema"]="roa.bankHeightBitVerification.v1",["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("O"),["baselineFile"]=baselineFile,["baselineSha256Before"]=baselineSHA,
                ["sourceSha256Before"]=before,["loadedAssembliesBefore"]=Assemblies(),["sceneBefore"]=sceneBefore,["rows"]=rows,["invocation"]="MethodInfo.Invoke; diagnostic only, not a performance measurement",
                ["limits"]="All finite sampled original Height texels are checked by exact SingleToInt32Bits. NaN sentinels mean unqueried bank pixels and are skipped. One fresh bank-only query context per fixture. Original frozen fixture factory is reused. No scene load, rendering, Play, server, authored writes or public Player API changes. This verifier does not replace raw RGBA equality or actual connected loading acceptance."};
            Exception failure=null;
            try {
                Type queryType=typeof(RoaSectorSurface).GetNestedType("BankHeightQuery",BindingFlags.NonPublic);Need(queryType!=null,"approved bank query type absent");
                var method=typeof(RoaSectorSurface).GetMethod("HeightForBank",BindingFlags.Static|BindingFlags.NonPublic,null,new[]{typeof(RoaSectorSurface.Profile),typeof(RoaGlobalMapRelief),typeof(float),typeof(float),queryType},null);Need(method!=null,"approved internal bank Height wrapper absent");
                var fixtures=typeof(RoaBankPaintOptimizationProbe).GetMethod("Fixtures",BindingFlags.Static|BindingFlags.NonPublic);Need(fixtures!=null,"frozen baseline fixture factory absent");
                var profile=new RoaRuntimeSectorCatalog().Find("settlement");Need(profile!=null,"runtime settlement profile absent");owned.Add(profile);
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Need(relief!=null&&relief.Ready,"authored relief absent");
                var priorRows=((JArray)baseline["rows"]).OfType<JObject>().ToDictionary(r=>(string)r["id"],StringComparer.Ordinal);
                foreach(object fixture in (IEnumerable)fixtures.Invoke(null,new object[]{profile})) {
                    string id=(string)Field(fixture,"Id");int size=(int)Field(fixture,"Size");var p=(RoaSectorSurface.Profile)Field(fixture,"Profile");if(!owned.Contains(p))owned.Add(p);
                    Need(priorRows.TryGetValue(id,out JObject prior),"new/unrecorded fixture: "+id);Need(prior.Value<int>("size")==size&&(string)prior["profileLocationId"]==p.locationId,"fixture identity changed: "+id);
                    var oracle=(JObject)prior["originalLoopOracle"];Need(oracle!=null&&oracle.Value<bool>("allQueriedHeightsFinite"),"finite baseline oracle absent: "+id);
                    Need((string)oracle["sampledHeightByteOrder"]==(BitConverter.IsLittleEndian?"float32-little-endian":"float32-big-endian"),"baseline float byte order differs");
                    string file=InsideWork((string)prior["sampledHeightFile"]);byte[] bytes=File.ReadAllBytes(file);string sha=SHA(bytes);
                    Need(sha==(string)oracle["sampledHeightSha256"]&&bytes.Length==checked(size*size*4),"immutable height bytes changed: "+id);sampleHashes[file]=sha;
                    object query=Activator.CreateInstance(queryType,true);Need(query!=null,"bank context construction failed");
                    var row=new JObject{["id"]=id,["size"]=size,["sampleFile"]=file,["sampleSha256"]=sha,["queriedTexelsVerified"]=0,["nanSentinelsSkipped"]=0};rows.Add(row);
                    int checkedCount=0,skipped=0;
                    for(int i=0;i<size*size;i++) {
                        float expected=BitConverter.ToSingle(bytes,i*4);if(float.IsNaN(expected)){skipped++;continue;}Need(float.IsFinite(expected),"nonfinite baseline Height: "+id+" texel "+i);
                        float x=(i%size/(size-1f)-.5f)*p.width,z=(i/size/(size-1f)-.5f)*p.depth;
                        float actual=Call(method,p,relief,x,z,query);int expectedBits=BitConverter.ToInt32(bytes,i*4),actualBits=BitConverter.SingleToInt32Bits(actual);
                        if(!float.IsFinite(actual)||actualBits!=expectedBits) {
                            row["firstMismatch"]=new JObject{["texel"]=i,["x"]=x,["z"]=z,["expectedBits"]=expectedBits.ToString("x8"),["actualBits"]=actualBits.ToString("x8"),["expected"]=expected,["actual"]=actual};
                            Need(false,"Height bit inequality: "+id+" texel "+i);
                        }
                        checkedCount++;
                    }
                    Need(checkedCount==oracle.Value<int>("heightCalls"),"queried Height count differs: "+id);
                    row["queriedTexelsVerified"]=checkedCount;row["nanSentinelsSkipped"]=skipped;row["byteExactFloatBits"]=true;
                }
                Need(rows.Count==priorRows.Count,"fixed baseline fixture coverage incomplete");report["status"]="PASS";
            }
            catch(Exception e){failure=e;report["status"]="FAIL";report["error"]=e.ToString();}
            finally {
                RemoveOwnedProfileKeys(owned);var after=Sources(baselineSources);report["sourceSha256After"]=after;report["loadedAssembliesAfter"]=Assemblies();
                bool sameSources=JToken.DeepEquals(before,after);report["sourceUnchangedDuringProbe"]=sameSources;
                var sceneAfter=SceneState();bool sameScene=JToken.DeepEquals(sceneBefore,sceneAfter);report["sceneAfter"]=sceneAfter;report["sceneUnchanged"]=sameScene;
                string afterBaseline=FileSHA(baselineFile);bool immutable=afterBaseline==baselineSHA&&sampleHashes.All(p=>FileSHA(p.Key)==p.Value);report["baselineSha256After"]=afterBaseline;report["baselineAndSampleFilesUnchanged"]=immutable;
                if(!sameSources||!sameScene||!immutable){report["status"]="FAIL_RESTORATION_OR_PROVENANCE";if(failure==null)failure=new InvalidOperationException("source, scene or immutable baseline changed");}
                report["finishedUtc"]=DateTime.UtcNow.ToString("O");File.WriteAllText(output,report.ToString());
            }
            if(failure!=null)throw new InvalidOperationException("Bank Height verification failed; "+output,failure);
            Debug.Log("Bank Height bit verification PASS: "+output);
        }
    }
}
#endif
