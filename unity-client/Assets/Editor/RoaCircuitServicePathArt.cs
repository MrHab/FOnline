using System;
using System.Collections.Generic;
using System.IO;
using Kromka;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCircuitServicePathArt
    {
        internal const string ObjectName = "CircuitServicePathDetails";
        private const string Folder = "Assets/Art/Kromka/CircuitEntrance/";
        private const int SwatchSize = 16;
        private const int SwatchCount = 8;

        // Metres in Core's XZ frame. The apron turn and the two sides of the
        // plinth catch loose fill. The walked centre and hatch face stay clear.
        private static readonly Vector4[] Stones =
        {
            new(-62.97f, 68.47f, .26f, .105f), new(-63.15f, 68.57f, .12f, .049f),
            new(-62.79f, 68.62f, .11f, .043f), new(-61.84f, 70.79f, .13f, .058f),
            new(-62.20f, 72.14f, .18f, .075f), new(-64.17f, 73.56f, .17f, .068f),
            new(-63.31f, 75.78f, .23f, .106f), new(-63.49f, 75.95f, .10f, .053f),
            new(-65.83f, 77.81f, .28f, .132f), new(-65.92f, 77.98f, .14f, .072f),
            new(-64.12f, 78.04f, .22f, .090f), new(-64.00f, 78.23f, .12f, .048f)
        };

        private static readonly Vector3[] Tufts =
        {
            new(-62.87f, 68.26f, .27f), new(-62.65f, 68.81f, .20f), new(-61.78f, 70.91f, .23f),
            new(-64.23f, 73.71f, .18f), new(-63.28f, 75.99f, .22f),
            new(-65.96f, 77.65f, .30f), new(-64.07f, 78.19f, .26f)
        };

        [MenuItem("Realm of Ashes/Art/Bake Circuit service path details")]
        public static void Bake()
        {
            var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(RoaCircuitStairwell.LocationId));
            var location = Object.FindAnyObjectByType<RoaUnityLocationScene>();
            var ground = location.GroundRenderer.GetComponent<MeshCollider>();
            if (ground == null || ground.sharedMesh == null)
                throw new InvalidOperationException("The Circuit path requires the Core ground surface.");

            float GroundAt(float x, float z)
            {
                if (ground.Raycast(new Ray(new Vector3(x, 6f, z), Vector3.down), out RaycastHit hit, 12f))
                    return hit.point.y;
                throw new InvalidOperationException($"No ground below Circuit path detail at {x}, {z}.");
            }

            Physics.SyncTransforms();
            var shape = new DetailMesh();
            foreach (var stone in Stones)
                shape.Stone(new Vector3(stone.x, GroundAt(stone.x, stone.y), stone.y), stone.z, stone.w);
            foreach (var tuft in Tufts)
                shape.Tuft(new Vector3(tuft.x, GroundAt(tuft.x, tuft.y), tuft.y), tuft.z);
            var mesh = shape.CreateMesh();

            const string meshPath = Folder + ObjectName + ".asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (saved == null)
            {
                AssetDatabase.CreateAsset(mesh, meshPath);
                saved = mesh;
            }
            else
            {
                EditorUtility.CopySerialized(mesh, saved);
                Object.DestroyImmediate(mesh);
            }

            var existing = location.transform.Find(ObjectName);
            var details = existing == null ? new GameObject(ObjectName) : existing.gameObject;
            details.transform.SetParent(location.transform, true);
            details.transform.position = DetailMesh.Origin;
            var filter = details.GetComponent<MeshFilter>() ?? details.AddComponent<MeshFilter>();
            filter.sharedMesh = saved;
            var renderer = details.GetComponent<MeshRenderer>() ?? details.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = BuildMaterial();
            renderer.shadowCastingMode = ShadowCastingMode.Off;

            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save the Circuit path details.");
            Debug.Log($"[CIRCUIT PATH DETAILS] {Stones.Length} stones, {Tufts.Length} tufts, {saved.GetIndexCount(0)/3} triangles, one renderer.");
        }

        private static Material BuildMaterial()
        {
            const string path = Folder + ObjectName + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Simple Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            var palette = material.GetTexture("_BaseMap") as Texture2D;
            if (palette == null || AssetDatabase.GetAssetPath(palette) != path)
            {
                palette = new Texture2D(SwatchSize * SwatchCount, SwatchSize, TextureFormat.RGB24, true)
                {
                    name = "Circuit stone and straw",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear
                };
                AssetDatabase.AddObjectToAsset(palette, material);
            }

            var tones = new Color32[]
            {
                new(119,109,94,255), new(135,128,113,255), new(108,99,87,255), new(141,124,104,255),
                new(157,130,84,255), new(174,147,105,255), new(144,120,81,255), new(166,142,100,255)
            };
            var random = new Random(52);
            for (int swatch = 0; swatch < SwatchCount; ++swatch)
            for (int y = 0; y < SwatchSize; ++y)
            for (int x = 0; x < SwatchSize; ++x)
            {
                float value = Mathf.Lerp(.47f, 1.05f, y / (SwatchSize - 1f));
                value += ((float)random.NextDouble() - .5f) * (swatch < 4 ? .19f : .12f);
                palette.SetPixel(swatch * SwatchSize + x, y, (Color)tones[swatch] * value);
            }
            palette.Apply();
            material.SetTexture("_BaseMap", palette);
            material.SetFloat("_Smoothness", .035f);
            material.SetFloat("_Cull", (float)CullMode.Off);
            // In Simple Lit this property stores the SpecularSource enum: 1 is NoSpecular.
            material.SetFloat("_SpecularHighlights", 1);
            material.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
            material.DisableKeyword("_SPECULAR_COLOR");
            material.DisableKeyword("_SPECGLOSSMAP");
            EditorUtility.SetDirty(palette);
            EditorUtility.SetDirty(material);
            return material;
        }

        private sealed class DetailMesh
        {
            public static readonly Vector3 Origin = new(-64f, 0, 73f);
            private readonly List<Vector3> _vertices = new();
            private readonly List<Vector3> _normals = new();
            private readonly List<Vector2> _uv = new();
            private readonly List<int> _indices = new();
            private readonly Random _random = new(941);

            private float Between(float min, float max) => Mathf.Lerp(min, max, (float)_random.NextDouble());

            private static Vector2 Swatch(int index, float u, float v)
                => new((index + Mathf.Lerp(.16f, .84f, u)) / SwatchCount, Mathf.Lerp(.12f, .88f, v));

            private void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector2 uvA, Vector2 uvB, Vector2 uvC,
                Vector3? lightingNormal = null)
            {
                Vector3 normal = lightingNormal ?? Vector3.Cross(b-a, c-a).normalized;
                for (int i = 0; i < 3; i++)
                {
                    _indices.Add(_vertices.Count+i);
                    _normals.Add(normal);
                }
                _vertices.Add(a-Origin);
                _vertices.Add(b-Origin);
                _vertices.Add(c-Origin);
                _uv.Add(uvA);
                _uv.Add(uvB);
                _uv.Add(uvC);
            }

            public void Stone(Vector3 foot, float span, float height)
            {
                int swatch = _random.Next(4);
                float turn = Between(0, 2*Mathf.PI);
                float depth = span * Between(.30f,.44f);
                var lower = new Vector3[6];
                var shoulder = new Vector3[6];
                var crown = foot + new Vector3(Between(-.17f,.17f)*span,height,Between(-.12f,.12f)*span);
                for (int i = 0; i < lower.Length; i++)
                {
                    float angle = turn - i * Mathf.PI / 3f + Between(-.16f,.16f);
                    float radius = Between(.82f,1.12f);
                    var rim = new Vector3(Mathf.Cos(angle)*span*.5f,0,Mathf.Sin(angle)*depth) * radius;
                    lower[i] = foot + rim * .90f - Vector3.up * .016f;
                    shoulder[i] = foot + rim * Between(.67f,.97f) + Vector3.up * height * Between(.38f,.67f);
                }
                for (int i = 0; i < lower.Length; ++i)
                {
                    int j = (i+1) % lower.Length;
                    Vector2 baseA = Swatch(swatch,.12f,.04f), baseB = Swatch(swatch,.87f,.08f);
                    Vector2 rimA = Swatch(swatch,.15f,.52f), rimB = Swatch(swatch,.91f,.60f);
                    Triangle(lower[i], lower[j], shoulder[i], baseA, baseB, rimA);
                    Triangle(lower[j], shoulder[j], shoulder[i], baseB, rimB, rimA);
                    Triangle(shoulder[i], shoulder[j], crown, rimA, rimB, Swatch(swatch,.51f,1));
                }
            }

            public void Tuft(Vector3 foot, float height)
            {
                float turn = Between(0,Mathf.PI*2);
                for (int i = 0; i < 8; ++i)
                {
                    float azimuth = turn + i * 2.39996f + Between(-.32f,.32f);
                    var along = new Vector3(Mathf.Cos(azimuth), 0, Mathf.Sin(azimuth));
                    var side = new Vector3(-along.z, 0, along.x);
                    var root = foot + along * Between(.008f,.037f) - Vector3.up * .007f;
                    float stem = height * Between(.54f,1f);
                    var bend = root + Vector3.up*(stem*.56f) + along*(stem*.19f);
                    var tip = root + Vector3.up*stem + along*(stem*Between(.32f,.83f));
                    int swatch = 4 + _random.Next(4);
                    Vector2 uvRootA = Swatch(swatch,.27f,0), uvRootB = Swatch(swatch,.73f,0);
                    Vector2 uvBendA = Swatch(swatch,.19f,.52f), uvBendB = Swatch(swatch,.80f,.52f);
                    // Bent, tapered blades with upward lighting on both faces.
                    var normal = (Vector3.up - along*.31f).normalized;
                    Triangle(root-side*.006f,root+side*.006f,bend-side*.008f,uvRootA,uvRootB,uvBendA,normal);
                    Triangle(root+side*.006f,bend+side*.008f,bend-side*.008f,uvRootB,uvBendB,uvBendA,normal);
                    Triangle(bend-side*.008f,bend+side*.008f,tip,uvBendA,uvBendB,Swatch(swatch,.5f,1),normal);
                }
            }

            public Mesh CreateMesh()
            {
                var mesh = new Mesh { name = ObjectName };
                mesh.SetVertices(_vertices);
                mesh.SetNormals(_normals);
                mesh.SetUVs(0,_uv);
                mesh.SetTriangles(_indices,0);
                return mesh;
            }
        }
    }
}
