#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Finite replacement of proved dry crossing presentation, not a world architecture rebake.</summary>
    public static class RoaBridgeRoadFinishWorld
    {
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Grounded overview road: "+reason);}
        static string Vertex(Vector3 v)=>Math.Round(v.x*10000)+","+Math.Round(v.y*10000)+","+Math.Round(v.z*10000);
        static string[] Faces(IEnumerable<MeshFilter> filters,Transform frame)
        {
            var output=new List<string>();
            foreach(var filter in filters)
            {
                Mesh mesh=filter.sharedMesh;Need(mesh!=null&&mesh.isReadable,"unreadable source "+filter.name);
                var matrix=frame.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                var vertices=mesh.vertices.Select(v=>Vertex(matrix.MultiplyPoint3x4(v))).ToArray();var indices=mesh.triangles;
                for(int i=0;i<indices.Length;i+=3)
                {
                    // Winding and triangulation must survive the original merge.
                    var a=vertices[indices[i]];var b=vertices[indices[i+1]];var c=vertices[indices[i+2]];
                    var choices=new[]{a+";"+b+";"+c,b+";"+c+";"+a,c+";"+a+";"+b};
                    Array.Sort(choices,StringComparer.Ordinal);output.Add(choices[0]);
                }
            }
            output.Sort(StringComparer.Ordinal);return output.ToArray();
        }
        static MeshFilter Match(Transform world,MeshFilter[] native,Transform owner)
        {
            var expected=Faces(native,owner);
            Need(expected.Length>0,"empty native proof");
            var hits=world.GetComponentsInChildren<MeshFilter>(true)
                .Where(f=>f.transform.parent==world&&f.name.StartsWith("SectorArchitecture_",StringComparison.Ordinal))
                .Where(f=>f.sharedMesh!=null&&f.sharedMesh.triangles.Length==expected.Length*3)
                .Where(f=>Faces(new[]{f},world).SequenceEqual(expected)).ToArray();
            Need(hits.Length==1,"expected exactly one complete material-merged group for "+native[0].name+"; actual "+hits.Length);
            return hits[0];
        }
        static MeshFilter[] Parts(Transform parent,string name)
        {var node=parent.Find(name);return node==null?Array.Empty<MeshFilter>():node.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null).ToArray();}

        /// <param name="persist">Caller persists each returned mesh/material before saving the scene.</param>
        public static JArray Apply(Transform world,Transform owner,RoaSectorSurface.Profile profile,Func<Object,string,Object> persist)
        {
            Need(owner.localToWorldMatrix==Matrix4x4.identity,"original native overview merge expects the identity local scene frame");
            var rows=new JArray();
            foreach(var bridge in profile.bridges??Array.Empty<RoaSectorSurface.Route>())
            {
                if(!RoaRoadPresentation.GroundedBridge(profile.zoneId,bridge.id))continue;
                var deck=owner.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name=="SectorBridge_"+bridge.id);
                var structure=Parts(deck.transform.parent,"BridgeStructure_"+bridge.id);
                var rails=Parts(deck.transform.parent,"BridgeHandrails_"+bridge.id);
                // Local ApplyPrepared disables presentation nodes, retaining their literal meshes for this proof.
                Need(structure.All(f=>!f.gameObject.activeInHierarchy)&&rails.All(f=>!f.gameObject.activeInHierarchy),"local conversion must precede overview delivery");
                string finalName="GroundedRoadFinish_"+profile.zoneId+"_"+bridge.id;
                var existing=world.Find(finalName);
                if(existing!=null)
                {
                    Need(Faces(new[]{existing.GetComponent<MeshFilter>()},world).SequenceEqual(Faces(new[]{deck},owner)),"existing delivered floor differs");
                    rows.Add(new JObject{["bridgeId"]=bridge.id,["alreadyDelivered"]=true});continue;
                }
                var oldBody=Match(world,new[]{deck}.Concat(structure).ToArray(),owner);
                MeshFilter oldRails=rails.Length==0?null:Match(world,rails,owner);
                var mesh=new Mesh{name=finalName,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
                mesh.CombineMeshes(new[]{new CombineInstance{mesh=deck.sharedMesh,transform=owner.worldToLocalMatrix*deck.transform.localToWorldMatrix}},true,true);
                Need(mesh.triangles.Length==deck.sharedMesh.triangles.Length,"thin floor triangle loss");
                var saved=(Mesh)persist(mesh,profile.zoneId+"-"+bridge.id+"-floor.asset");
                var material=deck.GetComponent<MeshRenderer>().sharedMaterial;Need(material!=null,"local gravel material missing");
                string oldBodyName=oldBody.name,oldRailName=oldRails?.name;
                Object.DestroyImmediate(oldBody.gameObject);if(oldRails!=null)Object.DestroyImmediate(oldRails.gameObject);
                var go=new GameObject(finalName);go.layer=RoaWorldMap3D.MapLayer;go.transform.SetParent(world,false);
                go.AddComponent<MeshFilter>().sharedMesh=saved;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                rows.Add(new JObject{["zoneId"]=profile.zoneId,["bridgeId"]=bridge.id,["matchedOldBody"]=oldBodyName,["matchedOldRails"]=oldRailName,["actualTriangleMatch"]=true,["positionToleranceMetres"]=.0001,["floorTriangles"]=saved.triangles.Length/3,["otherArchitectureRetained"]=true});
            }
            return rows;
        }
    }
}
#endif
