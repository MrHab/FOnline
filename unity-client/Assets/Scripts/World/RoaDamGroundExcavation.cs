using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Finite removal of the wet apron and dry downstream soil covering the dam.</summary>
    public static class RoaDamGroundExcavation
    {
        public const int Revision = 3;
        sealed class Frame { public Vector2[] up,down,core,channel; public Vector2[][] banks; public float crest,sill; }
        static readonly Dictionary<RoaSectorSurface.Profile,Frame> Frames=new Dictionary<RoaSectorSurface.Profile,Frame>();
        public static bool Active(RoaSectorSurface.Profile p)=>p!=null&&(p.zoneId=="z_09_13"||p.zoneId=="z_10_13");
        static Frame Get(RoaSectorSurface.Profile p)
        {
            if(Frames.TryGetValue(p,out var frame))return frame;
            var root=JObject.Parse(Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey).text);var d=root["dam"];
            Vector2 Local(JToken q)=>new Vector2((((float)q["x"]-p.mapMinX)/p.mapSpan-.5f)*p.width,(.5f-((float)q["y"]-p.mapMinY)/p.mapSpan)*p.depth);
            Vector2[] Line(JToken rows){var result=new List<Vector2>();foreach(var q in rows)result.Add(Local(q));return result.ToArray();}
            frame=new Frame{up=Line(d["upstreamFace"]),down=Line(d["downstreamFace"]),channel=Line(root["tailrace"]["centerline"]),crest=((float)d["crestWorld"]-p.datum)*p.gain,sill=((float)d["lowerSillWorld"]-p.datum)*p.gain};
            var core=new List<Vector2>(frame.up);for(int i=frame.down.Length-1;i>=0;i--)core.Add(frame.down[i]);frame.core=core.ToArray();
            var banks=new List<Vector2[]>();foreach(var q in d["abutmentPolygons"])banks.Add(Line(q));frame.banks=banks.ToArray();Frames.Add(p,frame);return frame;
        }
        static bool Inside(Vector2[] poly,double x,double z)
        {
            bool hit=false;for(int i=0,j=poly.Length-1;i<poly.Length;j=i++){var a=poly[j];var b=poly[i];if((a.y>z)!=(b.y>z)&&x<((double)b.x-a.x)*(z-a.y)/((double)b.y-a.y)+a.x)hit=!hit;}return hit;
        }
        public static float Weight(RoaSectorSurface.Profile p,float x,float z)
        {
            if(!Active(p))return 0;var f=Get(p);if(Inside(f.core,x,z))return 0;foreach(var bank in f.banks)if(Inside(bank,x,z))return 0;
            double distance=Math.Min(Distance(f.up,x,z),Distance(f.down,x,z));
            if(distance<.025||distance>=8)return 0;double amount=1-Smooth((distance-6)/2);
            foreach(var bank in f.banks)amount*=Smooth(Distance(bank,x,z,true)/12);
            foreach(var road in RoaSectorSurface.PhysicalEarthworkRoads(p))if(!road.blocked&&road.type!="pipeline"&&road.halfWidth>0){
                var points=road.points?.Length>1?road.points:new[]{road.a,road.b};if(points[0]==null||points[1]==null)continue;
                double nearest=double.PositiveInfinity,qx=0,qz=0;for(int i=1;i<points.Length;i++){
                    var a=points[i-1];var b=points[i];double dx=(double)b.x-a.x,dz=(double)b.z-a.z,den=dx*dx+dz*dz,t=den<1e-16?0:Math.Max(0,Math.Min(1,((x-(double)a.x)*dx+(z-(double)a.z)*dz)/den));
                    double xx=a.x+dx*t,zz=a.z+dz*t,d=Math.Sqrt((x-xx)*(x-xx)+(z-zz)*(z-zz));if(d<nearest){nearest=d;qx=xx;qz=zz;}
                }
                // Concrete supports a crest route. Its soil protection must not
                // extend beyond the face into the reservoir, even within the lane.
                if(Inside(f.core,qx,qz))continue;
                if(nearest<=road.halfWidth+.000001)return 0;
                double edge=nearest-road.halfWidth-.65;if(edge<=0)return 0;amount*=Smooth(edge/4);
            }
            return(float)amount;
        }
        public static float DryWeight(RoaSectorSurface.Profile p,float x,float z)
        {
            double amount=Weight(p,x,z);if(amount==0)return 0;
            var f=Get(p);double down=Distance(f.down,x,z);
            if(down>=5||down>=Distance(f.up,x,z))return 0;
            amount*=1-Smooth((down-4)/1);
            if(RoaSectorSurface.PhysicalEarthworkRoads(p)!=null)foreach(var road in RoaSectorSurface.PhysicalEarthworkRoads(p))if(road.type!="pipeline"&&road.halfWidth>0){
                var points=road.points?.Length>1?road.points:new[]{road.a,road.b};if(points[0]==null||points[1]==null)continue;
                double nearest=double.PositiveInfinity;for(int i=1;i<points.Length;i++)nearest=Math.Min(nearest,Segment(points[i-1].x,points[i-1].z,points[i].x,points[i].z,x,z));
                double edge=nearest-road.halfWidth-.65;if(edge<=0)return 0;if(edge<1)amount*=Smooth(edge);
            }
            if(p.placements!=null)foreach(var item in p.placements)if(!item.remove){
                double dx=x-(double)item.x,dz=z-(double)item.z,d=Math.Sqrt(dx*dx+dz*dz);
                if(d<=2)return 0;if(d<3)amount*=Smooth(d-2);
            }
            if(p.foundations!=null)foreach(var footing in p.foundations)if(!string.IsNullOrEmpty(footing.resourceObjectId)){
                double dx=Math.Max(0,Math.Abs(x-(double)footing.x)-footing.halfX),dz=Math.Max(0,Math.Abs(z-(double)footing.z)-footing.halfZ),d=Math.Sqrt(dx*dx+dz*dz);
                if(d<=.75)return 0;if(d<1.75)amount*=Smooth(d-.75);
            }
            return(float)amount;
        }
        static double Smooth(double t){t=Math.Max(0,Math.Min(1,t));return t*t*(3-2*t);}
        public static float ChannelWeight(RoaSectorSurface.Profile p,float x,float z,bool insideWater)
        {
            if(!insideWater||!Active(p))return 0;
            var f=Get(p);if(Inside(f.core,x,z))return 0;foreach(var bank in f.banks)if(Inside(bank,x,z))return 0;
            double nearest=double.PositiveInfinity,station=double.PositiveInfinity,travelled=0;bool beforeStart=false;
            for(int i=1;i<f.channel.Length;i++){
                var a=f.channel[i-1];var b=f.channel[i];double dx=(double)b.x-a.x,dz=(double)b.y-a.y,len=Math.Sqrt(dx*dx+dz*dz);if(len<=1e-8)continue;
                double raw=((x-(double)a.x)*dx+(z-(double)a.y)*dz)/(len*len),t=Math.Max(0,Math.Min(1,raw)),xx=x-a.x-dx*t,zz=z-a.y-dz*t,d=Math.Sqrt(xx*xx+zz*zz);
                if(d<nearest){nearest=d;station=travelled+t*len;beforeStart=i==1&&raw<0;}travelled+=len;
            }
            if(beforeStart||station>=42||nearest>=5.8)return 0;
            double amount=(1-Smooth((station-38)/4))*(1-Smooth((nearest-4.8)/1));
            if(RoaSectorSurface.PhysicalEarthworkRoads(p)!=null)foreach(var road in RoaSectorSurface.PhysicalEarthworkRoads(p))if(road.type!="pipeline"&&road.halfWidth>0){
                var points=road.points?.Length>1?road.points:new[]{road.a,road.b};if(points[0]==null||points[1]==null)continue;
                double d=double.PositiveInfinity;for(int i=1;i<points.Length;i++)d=Math.Min(d,Segment(points[i-1].x,points[i-1].z,points[i].x,points[i].z,x,z));
                double edge=d-road.halfWidth-.8;if(edge<=0)return 0;if(edge<1)amount*=Smooth(edge);
            }
            if(p.placements!=null)foreach(var item in p.placements)if(!item.remove){
                double dx=x-(double)item.x,dz=z-(double)item.z,d=Math.Sqrt(dx*dx+dz*dz);if(d<=2)return 0;if(d<3)amount*=Smooth(d-2);
            }
            if(p.foundations!=null)foreach(var footing in p.foundations)if(!string.IsNullOrEmpty(footing.resourceObjectId)){
                double dx=Math.Max(0,Math.Abs(x-(double)footing.x)-footing.halfX),dz=Math.Max(0,Math.Abs(z-(double)footing.z)-footing.halfZ),d=Math.Sqrt(dx*dx+dz*dz);
                if(d<=.75)return 0;if(d<1.75)amount*=Smooth(d-.75);
            }
            return(float)amount;
        }
        static double Segment(double ax,double az,double bx,double bz,double x,double z){double dx=bx-ax,dz=bz-az,den=dx*dx+dz*dz,t=den<1e-16?0:Math.Max(0,Math.Min(1,((x-ax)*dx+(z-az)*dz)/den));double xx=x-ax-dx*t,zz=z-az-dz*t;return Math.Sqrt(xx*xx+zz*zz);}
        static double Distance(Vector2[] line,double x,double z,bool closed=false){double value=double.PositiveInfinity;for(int i=closed?0:1;i<line.Length;i++){var a=line[(i+line.Length-1)%line.Length];var b=line[i];value=Math.Min(value,Segment(a.x,a.y,b.x,b.y,x,z));}return value;}
        public static float Apply(RoaSectorSurface.Profile p,float x,float z,float height)
        {
            if(!Active(p))return height;
            var water=RoaSectorSurface.WaterAt(p,x,z);
            if(!water.Inside){
                float dry=DryWeight(p,x,z);if(dry==0)return height;
                var f=Get(p);float metre=p.gain/160,ceilingTop=f.crest+metre;if(height>ceilingTop)return height;
                // The existing sill anchors the finite cut; water levels are unchanged.
                float ceilingBed=f.sill+.2f*metre;
                return Mathf.Min(height,ceilingBed+(ceilingTop-ceilingBed)*(1-dry));
            }
            float top=Get(p).crest+p.gain/160;if(height>top)return height;
            float weight=Weight(p,x,z),channel=ChannelWeight(p,x,z,true),result=height;
            if(weight>0){float bed=water.Height-.55f*p.gain/160;result=Mathf.Min(result,bed+(top-bed)*(1-weight));}
            if(channel>0){float bed=water.Height-4*p.gain/160;result=Mathf.Min(result,bed+(top-bed)*(1-channel));}
            return result;
        }
    }
}
