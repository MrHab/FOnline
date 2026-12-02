#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressingProbe
    {
        static async Task CheckFunctionalPlacement(RoaGameBootstrap game,JObject report)
        {
            if(report.Value<bool?>("functionalPlacementAccepted")==true)
            {
                var existing=(JArray)report["photos"];
                if(!existing.OfType<JObject>().Any(p=>p.Value<string>("file")=="clinic-water-detail-desktop.png"))
                {
                    var endpoint=report["functionalPlacementWalks"].OfType<JObject>().Single(w=>w.Value<string>("id")=="clinic-water")["endpoint"];
                    await Stage(game,new Vector2(endpoint.Value<float>("x"),endpoint.Value<float>("z")));
                    await Photo(game,"clinic-water-detail",new JObject{{"x",-17.05},{"z",26.1},{"y",1.7},{"distance",2.2},{"minimumDistance",.2},{"yaw",90},{"pitch",10}},existing);
                    report["clinicDetailCameraInsideRoom"]=true;Save(report);
                }
                if(report["nightLightingDiagnostics"]==null)await CheckNightFixtures(game,report);
                return;
            }
            var controller=game.PlayerView.GetComponentInParent<RoaPlayerController>();var body=controller.GetComponent<CharacterController>();
            bool oldController=controller.enabled,oldBody=body.enabled;var profile=RoaSectorSurface.Find("sluiceCity");
            if(!(report["functionalPlacementWalks"] is JArray))report["functionalPlacementWalks"]=new JArray();
            var walks=(JArray)report["functionalPlacementWalks"];
            try
            {
                controller.enabled=false;body.enabled=false;
                foreach(var p in new[]{(id:"townhall-water",start:new Vector2(-11,40),end:new Vector2(-25.6f,41.3f)),
                    (id:"clinic-water",start:new Vector2(-12,28.75f),end:new Vector2(-18.05f,26.55f)),
                    (id:"powerhouse",start:new Vector2(-60,23),end:new Vector2(-60.8f,23))})
                {
                    if(walks.OfType<JObject>().Any(w=>w.Value<string>("id")==p.id && w["endpoint"]!=null))continue;
                    var grid=new RoaCityInteractionProbe.AccessGrid(profile,160,160,p.start);
                    var path=p.id=="powerhouse"?grid.Path(p.end,0,.04f):CoolerApproach(game,grid,p.id);
                    var walk=await RoaCityInteractionProbe.WalkRoundTripAsync(profile,p.id,path);
                    foreach(var old in walks.OfType<JObject>().Where(w=>w.Value<string>("id")==p.id).ToArray())old.Remove();
                    var end=path[path.Count-1];
                    walks.Add(new JObject{{"id",p.id},{"accessType",p.id=="powerhouse"?"external-service-door":"interior-cooler-front"},{"endpoint",new JObject{{"x",end.x},{"z",end.y}}},{"outwardSteps",walk.outwardSteps},{"returnSteps",walk.returnSteps}});
                    Save(report);
                }
            }
            finally{controller.enabled=oldController;body.enabled=oldBody;}
            var photos=(JArray)report["photos"];
            foreach(var p in new[]{(id:"townhall-water",x:-25.6f,z:42.3f,y:1.5f,distance:12f,stage:new Vector2(-25.6f,41.3f)),
                (id:"clinic-water",x:-17.05f,z:26.1f,y:1.55f,distance:10f,stage:new Vector2(-18.05f,26.55f)),
                (id:"powerhouse",x:-63.3f,z:23f,y:1.2f,distance:12f,stage:new Vector2(-60.8f,23))})
            {
                var reached=walks.OfType<JObject>().Single(w=>w.Value<string>("id")==p.id)["endpoint"];
                await Stage(game,new Vector2(reached.Value<float>("x"),reached.Value<float>("z")));
                await Photo(game,p.id,new JObject{{"x",p.x},{"z",p.z},{"y",p.y},{"distance",p.distance},{"yaw",-65},{"pitch",55}},photos);
            }
            var lighting=Object.FindFirstObjectByType<RoaWorldLighting>();
            Need(lighting!=null,"No actual world lighting for street-lamp check");
            bool oldClock=lighting.FollowServerWorldHour;float oldHour=lighting.FixedWorldHour;
            try
            {
                lighting.FollowServerWorldHour=false;lighting.FixedWorldHour=0;
                await Stage(game,new Vector2(-11,40));await Task.Delay(500);
                await Photo(game,"street-lighting-night",new JObject{{"x",-9},{"z",32},{"distance",55},{"yaw",-25},{"pitch",55}},photos);
                Need(lighting.CurrentSample.Night>.8f,"Street-lighting photo was not rendered at night");
            }
            finally{lighting.FollowServerWorldHour=oldClock;lighting.FixedWorldHour=oldHour;}
            report["functionalPlacementAccepted"]=true;Save(report);
        }
        static async Task CheckNightFixtures(RoaGameBootstrap game,JObject report)
        {
            await Stage(game,new Vector2(-11,40));
            var lighting=game.Lighting;bool oldClock=lighting.FollowServerWorldHour;float oldHour=lighting.FixedWorldHour;
            try
            {
                lighting.FollowServerWorldHour=false;lighting.FixedWorldHour=0;
                await RoaStvorPopulationProbe.Wait(()=>lighting.LocalWorldActive&&lighting.CurrentSample.Night>.8f,"Actual local night lighting did not activate");
                await Task.Delay(600);
                var circuits=Object.FindObjectsByType<RoaStvorInfrastructureLighting>(FindObjectsSortMode.None);
                Need(circuits.Length==1,"Expected one loaded municipal circuit");var circuit=circuits[0];
                var normal=new JObject{{"fixtureCount",circuit.FixtureCount},{"activeCount",circuit.ActiveLightCount},{"enabled",circuit.enabled},{"localWorldActive",lighting.LocalWorldActive},{"night",lighting.CurrentSample.Night}};
                report["nightLightingDiagnostics"]=normal;Save(report);
                Need(circuit.ActiveLightCount>0,"Municipal circuit has no active lights at actual local night");
                await Photo(game,"street-lighting-night-close",new JObject{{"x",-12},{"z",36},{"distance",24},{"yaw",-25},{"pitch",55}},(JArray)report["photos"]);
            }
            finally{lighting.FollowServerWorldHour=oldClock;lighting.FixedWorldHour=oldHour;}
        }
        static List<Vector2> CoolerApproach(RoaGameBootstrap game,RoaCityInteractionProbe.AccessGrid grid,string id)
        {
            string coolerId=id=="townhall-water"?"stvor_dress_water_staff_cooler":"stvor_dress_clinic_water";
            string roomId=id=="townhall-water"?"stvor_townhall":"stvor_clinic";
            Need(game.Loader.TryGetObjectRoot(coolerId,out var cooler)&&game.Loader.TryGetObjectRoot(roomId,out _),"Cooler/room missing");
            game.Loader.TryGetObjectRoot(roomId,out var room);
            var floor=room.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name=="GroundedPlinth"&&f.GetComponent<RoaAuthoredWalkFloor>()!=null);
            var bounds=floor.sharedMesh.bounds;
            Vector2 centre=new Vector2(cooler.transform.position.x,cooler.transform.position.z);
            Vector2 front=new Vector2(cooler.transform.forward.x,cooler.transform.forward.z);
            foreach(float radius in new[]{.9f,1.1f,1.3f})for(int n=0;n<24;n++)
            {
                float angle=n*Mathf.PI/12;Vector2 d=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                if(Vector2.Dot(d,front)<.25f)continue;
                Vector2 q=centre+d*radius;Vector3 local=floor.transform.InverseTransformPoint(new Vector3(q.x,floor.transform.position.y,q.y));
                if(local.x<bounds.min.x+.35f||local.x>bounds.max.x-.35f||local.z<bounds.min.z+.35f||local.z>bounds.max.z-.35f||!grid.Open(q))continue;
                try{return grid.Path(q,0,.04f);}catch(InvalidOperationException){}
            }
            throw new InvalidOperationException("No reachable interior approach on front side of "+coolerId);
        }
    }
}
#endif
