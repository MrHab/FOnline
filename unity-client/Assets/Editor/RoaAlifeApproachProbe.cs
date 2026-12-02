using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Walks the real player capsule from the authored road approach through each open entrance.</summary>
    public static class RoaAlifeApproachProbe
    {
        public static void Run()
        {
            try
            {
                if (!Application.isBatchMode) throw new InvalidOperationException("Run in batch mode to preserve the open editor scene.");
                WalkSite("z_06_10", "scrapOutpost", new Vector2(56, 29));
                WalkSite("z_13_10", "relayOutpost", new Vector2(0, 105));
                WalkCoreEntrance();
                Debug.Log("[ROA] A-Life/Core authored approach probe passed: both outpost gates and the Core pedestrian door are reachable.");
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        private static void WalkSite(string zoneId, string siteId, Vector2 inside)
        {
            var (profile, definition, location) = OpenSector(zoneId);
            JObject node = ((JArray)definition["zone"]["nav"]["nodes"]).OfType<JObject>()
                .Single(row => row.Value<string>("id") == "place_" + siteId);
            Vector2 roadEnd = new Vector2(node.Value<float>("x"), node.Value<float>("z"));
            Vector2 gate = new Vector2(inside.x, roadEnd.y + 8);
            foreach (float lane in new[] { -1f, 0f, 1f })
            {
                RoaSectorWalkProbe.Walk(profile, siteId + "/entry", new List<Vector2> { roadEnd, gate, inside }, lane);
                RoaSectorWalkProbe.Walk(profile, siteId + "/exit", new List<Vector2> { inside, gate, roadEnd }, lane);
            }
            int stones = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                .Where(row => row.StableObjectId.StartsWith(siteId + "_approach_stone_", StringComparison.Ordinal))
                .Count(row => !row.GetComponentsInChildren<Collider>(true).Any(collider => collider.enabled && !collider.isTrigger));
            if (stones != 18) throw new InvalidOperationException(siteId + " approach stones block movement or are missing: " + stones);
        }

        private static void WalkCoreEntrance()
        {
            var (profile, definition, _) = OpenSector("z_09_07");
            JObject transition = ((JArray)definition["transitions"]).OfType<JObject>()
                .Single(row => row.Value<string>("id") == "place_coreZone");
            if (transition.Value<string>("to") != "coreZone") throw new InvalidOperationException("Core transition identity changed");
            float x = transition.Value<float>("x"), z = transition.Value<float>("z");
            foreach (float lane in new[] { -1f, 0f, 1f })
            {
                var path = new List<Vector2> { new Vector2(x, z - 8), new Vector2(x, z - 5), new Vector2(x, z - 2.5f) };
                RoaSectorWalkProbe.Walk(profile, "coreZone/door", path, lane);
                RoaSectorWalkProbe.Walk(profile, "coreZone/exit", path.AsEnumerable().Reverse().ToList(), lane);
            }
        }

        private static (RoaSectorSurface.Profile, JObject, RoaUnityLocationScene) OpenSector(string zoneId)
        {
            string repository = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string json = File.ReadAllText(Path.Combine(repository, "data/zones/authored/" + zoneId + ".json"));
            JObject definition = JObject.Parse(json);
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(zoneId));
            var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
            if (location?.GroundRenderer == null) throw new InvalidOperationException("Missing sector ground " + zoneId);
            var terrain = new GameObject("AlifeApproachProbeTerrain").AddComponent<RoaLocalTerrain>();
            terrain.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(json), null, location.GroundRenderer);
            Physics.SyncTransforms();
            return (RoaSectorSurface.Find(zoneId), definition, location);
        }
    }
}
