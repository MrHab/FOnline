using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Existing actual dam caps are references. Only the closed bonded ramp is
    // rendered here; no second cap, earth fill, or imported scale is produced.
    public sealed class RoaStvorConcreteTraffic : MonoBehaviour
    {
        public const string Schema="roa.stvorConcreteTrafficSurface.v1";
        [Serializable] public sealed class Data { public string schema,id,damId,sourcePlanSHA256,nativeProducerSHA256,sourceProofSHA256,canonicalFrameJSON,sourceFrameSHA256,canonicalBindingJSON,bindingSHA256,canonicalGeometryJSON,geometrySHA256; }
        [Serializable] public sealed class Vertex { public float x,z,h; public Vector3 Vector=>new Vector3(x,h,z); }
        [Serializable] public sealed class MeshData { public Vertex[] vertices; public int[] indices; }
        [Serializable] public sealed class Geometry { public MeshData caps,ramp; }
        [Serializable] private sealed class Frame { public string zoneId; public float width,depth,mapMinX,mapMinY,mapSpan,gain,datum; }
        [Serializable] private sealed class Binding { public string crossingId,parentGeometrySHA256,roadId,roadGeometrySHA256;public int nativeGeometryRevision; }
        private sealed class Cached { public Data values;public Frame frame;public Binding binding;public Geometry geometry;public TextAsset source; }
        private sealed class RouteHash { public string id,type,style,hash;public float halfWidth;public RoaSectorSurface.Point[] points;public RoaSectorSurface.Point a,b;public float[] xyz; }
        private static readonly ConditionalWeakTable<RoaSectorSurface.Route,RouteHash> RouteHashes=new ConditionalWeakTable<RoaSectorSurface.Route,RouteHash>();
        private static readonly ConditionalWeakTable<Data,Cached> Cache=new ConditionalWeakTable<Data,Cached>();
        private static readonly string[] Keys={"schema","id","damId","sourcePlanSHA256","nativeProducerSHA256","sourceProofSHA256","canonicalFrameJSON","sourceFrameSHA256","canonicalBindingJSON","bindingSHA256","canonicalGeometryJSON","geometrySHA256"};
        [SerializeField] private string _geometrySHA256,_sourceProofSHA256,_zoneId;
        private const string RootName="StvorBondedConcreteTraffic_AUTHORED";
        private static void Need(bool value,string why){if(!value)throw new InvalidOperationException(why);}
        private static bool Identity(Transform t)=>t!=null&&t.localPosition.x==0&&t.localPosition.y==0&&t.localPosition.z==0&&t.localRotation.x==0&&t.localRotation.y==0&&t.localRotation.z==0&&t.localRotation.w==1&&t.localScale.x==1&&t.localScale.y==1&&t.localScale.z==1;
        private static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        private static bool Hex(string s){if(s==null||s.Length!=64)return false;foreach(char c in s)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')))return false;return true;}
        private static string SHA(byte[] b){using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(b)).Replace("-","").ToLowerInvariant();}
        private static string SHA(string s)=>SHA(Encoding.UTF8.GetBytes(s));
        private static JObject Parse(string json){using(var text=new StringReader(json))using(var reader=new Newtonsoft.Json.JsonTextReader(text)){var result=JObject.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});Need(!reader.Read(),"Trailing concrete source JSON");return result;}}
        private static void Exact(JObject value,string[] keys){Need(value!=null&&value.Count==keys.Length,"Unknown concrete source JSON keys");foreach(string key in keys)Need(value.Property(key,StringComparison.Ordinal)!=null,"Missing concrete source JSON key");}
        private static void Text(BinaryWriter w,string s){byte[] b=Encoding.UTF8.GetBytes(s);w.Write(b.Length);w.Write(b);}
        private static string RoadHash(RoaSectorSurface.Route road)
        {
            Need(road!=null&&road.id=="stvor_dam_crest_3","Missing actual crest road");var points=road.points??new[]{road.a,road.b};Need(points.Length>=2,"Malformed crest road polyline");
            using(var stream=new MemoryStream())using(var w=new BinaryWriter(stream)){Text(w,"roa.stvorCapTrafficRoadF32.v1");Text(w,road.id);Text(w,road.type);w.Write(road.halfWidth);w.Write(points.Length);foreach(var p in points){Need(p!=null&&Finite(p.x)&&Finite(p.z)&&Finite(p.h),"Nonfinite crest road");w.Write(p.x);w.Write(p.z);w.Write(p.h);}w.Flush();return SHA(stream.ToArray());}
        }
        private static string LiveHash(RoaSectorSurface.Route route,bool parent)
        {
            Need(route!=null,"Missing concrete source route");var points=route.points;int count=points!=null?points.Length:2;
            Need(count>=2,"Malformed concrete source route");bool same=RouteHashes.TryGetValue(route,out var old)&&old.id==route.id&&old.type==route.type&&old.style==route.style&&old.halfWidth==route.halfWidth&&old.points==points&&old.a==route.a&&old.b==route.b&&old.xyz.Length==count*3;
            for(int i=0;i<count;i++){var at=points!=null?points[i]:i==0?route.a:route.b;Need(at!=null&&Finite(at.x)&&Finite(at.z)&&Finite(at.h),"Malformed concrete route point");if(same&&(old.xyz[3*i]!=at.x||old.xyz[3*i+1]!=at.z||old.xyz[3*i+2]!=at.h))same=false;}
            if(same)return old.hash;var fresh=new RouteHash{id=route.id,type=route.type,style=route.style,halfWidth=route.halfWidth,points=points,a=route.a,b=route.b,xyz=new float[count*3],hash=parent?RoaDryApproachPavement.ParentGeometryHash(route):RoadHash(route)};
            for(int i=0;i<count;i++){var at=points!=null?points[i]:i==0?route.a:route.b;fresh.xyz[3*i]=at.x;fresh.xyz[3*i+1]=at.z;fresh.xyz[3*i+2]=at.h;}RouteHashes.Remove(route);RouteHashes.Add(route,fresh);return fresh.hash;
        }
        private static void Live(RoaSectorSurface.Profile p,Binding binding)
        {
            Need(binding!=null&&binding.crossingId=="shandor_service_bridge"&&binding.roadId=="stvor_dam_crest_3"&&binding.nativeGeometryRevision==RoaStvorHydraulicInfrastructure.GeometryRevision,"Unknown actual cap source contract");RoaSectorSurface.Route bridge=null,road=null;int bridges=0,roads=0;
            foreach(var b in p.bridges)if(b.id==binding.crossingId){bridge=b;bridges++;}foreach(var r in p.roads)if(r.id==binding.roadId){road=r;roads++;}
            Need(bridges==1&&roads==1&&LiveHash(bridge,true)==binding.parentGeometrySHA256&&LiveHash(road,false)==binding.roadGeometrySHA256,"Live bridge/crest source geometry changed");
        }
        private static bool FrameSame(Frame f,RoaSectorSurface.Profile p)=>f!=null&&f.zoneId==p.zoneId&&f.width==p.width&&f.depth==p.depth&&f.mapMinX==p.mapMinX&&f.mapMinY==p.mapMinY&&f.mapSpan==p.mapSpan&&f.gain==p.gain&&f.datum==p.datum;
        private static bool SameData(Data a,Data b)=>a.schema==b.schema&&a.id==b.id&&a.damId==b.damId&&a.sourcePlanSHA256==b.sourcePlanSHA256&&a.nativeProducerSHA256==b.nativeProducerSHA256&&a.sourceProofSHA256==b.sourceProofSHA256&&a.canonicalFrameJSON==b.canonicalFrameJSON&&a.sourceFrameSHA256==b.sourceFrameSHA256&&a.canonicalBindingJSON==b.canonicalBindingJSON&&a.bindingSHA256==b.bindingSHA256&&a.canonicalGeometryJSON==b.canonicalGeometryJSON&&a.geometrySHA256==b.geometrySHA256;
        private static void RawMesh(JObject raw)
        {
            Exact(raw,new[]{"vertices","indices"});Need(raw["vertices"] is JArray&&raw["indices"] is JArray,"Malformed concrete source arrays");
            foreach(var point in (JArray)raw["vertices"]){var v=point as JObject;Exact(v,new[]{"x","z","h"});foreach(string key in new[]{"x","z","h"}){Need(v[key].Type==JTokenType.Integer||v[key].Type==JTokenType.Float,"Non-numeric concrete vertex");double d=(double)v[key];Need(!double.IsNaN(d)&&!double.IsInfinity(d)&&d==(double)(float)d,"Concrete source must store exact finite Float32");}}
            foreach(var index in (JArray)raw["indices"])Need(index.Type==JTokenType.Integer&&(long)index>=0&&(long)index<=int.MaxValue,"Malformed concrete source integer index");
        }
        private static void ValidateMesh(MeshData mesh,bool closed)
        {
            Need(mesh?.vertices!=null&&mesh.indices!=null&&mesh.vertices.Length<=100000&&mesh.indices.Length<=600000&&mesh.indices.Length%3==0&&(mesh.vertices.Length==0)==(mesh.indices.Length==0),"Malformed concrete mesh arrays");foreach(var v in mesh.vertices)Need(v!=null&&Finite(v.x)&&Finite(v.h)&&Finite(v.z),"Nonfinite concrete vertex");var edges=new Dictionary<long,int>();bool upward=false;
            for(int i=0;i<mesh.indices.Length;i+=3){int a=mesh.indices[i],b=mesh.indices[i+1],c=mesh.indices[i+2];Need(a>=0&&b>=0&&c>=0&&a<mesh.vertices.Length&&b<mesh.vertices.Length&&c<mesh.vertices.Length&&a!=b&&b!=c&&a!=c,"Malformed concrete indices");Vector3 A=mesh.vertices[a].Vector,B=mesh.vertices[b].Vector,C=mesh.vertices[c].Vector;double nx=((double)B.y-A.y)*(C.z-A.z)-((double)B.z-A.z)*(C.y-A.y),ny=((double)B.z-A.z)*(C.x-A.x)-((double)B.x-A.x)*(C.z-A.z),nz=((double)B.x-A.x)*(C.y-A.y)-((double)B.y-A.y)*(C.x-A.x);Need(nx*nx+ny*ny+nz*nz>1e-24,"Degenerate concrete solid face");if(ny>1e-12)upward=true;int[] tri={a,b,c};for(int j=0;j<3;j++){int lo=Math.Min(tri[j],tri[(j+1)%3]),hi=Math.Max(tri[j],tri[(j+1)%3]);long key=((long)lo<<32)|(uint)hi;edges[key]=edges.TryGetValue(key,out int n)?n+1:1;}}
            if(mesh.indices.Length>0)Need(upward,"Concrete geometry has no traffic top");if(closed)foreach(int count in edges.Values)Need(count==2,"Ramp is not a closed finite solid");
        }
        private static void SameMesh(MeshData a,MeshData b,string why){Need(a!=null&&b!=null&&a.vertices.Length==b.vertices.Length&&a.indices.Length==b.indices.Length,why);for(int i=0;i<a.vertices.Length;i++)Need(a.vertices[i].x==b.vertices[i].x&&a.vertices[i].z==b.vertices[i].z&&a.vertices[i].h==b.vertices[i].h,why);for(int i=0;i<a.indices.Length;i++)Need(a.indices[i]==b.indices[i],why);}
        private struct XZ { public double x,z; public XZ(double X,double Z){x=X;z=Z;} }
        private static double Cross(XZ a,XZ b,XZ c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
        private static double Area(List<XZ> p){double result=0;for(int i=0;i<p.Count;i++)result+=p[i].x*p[(i+1)%p.Count].z-p[i].z*p[(i+1)%p.Count].x;return Math.Abs(result)*.5;}
        private static List<XZ> Half(List<XZ> p,XZ a,XZ b,bool inside)
        {
            var result=new List<XZ>();for(int i=0;i<p.Count;i++){var u=p[i];var v=p[(i+1)%p.Count];double du=Cross(a,b,u),dv=Cross(a,b,v);bool iu=inside?du>=0:du<=0,iv=inside?dv>=0:dv<=0;if(iu)result.Add(u);if(iu!=iv){double t=du/(du-dv);result.Add(new XZ(u.x+(v.x-u.x)*t,u.z+(v.z-u.z)*t));}}return result;
        }
        private static double Unsupported(List<XZ> polygon,MeshData caps)
        {
            var remain=new List<List<XZ>>{polygon};for(int i=0;i<caps.indices.Length;i+=3){var A=caps.vertices[caps.indices[i]];var B=caps.vertices[caps.indices[i+1]];var C=caps.vertices[caps.indices[i+2]];var tri=new[]{new XZ(A.x,A.z),new XZ(B.x,B.z),new XZ(C.x,C.z)};if(Cross(tri[0],tri[1],tri[2])<0){var t=tri[1];tri[1]=tri[2];tri[2]=t;}var next=new List<List<XZ>>();foreach(var poly in remain){var inner=poly;for(int j=0;j<3&&inner.Count>=3;j++){var outside=Half(inner,tri[j],tri[(j+1)%3],false);if(outside.Count>=3&&Area(outside)>1e-12)next.Add(outside);inner=Half(inner,tri[j],tri[(j+1)%3],true);}}remain=next;}double area=0;foreach(var p in remain)area+=Area(p);return area;
        }
        private static void ValidateRampSupport(Geometry g)
        {
            Need(g.ramp.vertices.Length>0,"Missing constructed cap ramp");double unsupported=0,topArea=0;int bottomSamples=0;
            for(int i=0;i<g.ramp.indices.Length;i+=3){var a=g.ramp.vertices[g.ramp.indices[i]];var b=g.ramp.vertices[g.ramp.indices[i+1]];var c=g.ramp.vertices[g.ramp.indices[i+2]];var poly=new List<XZ>{new XZ(a.x,a.z),new XZ(b.x,b.z),new XZ(c.x,c.z)};double cross=Cross(poly[0],poly[1],poly[2]);if(cross< -1e-12){topArea+=Area(poly);unsupported+=Unsupported(poly,g.caps);}if(cross>1e-12){foreach(var v in new[]{a,b,c}){Need(TryMeshHeight(g.caps,v.x,v.z,out float support)&&Math.Abs((double)v.h-support)<=1e-6,"Concrete wedge underside is not bonded to actual cap");bottomSamples++;}}}
            Need(topArea>0&&bottomSamples>0&&unsupported<=1e-7,"Constructed wedge has an unsupported finite footprint");
        }
        private static Geometry Validate(RoaSectorSurface.Profile p)
        {
            var data=p.stvorConcreteTraffic;if(data==null)return null;Need(data.schema==Schema&&data.id=="shandor_cap_traffic"&&data.damId=="stvor_command_dam"&&p.zoneId=="z_10_13","Unknown concrete traffic source");foreach(string hash in new[]{data.sourcePlanSHA256,data.nativeProducerSHA256,data.sourceProofSHA256,data.sourceFrameSHA256,data.bindingSHA256,data.geometrySHA256})Need(Hex(hash),"Malformed concrete source SHA");
            if(Cache.TryGetValue(data,out var ready)){Need(SameData(ready.values,data)&&FrameSame(ready.frame,p),"Concrete source changed after binding");Live(p,ready.binding);return ready.geometry;}
            Need(SHA(data.canonicalFrameJSON)==data.sourceFrameSHA256&&SHA(data.canonicalBindingJSON)==data.bindingSHA256&&SHA(data.canonicalGeometryJSON)==data.geometrySHA256,"Concrete canonical bytes changed");Exact(Parse(data.canonicalFrameJSON),new[]{"zoneId","width","depth","mapMinX","mapMinY","mapSpan","gain","datum"});var frame=JsonUtility.FromJson<Frame>(data.canonicalFrameJSON);Need(FrameSame(frame,p),"Concrete source frame changed");Exact(Parse(data.canonicalBindingJSON),new[]{"crossingId","parentGeometrySHA256","roadId","roadGeometrySHA256","nativeGeometryRevision"});var binding=JsonUtility.FromJson<Binding>(data.canonicalBindingJSON);Live(p,binding);
            var rawGeometry=Parse(data.canonicalGeometryJSON);Exact(rawGeometry,new[]{"caps","ramp"});foreach(string key in new[]{"caps","ramp"})RawMesh(rawGeometry[key] as JObject);var geometry=JsonUtility.FromJson<Geometry>(data.canonicalGeometryJSON);ValidateMesh(geometry.caps,false);ValidateMesh(geometry.ramp,true);Need(geometry.caps.vertices.Length>0,"Missing real cap geometry");var source=Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey);Need(source!=null&&SHA(source.text)==data.sourcePlanSHA256,"Current hydraulic resource differs from concrete source");SameMesh(geometry.caps,RoaStvorHydraulicInfrastructure.SourceCapGeometry(p,source.text),"Canonical cap does not equal actual native producer geometry");
            ValidateRampSupport(geometry);Cache.Add(data,new Cached{values=JsonUtility.FromJson<Data>(JsonUtility.ToJson(data)),frame=frame,binding=binding,geometry=geometry,source=source});return geometry;
        }
        public static bool TryMeshHeight(MeshData mesh,float x,float z,out float height)
        {
            bool found=false;height=0;for(int i=0;i<mesh.indices.Length;i+=3){var a=mesh.vertices[mesh.indices[i]];var b=mesh.vertices[mesh.indices[i+1]];var c=mesh.vertices[mesh.indices[i+2]];double den=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);if(den>=-1e-14)continue;double u=(((double)b.z-c.z)*((double)x-c.x)+((double)c.x-b.x)*((double)z-c.z))/den,v=(((double)c.z-a.z)*((double)x-c.x)+((double)a.x-c.x)*((double)z-c.z))/den,w=1-u-v;if(u<0||v<0||w<0)continue;float h=(float)(u*a.h+v*b.h+w*c.h);if(!found||h>height){height=h;found=true;}}return found;
        }
        public static bool TryHeight(RoaSectorSurface.Profile p,float x,float z,out float height)
        {
            height=0;if(p.stvorConcreteTraffic==null)return false;var geometry=Validate(p);if(Mathf.Abs(x)>p.width/2||Mathf.Abs(z)>p.depth/2)return false;bool a=TryMeshHeight(geometry.caps,x,z,out float cap),b=TryMeshHeight(geometry.ramp,x,z,out float ramp);height=a&&b?Mathf.Max(cap,ramp):a?cap:ramp;return a||b;
        }
        public static void RestorePresence(RoaSectorSurface.Profile p,JObject raw)
        {
            var property=raw.Property("stvorConcreteTraffic",StringComparison.Ordinal);if(property==null){p.stvorConcreteTraffic=null;return;}var value=property.Value as JObject;Exact(value,Keys);foreach(string key in Keys)Need(value[key].Type==JTokenType.String,"Malformed concrete traffic string");p.stvorConcreteTraffic=JsonUtility.FromJson<Data>(value.ToString(Newtonsoft.Json.Formatting.None));Validate(p);
        }
        public static void EncodePresence(RoaSectorSurface.Profile p,JObject raw){if(p.stvorConcreteTraffic==null){raw.Property("stvorConcreteTraffic")?.Remove();return;}Validate(p);raw["stvorConcreteTraffic"]=JObject.FromObject(p.stvorConcreteTraffic);}
        public static void Ensure(Transform owner,RoaSectorSurface.Profile p,RoaStvorHydraulicInfrastructure actualDam)
        {
            if(p?.stvorConcreteTraffic==null)return;var geometry=Validate(p);Need(actualDam!=null&&actualDam.ZoneId==p.zoneId&&actualDam.SourceFingerprint==p.stvorConcreteTraffic.sourcePlanSHA256&&actualDam.SavedGeometryRevision==3,"Actual dam source/scene missing");var cap=actualDam.transform.Find("StvorDamCrestWalkSurface")?.GetComponent<MeshFilter>();Need(cap!=null&&cap.sharedMesh!=null&&Identity(cap.transform)&&Identity(actualDam.transform)&&actualDam.transform.parent==owner,"Actual cap source frame changed");var actual=new MeshData{vertices=Array.ConvertAll(cap.sharedMesh.vertices,v=>new Vertex{x=v.x,z=v.z,h=v.y}),indices=cap.sharedMesh.triangles};SameMesh(actual,geometry.caps,"Actual saved cap mesh differs from typed surface");var capCollider=cap.GetComponent<MeshCollider>();Need(capCollider!=null&&capCollider.enabled&&capCollider.sharedMesh==cap.sharedMesh&&cap.gameObject.activeSelf,"Actual native cap collider is missing or replaced");
            Transform old=owner.Find(RootName);if(old!=null){var marker=old.GetComponent<RoaStvorConcreteTraffic>();if(marker!=null&&marker._geometrySHA256==p.stvorConcreteTraffic.geometrySHA256&&marker._sourceProofSHA256==p.stvorConcreteTraffic.sourceProofSHA256&&marker._zoneId==p.zoneId){var filter=old.GetComponent<MeshFilter>();var collider=old.GetComponent<MeshCollider>();Need(old.gameObject.activeSelf&&old.gameObject.activeInHierarchy&&old.GetComponent<MeshRenderer>()!=null&&old.GetComponent<MeshRenderer>().enabled&&old.GetComponent<MeshRenderer>().sharedMaterial!=null&&filter!=null&&filter.sharedMesh!=null&&collider!=null&&collider.enabled&&collider.sharedMesh==filter.sharedMesh&&Identity(old),"Saved ramp native geometry/frame missing");SameMesh(new MeshData{vertices=Array.ConvertAll(filter.sharedMesh.vertices,v=>new Vertex{x=v.x,z=v.z,h=v.y}),indices=filter.sharedMesh.triangles},geometry.ramp,"Saved actual ramp differs from source geometry");return;}old.gameObject.SetActive(false);if(Application.isPlaying)Destroy(old.gameObject);else DestroyImmediate(old.gameObject);}
            var go=new GameObject(RootName);go.transform.SetParent(owner,false);var stamp=go.AddComponent<RoaStvorConcreteTraffic>();stamp._geometrySHA256=p.stvorConcreteTraffic.geometrySHA256;stamp._sourceProofSHA256=p.stvorConcreteTraffic.sourceProofSHA256;stamp._zoneId=p.zoneId;var mesh=new Mesh{name="StvorBondedCapRamp",vertices=Array.ConvertAll(geometry.ramp.vertices,v=>v.Vector),triangles=geometry.ramp.indices};mesh.RecalculateNormals();mesh.RecalculateBounds();go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=cap.GetComponent<MeshRenderer>().sharedMaterial;go.AddComponent<MeshCollider>().sharedMesh=mesh;
        }
    }
}
