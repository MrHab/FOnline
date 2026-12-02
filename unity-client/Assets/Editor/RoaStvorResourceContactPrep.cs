#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    internal static class RoaStvorResourceContactPrep
    {
        // Bounded authored placement, with the existing exact native cone test.
        // Neither the mesh/scale nor the protected resource batch status changes.
        internal static void Apply(string[] zones)
        {
            string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            var receipt=new JArray();
            var writes=new System.Collections.Generic.Dictionary<string,(string original,string updated)>();
            foreach(string id in zones)
            {
                var p=RoaSectorSurface.Find(id);
                string file=Path.Combine(repository,"data/zones/authored/"+id+".json");
                string original=File.ReadAllText(file);var definition=JObject.Parse(original);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,p,definition,file);
                RoaSectorSurface.RestoreSource(location.GroundRenderer);
                RoaCanonicalSourceTransforms.Apply(location,definition);
                var rows=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
                Mesh mesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,RoaSectorSurface.ReliefFor(p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey)));
                try
                {
                    var ground=new RoaMeshSurfaceHeight(mesh);bool changed=false;
                    foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.ServerArchetypeId=="deadwood"))
                    {
                        var placement=p.placements?.SingleOrDefault(q=>q.id==marker.StableObjectId);
                        if(placement?.remove==true)continue;
                        var row=rows[marker.StableObjectId];var source=(JObject)(row["surfaceSourcePosition"]??row["position"]);
                        float sourceY=source.Value<float>("y");
                        float x=placement!=null?placement.x:source.Value<float>("x"),z=placement!=null?placement.z:source.Value<float>("z");
                        var scale=marker.transform.localScale;var rotation=marker.transform.rotation;
                        var candidates=(from ix in Enumerable.Range(-8,17) from iz in Enumerable.Range(-8,17)
                            let distance=ix*ix+iz*iz where distance<=64 orderby distance,ix,iz select new Vector2(x+ix*.25f,z+iz*.25f));
                        bool found=false;float delta=0;Vector3 tip=default;Vector3[] ring=null;
                        foreach(var candidate in candidates)
                        {
                            if(!ground.TryHeight(candidate.x,candidate.y,out float nominal))continue;
                            var approach=row["surfaceInteractionApproach"] as JObject;
                            if(approach!=null)
                            {
                                float ax=approach.Value<float>("x"),az=approach.Value<float>("z");
                                if(!ground.TryHeight(ax,az,out float ah)||Vector3.Distance(new Vector3(ax,ah,az),new Vector3(candidate.x,nominal,candidate.y))>2.5f)continue;
                            }
                            if(!ClearSite(candidate,p,rows,marker.StableObjectId))continue;
                            marker.transform.position=new Vector3(candidate.x,sourceY+nominal,candidate.y);
                            Require(RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture,out tip,out ring),"Missing actual native root "+marker.StableObjectId);
                            bool dry=true;
                            foreach(var point in ring.Concat(new[]{tip}))
                            {if(!ground.TryHeight(point.x,point.z,out float h)){dry=false;break;}var water=RoaSectorSurface.WaterAt(p,point.x,point.z);if(water.Inside&&h<water.Height+.15f){dry=false;break;}}
                            if(!dry||!ground.TryHeight(tip.x,tip.z,out float tipSoil)||!ground.TryHeightRange(ring.Min(v=>v.x),ring.Max(v=>v.x),ring.Min(v=>v.z),ring.Max(v=>v.z),out float minimum,out float maximum))continue;
                            float low=maximum-ring.Min(v=>v.y)+.001f,high=tipSoil-tip.y-.001f;
                            if(low>high)continue;delta=Mathf.Clamp(0,low,high);if(Mathf.Abs(delta)>2)continue;
                            marker.transform.position+=Vector3.up*delta;found=true;break;
                        }
                        Require(found,"No bounded dry root site with reachable approach "+id+"/"+marker.StableObjectId);
                        Require(RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture,out tip,out ring)
                            &&RoaSectorSurface.TryNativeDeadwoodRootFit(tip,ring,ground,out float final),"Actual native root still HOLD "+marker.StableObjectId);
                        Require(marker.transform.localScale==scale&&marker.transform.rotation==rotation,"Native root size/orientation changed");
                        float afterX=marker.transform.position.x,afterZ=marker.transform.position.z;
                        if(afterX!=x||afterZ!=z)
                        {
                            Require(placement!=null,"Root relocation needs an explicit existing placement");
                            placement.x=afterX;placement.z=afterZ;
                        }
                        if(Mathf.Abs(delta)>.00001f)
                        {
                            row["surfaceSourcePosition"]=source.DeepClone();row["surfaceSourcePosition"]["y"]=sourceY+delta;
                            changed=true;
                        }
                        receipt.Add(new JObject{["zoneId"]=id,["id"]=marker.StableObjectId,["xBefore"]=x,["zBefore"]=z,["x"]=afterX,["z"]=afterZ,["sourceYBefore"]=sourceY,["sourceYAfter"]=sourceY+delta,["verticalCorrection"]=delta,["actualNativeRootPassed"]=true});
                    }
                    if(changed)
                        writes.Add(id,(original,definition.ToString()+"\n"));
                }
                finally{Object.DestroyImmediate(mesh);}
                Debug.Log("[STVOR ROOT CONTACT] verified "+id);
            }
            foreach(var entry in writes)
            {
                string backup=Path.Combine("D:/FOnline-work-runtime/dam-cleanup-oct24/pre-root-contact",entry.Key+".json");Directory.CreateDirectory(Path.GetDirectoryName(backup));
                if(!File.Exists(backup))File.WriteAllText(backup,entry.Value.original);
                File.WriteAllText(Path.Combine(repository,"data/zones/authored/"+entry.Key+".json"),entry.Value.updated);
            }
            File.WriteAllText("D:/FOnline-work-runtime/dam-cleanup-oct24/root-contact.json",receipt.ToString());
        }
        static bool ClearSite(Vector2 at,RoaSectorSurface.Profile p,System.Collections.Generic.Dictionary<string,JObject> rows,string own)
        {
            foreach(var row in rows.Values)
            {
                if(row.Value<string>("id")==own||row.Value<string>("collision")=="none")continue;
                var moved=p.placements?.SingleOrDefault(q=>q.id==row.Value<string>("id"));if(moved?.remove==true)continue;
                var position=(JObject)(row["surfaceSourcePosition"]??row["position"]);
                float x=moved!=null?moved.x:position.Value<float>("x"),z=moved!=null?moved.z:position.Value<float>("z");
                var footprint=row["footprint"] as JObject;if(footprint==null)continue;
                float radius=new Vector2(footprint.Value<float>("x"),footprint.Value<float>("z")).magnitude*.5f+.85f;
                if(Vector2.Distance(at,new Vector2(x,z))<radius)return false;
            }
            return true;
        }
        static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    }
}
#endif
