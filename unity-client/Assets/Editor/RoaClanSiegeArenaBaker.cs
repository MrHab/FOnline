using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Repeatable native scene for the private, off-map 80 m siege instance.</summary>
    public static class RoaClanSiegeArenaBaker
    {
        private const string ScenePath = "Assets/Scenes/Kromka/Locations/clanSiege.unity";
        private const string MaterialRoot = "Assets/Art/Kromka/ClanSiegeArena";
        private const string ObjectiveFontSource = "Assets/Resources/RealmUi/Fonts/NotoSans.ttf";
        private const string ObjectiveFontPath = MaterialRoot + "/SiegeObjectiveFont.ttf";
        private static readonly string[] ObjectiveTitles = { "ПРОХОД", "ЯДРО", "РЕЛЕ А", "РЕЛЕ Б", "РЕЛЕ В" };
        private static Font _objectiveFont;
        private static int _decorIndex;
        private static int _finishIndex;
        private static Material _wallFinish, _wallWear, _wallJoint, _dust;

        [MenuItem("Кромка/Авторинг/Пересобрать Контур осады")]
        public static void Run()
        {
            string rootPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string definitionPath = Path.Combine(rootPath, "data/locations/clanSiege.json");
            JObject definition = JObject.Parse(File.ReadAllText(definitionPath));
            JObject recipe = JObject.Parse(File.ReadAllText(Path.Combine(rootPath, "data/kromka/clan-siege-arena.json")));
            Require((string)definition["id"] == "clanSiege" && (string)recipe["id"] == "clanSiege", "arena identity");
            Require((int)definition["map"]["width"] == 80 && (int)definition["map"]["depth"] == 80, "80 m map");
            string[] ids = { "wall_n", "wall_w", "wall_e", "relay_a", "relay_b", "relay_c",
                "siege_gate", "command_core", "attacker_rally", "defender_rally" };
            var rows = ((JArray)definition["objects"]).OfType<JObject>()
                .ToDictionary(row => (string)row["id"], StringComparer.Ordinal);
            Require(rows.Count == ids.Length && ids.All(rows.ContainsKey), "ten original scene IDs");
            Require((bool)definition["privateInstance"] && (bool)definition["noGlobalMap"]
                && (string)definition["pvpMode"] == "pvp" && !(bool)definition["respawnAllowed"], "private PvP rules");

            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Art/Kromka/ClanSiegeArena"));
            AssetDatabase.Refresh();
            _objectiveFont = PrepareObjectiveFont();
            Hash128 objectiveAtlasHash = _objectiveFont.material.mainTexture.imageContentsHash;
            _decorIndex = 0;
            _finishIndex = 0;
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("KromkaLocation_clanSiege");
            var authoring = root.AddComponent<KromkaLocationAuthoring>();
            var runtime = root.AddComponent<RoaUnityLocationScene>();
            Transform staticRoot = Child(root.transform, "StaticContent_EDITABLE");
            Transform anchors = Child(root.transform, "DynamicAnchors_EDITABLE");
            Transform arrival = Child(anchors, "PlayerArrival");
            Transform migration = Child(anchors, "MigrationArrival_SAFE");
            arrival.localPosition = new Vector3(1, .05f, -29);
            migration.localPosition = arrival.localPosition;
            arrival.gameObject.AddComponent<KromkaSpawnAuthoring>().Configure("clanSiege-arrival", KromkaSpawnKind.PlayerArrival, "", 1);
            migration.gameObject.AddComponent<KromkaSpawnAuthoring>().Configure("clanSiege-migration", KromkaSpawnKind.MigrationArrival, "", 1);

            Material soil = Mat("Siege_Soil", ColorOf(recipe, "soil"), .1f);
            _wallFinish = Mat("Siege_ExteriorConcrete", new Color(.71f, .69f, .61f), .06f);
            _wallWear = Mat("Siege_ExteriorWear", new Color(.43f, .40f, .33f), .04f);
            _wallJoint = Mat("Siege_ExteriorJoint", new Color(.30f, .29f, .25f), .02f);
            _dust = DustMaterial();
            Material concrete = Mat("Siege_Concrete", ColorOf(recipe, "concrete"), .16f);
            Material track = Mat("Siege_Track", ColorOf(recipe, "track"), .15f);
            Material warning = Mat("Siege_Warning", ColorOf(recipe, "warning"), .1f);
            Material attacker = Mat("Siege_Attacker", ColorOf(recipe, "attacker"), .12f);
            Material defender = Mat("Siege_Defender", ColorOf(recipe, "defender"), .12f);
            GameObject ground = Solid("Ground_EDITABLE", staticRoot, new Vector3(0, -.3f, 0),
                new Vector3(80, .5f, 80), soil, true);
            ground.AddComponent<KromkaPlacedObjectAuthoring>().Configure("clanSiege-ground", "ground",
                "terrain", new[] { "off_map", "siege" }, false, false, false);
            // Paint and narrow concrete service pads are visual only. Gameplay uses the flat ground collider.
            Paint(Solid("ServiceLane", staticRoot, new Vector3(0, -.044f, -4),
                new Vector3(5.8f, .012f, 69), track, false));
            Paint(Solid("DefenderYard", staticRoot, new Vector3(0, -.042f, 14),
                new Vector3(27, .012f, 18), concrete, false));
            foreach (float z in new[] { -26f, -18f, -3f, 8f, 24f })
                Paint(Solid("LaneJoint", staticRoot, new Vector3(0, -.03f, z),
                    new Vector3(5.8f, .015f, .12f), warning, false));

            DustMargin("ServiceLaneDust", staticRoot, new Vector2(0, -4), 5.8f, 69f, -.029f, .35f, .65f);
            DustMargin("DefenderYardDust", staticRoot, new Vector2(0, 14), 27f, 18f, -.027f, .30f, .60f);
            // Narrow recessed construction joints, with no collision or extra combat cover.
            Material seam = Mat("Siege_PadJoint", new Color(.39f, .38f, .32f), .03f);
            for (int joint = -2; joint <= 2; joint++)
                Solid("YardPanelJoint", staticRoot, new Vector3(joint * 4.5f, -.029f, 14),
                    new Vector3(.035f, .003f, 17.7f), seam, false);
            foreach (float z in new[] { 9.5f, 14f, 18.5f })
                Solid("YardPanelJoint", staticRoot, new Vector3(0, -.029f, z),
                    new Vector3(26.7f, .003f, .035f), seam, false);

            var markers = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                JObject row = rows[id];
                float x = (float)row["position"]["x"], z = (float)row["position"]["z"];
                GameObject marker = new GameObject(id);
                marker.transform.SetParent(staticRoot, false);
                marker.transform.localPosition = new Vector3(x, 0, z);
                bool wall = id.StartsWith("wall_", StringComparison.Ordinal) || id == "siege_gate";
                bool rally = id.EndsWith("_rally", StringComparison.Ordinal);
                marker.AddComponent<KromkaPlacedObjectAuthoring>().Configure(id,
                    (string)row["model"], wall ? "wall" : rally ? "rally" : "objective",
                    ((JArray)row["tags"]).Values<string>().ToArray(), !rally,
                    !rally, wall, false);
                marker.AddComponent<RoaUnityLocationObject>().Configure(id);
                markers.Add(id, marker);
            }

            string wallPrefab = (string)recipe["wallPrefab"];
            foreach (JObject wall in ((JArray)recipe["walls"]).OfType<JObject>())
            {
                string id = (string)wall["id"];
                foreach (JObject run in ((JArray)wall["runs"]).OfType<JObject>())
                    WallRun(markers[id].transform, wallPrefab, (string)run["axis"],
                        (float)run["from"], (float)run["to"], (float)run["fixed"]);
            }
            // A high lintel names the gate without closing the 8 m breach at player height.
            Solid("GateLintel", markers["siege_gate"].transform,
                new Vector3(0, 3.35f, 0), new Vector3(8f, .38f, .5f), track, false);
            foreach (float side in new[] { -1f, 1f })
                Solid("GateWarningPost", markers["siege_gate"].transform,
                    new Vector3(side * 3.9f, 1.5f, 0), new Vector3(.14f, 3f, .14f), warning, false);
            ObjectiveSign(markers["siege_gate"].transform, "ПРОХОД", warning, track, 4.06f, 3.2f);

            foreach (JProperty entry in ((JObject)recipe["objectPrefabs"]).Properties())
            {
                string id = entry.Name;
                Transform holder = markers[id].transform;
                if (id.EndsWith("_rally", StringComparison.Ordinal))
                {
                    // Lights face into the arena; the 80 m ground ends at z=±40.
                    float zOffset = (id == "attacker_rally" ? 1f : -1f) * (float)recipe["floodlightOffset"];
                    Native(holder, (string)entry.Value, new Vector3(-13, 0, zOffset), 0, false);
                    Native(holder, (string)entry.Value, new Vector3(13, 0, zOffset), 180, false);
                    Ring(holder, id == "attacker_rally" ? attacker : defender, 7.5f);
                }
                else
                {
                    Native(holder, (string)entry.Value, Vector3.zero, 0, true);
                    float cabinetWidth = id == "command_core" ? .62f : 1.03f;
                    Solid("ControlCabinet", holder, new Vector3(0, .95f, .075f),
                        new Vector3(cabinetWidth, 1.9f, .13f), track, false);
                    Solid("ControlDisplay", holder, new Vector3(0, 1.44f, -.006f),
                        new Vector3(cabinetWidth * .82f, .48f, .025f),
                        id == "command_core" ? defender : warning, false);
                    Solid("ControlFootplate", holder, new Vector3(0, -.027f, 0),
                        new Vector3(1.85f, .022f, 1.6f), concrete, false);
                    DustMargin("ControlFootplateDust", holder, new Vector2(holder.position.x, holder.position.z),
                        1.85f, 1.6f, -.011f, .12f, .28f);
                    string label = id == "command_core" ? "ЯДРО" :
                        id == "relay_a" ? "РЕЛЕ А" : id == "relay_b" ? "РЕЛЕ Б" : "РЕЛЕ В";
                    if (id == "command_core")
                        Solid("CoreNameplateSupport", holder, new Vector3(0, 3.2f, .06f),
                            new Vector3(.055f, 2.05f, .055f), track, false);
                    ObjectiveSign(holder, label, id == "command_core" ? defender : warning,
                        track, id == "command_core" ? 4.25f : 3.06f, 2.15f);
                    Ring(holder, id == "command_core" ? defender : warning, 2.75f);
                }
            }
            foreach (JObject cover in ((JArray)recipe["cover"]).OfType<JObject>())
            {
                string owner = (string)cover["owner"];
                Vector3 point = new Vector3((float)cover["x"], 0, (float)cover["z"]);
                Native(markers[owner].transform, (string)recipe["coverPrefab"],
                    point - markers[owner].transform.position, (float)cover["rotationY"], true);
            }
            // These are scene markers only; authoritative spawn waves remain server.js.
            for (int lane = 0; lane < 7; lane++)
            {
                float x = (lane - 3) * 2.2f;
                Spawn(anchors, "AttackerLane_" + lane, KromkaSpawnKind.ClanAttacker, x, -30);
                Spawn(anchors, "DefenderLane_" + lane, KromkaSpawnKind.ClanDefender, x, 31);
            }
            Transform sun = Child(root.transform, "Sun_AUTHORED");
            sun.localRotation = Quaternion.Euler(52, -32, 0);
            Light light = sun.gameObject.AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.05f;
            light.color = new Color(1f, .84f, .68f); light.shadows = LightShadows.Soft;
            authoring.ConfigureIdentity("clanSiege", "Контур осады", KromkaLocationKind.ClanBase, KromkaMacroRegion.OffMap);
            authoring.ConfigurePresentation("industrialSiege", "industrialDust", 0,
                new[] { "Каскад", "частный контур осады", "ретрансляторы" });
            authoring.ConfigureRoots(staticRoot, anchors, arrival, migration);
            runtime.Configure("clanSiege", null, ground.GetComponent<Renderer>(), true);
            Require(authoring.Validate(out string error), error);
            Require(_objectiveFont.material.mainTexture.imageContentsHash == objectiveAtlasHash,
                "arena glyph atlas changed while creating labels");
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
            bool sceneOnly = Environment.GetEnvironmentVariable("ROA_SIEGE_SCENE_ONLY") == "1";
            if (!sceneOnly)
            {
                int exported = KromkaWorldSceneExporter.ExportPlacedObjects(scene, ids);
                Require(exported == ids.Length, "ten exported markers");
                definition = JObject.Parse(File.ReadAllText(definitionPath));
                definition["unityScene"] = ScenePath;
                definition["runtimeMode"] = "unity-authored";
                File.WriteAllText(definitionPath, definition.ToString(Formatting.Indented) + "\n");
            }
            // The full-world builder can enumerate every location. This narrow baker
            // only appends its private scene, even when other location scenes have
            // not been baked yet in this checkout.
            if (!EditorBuildSettings.scenes.Any(item => item.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes
                    .Concat(new[] { new EditorBuildSettingsScene(ScenePath, true) }).ToArray();
            AssetDatabase.SaveAssets();
            Debug.Log("[SIEGE ARENA] Saved 80 m private scene, 10 original IDs, 14 spawn lanes"
                + (sceneOnly ? "; source definition held frozen." : " and scene collision export."));
        }

        private static void WallRun(Transform owner, string prefab, string axis, float from, float to, float fixedCoord)
        {
            Require(axis == "x" || axis == "z", "wall axis");
            GameObject asset = Prefab(prefab);
            Bounds bounds = AssetBounds(asset);
            bool longX = bounds.size.x >= bounds.size.z;
            float length = Mathf.Max(bounds.size.x, bounds.size.z);
            Require(length > .5f && length < 15f, "native wall section length");
            int count = Mathf.Max(1, Mathf.FloorToInt((to - from) / length));
            float occupied = count * length;
            float cursor = from + (to - from - occupied) * .5f + length * .5f;
            float yaw = axis == "x" ? (longX ? 0f : 90f) : (longX ? 90f : 0f);
            for (int index = 0; index < count; index++)
            {
                Vector3 world = axis == "x" ? new Vector3(cursor + index * length, 0, fixedCoord)
                    : new Vector3(fixedCoord, 0, cursor + index * length);
                Native(owner, prefab, world - owner.position, yaw, true);
                WallFinish(owner, world, axis, length, Mathf.Min(bounds.size.x, bounds.size.z), bounds.size.y);
            }
        }


        // These owned facing layers sit outside the original native wall bounds.
        // Native renderer TRS, import scale and every original collider are retained.
        private static void WallFinish(Transform owner, Vector3 world, string axis, float length, float depth, float height)
        {
            var face = Child(owner, "ExteriorConcreteFinish_" + (++_finishIndex));
            face.localPosition = world - owner.position;
            face.localRotation = Quaternion.Euler(0, axis == "x" ? 0 : 90, 0);
            // Native blank concrete is the reverse local -Z face on every section; yaw maps it to -X for z-runs.
            float side = -1f;
            float offset = side * (depth * .5f + .014f);
            DetailSolid("ConcreteFacing", face, new Vector3(0, height * .5f, offset),
                new Vector3(length - .045f, height - .04f, .018f), _wallFinish);
            DetailSolid("ConcreteFootWear", face, new Vector3(0, .14f, offset + side * .012f),
                new Vector3(length - .04f, .28f, .014f), _wallWear);
            DetailSolid("ConcreteTopJoint", face, new Vector3(0, height - .10f, offset + side * .012f),
                new Vector3(length - .04f, .032f, .014f), _wallJoint);
            // The existing native sections establish the spacing; no replacement/scaling.
            foreach (float x in new[] { -length * .5f + .055f, length * .5f - .055f })
                DetailSolid("ConcreteSectionJoint", face, new Vector3(x, height * .5f, offset + side * .012f),
                    new Vector3(.035f, height - .07f, .014f), _wallJoint);
            DustMargin("WallSoilContact", owner, new Vector2(world.x, world.z),
                axis == "x" ? length : depth, axis == "x" ? depth : length,
                -.035f, .04f, .46f);
        }

        private static void DetailSolid(string name, Transform parent, Vector3 position, Vector3 scale, Material material)
        {
            GameObject detail = Solid(name, parent, position, scale, material, false);
            Mesh original = detail.GetComponent<MeshFilter>().sharedMesh;
            Mesh mesh = UnityEngine.Object.Instantiate(original);
            mesh.name = "SiegeFinish_" + (++_finishIndex);
            Vector3[] vertices = mesh.vertices, normals = mesh.normals;
            Vector2[] uv = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 v = Vector3.Scale(vertices[i], scale);
                uv[i] = Mathf.Abs(normals[i].z) > .5f ? new Vector2(v.x, v.y) * .5f
                    : Mathf.Abs(normals[i].y) > .5f ? new Vector2(v.x, v.z) * .5f
                    : new Vector2(v.z, v.y) * .5f;
            }
            mesh.uv = uv;
            detail.GetComponent<MeshFilter>().sharedMesh = PersistFinishMesh(mesh);
        }

        private static Mesh PersistFinishMesh(Mesh candidate)
        {
            string path = MaterialRoot + "/" + candidate.name + ".asset";
            Mesh saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (saved == null) { AssetDatabase.CreateAsset(candidate, path); return candidate; }
            // Keep the asset GUID and object identity stable across repeat authoring.
            EditorUtility.CopySerialized(candidate, saved);
            UnityEngine.Object.DestroyImmediate(candidate);
            EditorUtility.SetDirty(saved);
            return saved;
        }

        private static Material DustMaterial()
        {
            string path = MaterialRoot + "/Siege_ContactDust.mat";
            Shader shader = Shader.Find("Realm of Ashes/Siege Contact Dust");
            Require(shader != null, "owned contact dust shader");
            Material saved = AssetDatabase.LoadAssetAtPath<Material>(path);
            Material result = saved ?? new Material(shader) { name = "Siege_ContactDust" };
            result.shader = shader;
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                "Assets/Resources/RealmOfAshes/Ground/dry_ground_01_albedo.jpg");
            Require(texture != null, "contact dust source texture");
            result.SetTexture("_BaseMap", texture);
            result.SetColor("_BaseColor", new Color(.86f, .78f, .65f, .92f));
            if (saved == null) AssetDatabase.CreateAsset(result, path); else EditorUtility.SetDirty(result);
            return result;
        }

        private static void DustMargin(string name, Transform parent, Vector2 center,
            float width, float depth, float y, float inward, float outward)
        {
            var vertices = new List<Vector3>(); var uv = new List<Vector2>();
            var colors = new List<Color>(); var triangles = new List<int>();
            for (int edge = 0; edge < 4; edge++)
            {
                bool alongX = edge < 2;
                float side = edge % 2 == 0 ? -1f : 1f;
                float length = alongX ? width : depth;
                int count = Mathf.Max(1, Mathf.CeilToInt(length / .8f));
                for (int station = 0; station <= count; station++)
                {
                    float t = station * length / count - length * .5f;
                    // Deterministic, bounded uneven shoulder; no Random or wall-clock state.
                    float uneven = .85f + .15f * Mathf.Sin(t * 2.17f + center.x * .43f + center.y * .31f + edge);
                    for (int ring = 0; ring < 3; ring++)
                    {
                        float margin = ring == 0 ? -inward : ring == 1 ? 0f : outward * uneven;
                        Vector2 point = alongX ? center + new Vector2(t, side * (depth * .5f + margin))
                            : center + new Vector2(side * (width * .5f + margin), t);
                        vertices.Add(parent.InverseTransformPoint(new Vector3(point.x, y, point.y)));
                        uv.Add(point * .5f);
                        // Zero-alpha boundaries make the real hard paint edge disappear progressively.
                        colors.Add(new Color(1, 1, 1, ring == 1 ? .78f : 0f));
                    }
                    if (station == 0) continue;
                    int current = vertices.Count - 3, previous = current - 3;
                    for (int ring = 0; ring < 2; ring++)
                    {
                        triangles.Add(previous + ring); triangles.Add(current + ring); triangles.Add(current + ring + 1);
                        triangles.Add(previous + ring); triangles.Add(current + ring + 1); triangles.Add(previous + ring + 1);
                    }
                }
            }
            Mesh mesh = new Mesh { name = "SiegeFinish_" + (++_finishIndex) };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
            var holder = Child(parent, name);
            holder.gameObject.AddComponent<MeshFilter>().sharedMesh = PersistFinishMesh(mesh);
            var renderer = holder.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _dust;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Require(holder.GetComponentsInChildren<Collider>().Length == 0, "visual-only soil contact " + name);
        }

        private static void Native(Transform parent, string prefab, Vector3 localPosition, float yaw, bool collide)
        {
            GameObject asset = Prefab(prefab);
            Bounds native = AssetBounds(asset);
            var holder = new GameObject(prefab + "_" + (++_decorIndex));
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = localPosition;
            holder.transform.localRotation = Quaternion.Euler(0, yaw, 0);
            GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(asset, holder.scene);
            model.transform.SetParent(holder.transform, false);
            model.transform.localPosition = new Vector3(-native.center.x, -native.min.y, -native.center.z);
            foreach (Collider old in model.GetComponentsInChildren<Collider>(true)) old.enabled = false;
            if (collide)
            {
                BoxCollider box = holder.AddComponent<BoxCollider>();
                box.center = new Vector3(0, native.size.y * .5f, 0);
                box.size = native.size;
            }
        }

        private static GameObject Prefab(string name)
        {
            string path = AssetDatabase.FindAssets(name + " t:Prefab", new[] { "Assets/Synty/PolygonApocalypse/Prefabs" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .SingleOrDefault(p => Path.GetFileNameWithoutExtension(p) == name);
            Require(path != null, "native prefab " + name);
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        private static Bounds AssetBounds(GameObject asset)
        {
            GameObject probe = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            probe.transform.position = Vector3.zero;
            probe.transform.rotation = Quaternion.identity;
            var renderers = probe.GetComponentsInChildren<Renderer>(true);
            Require(renderers.Length > 0, "native renderer " + asset.name);
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            UnityEngine.Object.DestroyImmediate(probe);
            return bounds;
        }

        private static void Ring(Transform parent, Material material, float radius)
        {
            for (int side = 0; side < 16; side++)
            {
                float angle = side * Mathf.PI * 2f / 16f;
                var strip = Solid("ObjectiveRing", parent,
                    new Vector3(Mathf.Sin(angle) * radius, -.026f, Mathf.Cos(angle) * radius),
                    new Vector3(.12f, .018f, .72f), material, false);
                strip.transform.localRotation = Quaternion.Euler(0, angle * Mathf.Rad2Deg, 0);
            }
        }

        private static void ObjectiveSign(Transform parent, string title, Material ink,
            Material backing, float height, float width)
        {
            // A high panel does not change the XZ collision footprint of an objective.
            Solid("ObjectiveNameplate", parent, new Vector3(0, height, 0),
                new Vector3(width, .58f, .09f), backing, false);
            Font font = _objectiveFont;
            Require(font != null && !font.dynamic && ObjectiveTitles.Contains(title),
                "persisted static objective font and registered title");
            Material labelMaterial = OneSidedText(font);
            foreach (float side in new[] { -1f, 1f })
            {
                var label = new GameObject("ObjectiveLabel_" + title).AddComponent<TextMesh>();
                label.transform.SetParent(parent, false);
                label.transform.localPosition = new Vector3(0, height, side * .054f);
                // TextMesh's front faces local -Z; the negative/positive faces
                // need opposite rotations or one camera sees mirrored Cyrillic.
                label.transform.localRotation = Quaternion.Euler(0, side < 0 ? 0 : 180, 0);
                label.text = title;
                label.font = font;
                label.anchor = TextAnchor.MiddleCenter;
                label.alignment = TextAlignment.Center;
                label.fontSize = 64;
                label.characterSize = .14f;
                label.color = ink.color;
                label.GetComponent<MeshRenderer>().sharedMaterial = labelMaterial;
            }
        }

        private static Font PrepareObjectiveFont()
        {
            // Keep the shared UI font dynamic. Arena labels get an independent,
            // source-derived static import whose complete glyph atlas is persisted.
            // RequestCharactersInTexture on the shared font made saved labels depend
            // on whichever UI/probe happened to populate its dynamic atlas first.
            Require(AssetDatabase.LoadAssetAtPath<Font>(ObjectiveFontSource) != null,
                "bundled Noto Sans objective font source");
            string sourcePath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ObjectiveFontSource));
            string targetPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ObjectiveFontPath));
            bool sourceChanged = false;
            if (!File.Exists(targetPath))
            {
                Require(AssetDatabase.CopyAsset(ObjectiveFontSource, ObjectiveFontPath),
                    "copy source font for static arena labels");
            }
            else
            {
                byte[] source = File.ReadAllBytes(sourcePath);
                if (!source.SequenceEqual(File.ReadAllBytes(targetPath)))
                {
                    File.WriteAllBytes(targetPath, source);
                    AssetDatabase.ImportAsset(ObjectiveFontPath, ImportAssetOptions.ForceUpdate);
                    sourceChanged = true;
                }
            }
            var importer = AssetImporter.GetAtPath(ObjectiveFontPath) as TrueTypeFontImporter;
            Require(importer != null, "static objective font importer");
            string glyphs = new string(string.Concat(ObjectiveTitles).Distinct().OrderBy(c => c).ToArray());
            bool changed = sourceChanged || importer.fontTextureCase != FontTextureCase.CustomSet
                || importer.fontSize != 64 || importer.customCharacters != glyphs
                || importer.fontRenderingMode != FontRenderingMode.Smooth
                || importer.characterPadding != 1 || importer.characterSpacing != 0
                || importer.includeFontData || !importer.shouldRoundAdvanceValue
                || (importer.fontReferences != null && importer.fontReferences.Length != 0);
            if (changed)
            {
                importer.fontTextureCase = FontTextureCase.CustomSet;
                importer.fontSize = 64;
                importer.customCharacters = glyphs;
                importer.fontRenderingMode = FontRenderingMode.Smooth;
                importer.characterPadding = 1;
                importer.characterSpacing = 0;
                importer.includeFontData = false;
                importer.shouldRoundAdvanceValue = true;
                importer.fontReferences = Array.Empty<Font>();
                importer.SaveAndReimport();
            }
            Font font = AssetDatabase.LoadAssetAtPath<Font>(ObjectiveFontPath);
            Require(font != null && !font.dynamic && font.fontSize == 64,
                "static 64 px arena font");
            Texture atlas = font.material != null ? font.material.mainTexture : null;
            Require(atlas != null && AssetDatabase.Contains(atlas)
                && AssetDatabase.GetAssetPath(atlas) == ObjectiveFontPath,
                "persisted arena glyph atlas from own font import");
            foreach (char glyph in glyphs)
            {
                Require(font.GetCharacterInfo(glyph, out CharacterInfo info, 64, FontStyle.Normal)
                    && info.advance > 0, "static arena glyph U+" + ((int)glyph).ToString("X4"));
            }
            Debug.Log("[SIEGE STATIC FONT] " + ObjectiveFontPath + "; glyphs=" + glyphs.Length
                + "; atlas=" + atlas.width + "x" + atlas.height + "; content=" + atlas.imageContentsHash);
            return font;
        }

        private static Material OneSidedText(Font font)
        {
            string path = MaterialRoot + "/Siege_OneSidedText.mat";
            Shader shader = Shader.Find("Realm of Ashes/Siege One Sided Text");
            Require(shader != null, "one-sided objective text shader");
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader) { name = "Siege_OneSidedText" };
                AssetDatabase.CreateAsset(material, path);
            }
            material.shader = shader;
            material.SetTexture("_MainTex", font.material.mainTexture);
            material.SetColor("_Color", Color.white);
            EditorUtility.SetDirty(material);
            return material;
        }

        private static void Spawn(Transform parent, string name, KromkaSpawnKind kind, float x, float z)
        {
            Transform point = Child(parent, name);
            point.localPosition = new Vector3(x, .05f, z);
            point.gameObject.AddComponent<KromkaSpawnAuthoring>().Configure(name, kind, "", .5f);
        }

        private static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            return child.transform;
        }

        private static GameObject Solid(string name, Transform parent, Vector3 position, Vector3 scale,
            Material material, bool collider)
        {
            GameObject solid = GameObject.CreatePrimitive(PrimitiveType.Cube);
            solid.name = name; solid.transform.SetParent(parent, false);
            solid.transform.localPosition = position; solid.transform.localScale = scale;
            solid.GetComponent<Renderer>().sharedMaterial = material;
            if (!collider) UnityEngine.Object.DestroyImmediate(solid.GetComponent<Collider>());
            return solid;
        }

        private static void Paint(GameObject ignored) { }

        private static Material Mat(string name, Color color, float smoothness)
        {
            string path = MaterialRoot + "/" + name + ".mat";
            Material old = AssetDatabase.LoadAssetAtPath<Material>(path);
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material material = old ?? new Material(shader) { name = name };
            // The worn trail remains darker than the soil, without a nearly black board-strip.
            material.color = name == "Siege_Track" ? Color.Lerp(color, new Color(.64f, .57f, .46f), .32f) : color;
            material.SetFloat("_Smoothness", smoothness);
            string texture = name == "Siege_Concrete" || name.StartsWith("Siege_Exterior", StringComparison.Ordinal)
                ? "dirty_concrete_albedo.jpg"
                : name == "Siege_Track" ? "rocky_trail_albedo.jpg"
                : name == "Siege_Soil" ? "dry_ground_01_albedo.jpg" : null;
            if (texture != null)
            {
                Texture2D albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    "Assets/Resources/RealmOfAshes/Ground/" + texture);
                Require(albedo != null, "surface texture " + texture);
                material.SetTexture("_BaseMap", albedo);
                material.SetTextureScale("_BaseMap", name.StartsWith("Siege_Exterior", StringComparison.Ordinal)
                    ? Vector2.one : name == "Siege_Track"
                    ? new Vector2(2, 14) : name == "Siege_Concrete"
                        ? new Vector2(6, 4) : new Vector2(10, 10));
            }
            if (old == null) AssetDatabase.CreateAsset(material, path);
            else EditorUtility.SetDirty(material);
            return material;
        }

        private static Color ColorOf(JObject recipe, string key)
        {
            Require(ColorUtility.TryParseHtmlString((string)recipe["palette"][key], out Color color), "palette " + key);
            return color;
        }

        private static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException("[SIEGE ARENA] " + reason);
        }
    }
}
