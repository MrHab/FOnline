#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Opt-in loader evidence; no scene changes or physics rebuild.</summary>
    public static class RoaBridgeCleanupNativeCapture
    {
        static JArray V(Vector3 v)=>new JArray(v.x,v.y,v.z);
        static string Hash(Vector3[] vertices,int[] indices)
        {
            using(var bytes=new MemoryStream())using(var writer=new BinaryWriter(bytes))using(var sha=SHA256.Create())
            {
                foreach(var v in vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                foreach(int i in indices)writer.Write(i);writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(bytes.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
        static string Hierarchy(Transform t)=>t.parent==null?t.name:Hierarchy(t.parent)+"/"+t.name;
        static Vector3[] Native(MeshFilter filter,Transform frame)=>filter.sharedMesh.vertices.Select(v=>frame.InverseTransformPoint(filter.transform.TransformPoint(v))).ToArray();
        public static void CaptureRuntime(RoaLocationLoader loader,string id,string directory)
        {
            var ground=loader.CurrentGroundRenderer;var location=ground?.GetComponentInParent<RoaUnityLocationScene>();
            var profile=RoaSectorSurface.Find(id);
            if(location==null||profile==null||profile.bridges==null||profile.bridges.Length==0)return;
            Transform frame=location.transform;var groundFilter=ground.GetComponent<MeshFilter>();var groundCollider=ground.GetComponent<MeshCollider>();
            if(groundFilter?.sharedMesh==null||!groundFilter.sharedMesh.isReadable||groundCollider==null||!groundCollider.enabled||groundCollider.isTrigger)
                throw new InvalidOperationException("Actual prepared ground collider required for "+id);
            var groundVertices=Native(groundFilter,frame);
            var visual=groundFilter.sharedMesh;var collision=groundCollider.sharedMesh;
            var collisions=collision.vertices.Select(v=>frame.InverseTransformPoint(groundCollider.transform.TransformPoint(v))).ToArray();
            var differences=new JArray();float maximumDelta=0;
            for(int i=0;i<Math.Min(groundVertices.Length,collisions.Length);i++)
            {
                float delta=Vector3.Distance(groundVertices[i],collisions[i]);maximumDelta=Mathf.Max(maximumDelta,delta);
                if(delta>0&&differences.Count<12)differences.Add(new JObject{["index"]=i,["visual"]=V(groundVertices[i]),["collision"]=V(collisions[i]),["distance"]=delta});
            }
            var report=new JObject{["schema"]="roa.bridgeCleanupActualRuntimeEvidence.v1",["locationId"]=id,["zoneId"]=profile.zoneId,
                ["loadedThroughGameLoader"]=true,["ground"]=new JObject{["hierarchy"]=Hierarchy(ground.transform),["reference"]=AssetDatabase.GetAssetPath(groundFilter.sharedMesh),
                    ["meshName"]=groundFilter.sharedMesh.name,["nativeGeometrySHA256"]=Hash(groundVertices,groundFilter.sharedMesh.triangles),
                    ["rendererColliderSameMesh"]=visual==collision,["visualVertexCount"]=visual.vertexCount,["collisionVertexCount"]=collision.vertexCount,
                    ["visualIndexCount"]=visual.triangles.Length,["collisionIndexCount"]=collision.triangles.Length,
                    ["collisionMeshName"]=collision.name,["collisionAsset"]=AssetDatabase.GetAssetPath(collision),
                    ["collisionNativeGeometrySHA256"]=Hash(collisions,collision.triangles),["maximumIndexAlignedVertexDelta"]=maximumDelta,["firstIndexAlignedDifferences"]=differences},["decks"]=new JArray()};
            var water=new List<RoaMeshSurfaceHeight>();
            foreach(var filter in location.GetComponentsInChildren<MeshFilter>(true))
                if((filter.name=="SectorWater"||filter.name=="SectorWater_DamFaceJoin")&&filter.gameObject.activeInHierarchy
                    &&filter.GetComponent<Renderer>()?.enabled==true&&filter.sharedMesh!=null&&filter.sharedMesh.isReadable)
                    water.Add(new RoaMeshSurfaceHeight(Native(filter,frame),filter.sharedMesh.triangles));
            var decks=(JArray)report["decks"];
            foreach(var b in profile.bridges.Where(b=>b.style!="railViaduct"))
            {
                var matching=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name=="SectorBridge_"+b.id).ToArray();
                if(matching.Length!=1){decks.Add(new JObject{["id"]=b.id,["actualDeckCount"]=matching.Length});continue;}
                var filter=matching[0];var mesh=filter.sharedMesh;var collider=filter.GetComponent<MeshCollider>();var renderer=filter.GetComponent<Renderer>();
                if(mesh==null||!mesh.isReadable)throw new InvalidOperationException("Unreadable actual bridge "+b.id);
                var vertices=Native(filter,frame);var indices=mesh.triangles;var samples=new JArray();
                for(int i=0;i<indices.Length;i+=3)
                {
                    var a=vertices[indices[i]];var c=vertices[indices[i+1]];var d=vertices[indices[i+2]];var n=Vector3.Cross(c-a,d-a);
                    if(n.y<Mathf.Cos(50*Mathf.Deg2Rad)*n.magnitude)continue;
                    // Ground-specific Collider.Raycast cannot accidentally hit
                    // the bridge above it, unlike an unfiltered Physics.Raycast.
                    var at=(a+c+d)/3;var world=frame.TransformPoint(at);var ray=new Ray(new Vector3(world.x,Mathf.Max(world.y,ground.bounds.max.y)+10,world.z),Vector3.down);
                    bool groundHit=groundCollider.Raycast(ray,out RaycastHit hit,Mathf.Max(20,ground.bounds.size.y+Mathf.Abs(world.y-ground.bounds.max.y)+20));
                    float wet=float.NegativeInfinity;foreach(var w in water)if(w.TryHeight(at.x,at.z,out float h))wet=Mathf.Max(wet,h);
                    bool deckHit=collider!=null&&collider.enabled&&collider.Raycast(ray,out RaycastHit deck,Mathf.Max(20,ground.bounds.size.y+20));
                    samples.Add(new JObject{["face"]=i/3,["nativePoint"]=V(at),["groundColliderHit"]=groundHit,
                        ["nativeGroundY"]=groundHit?(JToken)frame.InverseTransformPoint(hit.point).y:JValue.CreateNull(),
                        ["nativeWaterY"]=float.IsNegativeInfinity(wet)?JValue.CreateNull():(JToken)wet,["deckColliderHit"]=deckHit});
                }
                decks.Add(new JObject{["id"]=b.id,["style"]=b.style,["hierarchy"]=Hierarchy(filter.transform),
                    ["active"]=filter.gameObject.activeInHierarchy&&renderer!=null&&renderer.enabled,
                    ["meshAsset"]=AssetDatabase.GetAssetPath(mesh),["meshName"]=mesh.name,["nativeGeometrySHA256"]=Hash(vertices,indices),
                    ["nativeVertices"]=new JArray(vertices.Select(V)),["indices"]=new JArray(indices),
                    ["matchingCollider"]=collider!=null&&collider.enabled&&!collider.isTrigger&&collider.sharedMesh==mesh,
                    ["materials"]=new JArray(renderer?.sharedMaterials.Where(m=>m!=null).Select(m=>m.name)??Array.Empty<string>()),["samples"]=samples});
            }
            File.WriteAllText(Path.Combine(directory,id+".bridge-native.json"),report.ToString());
        }
    }
}
#endif
