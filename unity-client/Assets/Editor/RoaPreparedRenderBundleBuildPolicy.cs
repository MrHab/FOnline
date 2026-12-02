#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Prepared render bundle settings are scoped to this exact native bundle build.</summary>
    public static class RoaPreparedRenderBundleBuildPolicy
    {
        const string SettingsPath = "ProjectSettings/ProjectSettings.asset";
        const string Property = "VertexChannelCompressionMask";
        const string GraphicsPath = "ProjectSettings/GraphicsSettings.asset";
        const string InstancingProperty = "m_InstancingStripping";
        // Installed UnityEditor.CoreModule: internal InstancingStrippingMode is
        // StripUnused=0, StripAll=1, KeepAll=2. Use its serialized native property,
        // rather than referring to the internal editor enum or changing a player build.
        const int KeepAllInstancing = 2;
        const int MaximumObservedVariants = 512, MaximumKeywords = 64;
        const int MaximumWitnessBytes = 2 * 1024 * 1024;
        static bool _active, _observe;
        static JObject _witness;
        static JArray _variants;
        static int _omittedVariants;
        static readonly object ObservationLock = new object();
        public static int LastOriginalMask { get; private set; }
        public static bool LastRestored { get; private set; }
        public static bool LastInstancingRestored { get; private set; }
        public static string LastVariantWitnessPath { get; private set; }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException("Prepared bundle policy: " + message); }
        static string Normalize(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n');
        static string Digest(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }

        sealed class Setting : IDisposable
        {
            public readonly UnityEngine.Object Owner;
            public readonly string Path, Name, LiveBefore, Text, TemporaryText;
            public readonly byte[] Before;
            public readonly int Original, Temporary;
            readonly SerializedObject _serialized;
            public bool Restored;
            public Setting(UnityEngine.Object owner, string path, string name, int temporary)
            {
                Need(owner != null && !EditorUtility.IsDirty(owner), "requires clean native settings: " + path);
                Owner = owner; Path = path; Name = name; Temporary = temporary;
                Before = File.ReadAllBytes(path); Text = Normalize(Before);
                _serialized = new SerializedObject(owner); _serialized.Update();
                var property = _serialized.FindProperty(name);
                Need(property != null && (property.propertyType == SerializedPropertyType.Integer || property.propertyType == SerializedPropertyType.Enum),
                    "native settings property unavailable: " + name);
                Original = property.intValue;
                if (name == InstancingProperty) Need(Original >= 0 && Original <= 2, "unknown native instancing stripping mode");
                var line = new Regex("^  " + Regex.Escape(name) + ": " + Original + "$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
                Need(line.Matches(Text).Count == 1, "saved and live settings differ: " + name);
                TemporaryText = line.Replace(Text, "  " + name + ": " + temporary);
                LiveBefore = EditorJsonUtility.ToJson(owner);
            }
            public void Apply()
            {
                _serialized.Update(); var property = _serialized.FindProperty(Name);
                Need(property != null && property.intValue == Original && EditorJsonUtility.ToJson(Owner) == LiveBefore,
                    "settings changed before owned override: " + Name);
                property.intValue = Temporary; _serialized.ApplyModifiedPropertiesWithoutUndo(); _serialized.Update();
                Need(_serialized.FindProperty(Name).intValue == Temporary, "could not apply owned override: " + Name);
            }
            public void Restore()
            {
                _serialized.Update(); var property = _serialized.FindProperty(Name);
                Need(property != null && (property.intValue == Original || property.intValue == Temporary),
                    "unexpected live settings value before restore: " + Name);
                property.intValue = Original; _serialized.ApplyModifiedPropertiesWithoutUndo(); _serialized.Update();
                Need(_serialized.FindProperty(Name).intValue == Original && EditorJsonUtility.ToJson(Owner) == LiveBefore,
                    "global live settings changed beyond the owned override: " + Name);
                byte[] after = File.ReadAllBytes(Path); string current = Normalize(after);
                Need(current == Text || current == TemporaryText,
                    "unexpected concurrent saved settings changes; refusing old copy: " + Name);
                if (!after.SequenceEqual(Before)) File.WriteAllBytes(Path, Before);
                // This object was clean before Apply. Its complete native JSON and
                // saved bytes have just been proved equal to that original state.
                EditorUtility.ClearDirty(Owner);
                Need(File.ReadAllBytes(Path).SequenceEqual(Before) && !EditorUtility.IsDirty(Owner), "settings were not restored: " + Name);
                Restored = true;
            }
            public void Dispose() => _serialized.Dispose();
        }

        static void DurableCreate(string path, byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            Need(File.ReadAllBytes(path).SequenceEqual(bytes), "owned pre-build backup differs: " + path);
        }
        static JObject Pin(string path) => new JObject { ["path"] = path, ["sha256"] = Digest(File.ReadAllBytes(path)) };
        static readonly string[] ShaderInputs = {
            "Assets/Synty/PolygonGeneric/Shaders/Generic_Basic.shadergraph",
            "Assets/Synty/PolygonGeneric/Shaders/Generic_Basic.shadergraph.meta",
            "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph",
            "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph.meta",
            "Library/PackageCache/com.unity.render-pipelines.core@a4c9a9793789/Editor/ShaderStripping/ShaderPreprocessor.cs",
            "Library/PackageCache/com.unity.render-pipelines.universal@73b4c4ff130e/Editor/ShaderScriptableStripper.cs",
            "Library/PackageCache/com.unity.render-pipelines.universal@73b4c4ff130e/Editor/ShaderGraph/Targets/UniversalTarget.cs"
        };
        static void BeginObservation(string output, BuildTarget target, Setting vertex, Setting graphics)
        {
            string directory = System.IO.Path.GetFullPath(output + ".owned-instancing-build");
            Need(!Directory.Exists(directory), "owned settings backup/witness path already exists");
            Directory.CreateDirectory(directory);
            DurableCreate(directory + "/ProjectSettings.asset.before", vertex.Before);
            DurableCreate(directory + "/GraphicsSettings.asset.before", graphics.Before);
            _variants = new JArray(); _omittedVariants = 0;
            _witness = new JObject { ["schema"] = "roa.preparedOwnedShaderVariantBuild.v1", ["target"] = target.ToString(),
                ["output"] = System.IO.Path.GetFullPath(output), ["originalInstancingStripping"] = graphics.Original,
                ["ownedInstancingStripping"] = KeepAllInstancing, ["originalVertexCompressionMask"] = vertex.Original,
                ["graphicsSettingsBeforeSHA256"] = Digest(graphics.Before), ["playerSettingsBeforeSHA256"] = Digest(vertex.Before),
                ["shaderInputs"] = new JArray(ShaderInputs.Select(Pin)), ["callbackOrder"] = int.MaxValue,
                ["callbackCount"] = 0, ["remainingVariantsObserved"] = 0, ["variants"] = _variants,
                ["variantAvailabilityAccepted"] = false, ["visualAcceptance"] = false,
                ["observationScope"] = "Exact Generic_Basic/Triplanar_Basic ForwardLit snippets after installed URP callbackOrder0; callback never modifies compiler data." };
            LastVariantWitnessPath = directory + "/variant-witness.json";
            DurableCreate(directory + "/before.json", new UTF8Encoding(false).GetBytes(_witness.ToString(Formatting.Indented)));
        }
        internal static void Observe(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (!_observe || shader == null || snippet.passName != "ForwardLit") return;
            string path = AssetDatabase.GetAssetPath(shader).Replace('\\', '/');
            if (path != ShaderInputs[0] && path != ShaderInputs[2]) return;
            lock (ObservationLock)
            {
                _witness["callbackCount"] = (int)_witness["callbackCount"] + 1;
                _witness["remainingVariantsObserved"] = checked((int)_witness["remainingVariantsObserved"] + data.Count);
                for (int i = 0; i < data.Count; i++)
                {
                    if (_variants.Count >= MaximumObservedVariants) { _omittedVariants += data.Count - i; break; }
                    var names = data[i].shaderKeywordSet.GetShaderKeywords().Select(value => value.name).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    if (names.Length > MaximumKeywords || names.Any(value => value == null || value.Length > 128)) { _omittedVariants++; continue; }
                    _variants.Add(new JObject { ["shader"] = shader.name, ["shaderPath"] = path, ["pass"] = snippet.passName,
                        ["stage"] = snippet.shaderType.ToString(), ["platform"] = data[i].shaderCompilerPlatform.ToString(),
                        ["tier"] = data[i].graphicsTier.ToString(), ["keywords"] = new JArray(names),
                        ["instancingOn"] = names.Contains("INSTANCING_ON"), ["alphaTestOn"] = names.Contains("_ALPHATEST_ON") });
                }
            }
        }
        static void ReleaseRequiredFeatureCollections(JArray required)
        {
            var expected = (required ?? new JArray()).Cast<JObject>().ToDictionary(row => row.Value<string>("path"), StringComparer.Ordinal);
            foreach (string path in expected.Keys)
                Need(Regex.IsMatch(path, "^Assets/Art/Kromka/PreparedArchitecture/[0-9a-f]{32}/Shared/required_material_features_s_[0-9]{5}\\.shadervariants$", RegexOptions.CultureInvariant),
                    "feature collection cleanup path is not exact owned output");
            var loaded = Resources.FindObjectsOfTypeAll<ShaderVariantCollection>()
                .Where(value => value != null && expected.ContainsKey(AssetDatabase.GetAssetPath(value))).ToArray();
            var ids = new HashSet<string>(loaded.Select(value => value.GetEntityId().ToString()), StringComparer.Ordinal);
            var failures = new List<Exception>(); var attempts = new JArray();
            foreach (var value in loaded)
            {
                string path = AssetDatabase.GetAssetPath(value), id = value.GetEntityId().ToString();
                var row = new JObject { ["path"] = path, ["nativeId"] = id, ["dirtyBeforeUnload"] = EditorUtility.IsDirty(value), ["unloadAttempted"] = false };
                try
                {
                    var source = expected[path];
                    Need(AssetDatabase.IsMainAsset(value) && !EditorUtility.IsDirty(value)
                        && Digest(File.ReadAllBytes(path)) == source.Value<string>("sha256")
                        && Digest(File.ReadAllBytes(path + ".meta")) == source.Value<string>("metaSHA256"),
                        "owned feature collection changed or dirty before post-build unload: " + path);
                    row["savedIdentityAndBytesUnchanged"] = true; row["unloadAttempted"] = true;
                    Resources.UnloadAsset(value);
                }
                catch (Exception error) { row["error"] = error.GetType().Name + ": " + error.Message; failures.Add(error); }
                attempts.Add(row);
            }
            var remaining = Resources.FindObjectsOfTypeAll<ShaderVariantCollection>().Where(value => value != null).ToArray();
            bool idsAbsent = !remaining.Any(value => ids.Contains(value.GetEntityId().ToString()));
            int pathResidues = remaining.Count(value => expected.ContainsKey(AssetDatabase.GetAssetPath(value)));
            if (_witness != null) _witness["requiredFeatureCollectionNativeCleanup"] = new JObject {
                ["phase"] = "finally-after-native-build-return-or-error", ["declaredCollections"] = expected.Count,
                ["loadedOwnedCollections"] = loaded.Length, ["attempts"] = attempts, ["requestedNativeIdsAbsent"] = idsAbsent,
                ["ownedPathResidues"] = pathResidues, ["unrelatedCollectionsDestroyed"] = false,
                ["dirtyClearSaveOrWarmupCalled"] = false, ["completed"] = failures.Count == 0 && idsAbsent && pathResidues == 0 };
            if (!idsAbsent || pathResidues != 0) failures.Add(new InvalidOperationException("Owned feature collection remained loaded after native build"));
            if (failures.Count > 0) throw new AggregateException("Required feature collection cleanup failed", failures);
        }
        static void FinishObservation(bool built, Setting vertex, Setting graphics, Exception failure, List<Exception> cleanup)
        {
            if (_witness == null) return;
            // Prove the graph and installed stripping implementation stayed fixed;
            // this records remaining variants, not native compiled/GPU acceptance.
            foreach (var pin in (JArray)_witness["shaderInputs"])
                Need(Digest(File.ReadAllBytes((string)pin["path"])) == (string)pin["sha256"], "shader source/stripper changed during owned build");
            foreach (JObject collection in (JArray)_witness["requiredMaterialFeatureCollections"])
            {
                Need(Digest(File.ReadAllBytes(collection.Value<string>("path"))) == collection.Value<string>("sha256")
                    && Digest(File.ReadAllBytes(collection.Value<string>("path") + ".meta")) == collection.Value<string>("metaSHA256"),
                    "owned required-feature collection changed during build");
                var observations = new JArray();
                foreach (JObject requirement in (JArray)collection["keywordCombinations"])
                {
                    string[] required = ((JArray)requirement["keywords"]).Values<string>().ToArray();
                    bool instancing = requirement.Value<bool>("instancingOn");
                    bool observedFragment = _variants.Cast<JObject>().Any(row => row.Value<string>("shaderPath") == collection.Value<string>("shaderPath")
                        && row.Value<string>("stage") == "Fragment");
                    int matches = _variants.Cast<JObject>().Count(row => row.Value<string>("shaderPath") == collection.Value<string>("shaderPath")
                        && row.Value<string>("stage") == "Fragment"
                        && row.Value<bool>("instancingOn") == instancing && required.All(name => ((JArray)row["keywords"]).Values<string>().Contains(name)));
                    observations.Add(new JObject { ["keywords"] = new JArray(required), ["instancingOn"] = instancing,
                        ["remainingForwardSnippetRowsContainingRequiredKeywords"] = matches,
                        ["matchingShaderForwardFragmentRowsObserved"] = observedFragment,
                        ["absenceProvedByUnomittedWitness"] = matches == 0 && _omittedVariants == 0 && observedFragment,
                        ["compiledProgramOrPixelsAccepted"] = false });
                }
                collection["postUrpForwardKeywordObservations"] = observations;
            }
            _witness["nativeBuildReturnedManifest"] = built;
            _witness["playerSettingsRestored"] = vertex.Restored;
            _witness["graphicsSettingsRestored"] = graphics.Restored;
            _witness["buildError"] = failure?.GetType().Name + (failure == null ? "" : ": " + failure.Message);
            _witness["cleanupErrors"] = new JArray(cleanup.Select(value => value.GetType().Name + ": " + value.Message));
            _witness["omittedVariants"] = _omittedVariants;
            byte[] bytes = new UTF8Encoding(false).GetBytes(_witness.ToString(Formatting.Indented));
            while (bytes.Length > MaximumWitnessBytes && _variants.Count > 0)
            {
                _variants.RemoveAt(_variants.Count - 1); _omittedVariants++; _witness["omittedVariants"] = _omittedVariants;
                bytes = new UTF8Encoding(false).GetBytes(_witness.ToString(Formatting.Indented));
            }
            _witness["completeObservation"] = _omittedVariants == 0;
            bytes = new UTF8Encoding(false).GetBytes(_witness.ToString(Formatting.Indented));
            Need(bytes.Length <= MaximumWitnessBytes, "bounded variant witness exceeded cap");
            DurableCreate(LastVariantWitnessPath, bytes);
        }

        public static AssetBundleManifest Build(string output, AssetBundleBuild[] builds, BuildTarget target, bool preserveInstancingVariants = false, JArray requiredMaterialFeatures = null)
        {
            Need(!_active && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling
                && !BuildPipeline.isBuildingPlayer, "requires a non-reentrant idle Edit-mode build");
            Need(builds != null && builds.Length > 0 && !string.IsNullOrEmpty(output), "missing explicit bundle build set");
            var settings = Resources.FindObjectsOfTypeAll<PlayerSettings>();
            Need(settings.Length == 1, "requires exactly one native PlayerSettings object");
            using var vertex = new Setting(settings[0], SettingsPath, Property, 0);
            using var graphics = preserveInstancingVariants ? new Setting(GraphicsSettings.GetGraphicsSettings(), GraphicsPath, InstancingProperty, KeepAllInstancing) : null;
            LastOriginalMask = vertex.Original; LastRestored = false; LastInstancingRestored = !preserveInstancingVariants;
            LastVariantWitnessPath = null; _witness = null; _variants = null;
            if (graphics != null)
            {
                BeginObservation(output, target, vertex, graphics);
                _witness["requiredMaterialFeatureCollections"] = requiredMaterialFeatures?.DeepClone() ?? new JArray();
                _witness["materialFeatureSelection"] = "Actual enabled declared material keyword combinations only; noninstanced and instanced draw forms, no global keyword Cartesian expansion.";
                _witness["runtimeWarmupOrGlobalPreloadRequested"] = false;
            }
            var cleanup = new List<Exception>(); Exception failure = null; AssetBundleManifest manifest = null;
            _active = true;
            try
            {
                vertex.Apply(); graphics?.Apply(); _observe = graphics != null;
                manifest = BuildPipeline.BuildAssetBundles(output, builds,
                    BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ForceRebuildAssetBundle, target);
                Need(manifest != null, "native bundle build failed");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                _observe = false;
                // BuildAssetBundles may reload an SVC after preparation unloaded it.
                // Its exact owned type/path is not part of the staged Mesh/Material/
                // Texture/Shader inventory, so complete this independent cleanup on
                // both success and failure before the ordinary settings restoration.
                try { ReleaseRequiredFeatureCollections(requiredMaterialFeatures); } catch (Exception error) { cleanup.Add(error); }
                // Attempt both independent restorations, even after a native build
                // error or one restoration failure. Never hide the primary cause.
                try { graphics?.Restore(); LastInstancingRestored = graphics == null || graphics.Restored; } catch (Exception error) { cleanup.Add(error); }
                try { vertex.Restore(); LastRestored = vertex.Restored; } catch (Exception error) { cleanup.Add(error); }
                try { if (graphics != null) FinishObservation(manifest != null, vertex, graphics, failure, cleanup); } catch (Exception error) { cleanup.Add(error); }
                _witness = null; _variants = null; _active = false;
            }
            if (cleanup.Count > 0) { if (failure != null) cleanup.Insert(0, failure); throw new AggregateException("Prepared bundle build/restoration failed", cleanup); }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            return manifest;
        }
    }

    /// <summary>Read-only witness after the installed URP stripper (callbackOrder0).</summary>
    public sealed class RoaPreparedShaderVariantBuildWitness : IPreprocessShaders
    {
        public int callbackOrder => int.MaxValue;
        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
            => RoaPreparedRenderBundleBuildPolicy.Observe(shader, snippet, data);
    }
}
#endif
