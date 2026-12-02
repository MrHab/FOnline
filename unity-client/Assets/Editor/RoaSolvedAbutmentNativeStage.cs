#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Each phase runs in its own Unity process. The editor profile cache must
    // read either the immutable before catalogue or the actual current prefix.
    public static class RoaSolvedAbutmentNativeStage
    {
        private const string RequestSchema="roa.solvedAbutmentNativeStageRequest.v1";
        private static void Require(bool value,string message)
        {if(!value)throw new InvalidOperationException("Retaining native stage: "+message);}
        private static string Digest(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        private static string HashFile(string file)=>Digest(File.ReadAllBytes(file));
        private static void Bindings(JObject request)
        {
            Require(request["bindings"] is JArray rows&&rows.Count>0,"missing immutable input/dependency bindings");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(JObject row in (JArray)request["bindings"])
            {
                string file=Path.GetFullPath(row.Value<string>("file"));
                Require(seen.Add(file)&&HashFile(file)==row.Value<string>("sha256"),"changed/duplicate input "+file);
            }
        }
        private static void MatchField(JObject field,RoaGlobalMapRelief relief)
        {
            Require(relief!=null&&relief.Ready&&field!=null,"missing native relief");
            Require(field.Value<int>("samplesX")==relief.SamplesX&&field.Value<int>("samplesY")==relief.SamplesY
                &&(float)field.Value<double>("width")==relief.WidthPoints&&(float)field.Value<double>("depth")==relief.HeightPoints,"native relief frame mismatch");
            var heights=field["heights"] as JArray;Require(heights?.Count==relief.Heights.Length,"native relief sample count mismatch");
            for(int i=0;i<heights.Count;i++)Require(BitConverter.SingleToInt32Bits((float)heights[i].Value<double>())==BitConverter.SingleToInt32Bits(relief.Heights[i]),"native relief differs at "+i);
        }
        // Same GridVertex, row-major triangle order and patch application as
        // RoaSectorSurface.BuildGround at an identity owner transform. UVs do
        // not affect geometry. Rail visible cutouts are not the cached soil.
        private static Mesh Ground(RoaSectorSurface.Profile p,RoaGlobalMapRelief relief)
        {
            int n=p.terrainSegments==256?256:128,side=n+1,next=0;
            var vertices=new Vector3[side*side];var uv=new Vector2[vertices.Length];var indices=new int[n*n*6];
            for(int z=0;z<=n;z++)for(int x=0;x<=n;x++)
            {
                int at=z*side+x;Vector3 q=RoaSectorSurface.GridVertex(p,relief,x,z,n);vertices[at]=q;uv[at]=new Vector2(q.x/p.width+.5f,z/(float)n);
                if(x==n||z==n)continue;
                int a=at,b=a+1,c=a+side,d=c+1;
                indices[next++]=a;indices[next++]=c;indices[next++]=b;indices[next++]=b;indices[next++]=c;indices[next++]=d;
            }
            var regular=new Mesh{name="RetainingNativeSoil_"+p.zoneId,indexFormat=IndexFormat.UInt32,vertices=vertices,triangles=indices,uv=uv};regular.RecalculateBounds();
            if(p.surfacePatches==null||p.surfacePatches.Length==0)return regular;
            try{return RoaSurfaceCellPatches.Apply(p,regular,null,p.surfacePatches,(x,z)=>new Vector2(x/p.width+.5f,z/p.depth+.5f));}
            finally{Object.DestroyImmediate(regular);}
        }
        private static string MeshHash(Vector3[] vertices,int[] indices)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(vertices.Length);foreach(Vector3 q in vertices){writer.Write(q.x);writer.Write(q.y);writer.Write(q.z);}
                writer.Write(indices.Length);foreach(int i in indices)writer.Write(i);writer.Flush();return Digest(stream.ToArray());
            }
        }
        private static JObject ExportMesh(Mesh mesh)
        {
            Vector3[] vertices=mesh.vertices;int[] indices=mesh.triangles;
            var bits=new JArray();foreach(Vector3 q in vertices)foreach(float value in new[]{q.x,q.y,q.z})
            {Require(!float.IsNaN(value)&&!float.IsInfinity(value),"nonfinite native mesh vertex");bits.Add((long)unchecked((uint)BitConverter.SingleToInt32Bits(value)));}
            return new JObject{["vertexBits"]=bits,["indices"]=JArray.FromObject(indices),["meshSHA256"]=MeshHash(vertices,indices)};
        }
        private static RoaMeshSurfaceHeight ImportBefore(JObject row)
        {
            var bits=row["vertexBits"] as JArray;var indexRows=row["indices"] as JArray;
            Require(bits?.Count>0&&bits.Count%3==0&&indexRows?.Count>0&&indexRows.Count%3==0,"invalid before native mesh");
            var vertices=new Vector3[bits.Count/3];
            for(int i=0;i<vertices.Length;i++)
            {
                float Read(int component){long value=bits[i*3+component].Value<long>();Require(value>=0&&value<=uint.MaxValue,"invalid native Float32 bits");return BitConverter.Int32BitsToSingle(unchecked((int)value));}
                vertices[i]=new Vector3(Read(0),Read(1),Read(2));
                Require(!float.IsNaN(vertices[i].x)&&!float.IsInfinity(vertices[i].x)&&!float.IsNaN(vertices[i].y)&&!float.IsInfinity(vertices[i].y)&&!float.IsNaN(vertices[i].z)&&!float.IsInfinity(vertices[i].z),"nonfinite before native mesh");
            }
            int[] indices=indexRows.Values<int>().ToArray();Require(indices.All(i=>i>=0&&i<vertices.Length),"before native mesh index out of range");
            Require(MeshHash(vertices,indices)==row.Value<string>("meshSHA256"),"changed before native geometry");
            return new RoaMeshSurfaceHeight(vertices,indices);
        }
        public static void Run()
        {
            try{Execute();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static void Execute()
        {
            string requestFile=Environment.GetEnvironmentVariable("ROA_RETAINING_STAGE_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_RETAINING_STAGE_OUT"),preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
            Require(!string.IsNullOrEmpty(requestFile)&&!string.IsNullOrEmpty(output)&&!string.IsNullOrEmpty(preview),"explicit request/output/preview required");
            requestFile=Path.GetFullPath(requestFile);output=Path.GetFullPath(output);
            string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            Require(!output.StartsWith(repository+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"output must be new and external");
            string requestHash=HashFile(requestFile);var request=JObject.Parse(File.ReadAllText(requestFile));
            Require(request.Value<string>("schema")==RequestSchema,"unknown request schema");Bindings(request);
            string phase=request.Value<string>("phase");Require(phase=="before"||phase=="derive","invalid phase");
            Require(Path.GetFullPath(preview)==Path.GetFullPath(request["catalog"].Value<string>("file"))&&HashFile(preview)==request["catalog"].Value<string>("sha256"),"preview differs from request");
            var catalog=JObject.Parse(File.ReadAllText(preview));Require((catalog["profiles"] as JArray)?.Count==197,"full197 native profile context required");
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);MatchField(catalog["relief"] as JObject,relief);
            var all=RoaSectorSurface.AllProfiles.ToDictionary(p=>p.zoneId,StringComparer.Ordinal);Require(all.Count==197,"native profile cache is not full197");
            JObject before=null;
            if(phase=="derive")
            {
                string beforeFile=request["beforeNative"].Value<string>("file");Require(HashFile(beforeFile)==request["beforeNative"].Value<string>("sha256"),"before export changed");
                before=JObject.Parse(File.ReadAllText(beforeFile));
                Require(before.Value<string>("schema")=="roa.solvedAbutmentNativeBefore.v1"&&before.Value<bool>("actualNativeMeshGenerated")&&before.Value<string>("requestSHA256")==request.Value<string>("beforeRequestSHA256"),"before native export is not the actual bound phase");
            }
            var rows=new JArray();var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(JObject owner in (JArray)request["owners"])
            {
                string id=owner.Value<string>("zoneId");all.TryGetValue(id,out var p);Require(seen.Add(id)&&p!=null&&!p.legacyDam&&p.locationId==owner.Value<string>("locationId"),"missing/duplicate/legacy owner "+id);
                if(phase=="derive")Require(p.hasGroundLattice&&p.groundLattice!=null,"actual cached prefix ground required "+id);
                Mesh mesh=Ground(p,relief);
                try
                {
                    var row=new JObject{["zoneId"]=id,["locationId"]=p.locationId,["ground"]=ExportMesh(mesh),["profileSHA256"]=owner["profileSHA256"].DeepClone()};
                    if(phase=="derive")
                    {
                        var beforeRows=(JArray)before["owners"];var prior=beforeRows.OfType<JObject>().Single(r=>r.Value<string>("zoneId")==id);
                        Require(prior.Value<string>("locationId")==p.locationId,"before owner frame changed");var heights=ImportBefore((JObject)prior["ground"]);
                        float Before(float x,float z){Require(heights.TryHeight(x,z,out float h),"no bound native before soil at "+id+" "+x+","+z);return h;}
                        var meshes=new List<RoaSolvedAbutmentRetaining.MeshData>();
                        foreach(string bridgeId in owner["bridgeIds"].Values<string>())
                        {
                            var bridge=(p.bridges??Array.Empty<RoaSectorSurface.Route>()).Single(b=>b.id==bridgeId);
                            meshes.AddRange(RoaSolvedAbutmentRetainingProducer.BuildData(p,bridge,mesh,Before));
                        }
                        row["meshes"]=JArray.FromObject(meshes);
                    }
                    rows.Add(row);
                }
                finally{Object.DestroyImmediate(mesh);}
            }
            Require(rows.Count>0,"no actual retaining owners");Bindings(request);Require(HashFile(requestFile)==requestHash,"request changed during native stage");
            var result=new JObject{["schema"]=phase=="before"?"roa.solvedAbutmentNativeBefore.v1":"roa.solvedAbutmentNativeDerived.v1",["requestSHA256"]=requestHash,["actualNativeMeshGenerated"]=true,["savedScenesChanged"]=false,["projectOutputsWritten"]=false,["nativeAcceptance"]=false,["bindings"]=request["bindings"].DeepClone(),["owners"]=rows};
            Directory.CreateDirectory(Path.GetDirectoryName(output));using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(result.ToString(Formatting.None)+"\n");
            Debug.Log("[RETAINING NATIVE STAGE] "+phase+" actual native geometry exported for "+rows.Count+" owners; saved scene acceptance pending");
        }
    }
}
#endif
