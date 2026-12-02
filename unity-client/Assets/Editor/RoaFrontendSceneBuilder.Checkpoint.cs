using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaFrontendSceneBuilder
    {
        private const string CheckpointArt = ArtFolder + "/Checkpoint/";
        private const float CheckpointDepth = -18.8f;
        private const float CheckpointTruckYaw = -75f;
        private static readonly Vector2 CheckpointTruck = new Vector2(4.16f, -2.90f);
        private static readonly Vector3 CanopyLamp = new Vector3(1.25f, 2.60f, -14.53f);
        private static readonly Vector3 EntranceLamp = new Vector3(-2.01f, 3.03f, -18.23f);
        private static readonly Vector3 AnnexLamp = new Vector3(-10.56f, 2.21f, -11.85f);

        private static void BuildCheckpoint(Transform set, Camera artwork)
        {
            var sky = CheckpointTexture("StormValley", 2048, TextureWrapMode.Clamp);
            var asphalt = CheckpointTexture("CrackedRoad", 1024, TextureWrapMode.Repeat);
            var skyMaterial = CheckpointMaterial("Valley", Shader.Find("Universal Render Pipeline/Unlit"));
            skyMaterial.SetTexture("_BaseMap", sky);
            skyMaterial.SetTextureScale("_BaseMap", new Vector2(-1, 1));
            skyMaterial.SetTextureOffset("_BaseMap", new Vector2(1, 0));
            var backdrop = new CheckpointMesh();
            backdrop.Quad(new Vector3(0, 11.5f, -70), Vector3.right * 140, Vector3.up * 49);
            AttachCheckpointMesh(set, "DistantValley", backdrop, skyMaterial, false);

            var roadMaterial = CheckpointMaterial("Wet asphalt", CheckpointShader("CheckpointRoad"));
            roadMaterial.SetTexture("_Road", asphalt);
            roadMaterial.SetTexture("_Sky", sky);
            float radians = CheckpointTruckYaw * Mathf.Deg2Rad;
            roadMaterial.SetVector("_Truck", new Vector4(CheckpointTruck.x, CheckpointTruck.y, Mathf.Sin(radians), Mathf.Cos(radians)));
            roadMaterial.SetVector("_Canopy", new Vector4(CanopyLamp.x, CanopyLamp.y, CanopyLamp.z, 1.05f));
            roadMaterial.SetVector("_Gate", new Vector4(EntranceLamp.x, EntranceLamp.y, EntranceLamp.z, .92f));
            roadMaterial.SetVector("_Annex", new Vector4(AnnexLamp.x, AnnexLamp.y, AnnexLamp.z, .78f));
            var road = new CheckpointMesh();
            var roadLevels = new[] { -58f, -25f, -19f, -7f, 14f };
            for (int section = 1; section < roadLevels.Length; section++)
            {
                float back = roadLevels[section - 1], front = roadLevels[section];
                var start = new Vector3(0, CheckpointGroundLevel(back), back);
                var end = new Vector3(0, CheckpointGroundLevel(front), front);
                road.Quad((start + end) * .5f, Vector3.left * 116, end - start, 1f);
            }
            AttachCheckpointMesh(set, "RoadAndPuddles", road, roadMaterial, false);

            const string rodin = ArtFolder + "/Rodin/";
            Grounded(rodin + "CaravanCargoTruck.prefab", set, "CaravanCargoTruck", CheckpointTruck.x, CheckpointTruck.y, CheckpointTruckYaw);
            Transform tower = Grounded(rodin + "CaravanWatchtower.prefab", set, "CaravanWatchtower", 5.46f, -11.4f, -14f).transform;

            BuildCheckpointArchitecture(set, tower);
            LightCheckpointWatchtower(set, tower, artwork, roadMaterial);
            Grounded("Props/SM_Prop_Barrier_Concrete_01.prefab", set, "GuardRailBarrier", 1.82f, -14.15f, 1f, CheckpointGroundLevel(-14.15f));
            Grounded("Props/SM_Prop_BarrelStack_01_Tarp.prefab", set, "CoveredFreight", -11.82f, -10.3f, -9f, CheckpointGroundLevel(-10.3f));
            Grounded("Props/SM_Prop_Barrel_Old_01.prefab", set, "RainBarrel", -10.98f, -9.48f, 18f, CheckpointGroundLevel(-9.48f));

            var key = new Vector3(-1.6f, 7.8f, 3.3f);
            Spot(set, "OvercastKey", key, new Vector3(3.2f, 1.7f, -7.5f), new Color(.69f, .81f, 1f), 91f, 29f, 114f, true);
            Spot(set, "OvercastRim", new Vector3(-.2f, 9.5f, -13.1f), new Vector3(5, 3.3f, -16.7f),
                new Color(.59f, .75f, 1f), 41f, 27f, 118f, false);
            WarmCheckpointLight(set, "GuardSodium", CanopyLamp, new Vector3(.81f, .51f, -17.39f), 19f);
            WarmCheckpointLight(set, "GateSodium", EntranceLamp, new Vector3(-1.63f, .64f, -20.01f), 14f);
            WarmCheckpointLight(set, "AnnexSodium", AnnexLamp, new Vector3(-12.15f, .5f, -12.68f), 16f);
        }

        private static void WarmCheckpointLight(Transform set, string name, Vector3 lens, Vector3 target, float power)
        {
            Spot(set, name, lens - Vector3.up * .09f, target, new Color(1f, .55f, .22f), power, 10.5f, 108f, false);
        }

        private static void LightCheckpointWatchtower(Transform set, Transform tower, Camera artwork, Material road)
        {
            // These points are on the diffuser and the forward glass of the authored Rodin mesh.
            var lamp = tower.TransformPoint(new Vector3(.17f, 5.59f, 1.306f));
            var projector = tower.TransformPoint(new Vector3(-.915f, 6.929f, 1.041f));
            var lampAim = tower.TransformDirection(new Vector3(0f, -1f, -.34f).normalized);
            var projectorNormal = tower.TransformDirection(new Vector3(-.023f, 0f, 1f).normalized);

            var source = tower.GetComponentInChildren<MeshFilter>();
            var wash = new GameObject("Watchtower luminaires", typeof(MeshFilter), typeof(MeshRenderer));
            wash.transform.SetParent(source.transform, false);
            wash.GetComponent<MeshFilter>().sharedMesh = source.sharedMesh;
            var material = CheckpointMaterial("Tower lamp spill", CheckpointShader("CheckpointTowerWash"));
            Vector3 position = source.transform.InverseTransformPoint(lamp);
            Vector3 lens = source.transform.InverseTransformPoint(projector);
            material.SetVector("_Lamp", new Vector4(position.x, position.y, position.z, 1.64f));
            material.SetVector("_Aim", source.transform.InverseTransformDirection(lampAim));
            material.SetVector("_SearchlightLens", new Vector4(lens.x, lens.y, lens.z, .139f));
            material.SetVector("_SearchlightNormal", source.transform.InverseTransformDirection(projectorNormal));
            var renderer = wash.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            Vector3 beamStart = set.InverseTransformPoint(projector + projectorNormal * .04f);
            const float targetDepth = -2.20f;
            var beamEnd = new Vector3(.24f, CheckpointGroundLevel(targetDepth), targetDepth);
            Vector3 beamAxis = beamEnd - beamStart;
            float beamLength = beamAxis.magnitude;
            Vector3 direction = beamAxis / beamLength;
            const float glassRadius = .112f;
            const float poolRadius = .84f;
            float slope = (poolRadius - glassRadius) / beamLength;
            float spotAngle = 2f * Mathf.Atan(poolRadius / beamLength) * Mathf.Rad2Deg;
            Spot(set, "Roof searchlight", beamStart, beamEnd, new Color(.88f, .94f, 1f), 32f, beamLength + 1.8f, spotAngle, false);
            road.SetVector("_SearchlightSource", new Vector4(beamStart.x, beamStart.y, beamStart.z, glassRadius));
            road.SetVector("_SearchlightAxis", new Vector4(direction.x, direction.y, direction.z, slope));

            // The account stage always renders from this authored camera. Its depth buffer occludes the beam at solid props.
            Vector3 view = set.InverseTransformPoint(artwork.transform.position) - (beamStart + beamEnd) * .5f;
            Vector3 side = Vector3.Cross(direction, view).normalized;
            var beam = new CheckpointMesh();
            beam.TaperedQuad(beamStart, beamEnd, side * glassRadius, side * poolRadius);
            var beamMaterial = CheckpointMaterial("Searchlight haze", CheckpointShader("CheckpointSearchlightHaze"));
            beamMaterial.SetVector("_HazeOrigin", new Vector4(beamStart.x, beamStart.y, beamStart.z, glassRadius));
            beamMaterial.SetVector("_HazeAxis", new Vector4(direction.x, direction.y, direction.z, 1f / beamLength));
            beamMaterial.SetVector("_HazeSide", new Vector4(side.x, side.y, side.z, poolRadius));
            AttachCheckpointMesh(set, "SearchlightHaze", beam, beamMaterial, false);
        }

        private static float CheckpointGroundLevel(float z)
        {
            return -1.11f * Mathf.InverseLerp(-7f, -19f, z) - .22f * Mathf.InverseLerp(-19f, -25f, z);
        }

        private static void CheckpointFoundation(CheckpointMesh mesh, float x, float z, float width, float depth, float top)
        {
            float bottom = CheckpointGroundLevel(z - depth * .5f) - .03f;
            mesh.Box(new Vector3(x, (top + bottom) * .5f, z), new Vector3(width, top - bottom, depth));
        }

        private static void BuildCheckpointArchitecture(Transform set, Transform tower)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            // Preserve the wall lighting in the low WebGL profile with its one vertex-light budget.
            var concrete = CheckpointMaterial("Stained concrete", CheckpointShader("CheckpointConcrete"));
            concrete.SetTexture("_BaseMap", CheckpointTexture("StainedConcrete", 1024, TextureWrapMode.Repeat));
            concrete.SetVector("_Canopy", new Vector4(CanopyLamp.x, CanopyLamp.y, CanopyLamp.z, 3.18f));
            concrete.SetVector("_Gate", new Vector4(EntranceLamp.x, EntranceLamp.y, EntranceLamp.z, 2.45f));
            concrete.SetVector("_Annex", new Vector4(AnnexLamp.x, AnnexLamp.y, AnnexLamp.z, 3.01f));

            var steel = CheckpointMetal("Dark iron", new Color(.24f, .275f, .31f), .38f, lit);
            var roof = CheckpointMetal("Wet galvanized roof", new Color(.31f, .354f, .411f), .54f, lit);
            var timber = CheckpointMetal("Wet verge and timber", new Color(.238f, .209f, .137f), 0f, lit);
            var paint = CheckpointMetal("Faded barrier paint", new Color(.81f, .66f, .43f), .03f, lit);
            var rust = CheckpointMetal("Faded oxide paint", new Color(.46f, .236f, .105f), .18f, lit);

            var masonry = new CheckpointMesh();
            CheckpointFoundation(masonry, tower.localPosition.x, tower.localPosition.z, 2.63f, 2.4f, .022f);
            CheckpointFoundation(masonry, 8.7f, CheckpointDepth, 17.6f, .92f, 4.4f);
            CheckpointFoundation(masonry, -15.75f, CheckpointDepth, 9.8f, .92f, 5f);
            masonry.Box(new Vector3(-5.65f, 4.85f, CheckpointDepth), new Vector3(10.55f, .93f, 1.06f));
            foreach (float x in new[] { -.65f, -10.65f, 3.08f, 7.3f, 11.55f, 15.6f })
            {
                float height = x <= 0f ? 5.28f : 4.30f;
                CheckpointFoundation(masonry, x, CheckpointDepth + .23f, .66f, 1.22f, height);
                masonry.Box(new Vector3(x, height, CheckpointDepth + .23f), new Vector3(.79f, .17f, 1.29f));
            }
            CheckpointFoundation(masonry, -14.32f, -14.98f, 5.96f, 5.84f, 8.36f);
            CheckpointFoundation(masonry, 2.5f, -17.95f, 3.96f, .26f, 3.28f);
            CheckpointFoundation(masonry, -12.72f, -11.82f, 4.85f, 2.58f, .32f);
            AttachCheckpointMesh(set, "ConcreteGateAndAnnex", masonry, concrete);

            var supports = new CheckpointMesh();
            var cladding = new CheckpointMesh();
            CheckpointCanopy(supports, cladding, 2.4f, 5.55f, -17.96f, -14.1f, 3.14f, .28f);
            CheckpointCanopy(supports, cladding, -13.09f, 5.69f, -13.03f, -9.4f, 2.61f, .48f);
            CheckpointFoundation(supports, 2.87f, -17.77f, .96f, .12f, 2.38f);
            supports.Box(new Vector3(2.61f, 1.12f, -17.69f), new Vector3(.15f, .057f, .048f));
            supports.Box(new Vector3(1.86f, 1.57f, -17.7f), new Vector3(.31f, .43f, .14f));
            supports.Beam(new Vector3(1.86f, 1.78f, -17.75f), new Vector3(1.86f, 3.28f, -17.75f), .045f);
            supports.Box(new Vector3(-12.57f, 1.48f, -12.02f), new Vector3(1.07f, 2.55f, .14f));
            for (float x = -14.8f; x < -11.4f; x += 1.12f)
            {
                supports.Box(new Vector3(x, 6.13f, -12.03f), new Vector3(.82f, 1.23f, .096f));
                supports.Box(new Vector3(x, 6.13f, -11.97f), new Vector3(.044f, 1.23f, .067f));
            }
            const float bottomRail = 3.59f;
            const float topRail = 4.40f;
            supports.Beam(new Vector3(-.92f, bottomRail, CheckpointDepth + .35f), new Vector3(-10.31f, bottomRail, CheckpointDepth + .35f), .112f);
            supports.Beam(new Vector3(-.92f, topRail, CheckpointDepth + .35f), new Vector3(-10.31f, topRail, CheckpointDepth + .35f), .098f);
            for (int bay = 0; bay < 10; bay++)
            {
                float from = -.94f - bay * .934f;
                float lower = bay % 2 == 0 ? bottomRail : topRail;
                supports.Beam(new Vector3(from, lower, CheckpointDepth + .35f), new Vector3(from - .934f, topRail + bottomRail - lower, CheckpointDepth + .35f), .064f);
            }
            supports.Beam(CanopyLamp + Vector3.up * .056f, new Vector3(CanopyLamp.x, 3.29f, CanopyLamp.z), .054f);
            supports.Beam(EntranceLamp + Vector3.up * .056f, new Vector3(EntranceLamp.x, bottomRail, CheckpointDepth + .35f), .059f);
            supports.Beam(AnnexLamp + Vector3.up * .056f, new Vector3(AnnexLamp.x, 2.97f, AnnexLamp.z), .058f);
            AttachCheckpointMesh(set, "CorrugatedCanopies", cladding, roof);

            var side = new CheckpointMesh();
            for (int post = 0; post < 8; post++)
            {
                float z = -21.2f + post * 1.78f;
                float x = -10.2f + post * .035f;
                float ground = CheckpointGroundLevel(z);
                side.Box(new Vector3(x, ground + .48f, z), new Vector3(.16f, .96f, .16f));
                if (post == 7) continue;
                for (int rail = 0; rail < 2; rail++)
                {
                    float y = .37f + rail * .32f;
                    float nextZ = z + 1.78f;
                    SagCheckpointCable(supports, new Vector3(x, ground + y, z),
                        new Vector3(x + .035f, CheckpointGroundLevel(nextZ) + y, nextZ), .123f, .028f, 4);
                }
            }
            float barrierHeight = CheckpointGroundLevel(-20.95f);
            side.Box(new Vector3(-1.93f, .57f + barrierHeight, -20.95f), new Vector3(.38f, 1.14f, .42f));
            side.Box(new Vector3(-7.48f, .51f + barrierHeight, -20.95f), new Vector3(.20f, 1.02f, .23f));
            var stripes = new CheckpointMesh();
            var basePaint = new CheckpointMesh();
            for (int stripe = 0; stripe < 11; stripe++)
            {
                var colour = stripe % 2 == 0 ? basePaint : stripes;
                colour.Box(new Vector3(-2.36f - stripe * .484f, 1.01f + barrierHeight, -20.96f), new Vector3(.488f, .115f, .13f));
            }
            AttachCheckpointMesh(set, "FencePostsAndBarrier", side, timber);
            AttachCheckpointMesh(set, "BarrierLightBands", basePaint, paint);
            AttachCheckpointMesh(set, "BarrierDarkBands", stripes, rust);

            Vector3 mastA = set.InverseTransformPoint(tower.TransformPoint(new Vector3(-.7f, 6.44f, .2f)));
            var mastB = new Vector3(-.57f, 6.36f, -18.82f);
            var mastC = new Vector3(-10.5f, 7.08f, -18.65f);
            supports.Beam(mastB - Vector3.up * 1.06f, mastB + Vector3.up * .16f, .072f);
            supports.Beam(mastC - Vector3.up * 1.71f, mastC + Vector3.up * .17f, .071f);
            for (int wire = 0; wire < 3; wire++)
            {
                Vector3 drop = Vector3.down * wire * .126f;
                SagCheckpointCable(supports, mastA + drop, mastB + drop, .75f + wire * .10f, .033f, 12);
                SagCheckpointCable(supports, mastB + drop, mastC + drop, .61f + wire * .10f, .033f, 14);
            }
            AttachCheckpointMesh(set, "SteelworkAndCabling", supports, steel);

            var lamps = new CheckpointMesh();
            var shades = new CheckpointMesh();
            var glows = new CheckpointMesh();
            foreach (Vector3 lens in new[] { CanopyLamp, EntranceLamp, AnnexLamp })
            {
                shades.Shade(lens + Vector3.up * .021f, .25f, .173f, .11f);
                lamps.Shade(lens, .214f, .143f, .044f);
                glows.Quad(lens + Vector3.forward * .18f, Vector3.right * 1.43f, Vector3.up * .95f);
            }
            AttachCheckpointMesh(set, "SodiumShades", shades, roof);
            var lensMaterial = CheckpointMaterial("Sodium lenses", Shader.Find("Universal Render Pipeline/Unlit"));
            lensMaterial.SetColor("_BaseColor", new Color(1f, .79f, .43f));
            AttachCheckpointMesh(set, "SodiumFixtures", lamps, lensMaterial, false);
            var glowMaterial = CheckpointMaterial("Sodium glow", CheckpointShader("CheckpointLamp"));
            glowMaterial.SetColor("_Color", new Color(.86f, .35f, .09f, .56f));
            AttachCheckpointMesh(set, "SodiumHalos", glows, glowMaterial, false);

            BuildCheckpointVerge(set, timber);
        }

        private static void CheckpointCanopy(CheckpointMesh supports, CheckpointMesh cladding, float x, float width,
            float back, float front, float height, float slope)
        {
            float left = x + width * .5f - .17f;
            float right = x - width * .5f + .17f;
            foreach (float edge in new[] { left, right })
            {
                var foot = new Vector3(edge, CheckpointGroundLevel(front - .16f), front - .16f);
                supports.Beam(foot, new Vector3(edge, height, front - .16f), .117f);
                supports.Beam(new Vector3(edge, height - .8f, front - .16f), new Vector3(edge, height - .01f, front - .98f), .079f);
            }
            supports.Beam(new Vector3(left, height - .09f, front), new Vector3(right, height - .09f, front), .139f);
            for (int rafter = 0; rafter <= 4; rafter++)
            {
                float u = Mathf.Lerp(left, right, rafter * .25f);
                supports.Beam(new Vector3(u, height + slope - .065f, back), new Vector3(u, height - .065f, front), .10f);
            }
            Quaternion pitch = Quaternion.Euler(Mathf.Atan2(slope, front - back) * Mathf.Rad2Deg, 0, 0);
            float length = Vector2.Distance(new Vector2(back, height + slope), new Vector2(front, height));
            cladding.Box(new Vector3(x, height + slope * .5f, (back + front) * .5f), new Vector3(width, .073f, length), pitch);
            int corrugations = Mathf.CeilToInt(width / .113f);
            for (int rib = 0; rib < corrugations; rib++)
            {
                float u = x - width * .5f + (rib + .5f) * width / corrugations;
                cladding.Box(new Vector3(u, height + slope * .5f + .051f, (back + front) * .5f),
                    new Vector3(.039f, .050f, length + .018f), pitch);
            }
        }

        private static void SagCheckpointCable(CheckpointMesh mesh, Vector3 a, Vector3 b, float sag, float width, int pieces)
        {
            Vector3 previous = a;
            for (int part = 1; part <= pieces; part++)
            {
                float t = part / (float)pieces;
                Vector3 point = Vector3.Lerp(a, b, t) - Vector3.up * (4 * sag * t * (1 - t));
                mesh.Beam(previous, point, width);
                previous = point;
            }
        }

        private static void BuildCheckpointVerge(Transform set, Material material)
        {
            var verge = new CheckpointMesh();
            var random = new System.Random(18431);
            for (int clump = 0; clump < 138; clump++)
            {
                float x = clump % 3 == 0 ? -9.1f - (float)random.NextDouble() * 2.8f : 6.2f + (float)random.NextDouble() * 4.7f;
                float z = Mathf.Lerp(-24.4f, 2.0f, (float)random.NextDouble());
                float lift = Mathf.Lerp(.06f, .24f, (float)random.NextDouble());
                for (int blade = 0; blade < 5; blade++)
                {
                    float turn = (float)random.NextDouble() * Mathf.PI * 2f;
                    Vector3 horizontal = new Vector3(Mathf.Cos(turn), 0, Mathf.Sin(turn));
                    Vector3 root = new Vector3(x, CheckpointGroundLevel(z) + .015f, z) + horizontal * (blade * .026f);
                    verge.Quad(root + Vector3.up * (lift * .5f), horizontal * .019f, Vector3.up * lift + horizontal * .091f);
                }
            }
            AttachCheckpointMesh(set, "VergeGrass", verge, material, false);
        }

        private static Texture2D CheckpointTexture(string name, int maximum, TextureWrapMode wrap)
        {
            string path = CheckpointArt + name + ".png";
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
                throw new InvalidOperationException("Missing checkpoint texture: " + path);
            if (importer.maxTextureSize != maximum || importer.wrapMode != wrap || importer.anisoLevel != 4 || importer.npotScale != TextureImporterNPOTScale.None)
            {
                importer.maxTextureSize = maximum;
                importer.wrapMode = wrap;
                importer.anisoLevel = 4;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static Shader CheckpointShader(string name) => AssetDatabase.LoadAssetAtPath<Shader>(CheckpointArt + name + ".shader");

        private static Material CheckpointMaterial(string name, Shader shader)
        {
            if (!shader) throw new InvalidOperationException("Missing checkpoint shader for " + name);
            string path = CheckpointArt + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            material.shader = shader;
            EditorUtility.SetDirty(material);
            return material;
        }

        private static Material CheckpointMetal(string name, Color colour, float metallic, Shader shader)
        {
            Material material = CheckpointMaterial(name, shader);
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Smoothness", .28f);
            return material;
        }

        private static void AttachCheckpointMesh(Transform parent, string name, CheckpointMesh geometry, Material material, bool shadows = true)
        {
            string path = CheckpointArt + name + ".asset";
            var asset = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (asset == null)
            {
                asset = new Mesh { name = name };
                geometry.Write(asset);
                AssetDatabase.CreateAsset(asset, path);
            }
            else
            {
                geometry.Write(asset);
                EditorUtility.SetDirty(asset);
            }
            var obj = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            obj.transform.SetParent(parent, false);
            obj.GetComponent<MeshFilter>().sharedMesh = asset;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }

        // Bake one mesh per material. The camera stage carries no simulation or per-piece draw calls.
        private sealed class CheckpointMesh
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Vector2> uv = new List<Vector2>();
            private readonly List<int> indices = new List<int>();

            public void Quad(Vector3 centre, Vector3 horizontal, Vector3 vertical, float tile = 0f)
            {
                Vector3 corner = centre - (horizontal + vertical) * .5f;
                Vector2 span = tile > 0f ? new Vector2(horizontal.magnitude / tile, vertical.magnitude / tile) : Vector2.one;
                AddQuad(corner, corner + horizontal, corner + horizontal + vertical, corner + vertical, span);
            }

            public void TaperedQuad(Vector3 start, Vector3 end, Vector3 startingSide, Vector3 endingSide)
            {
                AddQuad(start - startingSide, start + startingSide, end + endingSide, end - endingSide, Vector2.one);
            }

            private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 span)
            {
                int first = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                uv.Add(Vector2.zero);
                uv.Add(new Vector2(span.x, 0));
                uv.Add(span);
                uv.Add(new Vector2(0, span.y));
                indices.Add(first);
                indices.Add(first + 1);
                indices.Add(first + 2);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 3);
            }

            public void Box(Vector3 centre, Vector3 size) => Box(centre, size, Quaternion.identity);

            public void Box(Vector3 centre, Vector3 size, Quaternion rotation)
            {
                Vector3 x = rotation * Vector3.right * size.x;
                Vector3 y = rotation * Vector3.up * size.y;
                Vector3 z = rotation * Vector3.forward * size.z;
                Quad(centre + x * .5f, -z, y, 2.15f);
                Quad(centre - x * .5f, z, y, 2.15f);
                Quad(centre + y * .5f, x, -z, 2.15f);
                Quad(centre - y * .5f, x, z, 2.15f);
                Quad(centre + z * .5f, x, y, 2.15f);
                Quad(centre - z * .5f, -x, y, 2.15f);
            }

            public void Beam(Vector3 a, Vector3 b, float width)
            {
                Vector3 direction = b - a;
                Box((a + b) * .5f, new Vector3(width, width, direction.magnitude + width * .22f),
                    Quaternion.FromToRotation(Vector3.forward, direction));
            }

            public void Shade(Vector3 centre, float radiusX, float radiusZ, float height)
            {
                const int sides = 18;
                for (int side = 0; side < sides; side++)
                {
                    float angle = 2f * Mathf.PI * side / sides;
                    float next = 2f * Mathf.PI * (side + 1) / sides;
                    Vector3 a = new Vector3(Mathf.Cos(angle) * radiusX, 0, Mathf.Sin(angle) * radiusZ);
                    Vector3 b = new Vector3(Mathf.Cos(next) * radiusX, 0, Mathf.Sin(next) * radiusZ);
                    Triangle(centre, centre + a, centre + b);
                    Vector3 high = centre + Vector3.up * height;
                    Triangle(centre + b, centre + a, high + .62f * a);
                    Triangle(centre + b, high + .62f * a, high + .62f * b);
                }
            }

            private void Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                int first = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                uv.Add(Vector2.zero); uv.Add(Vector2.right); uv.Add(Vector2.up);
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
            }

            public void Write(Mesh mesh)
            {
                mesh.Clear();
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uv);
                mesh.SetTriangles(indices, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
            }
        }
    }
}
