#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Fresh native acceptance of the saved municipal works and open gates.</summary>
    public static class RoaStvorInfrastructureProbe
    {
        const string Folder = "D:/FOnline-work-runtime/stvor-infrastructure/native";
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        internal static async Task LightingOnly(RoaGameBootstrap game, JObject report)
        {
            Directory.CreateDirectory(Folder);
            var world = UnityEngine.Object.FindFirstObjectByType<RoaWorldLighting>();
            var rig = game.CameraRig; var oldTarget = rig.Target; float distance = rig.Distance, maximum = rig.MaxDistance;
            float hour = world.FixedWorldHour; bool follow = world.FollowServerWorldHour;
            var focus = new GameObject("LightingOnlyEvidence");
            try
            {
                world.FixedWorldHour = 22; world.FollowServerWorldHour = false;
                typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(world, new object[] { true });
                await RoaStvorLightingEvidence.Capture(game, world, rig, focus, report, Folder);
                await NormalLighting(game, report);
            }
            finally
            {
                foreach (var circuit in UnityEngine.Object.FindObjectsByType<RoaStvorInfrastructureLighting>()) circuit.ReleaseProbe();
                world.FixedWorldHour = hour; world.FollowServerWorldHour = follow;
                typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(world, new object[] { true });
                rig.Target = oldTarget; rig.MaxDistance = maximum; rig.SetDistance(distance, false); rig.SnapToTarget();
                UnityEngine.Object.Destroy(focus);
                File.WriteAllText(Folder + "/lighting-report.json", report.ToString());
            }
        }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static Vector2 Xz(Vector3 p) => new Vector2(p.x, p.z);
        static Vector2 Gate(LocationDefinition location, LocationTransition gate)
        {
            var p = RoaCoords.TileToWorld(gate.Tx, gate.Tz, location.TileWidth, location.TileDepth);
            return Xz(p);
        }
        static Vector2 ApproachPoint(LocationDefinition location, Vector2 gate)
        {
            var point = gate - gate.normalized * 1.2f;
            if (location.CityZone)
            {
                // Serialized portal tiles can round their fractional centre by
                // one metre; the existing closed city perimeter stays at 76m.
                float x = location.WorldWidth * .5f - RoaWorldExitBoundary.ExitBandTileCount * RoaCoords.Tile - 1.2f;
                float z = location.WorldDepth * .5f - RoaWorldExitBoundary.ExitBandTileCount * RoaCoords.Tile - 1.2f;
                point = new Vector2(Mathf.Clamp(point.x, -x, x), Mathf.Clamp(point.y, -z, z));
            }
            return point;
        }
        static async Task Cross(RoaGameBootstrap game, LocationTransition gate)
        {
            var finished = new TaskCompletionSource<bool>();
            var data = new JObject { ["to"] = gate.To, ["entryKey"] = gate.EntryKey, ["name"] = gate.Label };
            typeof(RoaInteraction).GetMethod("SendLocationTransition", Private).Invoke(game.Interaction,
                new object[] { data, new Action<bool>(failed => finished.TrySetResult(!failed)) });
            Need(await Task.WhenAny(finished.Task, Task.Delay(90000)) == finished.Task && await finished.Task,
                "Native gate request rejected: " + gate.To + "; " + typeof(RoaInteraction).GetField("_status", Private).GetValue(game.Interaction));
            await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible && game.Loader.Current?.Id == gate.To, "Native destination did not open: " + gate.To, 120);
            await Task.Delay(300);
        }
        internal static async Task Audit(RoaGameBootstrap game, JObject report)
        {
            Directory.CreateDirectory(Folder);
            var gates = new JArray(); report["infrastructureGates"] = gates;
            var city = game.Loader.Current;
            Need(city.Id == "sluiceCity", "Infrastructure probe needs current Stvor scene");
            var profile = RoaSectorSurface.Find(city.Id);
            var definition = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations/sluiceCity.json"))));
            int poses = 0;
            foreach (var row in ((JArray)definition["objects"]).OfType<JObject>().Where(r => (r["tags"] as JArray)?.Values<string>().Contains("stvor-infrastructure") == true && r["urbanPlacement"]?.Value<bool?>("active") != false))
            {
                Need(game.Loader.TryGetObjectRoot(row.Value<string>("id"), out GameObject root), "Runtime infrastructure root missing: " + row["id"]);
                var p = row["position"]; var expected = new Vector3(p.Value<float>("x"), p.Value<float>("y"), p.Value<float>("z"));
                Need(Vector3.Distance(root.transform.position, expected) < .002f, "Runtime moved saved infrastructure pose: " + row["id"] + " actual=" + root.transform.position + " expected=" + expected);
                poses++;
            }
            report["unchangedRuntimeInfrastructurePoses"] = poses;
            if (report.Value<bool>("guardStructuresRepair")) await Photos(game, report);
            var spawn = new Vector2(definition["spawn"].Value<float>("x"), definition["spawn"].Value<float>("z"));
            var controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
            var body = controller.GetComponent<CharacterController>();
            var blueprint = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/kromka/stvor-infrastructure-layout.json"))));
            var pedestrian = new JArray(); report["infrastructurePedestrianWalks"] = pedestrian;
            const string acceptedWalks = "D:/FOnline-work-runtime/stvor-infrastructure/accepted-pedestrian-progress.json";
            bool retainPedestrian = !report.Value<bool>("guardStructuresRepair") && File.Exists(acceptedWalks);
            if (retainPedestrian)
            {
                var oldGeometry = JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-infrastructure/accepted-pedestrian-native-geometry.json"));
                var currentGeometry = JObject.Parse(File.ReadAllText("D:/FOnline-work-runtime/stvor-infrastructure/native-built.json"));
                Need(JToken.DeepEquals(oldGeometry, currentGeometry), "Pedestrian geometry or blueprint changed after accepted actual controller walks");
                var accepted = JObject.Parse(File.ReadAllText(acceptedWalks));
                pedestrian = (JArray)accepted["infrastructurePedestrianWalks"].DeepClone();
                Need(pedestrian.Count == 10 && pedestrian.All(w => w.Value<int>("outwardSteps") > 0 && w.Value<int>("returnSteps") > 0 && w.Value<int>("supportSamples") > 0), "Incomplete actual pedestrian walk evidence");
                report["infrastructurePedestrianWalks"] = pedestrian;
                report["retainedPedestrianEvidence"] = "Ten actual controller round trips; exact same native geometry, location and blueprint hashes; no affected edits.";
            }
            controller.enabled = false; body.enabled = false;
            try
            {
                if (report.Value<bool>("guardStructuresRepair"))
                {
                    var through = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, "warehouse-both-doorways", new List<Vector2> { new Vector2(25,45), new Vector2(51,45) });
                    report["warehouseThroughWalk"] = new JObject { ["outwardSteps"] = through.outwardSteps, ["returnSteps"] = through.returnSteps,
                        ["supportSamples"] = through.supportSamples, ["maxFootGap"] = through.maximumFootGap };
                    var access = new JArray(); report["guardTowerAccess"] = access;
                    var grid = new RoaCityInteractionProbe.AccessGrid(profile, city.WorldWidth, city.WorldDepth, spawn);
                    Need(game.Loader.TryGetObjectRoot("records", out GameObject records), "Relocated records stand missing");
                    var recordsPath = grid.Path(Xz(records.transform.TransformPoint(Vector3.forward * 1.8f)), 0, .05f);
                    var recordsWalk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, "records-plaza-approach", recordsPath);
                    report["recordsApproach"] = new JObject { ["outwardSteps"] = recordsWalk.outwardSteps, ["returnSteps"] = recordsWalk.returnSteps,
                        ["supportSamples"] = recordsWalk.supportSamples, ["maxFootGap"] = recordsWalk.maximumFootGap };
                    foreach (var spec in (JArray)blueprint["towers"])
                    {
                        string id = spec.Value<string>("id");
                        Need(game.Loader.TryGetObjectRoot(id, out GameObject tower), "Missing repaired tower " + id);
                        float accessDistance = id == "gate_tower_south_a" ? 2f : 2.1f;
                        var approach = Xz(tower.transform.TransformPoint(new Vector3(accessDistance, 0, 0)));
                        var path = grid.Path(approach, 0, .05f);
                        var walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, id + "/inward-ladder", path);
                        access.Add(new JObject { ["id"] = id, ["outwardSteps"] = walk.outwardSteps,
                            ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples });
                        File.WriteAllText(Folder + "/progress.json", report.ToString());
                    }
                }
                foreach (var route in retainPedestrian ? new JArray() : (JArray)blueprint["pedestrianRoutes"])
                {
                    // City edges are portal thresholds with closed stop meshes
                    // at +/-76m. Walk to the same 1.2m approach used by Cross,
                    // never spawn a test capsule inside that stop mesh.
                    const float portalApproach = 74.8f;
                    var legs = route["segments"] as JArray ?? new JArray(new JObject { ["id"] = route["id"], ["points"] = route["points"].DeepClone() });
                    var links = route["crossingLinks"] as JArray ?? new JArray();
                    var evidence = new JArray(); int outward = 0, returning = 0, support = 0; float gap = 0;
                    foreach (var leg in legs.Concat(links))
                    {
                        var points = ((JArray)leg["points"]).Select(p => new Vector2(Mathf.Clamp(p.Value<float>("x"), -portalApproach, portalApproach), Mathf.Clamp(p.Value<float>("z"), -portalApproach, portalApproach))).ToList();
                        var walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, leg.Value<string>("id"), points);
                        outward += walk.outwardSteps; returning += walk.returnSteps; support += walk.supportSamples; gap = Mathf.Max(gap, walk.maximumFootGap);
                        evidence.Add(new JObject { ["id"] = leg["id"], ["surface"] = leg["surface"] ?? route["surface"] ?? "ground-pavement", ["outwardSteps"] = walk.outwardSteps,
                            ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples, ["maxFootGap"] = walk.maximumFootGap });
                    }
                    pedestrian.Add(new JObject { ["id"] = route["id"], ["outwardSteps"] = outward, ["returnSteps"] = returning,
                        ["supportSamples"] = support, ["maxFootGap"] = gap, ["independentLegs"] = evidence,
                        ["portalThresholdInsetMeters"] = 1.2f });
                    File.WriteAllText(Folder + "/progress.json", report.ToString());
                }
            }
            finally { body.enabled = true; controller.enabled = true; }
            bool interactionEnabled = game.Interaction.enabled;
            game.Interaction.enabled = false;
            try
            {
                foreach (var gate in city.Transitions.Where(t => !string.IsNullOrEmpty(t.To) && t.To != "globalMap").ToArray())
                {
                    controller = game.PlayerView.GetComponentInParent<RoaPlayerController>();
                    body = controller.GetComponent<CharacterController>();
                    var at = Gate(city, gate);
                    var endpoint = ApproachPoint(city, at);
                    controller.enabled = false; body.enabled = false;
                    RoaCityInteractionProbe.WalkEvidence walk;
                    try
                    {
                        var grid = new RoaCityInteractionProbe.AccessGrid(profile, 160, 160, spawn);
                        var path = grid.Path(endpoint, 0f, .05f);
                        walk = await RoaCityInteractionProbe.WalkRoundTripAsync(profile, "infrastructure-gate-" + gate.To, path);
                    }
                    finally { body.enabled = true; controller.enabled = true; }
                    var inside = at - at.normalized * 7f;
                    RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", inside.x), ("z", inside.y)), "Gate staging");
                    await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible && game.Loader.Current?.Id == "sluiceCity", "Gate staging failed");
                    await Task.Delay(300);
                    await RoaStvorPopulationProbe.Approach(game, endpoint);
                    await Cross(game, gate);
                    var destination = game.Loader.Current;
                    var reverse = destination.Transitions.Where(t => t.To == "sluiceCity")
                        .OrderBy(t => Vector2.Distance(Gate(destination, t), Xz(controller.transform.position))).FirstOrDefault();
                    Need(reverse != null, "No authored reverse gate from " + gate.To);
                    var back = Gate(destination, reverse);
                    var backEndpoint = ApproachPoint(destination, back);
                    await RoaStvorPopulationProbe.Approach(game, backEndpoint);
                    await Cross(game, reverse);
                    gates.Add(new JObject { ["to"] = gate.To, ["outwardSteps"] = walk.outwardSteps,
                        ["returnSteps"] = walk.returnSteps, ["supportSamples"] = walk.supportSamples,
                        ["maxFootGap"] = walk.maximumFootGap, ["nativeTransitions"] = "outward-and-return-PASS" });
                    File.WriteAllText(Folder + "/progress.json", report.ToString());
                }
                Need(gates.Count == 4, "Four bidirectional Stvor gates required");
                await NormalLighting(game, report);
                int expectedVisuals = report.Value<bool>("guardStructuresRepair") ? 52 : 40;
                if ((report["infrastructureVisuals"] as JArray)?.Count != expectedVisuals) await Photos(game, report);
                int keptVisible = 0;
                foreach (var row in definition["objects"].OfType<JObject>().Where(r => (r["tags"] as JArray)?.Values<string>().Contains("keep-visible-surface") == true))
                {
                    Need(game.Loader.TryGetObjectRoot(row.Value<string>("id"), out GameObject pavement), "Missing pavement " + row["id"]);
                    foreach (var renderer in pavement.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        Need(!RoaRoofCutaway.IsEnvironmentCandidate(renderer, game.Loader.CurrentGroundRenderer), "Pavement registered as an obstruction: " + row["id"]);
                        Need(!renderer.sharedMaterials.Any(m => m != null && m.name.Contains("(roof cutaway)")), "Pavement material faded during native camera views: " + row["id"]);
                        keptVisible++;
                    }
                }
                report["pavementRenderersKeptVisible"] = keptVisible;
                Need(report["lightingValidationError"] == null, report.Value<string>("lightingValidationError"));
                File.WriteAllText(Folder + "/report.json", report.ToString());
            }
            finally { game.Interaction.enabled = interactionEnabled; }
        }
        static async Task NormalLighting(RoaGameBootstrap game, JObject report)
        {
            var world = UnityEngine.Object.FindFirstObjectByType<RoaWorldLighting>();
            var circuit = UnityEngine.Object.FindFirstObjectByType<RoaStvorInfrastructureLighting>();
            Need(world != null && circuit != null && world.LocalWorldActive, "Normal local lighting circuit missing");
            float hour = world.FixedWorldHour; bool follow = world.FollowServerWorldHour;
            var samples = new JArray(); report["normalLighting"] = samples;
            try
            {
                circuit.ReleaseProbe(); world.FollowServerWorldHour = false;
                foreach (float value in new[] { 14f, 22f, 14f })
                {
                    world.FixedWorldHour = value;
                    typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(world, new object[] { true });
                    await Task.Delay(650);
                    Need(!UnityEngine.Object.FindObjectsByType<Light>().Any(l => l.gameObject.scene.name == "sluiceCity" && l.name == "Sun_AUTHORED" && l.enabled),
                        "Authoring preview sun is leaking into the runtime city");
                    Need(value == 22f ? circuit.ActiveLightCount > 0 && circuit.ActiveLightCount <= 6 : circuit.ActiveLightCount == 0,
                        "Normal runtime clock failed to switch municipal lights at " + value);
                    var active = circuit.GetComponentsInChildren<Light>(true).Where(l => l.enabled).ToArray();
                    Need(active.All(l => l.intensity > 0f && l.shadows == LightShadows.None), "Invalid normal runtime lamp power");
                    samples.Add(new JObject { ["hour"] = value, ["activeLights"] = circuit.ActiveLightCount, ["path"] = "ordinary-Update-no-probe-override" });
                }
                world.FixedWorldHour = 22f;
                typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(world, new object[] { true });
                world.SetLocalWorldActive(false); await Task.Delay(650);
                Need(circuit.ActiveLightCount == 0, "Municipal lights remain active while local world is hidden");
                samples.Add(new JObject { ["localWorldActive"] = false, ["activeLights"] = 0 });
            }
            finally
            {
                world.FixedWorldHour = hour; world.FollowServerWorldHour = follow; world.SetLocalWorldActive(true);
                typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(world, new object[] { true });
            }
        }
        internal static async Task Photos(RoaGameBootstrap game, JObject report)
        {
            Directory.CreateDirectory(Folder);
            var lighting = UnityEngine.Object.FindFirstObjectByType<RoaWorldLighting>();
            Need(lighting != null, "World clock missing");
            float oldHour = lighting.FixedWorldHour; bool oldFollow = lighting.FollowServerWorldHour;
            var rig = game.CameraRig; var oldTarget = rig.Target; float oldDistance = rig.Distance, oldMax = rig.MaxDistance, oldYaw = rig.YawDeg;
            bool oldInteraction = game.Interaction.enabled; game.Interaction.enabled = false;
            var focus = new GameObject("InfrastructureAcceptanceFocus");
            var photos = new JArray(); report["infrastructureVisuals"] = photos;
            try
            {
                lighting.FollowServerWorldHour = false;
                foreach (bool night in new[] { false, true })
                {
                    lighting.FixedWorldHour = night ? 22f : 14f;
                    typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(lighting, new object[] { true });
                    var shots = new[] { ("north", 6f, 70f, 21f), ("south", 4f, -69f, 21f),
                        ("west", -69f, 0f, 21f), ("east", 69f, 2f, 21f), ("power-yard", -61f, 23f, 21f),
                        ("administration", -22f, 37f, 21f), ("warehouse", 38f, 45f, 21f),
                        ("wall-detail", -40f, 75f, 19f), ("tower-detail", 17f, 72f, 23f), ("city", 0f, 0f, 135f) }
                        .Select(s => (name:s.Item1, x:s.Item2, z:s.Item3, distance:s.Item4, yaw:45f, rise:s.Item1=="tower-detail"?3.3f:0f)).ToArray();
                    if (report.Value<bool>("guardStructuresRepair")) shots = new[] {
                        ("guard-north-inner",17f,72f,22f,25f,3f), ("guard-north-outer",17f,72f,22f,205f,3f),
                        ("guard-west-inner",-72.8f,-10f,22f,295f,3f), ("guard-west-outer",-72.8f,-10f,22f,115f,3f),
                        ("checkpoint-front",19f,68f,15f,65f,1.2f), ("checkpoint-rear",19f,68f,15f,245f,1.2f),
                        ("powerhouse-front",-63f,23f,16f,245f,1.4f), ("powerhouse-rear",-63f,23f,16f,65f,1.4f),
                        ("warehouse-interior",38f,45f,27f,45f,0f), ("warehouse-reverse",38f,45f,27f,225f,0f),
                        ("streetlamp-mount",15.5f,67f,15f,115f,4.8f),
                        ("plaza-clearance",-10f,49f,34f,45f,0f),
                        ("city",0f,0f,135f,45f,0f) };
                    foreach (var shot in shots)
                    {
                        float standZ = shot.name.StartsWith("guard-north") || shot.name == "wall-detail" || shot.name == "tower-detail" ? 69f : shot.z;
                        RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", shot.Item2), ("z", standZ)), "Infrastructure photo viewpoint");
                        await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible && game.Loader.Current?.Id == "sluiceCity", "Infrastructure viewpoint failed");
                        await Task.Delay(250);
                        focus.transform.position = new Vector3(shot.x, RoaZoneReliefProjection.GroundHeightAt(shot.x, shot.z) + shot.rise, shot.z);
                        rig.YawDeg = shot.yaw;
                        rig.Target = focus.transform; rig.MaxDistance = Mathf.Max(oldMax, shot.distance); rig.SetDistance(shot.distance, false); rig.SnapToTarget();
                        foreach (bool mobile in new[] { false, true })
                        {
                            var circuit = UnityEngine.Object.FindFirstObjectByType<RoaStvorInfrastructureLighting>();
                            Need(circuit != null && circuit.FixtureCount > 0, "Saved lighting circuit missing");
                            circuit.ApplyForProbe(night ? 1f : 0f, mobile, focus.transform.position);
                            Need(circuit.ActiveLightCount <= (mobile ? 3 : 6) && (night || circuit.ActiveLightCount == 0), "Lighting budget violated");
                            if (night && shot.Item1 != "city") Need(circuit.ActiveLightCount > 0, "No nearby powered fixtures at " + shot.Item1);
                            string name = shot.Item1 + (night ? "-night" : "-day") + (mobile ? "-mobile.png" : "-desktop.png");
                            await RoaStvorPopulationProbe.Capture(game, mobile ? 1280 : 1920, mobile ? 720 : 1080, name, mobile, Folder);
                            photos.Add(new JObject { ["file"] = name, ["hour"] = lighting.WorldHour, ["realtimeLights"] = circuit.ActiveLightCount, ["fixtureCount"] = circuit.FixtureCount });
                        }
                        File.WriteAllText(Folder + "/progress.json", report.ToString());
                    }
                }
                try { await RoaStvorLightingEvidence.Capture(game, lighting, rig, focus, report, Folder); }
                catch (InvalidOperationException error) when (error.Message.StartsWith("Municipal point lights produced", StringComparison.Ordinal))
                {
                    // Preserve independent movement/transition evidence before
                    // returning this genuine lighting failure to the caller.
                    report["lightingValidationError"] = error.Message;
                    File.WriteAllText(Folder + "/progress.json", report.ToString());
                }
            }
            finally
            {
                foreach (var circuit in UnityEngine.Object.FindObjectsByType<RoaStvorInfrastructureLighting>()) circuit.ReleaseProbe();
                lighting.FixedWorldHour = oldHour; lighting.FollowServerWorldHour = oldFollow;
                typeof(RoaWorldLighting).GetMethod("ApplyCurrentHour", Private).Invoke(lighting, new object[] { true });
                rig.Target = oldTarget; rig.YawDeg = oldYaw; rig.MaxDistance = oldMax; rig.SetDistance(oldDistance, false); rig.SnapToTarget();
                game.Interaction.enabled = oldInteraction;
                UnityEngine.Object.Destroy(focus);
            }
        }
    }
}
#endif
