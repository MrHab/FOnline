#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRoofCutawayProbe
    {
        private const string MenuPath = "Realm of Ashes/Проверить прозрачность крыш";

        [MenuItem(MenuPath)]
        private static void Run()
        {
            try
            {
                var roof = new Bounds(new Vector3(0f, 3f, 0f), new Vector3(8f, 0.5f, 6f));
                Vector3 camera = new Vector3(10f, 12f, -10f);
                Vector3 player = new Vector3(0f, 1.12f, 0f);

                Require(RoaRoofCutaway.OccludesPlayer(roof, player, camera),
                        "camera-to-player ray did not cross the roof");
                Require(!RoaRoofCutaway.OccludesPlayer(roof, new Vector3(20f, 1.12f, 20f), camera),
                        "roof faded even though it did not cover the player");

                // A thin beam between head and chest centre rays still covers
                // the body. The camera envelope must include this silhouette.
                var rib=new Bounds(new Vector3(0,5.825f,-5),new Vector3(.8f,.02f,.3f));
                Vector3 platformEye=new Vector3(0,2,0),platformCamera=new Vector3(0,10,-10);
                Require(!RoaRoofCutaway.OccludesPlayer(rib,platformEye,platformCamera)
                    && !RoaRoofCutaway.OccludesPlayer(rib,platformEye-Vector3.up*.7f,platformCamera)
                    && !RoaRoofCutaway.OccludesPlayer(rib,platformEye-Vector3.up*1.4f,platformCamera),
                    "thin-rib regression does not reproduce the three-ray gap");
                Require(RoaRoofCutaway.CameraOccludesPlayer(rib,platformEye,platformCamera),
                    "thin foreground rib still covers the body between camera rays");
                Require(!RoaRoofCutaway.CameraOccludesPlayer(new Bounds(new Vector3(30,5,-5),Vector3.one),platformEye,platformCamera),
                    "unrelated architectural part entered camera cutaway");

                Require(RoaRoofCutaway.AnyFootprintSampleVisible(roof,
                            point => Mathf.Abs(point.x) < 0.01f && Mathf.Abs(point.z) < 0.01f),
                        "visible floor cell did not open the roof");
                Require(!RoaRoofCutaway.AnyFootprintSampleVisible(roof, point => false),
                        "invisible floor opened the roof");

                var projectionRoof = new Bounds(new Vector3(0f, 5f, 0f), new Vector3(4f, 0.4f, 4f));
                Vector3 projectionCamera = new Vector3(0f, 10f, -10f);
                Require(RoaRoofCutaway.ProjectionCoversVisibleGround(
                            projectionRoof, projectionCamera, point => point.z > 8f),
                        "screen projection did not reveal visible ground behind the roof");

                Require(RoaRoofCutaway.ShouldCutaway(roof, player, camera, point => false),
                        "occluding roof did not enter cutaway state");
                Require(!RoaRoofCutaway.ShouldCutaway(roof, new Vector3(20f, 1.12f, 20f), camera,
                                                       point => false),
                        "unrelated roof entered cutaway state");

                // Разрезаемая крыша торгового зала ушла вместе со Старым Климом (33a20ffd),
                // и в данных Кромки таких крыш пока нет. Поэтому вместо одного здания
                // проверяются правило распознавания авторской крыши и условие, без которого
                // разрез бессмыслен; число крыш в данных только сообщается.
                MethodInfo isCutawayRoof = typeof(RoaRoofCutaway).GetMethod("IsCutawayRoof",
                    BindingFlags.NonPublic | BindingFlags.Static);
                Require(isCutawayRoof != null, "authored roof recognition rule is missing");
                bool Recognized(LocationObject entry) => (bool)isCutawayRoof.Invoke(null, new object[] { entry });
                Require(Recognized(new LocationObject { Tags = new List<string> { "roof", "trader-cutaway" } })
                        && Recognized(new LocationObject { Tags = new List<string> { "ROOF-CUTAWAY" } })
                        && Recognized(new LocationObject { Occlusion = new JObject { ["cutaway"] = true } }),
                        "authored cutaway roof is not recognized");
                Require(!Recognized(new LocationObject { Tags = new List<string> { "roof" } })
                        && !Recognized(new LocationObject { Occlusion = new JObject { ["role"] = "roof" } })
                        && !Recognized(null),
                        "roof without a cutaway flag entered the cutaway set");

                // Под разрезаемую крышу заходят и сквозь неё смотрят на пол: твёрдая крыша
                // не пустит игрока внутрь, а перекрывающая обзор оставит его под глухим
                // колпаком (см. RoaAuthoredVision) и не даст видимому полу открыть крышу.
                bool WalkUnder(LocationObject entry) =>
                    string.Equals(entry.Collision, "none", StringComparison.OrdinalIgnoreCase)
                    && RoaAuthoredVision.Resolve(entry) == RoaAuthoredVision.Kind.Clear;
                LocationObject RoofShape(string collision, bool blocksSight) => new LocationObject
                {
                    Tags = new List<string> { "roof", "trader-cutaway" },
                    Collision = collision,
                    Vision = new JObject { ["blocks"] = blocksSight }
                };
                Require(WalkUnder(RoofShape("none", false)),
                        "the retired trade hall roof shape no longer counts as walk-under");
                Require(!WalkUnder(RoofShape("solid", false)) && !WalkUnder(RoofShape("none", true)),
                        "a solid or sight-blocking roof passed as walk-under");

                string locations = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/locations"));
                int authoredCutawayRoofs = 0;
                foreach (string file in Directory.GetFiles(locations, "*.json"))
                {
                    // Match RoaLocationLoader's token conversion, including numeric tile coordinates.
                    LocationDefinition location = JObject.Parse(File.ReadAllText(file)).ToObject<LocationDefinition>();
                    if (location?.Objects == null) continue;
                    foreach (LocationObject entry in location.Objects)
                    {
                        if (entry == null || !Recognized(entry)) continue;
                        authoredCutawayRoofs++;
                        Require(WalkUnder(entry), Path.GetFileNameWithoutExtension(file) + "/" + entry.Id
                            + ": authored cutaway roof blocks movement or sight under it");
                    }
                }

                VerifyMaterialTransition();
                VerifyCircuitEntryGeometry();

                Debug.Log("[КРЫШИ] готово: authored=" + authoredCutawayRoofs
                    + ", alpha=" + RoaRoofCutaway.CutawayOpacity.ToString("0.00")
                    + ", release=" + RoaRoofCutaway.ReleaseDelay.ToString("0.00")
                    + "s, material=transparent→restored");
            }
            catch (Exception error)
            {
                Debug.LogError("[КРЫШИ] ошибка: " + error.Message);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        [MenuItem("Realm of Ashes/Checks/Circuit entry cutaway")]
        public static void RunCircuitEntry()
        {
            VerifyCircuitEntryGeometry();
            VerifyCircuitEntryGeometry("world-cutaway-probe");
            VerifyNativeSurfaceRoles();
            Debug.Log("[CIRCUIT WALL CUTAWAY] PASS: real geometry in Circuit and regular location mode, camera layers and opacity restoration.");
        }

        [MenuItem("Realm of Ashes/Checks/Cutaway texture openings")]
        public static void RunTextureOpenings()
        {
            VerifyTextureOpenings();
            RunCircuitEntry();
        }

        public static void BakeAlphaAndVerifyTextureOpenings()
        {
            RoaWorldCutawayAlphaBaker.Run();
            RunTextureOpenings();
        }

        private static void VerifyTextureOpenings()
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            Require(lit != null, "URP Lit is missing");
            var wall = new GameObject("AlphaClipCutawayProbe");
            var mesh = new Mesh();
            var material = new Material(lit);
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            const string folder = "Assets/Synty/PolygonApocalypse/";
            var authored = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "Prefabs/Props/SM_Prop_Fence_01.prefab");
            Require(authored != null, "stock fence prefab is missing");
            var fence = UnityEngine.Object.Instantiate(authored);
            Material[] opaqueParts = null;
            try
            {
                mesh.vertices = new[] { new Vector3(-4f, 0f, 0f), new Vector3(-4f, 4f, 0f),
                    new Vector3(4f, 4f, 0f), new Vector3(4f, 0f, 0f) };
                mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                mesh.RecalculateBounds();
                var pixels = new Color32[texture.width * texture.height];
                for (int i = 0; i < pixels.Length; ++i)
                    pixels[i] = new Color32(255, 255, 255, (byte)(i % texture.width < 8 ? 0 : 255));
                texture.SetPixels32(pixels);
                texture.Apply();
                material.SetTexture("_BaseMap", texture);
                material.SetFloat("_AlphaClip", 1);
                material.EnableKeyword("_ALPHATEST_ON");
                wall.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = wall.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                var manager = wall.AddComponent<RoaRoofCutaway>();
                var type = typeof(RoaRoofCutaway);
                var fill = type.GetMethod("FillBodyVolume", BindingFlags.Static | BindingFlags.NonPublic);
                var covers = type.GetMethod("CoversFocus", BindingFlags.Instance | BindingFlags.NonPublic);
                var volume = new Plane[5];
                bool Covers(Renderer part, Vector3 feet, Vector3 camera, IReadOnlyList<Material> materials = null)
                    => (bool)fill.Invoke(null, new object[] { volume, feet, camera, 1.7f })
                    && (bool)covers.Invoke(manager, new object[] { part, part.bounds, feet, volume, camera, materials, null });
                bool Panel(float x) => Covers(renderer, new Vector3(x, 0f, 2f), new Vector3(x, 2f, -4f));
                Require(!Panel(-2f), "a viewport through a transparent texture window faded the surface");
                Require(Panel(2f), "the adjacent solid part failed to fade");
                material.SetTextureOffset("_BaseMap", new Vector2(.5f, 0f));
                Require(Panel(-2f) && !Panel(2f), "cutaway ignored material UV offset or texture repeat");

                var stock = fence.GetComponentInChildren<MeshRenderer>();
                Require(stock != null, "stock fence renderer is missing");
                var stockFilter = stock.GetComponent<MeshFilter>();
                Require(stockFilter != null && stockFilter.sharedMesh != null, "stock fence mesh is missing");
                var stockMaterial = stock.sharedMaterial;
                Require(RoaRoofCutaway.UsesCutawayAlphaClip(stockMaterial),
                    "stock fence does not use its alpha-clipped atlas");
                Require(RoaRoofCutaway.TryGetCutawayAlbedo(stockMaterial, out _, out Texture atlas)
                    && atlas is Texture2D image && RoaCutawayAlphaMask.Find(image) != null,
                    "stock fence atlas has no readable or baked mask");
                if (!stockFilter.sharedMesh.isReadable)
                    Require(RoaCutawayGeometryCatalog.TryRead(stockFilter.sharedMesh, out _, out _, out Vector2[] importedUv)
                        && importedUv?.Length == stockFilter.sharedMesh.vertexCount, "stock fence has no baked UV");
                var stockBounds = stock.bounds;
                Material[] stockParts = stock.sharedMaterials;
                opaqueParts = new Material[stockParts.Length];
                for (int i = 0; i < opaqueParts.Length; ++i)
                {
                    if (stockParts[i] == null) continue;
                    var opaque = new Material(stockParts[i]);
                    opaqueParts[i] = opaque;
                    opaque.DisableKeyword("_ALPHATEST_ON");
                    opaque.SetOverrideTag("RenderType", "Opaque");
                    if (opaque.HasProperty("_AlphaClip")) opaque.SetFloat("_AlphaClip", 0f);
                }
                int throughHoles = 0, throughSolid = 0;
                for (int row = 1; row < 20; ++row)
                for (int column = 1; column < 32; ++column)
                {
                    float x = Mathf.Lerp(stockBounds.min.x, stockBounds.max.x, column / 32f);
                    float y = Mathf.Lerp(stockBounds.min.y, stockBounds.max.y, row / 20f);
                    var from = new Vector3(x, y, stockBounds.min.z - .08f);
                    var to = new Vector3(x, y - 0.9f, stockBounds.max.z + 8f);
                    if (!Covers(stock, to, from, opaqueParts)) continue;
                    if (Covers(stock, to, from)) ++throughSolid;
                    else ++throughHoles;
                }
                Require(throughSolid > 0 && throughHoles > 0,
                    $"stock fence needs both blocked and open views (blocked={throughSolid}, open={throughHoles})");
                Debug.Log($"[CUTAWAY TEXTURE] PASS: transparent/solid and shifted/repeating material, stock fence openings={throughHoles}, blockers={throughSolid}.");
            }
            finally
            {
                if (opaqueParts != null)
                    foreach (Material owned in opaqueParts) UnityEngine.Object.DestroyImmediate(owned);
                UnityEngine.Object.DestroyImmediate(fence);
                UnityEngine.Object.DestroyImmediate(wall);
                UnityEngine.Object.DestroyImmediate(mesh);
                UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void VerifyNativeSurfaceRoles()
        {
            const string folder = "Assets/Synty/PolygonApocalypse/Models/";
            var tile = AssetDatabase.LoadAssetAtPath<Mesh>(folder + "SM_Bld_Bunker_Floor_Stone_x2_01.fbx");
            var tank = AssetDatabase.LoadAssetAtPath<Mesh>(folder + "SM_Bld_WaterTank_01.fbx");
            Require(tile != null && tank != null, "native floor/tank models are missing");
            var holder = new GameObject(tile.name);
            try
            {
                var filter = holder.AddComponent<MeshFilter>();
                var renderer = holder.AddComponent<MeshRenderer>();
                filter.sharedMesh = tile;
                Require(!RoaRoofCutaway.IsEnvironmentCandidate(renderer, null), "a native bunker floor entered cutaway");
                filter.sharedMesh = tank;
                holder.name = tank.name;
                Require(RoaRoofCutaway.IsEnvironmentCandidate(renderer, null), "a solid water tank was treated as a water surface");
                if (!tank.isReadable)
                    Require(RoaCutawayGeometryCatalog.TryRead(tank, out var positions, out _) && positions.Length == tank.vertexCount,
                        "native water tank has no exact cutaway geometry");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(holder);
            }
        }

        private static void VerifyCircuitEntryGeometry(string locationId = "coreLabCircuit")
        {
            const string entryId = "room_coreLabCircuit_entry_portal";
            var location = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(
                Path.Combine(Application.dataPath, "../../data/locations/coreLabCircuit.json")));
            location.Id = locationId;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Kromka/CircuitEnvelope/EntryBulkhead.prefab");
            var portal = UnityEngine.Object.Instantiate(prefab);
            portal.name = prefab.name;
            var host = new GameObject("CircuitEntryCutawayProbe");
            try
            {
                portal.transform.SetParent(host.transform);
                portal.transform.position = new Vector3(0f, 0f, -23.2f);
                var wall = portal.GetComponentInChildren<MeshRenderer>();
                var material = wall.sharedMaterial;
                var actor = new GameObject("Player");
                actor.transform.SetParent(host.transform);
                var player = actor.AddComponent<RoaPlayerController>();
                player.enabled = false;
                actor.GetComponent<CharacterController>().height = RoaGameBootstrap.PlayerHeight;
                var camera = new GameObject("Camera");
                camera.transform.SetParent(host.transform);
                var view = camera.AddComponent<Camera>();
                var rig = camera.AddComponent<RoaCameraRig>();
                rig.Target = actor.transform;
                rig.enabled = false;
                var loader = host.AddComponent<RoaLocationLoader>();
                var roots = (Dictionary<string, GameObject>)typeof(RoaLocationLoader)
                    .GetField("_objectRoots", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(loader);
                roots.Add(entryId, portal);
                var cutaway = host.AddComponent<RoaRoofCutaway>();
                cutaway.Configure(null, rig);
                cutaway.SetPlayer(player);
                cutaway.Build(location, loader);
                var update = typeof(RoaRoofCutaway).GetMethod("UpdateVisibleArea", BindingFlags.NonPublic | BindingFlags.Instance);
                float now = 0f;
                void Pose(float x, float z, float yaw)
                {
                    actor.transform.position = new Vector3(x, .94f, z);
                    rig.YawDeg = yaw;
                    rig.SetDistance(11.5f, false);
                    rig.SnapToTarget();
                    for (int i = 0; i < 2; i++)
                        update.Invoke(cutaway, new object[] { .4f, now += .4f });
                }

                Pose(1f, -29f, 45f);
                Require(wall.sharedMaterial == material, "the Circuit entry faded across empty space at arrival");
                Pose(0f, -22.2f, 90f);
                Require(Mathf.Abs(wall.sharedMaterial.GetColor("_BaseColor").a - RoaRoofCutaway.CutawayOpacity) < .01f,
                    "the Circuit entry remained opaque in front of the player");
                int mask = view.cullingMask;
                view.cullingMask &= ~(1 << wall.gameObject.layer);
                Pose(0f, -22.2f, 90f);
                Require(Mathf.Approximately(wall.sharedMaterial.GetColor("_BaseColor").a, 1f),
                    "a surface excluded by the camera mask affected cutaway");
                view.cullingMask = mask;
                Pose(0f, -22.2f, 180f);
                Require(Mathf.Approximately(wall.sharedMaterial.GetColor("_BaseColor").a, 1f)
                    && wall.sharedMaterial.shader == material.shader, "the Circuit entry stayed faded from the clear side");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static void VerifyMaterialTransition()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Require(shader != null, "no lit shader is available for the roof material probe");
            var material = new Material(shader) { name = "Roof cutaway probe" };
            try
            {
                Color original = new Color(0.62f, 0.51f, 0.39f, 0.91f);
                if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", original);
                if (material.HasProperty("_Color")) material.SetColor("_Color", original);
                int originalQueue = material.renderQueue;
                float originalSurface = material.HasProperty("_Surface") ? material.GetFloat("_Surface") : 0f;
                float originalZWrite = material.HasProperty("_ZWrite") ? material.GetFloat("_ZWrite") : 1f;

                Type component = typeof(RoaRoofCutaway);
                Type roofType = component.GetNestedType("Roof", BindingFlags.NonPublic);
                Require(roofType != null, "roof runtime state type is missing");
                object roof = Activator.CreateInstance(roofType, true);
                MethodInfo capture = component.GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo apply = component.GetMethod("ApplyOpacity", BindingFlags.NonPublic | BindingFlags.Static);
                FieldInfo materialsField = roofType.GetField("Materials", BindingFlags.Public | BindingFlags.Instance);
                Require(capture != null && apply != null && materialsField != null,
                        "roof material transition methods are missing");
                var materials = materialsField.GetValue(roof) as IList;
                Require(materials != null, "roof material state list is missing");
                materials.Add(capture.Invoke(null, new object[] { material }));

                apply.Invoke(null, new[] { roof, (object)RoaRoofCutaway.CutawayOpacity });
                Color faded = material.HasProperty("_BaseColor")
                    ? material.GetColor("_BaseColor") : material.GetColor("_Color");
                Require(faded.a <= RoaRoofCutaway.CutawayOpacity + 0.001f,
                        "cutaway material did not receive the expected alpha");
                Require(material.renderQueue == (int)UnityEngine.Rendering.RenderQueue.Transparent,
                        "cutaway material did not enter the transparent render queue");
                Require(material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"),
                        "cutaway material did not enable the URP transparent keyword");
                if (material.HasProperty("_Surface"))
                    Require(Mathf.Approximately(material.GetFloat("_Surface"), 1f),
                            "cutaway material surface is not transparent");
                if (material.HasProperty("_ZWrite"))
                    Require(Mathf.Approximately(material.GetFloat("_ZWrite"), 0f),
                            "cutaway material still writes depth");

                apply.Invoke(null, new[] { roof, (object)1f });
                Color restored = material.HasProperty("_BaseColor")
                    ? material.GetColor("_BaseColor") : material.GetColor("_Color");
                Require(Mathf.Abs(restored.a - original.a) < 0.001f,
                        "roof material alpha was not restored");
                Require(material.renderQueue == originalQueue,
                        "roof material render queue was not restored");
                if (material.HasProperty("_Surface"))
                    Require(Mathf.Approximately(material.GetFloat("_Surface"), originalSurface),
                            "roof material surface was not restored");
                if (material.HasProperty("_ZWrite"))
                    Require(Mathf.Approximately(material.GetFloat("_ZWrite"), originalZWrite),
                            "roof material depth write was not restored");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(material);
            }
        }
    }
}
#endif
