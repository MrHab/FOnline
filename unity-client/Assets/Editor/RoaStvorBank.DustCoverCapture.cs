#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        // Opt-in, isolated native presentation witnesses. Never edits a saved scene,
        // collision, player save, or the accepted full atmosphere/bank reports.
        static async Task StreetDustCoverReview(RoaGameBootstrap game)
        {
            bool diagnostic = Environment.GetEnvironmentVariable("ROA_STREET_DUST_COVER_DIAGNOSTIC") == "1";
            string folder = "Logs/StvorAtmosphere/dust-cover-" + (diagnostic ? "before-" : "after-") + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            var rows = new JArray();
            var report = new JObject { ["status"] = "RUNNING", ["diagnosticOldSource"] = diagnostic,
                ["scope"] = "Actual native particles at synthetic stationary presentation poses; not authoritative movement, hardware input, mobile device, WebGL or performance acceptance",
                ["staticCoverScope"] = "Five civic body bounds plus compact merged bodies of four checkpoints excluding walk-floor approaches, and GuardCanopy meshes of eight towers; grounded checkpoint witness searched across all four eaves of all four actual merged roofs",
                ["coverageLimit"] = "Does not certify all residential or dynamic production roofs. Plot buildings can change without reloading the city; this fixed static cache/probe does not cover their refresh lifecycle",
                ["cases"] = rows };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var lighting = game.Lighting;
            var atmosphere = lighting.GetComponent<RoaStvorStreetAtmosphere>();
            Need(atmosphere != null && game.Loader.Current?.Id == "sluiceCity", "Normal Stvor runtime required");
            Need(Time.timeScale > 0, "Real particle simulation is paused");
            bool correctedSource = typeof(RoaStvorStreetAtmosphere).GetMethod("DustOpticallyClear", flags) != null;
            Need(correctedSource != diagnostic, "Diagnostic mode requires the old source; acceptance mode requires the optical fix");
            var weather = game.GetComponent<RoaWeather>();
            var radiation = game.GetComponent<RoaRadiationStorm>();
            var player = game.Interaction.Player;
            var body = player.GetComponent<CharacterController>();
            var rig = game.CameraRig;
            var camera = rig.GetComponent<Camera>();
            var canvases = Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c => c.isRootCanvas).ToArray();
            var canvasStates = canvases.Select(c => c.enabled).ToArray();
            bool oldWeather = weather.enabled, oldRadiation = radiation.enabled, oldClock = lighting.FollowServerWorldHour;
            bool oldPresentation = lighting.StreetPresentationEnabled, oldAtmosphere = atmosphere.enabled, oldBudget = atmosphere.ForceMobileBudget;
            bool oldPlayer = player.enabled, oldBody = body.enabled, oldRig = rig.enabled;
            float oldHour = lighting.FixedWorldHour, oldCloud = lighting.WeatherCloud, oldRain = lighting.WeatherRain;
            float oldWet = lighting.GroundWetness, oldPuddles = lighting.GroundPuddles, oldMud = lighting.GroundMud, oldStorm = lighting.WeatherStorm;
            var flashField = typeof(RoaWorldLighting).GetField("_weatherFlash", flags);
            var lightningField = typeof(RoaWorldLighting).GetField("_lightningFlash", flags);
            Need(flashField != null && lightningField != null, "Weather restoration fields changed");
            float oldFlash = (float)flashField.GetValue(lighting), oldLightning = (float)lightningField.GetValue(lighting);
            Vector3 oldPlayerPosition = player.transform.position, oldCameraPosition = camera.transform.position;
            Quaternion oldPlayerRotation = player.transform.rotation, oldCameraRotation = camera.transform.rotation;
            float oldFov = camera.fieldOfView;
            int oldQuality = QualitySettings.GetQualityLevel();
            var half = new Vector3(2.4f, 1.15f, 2.2f);
            var offset = new Vector3(-3, 2.4f, 2);
            try
            {
                weather.enabled = false; radiation.enabled = false; atmosphere.enabled = false;
                player.enabled = false; body.enabled = false; rig.enabled = false;
                foreach (var canvas in canvases) canvas.enabled = false;
                lighting.FollowServerWorldHour = false; lighting.FixedWorldHour = 16.2f; lighting.StreetPresentationEnabled = true;
                lighting.SetRain(0, 0, 0); lighting.SetWeather(0, 0); lighting.SetLightningFlash(0);
                lighting.RefreshStreetPresentation(); lighting.RefreshWeather(); atmosphere.Refresh();
                Need(RoaStvorStreetAtmosphere.SunVisibility(lighting.CurrentSample.Daylight, lighting.WeatherCloud, lighting.WeatherRain, lighting.WeatherStorm) > .1f,
                    "Sunny dust emission precondition failed");
                Need(game.Loader.TryGetObjectRoot("stvor_townhall", out var hall), "Townhall absent");
                var roofs = hall.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "CivicRoof" && r.bounds.size.x > 1 && r.bounds.size.z > 1).ToArray();
                Need(roofs.Length > 0, "No actual broad civic roof renderer");
                Need(roofs.All(r => !r.GetComponents<Collider>().Any(c => c.enabled && !c.isTrigger)), "Expected collider-free civic roof renderers");
                Bounds roof = roofs[0].bounds; foreach (var r in roofs.Skip(1)) roof.Encapsulate(r.bounds);
                var opticalBodies = new List<Bounds>();
                foreach (string id in new[] { "stvor_bank_entrance", "stvor_townhall", "stvor_clinic", "stvor_warehouse", "stvor_infra_powerhouse" })
                {
                    if (!game.Loader.TryGetObjectRoot(id, out var root)) continue;
                    var renderers = root.GetComponentsInChildren<MeshRenderer>().Where(r => r.bounds.size.x >= 1 && r.bounds.size.z >= 1).ToArray();
                    if (renderers.Length == 0) continue;
                    Bounds bounds = renderers[0].bounds; foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                    opticalBodies.Add(bounds);
                }
                // Independent loaded-scene inventory; never read the product's private dust cache.
                var extraCovers = new List<Bounds>();
                var coverRows = new JArray();
                report["additionalStaticCovers"] = coverRows;
                var checkpointRoofs = new Dictionary<string, Bounds>();
                foreach (string id in new[] {
                    "stvor_infra_checkpoint_north", "stvor_infra_checkpoint_south", "stvor_infra_checkpoint_east", "stvor_infra_checkpoint_west",
                    "gate_tower_north_a", "gate_tower_north_b", "gate_tower_south_a", "gate_tower_south_b",
                    "gate_tower_east_a", "gate_tower_east_b", "gate_tower_west_a", "gate_tower_west_b" })
                {
                    Need(game.Loader.TryGetObjectRoot(id, out var coverRoot), "Authored cover root absent: " + id);
                    bool checkpointRoot = id.StartsWith("stvor_infra_checkpoint_", StringComparison.Ordinal);
                    var coverMeshes = coverRoot.GetComponentsInChildren<MeshRenderer>().Where(r => r.bounds.size.x >= 1 && r.bounds.size.z >= 1)
                        .Where(r => checkpointRoot ? r.name.StartsWith("Infrastructure ", StringComparison.Ordinal) && r.GetComponent<RoaAuthoredWalkFloor>() == null : r.name == "GuardCanopy").ToArray();
                    Need(coverMeshes.Length > 0 && (checkpointRoot || coverMeshes.Length == 1), "Expected actual authored cover meshes: " + id);
                    Need(coverMeshes.All(r => !r.GetComponents<Collider>().Any(c => c.enabled && !c.isTrigger)), "Expected collider-free visual meshes: " + id);
                    Bounds cover = coverMeshes[0].bounds;
                    foreach (var r in coverMeshes.Skip(1)) cover.Encapsulate(r.bounds);
                    extraCovers.Add(cover);
                    var coverRow = new JObject { ["root"] = id, ["meshes"] = new JArray(coverMeshes.Select(r => r.name)),
                        ["center"] = V(cover.center), ["size"] = V(cover.size), ["visualMeshColliderCount"] = 0,
                        ["walkFloorApproachesExcluded"] = checkpointRoot };
                    coverRows.Add(coverRow);
                    if (checkpointRoot)
                    {
                        // Builder.Box leaves Service roof as a Transform marker, merging geometry
                        // by material. Reconstruct its upper bevel/top from the real mesh vertices.
                        var marker = coverRoot.transform.Find("Service roof");
                        Need(marker != null && marker.GetComponent<Renderer>() == null, "Expected merged roof marker: " + id);
                        Need(!marker.GetComponents<Collider>().Any(c => c.enabled && !c.isTrigger), "Roof marker unexpectedly collides: " + id);
                        var roofVertices = new List<Vector3>();
                        float markerY = coverRoot.transform.InverseTransformPoint(marker.position).y;
                        foreach (var r in coverMeshes)
                        {
                            var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
                            Need(mesh != null && mesh.isReadable, "Actual merged roof vertices unavailable: " + id + "/" + r.name);
                            foreach (var vertex in mesh.vertices)
                            {
                                Vector3 world = r.transform.TransformPoint(vertex);
                                float y = coverRoot.transform.InverseTransformPoint(world).y - markerY;
                                // Authored slab is .16 m thick, bevel .035 m. This band
                                // includes full X/Z eave extents, excluding the lower gutter.
                                if (y >= .039f && y <= .081f) roofVertices.Add(world);
                            }
                        }
                        Need(roofVertices.Count >= 12, "No actual merged upper roof geometry: " + id);
                        Bounds actualRoof = new Bounds(roofVertices[0], Vector3.zero);
                        foreach (var vertex in roofVertices.Skip(1)) actualRoof.Encapsulate(vertex);
                        Need(actualRoof.size.x > 1 && actualRoof.size.z > 1, "Merged roof vertex footprint too small: " + id);
                        coverRow["roofWitness"] = new JObject { ["marker"] = "Service roof", ["vertices"] = roofVertices.Count,
                            ["center"] = V(actualRoof.center), ["size"] = V(actualRoof.size),
                            ["source"] = "Actual loaded merged mesh upper slab/bevel vertices; no product cache or synthetic roof bounds" };
                        checkpointRoofs.Add(id, actualRoof);
                    }
                }
                Need(extraCovers.Count == 12 && checkpointRoofs.Count == 4, "Incomplete authored infrastructure cover inventory");
                report["roof"] = new JObject { ["center"] = V(roof.center), ["size"] = V(roof.size),
                    ["renderers"] = new JArray(roofs.Select(r => r.name)), ["roofRendererColliderCount"] = 0,
                    ["enabledRenderers"] = roofs.Count(r => r.enabled), ["forcedOffRenderers"] = roofs.Count(r => r.forceRenderingOff),
                    ["geometryWitness"] = "Loaded authored renderer bounds; not inferred from the patched helper" };
                var particles = atmosphere.GetComponentsInChildren<ParticleSystem>(true).Single(p => p.name == "Sparse outdoor dust");
                particles.Clear();
                // Park the disabled player outside candidate search volumes so its body cannot affect witnesses.
                player.transform.position = oldPlayerPosition + Vector3.up * 100;
                Physics.SyncTransforms();
                bool PhysicsClear(Vector3 p) => !Physics.CheckBox(p, half, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                    && !Physics.BoxCast(p, half, Vector3.up, Quaternion.identity, 12, ~0, QueryTriggerInteraction.Ignore);
                Bounds Swept(Vector3 p) => new Bounds(p + Vector3.up * 6, half * 2 + Vector3.up * 12);
                bool OpticalClear(Vector3 p) => !opticalBodies.Any(b => b.Intersects(Swept(p)))
                    && !extraCovers.Any(b => b.Intersects(Swept(p)));
                var interiorCandidates = new List<Vector3>(); var edgeCandidates = new List<Vector3>();
                Vector3 GroundedPatch(float x, float z) => new Vector3(x, RoaZoneReliefProjection.GroundHeightAt(x - offset.x, z - offset.z) + offset.y, z);
                // Prefer witnesses from ordinary floor height. Elevated synthetic witnesses remain
                // available only if furniture/walls obstruct every grounded volume; report the gap.
                for (float x = roof.min.x + half.x + .1f; x < roof.max.x - half.x; x += .7f)
                    for (float z = roof.min.z + half.z + .1f; z < roof.max.z - half.z; z += .7f)
                        interiorCandidates.Add(GroundedPatch(x, z));
                for (float d = .2f; d <= 1.8f; d += .4f)
                {
                    edgeCandidates.Add(GroundedPatch(roof.min.x - d, roof.center.z));
                    edgeCandidates.Add(GroundedPatch(roof.max.x + d, roof.center.z));
                    edgeCandidates.Add(GroundedPatch(roof.center.x, roof.min.z - d));
                    edgeCandidates.Add(GroundedPatch(roof.center.x, roof.max.z + d));
                }
                // Bounded search through real physics; no collider is disabled except the probe player's own controller.
                for (float y = roof.min.y - 1; y <= roof.max.y + .9f; y += .3f)
                {
                    for (float x = roof.min.x + half.x + .1f; x < roof.max.x - half.x; x += .7f)
                        for (float z = roof.min.z + half.z + .1f; z < roof.max.z - half.z; z += .7f)
                            interiorCandidates.Add(new Vector3(x, y, z));
                    for (float d = .2f; d <= 1.8f; d += .4f)
                    {
                        edgeCandidates.Add(new Vector3(roof.min.x - d, y, roof.center.z));
                        edgeCandidates.Add(new Vector3(roof.max.x + d, y, roof.center.z));
                        edgeCandidates.Add(new Vector3(roof.center.x, y, roof.min.z - d));
                        edgeCandidates.Add(new Vector3(roof.center.x, y, roof.max.z + d));
                    }
                }
                async Task<Vector3> Find(List<Vector3> candidates, Func<Vector3, bool> expected, string label)
                {
                    int checks = 0;
                    foreach (var candidate in candidates)
                    {
                        if (expected(candidate) && PhysicsClear(candidate)) return candidate;
                        if (++checks % 64 == 0) await Task.Delay(1);
                    }
                    throw new InvalidOperationException("No physical/optical witness for " + label + "; cannot claim reproduction");
                }
                Vector3 inside = await Find(interiorCandidates, p => roofs.Any(r => r.bounds.Intersects(Swept(p))), "interior");
                Vector3 edge = await Find(edgeCandidates, p => roofs.Any(r => r.bounds.Intersects(Swept(p))) && !OpticalClear(p), "eave overlap with center outside");
                // Each cabin is narrower than the dust envelope: use shallow real eave
                // overlaps. Search all sides of all four cabins at grounded poses only.
                var checkpointCandidates = new List<(string id, string side, Bounds roof, float overlap, Vector3 patch)>();
                foreach (var pair in checkpointRoofs)
                    for (float overlap = .04f; overlap <= .161f; overlap += .02f)
                        foreach (float along in new[] { 0f, -.4f, .4f, -.8f, .8f })
                        {
                            Bounds b = pair.Value;
                            checkpointCandidates.Add((pair.Key, "east", b, overlap, GroundedPatch(b.max.x + half.x - overlap, b.center.z + along * b.extents.z)));
                            checkpointCandidates.Add((pair.Key, "west", b, overlap, GroundedPatch(b.min.x - half.x + overlap, b.center.z + along * b.extents.z)));
                            checkpointCandidates.Add((pair.Key, "north", b, overlap, GroundedPatch(b.center.x + along * b.extents.x, b.max.z + half.z - overlap)));
                            checkpointCandidates.Add((pair.Key, "south", b, overlap, GroundedPatch(b.center.x + along * b.extents.x, b.min.z - half.z + overlap)));
                        }
                var checkpointSearch = new JArray(); report["checkpointGroundedSearch"] = checkpointSearch;
                string ColliderPath(Collider collider)
                {
                    if (collider == null) return "<none>";
                    string path = collider.name;
                    for (var parent = collider.transform.parent; parent != null; parent = parent.parent) path = parent.name + "/" + path;
                    return path + " [" + collider.GetType().Name + "]";
                }
                Vector3 checkpoint = default; Bounds checkpointRoof = default;
                string checkpointId = null, checkpointSide = null;
                foreach (var candidate in checkpointCandidates)
                {
                    Vector3 p = candidate.patch;
                    bool intersectsRoof = candidate.roof.Intersects(Swept(p));
                    bool originalBodyOverlap = opticalBodies.Any(b => b.Intersects(Swept(p)));
                    bool overlapBlocked = Physics.CheckBox(p, half, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                    bool upwardBlocked = Physics.BoxCast(p, half, Vector3.up, out RaycastHit upwardHit, Quaternion.identity, 12, ~0, QueryTriggerInteraction.Ignore);
                    var rejectedBy = new JArray();
                    if (!intersectsRoof) rejectedBy.Add("sweep-misses-roof");
                    if (originalBodyOverlap) rejectedBy.Add("original-five-body-overlap");
                    if (overlapBlocked) rejectedBy.Add("physics-overlap");
                    if (upwardBlocked) rejectedBy.Add("physics-upward-cast");
                    var overlaps = overlapBlocked ? Physics.OverlapBox(p, half, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore) : Array.Empty<Collider>();
                    checkpointSearch.Add(new JObject { ["root"] = candidate.id, ["side"] = candidate.side, ["patch"] = V(p),
                        ["roofOverlap"] = candidate.overlap, ["rejectedBy"] = rejectedBy,
                        ["overlapColliderCount"] = overlaps.Length, ["overlapColliders"] = new JArray(overlaps.Take(8).Select(ColliderPath)),
                        ["upwardCollider"] = upwardBlocked ? ColliderPath(upwardHit.collider) : null,
                        ["upwardHitDistance"] = upwardBlocked ? upwardHit.distance : -1 });
                    if (rejectedBy.Count == 0)
                    {
                        checkpoint = p; checkpointRoof = candidate.roof; checkpointId = candidate.id; checkpointSide = candidate.side;
                        break;
                    }
                    if (checkpointSearch.Count % 64 == 0) await Task.Delay(1);
                }
                report["checkpointCoverage"] = checkpointId == null ? "NOT_REPRODUCED_CP_NO_GROUNDED_PHYSICS_CLEAR_WITNESS" : "GROUNDED_WITNESS_FOUND";
                File.WriteAllText(folder + "/report.json", report.ToString());
                bool CheckpointWitness(Vector3 p) => (p.x < checkpointRoof.min.x || p.x > checkpointRoof.max.x || p.z < checkpointRoof.min.z || p.z > checkpointRoof.max.z)
                    && checkpointRoof.Intersects(Swept(p)) && !opticalBodies.Any(b => b.Intersects(Swept(p)));
                if (checkpointId != null) report["checkpointWitness"] = new JObject { ["patch"] = V(checkpoint),
                    ["root"] = checkpointId, ["side"] = checkpointSide, ["roofGeometry"] = "Merged mesh vertices near Service roof marker",
                    ["sweepCenter"] = V(Swept(checkpoint).center), ["sweepSize"] = V(Swept(checkpoint).size),
                    ["oldPhysicsClear"] = true, ["intersectsOriginalFiveBodies"] = false,
                    ["intersectsActualCheckpointRoof"] = true, ["groundedSyntheticPose"] = true };
                var outdoorCandidates = new List<Vector3> { GroundedPatch(-41, 27) };
                for (float x = roof.min.x - 12; x < roof.max.x + 12; x += 3)
                    for (float z = roof.min.z - 12; z < roof.max.z + 12; z += 3)
                        outdoorCandidates.Add(GroundedPatch(x, z));
                Vector3 outside = await Find(outdoorCandidates, OpticalClear, "open outdoor recovery");
                async Task Hold(Vector3 patch, float seconds)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew(); int frames = 0, lastFrame = Time.frameCount;
                    float simulationStart = Time.time;
                    int requiredFrames = seconds >= 1 ? 10 : 1;
                    while (Time.time - simulationStart < seconds || frames < requiredFrames)
                    {
                        Need(watch.Elapsed.TotalSeconds < 45, "Timed out waiting for real Unity simulation frames");
                        Need(game.InGame && game.Loader.Current?.Id == "sluiceCity", "Lost normal Stvor session during dust witness");
                        player.transform.position = patch - offset; Physics.SyncTransforms(); atmosphere.Refresh();
                        if (Time.frameCount != lastFrame) { frames++; lastFrame = Time.frameCount; }
                        await Task.Delay(16);
                    }
                    Need(frames >= requiredFrames, "No adequate real Unity player-loop interval; do not substitute ParticleSystem.Simulate");
                    if (report["simulationIntervals"] == null) report["simulationIntervals"] = new JArray();
                    ((JArray)report["simulationIntervals"]).Add(new JObject { ["requestedSeconds"] = seconds,
                        ["simulationSeconds"] = Time.time - simulationStart, ["wallSeconds"] = watch.Elapsed.TotalSeconds, ["frames"] = frames });
                    player.transform.position = patch - offset; Physics.SyncTransforms(); atmosphere.Refresh();
                }
                void Aim(Vector3 patch)
                {
                    Vector3 away = patch - roof.center; away.y = 0;
                    if (away.sqrMagnitude < 1) away = new Vector3(1, 0, -1);
                    camera.transform.position = patch + away.normalized * 10 + Vector3.up * 4;
                    camera.transform.LookAt(patch); camera.fieldOfView = 50;
                }
                async Task Capture(string name, bool mobile, Vector3 patch)
                {
                    Aim(patch);
                    int width = mobile ? 1280 : 1920, height = mobile ? 720 : 1080;
                    var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                    Need(pipeline != null && Mathf.Abs(pipeline.renderScale - 1) < .001f, "Render scale must remain 100%");
                    var oldTarget = camera.targetTexture; var oldActive = RenderTexture.active; float oldAspect = camera.aspect;
                    var target = new RenderTexture(width, height, 24); var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                    try
                    {
                        target.Create(); camera.targetTexture = target; camera.aspect = (float)width / height;
                        await Hold(patch, .25f); camera.Render(); RenderTexture.active = target;
                        image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                        File.WriteAllBytes(folder + "/" + name + ".png", image.EncodeToPNG());
                    }
                    finally { camera.targetTexture = oldTarget; camera.aspect = oldAspect; RenderTexture.active = oldActive; target.Release(); Object.Destroy(target); Object.Destroy(image); }
                }
                foreach (bool mobile in new[] { false, true })
                {
                    atmosphere.ForceMobileBudget = mobile; QualitySettings.SetQualityLevel(mobile ? 0 : 2, true);
                    var witnesses = new List<(string, Vector3, bool)> { ("interior", inside, true), ("eave", edge, true) };
                    if (checkpointId != null) witnesses.Add(("checkpoint-eave", checkpoint, true));
                    witnesses.Add(("outdoor", outside, false));
                    foreach (var witness in witnesses)
                    {
                        player.transform.position = witness.Item2 - offset; Physics.SyncTransforms();
                        Need(PhysicsClear(witness.Item2), "Old physics predicate changed at " + witness.Item1);
                        Need(OpticalClear(witness.Item2) == !witness.Item3, "Independent optical precondition changed at " + witness.Item1);
                        if (witness.Item1 == "checkpoint-eave") Need(CheckpointWitness(witness.Item2), "Checkpoint witness no longer isolates the added cover cache");
                        Aim(witness.Item2); particles.Clear(); atmosphere.Refresh(); await Hold(witness.Item2, 3.2f);
                        float rate = particles.emission.rateOverTime.constant; int count = particles.particleCount;
                        bool emit = !witness.Item3 || diagnostic;
                        var row = new JObject { ["case"] = witness.Item1, ["mobileBudget"] = mobile, ["patch"] = V(witness.Item2),
                            ["oldPhysicsClear"] = true, ["opticalBoundsClear"] = OpticalClear(witness.Item2), ["emissionRate"] = rate,
                            ["particles"] = count, ["expectedEmitting"] = emit, ["renderScale"] = 1,
                            ["sweepCenter"] = V(Swept(witness.Item2).center), ["sweepSize"] = V(Swept(witness.Item2).size),
                            ["syntheticPlayerFeetGroundGap"] = witness.Item2.y - GroundedPatch(witness.Item2.x, witness.Item2.z).y };
                        rows.Add(row); File.WriteAllText(folder + "/report.json", report.ToString());
                        Need(emit ? rate > 0 && count > 0 && count <= 20 : rate == 0 && count == 0, "Unexpected real dust result for " + witness.Item1);
                        await Capture(witness.Item1 + (mobile ? "-mobile" : "-desktop"), mobile, witness.Item2);
                    }
                    // The previous case leaves live particles outdoors; entering cover must clear them immediately.
                    Need(particles.particleCount > 0, "No live outdoor particles before covered transition");
                    player.transform.position = edge - offset; Physics.SyncTransforms(); atmosphere.Refresh();
                    int remaining = particles.particleCount; float afterRate = particles.emission.rateOverTime.constant;
                    rows.Add(new JObject { ["case"] = "outdoor-to-eave", ["mobileBudget"] = mobile, ["particlesImmediately"] = remaining, ["emissionRate"] = afterRate });
                    // Position jumps already clear existing particles in old code. Rate, not count, distinguishes this regression.
                    Need(remaining == 0 && (diagnostic ? afterRate > 0 : afterRate == 0), "Cover transition did not clear/suppress correctly");
                }
                report["status"] = checkpointId == null
                    ? (diagnostic ? "PARTIAL_NATIVE_CIVIC_REPRODUCED_CHECKPOINT_NOT_REPRODUCED" : "PARTIAL_NATIVE_CIVIC_PASS_CHECKPOINT_NOT_REPRODUCED")
                    : (diagnostic ? "REPRODUCED_NATIVE_DUST_UNDER_COLLIDER_FREE_ROOF" : "PASS_NATIVE_DUST_COVER_AND_RECOVERY");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                try
                {
                    QualitySettings.SetQualityLevel(oldQuality, true); atmosphere.ForceMobileBudget = oldBudget;
                    player.transform.SetPositionAndRotation(oldPlayerPosition, oldPlayerRotation); Physics.SyncTransforms(); body.enabled = oldBody; player.enabled = oldPlayer;
                    lighting.FollowServerWorldHour = oldClock; lighting.FixedWorldHour = oldHour; lighting.StreetPresentationEnabled = oldPresentation;
                    lighting.SetRain(oldCloud, oldRain, oldWet, oldPuddles, oldMud); lighting.SetWeather(oldStorm, oldFlash); lighting.SetLightningFlash(oldLightning);
                    lighting.RefreshStreetPresentation(); lighting.RefreshWeather(); weather.enabled = oldWeather; radiation.enabled = oldRadiation;
                    camera.transform.SetPositionAndRotation(oldCameraPosition, oldCameraRotation); camera.fieldOfView = oldFov; rig.enabled = oldRig;
                    for (int i = 0; i < canvases.Length; i++) if (canvases[i] != null) canvases[i].enabled = canvasStates[i];
                    // Manual Refresh can activate its owned root while the component is disabled.
                    // Toggle through enabled so the original disabled state receives its Hide callback.
                    atmosphere.enabled = true; atmosphere.enabled = oldAtmosphere; if (oldAtmosphere) atmosphere.Refresh();
                    report["presentationStateRestored"] = true;
                }
                catch (Exception restore) { report["status"] = "FAIL_RESTORATION"; report["restorationError"] = restore.ToString(); throw; }
                finally { File.WriteAllText(folder + "/report.json", report.ToString()); }
            }
        }
    }
}
#endif
