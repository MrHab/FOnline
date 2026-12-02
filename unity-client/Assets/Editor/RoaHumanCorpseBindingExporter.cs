#if UNITY_EDITOR
// Staging source. Copy into Assets/Editor only for an explicit authoring run;
// this file is deliberately kept outside Unity's imported Assets tree.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Exports the two approved human bodies and all 42 current wearable Mesh
    /// assets in one Editor pass. It never changes a model, scale or Assets file.
    /// Run via -executeMethod RealmOfAshes.EditorTools.RoaHumanCorpseBindingExporter.RunBatch
    /// after staging this source in Assets/Editor. Then run the offline transfer
    /// script against Library/human-corpse-bindings/geometry.json.
    /// </summary>
    public static class RoaHumanCorpseBindingExporter
    {
        const string Fbx = "Assets/Synty/PolygonApocalypse/Models/Characters.fbx";
        const string ResourceRoot = "RealmOfAshes/ArmorLayers/";
        static readonly string[] Armor = { "leather", "metalArmor", "ballisticVest", "combatArmor",
            "heavyArmor", "hazmatSuit", "energySuit" };
        static readonly string[] Boots = { "boots", "scoutBoots", "reinforcedBoots", "assaultBoots" };

        static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        static string Output => Path.Combine(Root, "Library", "human-corpse-bindings");

        public static void RunBatch()
        {
            string fixturePath = Path.Combine(Root, "Library", "creature-skin-training-human.json");
            string catalogPath = Path.Combine(Application.dataPath, "Resources", "RealmOfAshes",
                "CorpseBindings", "catalog.json");
            if (!File.Exists(fixturePath) || !File.Exists(catalogPath))
                throw new FileNotFoundException("Approved human training and catalog are required");
            JObject fixture = JObject.Parse(File.ReadAllText(fixturePath));
            JObject catalog = JObject.Parse(File.ReadAllText(catalogPath));
            string sourceSha = Sha(File.ReadAllBytes(Path.Combine(Root, Fbx)));
            Require((string)fixture["sourceSHA256"] == sourceSha, "Character FBX differs from approved fixture");
            var approved = ((JArray)catalog["entries"]).OfType<JObject>()
                .Where(entry => ((string)entry["key"]).StartsWith("human|", StringComparison.Ordinal))
                .ToDictionary(entry => (string)entry["key"]);
            Require(approved.Count == 2, "Exactly two approved human bindings are required");
            var profile = RoaHybridRagdoll.Find("human");
            Require(profile != null, "Human physics profile is unavailable");
            string profileSha = Sha(Encoding.UTF8.GetBytes(JsonUtility.ToJson(profile)));
            var output = new JObject { ["schema"] = "roa.humanCorpseGeometry.v2",
                ["canonicalSpace"] = "approved-root-bindpose-rebased",
                ["source"] = (string)fixture["source"], ["sourceSHA256"] = sourceSha,
                ["profileSHA256"] = profileSha,
                ["approvedFixtureSHA256"] = Sha(File.ReadAllBytes(fixturePath)),
                ["meshes"] = new JArray() };
            var meshes = (JArray)output["meshes"];

            foreach (bool female in new[] { false, true })
            {
                string body = female ? "female_medium" : "male_medium";
                string sex = female ? "female" : "male";
                SkinnedMeshRenderer naked = Body(RoaApocalypseModels.Character(body));
                Mesh nakedMesh = RoaCorpseMeshes.Readable(naked.sharedMesh);
                Require(nakedMesh != null && nakedMesh.isReadable, sex + " body is unreadable");
                string nakedKey = "human|" + RoaCorpseMeshes.Key(nakedMesh);
                Require(approved.TryGetValue(nakedKey, out JObject original),
                    sex + " body is not the approved binding source: " + nakedKey);
                Require((string)original["geometrySHA256"] == Hex(RoaCorpseMeshes.Fingerprint(nakedMesh))
                    && (string)original["profileSHA256"] == profileSha
                    && (string)original["sourceSHA256"] == sourceSha,
                    sex + " approved binding fingerprints changed");
                JObject training = ((JArray)fixture["meshes"]).OfType<JObject>()
                    .Single(entry => (string)entry["key"] == nakedKey);
                Matrix4x4 canonical = Matrix((JArray)training["canonicalFromSource"]);
                string[] physical = BindingBones((string)original["path"]);
                meshes.Add(Capture(sex, "naked", nakedMesh, naked, nakedMesh, naked,
                    canonical, physical, nakedKey));

                foreach (string name in new[] { "base_", "base_no_feet_", "body_no_feet_" })
                    meshes.Add(Capture(sex, "mask", Layer(name + body), naked, nakedMesh, naked,
                        canonical, physical, nakedKey));

                foreach (string armor in Armor)
                {
                    SkinnedMeshRenderer donor = Body(RoaApocalypseModels.CharacterOutfit(female, armor));
                    meshes.Add(Capture(sex, "garment", Layer(armor + "_" + body), donor, nakedMesh, naked,
                        canonical, physical, nakedKey));
                    meshes.Add(Capture(sex, "garment_full", Layer(armor + "_full_" + body), donor, nakedMesh, naked,
                        canonical, physical, nakedKey));
                }
                foreach (string boots in Boots)
                {
                    var pair = RoaApocalypseModels.Footwear(boots);
                    Require(pair != null, "Missing footwear model: " + boots);
                    SkinnedMeshRenderer donor = Body(female ? pair.femalePrefab : pair.malePrefab);
                    meshes.Add(Capture(sex, "footwear", Layer("footwear_" + boots + "_" + body),
                        donor, nakedMesh, naked, canonical, physical, nakedKey));
                }
            }
            Require(meshes.Count == 44, "Expected two naked and 42 wearable meshes");
            Require(meshes.OfType<JObject>().Select(entry => (string)entry["key"]).Distinct().Count() == 44,
                "Human binding keys are not unique");
            Directory.CreateDirectory(Output);
            string target = Path.Combine(Output, "geometry.json");
            string pending = target + ".pending";
            File.WriteAllText(pending, output.ToString(Formatting.None), new UTF8Encoding(false));
            if (File.Exists(target)) File.Delete(target);
            File.Move(pending, target);
            Debug.Log("[Human corpse authoring] Exported 44 real meshes to " + target);
        }

        static JObject Capture(string sex, string kind, Mesh mesh, SkinnedMeshRenderer donor,
            Mesh approvedMesh, SkinnedMeshRenderer approvedRenderer, Matrix4x4 approvedCanonical,
            string[] physical, string approvedKey)
        {
            Require(mesh != null && mesh.isReadable && mesh.subMeshCount == 1,
                sex + " " + kind + " mesh is missing, unreadable or multi-material");
            Mesh native = RoaCorpseMeshes.Readable(donor.sharedMesh);
            Require(native != null && native.isReadable && native.vertexCount == mesh.vertexCount,
                mesh.name + " differs from its donor vertex layout");
            Require(mesh.bindposes.Length == donor.bones.Length, mesh.name + " donor rig length mismatch");
            var names = donor.bones.Select(bone => bone == null ? "" : bone.name).ToArray();
            Require(names.Length == names.Distinct().Count() && physical.All(names.Contains),
                mesh.name + " lacks approved physical bone names");
            int approvedRoot = Array.FindIndex(approvedRenderer.bones,
                bone => bone != null && bone.name == "Root");
            int targetRoot = Array.FindIndex(donor.bones,
                bone => bone != null && bone.name == "Root");
            Require(approvedRoot >= 0 && targetRoot >= 0,
                mesh.name + " has no shared Root bind pose");
            Matrix4x4 canonical = approvedCanonical *
                approvedMesh.bindposes[approvedRoot].inverse * mesh.bindposes[targetRoot];
            Vector3[] raw = mesh.vertices, donorRaw = native.vertices;
            float donorError = 0f;
            for (int i = 0; i < raw.Length; i++)
                donorError = Mathf.Max(donorError, Vector3.Distance(raw[i], donorRaw[i]));
            Require(donorError < 0.000002f, mesh.name + " vertex order differs from its native donor");
            Matrix4x4[] nativeBind = native.bindposes, layerBind = mesh.bindposes;
            Require(nativeBind.Length == layerBind.Length, mesh.name + " donor bind count changed");
            for (int i = 0; i < layerBind.Length; i++)
                for (int element = 0; element < 16; element++)
                    Require(Mathf.Abs(nativeBind[i][element] - layerBind[i][element]) < 0.000002f,
                        mesh.name + " donor bind pose changed");
            var vertices = new JArray();
            foreach (Vector3 point in raw)
            {
                Vector3 canonicalPoint = canonical.MultiplyPoint3x4(point);
                vertices.Add(new JArray(canonicalPoint.x, canonicalPoint.y, canonicalPoint.z));
            }
            var bindposes = new JArray();
            foreach (Matrix4x4 matrix in mesh.bindposes)
            {
                var values = new JArray();
                for (int row = 0; row < 4; row++)
                    for (int column = 0; column < 4; column++) values.Add(matrix[row, column]);
                bindposes.Add(values);
            }
            string key = "human|" + RoaCorpseMeshes.Key(mesh);
            string assetPath = AssetDatabase.GetAssetPath(mesh);
            string assetFile = string.IsNullOrEmpty(assetPath) ? "" : Path.Combine(Root, assetPath);
            return new JObject { ["sex"] = sex, ["kind"] = kind, ["key"] = key,
                ["approvedSourceKey"] = approvedKey, ["meshName"] = mesh.name,
                ["assetPath"] = assetPath, ["assetSHA256"] = File.Exists(assetFile)
                    ? Sha(File.ReadAllBytes(assetFile)) : "",
                ["vertexCount"] = raw.Length, ["geometrySHA256"] = Hex(RoaCorpseMeshes.Fingerprint(mesh)),
                ["sourceBoneNames"] = JArray.FromObject(names),
                ["physicalBoneNames"] = JArray.FromObject(physical),
                ["sourceBindposes"] = bindposes, ["canonicalFromSource"] = Values(canonical),
                ["vertices"] = vertices, ["triangles"] = JArray.FromObject(mesh.triangles),
                ["donorMesh"] = native.name, ["donorVertexErrorMetres"] = donorError };
        }

        static Mesh Layer(string name)
        {
            Mesh mesh = Resources.Load<Mesh>(ResourceRoot + name);
            Require(mesh != null, "Missing authored armor layer: " + name);
            return mesh;
        }

        static SkinnedMeshRenderer Body(GameObject prefab)
        {
            Require(prefab != null, "Missing human model prefab");
            foreach (SkinnedMeshRenderer renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (renderer.name == prefab.name) return renderer;
            throw new InvalidOperationException("Missing native body renderer in " + prefab.name);
        }

        static string[] BindingBones(string path)
        {
            TextAsset file = Resources.Load<TextAsset>(path);
            Require(file != null, "Missing approved binding: " + path);
            using (var reader = new BinaryReader(new MemoryStream(file.bytes)))
            {
                Require(Encoding.ASCII.GetString(reader.ReadBytes(8)) == "ROACSK1\0",
                    "Unexpected approved binding format");
                reader.ReadBytes(64);
                int count = reader.ReadInt32();
                Require(count == 16, "Approved human binding must have 16 physical bones");
                var names = new string[count];
                for (int i = 0; i < count; i++)
                {
                    int length = reader.ReadInt32();
                    Require(length > 0 && length <= 128, "Invalid approved binding bone name");
                    names[i] = Encoding.UTF8.GetString(reader.ReadBytes(length));
                }
                return names;
            }
        }

        static Matrix4x4 Matrix(JArray values)
        {
            Require(values != null && values.Count == 16, "Approved canonical matrix is missing");
            var matrix = new Matrix4x4();
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++) matrix[row, column] = (float)values[row * 4 + column];
            return matrix;
        }

        static JArray Values(Matrix4x4 matrix)
        {
            var values = new JArray();
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++) values.Add(matrix[row, column]);
            return values;
        }

        static string Sha(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(bytes));
        }

        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
#endif
