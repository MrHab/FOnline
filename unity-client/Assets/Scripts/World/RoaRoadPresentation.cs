using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Operating road alignments, kept separate from immutable native soil recipes.</summary>
    public static class RoaRoadPresentation
    {
        const string Resource="RealmOfAshes/RoadPresentationLayouts";
        const string ShandorResource="RealmOfAshes/ShandorEastFootRoute";
        const string Shandor="z_10_13";
        static JObject _data;
        static bool _loaded;
        static readonly Dictionary<RoaSectorSurface.Profile,RoaSectorSurface.Route[]> Cache=new Dictionary<RoaSectorSurface.Profile,RoaSectorSurface.Route[]>();
        static readonly Dictionary<RoaSectorSurface.Route,float[]> PresentationWidths=new Dictionary<RoaSectorSurface.Route,float[]>();
        static readonly HashSet<string> VerifiedResources=new HashSet<string>(StringComparer.Ordinal);
        public static string Revision {get{Load();return _data?.Value<string>("roadPresentationSHA")??"baseline";}}
        static void Load()
        {
            if(_loaded)return;
            string text=null;
#if UNITY_EDITOR
            string draft=Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT");
            if(!string.IsNullOrEmpty(draft))
            {
                if(!Application.isBatchMode||Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_CANDIDATE")!="1")
                    throw new InvalidOperationException("Road candidate requires an explicit diagnostic batch");
                text=System.IO.File.ReadAllText(draft);
            }
#endif
            if(text==null){var resource=Resources.Load<TextAsset>(Resource);if(resource!=null){text=resource.text;Resources.UnloadAsset(resource);}}
            if(text!=null)
            {
                _data=JObject.Parse(text);
                if(_data.Value<string>("schema")!="roa.roadPresentationLayouts.v1")throw new InvalidOperationException("Unknown road presentation schema");
                bool approved=_data["approval"]?.Value<string>("state")=="approved"&&_data["approval"]?.Value<bool>("nativeAccepted")==true;
#if UNITY_EDITOR
                approved|=Application.isBatchMode&&Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_CANDIDATE")=="1"&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT"));
#endif
                if(!approved)throw new InvalidOperationException("Unapproved road presentation cannot be used in the game");
            }
            _loaded=true;
        }
        static void VerifyResource(string locationId,string expected)
        {
            string key=locationId+":"+expected;if(VerifiedResources.Contains(key))return;
            if(string.IsNullOrEmpty(expected))throw new InvalidOperationException("Road presentation requires its literal native resource binding: "+locationId);
            var resource=Resources.Load<TextAsset>(RoaRuntimeSectorCatalog.ResourceFolder+"/"+locationId);
            if(resource==null)throw new InvalidOperationException("Road presentation source absent: "+locationId);
            string actual;
            try{using(var sha=SHA256.Create())actual=BitConverter.ToString(sha.ComputeHash(resource.bytes)).Replace("-","").ToLowerInvariant();}
            finally{Resources.UnloadAsset(resource);}
            if(actual!=expected)throw new InvalidOperationException("Road presentation native resource changed: "+locationId);
            VerifiedResources.Add(key);
        }
        public static RoaSectorSurface.Route[] Routes(RoaSectorSurface.Profile profile)
        {
            if(profile==null)return Array.Empty<RoaSectorSurface.Route>();Load();
            if(Cache.TryGetValue(profile,out var cached))return cached;
            var row=(_data?["profiles"] as JArray)?.OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==profile.zoneId);
            if(profile.zoneId==Shandor)
            {
                if(row!=null)throw new InvalidOperationException("Shandor has two road presentation sources");
                return Cache[profile]=ShandorRoutes(profile);
            }
            if(row==null)return profile.roads;
            if(row.Value<string>("locationId")!=profile.locationId)throw new InvalidOperationException("Road presentation identity changed");
            VerifyResource(profile.locationId,row.Value<string>("baseRuntimeProfileSHA256"));
            var edits=((JArray)row["routes"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("roadId"),StringComparer.Ordinal);
            var output=new List<RoaSectorSurface.Route>();
            foreach(var original in profile.roads)
            {
                if(!edits.TryGetValue(original.id,out var edit)){output.Add(original);continue;}
                var copy=JsonUtility.FromJson<RoaSectorSurface.Route>(JsonUtility.ToJson(original));
                copy.points=edit["points"].ToObject<RoaSectorSurface.Point[]>();
                var before=original.points?.Length>1?original.points:new[]{original.a,original.b};
                if(copy.points.Length<2||Vector2.Distance(new Vector2(copy.points[0].x,copy.points[0].z),new Vector2(before[0].x,before[0].z))>.0001f
                    ||Vector2.Distance(new Vector2(copy.points[copy.points.Length-1].x,copy.points[copy.points.Length-1].z),new Vector2(before[before.Length-1].x,before[before.Length-1].z))>.0001f)
                    throw new InvalidOperationException("Road presentation moved a functional endpoint: "+profile.zoneId+"/"+original.id);
                foreach(var point in copy.points)if(float.IsNaN(point.x)||float.IsNaN(point.z)||float.IsInfinity(point.x)||float.IsInfinity(point.z)||Mathf.Abs(point.x)>profile.width/2+.0001f||Mathf.Abs(point.z)>profile.depth/2+.0001f)
                    throw new InvalidOperationException("Road presentation outside its sector");
                output.Add(copy);edits.Remove(original.id);
            }
            if(edits.Count!=0)throw new InvalidOperationException("Road presentation source route absent");
            return Cache[profile]=output.ToArray();
        }
        static RoaSectorSurface.Route[] ShandorRoutes(RoaSectorSurface.Profile profile)
        {
            var resource=Resources.Load<TextAsset>(ShandorResource);
            if(resource==null)throw new InvalidOperationException("Shandor east approach presentation source is missing");
            JObject recipe;
            try{recipe=JObject.Parse(resource.text);}
            finally{Resources.UnloadAsset(resource);}
            if(recipe.Value<string>("schema")!="roa.shandorEastFootRoute.v1"||recipe.Value<string>("locationId")!=profile.locationId
                ||recipe.Value<string>("roadId")!="gate_east")
                throw new InvalidOperationException("Shandor east approach presentation source changed identity");
            var source=profile.roads.Single(road=>road.id=="gate_east");
            var points=recipe["points"].ToObject<RoaSectorSurface.Point[]>();
            var widths=recipe["presentationHalfWidths"].ToObject<float[]>();
            float bodyRadius=recipe.Value<float>("bodyRadius");
            if(!(bodyRadius>0&&bodyRadius<=source.halfWidth)||points.Length<2||points.Length!=widths.Length
                ||!SamePoint(points[0],source.a)||!SamePoint(points[points.Length-1],source.b)
                ||widths[widths.Length-1]!=source.halfWidth)
                throw new InvalidOperationException("Shandor east approach changed its road interface");
            for(int i=0;i<points.Length;i++)
            {
                var point=points[i];
                if(!(Mathf.Abs(point.x)<=profile.width/2&&Mathf.Abs(point.z)<=profile.depth/2&&widths[i]>=bodyRadius&&widths[i]<=source.halfWidth)
                    ||(i>0&&SamePoint(point,points[i-1])))
                    throw new InvalidOperationException("Invalid Shandor east approach control");
            }
            var foot=JsonUtility.FromJson<RoaSectorSurface.Route>(JsonUtility.ToJson(source));
            foot.points=points;
            PresentationWidths.Add(foot,widths);
            return profile.roads.Select(road=>ReferenceEquals(road,source)?foot:road).ToArray();

            static bool SamePoint(RoaSectorSurface.Point a,RoaSectorSurface.Point b)
                =>Mathf.Abs(a.x-b.x)<=.0001f&&Mathf.Abs(a.z-b.z)<=.0001f;
        }
        public static bool HasVariableWidth(RoaSectorSurface.Route route)=>PresentationWidths.ContainsKey(route);
        public static float HalfWidthAt(RoaSectorSurface.Route route,int pointIndex)
            =>PresentationWidths.TryGetValue(route,out var widths)?widths[pointIndex]:route.halfWidth;
        public static bool GroundedBridge(string zoneId,string id)
        {
            Load();if(_data==null)return false;
            var row=(_data["groundedBridges"] as JArray)?.OfType<JObject>().SingleOrDefault(r=>r.Value<string>("zoneId")==zoneId&&r.Value<string>("bridgeId")==id);
            if(row==null)return false;VerifyResource(row.Value<string>("locationId"),row.Value<string>("baseRuntimeProfileSHA256"));return true;
        }
        public static void Reload(){_loaded=false;_data=null;Cache.Clear();PresentationWidths.Clear();VerifiedResources.Clear();}
    }
}
