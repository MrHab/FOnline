using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Optional source earthwork envelope. It does not shorten a functional road.
    public static class RoaFiniteRoadFormation
    {
        public const string Schema="roa.finiteRoadFormationEndBlend.v1";
        [Serializable] public sealed class EndBlend { public string schema; public float run; }
        [Serializable] private sealed class ProfileCatalog { public RoaSectorSurface.Profile[] profiles; }
        private static readonly Newtonsoft.Json.Linq.JsonLoadSettings StrictTokens=new Newtonsoft.Json.Linq.JsonLoadSettings{DuplicatePropertyNameHandling=Newtonsoft.Json.Linq.DuplicatePropertyNameHandling.Error};
        private static void RestorePresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            if(profile==null||raw==null)throw new InvalidOperationException("Missing finite formation profile input");
            RoaSectorSurface.RestoreLegacyDamBedPresence(profile,raw);
            RestoreRailCivilPresence(profile,raw);
            RoaRetainedBridgeEarthwork.RestorePresence(profile,raw);
            RoaSurveyedSoilGrading.RestorePresence(profile,raw);
            RoaDryApproachPavement.RestorePresence(profile,raw);
            RoaStvorConcreteTraffic.RestorePresence(profile,raw);
            var token=raw["corridors"];
            if(token==null||token.Type==Newtonsoft.Json.Linq.JTokenType.Null)
            {
                if(profile.corridors!=null&&profile.corridors.Length!=0)throw new InvalidOperationException("Corridor presence changed during native decode");
                return;
            }
            var corridors=token as Newtonsoft.Json.Linq.JArray;
            if(corridors==null||profile.corridors==null||corridors.Count!=profile.corridors.Length)throw new InvalidOperationException("Corridor decode coverage mismatch");
            for(int i=0;i<corridors.Count;i++)
            {
                var source=corridors[i] as Newtonsoft.Json.Linq.JObject;var corridor=profile.corridors[i];
                if(source==null||corridor==null||(string)source["id"]!=corridor.id)throw new InvalidOperationException("Corridor decode identity mismatch");
                var property=source.Property("formationEndBlend",StringComparison.Ordinal);
                if(property==null){corridor.formationEndBlend=null;continue;}
                var descriptor=property.Value as Newtonsoft.Json.Linq.JObject;
                if(descriptor==null||descriptor.Count!=2||descriptor.Property("schema",StringComparison.Ordinal)==null||descriptor.Property("run",StringComparison.Ordinal)==null
                    ||descriptor["schema"].Type!=Newtonsoft.Json.Linq.JTokenType.String
                    ||(descriptor["run"].Type!=Newtonsoft.Json.Linq.JTokenType.Float&&descriptor["run"].Type!=Newtonsoft.Json.Linq.JTokenType.Integer))
                    throw new InvalidOperationException("Malformed authored finite formation descriptor");
                double rawRun=(double)descriptor["run"];
                if(double.IsNaN(rawRun)||double.IsInfinity(rawRun)||rawRun<=0||corridor.formationEndBlend==null
                    ||corridor.formationEndBlend.schema!=(string)descriptor["schema"]||corridor.formationEndBlend.run!=(float)rawRun)
                    throw new InvalidOperationException("Finite formation descriptor changed during native decode");
                var points=corridor.earthworkPoints??corridor.points;
                Fade(corridor,points,1,0); // Includes schema, finite Float32 run and actual native length validation.
            }
        }
        private static void RestoreRailCivilPresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            var token=raw["railInfrastructure"];
            if(token==null||token.Type==Newtonsoft.Json.Linq.JTokenType.Null)
            {
                if(profile.railInfrastructure!=null&&profile.railInfrastructure.Length!=0)throw new InvalidOperationException("Rail infrastructure presence changed during native decode");
                return;
            }
            var routes=token as Newtonsoft.Json.Linq.JArray;
            if(routes==null||profile.railInfrastructure==null||routes.Count!=profile.railInfrastructure.Length)throw new InvalidOperationException("Rail infrastructure native decode coverage mismatch");
            for(int i=0;i<routes.Count;i++)
            {
                var source=routes[i] as Newtonsoft.Json.Linq.JObject;var route=profile.railInfrastructure[i];
                if(source==null||route==null||(string)source["id"]!=route.id)throw new InvalidOperationException("Rail civil native decode identity mismatch");
                var property=source.Property("civilEarthworkTransition",StringComparison.Ordinal);
                if(property==null){route.civilEarthworkTransition=null;continue;}
                var descriptor=property.Value as Newtonsoft.Json.Linq.JObject;
                if(descriptor==null||descriptor.Property("schema",StringComparison.Ordinal)==null||descriptor.Property("startMetres",StringComparison.Ordinal)==null||descriptor.Property("endMetres",StringComparison.Ordinal)==null
                    ||descriptor["schema"].Type!=Newtonsoft.Json.Linq.JTokenType.String
                    ||(descriptor["startMetres"].Type!=Newtonsoft.Json.Linq.JTokenType.Integer&&descriptor["startMetres"].Type!=Newtonsoft.Json.Linq.JTokenType.Float)
                    ||(descriptor["endMetres"].Type!=Newtonsoft.Json.Linq.JTokenType.Integer&&descriptor["endMetres"].Type!=Newtonsoft.Json.Linq.JTokenType.Float))
                    throw new InvalidOperationException("Malformed authored rail civil transition");
                string schema=(string)descriptor["schema"];bool directional=schema=="roa.finiteRailCivilEarthworkTransition.v2";
                if(schema!="roa.finiteRailCivilEarthworkTransition.v1"&&!directional||descriptor.Count!=(directional?5:3))
                    throw new InvalidOperationException("Unknown or malformed rail civil transition schema");
                double start=(double)descriptor["startMetres"],end=(double)descriptor["endMetres"];var civil=route.civilEarthworkTransition;
                if(double.IsNaN(start)||double.IsInfinity(start)||double.IsNaN(end)||double.IsInfinity(end)||end<=start
                    ||civil==null||civil.schema!=(string)descriptor["schema"]||civil.startMetres!=(float)start||civil.endMetres!=(float)end
                    ||float.IsNaN(civil.startMetres)||float.IsInfinity(civil.startMetres)||float.IsNaN(civil.endMetres)||float.IsInfinity(civil.endMetres)||civil.endMetres<=civil.startMetres)
                    throw new InvalidOperationException("Rail civil descriptor changed or invalid during native decode");
                if(directional)
                {
                    var from=descriptor["fromWeight"];var to=descriptor["toWeight"];
                    if(from==null||to==null||(from.Type!=Newtonsoft.Json.Linq.JTokenType.Integer&&from.Type!=Newtonsoft.Json.Linq.JTokenType.Float)
                        ||(to.Type!=Newtonsoft.Json.Linq.JTokenType.Integer&&to.Type!=Newtonsoft.Json.Linq.JTokenType.Float))
                        throw new InvalidOperationException("Directional civil transition requires both explicit numeric endpoint fields");
                    double f=(double)from,t=(double)to;
                    if((f!=0&&f!=1)||(t!=0&&t!=1)||f==t||civil.fromWeight!=(float)f||civil.toWeight!=(float)t)
                        throw new InvalidOperationException("Directional civil transition endpoint changed or invalid");
                }
            }
        }
        private static void EncodeRailCivilPresence(RoaSectorSurface.Profile profile,Newtonsoft.Json.Linq.JObject raw)
        {
            var routes=raw["railInfrastructure"] as Newtonsoft.Json.Linq.JArray;
            if(profile.railInfrastructure==null||profile.railInfrastructure.Length==0)
            {
                if(routes!=null&&routes.Count!=0)throw new InvalidOperationException("Rail civil native encode coverage changed");
                return;
            }
            if(routes==null||routes.Count!=profile.railInfrastructure.Length)throw new InvalidOperationException("Rail civil native encode coverage mismatch");
            for(int i=0;i<routes.Count;i++)
            {
                var target=routes[i] as Newtonsoft.Json.Linq.JObject;var route=profile.railInfrastructure[i];
                if(target==null||route==null||(string)target["id"]!=route.id)throw new InvalidOperationException("Rail civil native encode identity mismatch");
                if(route.civilEarthworkTransition==null)target.Property("civilEarthworkTransition")?.Remove();
                else if(route.civilEarthworkTransition.schema=="roa.finiteRailCivilEarthworkTransition.v1")
                {
                    if(route.civilEarthworkTransition.fromWeight!=0||route.civilEarthworkTransition.toWeight!=0)
                        throw new InvalidOperationException("Legacy civil transition cannot encode directional endpoint values");
                    var civil=target["civilEarthworkTransition"] as Newtonsoft.Json.Linq.JObject;
                    if(civil==null)throw new InvalidOperationException("Missing encoded legacy civil transition");
                    civil.Property("fromWeight")?.Remove();civil.Property("toWeight")?.Remove();
                }
            }
            RestoreRailCivilPresence(profile,raw);
        }
        // Unity materializes absent inline reference classes. Raw key presence,
        // checked once at load, separates true absence from explicit malformed data.
        public static RoaSectorSurface.Profile DecodeProfile(string json)
        {
            var profile=JsonUtility.FromJson<RoaSectorSurface.Profile>(json);
            RoaSurveyedSoilGrading.RestoreExactNumbers(profile,json);
            RestorePresence(profile,RoaProfilePresenceProjection.Read(json));
            return profile;
        }
        public static RoaSectorSurface.Profile[] DecodeCatalog(string json)
        {
            // JsonUtility's native parser reserves tens of gigabytes for the
            // complete prepared world. Bound its temporary arena to one sector.
            // Exact surveyed numbers are restored from the ORIGINAL document
            // before any presence/binding validation, as in the full reader.
            var decoded=new System.Collections.Generic.List<RoaSectorSurface.Profile>();
            bool arrayFound=false;
            using(var text=new System.IO.StringReader(json))using(var reader=new Newtonsoft.Json.JsonTextReader(text))
            {
                while(reader.Read())
                {
                    if(reader.TokenType!=Newtonsoft.Json.JsonToken.PropertyName||reader.Depth!=1||(string)reader.Value!="profiles")continue;
                    if(arrayFound||!reader.Read()||reader.TokenType!=Newtonsoft.Json.JsonToken.StartArray)throw new InvalidOperationException("Malformed finite formation profile array");
                    arrayFound=true;
                    while(reader.Read()&&reader.TokenType!=Newtonsoft.Json.JsonToken.EndArray)
                    {
                        if(reader.TokenType!=Newtonsoft.Json.JsonToken.StartObject)throw new InvalidOperationException("Malformed finite formation profile");
                        var raw=Newtonsoft.Json.Linq.JObject.Load(reader,StrictTokens);
                        decoded.Add(JsonUtility.FromJson<RoaSectorSurface.Profile>(raw.ToString(Newtonsoft.Json.Formatting.None)));
                    }
                }
            }
            if(!arrayFound)throw new InvalidOperationException("Missing finite formation catalog profiles");
            var catalog=new ProfileCatalog{profiles=decoded.ToArray()};
            RoaSurveyedSoilGrading.RestoreExactNumbers(catalog.profiles,json);
            int count=0;bool found=false;
            // Stream one raw profile at a time; the player still loads one sector.
            using(var text=new System.IO.StringReader(json))using(var reader=new Newtonsoft.Json.JsonTextReader(text))
            {
                while(reader.Read())
                {
                    if(reader.TokenType!=Newtonsoft.Json.JsonToken.PropertyName||reader.Depth!=1||(string)reader.Value!="profiles")continue;
                    if(found||!reader.Read()||reader.TokenType!=Newtonsoft.Json.JsonToken.StartArray)throw new InvalidOperationException("Malformed finite formation profile array");
                    found=true;
                    while(reader.Read()&&reader.TokenType!=Newtonsoft.Json.JsonToken.EndArray)
                    {
                        if(count>=catalog.profiles.Length||reader.TokenType!=Newtonsoft.Json.JsonToken.StartObject)throw new InvalidOperationException("Finite formation catalog coverage changed");
                        var raw=Newtonsoft.Json.Linq.JObject.Load(reader,StrictTokens);var profile=catalog.profiles[count++];
                        if(profile==null||(string)raw["zoneId"]!=profile.zoneId||(string)raw["locationId"]!=profile.locationId)throw new InvalidOperationException("Finite formation catalog identity changed");
                        RestorePresence(profile,raw);
                    }
                }
            }
            if(!found||count!=catalog.profiles.Length)throw new InvalidOperationException("Finite formation catalog profile coverage mismatch");
            return catalog.profiles;
        }
        // Focused persisted-profile fixture writer: retain JsonUtility for all
        // legacy numeric fields; emit this one optional descriptor by presence.
        public static string EncodeProfile(RoaSectorSurface.Profile profile)
        {
            var raw=Newtonsoft.Json.Linq.JObject.Parse(JsonUtility.ToJson(profile));var corridors=raw["corridors"] as Newtonsoft.Json.Linq.JArray;
            RoaSectorSurface.EncodeLegacyDamBedPresence(profile,raw);
            EncodeRailCivilPresence(profile,raw);
            RoaRetainedBridgeEarthwork.EncodePresence(profile,raw);
            RoaSurveyedSoilGrading.WritePresence(profile,raw);
            RoaDryApproachPavement.EncodePresence(profile,raw);
            RoaStvorConcreteTraffic.EncodePresence(profile,raw);
            if(profile.corridors==null||profile.corridors.Length==0)return raw.ToString(Newtonsoft.Json.Formatting.None);
            if(corridors==null||corridors.Count!=profile.corridors.Length)throw new InvalidOperationException("Finite profile encode coverage mismatch");
            for(int i=0;i<profile.corridors.Length;i++)
            {
                var c=profile.corridors[i];var target=corridors[i] as Newtonsoft.Json.Linq.JObject;
                if(c==null||target==null)throw new InvalidOperationException("Finite profile encode corridor missing");
                // JsonUtility serializes null arrays as []; retain true optional alias absence.
                if(c.earthworkPoints==null)target.Property("earthworkPoints")?.Remove();
                if(c.formationEndBlend==null)target.Property("formationEndBlend")?.Remove();
                else{Fade(c,c.earthworkPoints??c.points,1,0);target["formationEndBlend"]=new Newtonsoft.Json.Linq.JObject{{"schema",c.formationEndBlend.schema},{"run",c.formationEndBlend.run}};}
            }
            return raw.ToString(Newtonsoft.Json.Formatting.None);
        }

        private sealed class Stations
        {
            public float[] x,z;
            public double[] along;
            public bool Current(RoaSectorSurface.Point[] points)
            {
                if(x==null||x.Length!=points.Length)return false;
                for(int i=0;i<points.Length;i++)if(points[i]==null||x[i]!=points[i].x||z[i]!=points[i].z)return false;
                return true;
            }
            public void Refresh(RoaSectorSurface.Point[] points)
            {
                if(points==null||points.Length<2)throw new InvalidOperationException("Finite formation needs an actual polyline");
                x=new float[points.Length];z=new float[points.Length];along=new double[points.Length];
                for(int i=0;i<points.Length;i++)
                {
                    var p=points[i];if(p==null||!Finite(p.x)||!Finite(p.z))throw new InvalidOperationException("Nonfinite formation XY");
                    x[i]=p.x;z[i]=p.z;
                    if(i>0){double dx=(double)x[i]-x[i-1],dz=(double)z[i]-z[i-1],length=Math.Sqrt(dx*dx+dz*dz);if(length<=1e-8)throw new InvalidOperationException("Repeated formation XY");along[i]=along[i-1]+length;}
                }
            }
        }
        private static readonly ConditionalWeakTable<RoaSectorSurface.Point[],Stations> Cache=new ConditionalWeakTable<RoaSectorSurface.Point[],Stations>();
        private static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        public static float Fade(RoaSectorSurface.Corridor corridor,RoaSectorSurface.Point[] points,int segmentIndex,float parameter)
        {
            var blend=corridor.formationEndBlend;
            if(blend==null)return 1;
            if(blend.schema!=Schema||!Finite(blend.run)||blend.run<=0)throw new InvalidOperationException("Invalid finite formation end blend");
            if(points==null||points.Length<2||segmentIndex<1||segmentIndex>=points.Length||!Finite(parameter)||parameter<0||parameter>1)throw new InvalidOperationException("Invalid finite formation nearest segment");
            var stations=Cache.GetValue(points,_=>new Stations());if(!stations.Current(points))stations.Refresh(points);
            double total=stations.along[stations.along.Length-1];if(blend.run>total)throw new InvalidOperationException("Finite formation blend exceeds actual length");
            double nearest=stations.along[segmentIndex-1]+(stations.along[segmentIndex]-stations.along[segmentIndex-1])*parameter;
            float t=Mathf.Clamp01((float)((nearest-(total-blend.run))/blend.run));return 1-t*t*(3-2*t);
        }
    }
}
