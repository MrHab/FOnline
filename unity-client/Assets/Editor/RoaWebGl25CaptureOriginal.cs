#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RoaTextureDiagnostic;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Runs read-only in the existing source target (Win64 is allowed). Never switches/imports WebGL or loads a Texture object.
    public static class RoaWebGl25CaptureOriginal
    {
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException("WebGL25 capture: " + message); }
        static string Hash(string path) { using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        public static void Capture()
        {
            Need(Application.isBatchMode && Application.unityVersion == "6000.5.8f1" && !EditorApplication.isPlayingOrWillChangePlaymode
                && !BuildPipeline.isBuildingPlayer && !EditorApplication.isCompiling && !EditorApplication.isUpdating, "idle exact-engine source batch required");
            string path = Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_WEBGL25_PIN_RECIPE") ?? "");
            Need(File.Exists(path) && Hash(path) == Environment.GetEnvironmentVariable("ROA_WEBGL25_PIN_RECIPE_SHA256"), "pin recipe changed");
            var recipe = JObject.Parse(File.ReadAllText(path)); Need(recipe.Value<string>("schema") == "roa.webgl25SourcePins.v1", "wrong recipe");
            var pins = recipe["inputs"].ToObject<Pin[]>();
            void Verify() { foreach (var pin in pins) Need(File.Exists(pin.path) && Hash(pin.path) == pin.sha256, "source input changed: " + pin.path); }
            Verify(); Need(PlayerSettings.GetPreloadedAssets().Length == 0, "source preload assets no longer empty");
            var scalar = RoaWebGl25EditorProfile.Capture();
            Need(scalar.webGLSubtarget == 0 && scalar.mipmapLimit == 0 && !scalar.streaming && scalar.resolutionScalingFixedDPIFactor == 1,
                "actual current Generic/full-mip100% source profile required");
            var settings = Resources.FindObjectsOfTypeAll<PlayerSettings>(); var qualities = Resources.FindObjectsOfTypeAll<QualitySettings>();
            Need(settings.Length == 1 && qualities.Length == 1 && !EditorUtility.IsDirty(settings[0]) && !EditorUtility.IsDirty(qualities[0]), "native source settings identity/dirty guard");
            string beforeSettings = EditorJsonUtility.ToJson(settings[0]), beforeQuality = EditorJsonUtility.ToJson(qualities[0]);
            var specs = recipe["textures"].ToObject<TextureSpec[]>(); Need(specs.Length == 25 && specs.Select(x => x.guid).Distinct().Count() == 25, "exact25 required");
            foreach (var spec in specs)
            {
                Need(Hash(spec.sourcePath) == spec.sourceSHA256 && Hash(spec.sourcePath + ".meta") == spec.metaSHA256
                    && AssetDatabase.AssetPathToGUID(spec.sourcePath) == spec.guid, "source identity changed");
                var importer = AssetImporter.GetAtPath(spec.sourcePath) as TextureImporter;
                Need(importer != null && !EditorUtility.IsDirty(importer), "missing/dirty source importer");
                var platform = importer.GetPlatformTextureSettings("WebGL");
                Need(platform.format == TextureImporterFormat.Automatic, "source Automatic texture profile changed");
                spec.effectivePlatformSettingsJson = JsonUtility.ToJson(platform);
                var textureSettings = new TextureImporterSettings(); importer.ReadTextureSettings(textureSettings);
                spec.originalImporterSettingsJson = JsonUtility.ToJson(textureSettings);
                Need(!EditorUtility.IsDirty(importer), "read-only native importer became dirty: " + spec.sourcePath);
            }
            Verify(); Need(beforeSettings == EditorJsonUtility.ToJson(settings[0]) && beforeQuality == EditorJsonUtility.ToJson(qualities[0])
                && !EditorUtility.IsDirty(settings[0]) && !EditorUtility.IsDirty(qualities[0]), "read-only native settings changed");
            recipe["originalProject"] = Path.GetFullPath("."); recipe["originalCaptureEngine"] = Application.unityVersion;
            recipe["originalCaptureTarget"] = EditorUserBuildSettings.activeBuildTarget.ToString(); recipe["noTargetSwitchOrTextureObjectLoad"] = true;
            recipe["scalarProfile"] = JObject.Parse(JsonUtility.ToJson(scalar)); recipe["textures"] = JArray.FromObject(specs);
            recipe["sourcePlayerSettingsJson"] = beforeSettings; recipe["sourceQualitySettingsJson"] = beforeQuality;
            recipe["sourceSettingsSHA256"] = Hash("ProjectSettings/ProjectSettings.asset"); recipe["sourceQualitySHA256"] = Hash("ProjectSettings/QualitySettings.asset");
            recipe["sourceOriginalInputsUnchanged"] = true;
            recipe["capturedPinRecipeSHA256"] = Hash(path);
            string output = Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_WEBGL25_CAPTURE_OUTPUT") ?? "");
            Need(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_WEBGL25_CAPTURE_OUTPUT")) && !File.Exists(output)
                && !output.StartsWith(Path.GetFullPath("Assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "fresh outside-Assets receipt required");
            File.WriteAllText(output, recipe.ToString() + "\n");
        }
    }
}
#endif
