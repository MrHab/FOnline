#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only finite check of unchanged resource bearings and the new water-control geometry.</summary>
    public static class RoaDamRealismEcologyAudit
    {
        sealed class Face
        {
            public Vector3 a,b,c;
            public string name;
            public Bounds bounds;
        }
        static void Need(bool ok,string text){if(!ok)throw new InvalidOperationException("Dam ecology: "+text);}
        static Vector3[] Native(Mesh mesh)=>RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
        static RoaMeshSurfaceHeight Heights(Mesh mesh,Transform frame)=>new RoaMeshSurfaceHeight(Native(mesh).Select(frame.TransformPoint).ToArray(),mesh.triangles);

        public static JObject Run(RoaUnityLocationScene location)
        {
            Need(location!=null,"location absent");
            string zone=location.LocationId;
            Need(zone=="z_09_13"||zone=="z_10_13","unexpected zone "+zone);
            var p=RoaSectorSurface.Find(zone);
            var stamp=location.GroundRenderer.GetComponent<RoaDamExcavationSource>();
            var groundFilter=location.GroundRenderer.GetComponent<MeshFilter>();
            var groundCollider=location.GroundRenderer.GetComponent<MeshCollider>();
            Need(stamp!=null&&stamp.OriginalGround!=null&&groundFilter.sharedMesh==stamp.PreparedGround
                &&groundCollider!=null&&groundCollider.enabled&&groundCollider.sharedMesh==groundFilter.sharedMesh,"saved soil render/collider identity");
            var before=Heights(stamp.OriginalGround,groundFilter.transform);
            var after=Heights(groundFilter.sharedMesh,groundFilter.transform);
            var nativeRoot=location.transform.Find(RoaStvorHydraulicInfrastructure.RootName);
            Need(nativeRoot!=null,"hydraulic root absent");
            var colliders=nativeRoot.GetComponentsInChildren<MeshCollider>(true).Where(c=>c.enabled&&c.gameObject.activeInHierarchy
                &&(c.name=="StvorDamConcreteBody"||c.name.StartsWith("StvorOutletConcrete_",StringComparison.Ordinal))).ToArray();
            Need(colliders.Any(c=>c.name=="StvorDamConcreteBody"),"body collision inventory absent");
            if(zone=="z_10_13")Need(colliders.Count(c=>c.name.StartsWith("StvorOutletConcrete_",StringComparison.Ordinal))==3,"three actual outlet colliders absent");
            var faces=Faces(colliders);
            var raw=Resources.Load<TextAsset>("RealmOfAshes/RuntimeSectors/"+zone);
            Need(raw!=null,"current runtime sector absent");
            var runtime=JObject.Parse(raw.text);
            var approaches=((JArray)runtime["interactionApproaches"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));
            var resources=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .Where(r=>r.gameObject.activeInHierarchy&&r.GameplayTags.Contains("resource")).OrderBy(r=>r.StableObjectId,StringComparer.Ordinal).ToArray();
            Need(resources.Length==(zone=="z_09_13"?17:11),"live resource inventory changed "+zone+" count="+resources.Length);
            var rows=new JArray();int samples=0,wood=0;float maximumDelta=0,minimumSeparation=float.PositiveInfinity;
            foreach(var marker in resources)
            {
                Matrix4x4 matrix=marker.transform.localToWorldMatrix;
                Vector3[] points;
                if(marker.ServerArchetypeId=="deadwood")
                {
                    Need(RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,Native,out Vector3 tip,out Vector3[] ring),"actual native root absent "+marker.StableObjectId);
                    points=ring.Concat(new[]{tip}).ToArray();wood++;
                }
                else
                {
                    var nativeParts=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.gameObject.activeInHierarchy&&f.GetComponent<MeshRenderer>()?.enabled==true).ToArray();
                    Need(nativeParts.Length>0,"resource has no actual enabled mesh "+marker.StableObjectId);
                    var whole=nativeParts.SelectMany(f=>Native(f.sharedMesh).Select(f.transform.TransformPoint)).ToArray();
                    float bottom=whole.Min(v=>v.y);
                    // These are unchanged native underside vertices, not a pivot or a guessed model AABB.
                    points=whole.Where(v=>v.y<=bottom+.08f).Distinct().ToArray();
                    Need(points.Length>0,"native underside absent "+marker.StableObjectId);
                }
                float localDelta=0,separation=float.PositiveInfinity;
                foreach(Vector3 at in points)
                {
                    float now=0;
                    Need(before.TryHeight(at.x,at.z,out float old)&&after.TryHeight(at.x,at.z,out now),"native base lost its soil "+marker.StableObjectId+" "+at);
                    float delta=Mathf.Abs(old-now);localDelta=Mathf.Max(localDelta,delta);maximumDelta=Mathf.Max(maximumDelta,delta);samples++;
                    Need(delta<=.005f,"changed soil under actual native base "+marker.StableObjectId+" delta="+delta);
                    var water=RoaSectorSurface.WaterAt(p,at.x,at.z);
                    Need(!water.Inside||now>=water.Height+.15f,"native resource base in water "+marker.StableObjectId);
                    foreach(Face face in faces)
                    {
                        if(InsideXZ(face,at))throw new InvalidOperationException("Dam ecology: native base enters new concrete footprint "+marker.StableObjectId+" / "+face.name);
                        separation=Mathf.Min(separation,PointTriangle(at,face.a,face.b,face.c));
                    }
                }
                Need(separation>.025f,"native base touches new concrete "+marker.StableObjectId);
                Need(approaches.TryGetValue(marker.StableObjectId,out JObject approach),"runtime approach absent "+marker.StableObjectId);
                float ax=approach.Value<float>("x"),az=approach.Value<float>("z");
                float h=0;
                Need(before.TryHeight(ax,az,out float oldApproach)&&after.TryHeight(ax,az,out h),"resource approach lost ground "+marker.StableObjectId);
                Need(Mathf.Abs(h-oldApproach)<=.005f,"changed soil under approach "+marker.StableObjectId);
                var apWater=RoaSectorSurface.WaterAt(p,ax,az);Need(!apWater.Inside||h>=apWater.Height+.15f,"approach in water "+marker.StableObjectId);
                // An intentionally conservative three-metre column uses the real authoritative collision radius.
                // This proves separation from the NEW geometry; existing room path reachability is unchanged.
                float radius=RoaPlayerController.AuthoritativeCollisionRadius;
                Vector3 low=new Vector3(ax,h+radius+.02f,az),high=new Vector3(ax,h+3f-radius,az);
                float clearance=float.PositiveInfinity;
                foreach(Face face in faces)
                {
                    Need(!InsideXZ(face,new Vector3(ax,h,az)),"approach enters new concrete footprint "+marker.StableObjectId+" / "+face.name);
                    clearance=Mathf.Min(clearance,SegmentTriangle(low,high,face));
                }
                Need(clearance>radius+.01f,"resource approach capsule intersects new concrete "+marker.StableObjectId+" clearance="+clearance);
                Need(matrix==marker.transform.localToWorldMatrix,"audit moved a native resource "+marker.StableObjectId);
                minimumSeparation=Mathf.Min(minimumSeparation,separation);
                rows.Add(new JObject{["id"]=marker.StableObjectId,["nativeBasePoints"]=points.Length,["maxNativeSoilDelta"]=localDelta,
                    ["minimumConcreteDistance"]=separation,["approachConcreteClearance"]=clearance,["rootTransformUnchanged"]=true});
            }
            return new JObject{["status"]="PASS",["zoneId"]=zone,["resources"]=rows,["nativeWoodRoots"]=wood,["basePoints"]=samples,
                ["maximumNativeSoilDelta"]=maximumDelta,["minimumNativeConcreteSeparation"]=minimumSeparation,
                ["soilRenderColliderSameMesh"]=true,["noRootRecalculationOrResourceMovement"]=true,["approachColumnHeight"]=3f,
                ["approachRadius"]=RoaPlayerController.AuthoritativeCollisionRadius,["basin"]=Basin(location,p,after,colliders)};
        }

        static JObject Basin(RoaUnityLocationScene location,RoaSectorSurface.Profile p,RoaMeshSurfaceHeight soil,MeshCollider[] colliders)
        {
            var dam=location.GetComponentInChildren<RoaStvorHydraulicInfrastructure>();
            var outlet=dam.Outlets.SingleOrDefault(r=>r.mouthZoneId==p.zoneId);
            if(outlet==null)return new JObject{["present"]=false};
            var source=JObject.Parse(Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey).text);
            var gate=((JArray)source["dam"]["gates"]).OfType<JObject>().Single(g=>g.Value<string>("id")==outlet.gateId);
            float half=gate.Value<float>("widthMap")*.5f;
            var route=new List<Vector3>{outlet.mouthAuthored};
            foreach(JObject row in (JArray)source["tailrace"]["centerline"])
            {float y=row.Value<float>("y");if(y<outlet.mouthAuthored.z&&y>outlet.apronEndAuthored.z)route.Add(new Vector3(row.Value<float>("x"),row.Value<float>("h"),y));}
            route.Add(outlet.apronEndAuthored);
            var waterSurfaces=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.gameObject.activeInHierarchy&&f.sharedMesh!=null&&f.sharedMesh.vertexCount>0
                &&(f.name=="SectorWater"||f.name=="SectorWater_DamFaceJoin")).Select(f=>Heights(f.sharedMesh,f.transform)).ToArray();
            Need(waterSurfaces.Length>0,"actual saved water meshes absent");
            var concrete=colliders.Single(c=>c.name=="StvorOutletConcrete_"+outlet.gateId);int samples=0;float maxSoil=float.NegativeInfinity,minDepth=float.PositiveInfinity;
            for(int i=1;i<route.Count;i++)
            {
                Vector3 a=route[i-1],b=route[i];Vector2 direction=new Vector2(b.x-a.x,b.z-a.z).normalized,side=new Vector2(-direction.y,direction.x);
                float length=Vector2.Distance(new Vector2(a.x,a.z),new Vector2(b.x,b.z))*16;
                int steps=Mathf.Max(2,Mathf.CeilToInt(length/.5f));
                for(int k=1;k<steps;k++)
                {
                    // Avoid the portal/header and the end sill's exact boundary faces.
                    float t=k/(float)steps;Vector3 mid=Vector3.Lerp(a,b,t);
                    for(float cross=-half+(.5f/16);cross<=half-(.5f/16)+1e-6f;cross+=.5f/16)
                    {
                        Vector3 native=RoaStvorHydraulicInfrastructure.Local(p,new Vector3(mid.x+side.x*cross,mid.y,mid.z+side.y*cross));
                        bool wet=false;float waterHeight=0;foreach(var mesh in waterSurfaces)if(mesh.TryHeight(native.x,native.z,out float level)){if(!wet||level>waterHeight)waterHeight=level;wet=true;}
                        Need(wet,"basin interior has no saved water at "+native);
                        Need(concrete.Raycast(new Ray(new Vector3(native.x,waterHeight-.01f,native.z),Vector3.down),out RaycastHit hit,10f),"basin interior has no underwater concrete at "+native.ToString("R")+" water="+waterHeight.ToString("R")+" collider="+concrete.bounds.ToString("R")+" mesh="+concrete.sharedMesh.name);
                        Need(hit.point.y<waterHeight-.08f,"concrete blocks basin water at "+native);
                        Need(soil.TryHeight(native.x,native.z,out float ground),"basin lost underlying terrain at "+native);
                        float cover=ground-hit.point.y;maxSoil=Mathf.Max(maxSoil,cover);minDepth=Mathf.Min(minDepth,waterHeight-ground);samples++;
                        Need(cover<=.025f,"soil covers new basin concrete at "+native+" cover="+cover);
                        Need(ground<waterHeight-.08f,"dry soil blocks new basin water at "+native);
                    }
                }
            }
            Need(samples>100,"insufficient full-width basin sample coverage");
            return new JObject{["present"]=true,["samples"]=samples,["savedWaterAndConcreteRaycasts"]=true,["maximumSoilOverConcrete"]=maxSoil,["minimumWaterDepthOverSoil"]=minDepth};
        }

        static List<Face> Faces(IEnumerable<MeshCollider> colliders)
        {
            var result=new List<Face>();foreach(var c in colliders)
            {var vertices=Native(c.sharedMesh).Select(c.transform.TransformPoint).ToArray();var ids=c.sharedMesh.triangles;for(int i=0;i<ids.Length;i+=3){var a=vertices[ids[i]];var b=vertices[ids[i+1]];var z=vertices[ids[i+2]];var box=new Bounds(a,Vector3.zero);box.Encapsulate(b);box.Encapsulate(z);result.Add(new Face{a=a,b=b,c=z,name=c.name,bounds=box});}}
            return result;
        }
        static bool InsideXZ(Face f,Vector3 p)
        {
            if(p.x<f.bounds.min.x||p.x>f.bounds.max.x||p.z<f.bounds.min.z||p.z>f.bounds.max.z)return false;
            double den=((double)f.b.z-f.c.z)*(f.a.x-f.c.x)+((double)f.c.x-f.b.x)*(f.a.z-f.c.z);if(Math.Abs(den)<1e-8)return false;
            double u=(((double)f.b.z-f.c.z)*(p.x-f.c.x)+((double)f.c.x-f.b.x)*(p.z-f.c.z))/den;
            double v=(((double)f.c.z-f.a.z)*(p.x-f.c.x)+((double)f.a.x-f.c.x)*(p.z-f.c.z))/den;
            return u>=0&&v>=0&&u+v<=1;
        }
        static float PointTriangle(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
        {
            Vector3 ab=b-a,ac=c-a,ap=p-a;float d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);if(d1<=0&&d2<=0)return ap.magnitude;
            Vector3 bp=p-b;float d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);if(d3>=0&&d4<=d3)return bp.magnitude;
            float vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return Vector3.Distance(p,a+ab*(d1/(d1-d3)));
            Vector3 cp=p-c;float d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);if(d6>=0&&d5<=d6)return cp.magnitude;
            float vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return Vector3.Distance(p,a+ac*(d2/(d2-d6)));
            float va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return Vector3.Distance(p,b+(c-b)*((d4-d3)/((d4-d3)+(d5-d6))));
            Vector3 n=Vector3.Cross(ab,ac);return n.sqrMagnitude<1e-14f?Mathf.Min(ap.magnitude,bp.magnitude,cp.magnitude):Mathf.Abs(Vector3.Dot(ap,n.normalized));
        }
        static float SegmentTriangle(Vector3 a,Vector3 b,Face f)
        {
            Vector3 ab=b-a,e1=f.b-f.a,e2=f.c-f.a,h=Vector3.Cross(ab,e2);float det=Vector3.Dot(e1,h);
            if(Mathf.Abs(det)>1e-8f){float inv=1/det;Vector3 s=a-f.a;float u=inv*Vector3.Dot(s,h);Vector3 q=Vector3.Cross(s,e1);float v=inv*Vector3.Dot(ab,q),t=inv*Vector3.Dot(e2,q);if(u>=0&&v>=0&&u+v<=1&&t>=0&&t<=1)return 0;}
            return Mathf.Min(PointTriangle(a,f.a,f.b,f.c),PointTriangle(b,f.a,f.b,f.c),Segments(a,b,f.a,f.b),Segments(a,b,f.b,f.c),Segments(a,b,f.c,f.a));
        }
        static float Segments(Vector3 p1,Vector3 q1,Vector3 p2,Vector3 q2)
        {
            Vector3 d1=q1-p1,d2=q2-p2,r=p1-p2;float a=Vector3.Dot(d1,d1),e=Vector3.Dot(d2,d2),f=Vector3.Dot(d2,r),s,t;
            if(a<=1e-10f&&e<=1e-10f)return r.magnitude;
            if(a<=1e-10f){s=0;t=Mathf.Clamp01(f/e);}else{float c=Vector3.Dot(d1,r);if(e<=1e-10f){t=0;s=Mathf.Clamp01(-c/a);}else{float b=Vector3.Dot(d1,d2),den=a*e-b*b;s=den!=0?Mathf.Clamp01((b*f-c*e)/den):0;t=(b*s+f)/e;if(t<0){t=0;s=Mathf.Clamp01(-c/a);}else if(t>1){t=1;s=Mathf.Clamp01((b-c)/a);}}}
            return Vector3.Distance(p1+d1*s,p2+d2*t);
        }
    }
}
#endif
