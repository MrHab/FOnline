#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Focused packed-reader proof. Saved sources are read sequentially; no authored scene or asset is modified.</summary>
    public static class RoaWorldMapPackedHeightIndexProbe
    {
        static readonly Stack<IEnumerator> Stack = new Stack<IEnumerator>();
        static JObject _report;
        static string _directory;
        static double _deadline;
        static bool _actual;
        const string FirstGuid = "acf4fe1be6ebd234ba989ae2dacc9339";
        const long FirstId = -8754953453678835060;
        const string SecondGuid = "cf29aaf903138884e9b02756d2f82f4a";
        const long SecondId = 4358514357783954591;
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static string HashFile(string path)
        { using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static TextAsset Asset(byte[] bytes) => new TextAsset(new ReadOnlySpan<byte>(bytes)) { hideFlags = HideFlags.DontSave };

        [MenuItem("Realm of Ashes/Native two-heavy slice/Check packed exact height reader (synthetic)")]
        public static void Synthetic() => Start(false);
        [MenuItem("Realm of Ashes/Native two-heavy slice/Check packed exact height reader (two saved mobile sectors)")]
        public static void TwoSaved() => Start(true);
        static void Start(bool actual)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && Stack.Count == 0, "Packed height proof requires idle Edit mode.");
            _actual = actual; _directory = Path.GetFullPath(Path.Combine("Library", "NativeTwoHeavyPackedHeightProof",
                DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(_directory);
            _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = actual ? "Sequential exact comparison of the two saved heavy mobile sources against the verified V4 reader"
                    : "Synthetic V4 and legacy oracles; packed reader queried after its owned source Mesh is destroyed",
                ["nativePlayerVerified"] = false, ["initialSceneDependenciesVerified"] = false,
                ["runtimeOrWebGlPerformanceVerified"] = false, ["cases"] = new JArray() };
            _deadline = EditorApplication.timeSinceStartup + (actual ? 1200 : 120); Stack.Push(Run()); Write();
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.quitting += Quit; EditorApplication.playModeStateChanged += Play;
        }
        static void Write() => File.WriteAllText(Path.Combine(_directory, "report.json"), _report.ToString() + "\n");
        static void Reload() => Abort("Assembly reload requested.");
        static void Quit() => Abort("Editor shutdown requested.");
        static void Play(PlayModeStateChange change) { if (change == PlayModeStateChange.ExitingEditMode) Abort("Play requested."); }
        static void Abort(string reason)
        { if (Stack.Count == 0) return; _report["status"] = "ABORTED"; _report["reason"] = reason; Finish(); }
        static void Tick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Packed height proof exceeded its offline deadline.");
                int burst = 0;
                while (Stack.Count > 0)
                {
                    Need(++burst < 10000, "Unexpected unbounded iterator work.");
                    var top = Stack.Peek();
                    if (!top.MoveNext()) { Stack.Pop(); (top as IDisposable)?.Dispose(); continue; }
                    if (top.Current is IEnumerator child) { Stack.Push(child); Need(Stack.Count < 16, "Unexpected recursive proof."); continue; }
                    Need(top.Current == null, "Packed proof unexpectedly requested external IO."); return;
                }
                _report["status"] = "PASS"; Finish();
            }
            catch (Exception error)
            { _report["status"] = "FAIL"; _report["error"] = error.ToString(); Finish(); Debug.LogException(error); }
        }
        static void Finish()
        {
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Reload;
            EditorApplication.quitting -= Quit; EditorApplication.playModeStateChanged -= Play;
            while (Stack.Count > 0)
                try { (Stack.Pop() as IDisposable)?.Dispose(); }
                catch (Exception error) { _report["status"] = "FAIL"; _report["restoreError"] = error.ToString(); }
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write();
            Debug.Log("[PACKED WORLD MAP HEIGHT] " + _report["status"] + "; " + Path.Combine(_directory, "report.json"));
        }
        struct Expected { public bool Found; public int HeightBits; }
        static void Same(Expected expected, bool found, float height, string label, Vector2 point)
        { Need(expected.Found == found && expected.HeightBits == Bits(height), label + ": exact TryHeight differs at " + point); }
        static void SameBounds(Bounds a, Bounds b)
        {
            Need(Bits(a.center.x) == Bits(b.center.x) && Bits(a.center.y) == Bits(b.center.y) && Bits(a.center.z) == Bits(b.center.z)
                && Bits(a.extents.x) == Bits(b.extents.x) && Bits(a.extents.y) == Bits(b.extents.y) && Bits(a.extents.z) == Bits(b.extents.z),
                "Packed source bounds changed float bits.");
        }
        static void Reject(Action action, string label)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidOperationException) { rejected = true; }
            catch (ArgumentException) { rejected = true; }
            catch (NotSupportedException) { rejected = true; }
            Need(rejected, label + " was accepted.");
        }
        static List<Vector2> Points(Mesh mesh, bool saved)
        {
            var points = new List<Vector2>(); Bounds b = mesh.bounds; int side = saved ? 64 : 16;
            for (int z = 0; z <= side; z++) for (int x = 0; x <= side; x++)
                points.Add(new Vector2(Mathf.Lerp(b.min.x, b.max.x, (float)x / side), Mathf.Lerp(b.min.z, b.max.z, (float)z / side)));
            // Both sides of bucket and source boundaries, including the exact saved floats.
            for (int i = 0; i <= 256; i++)
            {
                float x = b.min.x + b.size.x * i / 256, z = b.min.z + b.size.z * i / 256;
                points.Add(new Vector2(x, b.center.z)); points.Add(new Vector2(Adjacent(x, false), b.center.z));
                points.Add(new Vector2(Adjacent(x, true), b.center.z)); points.Add(new Vector2(b.center.x, z));
                points.Add(new Vector2(b.center.x, Adjacent(z, false))); points.Add(new Vector2(b.center.x, Adjacent(z, true)));
            }
            var layout = RoaWorldMapMeshHeightIndex.Describe(mesh);
            using (var lease = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var vertices = lease[0].GetVertexData<float>(layout.PositionStream);
                var i16 = layout.IndexFormat == IndexFormat.UInt16 ? lease[0].GetIndexData<ushort>() : default;
                var i32 = layout.IndexFormat == IndexFormat.UInt32 ? lease[0].GetIndexData<uint>() : default;
                Vector3 Vertex(int index)
                {
                    int at = checked((index * layout.PositionStride + layout.PositionOffset) / 4);
                    return new Vector3(vertices[at], vertices[at + 1], vertices[at + 2]);
                }
                foreach (var sub in layout.SubMeshes)
                {
                    int triangles = sub.IndexCount / 3, count = Math.Min(saved ? 512 : 128, triangles);
                    for (int i = 0; i < count; i++)
                    {
                        int triangle = count > 1 ? (int)((long)i * (triangles - 1) / (count - 1)) : 0;
                        int at = sub.IndexStart + triangle * 3;
                        int Index(int q) => checked((int)(layout.IndexFormat == IndexFormat.UInt16 ? i16[q] : i32[q]) + sub.BaseVertex);
                        Vector3 a = Vertex(Index(at)), c = Vertex(Index(at + 2)), d = Vertex(Index(at + 1)), centre = (a + d + c) / 3;
                        points.Add(new Vector2(a.x, a.z)); points.Add(new Vector2(d.x, d.z)); points.Add(new Vector2(c.x, c.z));
                        points.Add(new Vector2(centre.x, centre.z)); points.Add(new Vector2(a.x - .000001f, a.z + .000001f));
                    }
                }
            }
            points.Add(new Vector2(b.min.x - 1, b.min.z - 1)); points.Add(new Vector2(b.max.x + 1, b.max.z + 1));
            points.Add(new Vector2(b.min.x - .00001f, b.center.z)); points.Add(new Vector2(b.max.x + .00001f, b.center.z));
            points.Add(new Vector2(8.125f - .000001f, 8.14f)); points.Add(new Vector2(8 - .000001f, 10.14f));
            return points;
        }
        static float Adjacent(float value, bool greater)
        {
            if (value == 0) return greater ? float.Epsilon : -float.Epsilon;
            int bits = Bits(value); bits += (value > 0) == greater ? 1 : -1; return BitConverter.Int32BitsToSingle(bits);
        }
        static Mesh FineAndBroad()
        {
            var mesh = new Mesh { name = "packed-local-overflow-fine-edge-coarse-rule", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] {
                new Vector3(8.125f,2,8.125f),new Vector3(8.2f,2.01f,8.125f),new Vector3(8.125f,2.02f,8.2f),
                new Vector3(8,3,10.125f),new Vector3(8.075f,3.01f,10.125f),new Vector3(8,3.02f,10.2f),
                new Vector3(0,0,9),new Vector3(32,0,9),new Vector3(0,0,32),new Vector3(0,0,0) };
            mesh.triangles = new[] { 0,1,2, 6,7,8, 3,4,5 }; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh Islands()
        {
            var mesh = new Mesh { name = "packed-islands-hole-overlap-priority", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] {new Vector3(-4,0,-2),new Vector3(-1,1,-2),new Vector3(-4,2,2),
                new Vector3(1,0,-2),new Vector3(4,2,-2),new Vector3(4,1,2),
                new Vector3(-4,3,-2),new Vector3(-1,4,-2),new Vector3(-4,5,2)};
            mesh.triangles = new[] {0,1,2,3,4,5,6,7,8}; mesh.RecalculateBounds(); return mesh;
        }
        static Mesh BaseVertex()
        {
            var mesh = new Mesh { name = "packed-u16-submeshes-baseVertex-gaps-empty", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] {new Vector3(0,0,0),new Vector3(2,1,0),new Vector3(0,2,2),
                new Vector3(0,4,0),new Vector3(2,5,0),new Vector3(0,6,2)};
            mesh.SetIndexBufferParams(12, IndexFormat.UInt16);
            mesh.SetIndexBufferData(new ushort[] {0,0,0,0,1,2,0,1,2,0,0,0},0,0,12);
            mesh.subMeshCount = 3; mesh.SetSubMesh(0,new SubMeshDescriptor(3,3){baseVertex=3});
            mesh.SetSubMesh(1,new SubMeshDescriptor(6,0)); mesh.SetSubMesh(2,new SubMeshDescriptor(6,3)); mesh.RecalculateBounds(); return mesh;
        }
        struct PositionUv { public Vector3 Position; public Vector2 Uv; }
        static Mesh Streams()
        {
            var mesh = new Mesh {name="packed-position-stream-one-20-byte-stride",hideFlags=HideFlags.DontSave};
            mesh.SetVertexBufferParams(3,new VertexAttributeDescriptor(VertexAttribute.Position,VertexAttributeFormat.Float32,3,1),
                new VertexAttributeDescriptor(VertexAttribute.Normal,VertexAttributeFormat.Float32,3,0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,2,1));
            mesh.SetVertexBufferData(new[]{Vector3.up,Vector3.up,Vector3.up},0,0,3,0);
            mesh.SetVertexBufferData(new[]{new PositionUv{Position=new Vector3(-2,0,-2)},new PositionUv{Position=new Vector3(2,4,-2)},
                new PositionUv{Position=new Vector3(-2,2,2)}},0,0,3,1);
            mesh.SetTriangles(new[]{0,1,2},0);mesh.RecalculateBounds();return mesh;
        }
        static Mesh Threshold(bool thin)
        {
            var mesh = new Mesh {name=thin?"packed-thin-serialized-bank":"packed-degenerate-cutoff",indexFormat=IndexFormat.UInt32,hideFlags=HideFlags.DontSave};
            mesh.vertices=thin?new[]{new Vector3(400.003f,3.4f,190.001f),new Vector3(420.039f,7.6f,190.011f),
                new Vector3(419.993f,8.1f,190.013f),new Vector3(420,80,191),new Vector3(420,0,192),new Vector3(420,8,193)}
                :new[]{new Vector3(0,80,0),new Vector3(1,80,0),new Vector3(0,80,.000000099f),
                new Vector3(0,2,0),new Vector3(1,2,0),new Vector3(0,2,.000000101f),new Vector3(0,90,0),new Vector3(1,90,0),new Vector3(2,90,0)};
            mesh.triangles=thin?new[]{0,1,2,3,4,5}:new[]{0,1,2,3,4,5,6,7,8};mesh.RecalculateBounds();return mesh;
        }
        static Mesh LoadSource(RoaWorldMapHeightCatalog.Entry entry)
        {
            Need(AssetDatabase.GUIDToAssetPath(entry.SourceGuid)==entry.SourcePath,"Saved packed source GUID/path changed.");
            var found=AssetDatabase.LoadAllAssetsAtPath(entry.SourcePath).OfType<Mesh>().Where(mesh=>
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string guid,out long id)&&guid==entry.SourceGuid&&id==entry.SourceLocalId).ToArray();
            Need(found.Length==1,"Saved packed source is missing/ambiguous.");return found[0];
        }
        static IEnumerator Check(Mesh mesh, TextAsset v4, string fingerprint, bool destroySource, string label)
        {
            var owned = new List<Object>(); int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            int packedReaders = RoaWorldMapPackedHeightIndex.LiveReaders;
            Bounds bounds=mesh.bounds;int vertexCount=mesh.vertexCount;var layout=RoaWorldMapMeshHeightIndex.Describe(mesh);
            long builds=RoaWorldMapHeightCache.SamplerBuildCount,collections=RoaWorldMapHeightCache.PressureCollectionCount;
            try
            {
                var points=Points(mesh,!destroySource);var expected=new Expected[points.Count];
                var legacy=destroySource?new RoaMeshSurfaceHeight(mesh):null;
                using(var reference=RoaWorldMapMeshHeightIndex.Open(mesh,v4,fingerprint))
                    for(int i=0;i<points.Count;i++)
                    {
                        Vector2 p=points[i];bool found=reference.TryHeight(p.x,p.y,out float height);
                        expected[i]=new Expected{Found=found,HeightBits=Bits(height)};
                        if(legacy!=null){bool hit=legacy.TryHeight(p.x,p.y,out float h);Same(expected[i],hit,h,label+" legacy",p);}
                        if((i&255)==255)yield return null;
                    }
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases,"Reference reader retained a mesh lease.");
                var packed=RoaWorldMapPackedHeightIndexBaker.Bake(mesh,v4,fingerprint);
                Need(packed.GeometryFingerprint==fingerprint&&packed.Bytes.Length<=64L*1024*1024,"Packed export changed identity or exceeds admission budget.");
                if(destroySource)
                    Reject(()=>RoaWorldMapPackedHeightIndexBaker.Bake(mesh,v4,new string('0',64)),"Wrong packed export source fingerprint");
                var asset=Asset(packed.Bytes);owned.Add(asset);
                if(!destroySource)File.WriteAllBytes(Path.Combine(_directory,label+".bytes"),packed.Bytes);
                if(destroySource){Object.DestroyImmediate(mesh);mesh=null;}
                long opened=System.Diagnostics.Stopwatch.GetTimestamp();
                using(var reader=RoaWorldMapPackedHeightIndex.Open(asset,fingerprint))
                {
                    double openMs=(System.Diagnostics.Stopwatch.GetTimestamp()-opened)*1000d/System.Diagnostics.Stopwatch.Frequency;
                    Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases,"Packed reader acquired a source mesh lease.");
                    Need(RoaWorldMapPackedHeightIndex.LiveReaders==packedReaders+1,"Packed reader lifetime counter changed.");
                    Need(reader.GeometryFingerprint==fingerprint&&reader.VertexCount==vertexCount&&reader.TriangleCount==layout.TriangleCount
                        &&reader.EstimatedStorageBytes>=packed.Bytes.Length&&reader.EstimatedStorageBytes<=64L*1024*1024+65536,
                        "Packed reader metadata/storage accounting changed.");SameBounds(bounds,reader.Bounds);
                    long queryTicks=0;int hits=0;
                    for(int i=0;i<points.Count;i++)
                    {
                        Vector2 p=points[i];long started=System.Diagnostics.Stopwatch.GetTimestamp();
                        bool hit=reader.TryHeight(p.x,p.y,out float height);queryTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-started;
                        Same(expected[i],hit,height,label,p);if(hit)hits++;if((i&255)==255)yield return null;
                    }
                    Need(!reader.TryHeight(float.NaN,0,out _)&&!reader.TryHeight(0,float.PositiveInfinity,out _),"Nonfinite packed queries were accepted.");
                    reader.Dispose();reader.Dispose();Need(reader.IsDisposed,"Packed Dispose is not idempotent.");
                    bool disposed=false;try{reader.TryHeight(0,0,out _);}catch(ObjectDisposedException){disposed=true;}Need(disposed,"Disposed reader remained queryable.");
                    ((JArray)_report["cases"]).Add(new JObject{["source"]=label,["geometryFingerprint"]=fingerprint,["payloadFingerprint"]=packed.PayloadFingerprint,
                        ["vertices"]=vertexCount,["triangles"]=layout.TriangleCount,["packedBytes"]=packed.Bytes.Length,["samples"]=points.Count,["hits"]=hits,
                        ["bitwiseTryHeightParity"]=true,["sourceDestroyedBeforePackedOpen"]=destroySource,["newMeshLeases"]=0,
                        ["readerOpenMilliseconds"]=openMs,["queryMilliseconds"]=queryTicks*1000d/System.Diagnostics.Stopwatch.Frequency});
                }
                Reject(()=>{using var r=RoaWorldMapPackedHeightIndex.Open(asset,new string('0',64));},"Wrong packed geometry fingerprint");
                if(destroySource)
                {
                    var shortAsset=Asset(packed.Bytes.Take(packed.Bytes.Length-1).ToArray());owned.Add(shortAsset);
                    Reject(()=>{using var r=RoaWorldMapPackedHeightIndex.Open(shortAsset,fingerprint);},"Truncated packed data");
                    var corrupt=(byte[])packed.Bytes.Clone();corrupt[0]^=1;var bad=Asset(corrupt);owned.Add(bad);
                    Reject(()=>{using var r=RoaWorldMapPackedHeightIndex.Open(bad,fingerprint);},"Corrupt packed header");
                    corrupt=(byte[])packed.Bytes.Clone();corrupt[corrupt.Length-1]^=1;
                    Reject(()=>RoaWorldMapPackedHeightIndexBaker.ValidatePayload(corrupt),"Changed packed geometry/bucket payload checksum");
                }
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases&&RoaWorldMapHeightCache.SamplerBuildCount==builds
                    &&RoaWorldMapHeightCache.PressureCollectionCount==collections&&RoaWorldMapPackedHeightIndex.LiveReaders==packedReaders,
                    "Packed proof leaked readers/geometry leases or used the legacy height cache.");
                Write();
            }
            finally {foreach(var value in owned)if(value!=null)Object.DestroyImmediate(value);}
        }
        static IEnumerator Run()
        {
            Scene active=SceneManager.GetActiveScene();Object[] selection=Selection.objects;Object selected=Selection.activeObject;
            var scenes=new List<(Scene scene,bool dirty)>();for(int i=0;i<SceneManager.sceneCount;i++){var scene=SceneManager.GetSceneAt(i);scenes.Add((scene,scene.isDirty));}
            int leases=RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            try
            {
                if(!_actual)
                {
                    foreach(Func<Mesh> create in new Func<Mesh>[] {FineAndBroad,Islands,BaseVertex,Streams,()=>Threshold(true),()=>Threshold(false)})
                    {
                        Mesh mesh=create();TextAsset v4=null;
                        try{var baked=RoaWorldMapMeshHeightIndexBaker.Bake(mesh,256);v4=Asset(baked.Bytes);
                            yield return Check(mesh,v4,baked.GeometryFingerprint,true,mesh.name);}
                        finally{if(mesh!=null)Object.DestroyImmediate(mesh);if(v4!=null)Object.DestroyImmediate(v4);}
                        yield return null;
                    }
                }
                else
                {
                    var document=RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
                    foreach(var identity in new[]{(guid:FirstGuid,id:FirstId,label:"z_15_10-mobile"),(guid:SecondGuid,id:SecondId,label:"z_10_07-mobile")})
                    {
                        var matching=document.Entries.Where(e=>e.SourceGuid==identity.guid&&e.SourceLocalId==identity.id&&e.Context.EndsWith("/mobile",StringComparison.Ordinal)).ToArray();
                        Need(matching.Length==1,"Expected exact heavy mobile source binding missing/ambiguous.");
                        var entry=matching[0];string path="Assets/Resources/"+entry.ResourceKey+".bytes";
                        string sourceHash=HashFile(entry.SourcePath),sourceMeta=HashFile(entry.SourcePath+".meta"),v4Hash=HashFile(path);
                        Mesh mesh=LoadSource(entry);bool dirty=EditorUtility.IsDirty(mesh);var v4=AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                        Need(v4!=null&&v4.GetData<byte>().Length==entry.IndexBytes,"Published heavy V4 index is missing or byte count changed.");
                        yield return Check(mesh,v4,entry.GeometryFingerprint,false,identity.label);
                        Need(HashFile(entry.SourcePath)==sourceHash&&HashFile(entry.SourcePath+".meta")==sourceMeta&&HashFile(path)==v4Hash
                            &&EditorUtility.IsDirty(mesh)==dirty,"Saved heavy authoring source/import state was modified.");
                        // No source asset is explicitly unloaded. Existing scene/static roots remain authoritative.
                        // Release the completed child's iterator/current payload before offline cleanup.
                        mesh=null;v4=null;yield return null;
                        GC.Collect();EditorUtility.UnloadUnusedAssetsImmediate();yield return null;
                    }
                }
            }
            finally
            {
                Selection.objects=selection;Selection.activeObject=selected;bool restored=SceneManager.GetActiveScene()==active;
                foreach(var before in scenes)restored&=before.scene.IsValid()&&before.scene.isLoaded&&before.scene.isDirty==before.dirty;
                _report["sceneAndDirtyStateUnchanged"]=restored;_report["nativeGeometryLeasesRestored"]=RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases;
                Need(restored&&RoaWorldMapMeshHeightIndex.LiveGeometryLeases==leases,"Packed proof did not restore scene/lease state.");
            }
        }
    }
}
#endif
