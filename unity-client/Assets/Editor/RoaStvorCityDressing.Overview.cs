#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        [MenuItem("Realm of Ashes/Stvor/Capture saved city overview (read only)")]
        public static void CaptureSavedOverview()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty || string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                    throw new InvalidOperationException("Save the open scenes first");
            var setup = EditorSceneManager.GetSceneManagerSetup();
            string path = "Assets/Scenes/Kromka/KromkaGlobalMap.unity";
            string details = "Assets/Scenes/Kromka/KromkaGlobalMapDetails.unity";
            string before = File.ReadAllText(path), beforeDetails = File.ReadAllText(details);
            var report = new JObject { ["status"] = "RUNNING" };
            var captures = new JArray();
            try
            {
                foreach (bool mobile in new[] { false, true })
                {
                    Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    var authored = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                    var appearance = authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a => a.name == "z_08_13_LocalAppearance");
                    var host = new GameObject("StvorSavedOverviewReadOnlyCamera");
                    var map = host.AddComponent<RoaWorldMap3D>();
                    map.SetWorldSize(380, 300);
                    map.AttachForProbe(scene, authored, mobile);
                    appearance.SetMobile(mobile);
                    if (appearance.DesktopDetail.activeSelf != !mobile || appearance.MobileDetail.activeSelf != mobile)
                        throw new InvalidOperationException("Actual overview mode did not switch");
                    if (appearance.GetComponentsInChildren<Collider>(true).Length != 0)
                        throw new InvalidOperationException("Gameplay collision in the overview");
                    Vector2 focus = (appearance.MapMin + appearance.MapMax) * .5f;
                    foreach (bool top in new[] { true, false })
                    {
                        map.FocusOn(focus, 3.1f); map.SetView(top ? 0 : -25, top ? 86 : 58);
                        string mode = mobile ? "mobile" : "desktop";
                        string image = Work + "/global-city-" + (top ? "top-" : "angle-") + mode + ".png";
                        map.CaptureTo(image, mobile ? 1280 : 1920, mobile ? 720 : 1080);
                        captures.Add(new JObject { ["file"] = image, ["actualMobileAppearance"] = mobile, ["top"] = top,
                            ["visibleCityRenderers"] = appearance.GetComponentsInChildren<MeshRenderer>(false).Count(r => r.enabled) });
                    }
                    Object.DestroyImmediate(host);
                }
                if (File.ReadAllText(path) != before || File.ReadAllText(details) != beforeDetails)
                    throw new InvalidOperationException("Read-only capture changed saved map scenes");
                report["status"] = "PASS"; report["captures"] = captures;
                report["savedMapScenesUnchanged"] = true;
                Debug.Log("[STVOR DRESSING OVERVIEW] PASS: saved map, desktop and actual mobile, top and angle");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                EditorSceneManager.RestoreSceneManagerSetup(setup);
                File.WriteAllText(Work + "/overview.json", report.ToString());
            }
        }
    }
}
#endif
