using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RealmOfAshes.World
{
    // External proposal. Actual runtime renderer consumes this closed volume
    // instead of adding a second surface or a decorative road cover.
    public static class RoaDryApproachPavement
    {
        public const string SectionSchema="roa.sluiceMatchedDryPavementSection.v1";
        [Serializable] public sealed class StructuralSection { public string schema,crossingId,crossingStyle,sourceCrossingDeckSHA256,parentGeometrySHA256; }
        private static void Require(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        private static bool Hex(string text){if(text==null||text.Length!=64)return false;foreach(char c in text)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')))return false;return true;}
        public static string ParentGeometryHash(RoaSectorSurface.Route parent)
        {
            Require(parent!=null&&parent.style=="sluice"&&!string.IsNullOrEmpty(parent.id)&&parent.points!=null&&parent.points.Length>=2&&Finite(parent.halfWidth)&&parent.halfWidth>0,"Missing actual sluice parent geometry");
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                Text(writer,SectionSchema);Text(writer,parent.id);Text(writer,parent.style);writer.Write(parent.halfWidth);writer.Write(parent.points.Length);
                foreach(var v in parent.points){Require(v!=null&&Finite(v.x)&&Finite(v.z)&&Finite(v.h),"Nonfinite actual sluice parent");writer.Write(v.x);writer.Write(v.z);writer.Write(v.h);}writer.Flush();using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
        public static float Thickness(RoaSectorSurface.Profile p,RoaSectorSurface.Route route)
        {
            var s=route.pavementStructuralSection;if(s==null)return .12f*(p.gain/160f);
            Require(route.dryApproachPavement&&s.schema==SectionSchema&&s.crossingStyle=="sluice"&&!string.IsNullOrEmpty(s.crossingId)&&Hex(s.sourceCrossingDeckSHA256)&&Hex(s.parentGeometrySHA256),"Malformed matched sluice pavement section");
            RoaSectorSurface.Route parent=null;int count=0;if(p.bridges!=null)foreach(var b in p.bridges)if(b!=null&&b.id==s.crossingId){parent=b;count++;}
            Require(count==1&&parent!=null&&!parent.dryApproachPavement&&parent.style==s.crossingStyle&&ParentGeometryHash(parent)==s.parentGeometrySHA256,"Stale actual parent sluice geometry/section");
            return Mul(.28f,p.gain/160f);
        }
        private static void RestoreRoute(RoaSectorSurface.Profile profile,RoaSectorSurface.Route route,Newtonsoft.Json.Linq.JObject source)
        {
            Require(route!=null&&source!=null&&(string)source["id"]==route.id,"Pavement section route decode identity");var property=source.Property("pavementStructuralSection",StringComparison.Ordinal);
            if(property==null){route.pavementStructuralSection=null;return;}var raw=property.Value as Newtonsoft.Json.Linq.JObject;
            string[] keys={"schema","crossingId","crossingStyle","sourceCrossingDeckSHA256","parentGeometrySHA256"};Require(raw!=null&&raw.Count==keys.Length,"Explicit null/unknown pavement structural section");foreach(string key in keys)Require(raw.Property(key,StringComparison.Ordinal)!=null&&raw[key].Type==Newtonsoft.Json.Linq.JTokenType.String,"Malformed pavement structural section field");
            route.pavementStructuralSection=JsonUtility.FromJson<StructuralSection>(raw.ToString(Newtonsoft.Json.Formatting.None));Thickness(profile,route);
        }
        public static void RestorePresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            var token=raw["bridges"];if(token==null||token.Type==Newtonsoft.Json.Linq.JTokenType.Null){Require(profile.bridges==null||profile.bridges.Length==0,"Bridge section decode presence mismatch");return;}
            var bridges=token as Newtonsoft.Json.Linq.JArray;Require(bridges!=null&&profile.bridges!=null&&bridges.Count==profile.bridges.Length,"Bridge section decode coverage mismatch");for(int i=0;i<bridges.Count;i++)RestoreRoute(profile,profile.bridges[i],bridges[i] as Newtonsoft.Json.Linq.JObject);
        }
        public static RoaSectorSurface.Route DecodeRoute(RoaSectorSurface.Profile profile,string json)
        {
            var route=JsonUtility.FromJson<RoaSectorSurface.Route>(json);Newtonsoft.Json.Linq.JObject raw;using(var text=new StringReader(json))using(var reader=new Newtonsoft.Json.JsonTextReader(text)){raw=Newtonsoft.Json.Linq.JObject.Load(reader,new Newtonsoft.Json.Linq.JsonLoadSettings{DuplicatePropertyNameHandling=Newtonsoft.Json.Linq.DuplicatePropertyNameHandling.Error});Require(!reader.Read(),"Trailing pavement route JSON");}RestoreRoute(profile,route,raw);return route;
        }
        public static void EncodePresence(RoaSectorSurface.Profile p,Newtonsoft.Json.Linq.JObject raw)
        {
            if(p.bridges==null||p.bridges.Length==0)return;var rows=raw["bridges"] as Newtonsoft.Json.Linq.JArray;Require(rows!=null&&rows.Count==p.bridges.Length,"Pavement section encode coverage");
            for(int i=0;i<p.bridges.Length;i++){var route=p.bridges[i];var row=rows[i] as Newtonsoft.Json.Linq.JObject;Require(row!=null,"Missing pavement encode row");if(route.pavementStructuralSection==null){row.Property("pavementStructuralSection")?.Remove();continue;}Thickness(p,route);row["pavementStructuralSection"]=Newtonsoft.Json.Linq.JObject.FromObject(route.pavementStructuralSection);}
        }
        public sealed class MeshData { public Vector3[] vertices; public int[] indices; public Vector2[] uv; }
        private static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        // Mono may retain extra precision inside Vector3.Normalize. The source
        // producer specifies each Float32 operation, including products before
        // their sum. Store the value as four bytes to enforce that same contract
        // in both the editor and WebGL; this runs only when constructing a mesh.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float F(float value)=>BitConverter.ToSingle(BitConverter.GetBytes(value),0);
        private static float Add(float a,float b)=>F(F(a)+F(b));
        private static float Sub(float a,float b)=>F(F(a)-F(b));
        private static float Mul(float a,float b)=>F(F(a)*F(b));
        private static float Div(float a,float b)=>F(F(a)/F(b));
        private static float Length(float x,float z)=>F((float)Math.Sqrt(Add(Mul(x,x),Mul(z,z))));
        private static Vector3 Interpolate(Vector3 a,Vector3 b,float t)=>new Vector3(Add(a.x,Mul(Sub(b.x,a.x),t)),Add(a.y,Mul(Sub(b.y,a.y),t)),Add(a.z,Mul(Sub(b.z,a.z),t)));
        private static void Text(BinaryWriter w,string s)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(s??"");w.Write(bytes.Length);w.Write(bytes);
        }
        public static string GeometryHash(RoaSectorSurface.Profile p,RoaSectorSurface.Route route,MeshData data)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                Text(writer,"roa.closedDryPavementFloat32.v1");Text(writer,route.id);Text(writer,p.zoneId);Text(writer,route.pavementSourceSHA256);
                var section=route.pavementStructuralSection;if(section!=null)foreach(string value in new[]{section.schema,section.crossingId,section.crossingStyle,section.sourceCrossingDeckSHA256,section.parentGeometrySHA256})Text(writer,value);
                writer.Write(Thickness(p,route));writer.Write(data.vertices.Length);
                foreach(Vector3 v in data.vertices){writer.Write(v.x);writer.Write(v.z);writer.Write(v.y);}
                writer.Write(data.indices.Length);foreach(int i in data.indices)writer.Write(i);writer.Flush();
                using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
        public static MeshData BuildData(RoaSectorSurface.Profile p,RoaSectorSurface.Route route)
        {
            if(p==null||route==null||!route.dryApproachPavement||route.style!="metalService"
                ||route.pavementSourceSHA256?.Length!=64||route.pavementGeometryHash?.Length!=64
                ||route.points==null||route.points.Length<3||route.points.Length>10000
                ||!Finite(route.halfWidth)||route.halfWidth<=0||!Finite(p.gain)||p.gain<=0)
                throw new InvalidOperationException("Missing typed dry pavement source/geometry contract");
            var centers=new List<Vector3>();
            for(int j=1;j<route.points.Length;j++)
            {
                Vector3 a=route.points[j-1].Vector,b=route.points[j].Vector;
                if(!Finite(a.x)||!Finite(a.y)||!Finite(a.z)||!Finite(b.x)||!Finite(b.y)||!Finite(b.z))throw new InvalidOperationException("Nonfinite dry pavement source");
                float length=Length(Sub(b.x,a.x),Sub(b.z,a.z));
                if(length<=1e-5f||length>.2501f)throw new InvalidOperationException("Sparse/collapsed dry pavement stations");
                int steps=Mathf.Max(1,Mathf.CeilToInt(Div(length,2)));
                for(int k=j==1?0:1;k<=steps;k++)centers.Add(Interpolate(a,b,Div(k,steps)));
            }
            int n=centers.Count*2;var vertices=new Vector3[n*2];var uv=new Vector2[n*2];var indices=new List<int>();float thickness=Thickness(p,route),along=0;
            for(int i=0;i<centers.Count;i++)
            {
                Vector3 a=centers[Mathf.Max(0,i-1)],b=centers[Mathf.Min(i+1,centers.Count-1)];float dx=Sub(b.x,a.x),dz=Sub(b.z,a.z),length=Length(dx,dz);
                if(length<=1e-5f)throw new InvalidOperationException("Collapsed dry pavement tangent");
                float nx=Mul(-Div(dz,length),route.halfWidth),nz=Mul(Div(dx,length),route.halfWidth);
                if(i>0)along+=new Vector2(centers[i].x-centers[i-1].x,centers[i].z-centers[i-1].z).magnitude;
                for(int side=0;side<2;side++)
                {
                    float sign=side==0?-1:1;Vector3 v=new Vector3(Add(centers[i].x,Mul(nx,sign)),centers[i].y,Add(centers[i].z,Mul(nz,sign)));
                    if(Mathf.Abs(v.x)>p.width/2+.0001f||Mathf.Abs(v.z)>p.depth/2+.0001f)throw new InvalidOperationException("Dry pavement leaves owner");
                    vertices[i*2+side]=v;uv[i*2+side]=new Vector2(side,along*.5f);v.y=Sub(v.y,thickness);vertices[n+i*2+side]=v;uv[n+i*2+side]=uv[i*2+side];
                }
            }
            Action<int,int,int> tri=(a,b,c)=>indices.AddRange(new[]{a,b,c});
            for(int i=0;i<centers.Count-1;i++)
            {
                int a=i*2,b=a+1,c=a+2,d=a+3;
                tri(a,b,c);tri(b,d,c);tri(a+n,c+n,b+n);tri(b+n,c+n,d+n);
                tri(a,c,a+n);tri(c,c+n,a+n);tri(b,b+n,d);tri(d,b+n,d+n);
            }
            tri(0,n,1);tri(1,n,n+1);tri(n-2,n-1,n*2-2);tri(n-1,n*2-1,n*2-2);
            var data=new MeshData{vertices=vertices,indices=indices.ToArray(),uv=uv};
            string actualHash=GeometryHash(p,route,data);
            if(actualHash!=route.pavementGeometryHash)
            {
                var error=new InvalidOperationException("Stale actual dry pavement mesh/collision hash: "+route.id);
                error.Data["actualGeometryHash"]=actualHash;error.Data["expectedGeometryHash"]=route.pavementGeometryHash;
                error.Data["nativeVertices"]=data.vertices;error.Data["nativeIndices"]=data.indices;
                error.Data["nativeCenters"]=centers.ToArray();error.Data["nativeSource"]=Array.ConvertAll(route.points,point=>point.Vector);throw error;
            }
            return data;
        }
    }
}
