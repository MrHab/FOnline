#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    /// <summary>Stvor civil engineering in metres. No imported mesh is resized.</summary>
    public static class RoaStvorInfrastructureGeometry
    {
        public sealed class Materials { public Material concrete, darkConcrete, metal, lightMetal, amber, sign, glass; public Font font; }
        public static RoaStvorConformingPavement SavedGround;
        public static void Wall(GameObject root,JObject spec,Func<float,float,float> height,Materials m,Action<Object> save)
        {
            if(spec["nativeModules"] is JArray nativeModules && nativeModules.Count>0)
            {
                RoaStvorQuarantineWalls.BuildWall(root,spec,m,save);
                return;
            }
            var b=new Builder(root,save);float thickness=spec.Value<float>("thickness");
            foreach(JObject span in spec["spans"])
            {
                Vector3 a=P(span["from"]),c=P(span["to"]);float length=Vector3.Distance(a,c);var direction=(c-a).normalized;var normal=new Vector3(-direction.z,0,direction.x);
                int columns=Mathf.Max(1,Mathf.CeilToInt(length/2.4f));float w=length/columns;
                for(int col=0;col<columns;col++)
                {
                    float start=col*w;Vector3 center=a+direction*(start+w/2);float low=float.PositiveInfinity,high=float.NegativeInfinity;
                    foreach(float along in new[]{-.5f,0,.5f})foreach(float side in new[]{-.5f,.5f}){Vector3 q=center+direction*w*along+normal*thickness*side;float h=height(q.x,q.z);low=Mathf.Min(low,h);high=Mathf.Max(high,h);}
                    // Each short footing follows the saved slope. Course tops step
                    // at construction joints instead of hovering above a long grade.
                    float seat=Mathf.Ceil((high+.04f)/.15f)*.15f;
                    b.WorldBox("Stepped footing",new Vector3(center.x,(low-.23f+seat)/2,center.z),new Vector3(Mathf.Max(.04f,w-.02f),seat-low+.23f,thickness+.17f),direction,m.darkConcrete,true,.025f);
                    for(int course=0;course<4;course++)
                    {
                        float x=0;bool half=course%2!=0;
                        while(x<w-.02f)
                        {
                            float block=Mathf.Min(half&&x<.01f?.6f:1.2f,w-x);Vector3 q=a+direction*(start+x+block/2);
                            b.WorldBox("Bonded concrete block",new Vector3(q.x,seat+course*.6f+.3f,q.z),new Vector3(block-.025f,.574f,thickness),direction,m.concrete,false,.025f);
                            // Recessed lifting sockets read at player distance,
                            // while the bevels and joints define the distant wall.
                            if(block>.8f&&course%2==1)foreach(float face in new[]{-1f,1f})
                            {Vector3 socket=q+normal*face*(thickness/2+.002f);b.WorldBox("Cast lifting socket",new Vector3(socket.x,seat+course*.6f+.4f,socket.z),new Vector3(.12f,.035f,.008f),direction,m.darkConcrete,false,0);}
                            x+=block;
                        }
                    }
                    b.WorldBox("Weathered coping",new Vector3(center.x,seat+2.47f,center.z),new Vector3(w+.025f,.14f,thickness+.13f),direction,m.concrete,false,.025f);
                    b.WorldCollider("Wall body",new Vector3(center.x,seat+1.2f,center.z),new Vector3(w,2.4f,thickness),direction);
                }
            }
            b.Flush();
        }
        public static void Footing(GameObject root,float halfX,float halfZ,Func<float,float,float> height,Materials m,Action<Object> save)
        {
            var b=new Builder(root,save);float top=root.transform.position.y;
            for(int ix=0;ix<2;ix++)for(int iz=0;iz<2;iz++)
            {float x=root.transform.position.x+(ix==0?-.5f:.5f)*halfX,z=root.transform.position.z+(iz==0?-.5f:.5f)*halfZ;float low=height(x,z)-.2f;
                if(low<top)b.WorldBox("Individual footing",new Vector3(x,(top+low)/2,z),new Vector3(halfX+.03f,top-low,halfZ+.03f),Vector3.right,m.darkConcrete,true,.035f);}
            b.Flush();
        }
        public static void Checkpoint(GameObject root,JObject spec,Func<float,float,float> height,Materials m,Action<Object> save)
        {
            Cabin(root,spec,m,save,false);var b=new Builder(root,save);float d=spec.Value<float>("depth");
            Vector3 Point(float x,float z,float t){var p=root.transform.TransformPoint(new Vector3(x,0,z));p.y=Mathf.Lerp(root.transform.position.y+.09f,height(p.x,p.z)+.035f,t);return p;}
            for(int i=0;i<8;i++){float ta=i/8f,tb=(i+1)/8f,za=d/2+.02f+ta*2.4f,zb=d/2+.02f+tb*2.4f;b.WorldQuad(Point(-.55f,za,ta),Point(-.55f,zb,tb),Point(.55f,zb,tb),Point(.55f,za,ta),m.concrete);}
            foreach(var floor in b.Flush())floor.AddComponent<RoaAuthoredWalkFloor>();
        }
        public static void Powerhouse(GameObject root,JObject spec,Materials m,Action<Object> save)
        { Cabin(root,spec,m,save,true); }
        static void Cabin(GameObject root,JObject spec,Materials m,Action<Object> save,bool power)
        {
            var b=new Builder(root,save);float w=spec.Value<float>("width"),d=spec.Value<float>("depth"),h=spec.Value<float>("height");
            var floor=b.Box("Service floor",new Vector3(0,.03f,0),new Vector3(w,.12f,d),m.concrete,false,.025f);floor.AddComponent<RoaAuthoredWalkFloor>();
            b.Box("Rear masonry",new Vector3(0,h/2,-d/2),new Vector3(w,h,.18f),m.concrete,true,.025f);
            foreach(float side in new[]{-1f,1f})
            {
                b.Box("Window sill masonry",new Vector3(side*w/2,.6f,0),new Vector3(.18f,1.2f,d),m.concrete,true,.025f);
                b.Box("Window header masonry",new Vector3(side*w/2,h-.25f,0),new Vector3(.18f,.5f,d),m.concrete,true,.025f);
                foreach(float z in new[]{-d/2+.22f,d/2-.22f})b.Box("Window pier",new Vector3(side*w/2,(h+1.2f)/2,z),new Vector3(.18f,h-1.2f,.44f),m.concrete,true,.025f);
                GlazedSideWindow(root,b,side,w,d,h,m);
            }
            foreach(float side in new[]{-1f,1f})b.Box("Door jamb",new Vector3(side*(w/4+.25f),h/2,d/2),new Vector3(w/2-.5f,h,.2f),m.concrete,true,.025f);
            b.Box("Door lintel",new Vector3(0,h-.25f,d/2),new Vector3(1,.5f,.2f),m.concrete,true,.025f);
            // The side post has a real open doorway. It does not add a locked
            // interaction or a trigger across the public road.
            float doorBottom=.07f,doorTop=h-.47f;
            foreach(float side in new[]{-1f,1f})b.Box("Blue door frame",new Vector3(side*.53f,(doorBottom+doorTop)/2,d/2+.04f),new Vector3(.07f,doorTop-doorBottom,.15f),m.metal,false,.005f);
            b.Box("Blue door frame",new Vector3(0,doorTop-.035f,d/2+.04f),new Vector3(1.13f,.07f,.15f),m.metal,false,.005f);
            b.Box("Service roof",new Vector3(0,h+.08f,0),new Vector3(w+.46f,.16f,d+.46f),m.metal,false,.035f);
            b.Box("Rain gutter",new Vector3(0,h+.025f,d/2+.26f),new Vector3(w+.5f,.12f,.1f),m.lightMetal,false,.01f);
            b.Box("Downpipe",new Vector3(-w/2-.18f,h/2,-d/2-.12f),new Vector3(.09f,h,.09f),m.lightMetal,false,.01f);
            b.Box("Sign fascia",new Vector3(0,h-.29f,d/2+.12f),new Vector3(w-.15f,.4f,.07f),m.metal,false,.01f);
            Sign(root,new Vector3(0,h-.29f,d/2+.165f),spec.Value<string>("label"),m,Mathf.Min(.04f,(w-.25f)/Mathf.Max(1,spec.Value<string>("label").Length)*.26f),180,w-.25f,save);
            if(!power)b.Box("Interior duty desk",new Vector3(0,.74f,-d/2+.55f),new Vector3(w-.55f,.1f,.65f),m.lightMetal,false,.02f);
            if(power)
            {
                for(int i=0;i<7;i++)b.Box("Ventilation grille",new Vector3(w/2+.11f,.35f+i*.12f,-.1f),new Vector3(.04f,.045f,.9f),m.metal,false,0);
                b.Box("Weatherhead riser",new Vector3(-w/2+.25f,h+.65f,-d/2+.25f),new Vector3(.09f,1.15f,.09f),m.metal,false,.01f);
                b.Box("Weatherhead sealed roof flange",new Vector3(-w/2+.25f,h+.18f,-d/2+.25f),new Vector3(.34f,.05f,.34f),m.lightMetal,false,.008f);
                foreach(float x in new[]{-.115f,.115f})foreach(float z in new[]{-.115f,.115f})b.Box("Weatherhead flange anchor",new Vector3(-w/2+.25f+x,h+.215f,-d/2+.25f+z),new Vector3(.035f,.025f,.035f),m.metal,false,.003f);
            }
            b.Flush();
        }
        static void GlazedSideWindow(GameObject root,Builder b,float side,float w,float d,float h,Materials m)
        {
            if(m.glass==null)throw new InvalidOperationException("Cabin windows require the saved opaque URP glass material");
            // Masonry opening: Y [1.2,h-.5], Z [-d/2+.44,d/2-.44].
            // The complete frame overlaps each masonry reveal by .02 m.
            float bottom=1.18f,top=h-.48f,half=d/2-.42f,profile=.075f;
            if(top-bottom<=profile*2||half*2<=profile*3)throw new InvalidOperationException("Cabin window is too small for its full frame");
            float x=side*(w/2+.015f),mid=(bottom+top)/2;
            foreach(float y in new[]{bottom+profile/2,top-profile/2})b.Box("Closed window horizontal frame",new Vector3(x,y,0),new Vector3(.16f,profile,half*2),m.metal,false,.006f);
            foreach(float z in new[]{-half+profile/2,half-profile/2})b.Box("Closed window vertical frame",new Vector3(x,mid,z),new Vector3(.16f,top-bottom-profile*2,profile),m.metal,false,.006f);
            b.Box("Window centre mullion",new Vector3(x,mid,0),new Vector3(.16f,top-bottom-profile*2,.065f),m.metal,false,.005f);
            float paneHeight=top-bottom-profile*2,paneWidth=half-profile-.0325f;
            foreach(float paneSide in new[]{-1f,1f})
            {
                float z=paneSide*(.0325f+paneWidth/2);
                // Opaque glazing keeps the same cheap depth-writing URP path
                // as the building. It is a separate real panel, not a grille.
                b.Box("Tinted sealed window pane",new Vector3(x,mid,z),new Vector3(.014f,paneHeight+.006f,paneWidth+.006f),m.glass,false,.001f);
                float face=x+side*.009f;
                var a=root.transform.TransformPoint(new Vector3(face,mid-paneHeight*.28f,z-paneWidth*.24f));
                var c=root.transform.TransformPoint(new Vector3(face,mid+paneHeight*.28f,z+paneWidth*.12f));
                b.WorldBeam(a,c,.008f,m.lightMetal);
            }
            b.Box("Projecting drained window sill",new Vector3(side*(w/2+.055f),bottom-.025f,0),new Vector3(.29f,.055f,half*2+.06f),m.metal,false,.008f);
        }
        public static void MountElectricalCabinet(GameObject cabinet,Transform powerhouse,JObject houseSpec,Materials m,Action<Object> save)
        {
            var previousMount=cabinet.transform.Find("StvorCabinetMount");if(previousMount!=null)UnityEngine.Object.DestroyImmediate(previousMount.gameObject);
            var previousGland=powerhouse.Find("Mounted cabinet service gland");if(previousGland!=null)UnityEngine.Object.DestroyImmediate(previousGland.gameObject);
            float w=houseSpec.Value<float>("width"),d=houseSpec.Value<float>("depth"),h=houseSpec.Value<float>("height");
            cabinet.transform.rotation=powerhouse.rotation;
            Bounds source=MeshBoundsIn(cabinet,powerhouse);
            // Prefab roots can already contain an authored quarter turn. Pick
            // the pose from actual transformed native bounds, not its name or
            // a world AABB: thin axis must face the wall normal (house +Z).
            if(source.size.z>source.size.x)
            {
                cabinet.transform.rotation=powerhouse.rotation*Quaternion.Euler(0,90,0);
                source=MeshBoundsIn(cabinet,powerhouse);
            }
            if(source.size.z>=source.size.x*.5f)throw new InvalidOperationException("Electrical cabinet is not oriented with its thin axis normal to the wall");
            float boardWidth=source.size.x+.12f,boardHeight=source.size.y+.12f;
            // Front jamb, NOT the .44 m-wide side-window pier. Its entire
            // rectangle is solid masonry from X=.5 to X=w/2, Y=0 to Y=h.
            float centerX=(w/2+.5f)/2,centerY=h/2,wallFace=d/2+.1f;
            if(boardWidth>w/2-.5f-.15f||boardHeight>h-.15f)
                throw new InvalidOperationException("Full native electrical cabinet/backplate does not fit the solid front jamb");
            bool supported=false;
            foreach(var masonry in powerhouse.GetComponentsInChildren<BoxCollider>(true))
            {
                if(masonry.name!="Door jamb")continue;bool contains=true;
                foreach(float sx in new[]{-.5f,.5f})foreach(float sy in new[]{-.5f,.5f})
                {
                    Vector3 corner=masonry.transform.InverseTransformPoint(powerhouse.TransformPoint(new Vector3(centerX+sx*boardWidth,centerY+sy*boardHeight,d/2)))-masonry.center;
                    Vector3 half=masonry.size/2;
                    contains&=Mathf.Abs(corner.x)<=half.x+.001f&&Mathf.Abs(corner.y)<=half.y+.001f&&Mathf.Abs(corner.z)<=half.z+.001f;
                }
                if(contains){supported=true;break;}
            }
            if(!supported)throw new InvalidOperationException("No actual solid masonry collider supports all four backplate corners");
            var desired=new Vector3(centerX,centerY,wallFace+.085f+source.size.z/2);
            cabinet.transform.position+=powerhouse.TransformVector(desired-source.center);
            Bounds mounted=MeshBoundsIn(cabinet,powerhouse);
            if(mounted.min.x-.06f<.575f||mounted.max.x+.06f>w/2-.075f||mounted.min.y-.06f<.075f||mounted.max.y+.06f>h-.075f
                ||Mathf.Abs(mounted.min.z-(wallFace+.085f))>.001f)
                throw new InvalidOperationException("Electrical cabinet failed its full-area masonry/mounting clearance");
            var mount=new GameObject("StvorCabinetMount");mount.transform.SetParent(cabinet.transform,false);var b=new Builder(mount,save);
            Vector3 World(float x,float y,float z)=>powerhouse.TransformPoint(new Vector3(x,y,z));
            b.WorldBox("Wall mounted switchgear backplate",World(centerX,centerY,wallFace+.035f),new Vector3(boardWidth,boardHeight,.05f),powerhouse.right,m.metal,false,.01f);
            foreach(float y in new[]{mounted.min.y+.12f,mounted.max.y-.12f})
            {
                b.WorldBox("Switchgear anchored mounting rail",World(centerX,y,wallFace+.0475f),new Vector3(boardWidth,.075f,.095f),powerhouse.right,m.lightMetal,false,.006f);
                foreach(float x in new[]{mounted.min.x+.08f,mounted.max.x-.08f})
                {
                    b.WorldBox("Switchgear masonry anchor",World(x,y,wallFace+.035f),new Vector3(.065f,.065f,.11f),powerhouse.right,m.lightMetal,false,.004f);
                    b.WorldBox("Switchgear anchor bolt head",World(x,y,wallFace+.095f),new Vector3(.028f,.028f,.018f),powerhouse.right,m.metal,false,.003f);
                }
            }
            Vector3 gland=World(centerX,mounted.min.y+.18f,mounted.max.z+.025f);
            b.WorldBox("Mounted cabinet cable gland",gland,new Vector3(.085f,.07f,.075f),powerhouse.right,m.lightMetal,false,.005f);
            var anchor=new GameObject("Mounted cabinet service gland");anchor.transform.SetParent(powerhouse,false);anchor.transform.position=gland;
            b.Flush();
        }
        public static void EquipmentSupport(GameObject equipment,Func<float,float,float> ground,Materials m,Action<Object> save)
        {
            Bounds bounds=MeshBoundsIn(equipment,null);
            float width=bounds.size.x+.16f,depth=bounds.size.z+.16f,high=float.NegativeInfinity;
            for(int x=0;x<=4;x++)for(int z=0;z<=4;z++)high=Mathf.Max(high,ground(bounds.center.x+width*(x/4f-.5f),bounds.center.z+depth*(z/4f-.5f)));
            // Lift the complete authored assembly, including its colliders;
            // never resize a generator or transformer to meet uneven ground.
            float lift=Mathf.Max(0,high+.14f-bounds.min.y);equipment.transform.position+=Vector3.up*lift;
            bounds.center+=Vector3.up*lift;
            float top=bounds.min.y+.015f,padBottom=top-.12f;var b=new Builder(equipment,save);
            b.WorldBox("Equipment continuous plinth",new Vector3(bounds.center.x,top-.06f,bounds.center.z),new Vector3(width,.12f,depth),Vector3.right,m.darkConcrete,false,.015f);
            foreach(float sx in new[]{-.25f,.25f})foreach(float sz in new[]{-.25f,.25f})
            {
                float x=bounds.center.x+width*sx,z=bounds.center.z+depth*sz,footWidth=width*.45f,footDepth=depth*.45f,low=float.PositiveInfinity;
                foreach(float dx in new[]{-.5f,0,.5f})foreach(float dz in new[]{-.5f,0,.5f})low=Mathf.Min(low,ground(x+dx*footWidth,z+dz*footDepth)-.12f);
                b.WorldBox("Ground seated equipment footing",new Vector3(x,(low+padBottom+.015f)/2,z),new Vector3(footWidth,padBottom+.015f-low,footDepth),Vector3.right,m.concrete,false,.012f);
            }
            b.Flush();
        }
        static Bounds MeshBoundsIn(GameObject root,Transform space)
        {
            Bounds result=default;bool found=false;
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if(filter.sharedMesh==null||filter.GetComponent<Renderer>()==null)continue;
                var bounds=filter.sharedMesh.bounds;
                for(int i=0;i<8;i++)
                {
                    var p=bounds.center+Vector3.Scale(bounds.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));
                    p=filter.transform.TransformPoint(p);if(space!=null)p=space.InverseTransformPoint(p);
                    if(!found){result=new Bounds(p,Vector3.zero);found=true;}else result.Encapsulate(p);
                }
            }
            if(!found)throw new InvalidOperationException("Equipment requires measured native renderer geometry: "+root.name);
            return result;
        }
        public static void Transformer(GameObject root,Materials m,Action<Object> save)
        {
            var b=new Builder(root,save);b.Box("Transformer bund",new Vector3(0,.08f,0),new Vector3(1.8f,.16f,2),m.darkConcrete,true,.03f);
            b.Box("Oil cooled transformer tank",new Vector3(0,.8f,0),new Vector3(1.15f,1.35f,1.35f),m.lightMetal,true,.07f);
            for(int i=0;i<8;i++)foreach(float side in new[]{-1f,1f})b.Box("Cooling fin",new Vector3(side*.7f,.78f,-.58f+i*.165f),new Vector3(.25f,1.1f,.045f),m.metal,false,.01f);
            foreach(float x in new[]{-.38f,0,.38f})
            {b.Box("Bushing stem",new Vector3(x,1.67f,0),new Vector3(.065f,.45f,.065f),m.metal,false,.005f);for(int i=0;i<4;i++)b.Box("Ceramic insulator",new Vector3(x,1.5f+i*.09f,0),new Vector3(.16f,.05f,.16f),m.concrete,false,.015f);}
            b.Box("High voltage warning",new Vector3(0,.9f,.68f),new Vector3(.3f,.34f,.025f),m.amber,false,.01f);b.Flush();
        }
        public static void Path(GameObject root,IReadOnlyList<Vector3> points,float width,Func<float,float,float> height,Materials m,Action<Object> save,bool curb=true)
        {
            if(SavedGround==null)throw new InvalidOperationException("Pavement requires the actual saved triangle clipper");
            var b=new Builder(root,save);var center=RoaStvorConformingPavement.Clean(points);if(center.Count<2)return;
            void Strip(float left,float right,float lift,Material material)
            {
                var outer=RoaStvorConformingPavement.Offset(center,left);var inner=RoaStvorConformingPavement.Offset(center,right);
                for(int i=1;i<center.Count;i++)SavedGround.Clip(new[]{outer[i-1],outer[i],inner[i],inner[i-1]},lift,(a,c,d)=>b.WorldTriangle(a,c,d,material));
            }
            Strip(width/2,-width/2,.035f,m.concrete);
            if(curb){Strip(width/2-.005f,width/2-.095f,.075f,m.darkConcrete);Strip(-width/2+.095f,-width/2+.005f,.075f,m.darkConcrete);}
            // One distance counter spans the entire polyline. Short curve
            // segments no longer each restart a full transverse seam.
            float distance=0,nextJoint=3.2f;
            for(int i=1;i<center.Count;i++)
            {
                Vector2 a=center[i-1],c=center[i];float length=Vector2.Distance(a,c);Vector2 direction=(c-a)/length,normal=new Vector2(-direction.y,direction.x);
                while(nextJoint<distance+length)
                {
                    Vector2 q=Vector2.Lerp(a,c,(nextJoint-distance)/length),side=normal*(width/2-.1f),along=direction*.008f;
                    SavedGround.Clip(new[]{q+side-along,q+side+along,q-side+along,q-side-along},.038f,(u,v,w)=>b.WorldTriangle(u,v,w,m.darkConcrete));nextJoint+=3.2f;
                }
                distance+=length;
            }
            foreach(var go in b.Flush())if(go.GetComponent<MeshFilter>()?.sharedMesh!=null&&go.GetComponent<Renderer>().sharedMaterial==m.concrete)go.AddComponent<RoaAuthoredWalkFloor>();
        }
        public static void Cable(GameObject root,Vector3 from,Vector3 to,Material metal,Action<Object> save)
        {
            var b=new Builder(root,save);Vector3 previous=from;for(int i=1;i<=16;i++){float t=i/16f;Vector3 current=Vector3.Lerp(from,to,t);current.y-=Mathf.Sin(t*Mathf.PI)*Mathf.Min(.65f,Vector3.Distance(from,to)*.015f);b.WorldBeam(previous,current,.025f,metal);previous=current;}b.Flush();
        }
        public static void PoleHardware(GameObject root,Materials m,Action<Object> save)
        {
            var b=new Builder(root,save);b.Box("Cable terminal crossarm",new Vector3(0,6.015f,0),new Vector3(1.6f,.09f,.13f),m.metal,false,.01f);
            foreach(float x in new[]{-.65f,0,.65f})
            {b.Box("Cable terminal stem",new Vector3(x,6.15f,0),new Vector3(.04f,.26f,.04f),m.metal,false,.005f);for(int i=0;i<3;i++)b.Box("Cable terminal insulator",new Vector3(x,6.09f+i*.06f,0),new Vector3(.14f,.035f,.14f),m.concrete,false,.01f);b.Box("Cable terminal cap",new Vector3(x,6.275f,0),new Vector3(.065f,.025f,.065f),m.lightMetal,false,.005f);}
            b.Flush();
        }
        public static void LampConnection(GameObject root,Materials m,Action<Object> save)
        {
            var b=new Builder(root,save);b.Box("Lamp cable termination box",new Vector3(.18f,.32f,0),new Vector3(.16f,.27f,.11f),m.metal,false,.015f);b.Box("Lamp cable riser",new Vector3(.18f,.115f,0),new Vector3(.035f,.23f,.035f),m.lightMetal,false,.005f);b.Flush();
        }
        public static void ElectricalService(GameObject root,Vector3 pole,Vector3 weatherhead,Vector3 cabinet,Vector3 generator,Vector3 transformer,Func<float,float,float> ground,Materials m,Action<Object> save,Transform powerhouse)
        {
            var b=new Builder(root,save);b.WorldBox("Service weatherhead crossarm",weatherhead+Vector3.down*.24f,new Vector3(1,.09f,.13f),Vector3.right,m.metal,false,.01f);
            for(int line=0;line<3;line++)
            {
                Vector3 end=weatherhead+Vector3.right*((line-1)*.3f);Cable(root,pole+Vector3.right*((line-1)*.65f),end,m.metal,save);
                b.WorldBox("Service weatherhead stem",end+Vector3.down*.11f,new Vector3(.04f,.22f,.04f),Vector3.right,m.metal,false,.005f);
                for(int ring=0;ring<3;ring++)b.WorldBox("Service weatherhead porcelain",end+Vector3.down*(.06f+ring*.06f),new Vector3(.13f,.03f,.13f),Vector3.right,m.concrete,false,.01f);
            }
            var rear=powerhouse.Find("Rear masonry");var wall=rear==null?null:rear.GetComponent<BoxCollider>();
            var gland=powerhouse.Find("Mounted cabinet service gland");
            if(wall==null||gland==null)throw new InvalidOperationException("Electrical service requires the actual rear wall and mounted cabinet gland");
            Vector3 localHead=powerhouse.InverseTransformPoint(weatherhead);float rearFace=rear.localPosition.z-wall.size.z/2;
            if(Mathf.Abs(localHead.x)>wall.size.x/2-.12f)throw new InvalidOperationException("Service riser falls outside its masonry support");
            Vector3 bend=powerhouse.TransformPoint(new Vector3(localHead.x,localHead.y-.35f,rearFace-.065f));
            Vector3 heel=bend;heel.y=ground(heel.x,heel.z)-.18f;
            b.WorldBeam(weatherhead,bend,.035f,m.lightMetal);b.WorldBeam(bend,heel,.035f,m.lightMetal);
            for(float y=.45f;y<wall.size.y-.05f;y+=.9f)
            {
                var plate=powerhouse.TransformPoint(new Vector3(localHead.x,y,rearFace-.025f));
                b.WorldBox("Service riser wall clamp",plate,new Vector3(.15f,.055f,.10f),powerhouse.right,m.metal,false,.005f);
                foreach(float side in new[]{-1f,1f})b.WorldBox("Service clamp masonry screw",powerhouse.TransformPoint(new Vector3(localHead.x+side*.055f,y,rearFace-.08f)),new Vector3(.02f,.02f,.025f),powerhouse.right,m.lightMetal,false,.002f);
            }
            Vector3 Grounded(Vector3 p){p.y=ground(p.x,p.z)-.18f;return p;}
            void BuriedConduit(Vector3 a,Vector3 c)
            {
                int steps=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(new Vector2(a.x,a.z),new Vector2(c.x,c.z))/.35f));
                Vector3 buriedPrevious=Grounded(a);for(int i=1;i<=steps;i++){Vector3 q=Grounded(Vector3.Lerp(a,c,i/(float)steps));b.WorldBeam(buriedPrevious,q,.04f,m.lightMetal);buriedPrevious=q;}
            }
            // The service drops into a buried distribution trench. Exposed
            // protected conduits make the source/device relationship explicit.
            if(Vector3.Distance(gland.position,cabinet)>4)throw new InvalidOperationException("Mounted cabinet gland does not belong to the actual switchgear position");
            var devices=new[]{gland.position,generator+Vector3.up*.25f,transformer+Vector3.up*.45f};Vector3 previous=heel;
            foreach(var device in devices)
            {Vector3 q=Grounded(device);BuriedConduit(previous,q);b.WorldBeam(q,device,.04f,m.lightMetal);previous=q;}
            foreach(var p in new[]{new Vector3(-11,0,40),new Vector3(-11,0,28.75f),new Vector3(23,0,45),new Vector3(-35,0,9),new Vector3(-12,0,-32),new Vector3(-37,0,-51),new Vector3(-60.35f,0,26)})
            {
                var q=p;q.y=ground(q.x,q.z)+.043f;b.WorldBox("Flush cable chamber cover",q,new Vector3(.55f,.025f,.55f),Vector3.right,m.lightMetal,false,.015f);
                foreach(float x in new[]{-.13f,.13f})b.WorldBox("Cable cover lifting recess",q+new Vector3(x,.016f,0),new Vector3(.11f,.006f,.025f),Vector3.right,m.metal,false,.002f);
            }
            b.Flush();
        }
        public static GameObject Bulb(GameObject root,Vector3 local,Material material,Action<Object> save)
        {var b=new Builder(root,save);var bulb=b.Box("Bulb",local,new Vector3(.2f,.11f,.16f),material,false,.02f);b.Flush();return bulb;}
        public static void Sign(GameObject root,Vector3 local,string text,Materials m,float size,float yaw,float width=2.5f,Action<Object> save=null)
        {
            RoaMountedSign.Create(root.transform,text,local,yaw,width,.32f,save);
        }
        static Vector3 P(JToken p)=>new Vector3(p.Value<float>("x"),0,p.Value<float>("z"));
        static Vector3 Lift(Vector3 p,Func<float,float,float> height,float offset){p.y=height(p.x,p.z)+offset;return p;}
        public sealed class Builder
        {
            readonly GameObject root;readonly Action<Object> save;readonly Dictionary<Material,MeshData> merged=new Dictionary<Material,MeshData>();
            sealed class MeshData{public readonly List<Vector3> v=new List<Vector3>();public readonly List<Vector2> uv=new List<Vector2>();public readonly List<int> t=new List<int>();}
            public Builder(GameObject root,Action<Object> save){this.root=root;this.save=save;}
            public GameObject Box(string name,Vector3 center,Vector3 size,Material material,bool collision,float bevel)
            {
                var go=new GameObject(name);go.transform.SetParent(root.transform,false);go.transform.localPosition=center;
                var data=new MeshData();Bevel(data,center,size,bevel);if(name!="Service floor"&&name!="Bulb")Accumulate(material,data);
                if(collision){var box=go.AddComponent<BoxCollider>();box.size=size;}
                // Return a dedicated persisted floor/bulb renderer where needed.
                if(name=="Service floor"||name=="Bulb")
                {
                    var own=new MeshData();Bevel(own,Vector3.zero,size,bevel);var mesh=MeshOf(own,name);go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
                }
                return go;
            }
            public void WorldBox(string name,Vector3 center,Vector3 size,Vector3 direction,Material material,bool collision,float bevel)
            {
                var data=new MeshData();Bevel(data,Vector3.zero,size,bevel);Quaternion rotation=Quaternion.LookRotation(Vector3.Cross(direction,Vector3.up),Vector3.up);
                // local +X follows the wall; the normal is local +Z.
                rotation=Quaternion.Euler(0,-Mathf.Atan2(direction.z,direction.x)*Mathf.Rad2Deg,0);
                for(int i=0;i<data.v.Count;i++)data.v[i]=root.transform.InverseTransformPoint(center+rotation*data.v[i]);Accumulate(material,data);
                if(collision)WorldCollider(name,center,size,direction);
            }
            public void WorldCollider(string name,Vector3 center,Vector3 size,Vector3 direction)
            {var go=new GameObject(name);go.transform.SetParent(root.transform,false);go.transform.position=center;go.transform.rotation=Quaternion.Euler(0,-Mathf.Atan2(direction.z,direction.x)*Mathf.Rad2Deg,0);go.AddComponent<BoxCollider>().size=size;}
            public void WorldQuad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Material material)
            {var data=new MeshData();Quad(data,root.transform.InverseTransformPoint(a),root.transform.InverseTransformPoint(b),root.transform.InverseTransformPoint(c),root.transform.InverseTransformPoint(d),Vector3.up);Accumulate(material,data);}
            public void WorldTriangle(Vector3 a,Vector3 b,Vector3 c,Material material)
            {var data=new MeshData();Triangle(data,root.transform.InverseTransformPoint(a),root.transform.InverseTransformPoint(b),root.transform.InverseTransformPoint(c),Vector3.up);Accumulate(material,data);}
            public void WorldBeam(Vector3 a,Vector3 b,float radius,Material material)
            {Vector3 d=(b-a).normalized,n=Vector3.Cross(d,Vector3.up);if(n.sqrMagnitude<.01f)n=Vector3.right;n.Normalize();Vector3 q=Vector3.Cross(d,n).normalized;for(int side=0;side<4;side++){float x=side*Mathf.PI/2,y=(side+1)*Mathf.PI/2;Vector3 u=(n*Mathf.Cos(x)+q*Mathf.Sin(x))*radius,v=(n*Mathf.Cos(y)+q*Mathf.Sin(y))*radius;var data=new MeshData();Quad(data,root.transform.InverseTransformPoint(a+u),root.transform.InverseTransformPoint(b+u),root.transform.InverseTransformPoint(b+v),root.transform.InverseTransformPoint(a+v),(u+v).normalized);Accumulate(material,data);}}
            void Accumulate(Material material,MeshData source){if(!merged.TryGetValue(material,out var target))merged[material]=target=new MeshData();int offset=target.v.Count;target.v.AddRange(source.v);target.uv.AddRange(source.uv);foreach(int index in source.t)target.t.Add(index+offset);}
            public List<GameObject> Flush(){var output=new List<GameObject>();foreach(var pair in merged){if(pair.Value.v.Count==0)continue;var go=new GameObject("Infrastructure "+pair.Key.name);go.transform.SetParent(root.transform,false);go.AddComponent<MeshFilter>().sharedMesh=MeshOf(pair.Value,go.name);go.AddComponent<MeshRenderer>().sharedMaterial=pair.Key;output.Add(go);}merged.Clear();return output;}
            Mesh MeshOf(MeshData data,string name){var mesh=new Mesh{name=name,indexFormat=data.v.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};mesh.SetVertices(data.v);mesh.SetUVs(0,data.uv);mesh.SetTriangles(data.t,0);mesh.RecalculateNormals();mesh.RecalculateBounds();save(mesh);return mesh;}
            static void Bevel(MeshData data,Vector3 center,Vector3 size,float bevel)
            {
                Vector3 h=size*.5f;float k=Mathf.Min(bevel,Mathf.Min(h.x,h.y,h.z)*.45f);if(k<.0001f)k=0;
                for(int axis=0;axis<3;axis++)foreach(float sign in new[]{-1f,1f})
                {int a=(axis+1)%3,b=(axis+2)%3;Vector3 normal=Vector3.zero;normal[axis]=sign;var points=new Vector3[4];for(int i=0;i<4;i++){var p=Vector3.zero;p[axis]=h[axis]*sign;p[a]=(i<2?-1:1)*(h[a]-k);p[b]=(i==0||i==3?-1:1)*(h[b]-k);points[i]=p+center;}Quad(data,points[0],points[1],points[2],points[3],normal);}
                if(k==0)return;
                for(int a=0;a<3;a++)for(int b=a+1;b<3;b++)foreach(float sa in new[]{-1f,1f})foreach(float sb in new[]{-1f,1f})
                {int c=3-a-b;var points=new Vector3[4];for(int i=0;i<4;i++){var p=Vector3.zero;bool face=i==0||i==3;p[a]=(h[a]-(face?0:k))*sa;p[b]=(h[b]-(face?k:0))*sb;p[c]=(i<2?-1:1)*(h[c]-k);points[i]=p+center;}Vector3 n=Vector3.zero;n[a]=sa;n[b]=sb;Quad(data,points[0],points[1],points[2],points[3],n.normalized);}
                foreach(float x in new[]{-1f,1f})foreach(float y in new[]{-1f,1f})foreach(float z in new[]{-1f,1f})
                {Vector3 a=center+new Vector3(h.x*x,(h.y-k)*y,(h.z-k)*z),b=center+new Vector3((h.x-k)*x,h.y*y,(h.z-k)*z),c=center+new Vector3((h.x-k)*x,(h.y-k)*y,h.z*z);Triangle(data,a,b,c,new Vector3(x,y,z));}
            }
            static void Quad(MeshData data,Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 normal){Triangle(data,a,b,c,normal);Triangle(data,a,c,d,normal);}
            static void Triangle(MeshData data,Vector3 a,Vector3 b,Vector3 c,Vector3 normal)
            {if(Vector3.Dot(Vector3.Cross(b-a,c-a),normal)<0){var swap=b;b=c;c=swap;}int offset=data.v.Count;data.v.Add(a);data.v.Add(b);data.v.Add(c);foreach(var p in new[]{a,b,c})data.uv.Add(Mathf.Abs(normal.y)>.6f?new Vector2(p.x,p.z):Mathf.Abs(normal.x)>.6f?new Vector2(p.z,p.y):new Vector2(p.x,p.y));data.t.Add(offset);data.t.Add(offset+1);data.t.Add(offset+2);}
        }
    }
}
#endif
