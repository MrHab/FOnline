#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // DRAFT ONLY. No scene load, source Mesh load, bundle build/publication,
    // runtime-cache mutation, forced GC, preferences or target changes.
    public static class RoaWorldMapCompactHeightProbe
    {
        public static bool IsRunning { get; private set; }
        public static bool LastSucceeded { get; private set; }
        public static string CurrentReportPath { get; private set; }
        static IEnumerator _job;
        static JObject _report;
        static double _deadline;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static TextAsset Asset(byte[] bytes) => new TextAsset(new ReadOnlySpan<byte>(bytes)) { hideFlags = HideFlags.DontSave };
        static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string FileHash(string path) { using var sha = SHA256.Create(); using var file = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant(); }
        static int Word(byte[] bytes, int word) => BitConverter.ToInt32(bytes, checked(word * 4));
        static void SetWord(byte[] bytes, int word, int value) => Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, word * 4, 4);
        static void Reject(Action action, string expected, string label)
        {
            try { action(); }
            catch (InvalidOperationException failure) { Need(failure.Message.Contains(expected), label + " failed for another reason: " + failure); return; }
            throw new InvalidOperationException(label + " was accepted");
        }
        static void Rehash(byte[] bytes)
        { Array.Clear(bytes, 128, 32); using var sha=SHA256.Create(); byte[] hash = sha.ComputeHash(bytes); Buffer.BlockCopy(hash, 0, bytes, 128, 32); }
        static void Mutate(byte[] bytes, string geometry, Action<byte[]> mutate, string expected, string label, bool query = false)
        {
            var changed = (byte[])bytes.Clone(); mutate(changed); Rehash(changed); TextAsset asset = Asset(changed);
            try
            {
                Reject(() => { using var reader = RoaWorldMapPackedHeightIndex.Open(asset, geometry); if (query) reader.TryHeight(1.025f, 1.025f, out _); }, expected, label);
            }
            finally { Object.DestroyImmediate(asset); }
        }
        static Mesh LocalFaces(int faces = 64)
        {
            var mesh = new Mesh { name = "compact-local-csr", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(1, 1, 1), new Vector3(1.125f, 2, 1), new Vector3(1, 3, 1.125f), Vector3.zero, new Vector3(32, 0, 32) };
            mesh.triangles = Enumerable.Range(0, faces).SelectMany(_ => new[] { 0, 1, 2 }).ToArray(); mesh.RecalculateBounds(); return mesh;
        }
        static Mesh LayersAndBroad()
        {
            var mesh = new Mesh { name = "compact-broad-local-hole-layers-thin", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { new Vector3(8.125f,2,8.125f),new Vector3(8.2f,2.01f,8.125f),new Vector3(8.125f,2.02f,8.2f),
                new Vector3(8,3,10.125f),new Vector3(8.075f,3.01f,10.125f),new Vector3(8,3.02f,10.2f),
                new Vector3(0,0,9),new Vector3(32,0,9),new Vector3(0,0,32),Vector3.zero,
                new Vector3(8.125f,5,8.125f),new Vector3(8.2f,5.01f,8.125f),new Vector3(8.125f,5.02f,8.2f),
                new Vector3(3,1,3),new Vector3(3.001f,2,3),new Vector3(3,3,3.0001f) };
            mesh.triangles = new[] {0,1,2,6,7,8,3,4,5,10,11,12,13,14,15,0,0,0}; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh SubMeshes()
        {
            var mesh = new Mesh { name = "compact-u16-six-submeshes-baseVertex", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] {new Vector3(0,0,0),new Vector3(2,1,0),new Vector3(0,2,2),new Vector3(0,4,0),new Vector3(2,5,0),new Vector3(0,6,2)};
            mesh.SetIndexBufferParams(12, IndexFormat.UInt16); mesh.SetIndexBufferData(new ushort[] {0,0,0,0,1,2,0,1,2,0,0,0},0,0,12);
            mesh.subMeshCount = 6; mesh.SetSubMesh(0,new SubMeshDescriptor(3,3){baseVertex=3});
            for(int i=1;i<5;i++)mesh.SetSubMesh(i,new SubMeshDescriptor(6,0)); mesh.SetSubMesh(5,new SubMeshDescriptor(6,3)); mesh.RecalculateBounds(); return mesh;
        }
        static Mesh WidthMesh(int vertices)
        {
            var mesh = new Mesh { name = "compact-width-"+vertices, hideFlags=HideFlags.DontSave,indexFormat=IndexFormat.UInt32 };
            var data = new Vector3[vertices]; data[0]=new Vector3(BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)),float.Epsilon,-float.Epsilon); data[vertices-3]=new Vector3(-2,1,-2);data[vertices-2]=new Vector3(2,2,-2);data[vertices-1]=new Vector3(-2,3,2);
            mesh.vertices=data;mesh.triangles=new[]{vertices-3,vertices-2,vertices-1};mesh.RecalculateBounds();return mesh;
        }
        static byte[] V1(Mesh mesh, out string geometry)
        {
            var baked=RoaWorldMapMeshHeightIndexBaker.Bake(mesh,256);geometry=baked.GeometryFingerprint;TextAsset v4=Asset(baked.Bytes);
            try{return RoaWorldMapPackedHeightIndexBaker.Bake(mesh,v4,geometry).Bytes;}finally{Object.DestroyImmediate(v4);}
        }
        static List<Vector2> Points(RoaWorldMapPackedHeightIndex reader, TextAsset v1)
        {
            Bounds b=reader.Bounds;var points=new List<Vector2>();
            for(int z=0;z<=8;z++)for(int x=0;x<=8;x++)points.Add(new Vector2(Mathf.Lerp(b.min.x,b.max.x,x/8f),Mathf.Lerp(b.min.z,b.max.z,z/8f)));
            float Adjacent(float value,bool up){if(value==0)return up?float.Epsilon:-float.Epsilon;return BitConverter.Int32BitsToSingle(Bits(value)+((value>0)==up?1:-1));}
            for(int i=0;i<=32;i++)
            {
                float x=b.min.x+b.size.x*i/32,z=b.min.z+b.size.z*i/32;
                points.Add(new Vector2(x,b.center.z));points.Add(new Vector2(Adjacent(x,false),b.center.z));points.Add(new Vector2(Adjacent(x,true),b.center.z));
                points.Add(new Vector2(b.center.x,z));points.Add(new Vector2(b.center.x,Adjacent(z,false)));points.Add(new Vector2(b.center.x,Adjacent(z,true)));
            }
            var words=v1.GetData<int>();int vertexAt=words[5],indexAt=words[7],triangles=words[8]/3;
            Vector3 Vertex(int id){int at=vertexAt+id*3;return new Vector3(BitConverter.Int32BitsToSingle(words[at]),BitConverter.Int32BitsToSingle(words[at+1]),BitConverter.Int32BitsToSingle(words[at+2]));}
            for(int i=0;i<Math.Min(128,triangles);i++)
            {
                int triangle=triangles>1?(int)((long)i*(triangles-1)/(Math.Min(128,triangles)-1)):0,at=indexAt+triangle*3;
                Vector3 a=Vertex(words[at]),c=Vertex(words[at+1]),d=Vertex(words[at+2]),centre=(a+c+d)/3;
                points.Add(new Vector2(a.x,a.z));points.Add(new Vector2(centre.x,centre.z));
            }
            points.Add(new Vector2(b.min.x-1,b.min.z-1));points.Add(new Vector2(b.max.x+1,b.max.z+1));
            points.Add(new Vector2(float.NaN,0));points.Add(new Vector2(0,float.PositiveInfinity));return points;
        }
        static JObject Verify(byte[] original,string geometry,string label,bool sourceDestroyed)
        {
            TextAsset old=null,compact=null;int readers=RoaWorldMapPackedHeightIndex.LiveReaders,leases=RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            long started=System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                old=Asset(original);var encoded=RoaWorldMapCompactHeightIndexBaker.Transcode(old,geometry);compact=Asset(encoded.Bytes);
                byte[] restored=RoaWorldMapCompactHeightIndexBaker.ExpandV1ForProof(compact,geometry);
                Need(restored.Length==original.Length && Hash(restored)==Hash(original),"Full V1 bytes do not round trip: "+label);restored=null;
                using var a=RoaWorldMapPackedHeightIndex.Open(old,geometry);using var b=RoaWorldMapPackedHeightIndex.Open(compact,geometry);
                Need(a.VertexCount==b.VertexCount&&a.TriangleCount==b.TriangleCount&&a.GridSide==b.GridSide
                    &&a.LocalBucketReferences==b.LocalBucketReferences&&a.MaximumLocalBucketCandidates==b.MaximumLocalBucketCandidates
                    &&a.OverflowTriangles==b.OverflowTriangles,"Reader metadata changed: "+label);
                var points=Points(a,old);long oldTicks=0,newTicks=0;int hits=0;
                foreach(var point in points)
                {
                    long at=System.Diagnostics.Stopwatch.GetTimestamp();bool af=a.TryHeight(point.x,point.y,out float ah);oldTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-at;
                    at=System.Diagnostics.Stopwatch.GetTimestamp();bool bf=b.TryHeight(point.x,point.y,out float bh);newTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-at;
                    Need(af==bf&&Bits(ah)==Bits(bh),"Float32 height/found changed: "+label+" "+point);
                    Need(a.LastQueryCandidateCount==b.LastQueryCandidateCount&&a.LastQueryBoundsPassCount==b.LastQueryBoundsPassCount
                        &&a.LastQueryPlaneCount==b.LastQueryPlaneCount,"Candidate/filter/order counters changed: "+label);if(af)hits++;
                }
                b.Dispose();b.Dispose();bool disposed=false;try{b.TryHeight(0,0,out _);}catch(ObjectDisposedException){disposed=true;}Need(disposed,"Disposed compact query accepted");
                return new JObject{["label"]=label,["originalSHA256"]=Hash(original),["compactSHA256"]=Hash(encoded.Bytes),["geometryFingerprint"]=geometry,
                    ["priorBytes"]=original.Length,["compactBytes"]=encoded.Bytes.Length,["savingBytes"]=original.Length-encoded.Bytes.Length,
                    ["fullV1ByteRoundTripEqual"]=true,["allFloat32AndCandidateOrderCoveredByRoundTrip"]=true,["samples"]=points.Count,["hits"]=hits,
                    ["sameHeightBitsAndCounters"]=true,["broadTriangles"]=a.OverflowTriangles,["localReferences"]=a.LocalBucketReferences,["sourceMeshDestroyedBeforeOpen"]=sourceDestroyed,["sourceMeshLoaded"]=false,
                    ["priorQueryMs"]=oldTicks*1000d/System.Diagnostics.Stopwatch.Frequency,["compactQueryMs"]=newTicks*1000d/System.Diagnostics.Stopwatch.Frequency,
                    ["formatWorkMs"]=(System.Diagnostics.Stopwatch.GetTimestamp()-started)*1000d/System.Diagnostics.Stopwatch.Frequency};
            }
            finally
            {
                if(old!=null)Object.DestroyImmediate(old);if(compact!=null)Object.DestroyImmediate(compact);
                Need(RoaWorldMapPackedHeightIndex.LiveReaders==readers&&RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases,"Format proof retained readers/native geometry leases");
            }
        }
        public static JObject VerifySynthetic()
        {
            Need(!AssetDatabase.IsAssetImportWorkerProcess()&&!EditorApplication.isPlayingOrWillChangePlaymode&&!IsRunning,"Requires idle primary Editor");
            var rows=new JArray();byte[] adversarial=null;string fingerprint=null;
            foreach(var factory in new Func<Mesh>[] {()=>LocalFaces(),LayersAndBroad,SubMeshes,()=>WidthMesh(65536),()=>WidthMesh(65537)})
            {
                Mesh mesh=factory();string label=mesh.name;byte[] bytes;
                try{bytes=V1(mesh,out string geometry);if(adversarial==null){adversarial=bytes;fingerprint=geometry;}Object.DestroyImmediate(mesh);mesh=null;
                    var row=Verify(bytes,geometry,label,true);
                    if(label.Contains("broad-local"))Need((int)row["broadTriangles"]>0&&(int)row["localReferences"]>0,"Broad/local merge fixture did not exercise both streams");
                    rows.Add(row);}
                finally{if(mesh!=null)Object.DestroyImmediate(mesh);}
            }
            Need(RoaWorldMapCompactHeightStorage.Width(65536)==2&&RoaWorldMapCompactHeightStorage.Width(65537)==3
                &&RoaWorldMapCompactHeightStorage.Width(16777216)==3&&RoaWorldMapCompactHeightStorage.Width(16777217)==4,"Integer domain boundaries");
            TextAsset input=Asset(adversarial);byte[] compact;
            try{compact=RoaWorldMapCompactHeightIndexBaker.Transcode(input,fingerprint).Bytes;}finally{Object.DestroyImmediate(input);}
            var bad=(byte[])compact.Clone();bad[bad.Length-1]^=1;Reject(()=>RoaWorldMapCompactHeightIndexBaker.ValidatePayload(bad),"SHA","payload byte corruption");
            bad=compact.Take(compact.Length-1).ToArray();Reject(()=>RoaWorldMapCompactHeightIndexBaker.ValidatePayload(bad),"byte count","truncated file");
            Mutate(compact,fingerprint,b=>SetWord(b,8,1),"triangle width","invalid integer width");
            Mutate(compact,fingerprint,b=>SetWord(b,9,Word(b,9)+1),"section boundary","unaligned metadata");
            Mutate(compact,fingerprint,b=>SetWord(b,5,int.MaxValue),"section boundary","oversized/overflow vertex count");
            Mutate(compact,fingerprint,b=>SetWord(b,21,int.MaxValue),"CSR sizes","reference count overflow");
            int refAt=Word(compact,13);
            Mutate(compact,fingerprint,b=>{b[refAt]=0x80;b[refAt+1]=0;},"noncanonical varint","overlong varint",true);
            Mutate(compact,fingerprint,b=>{for(int i=0;i<4;i++)b[refAt+i]=0xff;b[refAt+4]=8;},"overflow","overflow varint",true);
            Mutate(compact,fingerprint,b=>b[refAt+1]=0,"order/range","duplicate/decreasing candidate",true);
            Mutate(compact,fingerprint,b=>b[refAt]=64,"order/range","out of range candidate",true);
            // Find the actual query bucket, not a guessed first offset in a sparse grid.
            Bounds bounds;
            TextAsset good=Asset(compact);try{using var reader=RoaWorldMapPackedHeightIndex.Open(good,fingerprint);bounds=reader.Bounds;}finally{Object.DestroyImmediate(good);}
            int side=Word(compact,20),bucket=RoaWorldMapPackedHeightIndex.Bucket(1.025f,bounds.min.z,bounds.size.z,side)*side+RoaWorldMapPackedHeightIndex.Bucket(1.025f,bounds.min.x,bounds.size.x,side);
            int offsetsAt=Word(compact,11),end=BitConverter.ToInt32(compact,offsetsAt+(bucket+1)*4);
            Need(end<Word(compact,14),"Truncated-bucket fixture must retain later bucket bytes");
            Mutate(compact,fingerprint,b=>b[refAt+end-1]=0x80,"truncated varint","truncated bucket varint",true);
            Mutate(compact,fingerprint,b=>{int at=Word(b,23)+(bucket+1)*4;Buffer.BlockCopy(BitConverter.GetBytes(0),0,b,at,4);},"CSR byte/count", "count/bucket crossing");
            return new JObject{["status"]="PASS_SYNTHETIC_FORMAT_ONLY",["syntheticCases"]=rows,["malformedCases"]=12,
                ["productionPublicationChanged"]=false,["nativeAssetBundleLifecycleCovered"]=false,["webGlVerified"]=false};
        }
        public static void BeginCurrentPublication()
        {
            Need(!AssetDatabase.IsAssetImportWorkerProcess()&&!EditorApplication.isPlayingOrWillChangePlaymode&&!IsRunning,"Requires idle primary Editor");
            string dir=Path.Combine("Logs/game-quality-goal/compact-height-format-proof",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            CurrentReportPath=Path.Combine(dir,"report.json");_report=new JObject{["status"]="RUNNING",["rows"]=new JArray(),["startedUtc"]=DateTime.UtcNow.ToString("o"),
                ["scope"]="All 214 current V1 payloads, complete reverse-byte equivalence and sampled exact query/counter parity; no publication or bundle changes",
                ["nativeBundleAcceptance"]=false,["webGlAcceptance"]=false,["productionFreshnessAcceptance"]=false};
            IsRunning=true;LastSucceeded=false;_deadline=EditorApplication.timeSinceStartup+900;_job=AllCurrent();Write();
            EditorApplication.update+=Tick;EditorApplication.quitting+=Quit;AssemblyReloadEvents.beforeAssemblyReload+=Reload;EditorApplication.playModeStateChanged+=Play;
        }
        static void Write()=>File.WriteAllText(CurrentReportPath,_report.ToString()+"\n");
        static void Quit()=>Stop("ABORTED","Editor quitting");static void Reload()=>Stop("ABORTED","Assembly reload");
        static void Play(PlayModeStateChange state){if(state==PlayModeStateChange.ExitingEditMode)Stop("ABORTED","Entering Play mode");}
        static void Stop(string status,string error=null)
        {
            if(!IsRunning)return;IsRunning=false;EditorApplication.update-=Tick;EditorApplication.quitting-=Quit;AssemblyReloadEvents.beforeAssemblyReload-=Reload;EditorApplication.playModeStateChanged-=Play;
            try{(_job as IDisposable)?.Dispose();}catch(Exception cleanup){status="FAIL";error=(error??"")+"; cleanup: "+cleanup;}_job=null;
            _report["status"]=status;if(error!=null)_report["error"]=error;_report["finishedUtc"]=DateTime.UtcNow.ToString("o");LastSucceeded=status=="PASS_FORMAT_ROUNDTRIP_214_NOT_BUNDLE_OR_BROWSER_ACCEPTANCE";Write();
        }
        static void Tick()
        {
            try{Need(EditorApplication.timeSinceStartup<_deadline,"Format proof timeout");if(!_job.MoveNext())Stop("PASS_FORMAT_ROUNDTRIP_214_NOT_BUNDLE_OR_BROWSER_ACCEPTANCE");else Need(_job.Current==null,"Unexpected nested/external operation");}
            catch(Exception failure){Stop("FAIL",failure.ToString());Debug.LogException(failure);}
        }
        static IEnumerator AllCurrent()
        {
            Scene active=SceneManager.GetActiveScene();Object[] selection=Selection.objects;Object selected=Selection.activeObject;
            var scenes=new List<(Scene scene,bool loaded,bool dirty)>();for(int i=0;i<SceneManager.sceneCount;i++){var s=SceneManager.GetSceneAt(i);scenes.Add((s,s.isLoaded,s.isDirty));}
            string catalog=RoaWorldMapPackedHeightCatalog.CatalogAssetPath,receipt="Assets/Art/Kromka/PackedMapHeights/publication.json";
            var before=new Dictionary<string,string>(StringComparer.Ordinal);foreach(string path in new[]{catalog,receipt,RoaWorldMapHeightCatalog.CatalogAssetPath,Kromka.KromkaLocationSceneCatalog.WorldMapScenePath,Kromka.KromkaLocationSceneCatalog.WorldMapScenePath+".meta"})before.Add(path,FileHash(path));
            int readers=RoaWorldMapPackedHeightIndex.LiveReaders,leases=RoaWorldMapMeshHeightIndex.LiveGeometryLeases;long oldBytes=0,newBytes=0;
            try
            {
                var doc=RoaWorldMapPackedHeightCatalog.Parse(File.ReadAllText(catalog));var saved=JObject.Parse(File.ReadAllText(receipt));
                Need((string)saved["catalogSHA256"]==before[catalog]&&(string)saved["producerFingerprint"]==doc.ProducerFingerprint,"Prior receipt/catalog binding differs");
                Need(doc.Entries.Length==214&&doc.Entries.Select(e=>e.AssetName).Distinct(StringComparer.Ordinal).Count()==214,"Actual 214 unique publications required");
                foreach(var entry in doc.Entries.OrderBy(e=>e.Context,StringComparer.Ordinal))
                {
                    string path="Assets/Art/Kromka/PackedMapHeights/"+Path.GetFileName(entry.AssetName);
                    var output=((JArray)saved["outputs"]).OfType<JObject>().Single(o=>(string)o["bundle"]==entry.BundleFile);
                    string hash=FileHash(path);Need(hash==(string)output["assetSHA256"]&&new FileInfo(path).Length==entry.IndexBytes,"Prior immutable payload differs: "+path);
                    byte[] bytes=File.ReadAllBytes(path);var row=Verify(bytes,entry.GeometryFingerprint,entry.Context,false);bytes=null;
                    Need(FileHash(path)==hash,"Prior packed source changed during proof");row["priorPath"]=path;row["priorFileSHA256"]=hash;((JArray)_report["rows"]).Add(row);
                    oldBytes+=(long)row["priorBytes"];newBytes+=(long)row["compactBytes"];Write();yield return null;
                }
                _report["payloads"]=214;_report["priorBytes"]=oldBytes;_report["compactBytes"]=newBytes;_report["savingBytes"]=oldBytes-newBytes;
                _report["sourceMeshLoads"]=0;_report["bundleBuilds"]=0;_report["publicationWrites"]=0;
            }
            finally
            {
                bool unchanged=SceneManager.GetActiveScene()==active&&SceneManager.sceneCount==scenes.Count&&Selection.activeObject==selected&&Selection.objects.SequenceEqual(selection);
                foreach(var s in scenes)unchanged&=s.scene.IsValid()&&s.scene.isLoaded==s.loaded&&s.scene.isDirty==s.dirty;
                foreach(var pair in before)unchanged&=FileHash(pair.Key)==pair.Value;
                unchanged&=readers==RoaWorldMapPackedHeightIndex.LiveReaders&&leases==RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
                _report["editorSourcesAndLeasesUnchanged"]=unchanged;Need(unchanged,"Format proof changed Editor/source/lease state");
            }
        }
    }
}
#endif
