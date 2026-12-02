#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exercises the actual monster glyph mesh and territory/tooltip hover presentation.</summary>
    [InitializeOnLoad]
    public static class RoaHuntingGroundMapProbe
    {
        private static readonly string LocalRequest = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "HuntingLocalMap.request");
        private static readonly string LocalResult = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "HuntingLocalMap.result.txt");

        static RoaHuntingGroundMapProbe() { EditorApplication.update += PollLocalMap; }

        private static void PollLocalMap()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling
                || EditorApplication.isUpdating || !File.Exists(LocalRequest)) return;
            File.Delete(LocalRequest);
            try { RunLocalMap(); File.WriteAllText(LocalResult, "OK"); }
            catch (Exception error) { File.WriteAllText(LocalResult, error.ToString()); Debug.LogException(error); }
        }

        [MenuItem("Realm of Ashes/Probe/Local A-Life map")]
        public static void RunLocalMap()
        {
            GameObject host = null;
            try
            {
                host = new GameObject("LocalAlifeMapProbe");
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.SetLocation(new LocationDefinition
                {
                    Id = "z_02_12", Name = "Шахтный посёлок №171", Map = new MapDefinition { Width = 320, Depth = 320 }
                });
                RoaWorldEventsPresentation events = host.AddComponent<RoaWorldEventsPresentation>();
                JObject hunting = JObject.Parse("{'id':'hunt_z_02_12_listeners','kind':'huntingGround','locationId':'z_02_12','x':113,'z':93,'radius':30,'outline':[[-25,-16],[-20,20],[3,29],[27,9],[16,-24]],'speciesId':'listener_pack','displayName':'Угодья слухачей','active':true}");
                JObject lair = JObject.Parse("{'id':'lair_probe','kind':'lair','locationId':'z_02_12','x':-70,'z':-52,'speciesId':'raider_band','displayName':'Логово: Банда налётчиков','active':true}");
                JObject inactive = JObject.Parse("{'id':'lair_inactive','kind':'lair','locationId':'z_02_12','x':60,'z':-60,'speciesId':'gari_pack','active':false}");
                JObject outpost = JObject.Parse("{'id':'outpost_probe','kind':'outpost','locationId':'z_02_12','x':42,'z':-45,'displayName':'Аванпост Артелей','ownerFaction':'free_artels','capturePercent':25,'active':true}");
                JObject caravan = JObject.Parse("{'id':'caravan_probe','kind':'caravan','locationId':'z_02_12','x':-34,'z':68,'displayName':'Торговый караван','active':true}");
                JObject patrol = JObject.Parse("{'id':'patrol_probe','kind':'patrol','locationId':'z_02_12','x':-14,'z':42,'displayName':'Дозор тракта','faction':'tract_league','active':true}");
                JObject raiderBase = JObject.Parse("{'id':'raider_base_probe','kind':'raiderBase','locationId':'z_02_12','x':55,'z':60,'displayName':'База налётчиков','danger':3,'active':true}");
                JObject inactiveBase = JObject.Parse("{'id':'raider_base_inactive','kind':'raiderBase','locationId':'z_02_12','x':-55,'z':60,'displayName':'База налётчиков','danger':3,'active':false}");
                inactiveBase["nextActiveAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 120000;
                JObject anomaly = JObject.Parse("{'id':'cluster_probe','kind':'anomalyCluster','locationId':'z_02_12','x':-22,'z':-66,'outline':[[-24,-12],[-15,21],[14,25],[27,1],[10,-22]],'displayName':'Аномальное скопление','active':true}");
                JObject alife = new JObject { ["sites"] = new JArray(hunting, lair, inactive, outpost, caravan, patrol, raiderBase, anomaly, inactiveBase) };
                typeof(RoaWorldEventsPresentation).GetField("_alife", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(events, alife);
                minimap.WorldEvents = events;
                RoaMapWindowCanvas window = host.AddComponent<RoaMapWindowCanvas>();
                window.Minimap = minimap;
                window.Open();
                var icons = typeof(RoaMapWindowCanvas).GetField("_siteIcons", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(window) as IList;
                Require(icons != null && icons.Count == 8, "M map shows both raider base states and hides inactive lairs");
                var huntingIcon = icons[0] as RoaHuntingGroundGlyph;
                var lairIcon = icons[1] as RoaHuntingGroundGlyph;
                Require(huntingIcon != null && huntingIcon.IconTexture == Resources.Load<Texture2D>("RealmUi/Hunting/listener")
                    && lairIcon != null && lairIcon.IconTexture == RoaLairIconCatalog.Texture("raider_band"),
                    "M map uses the species portraits from the world map");
                Require((icons[2] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("outpost", "free_artels")
                    && (icons[3] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("caravan")
                    && (icons[4] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("patrol", "tract_league")
                    && (icons[5] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("raiderBase"),
                    "M map uses the authored outpost, caravan, patrol and raider base portraits");
                Require((icons[6] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("anomalyCluster"),
                    "M map uses the generated anomaly cluster icon");
                Require((icons[7] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("raiderBase", "inactive"),
                    "M map shows an inactive raider base with its grey portrait");
                var minimapMarkers = new List<RoaMinimap.Marker>();
                RoaWorldEventsPresentation.CollectAlifeMarkers(alife, "z_02_12", minimapMarkers);
                Require(minimapMarkers.Any(marker => marker.Kind == RoaMinimap.MarkerKind.Outpost && marker.FactionId == "free_artels")
                    && minimapMarkers.Any(marker => marker.Kind == RoaMinimap.MarkerKind.Patrol && marker.FactionId == "tract_league")
                    && minimapMarkers.Any(marker => marker.Kind == RoaMinimap.MarkerKind.AnomalyCluster),
                    "minimap markers retain the authoritative outpost owner, patrol faction and anomaly cluster");
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { hunting, new Vector2(580f, 360f) });
                var area = typeof(RoaMapWindowCanvas).GetField("_siteArea", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(window) as RoaHuntingGroundAreaGraphic;
                Require(area != null && area.gameObject.activeInHierarchy && area.VertexCount == 5
                    && area.BoundaryWidth > 40f, "M map draws the five-sided hunting boundary");
                CaptureLocalMap(host, area, 1280, 720, "local-alife-desktop.png");
                CaptureLocalMap(host, area, 844, 390, "local-alife-mobile.png");
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { lair, new Vector2(580f, 360f) });
                Require(!area.gameObject.activeInHierarchy, "lair hover does not leave the hunting territory on screen");
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { outpost, new Vector2(580f, 360f) });
                Require(!area.gameObject.activeInHierarchy, "outpost hover does not draw a hunting territory");
                outpost["ownerFaction"] = "raiders";
                typeof(RoaMapWindowCanvas).GetMethod("RefreshSites", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, null);
                Require((icons[2] as RoaHuntingGroundGlyph)?.IconTexture == RoaWorldSiteIconCatalog.Texture("outpost", "raiders")
                    && RoaWorldSiteIconCatalog.Texture("outpost", "raiders") != RoaWorldSiteIconCatalog.Texture("outpost", "free_artels"),
                    "a captured outpost changes its portrait to the new owner's colour");
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { raiderBase, new Vector2(580f, 360f) });
                var tooltip = typeof(RoaMapWindowCanvas).GetField("_siteTooltip", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(window) as Text;
                Require(tooltip != null && tooltip.text.Contains("База налётчиков")
                    && !area.gameObject.activeInHierarchy, "raider base hover shows its own card without a hunting territory");
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { inactiveBase, new Vector2(580f, 360f) });
                Require(tooltip.text.Contains("неактивна") && tooltip.text.Contains("До появления")
                    && !area.gameObject.activeInHierarchy, "inactive base hover shows its countdown");
                CaptureLocalMap(host, area, 1280, 720, "local-raider-inactive-desktop.png", false);
                CaptureLocalMap(host, area, 844, 390, "local-raider-inactive-mobile.png", false);
                typeof(RoaMapWindowCanvas).GetMethod("ShowSiteHover", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, new object[] { anomaly, new Vector2(580f, 360f) });
                Require(area.gameObject.activeInHierarchy && area.VertexCount == 5
                    && tooltip.text.Contains("поиск артефактов"),
                    "M map anomaly hover draws its five-sided contour and artifact card");
                CaptureLocalMap(host, area, 1280, 720, "local-anomaly-desktop.png");
                CaptureLocalMap(host, area, 844, 390, "local-anomaly-mobile.png");
                Vector2 oldPatrolPoint = ((RoaHuntingGroundGlyph)icons[4]).rectTransform.anchoredPosition;
                RoaMobilePartyMapMarkers.ReplaceLocationSites(alife, "z_02_12", new JObject { ["sites"] = new JArray(
                    caravan.DeepClone(), JObject.Parse("{'id':'patrol_probe','kind':'patrol','locationId':'z_02_12','x':62,'z':42,'displayName':'Дозор тракта','faction':'tract_league','active':true}")) });
                typeof(RoaMapWindowCanvas).GetMethod("RefreshSites", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.Invoke(window, null);
                Require(Vector2.Distance(oldPatrolPoint, ((RoaHuntingGroundGlyph)icons[4]).rectTransform.anchoredPosition) > 20f,
                    "M map moves the patrol icon when a new server position arrives");
                Debug.Log("[HuntingLocalMap] OK: live icons, active state, five-sided hover and desktop/mobile captures.");
            }
            finally { if (host != null) UnityEngine.Object.DestroyImmediate(host); }
        }

        private static void CaptureLocalMap(GameObject host, RoaHuntingGroundAreaGraphic area,
            int width, int height, string fileName, bool expectArea = true)
        {
            const int layer = 29;
            Canvas canvas = host.GetComponentInChildren<Canvas>(true);
            var camera = new GameObject("LocalMapCaptureCamera").AddComponent<Camera>();
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                camera.enabled = false;
                camera.cullingMask = 1 << layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.07f, 0.07f, 0.06f, 1f);
                camera.targetTexture = target;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 10f;
                foreach (Transform node in canvas.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = layer;
                Canvas.ForceUpdateCanvases();
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                image.Apply();
                if (!expectArea)
                {
                    string captureDirectory = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                        "Library", "AgentCaptures", "HuntingPreview");
                    Directory.CreateDirectory(captureDirectory);
                    File.WriteAllBytes(Path.Combine(captureDirectory, fileName), image.EncodeToPNG());
                    return;
                }
                Require(area != null && area.TryGetComponent<CanvasRenderer>(out _),
                    "M map territory has a CanvasRenderer");
                Color32[] withArea = image.GetPixels32();
                area.gameObject.SetActive(false);
                Canvas.ForceUpdateCanvases();
                camera.Render();
                var without = new Texture2D(width, height, TextureFormat.RGB24, false);
                without.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                without.Apply();
                Color32[] withoutArea = without.GetPixels32();
                int changedPixels = 0;
                for (int i = 0; i < withArea.Length; i++)
                    if (Math.Abs(withArea[i].r - withoutArea[i].r)
                        + Math.Abs(withArea[i].g - withoutArea[i].g)
                        + Math.Abs(withArea[i].b - withoutArea[i].b) > 18) changedPixels++;
                string directory = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                    "Library", "AgentCaptures", "HuntingPreview");
                Directory.CreateDirectory(directory);
                UnityEngine.Object.DestroyImmediate(without);
                area.gameObject.SetActive(true);
                Require(changedPixels > 50, "M map hover territory is visible (changed=" + changedPixels + ")");
                File.WriteAllBytes(Path.Combine(directory, fileName), image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = null;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(image);
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
            }
        }

        [MenuItem("Realm of Ashes/Probe/Hunting live map diagnostics")]
        public static void InspectLive()
        {
            RoaWorldOverviewCanvas[] maps = UnityEngine.Object.FindObjectsByType<RoaWorldOverviewCanvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            if (maps.Length == 0) { Debug.LogWarning("[HuntingLive] No world map canvas"); return; }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (RoaWorldOverviewCanvas map in maps)
            {
                var zones = typeof(RoaWorldOverviewCanvas).GetField("_zonesById", flags)?.GetValue(map) as IDictionary;
                var view = typeof(RoaWorldOverviewCanvas).GetField("_viewHuntingMarkers", flags)?.GetValue(map) as IList;
                var preview = typeof(RoaWorldOverviewCanvas).GetField("_previewHuntingMarkers", flags)?.GetValue(map) as IList;
                JObject zone = zones?["z_02_12"] as JObject;
                Debug.Log("[HuntingLive] object=" + map.gameObject.name + " active=" + map.gameObject.activeInHierarchy
                    + " zones=" + (zones?.Count ?? -1) + " 171-sites="
                    + (zone?["alifeSites"] as JArray)?.ToString(Newtonsoft.Json.Formatting.None)
                    + " view-markers=" + (view?.Count ?? -1) + " preview-markers=" + (preview?.Count ?? -1));
            }
        }

        [MenuItem("Realm of Ashes/Probe/Focus hunting ground 171")]
        public static void FocusLiveHuntingGround()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (RoaWorldOverviewCanvas map in UnityEngine.Object.FindObjectsByType<RoaWorldOverviewCanvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var zones = typeof(RoaWorldOverviewCanvas).GetField("_zonesById", flags)?.GetValue(map) as IDictionary;
                JObject zone = zones?["z_02_12"] as JObject;
                JObject site = (zone?["alifeSites"] as JArray)?[0] as JObject;
                var worldMap = typeof(RoaWorldOverviewCanvas).GetField("_map3D", flags)?.GetValue(map) as RoaWorldMap3D;
                if (site == null || worldMap == null) continue;
                float km = (float)typeof(RoaWorldOverviewCanvas).GetField("_zoneKm", flags).GetValue(map);
                float x = (zone["col"]?.ToObject<float>() ?? 0f) + (site["u"]?.ToObject<float>() ?? 0.5f);
                float y = (zone["row"]?.ToObject<float>() ?? 0f) + (site["v"]?.ToObject<float>() ?? 0.5f);
                worldMap.FocusOn(new Vector2(x * km, y * km), 14f);
                Debug.Log("[HuntingLive] Focused #171 site at " + x + "," + y);
                return;
            }
            Debug.LogWarning("[HuntingLive] No loaded #171 site or 3D map");
        }

        [MenuItem("Realm of Ashes/Probe/Hunting ground map")]
        public static void Run()
        {
            GameObject glyphHost = null, mapHost = null;
            try
            {
                glyphHost = new GameObject("HuntingGlyphProbe", typeof(RectTransform));
                RoaHuntingGroundGlyph glyph = glyphHost.AddComponent<RoaHuntingGroundGlyph>();
                glyph.SetSpecies("gari_pack"); Texture gari = glyph.IconTexture;
                glyph.SetSpecies("dustling_brood"); Texture dustling = glyph.IconTexture;
                glyph.SetSpecies("listener_pack"); Texture listener = glyph.IconTexture;
                Require(gari != null && dustling != null && listener != null, "monster markers have icon textures");
                Require(gari != dustling && gari != listener && dustling != listener,
                    "species have distinct icon textures");
                Require(dustling == Resources.Load<Texture2D>("RealmUi/Hunting/dustling"),
                    "dustling marker uses the authored species icon");

                mapHost = new GameObject("HuntingMapProbe");
                RoaWorldOverviewCanvas map = mapHost.AddComponent<RoaWorldOverviewCanvas>();
                JObject zone = JObject.Parse("{'id':'z_probe','col':0,'row':0}");
                JObject site = JObject.Parse("{'id':'hunt_probe','kind':'huntingGround','u':0.5,'v':0.5,'radius':40,'speciesId':'listener_pack','displayName':'Угодья слухачей','maxPopulation':15}");
                map.ShowHuntingForProbe(zone, site);
                Require(map.HuntingTerritoryVisibleForProbe, "hover displays the bounded territory");
                Require(map.HuntingTooltipForProbe.Contains("Территория слухачей")
                    && map.HuntingTooltipForProbe.Contains("Цель:")
                    && map.HuntingTooltipForProbe.Contains("Возможная добыча"),
                    "hover displays territory goal, difficulty and mutant loot");
                float firstWidth = map.HuntingBoundaryWidthForProbe;
                Require(firstWidth > 0f && map.HuntingBoundaryVerticesForProbe == 5,
                    "authored five-sided territory produces a visible contour");
                site["radius"] = 80;
                map.ShowHuntingForProbe(zone, site);
                Require(map.HuntingBoundaryWidthForProbe > firstWidth * 1.9f,
                    "contour scales with authoritative hunting radius");
                Require(map.HuntingBoundaryVerticesForProbe == 5,
                    "scaled territory stays five-sided");
                site["outline"] = JArray.Parse("[[-20,-10],[-13,20],[11,23],[25,0],[9,-22]]");
                map.ShowHuntingForProbe(zone, site);
                Require(map.HuntingBoundaryVerticesForProbe == 5
                    && map.HuntingBoundaryWidthForProbe > 40f
                    && map.HuntingBoundaryWidthForProbe < 50f,
                    "authored irregular outline replaces the circular-radius fallback");
                site["speciesId"] = "dustling_brood";
                map.ShowPreviewHuntingForProbe(zone, site);
                Require(map.PreviewHuntingBoundaryVerticesForProbe == 5
                    && map.PreviewHuntingTooltipVisibleForProbe
                    && map.PreviewHuntingIconForProbe == dustling
                    && map.PreviewHuntingTooltipIconForProbe == dustling,
                    "zone preview shows the five-sided territory and dustling icon in marker and tooltip");
                MethodInfo populate = typeof(RoaHuntingGroundAreaGraphic).GetMethod("OnPopulateMesh",
                    BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(VertexHelper) }, null);
                Require(populate != null, "territory graphic can build UI geometry");
                using (var mesh = new VertexHelper())
                {
                    populate.Invoke(map.PreviewHuntingAreaForProbe, new object[] { mesh });
                    var triangles = new List<UIVertex>();
                    mesh.GetUIVertexStream(triangles);
                    Require(triangles.Count >= 3 && Vector3.Cross(
                        triangles[1].position - triangles[0].position,
                        triangles[2].position - triangles[0].position).z < 0f,
                        "preview territory faces the UI camera instead of being culled");
                }
                map.ClearHuntingForProbe();
                Require(!map.HuntingTerritoryVisibleForProbe && map.HuntingTooltipForProbe.Length == 0,
                    "pointer exit removes territory and tooltip");
                TextAsset overview = Resources.Load<TextAsset>("RealmOfAshes/WorldMapOverview");
                Require(overview != null, "authored world overview is missing");
                JObject world = JObject.Parse(overview.text);
                JObject outpostZone = (world["zones"] as JArray)?.OfType<JObject>()
                    .FirstOrDefault(z => z["id"]?.ToString() == "z_06_10");
                JObject bundledOutpost = (outpostZone?["alifeSites"] as JArray)?.OfType<JObject>()
                    .FirstOrDefault(s => s["id"]?.ToString() == "alife_scrap_outpost");
                Require(bundledOutpost?["kind"]?.ToString() == "outpost"
                    && bundledOutpost["ownerFaction"]?.ToString() == "free_artels",
                    "bundled overview retains the permanent outpost and its starting faction colour");
                JObject actualZone = (world["zones"] as JArray)?.OfType<JObject>().FirstOrDefault(z => z["id"]?.ToString() == "z_02_12");
                JObject actualSite = (actualZone?["alifeSites"] as JArray)?.OfType<JObject>()
                    .FirstOrDefault(s => s["kind"]?.ToString() == "huntingGround");
                Require(actualSite != null, "zone 171 has no hunting ground");
                map.ApplyWorld(world);
                string projectRoot = Directory.GetParent(Application.dataPath).FullName;
                string zoneMapFile = Path.Combine(Directory.GetParent(projectRoot).FullName,
                    "public", "assets", "zone-maps", "z_02_12.jpg");
                Texture2D zoneMap = new Texture2D(2, 2);
                if (File.Exists(zoneMapFile)) zoneMap.LoadImage(File.ReadAllBytes(zoneMapFile));
                map.SetZoneMapForProbe("z_02_12", zoneMap);
                map.SelectForProbe("z_02_12");
                map.ShowPreviewHuntingForProbe(actualZone, actualSite);
                CapturePreview(mapHost, projectRoot, 1280, 720, "zone-171.png");
                CapturePreview(mapHost, projectRoot, 844, 390, "zone-171-mobile.png");
                string[] lairSpecies = { "raider_band", "gari_pack", "dustling_brood", "listener_pack",
                    "rykhlyak_herd", "mourner_flock", "fold_cluster", "burned_drifters", "lantern_herd" };
                var lairIcons = new HashSet<Texture>();
                foreach (string speciesId in lairSpecies)
                {
                    glyph.SetLairSpecies(speciesId);
                    Texture icon = glyph.IconTexture;
                    Require(icon != null && icon == RoaLairIconCatalog.Texture(speciesId),
                        "lair species has its authored portrait: " + speciesId);
                    Require(lairIcons.Add(icon), "lair species portraits are distinct: " + speciesId);
                }
                JObject lairSite = JObject.Parse("{'id':'lair_probe','kind':'lair','u':0.4,'v':0.55,'active':true,'speciesId':'raider_band','displayName':'Логово: Банда налётчиков'}");
                map.ShowPreviewHuntingForProbe(actualZone, lairSite);
                Require(map.PreviewHuntingTooltipVisibleForProbe
                    && map.PreviewHuntingIconForProbe == RoaLairIconCatalog.Texture("raider_band")
                    && map.PreviewHuntingTooltipIconForProbe == RoaLairIconCatalog.Texture("raider_band")
                    && map.PreviewSiteTooltipForProbe.Contains("зачистить охрану логова")
                    && !map.HuntingTerritoryVisibleForProbe,
                    "zone preview displays the lair portrait and tooltip without hunting territory");
                CaptureLairPreview(mapHost, projectRoot, 1280, 720, "lair-171.png");
                CaptureLairPreview(mapHost, projectRoot, 844, 390, "lair-171-mobile.png");
                foreach (string kind in new[] { "outpost", "caravan", "patrol" })
                {
                    JObject worldSite = JObject.Parse("{'id':'world_site_probe','kind':'" + kind
                        + "','u':0.42,'v':0.48,'displayName':'Проверка значка','ownerFaction':'free_artels','faction':'tract_league'}");
                    map.ShowPreviewHuntingForProbe(actualZone, worldSite);
                    string faction = kind == "outpost" ? "free_artels" : kind == "patrol" ? "tract_league" : null;
                    Require(map.PreviewHuntingIconForProbe == RoaWorldSiteIconCatalog.Texture(kind, faction)
                        && map.PreviewHuntingTooltipIconForProbe == RoaWorldSiteIconCatalog.Texture(kind, faction)
                        && map.PreviewSiteTooltipForProbe.Contains("Проверка значка")
                        && !map.HuntingTerritoryVisibleForProbe,
                        "zone preview displays the " + kind + " icon and card without hunting territory");
                }
                JObject anomalyZone = (world["zones"] as JArray)?.OfType<JObject>()
                    .FirstOrDefault(z => z["id"]?.ToString() == "z_08_07");
                JObject anomalySite = (anomalyZone?["alifeSites"] as JArray)?.OfType<JObject>()
                    .FirstOrDefault(s => s["kind"]?.ToString() == "anomalyCluster");
                Require(anomalySite != null, "bundled world has no anomaly cluster marker");
                map.ShowPreviewHuntingForProbe(anomalyZone, anomalySite);
                Require(map.PreviewHuntingBoundaryVerticesForProbe == 5
                    && map.PreviewHuntingIconForProbe == RoaWorldSiteIconCatalog.Texture("anomalyCluster")
                    && map.PreviewHuntingTooltipIconForProbe == RoaWorldSiteIconCatalog.Texture("anomalyCluster")
                    && map.PreviewSiteTooltipForProbe.Contains("поиск артефактов"),
                    "anomaly cluster preview uses its generated icon, contour and artifact information");
                string anomalyMapFile = Path.Combine(Directory.GetParent(projectRoot).FullName,
                    "public", "assets", "zone-maps", "z_08_07.jpg");
                Texture2D anomalyMap = new Texture2D(2, 2);
                if (File.Exists(anomalyMapFile)) anomalyMap.LoadImage(File.ReadAllBytes(anomalyMapFile));
                map.SetZoneMapForProbe("z_08_07", anomalyMap);
                map.SelectForProbe("z_08_07");
                map.ShowPreviewHuntingForProbe(anomalyZone, anomalySite);
                CapturePreview(mapHost, projectRoot, 1280, 720, "anomaly-cluster.png");
                CapturePreview(mapHost, projectRoot, 844, 390, "anomaly-cluster-mobile.png");
                UnityEngine.Object.DestroyImmediate(anomalyMap);
                UnityEngine.Object.DestroyImmediate(zoneMap);
                Debug.Log("[HuntingGroundMapProbe] OK: hunting territory and nine lair portraits, map tooltip and desktop/mobile preview.");
            }
            finally
            {
                if (glyphHost != null) UnityEngine.Object.DestroyImmediate(glyphHost);
                if (mapHost != null) UnityEngine.Object.DestroyImmediate(mapHost);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("[HuntingGroundMapProbe] " + message);
        }

        private static void CapturePreview(GameObject host, string projectRoot,
            int width, int height, string fileName)
        {
            const int layer = 29;
            Canvas canvas = host.GetComponentInChildren<Canvas>(true);
            var camera = new GameObject("HuntingPreviewCaptureCamera").AddComponent<Camera>();
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            camera.enabled = false;
            camera.cullingMask = 1 << layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.07f, 0.07f, 0.06f, 1f);
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 10f;
            foreach (Transform node in canvas.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = layer;
            Canvas.ForceUpdateCanvases();
            var area = host.GetComponent<RoaWorldOverviewCanvas>().PreviewHuntingAreaForProbe;
            Require(area.TryGetComponent<CanvasRenderer>(out _),
                "preview territory has a CanvasRenderer so its mesh reaches the screen");
            camera.Render();
            RenderTexture.active = target;
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            image.Apply();
            Color32[] withTerritory = image.GetPixels32();
            area.gameObject.SetActive(false);
            Canvas.ForceUpdateCanvases();
            camera.Render();
            var without = new Texture2D(width, height, TextureFormat.RGB24, false);
            without.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            without.Apply();
            Color32[] withoutTerritory = without.GetPixels32();
            int changedPixels = 0;
            for (int i = 0; i < withTerritory.Length; i++)
            {
                Color32 a = withTerritory[i], b = withoutTerritory[i];
                if (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 18)
                    changedPixels++;
            }
            Require(changedPixels > 50,
                "preview territory contributes visible pixels to the zone map (changed=" + changedPixels + ")");
            UnityEngine.Object.DestroyImmediate(without);
            area.gameObject.SetActive(true);
            RenderTexture.active = null;
            string directory = Path.Combine(projectRoot, "Library", "AgentCaptures", "HuntingPreview");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, fileName), image.EncodeToPNG());
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(image);
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }

        private static void CaptureLairPreview(GameObject host, string projectRoot,
            int width, int height, string fileName)
        {
            const int layer = 29;
            Canvas canvas = host.GetComponentInChildren<Canvas>(true);
            var camera = new GameObject("LairPreviewCaptureCamera").AddComponent<Camera>();
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            camera.enabled = false;
            camera.cullingMask = 1 << layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.07f, 0.07f, 0.06f, 1f);
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 10f;
            foreach (Transform node in canvas.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = layer;
            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            image.Apply();
            string directory = Path.Combine(projectRoot, "Library", "AgentCaptures", "HuntingPreview");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, fileName), image.EncodeToPNG());
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(image);
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }
    }
}
#endif
