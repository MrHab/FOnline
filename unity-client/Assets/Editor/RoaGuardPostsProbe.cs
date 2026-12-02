using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaGuardPostsProbe
    {
        [MenuItem("Realm of Ashes/NPC/Check outpost guard posts")]
        public static void Run()
        {
            const string scenePath = "Assets/Scenes/Kromka/Locations/z_10_10.unity";
            Scene scene = SceneManager.GetSceneByPath(scenePath);
            bool opened = !scene.IsValid() || !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                JObject definition = JObject.Parse(File.ReadAllText(Path.Combine(root,
                    "data/zones/authored/z_10_10.json")));
                var rows = ((JArray)definition["objects"]).OfType<JObject>()
                    .Where(row => string.Equals(row["entity"]?["role"]?.ToString(), "guard", StringComparison.Ordinal))
                    .ToDictionary(row => row["id"]?.ToString() ?? string.Empty, StringComparer.Ordinal);
                var guards = scene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<KromkaNpcAuthoring>(true))
                    .Where(npc => npc.Role == "guard")
                    .ToArray();
                Require(guards.Length == 4 && rows.Count == 4, "Expected four Post 17 guards.");
                var usedPosts = new HashSet<Transform>();
                foreach (KromkaNpcAuthoring npc in guards)
                {
                    Transform post = npc.GuardPost;
                    Require(post != null && post.gameObject.scene == scene,
                        npc.NpcId + ": guard post reference is missing.");
                    Require(usedPosts.Add(post), npc.NpcId + ": guard post is shared.");
                    Require(post.gameObject.CompareTag("EditorOnly"),
                        npc.NpcId + ": guard post must be editor only.");
                    Require(post.GetComponents<Component>().Length == 1,
                        npc.NpcId + ": guard post must be an empty GameObject.");
                    Require(rows.TryGetValue(npc.NpcId, out JObject row),
                        npc.NpcId + ": guard is missing from authored data.");
                    JObject exported = row["entity"]?["guardPost"] as JObject;
                    Require(exported != null && exported["id"]?.ToString() == "guard_post_" + npc.NpcId,
                        npc.NpcId + ": exported guard post ID is missing.");
                    Require(Mathf.Abs(post.position.x - exported["x"].Value<float>()) < 0.002f
                            && Mathf.Abs(post.position.z - exported["z"].Value<float>()) < 0.002f,
                        npc.NpcId + ": guard post differs between scene and server data.");
                }
                Debug.Log("[Realm of Ashes] PASS: four individual editor guard posts match server data.");
            }
            finally
            {
                if (opened) EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
