#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorSigns
    {
        const string Work = "D:/FOnline-work-runtime/stvor-signs";
        const string CityScene = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string BankScene = "Assets/Scenes/Kromka/Locations/stvorBank.unity";
        static JObject V(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        static JObject B(Bounds b) => new JObject { ["min"] = V(b.min), ["max"] = V(b.max), ["size"] = V(b.size) };
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        [MenuItem("Realm of Ashes/Stvor/Inspect saved signs (read only)")]
        public static void Inspect()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play first"); Directory.CreateDirectory(Work); var rows = new JArray();
            foreach (string path in new[] { CityScene, BankScene })
            {
                var scene = EditorSceneManager.OpenPreviewScene(path);
                try
                {
                    foreach (var text in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<TextMesh>(true)))
                    {
                        var owner = text.GetComponentInParent<KromkaPlacedObjectAuthoring>(); if (owner == null) continue;
                        var supports = owner.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.GetComponent<Renderer>() != null && f.GetComponent<Renderer>().enabled && f.gameObject.activeInHierarchy).ToArray();
                        var near = RoaStvorFixtureMountAudit.Nearest(text.GetComponent<Renderer>().bounds.center, supports);
                        rows.Add(new JObject { ["scene"] = path, ["owner"] = owner.StableObjectId, ["name"] = text.name, ["text"] = text.text, ["localPosition"] = V(text.transform.localPosition), ["localEuler"] = V(text.transform.localEulerAngles), ["worldPosition"] = V(text.transform.position), ["characterSize"] = text.characterSize, ["fontSize"] = text.fontSize, ["textBounds"] = B(text.GetComponent<Renderer>().bounds), ["nearestSurface"] = near.filter?.name, ["mountGap"] = near.distance,
                            ["hostParts"] = new JArray(supports.Where(f => owner.StableObjectId == "stvor_warehouse" || f.name.Contains("Sign") || f.name.Contains("Fascia")).Select(f => new JObject { ["name"] = f.name, ["position"] = V(f.transform.localPosition), ["localMeshBounds"] = B(f.sharedMesh.bounds), ["worldBounds"] = B(f.GetComponent<Renderer>().bounds) })) });
                    }
                }
                finally { EditorSceneManager.ClosePreviewScene(scene); }
            }
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            File.WriteAllText(Work + "/inventory.json", new JObject { ["activeScene"] = active.path, ["activeSceneDirty"] = active.isDirty, ["signs"] = rows }.ToString());
        }
    }
}
#endif
