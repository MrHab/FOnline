#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Concrete facing of the retained arrival earthwork, without changing its support.</summary>
    internal static class RoaDamArrivalFacingBaker
    {
        internal const string Name="StvorArrivalEarthworkFacing";
        internal static JObject Apply(RoaUnityLocationScene location)
        {
            if(location.LocationId!="z_10_13")return null;
            var p=RoaSectorSurface.Find(location.LocationId);var ground=location.GroundRenderer.GetComponent<MeshFilter>();
            if(ground.transform.localToWorldMatrix!=Matrix4x4.identity)throw new InvalidOperationException("Arrival facing requires saved native frame");
            var root=location.transform.Find(RoaStvorHydraulicInfrastructure.RootName);var previous=root.Find(Name);if(previous!=null)previous.gameObject.SetActive(false);
            var source=ground.sharedMesh;var v=source.vertices;var ids=source.triangles;var hub=new Vector2(p.hub.x,p.hub.z);var concrete=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);var candidates=new List<int>();
            for(int i=0;i<ids.Length;i+=3)
            {
                var a=v[ids[i]];var b=v[ids[i+1]];var c=v[ids[i+2]];var q=(a+b+c)/3;var at=new Vector2(q.x,q.z);
                if((at-hub).sqrMagnitude>100||concrete.Contains(q.x,q.z))continue;var water=RoaSectorSurface.WaterAt(p,q.x,q.z);
                if(water.Inside&&Mathf.Max(a.y,b.y,c.y)>water.Height+.05f)candidates.Add(i);
            }
            if(candidates.Count==0)throw new InvalidOperationException("Retained wet arrival earthwork absent");
            string Key(Vector3 q)=>Mathf.RoundToInt(q.x*10000)+","+Mathf.RoundToInt(q.y*10000)+","+Mathf.RoundToInt(q.z*10000);
            var touching=new Dictionary<string,List<int>>();foreach(int face in candidates)for(int j=0;j<3;j++){string key=Key(v[ids[face+j]]);if(!touching.TryGetValue(key,out var list))touching[key]=list=new List<int>();list.Add(face);}
            int seed=candidates.OrderBy(face=>{var q=(v[ids[face]]+v[ids[face+1]]+v[ids[face+2]])/3;return(new Vector2(q.x,q.z)-hub).sqrMagnitude;}).First();var selected=new HashSet<int>();var pending=new Queue<int>();pending.Enqueue(seed);
            while(pending.Count>0){int face=pending.Dequeue();if(!selected.Add(face))continue;for(int j=0;j<3;j++)foreach(int adjacent in touching[Key(v[ids[face+j]])])if(!selected.Contains(adjacent))pending.Enqueue(adjacent);}
            var normals=new Dictionary<int,Vector3>();foreach(int face in selected){var n=Vector3.Cross(v[ids[face+1]]-v[ids[face]],v[ids[face+2]]-v[ids[face]]);if(n.y<0)n=-n;for(int j=0;j<3;j++){int index=ids[face+j];normals[index]=(normals.TryGetValue(index,out var old)?old:Vector3.zero)+n;}}
            var positions=new List<Vector3>();var ns=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();var lookup=new Dictionary<int,int>();float maximumVerticalOffset=0;
            int Add(int original)
            {
                if(lookup.TryGetValue(original,out int saved))return saved;var normal=normals[original].normalized;var point=v[original]+normal*.015f;maximumVerticalOffset=Mathf.Max(maximumVerticalOffset,Mathf.Abs(point.y-v[original].y));
                saved=positions.Count;lookup.Add(original,saved);positions.Add(point);ns.Add(normal);uv.Add(Mathf.Abs(normal.y)>.7f?new Vector2(point.x,point.z):Mathf.Abs(normal.z)>Mathf.Abs(normal.x)?new Vector2(point.x,point.y):new Vector2(point.z,point.y));return saved;
            }
            foreach(int face in selected.OrderBy(i=>i))for(int j=0;j<3;j++)indices.Add(Add(ids[face+j]));
            var mesh=new Mesh{name=Name,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};mesh.SetVertices(positions);mesh.SetNormals(ns);mesh.SetUVs(0,uv);mesh.SetTriangles(indices,0);mesh.RecalculateTangents();mesh.RecalculateBounds();
            const string path="Assets/Art/Kromka/DamFinish/ArrivalFacing.asset";var savedMesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);if(savedMesh==null){AssetDatabase.CreateAsset(mesh,path);savedMesh=mesh;}else{EditorUtility.CopySerialized(mesh,savedMesh);EditorUtility.SetDirty(savedMesh);Object.DestroyImmediate(mesh);}
            if(previous!=null)Object.DestroyImmediate(previous.gameObject);var child=new GameObject(Name,typeof(MeshFilter),typeof(MeshRenderer));child.transform.SetParent(root,false);child.GetComponent<MeshFilter>().sharedMesh=savedMesh;child.GetComponent<MeshRenderer>().sharedMaterial=root.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name=="StvorDamConcreteBody").sharedMaterial;
            if(child.GetComponent<Collider>()!=null||maximumVerticalOffset>.01501f)throw new InvalidOperationException("Arrival facing changed physical support");
            var report=new JObject{["status"]="SAVED",["connectedSoilFaces"]=selected.Count,["candidateFaces"]=candidates.Count,["vertices"]=positions.Count,["boundsMin"]=new JArray(savedMesh.bounds.min.x,savedMesh.bounds.min.y,savedMesh.bounds.min.z),["boundsMax"]=new JArray(savedMesh.bounds.max.x,savedMesh.bounds.max.y,savedMesh.bounds.max.z),["maximumSkinThicknessMetres"]=.015,["maximumVerticalOffsetMetres"]=maximumVerticalOffset,["groundRenderAndColliderUnchanged"]=true,["spawnAndRoadsUnchanged"]=true,["newColliders"]=0};
            File.WriteAllText("D:/FOnline-work-runtime/dam-finish/arrival-facing.json",report.ToString());return report;
        }
    }
}
#endif
