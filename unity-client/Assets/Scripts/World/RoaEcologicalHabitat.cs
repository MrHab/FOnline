using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Candidate: same source-bound policy and canonical cluster coordinates as
    // sector-ecological-habitat.js. No imported model scale changes occur here.
    public static class RoaEcologicalHabitat
    {
        [Serializable] public sealed class Region { public string id; public float soil, woodland, rock; }
        [Serializable] public sealed class Zone { public int ix, iy; public string region; }
        [Serializable] public sealed class Point { public float x,z; }
        [Serializable] public sealed class Ring { public Point[] points; }
        [Serializable] public sealed class Area { public Point[] points; public Ring[] holes; public bool hasHeight; public float minH,maxH; }
        [Serializable] public sealed class Landuse { public string zoneId; public Area[] areas; }
        [Serializable] public sealed class Policy
        {
            public string schema, coordinateSpace;
            public float clusterMapCoarse, clusterMapFine, candidateSpacingMap;
            public float wetMarginDistance, wetMarginHeight, dryBankDistance, dryBankMaxHeight;
            public float maximumPlantSlopeDegrees, maximumRockSlopeDegrees, maximumSupportSpreadMetres;
            public Region[] regions;
        }
        [Serializable] private sealed class Document
        {
            public string schema, sourceFieldSHA256, terrainUnitsSHA256,catalogSourceHash;
            public Policy policy; public Zone[] zones; public Landuse[] landuse;
        }
        public struct Sample { public string community; public float coverPlant, coverRock, moisturePotential, cluster; }
        public const string ResourceKey = "RealmOfAshes/WorldEcologicalHabitatPolicy";
        private static Document _document;
        private static Dictionary<string, Region> _regions;
        private static Dictionary<Vector2Int, Region> _zones;
        private static Dictionary<string, Area[]> _landuse;
        private static RoaGlobalMapRelief _field;
        public static Policy Rules { get { Ensure(); return _document.policy; } }

        private static void Ensure()
        {
            if (_document != null) return;
            var resource = Resources.Load<TextAsset>(ResourceKey);
            if (resource == null) throw new InvalidOperationException("Missing source-bound ecological habitat presentation");
            Document doc = JsonUtility.FromJson<Document>(resource.text);
            if (doc == null || doc.schema != "roa.ecologicalHabitatPresentation.v1" || doc.policy == null
                || doc.policy.schema != "roa.ecologicalHabitatPolicy.v1" || doc.policy.coordinateSpace != "canonical-map-XY-common-metres320"
                || doc.sourceFieldSHA256?.Length != 64 || doc.terrainUnitsSHA256?.Length != 64 || doc.catalogSourceHash?.Length!=64 || doc.zones == null || doc.landuse?.Length!=197)
                throw new InvalidOperationException("Malformed ecological habitat presentation");
            _field = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            if (_field == null || !_field.Ready) throw new InvalidOperationException("Habitat requires actual canonical macrofield");
            var regions = new Dictionary<string, Region>(StringComparer.Ordinal);
            foreach (Region r in doc.policy.regions) regions.Add(r.id, r);
            var zones = new Dictionary<Vector2Int, Region>();
            foreach (Zone z in doc.zones) zones.Add(new Vector2Int(z.ix, z.iy), regions[z.region]);
            var landuse=new Dictionary<string,Area[]>(StringComparer.Ordinal);
            foreach(Landuse entry in doc.landuse){if(entry.areas==null)throw new InvalidOperationException("Missing actual ecological exclusions");landuse.Add(entry.zoneId,entry.areas);}
            foreach(float value in new[]{doc.policy.clusterMapCoarse,doc.policy.clusterMapFine,doc.policy.candidateSpacingMap,doc.policy.maximumSupportSpreadMetres,doc.policy.maximumPlantSlopeDegrees,doc.policy.maximumRockSlopeDegrees})
                if(!(value>0)||float.IsInfinity(value))throw new InvalidOperationException("Invalid ecological policy dimension");
            _regions = regions; _zones = zones; _landuse=landuse; _document = doc;
        }
        public static bool Reserved(RoaSectorSurface.Profile profile,Vector2 point,float radius,float minH,float maxH)
        {
            Ensure();if(!_landuse.TryGetValue(profile.zoneId,out Area[] areas))throw new InvalidOperationException("Missing ecological source owner "+profile.zoneId);
            foreach(Area area in areas)
            {
                if(area.hasHeight&&(maxH<area.minH||minH>area.maxH))continue;
                if(!Inside(area.points,point)&&DistanceSquared(area.points,point)>radius*radius)continue;
                bool hole=false;if(area.holes!=null)foreach(Ring ring in area.holes)if(Inside(ring.points,point)&&DistanceSquared(ring.points,point)>radius*radius){hole=true;break;}
                if(!hole)return true;
            }
            return false;
        }
        private static bool Inside(Point[] points,Vector2 p)
        {
            if(points==null||points.Length<3)throw new InvalidOperationException("Malformed ecological footprint");bool inside=false;
            for(int i=0,j=points.Length-1;i<points.Length;j=i++)if((points[i].z>p.y)!=(points[j].z>p.y)&&p.x<(points[j].x-points[i].x)*(p.y-points[i].z)/(points[j].z-points[i].z)+points[i].x)inside=!inside;
            return inside;
        }
        private static float DistanceSquared(Point[] points,Vector2 p)
        {
            float result=float.PositiveInfinity;for(int i=0;i<points.Length;i++){Point a=points[i],b=points[(i+1)%points.Length];Vector2 start=new Vector2(a.x,a.z),d=new Vector2(b.x-a.x,b.z-a.z);float t=Mathf.Clamp01(Vector2.Dot(p-start,d)/Mathf.Max(1e-12f,d.sqrMagnitude));result=Mathf.Min(result,(p-start-d*t).sqrMagnitude);}return result;
        }
        private static float Smooth(float a, float b, float value) { float t = Mathf.Clamp01((value-a)/(b-a)); return t*t*(3-2*t); }
        public static float Hash01(int x, int y, int salt)
        {
            unchecked { uint n=(uint)(x*374761393+y*668265263+salt*1442695041); n=(n^(n>>13))*1274126177; return (n^(n>>16))/4294967296f; }
        }
        private static float Noise(float x,float y,float span,int salt)
        {
            int ax=Mathf.FloorToInt(x/span), ay=Mathf.FloorToInt(y/span);
            float tx=Smooth(0,1,x/span-ax),ty=Smooth(0,1,y/span-ay);
            return Mathf.Lerp(Mathf.Lerp(Hash01(ax,ay,salt),Hash01(ax+1,ay,salt),tx),Mathf.Lerp(Hash01(ax,ay+1,salt),Hash01(ax+1,ay+1,salt),tx),ty);
        }
        private static Vector3 Traits(RoaSectorSurface.Profile profile, Vector2 map)
        {
            int ax=Mathf.FloorToInt(map.x/20-.5f),ay=Mathf.FloorToInt(map.y/20-.5f);
            float fx=Smooth(0,1,map.x/20-.5f-ax),fy=Smooth(0,1,map.y/20-.5f-ay),total=0;
            Vector3 sum=Vector3.zero;
            for(int i=0;i<2;i++) for(int j=0;j<2;j++) if(_zones.TryGetValue(new Vector2Int(ax+i,ay+j),out Region r))
            {float w=(i==1?fx:1-fx)*(j==1?fy:1-fy);sum+=new Vector3(r.soil,r.woodland,r.rock)*w;total+=w;}
            if(total>0)return sum/total;
            if(!_regions.TryGetValue(profile.region,out Region fallback))throw new InvalidOperationException("Unknown actual habitat region "+profile.region);
            return new Vector3(fallback.soil,fallback.woodland,fallback.rock);
        }
        public struct ShoreContact { public float Distance,Height; public bool AcceptedPhysicalShore; }
        // Paired distance and interpolated height from the same accepted native shore.
        // This does not change actual water-triangle membership or wet-bed height.
        public static ShoreContact ShoreContactAt(RoaSectorSurface.Profile profile,float x,float z,RoaSectorSurface.WaterSample raw)
        {
            if(profile==null||float.IsNaN(x)||float.IsNaN(z)||float.IsInfinity(x)||float.IsInfinity(z))throw new InvalidOperationException("Missing ecological shoreline query");
            if(float.IsNaN(raw.Distance)||raw.Distance<0||float.IsNaN(raw.Height)||float.IsInfinity(raw.Height))throw new InvalidOperationException("Missing actual water contact");
            if(profile.physicalShore==null||profile.physicalShore.Length==0)return new ShoreContact{Distance=raw.Distance,Height=raw.Height};
            var result=new ShoreContact{Distance=float.PositiveInfinity,AcceptedPhysicalShore=true};
            foreach(var edge in profile.physicalShore)
            {
                if(edge?.a==null||edge.b==null)throw new InvalidOperationException("Malformed accepted physical shoreline");
                foreach(float value in new[]{edge.a.x,edge.a.z,edge.a.h,edge.b.x,edge.b.z,edge.b.h})if(float.IsNaN(value)||float.IsInfinity(value))throw new InvalidOperationException("Invalid accepted shore coordinates");
                float dx=edge.b.x-edge.a.x,dz=edge.b.z-edge.a.z,t=Mathf.Clamp01(((x-edge.a.x)*dx+(z-edge.a.z)*dz)/Mathf.Max(1e-12f,dx*dx+dz*dz));
                float distance=new Vector2(x-edge.a.x-dx*t,z-edge.a.z-dz*t).magnitude;
                if(distance<result.Distance){result.Distance=distance;result.Height=Mathf.Lerp(edge.a.h,edge.b.h,t);}
            }
            return result;
        }
        public static Sample At(RoaSectorSurface.Profile profile,float x,float z)
        {
            Ensure(); if(profile==null)throw new InvalidOperationException("Habitat requires actual sector profile");
            Policy policy=_document.policy;Vector2 map=RoaSectorSurface.MapPoint(profile,x,z);Vector3 traits=Traits(profile,map);
            float h=RoaZoneReliefProjection.GroundHeightAt(x,z),step=.25f;
            float dx=(RoaZoneReliefProjection.GroundHeightAt(x+step,z)-RoaZoneReliefProjection.GroundHeightAt(x-step,z))/(2*step);
            float dz=(RoaZoneReliefProjection.GroundHeightAt(x,z+step)-RoaZoneReliefProjection.GroundHeightAt(x,z-step))/(2*step);
            float slope=Mathf.Sqrt(dx*dx+dz*dz),scale=profile.gain/160;
            var water=RoaSectorSurface.WaterAt(profile,x,z);var shore=ShoreContactAt(profile,x,z,water);float distance=shore.Distance/scale,height=(h-shore.Height)/scale;
            float baseH=_field.HeightAt(map.x,map.y),concavity=0;
            foreach(Vector2 delta in Directions)concavity+=(_field.HeightAt(map.x+delta.x,map.y+delta.y)-baseH)*160/4;
            float cluster=.65f*Noise(map.x,map.y,policy.clusterMapCoarse,31)+.35f*Noise(map.x,map.y,policy.clusterMapFine,67);
            var result=new Sample{community="open-rock",cluster=cluster};
            if(RoaSectorSurface.IsWaterAt(profile,x,z)){result.community="wet-margin";return result;}
            bool nearby=!float.IsInfinity(distance)&&!float.IsNaN(height);
            float bank=nearby?(1-Smooth(4,40,distance))*(1-Smooth(.5f,5,height)):0;
            float moisture=Mathf.Max(bank,Mathf.Clamp01(concavity/2)*.6f);result.moisturePotential=moisture;
            if(nearby&&distance<policy.wetMarginDistance&&height<policy.wetMarginHeight){result.community="wet-margin";return result;}
            float gentle=1-Smooth(Mathf.Tan(18*Mathf.Deg2Rad),Mathf.Tan(policy.maximumPlantSlopeDegrees*Mathf.Deg2Rad),slope);
            float patch=Smooth(.28f,.68f,cluster),dry=1-Smooth(.5f,.85f,moisture),soil=traits.x*patch*gentle*dry;
            result.coverRock=traits.z*(.04f+.20f*(1-patch))*(1-Smooth(Mathf.Tan(25*Mathf.Deg2Rad),Mathf.Tan(policy.maximumRockSlopeDegrees*Mathf.Deg2Rad),slope));
            if(soil<.025f)return result;
            result.community=nearby&&distance<=policy.dryBankDistance&&height>=policy.wetMarginHeight&&height<=policy.dryBankMaxHeight?"dry-bank-scrub":traits.y*patch>.32f&&slope<Mathf.Tan(24*Mathf.Deg2Rad)?"dry-woodland-remnant":"dry-scrub";
            result.coverPlant=.32f*soil;return result;
        }
        private static readonly Vector2[] Directions={new Vector2(-1,0),new Vector2(1,0),new Vector2(0,-1),new Vector2(0,1)};
    }
}
