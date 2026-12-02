using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only saved-mesh and player capsule proof for the Stvor retaining footing.</summary>
    public static class RoaRoadBankFootingProbe
    {
        [MenuItem("Realm of Ashes/Zones/Check saved retaining footing")]
        public static void Run()
        {
            string reportPath=Environment.GetEnvironmentVariable("ROA_FOOTING_REPORT");
            var rows=new List<object>();var failures=new List<string>();string sourceHash=null;
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string preview=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
                string focusPath=Environment.GetEnvironmentVariable("ROA_FOOTING_FOCI");
                if(string.IsNullOrWhiteSpace(preview)||string.IsNullOrWhiteSpace(focusPath)||string.IsNullOrWhiteSpace(reportPath))
                    throw new InvalidOperationException("Saved footing probe requires preview, focus and report paths");
                sourceHash=JObject.Parse(File.ReadAllText(preview)).Value<string>("sourceHash");
                JObject focus=JObject.Parse(File.ReadAllText(focusPath));
                if(focus.Value<string>("sourceHash")!=sourceHash)throw new InvalidOperationException("Footing focus source hash mismatch");
                RoaSectorSurface.Profile p=RoaSectorSurface.Find("z_09_13");
                if(p==null||p.zoneId!="z_09_13"||!p.hasRoadBankContactFootings||p.roadBankContactFootings?.Length!=1
                    ||!p.hasRoadBankContactWalls||p.roadBankContactWalls?.Length!=1)
                    throw new InvalidOperationException("Missing complete retaining footing profile");
                string definitionPath=Path.Combine(repository,"data/zones/authored/z_09_13.json");
                if(JObject.Parse(File.ReadAllText(definitionPath)).Value<string>("sectorSurfaceVersion")!=sourceHash)
                    throw new InvalidOperationException("Saved sector version differs from the footing candidate");
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("z_09_13"));
                RoaUnityLocationScene location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                MeshCollider ground=location?.GroundRenderer?.GetComponent<MeshCollider>();
                if(ground==null||!ground.enabled||ground.sharedMesh==null)throw new InvalidOperationException("Missing saved Ground MeshCollider");
                RoaSectorSurface.RoadBankFooting foot=p.roadBankContactFootings[0];
                if(foot.id!="bank_0_foot_0"||foot.points?.Length!=193)
                    throw new InvalidOperationException("Incomplete saved footing source sections");
                MeshFilter[] found=location.GetComponentsInChildren<MeshFilter>(true)
                    .Where(f=>f.name.StartsWith("RoadBankFooting_",StringComparison.Ordinal)).ToArray();
                if(found.Length!=1||found[0].name!="RoadBankFooting_bank_0_foot_0")
                    throw new InvalidOperationException("Saved scene has "+found.Length+" footing meshes instead of one continuous ribbon");
                MeshFilter filter=found[0];MeshCollider collider=filter.GetComponent<MeshCollider>();
                MeshRenderer renderer=filter.GetComponent<MeshRenderer>();
                if(!filter.gameObject.activeInHierarchy||renderer==null||!renderer.enabled||collider==null||!collider.enabled
                    ||filter.sharedMesh==null||filter.sharedMesh!=collider.sharedMesh
                    ||filter.sharedMesh.vertexCount!=foot.points.Length*4
                    ||filter.sharedMesh.triangles.Length/3!=(foot.points.Length-1)*8+4
                    ||string.IsNullOrEmpty(AssetDatabase.GetAssetPath(filter.sharedMesh)))
                    throw new InvalidOperationException("Saved footing renderer/collider/mesh asset does not match the complete source ribbon");
                Physics.SyncTransforms();
                float maxBottomAboveGround=float.NegativeInfinity,minEmbed=float.PositiveInfinity;int supportRays=0;
                for(int i=1;i<foot.points.Length;i++)for(int along=0;along<=4;along++)for(int across=0;across<=2;across++)
                {
                    float t=along/4f,u=across/2f;
                    RoaSectorSurface.RoadBankFootingPoint a=foot.points[i-1],b=foot.points[i];
                    float x=Mathf.Lerp(Mathf.Lerp(a.x,a.outerX,u),Mathf.Lerp(b.x,b.outerX,u),t);
                    float z=Mathf.Lerp(Mathf.Lerp(a.z,a.outerZ,u),Mathf.Lerp(b.z,b.outerZ,u),t);
                    float bottom=Mathf.Lerp(a.bottom,b.bottom,t);
                    RaycastHit groundHit=GroundHit(ground,x,z);
                    float above=bottom-groundHit.point.y;
                    maxBottomAboveGround=Mathf.Max(maxBottomAboveGround,above);
                    minEmbed=Mathf.Min(minEmbed,-above);supportRays++;
                    if(above>-.05f)failures.Add($"Unsupported footing section {i} at {x},{z}: bottom {bottom}, saved ground {groundHit.point.y}");
                }
                int colliderRays=0;
                foreach(int index in new[]{24,38,187})
                {
                    RoaSectorSurface.RoadBankFootingPoint q=foot.points[index];
                    float x=(q.x+q.outerX)*.5f,z=(q.z+q.outerZ)*.5f;
                    if(!collider.Raycast(new Ray(new Vector3(x,ground.bounds.max.y+100,z),Vector3.down),out _,ground.bounds.size.y+200))
                        failures.Add("Saved footing collider has no upper face at section "+index);
                    else colliderRays++;
                }
                foreach(JObject item in (JArray)focus["focuses"])
                {
                    int index=item.Value<int>("index");
                    if(index<0||index>=foot.points.Length)throw new InvalidOperationException("Invalid focus section "+index);
                    JObject points=(JObject)item["points"];
                    Vector2 hintedStart=XZ((JObject)points["roadSide"]),hintedTarget=XZ((JObject)points["wetTarget"]);
                    bool nearWater=index!=187;
                    var result=ProbeApproach(p,ground,foot,index,hintedStart,hintedTarget,nearWater);
                    rows.Add(result);
                    if(!result.ok)failures.Add(result.failure);
                }
                var report=new{schema="roa.savedRoadBankFooting.v1",sourceHash,zone="z_09_13",
                    asset=AssetDatabase.GetAssetPath(filter.sharedMesh),vertices=filter.sharedMesh.vertexCount,
                    triangles=filter.sharedMesh.triangles.Length/3,supportRays,maxBottomAboveGround,minEmbed,
                    colliderRays,rows,failures};
                File.WriteAllText(reportPath,JsonConvert.SerializeObject(report,Formatting.Indented)+"\n");
                if(failures.Count>0)throw new InvalidOperationException("Saved retaining footing has "+failures.Count+" defects; see "+reportPath);
                Debug.Log("[FOOTING] PASS saved ribbon, "+supportRays+" Ground support rays, "+rows.Count+" actual capsule foci");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error)
            {
                if(!string.IsNullOrWhiteSpace(reportPath)&&!File.Exists(reportPath))
                    File.WriteAllText(reportPath,JsonConvert.SerializeObject(new{schema="roa.savedRoadBankFooting.v1",sourceHash,rows,failures,error=error.ToString()},Formatting.Indented)+"\n");
                Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }

        private static RaycastHit GroundHit(MeshCollider ground,float x,float z)
        {
            if(!ground.Raycast(new Ray(new Vector3(x,ground.bounds.max.y+100,z),Vector3.down),out RaycastHit hit,ground.bounds.size.y+200))
                throw new InvalidOperationException("Saved Ground has no ray at "+x+","+z);
            return hit;
        }
        private static Vector2 XZ(JObject point)=>new Vector2(point.Value<float>("x"),point.Value<float>("z"));
        private static bool WetFootprint(RoaSectorSurface.Profile p,Vector2 at,float radius)
        {
            if(RoaSectorSurface.IsWaterAt(p,at.x,at.y,radius))return true;
            for(int k=0;k<16;k++)
            {
                float angle=k*Mathf.PI/8;
                if(RoaSectorSurface.IsWaterAt(p,at.x+radius*Mathf.Cos(angle),at.y+radius*Mathf.Sin(angle)))return true;
            }
            return false;
        }
        private sealed class WetWitness
        {
            public string sample;public int ringIndex;public float[] xz;
            public float savedGroundY,waterY,bodyBottomY,bodyBottomAboveWater;
            public bool centreWet,volumeWet;
        }
        private static WetWitness[] FindWetWitnesses(RoaSectorSurface.Profile p,MeshCollider ground,
            CharacterController body,int step)
        {
            Vector3 position=body.transform.position;
            float bodyBottom=position.y+body.center.y-body.height*.5f-body.skinWidth;
            Vector2 at=new Vector2(position.x,position.z);
            if(!WetFootprint(p,at,body.radius+body.skinWidth))return Array.Empty<WetWitness>();
            var witnesses=new List<WetWitness>();
            WetWitness Check(string sample,int index,float x,float z,bool centre)
            {
                if(!RoaSectorSurface.IsWaterAt(p,x,z))return null;
                RaycastHit hit=GroundHit(ground,x,z);
                RoaSectorSurface.WaterSample water=RoaSectorSurface.WaterAt(p,x,z);
                if(!water.Inside&&water.Distance>.00001f)
                    throw new InvalidOperationException("Native wet witness outside water at step "+step+" "+sample+index);
                return new WetWitness{sample=sample,ringIndex=index,xz=new[]{x,z},
                    savedGroundY=hit.point.y,waterY=water.Height,bodyBottomY=bodyBottom,
                    bodyBottomAboveWater=bodyBottom-water.Height,centreWet=centre,
                    volumeWet=bodyBottom<=water.Height};
            }
            WetWitness witness=Check("centre",-1,at.x,at.y,true);
            if(witness!=null)witnesses.Add(witness);
            float radius=body.radius+body.skinWidth;
            for(int k=0;k<8;k++)
            {
                float angle=k*Mathf.PI/4;
                witness=Check("native-radius-8",k,at.x+radius*Mathf.Cos(angle),at.y+radius*Mathf.Sin(angle),false);
                if(witness!=null)witnesses.Add(witness);
            }
            for(int k=0;k<16;k++)
            {
                float angle=k*Mathf.PI/8;
                witness=Check("perimeter-16",k,at.x+radius*Mathf.Cos(angle),at.y+radius*Mathf.Sin(angle),false);
                if(witness!=null)witnesses.Add(witness);
            }
            if(witnesses.Count==0)throw new InvalidOperationException("Unresolved native wet footprint at step "+step);
            return witnesses.ToArray();
        }
        private static bool ClearStart(CharacterController body,MeshCollider ground)
        {
            Vector3 centre=body.transform.position+body.center;
            float half=Mathf.Max(0,body.height*.5f-body.radius);
            foreach(Collider collider in Physics.OverlapCapsule(centre+Vector3.up*half,centre-Vector3.up*half,body.radius))
            {
                if(collider==body||collider==ground||collider.isTrigger)continue;
                if(Physics.ComputePenetration(body,body.transform.position,body.transform.rotation,
                    collider,collider.transform.position,collider.transform.rotation,out _,out float penetration)
                    &&penetration>.02f)return false;
            }
            return true;
        }
        private sealed class ApproachResult
        {
            public bool ok;public string failure;public int index;public bool nearWater;
            [JsonIgnore] public Vector3 start,target,reached;
            public float[] startXYZ=>new[]{start.x,start.y,start.z};
            public float[] targetXYZ=>new[]{target.x,target.y,target.z};
            public float[] reachedXYZ=>new[]{reached.x,reached.y,reached.z};
            public int steps;public float minTargetDistance;
            public bool sideCollision;public string[] contacts;public float startSlope,targetGround,targetWater;
            public int raw2DWetSteps,centreWetSteps,volumeWetSteps;
            public WetWitness firstOverhang,firstCentreWet,firstVolumeWet;
            public WetWitness[] firstOverhangWitnesses;
        }
        private static ApproachResult ProbeApproach(RoaSectorSurface.Profile p,MeshCollider ground,
            RoaSectorSurface.RoadBankFooting foot,int index,Vector2 hintStart,Vector2 hintTarget,bool nearWater)
        {
            var result=new ApproachResult{index=index,nearWater=nearWater,minTargetDistance=float.PositiveInfinity};
            var targetHit=GroundHit(ground,hintTarget.x,hintTarget.y);
            RoaSectorSurface.WaterSample water=RoaSectorSurface.WaterAt(p,hintTarget.x,hintTarget.y);
            result.target=new Vector3(hintTarget.x,targetHit.point.y,hintTarget.y);
            result.targetGround=targetHit.point.y;result.targetWater=water.Height;
            if(nearWater&&(!RoaSectorSurface.IsWaterAt(p,hintTarget.x,hintTarget.y)
                ||targetHit.point.y>=water.Height+.02f*p.gain/160))
            {result.failure="No genuinely wet saved-Ground target at section "+index;return result;}
            if(!nearWater&&RoaSectorSurface.IsWaterAt(p,hintTarget.x,hintTarget.y))
            {result.failure="High dry section was labelled wet at section "+index;return result;}
            GameObject walker=null;
            try
            {
                walker=new GameObject("SavedFootingCapsule_"+index);
                CharacterController body=walker.AddComponent<CharacterController>();
                body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;
                RoaPlayerController.ConfigureAuthoritativeCollision(body);
                var candidates=new List<Vector2>{hintStart};
                for(float r=.25f;r<=1.5f;r+=.25f)for(int k=0;k<16;k++)
                {float a=k*Mathf.PI/8;candidates.Add(hintStart+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*r);}
                bool found=false;
                foreach(Vector2 candidate in candidates)
                {
                    if(WetFootprint(p,candidate,body.radius+body.skinWidth))continue;
                    RaycastHit hit;
                    try{hit=GroundHit(ground,candidate.x,candidate.y);}catch(InvalidOperationException){continue;}
                    float slope=Vector3.Angle(hit.normal,Vector3.up);
                    if(slope>body.slopeLimit)continue;
                    walker.transform.position=new Vector3(candidate.x,hit.point.y+body.height*.5f+.08f,candidate.y);
                    Physics.SyncTransforms();
                    if(!ClearStart(body,ground))continue;
                    body.Move(Vector3.down*.12f);
                    Vector2 settled=new Vector2(walker.transform.position.x,walker.transform.position.z);
                    if(WetFootprint(p,settled,body.radius+body.skinWidth)||!ClearStart(body,ground))continue;
                    result.start=walker.transform.position;result.startSlope=slope;found=true;break;
                }
                if(!found){result.failure="No clear dry saved-Ground capsule start at section "+index;return result;}
                Vector2 target=hintTarget;
                int attempts=Mathf.CeilToInt(Vector2.Distance(new Vector2(result.start.x,result.start.z),target)/.08f)*5+40;
                var contacts=new HashSet<string>(StringComparer.Ordinal);
                for(int step=0;step<attempts;step++)
                {
                    Vector2 current=new Vector2(walker.transform.position.x,walker.transform.position.z);
                    float distance=Vector2.Distance(current,target);
                    result.minTargetDistance=Mathf.Min(result.minTargetDistance,distance);
                    if(distance<.08f)break;
                    Vector2 delta=(target-current).normalized*Mathf.Min(.08f,distance);
                    CollisionFlags flags=body.Move(new Vector3(delta.x,-.04f,delta.y));
                    result.sideCollision|=(flags&CollisionFlags.Sides)!=0;
                    result.steps++;
                    Vector2 reached=new Vector2(walker.transform.position.x,walker.transform.position.z);
                    WetWitness[] wet=FindWetWitnesses(p,ground,body,step);
                    if(wet.Length>0)
                    {
                        result.raw2DWetSteps++;
                        result.firstOverhang??=wet[0];
                        result.firstOverhangWitnesses??=wet;
                        WetWitness centreWet=wet.FirstOrDefault(w=>w.centreWet);
                        WetWitness volumeWet=wet.FirstOrDefault(w=>w.volumeWet);
                        if(centreWet!=null)
                        {result.centreWetSteps++;result.firstCentreWet??=centreWet;
                            result.failure="Player centre entered authoritative native wet area at section "+index+" step "+step;}
                        if(volumeWet!=null)
                        {result.volumeWetSteps++;result.firstVolumeWet??=volumeWet;
                            result.failure="Player capsule volume intersected native water at section "+index+" step "+step;}
                    }
                    Vector3 centre=walker.transform.position+body.center;
                    float half=Mathf.Max(0,body.height*.5f-body.radius);
                    foreach(Collider other in Physics.OverlapCapsule(centre+Vector3.up*half,centre-Vector3.up*half,
                        body.radius+body.skinWidth+.15f))
                        if(other!=body&&other!=ground&&other.enabled&&!other.isTrigger
                            &&(other.name.StartsWith("RoadBank",StringComparison.Ordinal)||other.name=="SectorWaterBarrier"))
                            contacts.Add(other.name);
                    if(result.failure!=null)break;
                    if(Vector2.Distance(reached,current)<.0001f&&result.sideCollision)break;
                }
                result.reached=walker.transform.position;result.contacts=contacts.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                if(result.failure!=null)return result;
                if(nearWater)
                {
                    if(result.minTargetDistance<.55f)
                        result.failure="Capsule reached wet footing target at section "+index;
                    else if(!result.sideCollision||!result.contacts.Any(name=>name.StartsWith("RoadBank",StringComparison.Ordinal)
                        ||name=="SectorWaterBarrier"))
                        result.failure="Wet approach did not exercise saved wall, footing or water barrier at section "+index;
                }
                result.ok=result.failure==null;return result;
            }
            finally{if(walker!=null)Object.DestroyImmediate(walker);}
        }
    }
}
