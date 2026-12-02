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
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Explicit Edit-only CPU-array probe. No scene loading, rendering, Play or server.
    public static class RoaBankPaintOptimizationProbe
    {
        const string OriginalTerrainSha = "ceebb64e94b614b3d4e6075a242ed1fc974cfb5f72a2b643829680bc7fdffec6";
        const string OriginalSurfaceSha = "9cdec688aee9a2f7374d43be975e3c15e04d4f53550fe1311a9273d4064e2234";
        const string OriginalShoreSha = "d6f427b2cc0305e7dd91b547896fdc7c091e046a42c26decd3cbbf52ee46a74a";
        const string OriginalMethodSha = "c79b88c1068a0c480c0e7e4a4cfb4a34c992b362bba3de1ffc344b95a8762b78";
        static readonly string Work = Path.GetFullPath(Path.Combine(Application.dataPath,"../Logs/game-quality-goal/bank-paint-focused-v1"));
        static readonly string[] SourceFiles = {
            "Assets/Scripts/World/RoaLocalTerrain.cs", "Assets/Scripts/World/RoaSectorSurface.cs",
            "Assets/Scripts/World/RoaStvorShoreSand.cs", "Assets/Editor/RoaBankPaintOptimizationProbe.cs",
            "Assets/Resources/RealmOfAshes/RuntimeSectors/settlement.json",
            "Assets/Resources/RealmOfAshes/RuntimeSectors/index.json",
            "Assets/Resources/RealmOfAshes/GlobalMapRelief.asset", "Assets/Resources/RealmOfAshes/StvorHydrology.json" };
        static void Need(bool ok,string text) { if(!ok)throw new InvalidOperationException("Bank paint probe: "+text); }
        static string SHA(byte[] bytes) { using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
        static string FileSHA(string file) { using(var h=SHA256.Create())using(var s=File.OpenRead(file))return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant(); }
        static double Milliseconds(long ticks) => ticks*(1000.0/System.Diagnostics.Stopwatch.Frequency);
        static JObject Sources() { var j=new JObject();foreach(string f in SourceFiles)j[f]=FileSHA(Path.GetFullPath(Path.Combine(Application.dataPath,"..",f)));return j; }
        static JArray Assemblies() { return new JArray(new[]{typeof(RoaLocalTerrain).Assembly,typeof(RoaBankPaintOptimizationProbe).Assembly}.Distinct().Select(a=>new JObject{["name"]=a.FullName,["loadedModuleVersionId"]=a.ManifestModule.ModuleVersionId.ToString(),["path"]=a.Location,["diskSha256"]=FileSHA(a.Location)})); }
        static byte[] Bytes(Color32[] colors) { var b=new byte[colors.Length*4];for(int i=0;i<colors.Length;i++){b[i*4]=colors[i].r;b[i*4+1]=colors[i].g;b[i*4+2]=colors[i].b;b[i*4+3]=colors[i].a;}return b; }
        static byte[] FloatBytes(float[] values) { var b=new byte[values.Length*4];Buffer.BlockCopy(values,0,b,0,b.Length);return b; }
        static Color32[] Input(int size) { var p=new Color32[size*size];for(int i=0;i<p.Length;i++)p[i]=new Color32((byte)(i*13+17),(byte)(i*7+59),(byte)(i*23+101),(byte)(i*31+55));return p; }
        static void Set(object o,string name,object v) { var f=o.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);Need(f!=null,"missing production field "+name);f.SetValue(o,v); }
        static Dictionary<string,object> SceneState() { var s=SceneManager.GetActiveScene();return new Dictionary<string,object>{{"path",s.path},{"dirty",s.isDirty},{"count",SceneManager.sceneCount}}; }
        static void RemoveOwnedProfileKeys(IEnumerable<RoaSectorSurface.Profile> owned)
        {
            // Do not clear caches that belong to the user's open Editor scene.
            var set=new HashSet<RoaSectorSurface.Profile>(owned);
            foreach(var f in typeof(RoaSectorSurface).GetFields(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic))
                if(typeof(IDictionary).IsAssignableFrom(f.FieldType) && f.GetValue(null) is IDictionary dictionary)
                { var remove=new List<object>();foreach(object key in dictionary.Keys)if(key is RoaSectorSurface.Profile p&&set.Contains(p))remove.Add(key);foreach(object key in remove)dictionary.Remove(key); }
        }
        sealed class Fixture
        {
            public string Id;public int Size;public RoaSectorSurface.Profile Profile;
        }
        static RoaSectorSurface.Point P(float x,float z,float h=0) => new RoaSectorSurface.Point{x=x,z=z,h=h};
        static RoaSectorSurface.Profile EdgeProfile(string id,RoaSectorSurface.Edge[] visible,RoaSectorSurface.Edge[] water)
        {
            return new RoaSectorSurface.Profile{locationId=id,zoneId="bank-focused-edge",width=160,depth=160,mapMinX=200,mapMinY=140,mapSpan=20,gain=80,datum=-.23898f,
                visibleShore=visible,waterEdges=water,waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>(),foundations=Array.Empty<RoaSectorSurface.Foundation>(),
                roads=Array.Empty<RoaSectorSurface.Route>(),bridges=Array.Empty<RoaSectorSurface.Route>(),corridors=Array.Empty<RoaSectorSurface.Corridor>()};
        }
        static IEnumerable<Fixture> Fixtures(RoaSectorSurface.Profile real)
        {
            yield return new Fixture{Id="settlement-1024",Size=1024,Profile=real};
            yield return new Fixture{Id="settlement-512",Size=512,Profile=real};
            var line=new RoaSectorSurface.Edge{a=P(-35,0),b=P(35,0)};
            var zero=new RoaSectorSurface.Edge{a=P(0,0),b=P(0,0)};
            var tie=new RoaSectorSurface.Edge{a=P(-35,0,4),b=P(35,0,4)};
            yield return new Fixture{Id="empty-visible",Size=64,Profile=EdgeProfile("empty-visible",Array.Empty<RoaSectorSurface.Edge>(),new[]{line})};
            yield return new Fixture{Id="water-fallback",Size=64,Profile=EdgeProfile("water-fallback",null,new[]{line})};
            yield return new Fixture{Id="degenerate",Size=64,Profile=EdgeProfile("degenerate",new[]{zero},Array.Empty<RoaSectorSurface.Edge>())};
            yield return new Fixture{Id="earliest-equal-edge",Size=64,Profile=EdgeProfile("earliest-equal-edge",new[]{line,tie},Array.Empty<RoaSectorSurface.Edge>())};
            yield return new Fixture{Id="boundary",Size=64,Profile=EdgeProfile("boundary",new[]{new RoaSectorSurface.Edge{a=P(-80,-80),b=P(-80,80)}},Array.Empty<RoaSectorSurface.Edge>())};
            yield return new Fixture{Id="off-grid",Size=64,Profile=EdgeProfile("off-grid",new[]{new RoaSectorSurface.Edge{a=P(500,500),b=P(501,501)}},Array.Empty<RoaSectorSurface.Edge>())};
        }
        static JObject Actual(Fixture f,out byte[] albedo,out byte[] bank)
        {
            GameObject go=null;
            try {
                go=new GameObject("OwnedBankPaintFocus"){hideFlags=HideFlags.HideAndDontSave};var t=go.AddComponent<RoaLocalTerrain>();
                var pixels=Input(f.Size);var mask=new Color32[pixels.Length];
                Set(t,"_visualWidth",f.Profile.width);Set(t,"_visualDepth",f.Profile.depth);Set(t,"_textureSize",f.Size);Set(t,"_riverBankPixels",mask);
                var m=typeof(RoaLocalTerrain).GetMethod("PaintSectorBanks",BindingFlags.Instance|BindingFlags.NonPublic);Need(m!=null,"production bank method absent");
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                try { m.Invoke(t,new object[]{pixels,f.Profile}); }catch(TargetInvocationException e){throw e.InnerException??e;}
                double ms=Milliseconds(System.Diagnostics.Stopwatch.GetTimestamp()-began);
                albedo=Bytes(pixels);bank=Bytes(mask);
                return new JObject{["totalElapsedMs"]=ms,["albedoSha256"]=SHA(albedo),["bankSha256"]=SHA(bank),["pixels"]=pixels.Length};
            }
            finally { if(go!=null)Object.DestroyImmediate(go); }
        }
        static JObject Oracle(Fixture f,byte[] actualAlbedo,byte[] actualBank,out byte[] sampledHeights)
        {
            var o=new FrozenBankOracle{_visualWidth=f.Profile.width,_visualDepth=f.Profile.depth,_textureSize=f.Size,_riverBankPixels=new Color32[f.Size*f.Size],SampledHeights=Enumerable.Repeat(float.NaN,f.Size*f.Size).ToArray()};
            var pixels=Input(f.Size);o.Paint(pixels,f.Profile);
            var a=Bytes(pixels);var b=Bytes(o._riverBankPixels);
            Need(a.SequenceEqual(actualAlbedo)&&b.SequenceEqual(actualBank),"frozen oracle differs from actual production bank: "+f.Id);
            sampledHeights=FloatBytes(o.SampledHeights);
            return new JObject{["distanceLoopElapsedMs"]=o.DistanceMilliseconds,["heightLoopElapsedMs"]=o.HeightMilliseconds,["heightCalls"]=o.HeightCalls,
                ["shoreEdges"]=o.EdgeCount,["distanceCandidateVisits"]=o.DistanceCandidateVisits,["sampledHeightSha256"]=SHA(sampledHeights),["sampledHeightByteOrder"]=BitConverter.IsLittleEndian?"float32-little-endian":"float32-big-endian",
                ["unqueriedHeightValue"]="NaN",["allQueriedHeightsFinite"]=true,["exactOutputMatchesActualProduction"]=true,["immutableOriginalBankMethodSha256"]=OriginalMethodSha};
        }
        [MenuItem("Realm of Ashes/Diagnostics/Bank paint/Capture immutable baseline")]
        public static void CaptureBaseline() => Run(true);
        [MenuItem("Realm of Ashes/Diagnostics/Bank paint/Verify optimized equality")]
        public static void VerifyOptimized() => Run(false);
        static void Run(bool baseline)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Edit mode required");Directory.CreateDirectory(Work);
            string reportFile=Path.Combine(Work,baseline?"baseline.json":"optimized-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff")+".json");
            Need(!File.Exists(reportFile),"refusing overwrite "+reportFile);
            JObject prior=baseline?null:JObject.Parse(File.ReadAllText(Path.Combine(Work,"baseline.json")));
            var before=Sources();if(baseline){Need((string)before[SourceFiles[0]]==OriginalTerrainSha,"baseline requires immutable original production Terrain");Need((string)before[SourceFiles[1]]==OriginalSurfaceSha,"baseline requires immutable original production Surface");Need((string)before[SourceFiles[2]]==OriginalShoreSha,"baseline requires immutable original production ShoreSand");}
            var sceneBefore=SceneState();var owned=new List<RoaSectorSurface.Profile>();var rows=new JArray();
            var report=new JObject{["schema"]="roa.bankPaintFocused.v1",["mode"]=baseline?"BASELINE":"OPTIMIZED_EQUALITY",["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("O"),
                ["sourceSha256Before"]=before,["loadedAssembliesBefore"]=Assemblies(),["sceneBefore"]=JObject.FromObject(sceneBefore),["rows"]=rows,["limitations"]="Elapsed, not CPU. Frozen oracle retains original bank arithmetic and adds outer-loop timers/counters plus per-query float Height recording/finite assertion. Oracle runs after actual production and may see warm derived caches; its timed height loop includes that diagnostic overhead. Do not infer cold-start speedup from oracle/production timing. No GPU, texture uploads, scene load, Play, server or authored writes."};
            try {
                var real=new RoaRuntimeSectorCatalog().Find("settlement");Need(real!=null,"runtime settlement absent");owned.Add(real);
                report["settlementShoreSandActive"]=RoaStvorShoreSand.Active(real);Need(!RoaStvorShoreSand.Active(real),"fixture changed: settlement sand active");
                foreach(var f in Fixtures(real)) {
                    if(!owned.Contains(f.Profile))owned.Add(f.Profile);
                    var row=Actual(f,out byte[] a,out byte[] b);row["id"]=f.Id;row["size"]=f.Size;row["profileLocationId"]=f.Profile.locationId;
                    if(baseline) {
                        // Write the old production output before invoking the independent timing oracle.
                        string af=Path.Combine(Work,f.Id+".albedo.rgba"),bf=Path.Combine(Work,f.Id+".bank.rgba");Need(!File.Exists(af)&&!File.Exists(bf),"immutable raw baseline already exists");
                        File.WriteAllBytes(af,a);File.WriteAllBytes(bf,b);row["albedoFile"]=af;row["bankFile"]=bf;
                        row["originalLoopOracle"]=Oracle(f,a,b,out byte[] heights);
                        string hf=Path.Combine(Work,f.Id+".height.f32");Need(!File.Exists(hf),"immutable height baseline already exists");File.WriteAllBytes(hf,heights);row["sampledHeightFile"]=hf;
                    } else {
                        var old=((JArray)prior["rows"]).OfType<JObject>().Single(x=>(string)x["id"]==f.Id);
                        byte[] ba=File.ReadAllBytes((string)old["albedoFile"]),bb=File.ReadAllBytes((string)old["bankFile"]);
                        Need(SHA(ba)==(string)old["albedoSha256"]&&SHA(bb)==(string)old["bankSha256"],"baseline bytes changed");
                        Need(a.SequenceEqual(ba)&&b.SequenceEqual(bb),"byte inequality "+f.Id);row["byteExactAgainstOldProduction"]=true;row["baselineTotalElapsedMs"]=old["totalElapsedMs"];
                    }
                    rows.Add(row);File.WriteAllText(Path.Combine(Work,baseline?"baseline-progress.json":"optimized-progress.json"),report.ToString());
                }
                report["status"]="PASS";
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();throw;}
            finally {
                RemoveOwnedProfileKeys(owned);var after=Sources();report["sourceSha256After"]=after;report["loadedAssembliesAfter"]=Assemblies();
                bool same=JToken.DeepEquals(before,after);report["sourceUnchangedDuringProbe"]=same;
                var sceneAfter=SceneState();bool sameScene=JToken.DeepEquals(JObject.FromObject(sceneBefore),JObject.FromObject(sceneAfter));report["sceneAfter"]=JObject.FromObject(sceneAfter);report["sceneUnchanged"]=sameScene;
                if(!same||!sameScene)report["status"]="FAIL_RESTORATION_OR_SOURCE_CHANGE";report["finishedUtc"]=DateTime.UtcNow.ToString("O");File.WriteAllText(reportFile,report.ToString());
                Need(same&&sameScene,"source/scene changed during probe");
            }
        }
        sealed class FrozenBankOracle
        {
            public int _textureSize;public float _visualWidth,_visualDepth;public Color32[] _riverBankPixels;
            public float[] SampledHeights;
            public double DistanceMilliseconds,HeightMilliseconds;public long DistanceCandidateVisits;public int EdgeCount,HeightCalls;
        public void Paint(Color32[] pixels,RoaSectorSurface.Profile sector)
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            const float band=6;
            var distances=new float[pixels.Length];var levels=new float[pixels.Length];
            for(int i=0;i<distances.Length;i++)distances[i]=band;
            foreach(RoaSectorSurface.Edge edge in sector.visibleShore??sector.waterEdges)
            {
                int left=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(edge.a.x,edge.b.x)-band)/_visualWidth+.5f)*(_textureSize-1)));
                int right=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(edge.a.x,edge.b.x)+band)/_visualWidth+.5f)*(_textureSize-1)));
                int bottom=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(edge.a.z,edge.b.z)-band)/_visualDepth+.5f)*(_textureSize-1)));
                int top=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(edge.a.z,edge.b.z)+band)/_visualDepth+.5f)*(_textureSize-1)));
                EdgeCount++; DistanceCandidateVisits += (long)System.Math.Max(0,right-left+1)*System.Math.Max(0,top-bottom+1);
                Vector2 a=new Vector2(edge.a.x,edge.a.z),delta=new Vector2(edge.b.x-edge.a.x,edge.b.z-edge.a.z);
                for(int row=bottom;row<=top;row++)for(int column=left;column<=right;column++)
                {
                    Vector2 point=new Vector2((column/(_textureSize-1f)-.5f)*_visualWidth,(row/(_textureSize-1f)-.5f)*_visualDepth);
                    float t=Mathf.Clamp01(Vector2.Dot(point-a,delta)/Mathf.Max(.00001f,delta.sqrMagnitude));
                    float d=Vector2.Distance(point,a+delta*t);int index=row*_textureSize+column;
                    if(d<distances[index]){distances[index]=d;levels[index]=Mathf.Lerp(edge.a.h,edge.b.h,t);}
                }
            }
            DistanceMilliseconds = Milliseconds(System.Diagnostics.Stopwatch.GetTimestamp()-began);
            began = System.Diagnostics.Stopwatch.GetTimestamp();
            RoaGlobalMapRelief relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            for(int i=0;i<pixels.Length;i++)
            {
                if(distances[i]>=band)continue;
                float x=(i%_textureSize/(_textureSize-1f)-.5f)*_visualWidth,z=(i/_textureSize/(_textureSize-1f)-.5f)*_visualDepth;
                HeightCalls++;
                float height=RoaSectorSurface.Height(sector,relief,x,z),rise=height-levels[i];
                SampledHeights[i]=height; Need(float.IsFinite(height),"nonfinite sampled original Height");
                if(rise<-.1f || rise>2)continue;
                float variation=Mathf.PerlinNoise(x*.23f,z*.19f),d=distances[i];
                float wet=(1-Mathf.SmoothStep(0,1,d/Mathf.Lerp(1.4f,2.3f,variation)))*(1-Mathf.SmoothStep(0,1,rise/1.2f));
                float deposit=(1-Mathf.SmoothStep(0,1,d/Mathf.Lerp(4.2f,5.8f,variation)))*.88f;
                _riverBankPixels[i]=new Color32((byte)(wet*255),(byte)(deposit*255),0,255);
                Color32 c=pixels[i];float stain=wet*.24f;
                pixels[i]=new Color32((byte)(c.r*(1-stain)),(byte)(c.g*(1-stain*.88f)),(byte)(c.b*(1-stain*.72f)),c.a);
            }
            HeightMilliseconds = Milliseconds(System.Diagnostics.Stopwatch.GetTimestamp()-began);
        }
        }
    }
}
#endif
