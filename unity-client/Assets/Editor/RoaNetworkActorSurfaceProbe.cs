using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNetworkActorSurfaceProbe
    {
        public static void Run()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            try
            {
            foreach (string kind in new[] { "tunnel", "viaduct" })
            {
                bool verified = false;
                foreach (var profile in RoaSectorSurface.AllProfiles.Where(p => !p.legacyDam))
                {
                    var point = profile.railInfrastructure?.SelectMany(r => r.points)
                        .FirstOrDefault(p => p.kind == kind && Math.Abs(p.surfaceH - p.h) > 8
                            && Math.Abs(p.x) < profile.width / 2 - 15 && Math.Abs(p.z) < profile.depth / 2 - 15);
                    if (point == null) continue;
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    string file = profile.locationId == profile.zoneId
                        ? "data/zones/authored/" + profile.zoneId + ".json"
                        : "data/locations/" + profile.locationId + ".json";
                    var painter = new GameObject("NetworkActorLayerMeasurement").AddComponent<RoaLocalTerrain>();
                    painter.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(
                        File.ReadAllText(Path.Combine(root, file))), null, location.GroundRenderer);
                    Physics.SyncTransforms();
                    float unreferenced = RoaZoneReliefProjection.GroundHeightAt(point.x, point.z);
                    var position = new Vector3(point.x, unreferenced, point.z);
                    Vector3 grounded = RoaNetworkActorMotion.GroundedPosition(position, point.h);
                    if (Math.Abs(grounded.y - point.h) > .15f || Math.Abs(unreferenced - point.h) < 2)
                        throw new InvalidOperationException("Actor changed " + kind + " layer " + profile.zoneId
                            + ": expected " + point.h + ", got " + grounded.y + ", unreferenced " + unreferenced);
                    Vector3 publicSurface = RoaNetworkActorMotion.GroundedPosition(position, unreferenced);
                    if (Math.Abs(publicSurface.y - unreferenced) > .15f)
                        throw new InvalidOperationException("Actor left the public surface " + profile.zoneId);
                    VerifyDeathLayer(position, point.h);
                    VerifyDeathLayer(position, unreferenced);
                    Debug.Log("[NETWORK ACTOR SURFACE] PASS: " + profile.zoneId + " " + kind
                        + " preserves both " + grounded.y + " and " + publicSurface.y + " layers.");
                    verified = true;
                    break;
                }
                if (!verified) throw new InvalidOperationException("No real authored " + kind + " layer tested");
            }
            }
            finally
            {
                // Leave no authored colliders behind for later isolated probes.
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        private static void VerifyDeathLayer(Vector3 position, float feet)
        {
            var host = new GameObject("NetworkActorDeathMeasurement");
            try
            {
                var presenter = host.AddComponent<RoaEnemies>();
                var body = new GameObject("LayerSubject");
                body.transform.SetParent(host.transform, false);
                body.transform.position = new Vector3(position.x, feet, position.z);
                Type type = typeof(RoaEnemies).GetNestedType("Enemy", BindingFlags.NonPublic);
                object enemy = Activator.CreateInstance(type, true);
                type.GetField("Root").SetValue(enemy, body);
                type.GetField("Hp").SetValue(enemy, 20);
                var actors = (IDictionary)typeof(RoaEnemies).GetField("_enemies",
                    BindingFlags.NonPublic | BindingFlags.Instance).GetValue(presenter);
                actors.Add("layer-subject", enemy);
                var payload = new JObject { ["enemyId"] = "layer-subject", ["x"] = position.x, ["z"] = position.z };
                typeof(RoaEnemies).GetMethod("ApplyEnemyKilledNow", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(presenter, new object[] { payload });
                if (!(bool)type.GetField("Dead").GetValue(enemy) || Math.Abs(body.transform.position.y - feet) > .15f)
                    throw new InvalidOperationException("Killed NPC changed layer: " + feet + " -> " + body.transform.position.y);
            }
            finally { Object.DestroyImmediate(host); }
        }
    }
}
