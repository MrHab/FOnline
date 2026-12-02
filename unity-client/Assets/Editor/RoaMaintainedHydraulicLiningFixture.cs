#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEditor;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaMaintainedHydraulicLiningFixture
    {
        private static RoaSectorSurface.Point Q(float x,float z,float h=0)=>new RoaSectorSurface.Point{x=x,z=z,h=h};
        private static Mesh Ground(float offset,float slope=0)=>new Mesh{vertices=new[]{new Vector3(-10,offset-10*slope,-10),new Vector3(10,offset+10*slope,-10),new Vector3(-10,offset-10*slope,10),new Vector3(10,offset+10*slope,10)},triangles=new[]{0,2,1,1,2,3}};
        private static ConvexVolume Box(string id,Vector3 centre,float half)
        {
            var v=new Vector3[8];for(int k=0;k<8;k++)v[k]=centre+new Vector3((k&1)==0?-half:half,(k&2)==0?-half:half,(k&4)==0?-half:half);
            return new ConvexVolume{id=id,vertices=v,indices=new[]{0,2,3,0,3,1,4,5,7,4,7,6,0,1,5,0,5,4,2,6,7,2,7,3,0,4,6,0,6,2,1,3,7,1,7,5}};
        }
        private static void Reject(Action run,string name){bool held=false;try{run();}catch(InvalidOperationException){held=true;}Require(held,"fixture did not reject "+name);}
        public static JObject Validate()
        {
            Mesh before=null,after=null,water=null,solid=null;GameObject root=null;
            try
            {
                before=Ground(1);after=Ground(0);water=new Mesh();var p=new RoaSectorSurface.Profile{zoneId="explicit_hydraulic_fixture",width=20,depth=20,gain=160,hasGroundLattice=true,groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64)},foundations=new[]{new RoaSectorSurface.Foundation{id="maintained_fixture",afterRoads=true,blend=.5f,points=new[]{Q(-5,-.5f),Q(5,-.5f),Q(5,.5f),Q(-5,.5f)},levelPoints=new[]{Q(-5,0),Q(5,0)}}}};
                var recipe=new RoaMaintainedHydraulicLiningProducer.Recipe{schema=RoaMaintainedHydraulicLiningProducer.RecipeSchema,id="explicit_maintained_test",hydraulicOwnerId="zero_controlled_collector",foundationId="maintained_fixture",sourceFoundationIndex=0,beforeCatalogSHA256=new string('1',64),afterCatalogSHA256=new string('2',64),axis=new[]{Q(-5,0),Q(5,0)},halfReachNative=1,frontCoverFullMetres=.01f,backEmbedFullMetres=.2f};
                var binding=new NativeBinding{ownerZoneId=p.zoneId,sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,beforeMeshHash=MeshHash(before.vertices,before.triangles),afterMeshHash=MeshHash(after.vertices,after.triangles),actualWaterMeshHash=MeshHash(water.vertices,water.triangles),beforeCaptureSHA256=new string('3',64),afterCaptureSHA256=new string('4',64),trafficCaptureSHA256=new string('5',64),bearingsCaptureSHA256=new string('6',64)};
                var traffic=new[]{Box("explicit_far_traffic",new Vector3(0,5,0),.5f)};var bearings=Array.Empty<ConvexVolume>();
                var data=RoaMaintainedHydraulicLiningProducer.BuildData(p,recipe,before,after,water,traffic,bearings,binding);Require(data.requiredFaceArea>23&&data.requiredFaceArea<23.2,"physical finite capsule area lost");Require(Math.Abs(data.requiredFaceArea-data.coveredFaceArea)<1e-4,"full hydraulic lining coverage failed");
                var verified=RoaMaintainedHydraulicLiningProducer.Verify(p,recipe,data,before,after,water,traffic,bearings,binding);
                solid=RoaMaintainedHydraulicLiningProducer.BuildClosedMesh(verified);root=new GameObject("ExplicitMaintainedHydraulicFixture");var collider=root.AddComponent<MeshCollider>();collider.sharedMesh=solid;Physics.SyncTransforms();Require(collider.Raycast(new Ray(new Vector3(0,4,0),Vector3.down),out var hit,10)&&Math.Abs(hit.point.y-.01f)<.00001f,"actual hydraulic concrete collider/top missing");
                var empty=JsonUtility.FromJson<RoaMaintainedHydraulicLiningProducer.Data>(JsonUtility.ToJson(data));empty.panels=Array.Empty<RoaMaintainedHydraulicLiningProducer.Panel>();empty.requiredFaceArea=empty.coveredFaceArea=0;empty.geometryHash=RoaMaintainedHydraulicLiningProducer.GeometryHash(empty);Reject(()=>RoaMaintainedHydraulicLiningProducer.Verify(p,recipe,empty,before,after,water,traffic,bearings,binding),"empty/rehashed derived coverage");
                Reject(()=>RoaMaintainedHydraulicLiningProducer.BuildData(p,recipe,before,after,water,traffic,new[]{Box("actual_high_body",new Vector3(0,.01f,0),.04f)},binding),"true full-body overlap");
                recipe.halfReachNative=.7f;Reject(()=>RoaMaintainedHydraulicLiningProducer.BuildData(p,recipe,before,after,water,traffic,bearings,binding),"omitted source soil shoulder");recipe.halfReachNative=1;
                Object.DestroyImmediate(before);Object.DestroyImmediate(after);Object.DestroyImmediate(water);before=Ground(1,2);after=Ground(0,2);water=new Mesh{vertices=new[]{new Vector3(6.08f,20,-.001f),new Vector3(6.10f,20,-.001f),new Vector3(6.09f,20,.001f)},triangles=new[]{0,2,1}};binding.beforeMeshHash=MeshHash(before.vertices,before.triangles);binding.afterMeshHash=MeshHash(after.vertices,after.triangles);binding.actualWaterMeshHash=MeshHash(water.vertices,water.triangles);
                Reject(()=>RoaMaintainedHydraulicLiningProducer.BuildData(p,recipe,before,after,water,traffic,bearings,binding),"tiny wet patch only beneath shifted back prism");
                Debug.Log("[MAINTAINED HYDRAULIC FIXTURE] finite coverage + actual collider + independent empty replay + full-body SAT + source shoulder + prism-offset-only water PASS; explicit synthetic inputs, world/construction acceptance false");
                return new JObject{["schema"]="roa.actualMaintainedHydraulicCapabilityFixture.v410",["status"]="PASS",["requiredFaceArea"]=data.requiredFaceArea,["coveredFaceArea"]=data.coveredFaceArea,["panels"]=data.panels.Length,["actualConcreteVertices"]=solid.vertexCount,["actualConcreteTriangles"]=solid.triangles.Length/3,["actualColliderHitY"]=hit.point.y,["negativeCases"]=new JArray("empty-rehashed-replay","true-full-body-SAT","missing-source-shoulder","tiny-back-offset-water"),["explicitSyntheticSource"]=true,["constructionAccepted"]=false,["worldAccepted"]=false};
            }
            finally{if(root!=null)Object.DestroyImmediate(root);foreach(var mesh in new[]{before,after,water,solid})if(mesh!=null)Object.DestroyImmediate(mesh);}
        }
        public static void Run(){try{Validate();if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}}
    }
}
#endif
