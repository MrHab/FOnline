#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorWarehouseParking
    {
        static List<Vector2> Route(params Vector2[] corners) => corners.ToList();
        internal static async Task CheckRuntime(RoaGameBootstrap game, JObject report)
        {
            var actual = Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(s => s.LocationId == "sluiceCity");
            Need(actual != null, "Saved Stvor not loaded");
            var body = game.PlayerView.GetComponentInParent<RoaPlayerController>(); var controller = body.GetComponent<CharacterController>();
            bool enabled = body.enabled, colliding = controller.enabled; var walks = new JArray(); report["walks"] = walks;
            try
            {
                body.enabled = false; controller.enabled = false; var profile = RoaSectorSurface.Find("sluiceCity");
                var routes = new[] {
                    (id:"driveway", points:Route(new Vector2(15,31.8f),new Vector2(38,31.8f))),
                    (id:"truck-east-and-warehouse-door", points:Route(new Vector2(38,31.8f),new Vector2(51.9f,31.8f),new Vector2(54,38.5f),new Vector2(54,45),new Vector2(45,45))),
                    (id:"warehouse-west-door", points:Route(new Vector2(24,36),new Vector2(24,45),new Vector2(31,45))),
                    (id:"northern-unloading-access", points:Route(new Vector2(54,45),new Vector2(54,55.2f),new Vector2(39,55.2f),new Vector2(39,60))) };
                foreach (var route in routes)
                {
                    var result = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, route.id, route.points);
                    var entry = JObject.FromObject(new { result.outwardSteps, result.returnSteps, result.supportSamples, result.maximumFootGap, result.maximumVerticalFootGap, result.maximumUpwardStep }); entry["id"] = route.id;
                    entry["outward"] = V(result.outward); entry["returned"] = V(result.returned);
                    entry["route"] = new JArray(route.points.Select(v => new JObject { ["x"] = v.x, ["z"] = v.y })); walks.Add(entry);
                    File.WriteAllText(Work + "/runtime-progress.json", report.ToString());
                }
            }
            finally { body.enabled = enabled; controller.enabled = colliding; }

            var ground = actual.GroundRenderer.GetComponent<MeshFilter>(); var native = actual.GetComponentInChildren<RoaWarehouseParkingSource>(true);
            var originalMesh = native.OriginalMeshes[Array.IndexOf(native.Targets, ground)];
            var height = new RoaMeshSurfaceHeight(originalMesh.vertices.Select(ground.transform.TransformPoint).ToArray(), originalMesh.triangles);
            float Original(float x, float z) { Need(height.TryHeight(x, z, out float y), "Missing source soil"); return y; }
            var plan = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/stvor-warehouse-parking.json"))));
            report["nativeGeometry"] = Validate(actual, plan, Original);
            var stage = await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", 38), ("z", 31.8f)); RoaStvorPopulationProbe.Ok(stage, "Parking photo stage");
            await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible, "Parking stage did not finish", 60);
            var photos = new JArray(); report["photos"] = photos;
            foreach (var p in new[] { (name:"parking-overview",x:38f,z:37f,distance:30f,yaw:25f,pitch:58f), (name:"parking-entry",x:24f,z:31.8f,distance:24f,yaw:25f,pitch:42f), (name:"parking-cargo",x:39f,z:57f,distance:24f,yaw:160f,pitch:50f) })
            {
                var rig = game.CameraRig; var previous = rig.Target; float distance = rig.Distance, yaw = rig.YawDeg, pitch = rig.PitchDeg; var focus = new GameObject("Warehouse parking photo focus");
                try
                {
                    focus.transform.position = new Vector3(p.x, RoaZoneReliefProjection.GroundHeightAt(p.x, p.z) + .6f, p.z);
                    rig.Target = focus.transform; rig.YawDeg = p.yaw; rig.PitchDeg = p.pitch; rig.SetDistance(p.distance, false); rig.SnapToTarget(); await Task.Delay(250);
                    foreach (bool mobile in new[] { false, true })
                    {
                        string file = p.name + (mobile ? "-mobile.png" : "-desktop.png"); await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, file, mobile, Work); photos.Add(file);
                    }
                }
                finally { rig.Target = previous; rig.YawDeg = yaw; rig.PitchDeg = pitch; rig.SetDistance(distance, false); rig.SnapToTarget(); Object.Destroy(focus); }
            }
            Debug.Log("[WAREHOUSE PARKING] Runtime geometry, four actual CharacterController round trips and desktop/mobile photos passed");
        }
    }
}
#endif
