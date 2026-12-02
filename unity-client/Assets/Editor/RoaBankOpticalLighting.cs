#if UNITY_EDITOR
using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Bank-only optical authoring. No native transforms or quality assets change.</summary>
    public static class RoaBankOpticalLighting
    {
        const string RootName = "Bank optical lighting";
        const string CubePath = "Assets/Art/Kromka/StvorVisualPilot/BankInteriorReflection.exr";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        public static void ApplyAndBake(RoaUnityLocationScene location)
        {
            Need(!Application.isPlaying && location != null && location.LocationId == "stvorBank", "Bank edit scene required");
            var native = location.GetComponentsInChildren<Light>(true)
                .Where(l => !l.GetComponentsInParent<Transform>(true).Any(p => p.name == RoaStvorReferenceFinish.RootName)).ToArray();
            Need(native.Length == 8, "Expected eight authored bank lights");
            // The visible cutaway is an interior presentation. Walls must not act
            // as an outdoor roofless building and project rectangles across the floor.
            var architecture = location.GetComponentsInChildren<Renderer>(true).Where(IsArchitecture).ToArray();
            Need(architecture.Length > 100, "Bank shell classification missed the authored architecture");
            foreach (var renderer in architecture)
            {
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                EditorUtility.SetDirty(renderer);
                if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            var vault = location.GetComponentsInChildren<Transform>(true).Single(t => t.name == "stvor_bank_vault");
            foreach (var renderer in location.GetComponentsInChildren<Renderer>(true).Where(IsLongWallProjection))
            {
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                EditorUtility.SetDirty(renderer);
                if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            var visual = vault.Find(RoaStvorReferenceFinish.RootName);
            Need(visual != null, "Run ReferenceFinish.Bank before bank optical lighting");
            var old = visual.Find(RootName);
            if (old != null) Object.DestroyImmediate(old.gameObject);
            var root = new GameObject(RootName);
            root.transform.SetParent(visual, false);
            AddVaultContact(root.transform, location);
            foreach (var lamp in native)
            {
                bool accent = lamp.transform.position.z > 4f;
                lamp.enabled = !accent;
                EditorUtility.SetDirty(lamp);
                if (PrefabUtility.IsPartOfPrefabInstance(lamp)) PrefabUtility.RecordPrefabInstancePropertyModifications(lamp);
                if (!accent) continue;
                var node = new GameObject("Vault optical accent");
                node.transform.SetParent(root.transform, false);
                node.transform.position = lamp.transform.position;
                node.transform.rotation = Quaternion.LookRotation(new Vector3(0, RoaStvorReferenceFinish.VaultCenterY, 8.9f) - node.transform.position, Vector3.up);
                var spot = node.AddComponent<Light>();
                spot.type = LightType.Spot;
                spot.color = new Color(1f, .88f, .74f);
                spot.intensity = 12f;
                spot.range = 10f;
                spot.spotAngle = 115f;
                spot.innerSpotAngle = 20f;
                spot.shadows = LightShadows.None;
                spot.renderMode = LightRenderMode.ForcePixel;
            }
            var probeNode = new GameObject("Baked bank reflection");
            probeNode.transform.SetParent(root.transform, false);
            probeNode.transform.position = new Vector3(0, 3f, 4f);
            var probe = probeNode.AddComponent<ReflectionProbe>();
            probe.resolution = 128;
            probe.mode = ReflectionProbeMode.Baked;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.size = new Vector3(15f, 7f, 20f);
            probe.center = new Vector3(0, .5f, -4f);
            probe.boxProjection = true;
            probe.blendDistance = 1f;
            probe.importance = 10;
            probe.intensity = .8f;
            probe.hdr = true;
            probe.clearFlags = ReflectionProbeClearFlags.SolidColor;
            probe.backgroundColor = new Color(.09f, .12f, .14f);
            probe.nearClipPlane = .1f;
            probe.farClipPlane = 35f;

            // Use the real bank lighting during the offline capture. A MonoBehaviour's
            // Awake is not guaranteed in edit mode, so explicitly capture its reversible state.
            var host = new GameObject("Temporary bank reflection bake lighting");
            RoaWorldLighting lighting = null;
            var quality = QualitySettings.renderPipeline;
            int level = QualitySettings.GetQualityLevel();
            // Baked probes ignore non-static renderers. Include visible authored
            // geometry only for this bake, then restore every original static flag.
            var flags = location.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy)
                .Select(r => r.gameObject).Distinct().ToDictionary(go => go, GameObjectUtility.GetStaticEditorFlags);
            try
            {
                foreach (var row in flags) GameObjectUtility.SetStaticEditorFlags(row.Key, row.Value | StaticEditorFlags.ReflectionProbeStatic);
                lighting = host.AddComponent<RoaWorldLighting>();
                typeof(RoaWorldLighting).GetMethod("Awake", Private).Invoke(lighting, null);
                lighting.SetLocation(new LocationDefinition { Id = "stvorBank", Kind = "interior", Safe = true }, null);
                lighting.SetLocalWorldActive(true);
                Need(Lightmapping.BakeReflectionProbe(probe, CubePath), "Bank reflection bake failed");
                AssetDatabase.ImportAsset(CubePath, ImportAssetOptions.ForceSynchronousImport);
                var cube = AssetDatabase.LoadAssetAtPath<Texture>(CubePath);
                Need(cube != null && cube.width == 128, "Bank reflection cube was not imported at 128 pixels");
                ValidateCubeContents(flags.Count);
                cube = AssetDatabase.LoadAssetAtPath<Texture>(CubePath);
                probe.mode = ReflectionProbeMode.Custom;
                probe.customBakedTexture = cube;
                EditorUtility.SetDirty(probe);
                foreach (var renderer in location.GetComponentsInChildren<Renderer>(true).Where(r => !IsArchitecture(r)))
                {
                    // Native mesh defaults can disable probes; the vault needs the
                    // authored cubemap even when no baked light-probe tetrahedra exist.
                    renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    EditorUtility.SetDirty(renderer);
                    if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                }
                Need(QualitySettings.GetQualityLevel() == level && QualitySettings.renderPipeline == quality,
                    "Bank authoring changed global quality");
            }
            finally
            {
                foreach (var row in flags) if (row.Key != null) GameObjectUtility.SetStaticEditorFlags(row.Key, row.Value);
                if (lighting != null) typeof(RoaWorldLighting).GetMethod("OnDestroy", Private).Invoke(lighting, null);
                Object.DestroyImmediate(host);
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA] Bank optical lighting authored: eight active lights, two vault spots, baked 128 reflection.");
        }

        public static JObject InspectRuntime(RoaUnityLocationScene location)
        {
            Need(location != null && location.LocationId == "stvorBank", "Bank scene required");
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var lights = location.GetComponentsInChildren<Light>(true);
            var rows = new JArray();
            foreach (var light in lights)
            {
                Vector3 delta = light.transform.position - new Vector3(0, RoaStvorReferenceFinish.VaultCenterY, 8.9f);
                float d2 = Mathf.Max(.0001f, delta.sqrMagnitude);
                float factor = d2 / (light.range * light.range);
                float smooth = Mathf.Clamp01(1f - factor * factor);
                float attenuation = smooth * smooth / d2;
                float facing = Mathf.Max(0f, Vector3.Dot(delta.normalized, Vector3.back));
                rows.Add(new JObject {
                    ["name"] = light.name, ["type"] = light.type.ToString(),
                    ["active"] = light.enabled && light.gameObject.activeInHierarchy,
                    ["position"] = light.transform.position.ToString("R"), ["range"] = light.range,
                    ["intensity"] = light.intensity, ["color"] = light.color.ToString("F3"),
                    ["distanceToVault"] = Mathf.Sqrt(d2), ["vaultDistanceAndNormalContribution"] = light.intensity * attenuation * facing,
                    ["shadows"] = light.shadows.ToString()
                });
            }
            var reflection = location.GetComponentsInChildren<ReflectionProbe>(true).SingleOrDefault();
            var architecture = location.GetComponentsInChildren<Renderer>(true).Where(IsArchitecture).ToArray();
            var actor = RoaGameBootstrap.Active?.PlayerView;
            var actorRenderers = actor == null ? Array.Empty<Renderer>() : actor.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            return new JObject {
                ["quality"] = QualitySettings.names[QualitySettings.GetQualityLevel()],
                ["additionalLights"] = pipeline?.additionalLightsRenderingMode.ToString(),
                ["additionalLightsPerObject"] = pipeline == null ? 0 : pipeline.maxAdditionalLightsCount,
                ["renderScale"] = pipeline == null ? 0f : pipeline.renderScale,
                ["mainShadowsSupported"] = pipeline != null && pipeline.supportsMainLightShadows,
                ["softShadowsSupported"] = pipeline != null && pipeline.supportsSoftShadows,
                ["architectureRenderers"] = architecture.Length,
                ["architectureShadowCasters"] = architecture.Count(r => r.shadowCastingMode != ShadowCastingMode.Off),
                ["longWallShadowCasters"] = location.GetComponentsInChildren<Renderer>(true).Count(r => IsLongWallProjection(r) && r.shadowCastingMode != ShadowCastingMode.Off),
                ["vaultSoftContact"] = location.GetComponentsInChildren<Renderer>(true).Any(r => r.name == "Vault wall contact" && r.enabled),
                ["actorShadowCasters"] = actorRenderers.Count(r => r.shadowCastingMode != ShadowCastingMode.Off),
                ["actorContactFallback"] = actorRenderers.Any(r => r.name == "ActorContactShadow"),
                ["activeLights"] = lights.Count(l => l.enabled && l.gameObject.activeInHierarchy),
                ["lights"] = rows,
                ["reflectionMode"] = reflection == null ? "missing" : reflection.mode.ToString(),
                ["reflectionTexture"] = reflection?.customBakedTexture?.name,
                ["reflectionSize"] = reflection?.customBakedTexture == null ? 0 : reflection.customBakedTexture.width
            };
        }

        public static JObject AssertRuntime(RoaUnityLocationScene location)
        {
            JObject report = InspectRuntime(location);
            Need(report.Value<int>("activeLights") == 8, "Bank does not have eight active lights");
            var lights = location.GetComponentsInChildren<Light>(true);
            Need(lights.Count(l => l.enabled && l.gameObject.activeInHierarchy && l.type == LightType.Spot) == 2,
                "Vault optical accents are missing");
            Need(report.Value<string>("reflectionMode") == "Custom" && report.Value<int>("reflectionSize") == 128,
                "Bank uses no baked 128 reflection or schedules a realtime capture");
            Need(Mathf.Abs(report.Value<float>("renderScale") - 1f) < .0001f, "Bank is not rendered at native resolution");
            Need(report.Value<string>("additionalLights") != "Disabled", "Bank additional lights are disabled");
            Need(report.Value<int>("architectureRenderers") > 100 && report.Value<int>("architectureShadowCasters") == 0,
                "Bank cutaway architecture can cast a rectangular shadow across the hall");
            Need(report.Value<int>("longWallShadowCasters") == 0 && report.Value<bool>("vaultSoftContact"),
                "Vault/brackets can project long wall stripes or the vault has no short contact shade");
            if (RoaGameBootstrap.Active?.PlayerView != null)
                Need(report.Value<bool>("mainShadowsSupported") ? report.Value<int>("actorShadowCasters") > 0 : report.Value<bool>("actorContactFallback"),
                    "Bank player has neither a supported silhouette caster nor the low-quality contact fallback");
            return report;
        }

        static bool IsArchitecture(Renderer renderer)
        {
            return renderer.GetComponentsInParent<Transform>(true).Any(t => t.name == "stvor_bank_shell"
                || t.name == "stvor_bank_floor" || t.name == "stvor_bank_roof"
                || t.name == "stvor_bank_exit_door" || t.name == "Ground_EDITABLE");
        }

        static bool IsLongWallProjection(Renderer renderer) => renderer.GetComponentsInParent<Transform>(true)
            .Any(t => t.name == "stvor_bank_vault" || t.name == "stvor_bank_engineering");

        static void AddVaultContact(Transform parent, RoaUnityLocationScene location)
        {
            var shell = location.GetComponentsInChildren<Transform>(true).Single(t => t.name == "stvor_bank_shell");
            float wallZ = shell.GetComponentsInChildren<Renderer>(true).Where(r => r.bounds.center.z > 9f
                && r.bounds.size.x > 2f * r.bounds.size.z && r.bounds.min.y < 3f && r.bounds.max.y > 3f)
                .Min(r => r.bounds.min.z) - .008f;
            Need(wallZ > 9.5f && wallZ < 10.2f, "Vault contact did not resolve the rear wall face");
            var node = new GameObject("Vault wall contact"); node.transform.SetParent(parent, false);
            var vertices = new List<Vector3>(); var colors = new List<Color>(); var triangles = new List<int>();
            for (int i = 0; i < 64; i++)
            {
                float a = i * Mathf.PI / 32, b = (i + 1) * Mathf.PI / 32;
                int k = vertices.Count;
                Vector3 Point(float angle, float radius) => new Vector3(Mathf.Cos(angle)*radius,RoaStvorReferenceFinish.VaultCenterY+Mathf.Sin(angle)*radius,wallZ);
                foreach (var p in new[] { new Vector3(0,RoaStvorReferenceFinish.VaultCenterY,wallZ), Point(a,1.55f), Point(b,1.55f), Point(a,1.95f), Point(b,1.95f) })
                    vertices.Add(node.transform.InverseTransformPoint(p));
                for (int j=0;j<5;j++) colors.Add(new Color(.08f,.075f,.065f,j<3?.28f:0));
                triangles.AddRange(new[] { k,k+1,k+2, k+1,k+3,k+4, k+1,k+4,k+2 });
            }
            var mesh = new Mesh { name = "Vault short wall contact" }; mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetTriangles(triangles,0); mesh.RecalculateBounds();
            string path = "Assets/Art/Kromka/StvorVisualPilot/BankVaultWallContact.asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(saved==null){AssetDatabase.CreateAsset(mesh,path);saved=mesh;}else{EditorUtility.CopySerialized(mesh,saved);Object.DestroyImmediate(mesh);EditorUtility.SetDirty(saved);}
            node.AddComponent<MeshFilter>().sharedMesh=saved;
            var renderer=node.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/StvorVisualPilot/StaticContact.mat");
            Need(renderer.sharedMaterial!=null,"Static contact material missing"); renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;
        }

        static void ValidateCubeContents(int includedRenderers)
        {
            var importer = AssetImporter.GetAtPath(CubePath) as TextureImporter;
            Need(importer!=null,"Reflection texture importer missing");
            bool readable=importer.isReadable; var compression=importer.textureCompression;
            string output=Path.GetFullPath("Logs/StvorVisualPilot/reflection");Directory.CreateDirectory(output);
            try
            {
                importer.isReadable=true;importer.textureCompression=TextureImporterCompression.Uncompressed;importer.SaveAndReimport();
                var cube=AssetDatabase.LoadAssetAtPath<Cubemap>(CubePath);Need(cube!=null,"Reflection asset is not a cubemap");
                var faces=new JArray();int variedFaces=0;double globalMin=double.MaxValue,globalMax=double.MinValue;
                for(int f=0;f<6;f++)
                {
                    var pixels=cube.GetPixels((CubemapFace)f,0);double sum=0,squares=0,min=double.MaxValue,max=double.MinValue;
                    foreach(var c in pixels){double l=.2126*c.r+.7152*c.g+.0722*c.b;sum+=l;squares+=l*l;min=Math.Min(min,l);max=Math.Max(max,l);}
                    double mean=sum/pixels.Length,sd=Math.Sqrt(Math.Max(0,squares/pixels.Length-mean*mean));
                    if(sd>.003&&max-min>.025)variedFaces++;globalMin=Math.Min(globalMin,min);globalMax=Math.Max(globalMax,max);
                    faces.Add(new JObject{["face"]=((CubemapFace)f).ToString(),["mean"]=mean,["standardDeviation"]=sd,["range"]=max-min});
                    var preview=new Texture2D(cube.width,cube.width,TextureFormat.RGB24,false);
                    preview.SetPixels(pixels.Select(c=>new Color(Mathf.LinearToGammaSpace(c.r),Mathf.LinearToGammaSpace(c.g),Mathf.LinearToGammaSpace(c.b),1)).ToArray());preview.Apply();
                    File.WriteAllBytes(Path.Combine(output,"face-"+f+".png"),preview.EncodeToPNG());Object.DestroyImmediate(preview);
                }
                var report=new JObject{["includedVisibleRenderers"]=includedRenderers,["variedFaces"]=variedFaces,["globalRange"]=globalMax-globalMin,["faces"]=faces};
                File.WriteAllText(Path.Combine(output,"cube-content.json"),report.ToString());
                Need(variedFaces>=4&&globalMax-globalMin>.05,"Reflection bake is empty or does not contain room geometry; inspect cube-content.json and six face PNGs");
            }
            finally { importer.isReadable=readable;importer.textureCompression=compression;importer.SaveAndReimport(); }
        }

        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
#endif
