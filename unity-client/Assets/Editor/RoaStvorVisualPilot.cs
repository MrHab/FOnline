using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Scoped material authoring: never rebuild the city or alter its gameplay data.
    public static class RoaStvorVisualPilot
    {
        const string Output = "Logs/StvorVisualPilot";
        const string Art = "Assets/Art/Kromka/StvorVisualPilot";
        const string Concrete = "Assets/ThirdParty/PolyHaven/ConcreteWall009/";
        [MenuItem("Realm of Ashes/Stvor/Apply approved visual pilot (save)")]
        public static void Apply()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play before authoring");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Preserve unsaved scene edits first");
            Directory.CreateDirectory(Output);
            string backup = Output + "/before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            Directory.CreateDirectory(backup);
            Directory.CreateDirectory(Art); AssetDatabase.Refresh();
            foreach (string file in Directory.GetFiles(Art)) File.Copy(file, backup + "/" + Path.GetFileName(file));
            var report = new JObject();
            var physicalBefore = new Dictionary<string, string>();
            foreach (string id in new[] { "stvorBank", "sluiceCity" })
            {
                string scenePath = "Assets/Scenes/Kromka/Locations/" + id + ".unity";
                File.Copy(scenePath, backup + "/" + id + ".unity");
                var scene = EditorSceneManager.OpenScene(scenePath);
                var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                physicalBefore[id] = PhysicalState(location);
                Capture(scene, id, "before");
                if(id=="stvorBank") {
                    RoaStvorReferenceFinish.PlaceVault(location);
                    report["approvedFurniturePlacement"]=RoaStvorBankReferenceLayout.Apply(location);
                    report["approvedVaultPlacement"]=new JObject { ["centerY"]=RoaStvorReferenceFinish.VaultCenterY,
                        ["bottomClearance"]=RoaStvorReferenceFinish.VaultCenterY-1.73f,
                        ["horizontalFootprintPreserved"]=true, ["interactionId"]="stvor_bank_vault" };
                    physicalBefore[id]=PhysicalState(location);
                    EditorSceneManager.MarkSceneDirty(scene);
                    if(!EditorSceneManager.SaveScene(scene))throw new IOException("Cannot save approved vault placement");
                }
            }
            var wall = ConcreteMaterial("Formwork concrete", new Color(.80f,.80f,.78f), .12f);
            var floor = ConcreteMaterial("Floor concrete", new Color(.82f,.82f,.80f), .18f);
            foreach (string id in new[] { "stvorBank", "sluiceCity" })
            {
                string scenePath = "Assets/Scenes/Kromka/Locations/" + id + ".unity";
                var scene = EditorSceneManager.OpenScene(scenePath);
                var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                string physical = physicalBefore[id];
                bool bank = id == "stvorBank";
                int concreteCount = 0, metalCount = 0, retiredPlotSurfaces = 0;
                foreach (var renderer in location.GetComponentsInChildren<MeshRenderer>(true))
                {
                    string path = PathOf(renderer.transform);
                    var plot = renderer.GetComponent<Kromka.Authoring.KromkaPlacedObjectAuthoring>();
                    if (!bank && plot != null && plot.ServerArchetypeId == "roadTile"
                        && plot.StableObjectId.StartsWith("plot_", StringComparison.Ordinal))
                    {
                        // The surveyed terrain supplies the surface. Keep plot identity, supports and interaction.
                        renderer.enabled = false; Record(renderer); retiredPlotSurfaces++; continue;
                    }
                    bool entry = path.Contains("/stvor_bank_entrance/");
                    if(!bank && path.Contains("/stvor_bank_approach/")){renderer.sharedMaterial=floor;Record(renderer);continue;}
                    if (!bank && !entry) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null || !renderer.enabled) continue;
                    string name = renderer.name;
                    bool concreteSurface = name.StartsWith("SM_Bld_Bunker_Wall_Concrete_x", StringComparison.Ordinal)
                        || name == "SM_Bld_Bunker_Concrete_Floor_01" || name == "SM_Bld_Bunker_Ceiling_Concrete_01"
                        || name == "SM_Bld_Bunker_Wall_Concrete_Door_01";
                    if (concreteSurface)
                    {
                        filter.sharedMesh = MetricMesh(filter.sharedMesh);
                        renderer.sharedMaterial = name.Contains("Floor") ? floor : wall;
                        Record(filter); Record(renderer); concreteCount++;
                    }
                    else if (renderer.sharedMaterial != null && renderer.sharedMaterial.name.Contains("Vault"))
                    {
                        Material source = renderer.sharedMaterial;
                        string key = source.name.Contains("graphite") ? "Vault graphite" : "Vault enamel";
                        var material = SavedMaterial(key, source);
                        material.SetColor("_BaseColor", key == "Vault graphite" ? new Color(.19f,.24f,.25f) : new Color(.29f,.42f,.43f));
                        material.SetFloat("_Metallic", .48f); material.SetFloat("_Smoothness", .32f);
                        EditorUtility.SetDirty(material); renderer.sharedMaterial = material; Record(renderer); metalCount++;
                    }
                }
                if (bank)
                {
                    // Retain existing hidden fittings and their lights. No new per-frame lights or shadows.
                    foreach (var lamp in location.GetComponentsInChildren<Light>(true))
                    {
                        lamp.color = lamp.transform.position.z > 4 ? new Color(1f,.91f,.75f) : new Color(.85f,.92f,1f);
                        lamp.intensity = 2.2f; lamp.shadows = LightShadows.None; Record(lamp);
                    }
                }
                RoaStvorReferenceFinish.Apply(location, bank);
                if (bank) { RoaStvorExteriorFinish.ApplyBankFloor(location); RoaBankOpticalLighting.ApplyAndBake(location); }
                if (!bank) {
                    report["groundNormals"] = RoaStvorGroundNormalPolish.Apply(location);
                    RefineGroundMaterial(location);
                }
                if (PhysicalState(location) != physical) throw new InvalidOperationException("Visual pilot altered gameplay geometry: " + id);
                AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Cannot save " + id);
                scene = EditorSceneManager.OpenScene(scenePath);
                location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                if (PhysicalState(location) != physical) throw new InvalidOperationException("Reload altered gameplay geometry: " + id);
                Capture(scene, id, "after");
                report[id] = new JObject { ["concreteRenderers"] = concreteCount, ["vaultRenderers"] = metalCount,
                    ["retiredPlotSurfaces"] = retiredPlotSurfaces, ["savedReloaded"] = true, ["transformsCollidersAndVerticesPreserved"] = true };
            }
            report["status"] = "SAVED_NATIVE_RENDERED_RUNTIME_ACCEPTANCE_PENDING";
            report["materialReviewCaptureOnly"] = true;
            report["groundContactShadowsAndRuntimeLightingAcceptance"] = "PENDING";
            report["backup"] = backup;
            File.WriteAllText(Output + "/apply.json", report.ToString());
            EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
        }
        public static void ApplyAndCheckBank()
        {
            RoaBankInteriorLightingProbe.Run();
            Apply();
            CheckVisualShaders();
            RoaStvorBank.RunBankBatch();
        }
        // Re-author only the optical layer when the accepted physical arrangement is unchanged.
        public static void RefreshOpticsAndCheckBank()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play before authoring");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Preserve unsaved scene edits first");
            string backup = Output + "/before-optics-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            Directory.CreateDirectory(backup);
            const string path = "Assets/Scenes/Kromka/Locations/stvorBank.unity";
            File.Copy(path, backup + "/stvorBank.unity");
            foreach (string file in Directory.GetFiles(Art)) File.Copy(file, backup + "/" + Path.GetFileName(file));
            RoaBankInteriorLightingProbe.Run();
            var scene = EditorSceneManager.OpenScene(path);
            var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            string physical = PhysicalState(location);
            RoaStvorExteriorFinish.ApplyBankFloor(location);
            RoaBankOpticalLighting.ApplyAndBake(location);
            RoaStvorGlazingSections.RefreshMaterial();
            if (PhysicalState(location) != physical) throw new InvalidOperationException("Optical pass altered gameplay geometry");
            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Cannot save bank optical pass");
            scene = EditorSceneManager.OpenScene(path);
            location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            if (PhysicalState(location) != physical) throw new InvalidOperationException("Reload altered gameplay geometry");
            File.WriteAllText(Output + "/optics.json", new JObject {
                ["status"] = "SAVED_RUNTIME_ACCEPTANCE_PENDING", ["backup"] = backup,
                ["savedReloaded"] = true, ["transformsCollidersAndVerticesPreserved"] = true }.ToString());
            CheckVisualShaders();
            RoaStvorBank.RunBankBatch();
        }
        static void CheckVisualShaders()
        {
            foreach(string shaderName in new[]{"VisibilityGroundFog","StaticContactShade","CivicBrickFinish","StvorSoftGlazing","StvorExteriorPanels","StvorVaultSteel","KromkaGround"}) {
            var shader = Resources.Load<Shader>("RealmOfAshes/"+shaderName);
            if (shader == null || !shader.isSupported || ShaderUtil.GetShaderMessages(shader).Any(m => m.severity.ToString() == "Error"))
                throw new InvalidOperationException(shaderName+" failed native import"); }
        }
        static void RefineGroundMaterial(RoaUnityLocationScene location)
        {
            const string sourcePath = "Assets/Art/Kromka/RoadCleanup/sluiceCity-ground.mat";
            const string targetPath = Art + "/StvorGroundFinish.mat";
            var source = AssetDatabase.LoadAssetAtPath<Material>(sourcePath);
            var current = location.GroundRenderer.sharedMaterial;
            var material = AssetDatabase.LoadAssetAtPath<Material>(targetPath);
            if (source == null || (current != source && current != material) || !source.HasProperty("_FineGrainStrength"))
                throw new InvalidOperationException("Re-audit changed Stvor ground source before applying its finish");
            if (material == null) { material = new Material(source); AssetDatabase.CreateAsset(material,targetPath); }
            else material.CopyPropertiesFromMaterial(source);
            material.name = "AuthoredLocalGround:sluiceCity_ReferenceFinish";
            // Scope the coarser, quieter soil finish to this derived material only.
            // Original masks, geometry, common shader and other city receipts remain unchanged.
            material.SetFloat("_GroundTiling",8.4f);
            material.SetFloat("_NormalStrength",.24f);
            material.SetFloat("_GrainMacroContrast",.55f);
            material.SetFloat("_FineGrainStrength",.32f);
            foreach(string texture in source.GetTexturePropertyNames())
                if(material.GetTexture(texture)!=source.GetTexture(texture)) throw new InvalidOperationException("Ground finish changed a source texture/mask");
            EditorUtility.SetDirty(material);
            location.GroundRenderer.sharedMaterial=material; Record(location.GroundRenderer);
        }
        static void Record(Object obj)
        {
            EditorUtility.SetDirty(obj);
            if (PrefabUtility.IsPartOfPrefabInstance(obj)) PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
        }
        static Material SavedMaterial(string name, Material source = null)
        {
            string path = Art + "/" + name.Replace(' ', '_') + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) { material = source != null ? new Material(source) : new Material(Shader.Find("Universal Render Pipeline/Lit")); material.name = name; AssetDatabase.CreateAsset(material, path); }
            return material;
        }
        static Material ConcreteMaterial(string name, Color tint, float smoothness)
        {
            var material = SavedMaterial(name);
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Concrete + "concrete_wall_009_diff_2k.jpg"));
            material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Concrete + "concrete_wall_009_nor_gl_2k.jpg"));
            material.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Concrete + "concrete_wall_009_ao_2k.jpg"));
            material.SetColor("_BaseColor", tint); material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_Metallic", 0); material.SetFloat("_BumpScale", .25f); material.SetFloat("_OcclusionStrength", .55f);
            material.EnableKeyword("_NORMALMAP"); material.EnableKeyword("_OCCLUSIONMAP"); material.enableInstancing = true;
            EditorUtility.SetDirty(material); return material;
        }
        static Mesh MetricMesh(Mesh source)
        {
            if (AssetDatabase.GetAssetPath(source).StartsWith(Art + "/", StringComparison.Ordinal))
            {
                string[] identity = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(source)).Split('_');
                long originalId = long.Parse(identity[1]);
                source = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(identity[0])).OfType<Mesh>().Single(m => {
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string _, out long id); return id == originalId; });
            }
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long localId);
            string path = Art + "/" + guid + "_" + localId + ".asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            // Only visual UVs change. Imported mesh, positions, normals, indices and collision assets remain untouched.
            var result = Object.Instantiate(source); result.name = source.name + "_MetricFinish";
            var positions = result.vertices; var normals = result.normals; var uv = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 p = positions[i], n = normals[i];
                uv[i] = Mathf.Abs(n.y) >= Mathf.Max(Mathf.Abs(n.x), Mathf.Abs(n.z)) ? new Vector2(p.x, p.z) / 5f
                    : Mathf.Abs(n.x) > Mathf.Abs(n.z) ? new Vector2(p.z, p.y) / 5f : new Vector2(p.x, p.y) / 5f;
            }
            result.uv = uv; result.RecalculateTangents();
            if (!source.vertices.SequenceEqual(result.vertices) || !source.normals.SequenceEqual(result.normals)
                || Enumerable.Range(0, source.subMeshCount).Any(i => !source.GetIndices(i).SequenceEqual(result.GetIndices(i))))
                throw new InvalidOperationException("Metric UV copy changed native geometry");
            if (saved == null) { AssetDatabase.CreateAsset(result, path); return result; }
            EditorUtility.CopySerialized(result, saved); Object.DestroyImmediate(result); EditorUtility.SetDirty(saved); return saved;
        }
        static string PhysicalState(RoaUnityLocationScene location)
        {
            // JSON witness covers poses, native vertex/index values and complete collider serialization, not material names.
            var rows = new JArray();
            foreach (var t in location.GetComponentsInChildren<Transform>(true))
            {
                if(t.GetComponentsInParent<Transform>(true).Any(p=>p.name==RoaStvorReferenceFinish.RootName)) continue;
                var row = new JObject { ["path"] = PathOf(t), ["position"] = t.localPosition.ToString("R"),
                    ["rotation"] = t.localRotation.ToString("R"), ["scale"] = t.localScale.ToString("R"), ["active"] = t.gameObject.activeSelf };
                row["colliders"] = new JArray(t.GetComponents<Collider>().Select(ColliderState));
                var filter = t.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                {
                    var mesh = filter.sharedMesh;
                    // Counts and bounds plus vertices/triangles are checked on the UV-copy path; native FBX need not become readable at runtime.
                    row["vertices"] = mesh.vertexCount; row["bounds"] = mesh.bounds.ToString("R");
                    row["indices"] = new JArray(Enumerable.Range(0, mesh.subMeshCount).Select(i => mesh.GetIndexCount(i)));
                    row["geometry"] = GeometryHash(mesh, t.name=="Ground_EDITABLE");
                }
                rows.Add(row);
            }
            return rows.ToString(Newtonsoft.Json.Formatting.None);
        }
        static string GeometryHash(Mesh mesh, bool renderNormalsOnly=false)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (Vector3 p in mesh.vertices) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
            if(!renderNormalsOnly) foreach (Vector3 n in mesh.normals) { writer.Write(n.x); writer.Write(n.y); writer.Write(n.z); }
            for (int i=0;i<mesh.subMeshCount;i++) { writer.Write((int)mesh.GetTopology(i)); foreach(int index in mesh.GetIndices(i)) writer.Write(index); }
            writer.Flush(); using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "");
        }
        static JObject ColliderState(Collider c)
        {
            var row = new JObject { ["type"] = c.GetType().Name, ["enabled"] = c.enabled, ["trigger"] = c.isTrigger };
            if (c is BoxCollider box) { row["center"] = box.center.ToString("R"); row["size"] = box.size.ToString("R"); }
            else if (c is MeshCollider mesh) {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh.sharedMesh, out string guid, out long id);
                row["mesh"] = guid + ":" + id; row["convex"] = mesh.convex; row["cooking"] = (int)mesh.cookingOptions;
            }
            else if (c is SphereCollider sphere) { row["center"] = sphere.center.ToString("R"); row["radius"] = sphere.radius; }
            else if (c is CapsuleCollider capsule) { row["center"] = capsule.center.ToString("R"); row["radius"] = capsule.radius; row["height"] = capsule.height; row["direction"] = capsule.direction; }
            else throw new InvalidOperationException("Unverified collider type " + c.GetType());
            return row;
        }
        static void Capture(Scene scene, string id, string stage)
        {
            bool asyncShaders = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            bool bank = id == "stvorBank";
            var cameraObject = new GameObject("Pilot review camera"); SceneManager.MoveGameObjectToScene(cameraObject, scene);
            var camera = cameraObject.AddComponent<Camera>(); camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.07f,.11f,.13f);
            Vector3 target = bank ? new Vector3(0,1.7f,1) : new Vector3(-28.75f,1.7f,33.75f);
            camera.transform.rotation = Quaternion.Euler(bank ? 53 : 48, 0, 0); camera.transform.position = target - camera.transform.forward * (bank ? 26 : 15);
            camera.fieldOfView = 55; camera.farClipPlane = 300;
            // Editor-only fill reproduces a readable review exposure; runtime lighting is validated separately.
            var lightObject = new GameObject("Pilot review sun"); SceneManager.MoveGameObjectToScene(lightObject, scene);
            var light = lightObject.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = bank ? .5f : 1.1f;
            light.color = new Color(1,.94f,.84f); light.shadows = LightShadows.Soft; lightObject.transform.rotation = Quaternion.Euler(48,-35,0);
            foreach (var size in new[] { new Vector2Int(1920,1080), new Vector2Int(1280,720) })
            {
                var rt = new RenderTexture(size.x,size.y,24); var texture = new Texture2D(size.x,size.y,TextureFormat.RGB24,false);
                var old = RenderTexture.active;
                try { rt.Create(); camera.targetTexture = rt; camera.Render(); camera.Render(); RenderTexture.active = rt; texture.ReadPixels(new Rect(0,0,size.x,size.y),0,0); texture.Apply();
                    File.WriteAllBytes(Output + "/" + id + "-" + stage + "-" + size.x + ".png", texture.EncodeToPNG()); }
                finally { camera.targetTexture = null; RenderTexture.active = old; rt.Release(); Object.DestroyImmediate(rt); Object.DestroyImmediate(texture); }
            }
            Object.DestroyImmediate(cameraObject); Object.DestroyImmediate(lightObject);
            ShaderUtil.allowAsyncCompilation = asyncShaders;
        }
        public static void Inspect()
        {
            Directory.CreateDirectory(Output);
            var report = new JObject();
            foreach (string id in new[] { "stvorBank", "sluiceCity" })
            {
                var scene = EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/" + id + ".unity");
                var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var rows = new JArray();
                foreach (var renderer in location.GetComponentsInChildren<MeshRenderer>(true))
                {
                    string path = PathOf(renderer.transform);
                    if (id == "sluiceCity" && !path.Contains("bank") && !path.Contains("townhall") && !path.Contains("plot_")) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    var mesh = filter != null ? filter.sharedMesh : null;
                    rows.Add(new JObject { ["path"] = path, ["enabled"] = renderer.enabled,
                        ["mesh"] = mesh == null ? "" : AssetDatabase.GetAssetPath(mesh), ["meshName"] = mesh?.name,
                        ["materials"] = new JArray(renderer.sharedMaterials.Select(m => m == null ? null : new JObject {
                            ["name"] = m.name, ["path"] = AssetDatabase.GetAssetPath(m), ["shader"] = m.shader.name,
                            ["color"] = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").ToString() : "",
                            ["texture"] = m.HasProperty("_BaseMap") ? AssetDatabase.GetAssetPath(m.GetTexture("_BaseMap")) : "" })) });
                }
                report[id] = rows;
            }
            File.WriteAllText(Output + "/inspection.json", report.ToString());
        }
        static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
    }
}
