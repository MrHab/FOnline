#if UNITY_EDITOR
using System;
using System.IO;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaLairMap3DProbe
    {
        private static readonly string ProbeRequest = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "LairMap3D.request");
        private static readonly string ProbeResult = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "LairMap3D.result.txt");
        private static string _lastFailure = string.Empty;

        static RoaLairMap3DProbe() { EditorApplication.update += PollRequest; }

        private static void PollRequest()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling
                || EditorApplication.isUpdating || !File.Exists(ProbeRequest)) return;
            File.Delete(ProbeRequest);
            try { _lastFailure = string.Empty; Run(); File.WriteAllText(ProbeResult,
                string.IsNullOrEmpty(_lastFailure) ? "OK" : _lastFailure); }
            catch (Exception error) { File.WriteAllText(ProbeResult, error.ToString()); Debug.LogException(error); }
        }

        [MenuItem("Realm of Ashes/Probe/Lair icons on 3D map")]
        public static void Run()
        {
            string output = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                "Library", "AgentCaptures", "LairMap3D");
            Directory.CreateDirectory(output);
            Scene previous = SceneManager.GetActiveScene();
            Scene scene = default;
            GameObject host = null;
            try
            {
                string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
                JObject catalog = JObject.Parse(File.ReadAllText(Path.Combine(repo,
                    "data", "kromka", "open-world-alife.json")));
                JObject anchor = null;
                foreach (JObject row in catalog["lairAnchors"] as JArray ?? new JArray())
                    if (row["locationId"]?.ToString() == "z_02_12") { anchor = row; break; }
                if (anchor == null) throw new InvalidOperationException("No authored lair in zone 171");
                JObject world = JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/WorldMapOverview").text);
                float zoneKm = world["zoneKm"]?.Value<float>() ?? 20f;
                int col = 2, rowId = 12;
                Vector2 centre = new Vector2((col + (anchor["x"].Value<float>() + 160f) / 320f) * zoneKm,
                    (rowId + (160f - anchor["z"].Value<float>()) / 320f) * zoneKm);
                scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath, OpenSceneMode.Additive);
                RoaUnityGlobalMapScene authored = null;
                foreach (GameObject root in scene.GetRootGameObjects())
                    if ((authored = root.GetComponentInChildren<RoaUnityGlobalMapScene>(true)) != null) break;
                if (authored == null) throw new InvalidOperationException("World map scene has no map root");
                host = new GameObject("LairMap3DProbe");
                SceneManager.MoveGameObjectToScene(host, scene);
                var map = host.AddComponent<RoaWorldMap3D>();
                map.SetWorldSize((world["cols"]?.Value<float>() ?? 19f) * zoneKm,
                    (world["rows"]?.Value<float>() ?? 15f) * zoneKm);
                map.AttachForProbe(scene, authored, false);
                map.BeginLairIcons();
                map.ShowLairIcon(anchor["id"].ToString(), centre, "raider_band");
                map.ShowLairIcon("batch_probe", centre + new Vector2(40f, 0f), "raider_band");
                map.ShowWorldSiteIcon("caravan_probe", centre + new Vector2(5f, 0f), "caravan");
                map.ShowWorldSiteIcon("outpost_probe", centre + new Vector2(10f, 0f), "outpost", "free_artels");
                map.ShowWorldSiteIcon("patrol_probe", centre + new Vector2(15f, 0f), "patrol", "tract_league");
                map.ShowWorldSiteIcon("raider_base_probe", centre + new Vector2(20f, 0f), "raiderBase");
                map.ShowWorldSiteIcon("raider_base_inactive_probe", centre + new Vector2(25f, 0f), "raiderBase", "inactive");
                map.FinishLairIcons();
                if (map.LairIconBatchCountForProbe != 6 || map.LairIconCountForProbe != 7)
                    throw new InvalidOperationException("Active and grey raider bases did not batch by icon kind");
                map.BeginLairIcons();
                map.ShowLairIcon(anchor["id"].ToString(), centre, "raider_band");
                map.ShowWorldSiteIcon("caravan_probe", centre + new Vector2(5f, 0f), "caravan");
                map.ShowWorldSiteIcon("outpost_probe", centre + new Vector2(10f, 0f), "outpost", "raiders");
                map.ShowWorldSiteIcon("patrol_probe", centre + new Vector2(15f, 0f), "patrol", "uprava");
                map.ShowWorldSiteIcon("raider_base_probe", centre + new Vector2(20f, 0f), "raiderBase");
                map.ShowWorldSiteIcon("raider_base_inactive_probe", centre + new Vector2(25f, 0f), "raiderBase", "inactive");
                map.FinishLairIcons();
                if (map.LairIconCountForProbe != 6 || map.LairIconContainsScreenPoint("batch_probe", Vector2.zero))
                    throw new InvalidOperationException("Destroyed lair icon remained on the map");
                map.FocusOn(centre, 5f);
                map.SetView(0f, 70f);
                if (!map.PointToScreen(centre, 0.097f, out Vector2 screen)
                    || !map.LairIconContainsScreenPoint(anchor["id"].ToString(), screen))
                    throw new InvalidOperationException("Grounded lair decal does not hit-test at its map position");
                if (!map.PointToScreen(centre + new Vector2(5f, 0f), 0.097f, out screen)
                    || !map.LairIconContainsScreenPoint("caravan_probe", screen))
                    throw new InvalidOperationException("Grounded caravan icon does not hit-test");
                if (!map.PointToScreen(centre + new Vector2(10f, 0f), 0.097f, out screen)
                    || !map.LairIconContainsScreenPoint("outpost_probe", screen))
                    throw new InvalidOperationException("Grounded outpost icon does not hit-test");
                if (!map.PointToScreen(centre + new Vector2(15f, 0f), 0.097f, out screen)
                    || !map.LairIconContainsScreenPoint("patrol_probe", screen))
                    throw new InvalidOperationException("Grounded patrol icon does not hit-test");
                if (!map.PointToScreen(centre + new Vector2(20f, 0f), 0.097f, out screen)
                    || !map.LairIconContainsScreenPoint("raider_base_probe", screen))
                    throw new InvalidOperationException("Grounded raider base icon does not hit-test");
                if (!map.PointToScreen(centre + new Vector2(25f, 0f), 0.097f, out screen)
                    || !map.LairIconContainsScreenPoint("raider_base_inactive_probe", screen))
                    throw new InvalidOperationException("Grounded inactive raider base icon does not hit-test");
                map.CaptureTo(Path.Combine(output, "lair-desktop.png"), 1280, 720);
                map.CaptureTo(Path.Combine(output, "lair-mobile.png"), 844, 390);
                Debug.Log("[LairMap3DProbe] OK: grounded lair icon, hover target and desktop/mobile captures.");
            }
            catch (Exception error) { _lastFailure = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
#endif
