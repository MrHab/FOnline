#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Opt-in, disposable-server scenarios run by the existing connected runner.
    // Positions are observed, never injected into the client or live server.
    public sealed partial class RoaConnectedEconomyJourneyDriver
    {
        readonly JArray combatSamples = new JArray(), combatEvents = new JArray();
        bool combatRecording;
        readonly JArray combatFrames = new JArray();
        void RecordCombatFrame(EnemyFrameEvent frame) => combatFrames.Add(new JObject {
            ["t"] = frame.T, ["enemies"] = frame.Enemies.DeepClone() });

        void RecordCombatAttack(JObject payload) => RecordCombatEvent("enemyAttack", payload);
        void RecordCombatMiss(JObject payload) => RecordCombatEvent("enemyAttackMiss", payload);
        void RecordCombatShot(JObject payload) => RecordCombatEvent("shot", payload);
        void RecordCombatEvent(string kind, JObject payload)
        {
            combatEvents.Add(new JObject { ["kind"] = kind, ["time"] = Time.realtimeSinceStartup,
                ["payload"] = payload.DeepClone(), ["self"] = bootstrap.Socket.Session.Self?.DeepClone() });
        }
        void StopCombatScenarioRecording()
        {
            if (!combatRecording || bootstrap?.Socket == null) return;
            bootstrap.Socket.OnEnemyAttack -= RecordCombatAttack;
            bootstrap.Socket.OnEnemyAttackMiss -= RecordCombatMiss;
            bootstrap.Socket.OnShot -= RecordCombatShot;
            bootstrap.Socket.OnEnemyFrame -= RecordCombatFrame;
            combatRecording = false;
        }
        IEnumerator CombatSample(string label)
        {
            yield return Request("requestWorldState", new JObject { ["reason"] = "combatScenario" });
            JToken enemies = ack?["state"]?["enemies"]?.DeepClone();
            yield return Request("state", new JObject { ["profileOnly"] = true });
            combatSamples.Add(new JObject { ["label"] = label, ["time"] = Time.realtimeSinceStartup,
                ["serverTime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["enemies"] = enemies,
                ["self"] = bootstrap.Socket.Session.Self?.DeepClone() });
            report["combatSamples"] = combatSamples;
            report["combatEvents"] = combatEvents;
            if (request["inspectCreatureModels"]?.Value<bool>() == true)
            {
                var models = new JArray();
                foreach (RoaVisibilityGate gate in UnityEngine.Object.FindObjectsByType<RoaVisibilityGate>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (!gate.name.StartsWith("Enemy:", StringComparison.Ordinal)) continue;
                    var renderers = new JArray();
                    foreach (SkinnedMeshRenderer renderer in gate.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        var baked = new Mesh(); renderer.BakeMesh(baked);
                        Bounds world = new Bounds(); bool first = true;
                        foreach (Vector3 vertex in baked.vertices)
                        {
                            Vector3 point = renderer.transform.TransformPoint(vertex);
                            if (first) { world = new Bounds(point, Vector3.zero); first = false; }
                            else world.Encapsulate(point);
                        }
                        renderers.Add(new JObject { ["name"] = renderer.name, ["enabled"] = renderer.enabled,
                            ["active"] = renderer.gameObject.activeInHierarchy,
                            ["center"] = world.center.ToString("F3"), ["size"] = world.size.ToString("F3"),
                            ["minY"] = world.min.y, ["maxY"] = world.max.y,
                            ["scale"] = renderer.transform.lossyScale.ToString("F3") });
                        UnityEngine.Object.Destroy(baked);
                    }
                    models.Add(new JObject { ["name"] = gate.name, ["position"] = gate.transform.position.ToString("F3"),
                        ["visible"] = gate.IsVisible, ["renderers"] = renderers,
                        ["attachments"] = new JArray(gate.GetComponentsInChildren<Transform>(true)
                            .Where(t => t.name.StartsWith("Equipment:", StringComparison.Ordinal)
                                || t.name.StartsWith("CreatureWeapon:", StringComparison.Ordinal))
                            .Select(t => t.name)) });
                    if (request["inspectMournerCues"]?.Value<bool>() == true)
                    {
                        var clips = new JArray();
                        Animation animation = gate.GetComponentInChildren<Animation>(true);
                        if (animation != null)
                            foreach (AnimationState state in animation)
                                if (state.enabled && state.weight > .05f) clips.Add(state.name);
                        if (!(report["mournerPresentationSamples"] is JArray)) report["mournerPresentationSamples"] = new JArray();
                        ((JArray)report["mournerPresentationSamples"]).Add(new JObject {
                            ["time"] = Time.realtimeSinceStartup, ["actor"] = gate.name, ["clips"] = clips,
                            ["audioCueCount"] = RoaAudio.Active != null ? RoaAudio.Active.MournerCueCount : 0 });
                    }
                }
                report["creatureModelDiagnostics"] = models;
            }
        }
        IEnumerator CombatObserve(string label, float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            do {
                yield return CombatSample(label);
                yield return new WaitForSecondsRealtime(.35f);
            } while (Time.realtimeSinceStartup < end);
        }
        IEnumerator CombatWalk(JObject point)
        {
            var player = bootstrap.LocalView.GetComponentInParent<RoaPlayerController>();
            var goal = new Vector3(point["x"].Value<float>(), player.transform.position.y, point["z"].Value<float>());
            float end = Time.realtimeSinceStartup + 25f, sampleAt = 0;
            while (Vector2.Distance(new Vector2(player.transform.position.x, player.transform.position.z),
                new Vector2(goal.x, goal.z)) > .45f) {
                Require(Time.realtimeSinceStartup < end, "Walking to scenario waypoint timed out: " + point);
                Vector3 delta = goal - player.transform.position; delta.y = 0;
                Vector3 direction = delta.normalized;
                player.AimAtWorld(goal);
                player.SetVirtualMove(new Vector2(Vector3.Dot(direction, bootstrap.CameraRig.PlanarRight()),
                    Vector3.Dot(direction, bootstrap.CameraRig.PlanarForward())));
                if (Time.realtimeSinceStartup >= sampleAt) {
                    sampleAt = Time.realtimeSinceStartup + .4f;
                    yield return CombatSample("walking");
                } else yield return null;
            }
            player.SetVirtualMove(Vector2.zero);
            JObject flushed = null;
            player.SendStateImmediately(value => flushed = value);
            yield return Wait(() => flushed != null, "scenario movement flush");
        }
        IEnumerator CombatScenario()
        {
            string scenario = request["scenario"].ToString();
            report["scenario"] = scenario;
            if (request["inspectCreatureModels"]?.Value<bool>() == true)
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<RoaVisibilityGate>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                    .Where(g => g.name.StartsWith("Enemy:", StringComparison.Ordinal))
                    .Count(g => g.GetComponentInChildren<SkinnedMeshRenderer>(true) != null) >= request["minActors"].Value<int>(),
                    "All actual creature meshes loaded", 90f);
            if (request["requireCreatureEquipment"]?.Value<bool>() == true)
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<RoaVisibilityGate>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                    .Where(g => g.name.StartsWith("Enemy:", StringComparison.Ordinal))
                    .Any(g => g.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 1),
                    "Actual creature equipment skin loaded", 90f);
            pointerPlayer = bootstrap.LocalView.GetComponentInParent<RoaPlayerController>();
            pointerAimBefore = pointerPlayer.PointerAimEnabled;
            pointerPlayer.SetPointerAimEnabled(false);
            bootstrap.Socket.OnEnemyAttack += RecordCombatAttack;
            bootstrap.Socket.OnEnemyAttackMiss += RecordCombatMiss;
            bootstrap.Socket.OnShot += RecordCombatShot;
            bootstrap.Socket.OnEnemyFrame += RecordCombatFrame;
            combatRecording = true;
            foreach (JToken id in request["requiredStaticIds"] as JArray ?? new JArray())
                Require(bootstrap.Loader.ObjectEntry(id.ToString()) != null,
                    "Fixture obstacle was not instantiated in Unity: " + id);
            if (request["cameraFocus"] is JObject focus) {
                var inspection = new GameObject("Disposable combat inspection camera target");
                inspection.transform.position = new Vector3(focus["x"].Value<float>(), 0, focus["z"].Value<float>());
                bootstrap.CameraRig.Target = inspection.transform;
                bootstrap.CameraRig.YawDeg = 0;
                bootstrap.CameraRig.SetDistance(request["cameraDistance"]?.Value<float>() ?? 21.5f, false);
                report["camera"] = "Inspection focus only; normal loaded world, server actors and UI. No gameplay position injection.";
            }
            yield return CombatSample("initial");
            Require((combatSamples.Last?["enemies"] as JArray)?.Count >= request["minActors"].Value<int>(),
                "Not enough actual NPCs for the scenario.");
            var aim = request["lookAt"] as JObject;
            if (aim != null) pointerPlayer.AimAtWorld(new Vector3(aim["x"].Value<float>(), 0, aim["z"].Value<float>()));
            yield return Capture(scenario + "-01-initial");
            if (request["initialNoise"]?.Value<bool>() == true)
            {
                yield return Request("combatAttack", new JObject {
                    ["weapon"] = "rifle", ["mode"] = "single", ["targetX"] = aim["x"], ["targetZ"] = aim["z"],
                    ["attackToken"] = "noise_" + Guid.NewGuid().ToString("N") });
                report["noiseShot"] = ack.DeepClone();
                Require(ack["ok"]?.Value<bool>() == true, "Real noise shot failed: " + ack);
                pointerPlayer.SetVirtualCrouch(true);
            }
            if (request["shoot"]?.Value<bool>() == true) {
                var rows = (combatSamples.Last["enemies"] as JArray).OfType<JObject>()
                    .Where(row => row["dead"]?.Value<bool>() != true
                        && (request["siteId"] == null || row["siteId"]?.ToString() == request["siteId"].ToString()));
                Vector3 self = pointerPlayer.transform.position;
                JObject victim = rows.OrderBy(row => Vector2.Distance(new Vector2(row["x"].Value<float>(), row["z"].Value<float>()),
                    new Vector2(self.x, self.z))).First();
                JObject shot = null;
                for (int attempt = 0; attempt < 5; attempt++) {
                    yield return Request("requestWorldState", new JObject { ["reason"] = "scenarioAim" });
                    var current = (ack["state"]?["enemies"] as JArray)?.OfType<JObject>()
                        .FirstOrDefault(row => row["id"]?.ToString() == victim["id"]?.ToString()) ?? victim;
                    self = pointerPlayer.transform.position;
                    yield return Request("enemyHit", new JObject { ["enemyId"] = victim["id"], ["weapon"] = "rifle", ["mode"] = "single",
                        ["attackToken"] = "scenario_" + Guid.NewGuid().ToString("N"),
                        ["shotDirX"] = current["x"].Value<float>() - self.x, ["shotDirZ"] = current["z"].Value<float>() - self.z });
                    shot = (JObject)ack.DeepClone();
                    if (shot["ok"]?.Value<bool>() == true && shot["hit"]?.Value<bool>() == true) break;
                    yield return new WaitForSecondsRealtime(1.2f);
                }
                report["provocation"] = shot;
                Require(shot?["ok"]?.Value<bool>() == true && shot?["hit"]?.Value<bool>() == true, "Could not provoke the real NPC: " + shot);
            }
            yield return CombatObserve("exposed", request["exposedSeconds"]?.Value<float>() ?? 1f);
            foreach (JObject point in request["waypoints"] as JArray ?? new JArray()) yield return CombatWalk(point);
            if (aim != null) pointerPlayer.AimAtWorld(new Vector3(aim["x"].Value<float>(), 0, aim["z"].Value<float>()));
            yield return CombatSample("arrived");
            yield return Capture(scenario + "-02-action");
            yield return CombatObserve("observation", request["observeSeconds"]?.Value<float>() ?? 8f);
            yield return Capture(scenario + "-03-result");
            yield return CombatSample("final");
            report["combatFrames"] = combatFrames;
            pointerPlayer.SetVirtualCrouch(false);
            StopCombatScenarioRecording();
            Step("combat scenario", "Real server movement/combat, actual Unity controls and desktop/mobile captures; fixture placement is not travel coverage.");
        }
    }
}
#endif
