using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Soil landform only. BridgeAt, deck meshes and traffic height keep the
    // actual rebuilt Route. No historical file or cached height is loaded.
    public static class RoaRetainedBridgeEarthwork
    {
        [Serializable] public sealed class Geometry
        {
            public string style;
            public float halfWidth,height;
            public RoaSectorSurface.Point[] points;
            public RoaSectorSurface.Corridor[] dryRoadProtectionEnvelopes;
        }
        [Serializable] public sealed class Data
        {
            public string schema,id,crossingId,purpose,canonicalGeometryJSON,canonicalSourceFrameJSON,geometrySHA256,sourceProofSHA256,sourceFrameSHA256;
            public Geometry geometry;
        }
        private sealed class Cached
        {
            public Geometry expected;
            public RoaSectorSurface.Route route;
            public string json,hash,proof,frame,frameJSON; public Frame expectedFrame;
        }
        private static readonly ConditionalWeakTable<Data,Cached> cache=new ConditionalWeakTable<Data,Cached>();
        public static void RestorePresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            var token=raw["bridges"];
            if(token==null||token.Type==Newtonsoft.Json.Linq.JTokenType.Null){Require(profile.bridges==null||profile.bridges.Length==0,"Bridge presence changed during native decode");return;}
            var rows=token as Newtonsoft.Json.Linq.JArray;Require(rows!=null&&profile.bridges!=null&&rows.Count==profile.bridges.Length,"Retained soil bridge decode coverage changed");
            for(int i=0;i<rows.Count;i++)
            {
                var source=rows[i] as Newtonsoft.Json.Linq.JObject;var bridge=profile.bridges[i];Require(source!=null&&bridge!=null&&(string)source["id"]==bridge.id,"Retained soil bridge identity changed");
                var property=source.Property("retainedEarthwork",StringComparison.Ordinal);if(property==null){bridge.retainedEarthwork=null;continue;}
                var descriptor=property.Value as Newtonsoft.Json.Linq.JObject;Require(descriptor!=null&&descriptor.Count==10,"Explicit null/malformed retained earthwork descriptor");
                string[] keys={"schema","id","crossingId","purpose","canonicalGeometryJSON","canonicalSourceFrameJSON","geometrySHA256","sourceProofSHA256","sourceFrameSHA256","geometry"};foreach(string key in keys)Require(descriptor.Property(key,StringComparison.Ordinal)!=null,"Unknown retained earthwork descriptor key");
                var geometry=descriptor["geometry"] as Newtonsoft.Json.Linq.JObject;Require(geometry!=null&&geometry.Count==5,"Malformed retained soil geometry");foreach(string key in new[]{"style","halfWidth","height","points","dryRoadProtectionEnvelopes"})Require(geometry.Property(key,StringComparison.Ordinal)!=null,"Unknown retained soil geometry key");
                ValidateRawGeometry(geometry);var canonical=ParseObject((string)descriptor["canonicalGeometryJSON"]);ValidateRawGeometry(canonical);
                foreach(string key in new[]{"schema","id","crossingId","purpose","canonicalGeometryJSON","canonicalSourceFrameJSON","geometrySHA256","sourceProofSHA256","sourceFrameSHA256"})Require(descriptor[key].Type==Newtonsoft.Json.Linq.JTokenType.String,"Retained descriptor string type changed");
                Require(bridge.retainedEarthwork!=null,"Retained earthwork disappeared during native decode");ForSoil(profile,bridge);
            }
        }
        public static void EncodePresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            if(profile.bridges==null||profile.bridges.Length==0)return;var bridges=raw["bridges"] as Newtonsoft.Json.Linq.JArray;Require(bridges!=null&&bridges.Count==profile.bridges.Length,"Retained soil encode coverage mismatch");
            for(int i=0;i<profile.bridges.Length;i++)
            {
                var b=profile.bridges[i];var row=bridges[i] as Newtonsoft.Json.Linq.JObject;Require(b!=null&&row!=null,"Retained soil encode bridge missing");
                if(b.retainedEarthwork==null){row.Property("retainedEarthwork")?.Remove();continue;}
                ForSoil(profile,b);var e=b.retainedEarthwork;
                // Corridor is a shared runtime DTO with many unrelated fields.
                // Persist only the exact source schema, not JsonUtility's empty
                // aliases/defaults, while retaining Node's canonical bytes.
                row["retainedEarthwork"]=new Newtonsoft.Json.Linq.JObject{{"schema",e.schema},{"id",e.id},{"crossingId",e.crossingId},{"purpose",e.purpose},{"canonicalGeometryJSON",e.canonicalGeometryJSON},{"canonicalSourceFrameJSON",e.canonicalSourceFrameJSON},{"geometrySHA256",e.geometrySHA256},{"sourceProofSHA256",e.sourceProofSHA256},{"sourceFrameSHA256",e.sourceFrameSHA256},{"geometry",ParseObject(e.canonicalGeometryJSON)}};
            }
        }
        private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static bool Hex(string s){if(s==null||s.Length!=64)return false;foreach(char c in s)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')))return false;return true;}
        private static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        private static string SHA(string text){using(SHA256 sha=SHA256.Create()){byte[] bytes=sha.ComputeHash(Encoding.UTF8.GetBytes(text));StringBuilder s=new StringBuilder(64);foreach(byte b in bytes)s.Append(b.ToString("x2"));return s.ToString();}}
        [Serializable] private sealed class Frame { public string zoneId; public float width,depth,mapMinX,mapMinY,mapSpan,gain,datum; }
        private static bool SameFrame(Frame f,RoaSectorSurface.Profile p)=>f!=null&&p!=null&&f.zoneId==p.zoneId&&f.width>0&&f.depth>0&&f.mapSpan>0&&f.gain>0&&f.width==p.width&&f.depth==p.depth&&f.mapMinX==p.mapMinX&&f.mapMinY==p.mapMinY&&f.mapSpan==p.mapSpan&&f.gain==p.gain&&f.datum==p.datum;
        private static Newtonsoft.Json.Linq.JObject ParseObject(string text){Require(text!=null,"Missing retained canonical JSON");using(var r=new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(text))){var o=Newtonsoft.Json.Linq.JObject.Load(r,new Newtonsoft.Json.Linq.JsonLoadSettings{DuplicatePropertyNameHandling=Newtonsoft.Json.Linq.DuplicatePropertyNameHandling.Error});Require(!r.Read(),"Trailing retained JSON");return o;}}
        private static void Exact(Newtonsoft.Json.Linq.JObject o,string[] keys){Require(o!=null&&o.Count==keys.Length,"Unknown retained JSON fields");foreach(string key in keys)Require(o.Property(key,StringComparison.Ordinal)!=null,"Missing retained JSON field");}
        private static double Number(Newtonsoft.Json.Linq.JToken t){Require(t!=null&&(t.Type==Newtonsoft.Json.Linq.JTokenType.Integer||t.Type==Newtonsoft.Json.Linq.JTokenType.Float),"Retained number must be JSON numeric");double d=(double)t;Require(!double.IsNaN(d)&&!double.IsInfinity(d)&&Math.Abs(d)<=float.MaxValue,"Nonfinite retained number");return d;}
        private static void ValidatePoints(Newtonsoft.Json.Linq.JToken token,bool height){var a=token as Newtonsoft.Json.Linq.JArray;Require(a!=null&&a.Count>=2&&a.Count<=10000,"Invalid retained polyline");double px=0,pz=0;for(int i=0;i<a.Count;i++){var p=a[i] as Newtonsoft.Json.Linq.JObject;Exact(p,height?new[]{"x","z","h"}:new[]{"x","z"});double x=Number(p["x"]),z=Number(p["z"]);if(height)Number(p["h"]);if(i>0)Require((x-px)*(x-px)+(z-pz)*(z-pz)>1e-16,"Collapsed retained segment");px=x;pz=z;}}
        private static void ValidateRawGeometry(Newtonsoft.Json.Linq.JObject g){Exact(g,new[]{"style","halfWidth","height","points","dryRoadProtectionEnvelopes"});Require(g["style"].Type==Newtonsoft.Json.Linq.JTokenType.String&&((string)g["style"]=="dam"||(string)g["style"]=="sluice"),"Invalid retained earthwork style");double half=Number(g["halfWidth"]);Require(half>0&&half<=32,"Invalid retained soil width");Number(g["height"]);ValidatePoints(g["points"],true);var rows=g["dryRoadProtectionEnvelopes"] as Newtonsoft.Json.Linq.JArray;Require(rows!=null&&rows.Count>0&&rows.Count<=128,"Missing retained original dry protection");var ids=new System.Collections.Generic.HashSet<string>();foreach(var item in rows){var row=item as Newtonsoft.Json.Linq.JObject;Exact(row,new[]{"id","halfWidth","blend","margin","points"});Require(row["id"].Type==Newtonsoft.Json.Linq.JTokenType.String&&!string.IsNullOrEmpty((string)row["id"])&&ids.Add((string)row["id"]),"Duplicate retained dry road");foreach(string key in new[]{"halfWidth","blend","margin"})Require(Number(row[key])>0,"Nonpositive retained protection");ValidatePoints(row["points"],false);}}
        private static bool SamePoints(RoaSectorSurface.Point[] a,RoaSectorSurface.Point[] b,bool height)
        {
            if(a==null||b==null||a.Length!=b.Length||a.Length<2||a.Length>10000)return false;
            for(int i=0;i<a.Length;i++)if(a[i]==null||b[i]==null||!Finite(a[i].x)||!Finite(a[i].z)||a[i].x!=b[i].x||a[i].z!=b[i].z||height&&(!Finite(a[i].h)||a[i].h!=b[i].h))return false;
            return true;
        }
        private static bool Same(Geometry a,Geometry b)
        {
            if(a==null||b==null||(a.style!="dam"&&a.style!="sluice")||a.style!=b.style||!Finite(a.height)||a.height!=b.height||!Finite(a.halfWidth)||a.halfWidth<=0||a.halfWidth>32||a.halfWidth!=b.halfWidth||!SamePoints(a.points,b.points,true))return false;
            var x=a.dryRoadProtectionEnvelopes;var y=b.dryRoadProtectionEnvelopes;if(x==null||y==null||x.Length==0||x.Length>128||x.Length!=y.Length)return false;
            for(int i=0;i<x.Length;i++){var p=x[i];var q=y[i];if(p==null||q==null||string.IsNullOrEmpty(p.id)||p.id!=q.id||!Finite(p.halfWidth)||!Finite(p.blend)||!Finite(p.margin)||p.halfWidth<=0||p.blend<=0||p.margin<=0||p.halfWidth!=q.halfWidth||p.blend!=q.blend||p.margin!=q.margin||!SamePoints(p.points,q.points,false))return false;}
            return true;
        }
        public static RoaSectorSurface.Route ForSoil(RoaSectorSurface.Profile profile,RoaSectorSurface.Route bridge)
        {
            Data e=bridge.retainedEarthwork;if(e==null)return bridge;
            Require(e.schema=="roa.retainedBridgeEarthwork.v2"&&e.crossingId==bridge.id&&!string.IsNullOrEmpty(e.id)&&e.purpose!=null&&e.purpose.Trim().Length>=16,"Invalid retained bridge earthwork identity");
            Require(Hex(e.geometrySHA256)&&Hex(e.sourceProofSHA256)&&Hex(e.sourceFrameSHA256),"Unbound retained bridge soil");
            if(!cache.TryGetValue(e,out Cached c))
            {
                Require(e.canonicalGeometryJSON!=null&&SHA(e.canonicalGeometryJSON)==e.geometrySHA256,"Changed retained earthwork canonical bytes");
                Require(e.canonicalSourceFrameJSON!=null&&SHA(e.canonicalSourceFrameJSON)==e.sourceFrameSHA256,"Changed retained canonical frame bytes");
                var frameRaw=ParseObject(e.canonicalSourceFrameJSON);Exact(frameRaw,new[]{"zoneId","width","depth","mapMinX","mapMinY","mapSpan","gain","datum"});Require(frameRaw["zoneId"].Type==Newtonsoft.Json.Linq.JTokenType.String,"Frame identity must be string");foreach(string k in new[]{"width","depth","mapMinX","mapMinY","mapSpan","gain","datum"})Number(frameRaw[k]);
                ValidateRawGeometry(ParseObject(e.canonicalGeometryJSON));Geometry expected=JsonUtility.FromJson<Geometry>(e.canonicalGeometryJSON);Require(Same(e.geometry,expected),"Retained earthwork geometry differs from source JSON");
                for(int i=1;i<expected.points.Length;i++)Require((expected.points[i].Vector-expected.points[i-1].Vector).sqrMagnitude>0,"Degenerate retained soil segment");
                c=new Cached{expectedFrame=JsonUtility.FromJson<Frame>(e.canonicalSourceFrameJSON),frameJSON=e.canonicalSourceFrameJSON,expected=expected,json=e.canonicalGeometryJSON,hash=e.geometrySHA256,proof=e.sourceProofSHA256,frame=e.sourceFrameSHA256,route=new RoaSectorSurface.Route{id=bridge.id,type="bridge",style=expected.style,halfWidth=expected.halfWidth,height=expected.height,points=expected.points,a=expected.points[0],b=expected.points[expected.points.Length-1],dryRoadProtectionEnvelopes=expected.dryRoadProtectionEnvelopes}};cache.Add(e,c);
            }
            Require(c.frameJSON==e.canonicalSourceFrameJSON&&SameFrame(c.expectedFrame,profile),"Retained soil profile frame changed");
            Require(c.json==e.canonicalGeometryJSON&&c.hash==e.geometrySHA256&&c.proof==e.sourceProofSHA256&&c.frame==e.sourceFrameSHA256&&Same(e.geometry,c.expected),"Retained earthwork mutated after binding");
            return c.route;
        }
    }
}
