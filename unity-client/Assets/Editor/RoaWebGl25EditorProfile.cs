#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RoaTextureDiagnostic
{
    public static class RoaWebGl25EditorProfile
    {
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException("WebGL25 scalar profile: " + message); }
        public static ScalarProfile Capture()
        {
            // First version deliberately handles only the actual current empty default-format table.
            string settings = File.ReadAllText("ProjectSettings/ProjectSettings.asset");
            Need(settings.Contains("  m_BuildTargetDefaultTextureCompressionFormat: []"), "new nonempty player compression table requires explicit support, not an assumed default");
            Need(TextureMipmapLimitGroups.GetGroups().Length == 0, "mipmap groups are not supported by this current-profile fixture");
            int maxOverride = EditorUserBuildSettings.overrideMaxTextureSize;
            int compressionOverride = (int)EditorUserBuildSettings.overrideTextureCompression;
            Need(maxOverride == 0 && compressionOverride == (int)UnityEditor.Build.OverrideTextureCompression.NoOverride,
                "unexpected editor texture overrides: max=" + maxOverride + ", compression=" + compressionOverride);
            return new ScalarProfile { colorSpace = (int)PlayerSettings.colorSpace, webGLSubtarget = (int)EditorUserBuildSettings.webGLBuildSubtarget,
                graphicsApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.WebGL).Select(x => (int)x).ToArray(),
                useDefaultGraphicsApis = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.WebGL),
                compression = (int)PlayerSettings.WebGL.compressionFormat, dataCaching = PlayerSettings.WebGL.dataCaching,
                decompressionFallback = PlayerSettings.WebGL.decompressionFallback, threads = PlayerSettings.WebGL.threadsSupport,
                initialMiB = PlayerSettings.WebGL.initialMemorySize, maximumMiB = PlayerSettings.WebGL.maximumMemorySize,
                growthMode = (int)PlayerSettings.WebGL.memoryGrowthMode, linearStepMiB = PlayerSettings.WebGL.linearMemoryGrowthStep,
                geometricStep = PlayerSettings.WebGL.geometricMemoryGrowthStep, geometricCapMiB = PlayerSettings.WebGL.memoryGeometricGrowthCap,
                powerPreference = (int)PlayerSettings.WebGL.powerPreference, mipmapLimit = QualitySettings.globalTextureMipmapLimit,
                streaming = QualitySettings.streamingMipmapsActive, anisotropic = (int)QualitySettings.anisotropicFiltering,
                uploadTimeSlice = QualitySettings.asyncUploadTimeSlice, uploadBufferMiB = QualitySettings.asyncUploadBufferSize,
                uploadPersistent = QualitySettings.asyncUploadPersistentBuffer, resolutionScalingFixedDPIFactor = QualitySettings.resolutionScalingFixedDPIFactor,
                serializedPlayerDefaultTextureCompressionList = "[]", editorOverridesObserved = true,
                editorMaxTextureSizeOverride = maxOverride, editorTextureCompressionOverride = compressionOverride, sourceQualityIndex = QualitySettings.GetQualityLevel(),
                sourceQualityName = QualitySettings.names[QualitySettings.GetQualityLevel()], sourceQualityNames = QualitySettings.names };
        }
        public static void ApplyToIsolatedProject(ScalarProfile value)
        {
            Need(File.Exists("ProbeInput/ISOLATED_ROA_WEBGL25_PROJECT") && value.webGLSubtarget == 0 && value.mipmapLimit == 0
                && !value.streaming && value.resolutionScalingFixedDPIFactor == 1, "isolated current full-mip100% profile required");
            Need(value.editorOverridesObserved && value.editorMaxTextureSizeOverride == 0
                && value.editorTextureCompressionOverride == (int)UnityEditor.Build.OverrideTextureCompression.NoOverride,
                "source editor overrides were not observed or are nondefault; do not infer missing values as0");
            Need(EditorUserBuildSettings.overrideMaxTextureSize == 0
                && EditorUserBuildSettings.overrideTextureCompression == UnityEditor.Build.OverrideTextureCompression.NoOverride,
                "isolated startup has a global texture override");
            Need(PlayerSettings.GetPreloadedAssets().Length == 0 && GraphicsSettings.defaultRenderPipeline == null
                && QualitySettings.renderPipeline == null, "neutral isolated baseline has preloads/render-pipeline assets");
            Need(QualitySettings.names.SequenceEqual(value.sourceQualityNames) && value.sourceQualityIndex >= 0
                && value.sourceQualityIndex < QualitySettings.names.Length && QualitySettings.names[value.sourceQualityIndex] == value.sourceQualityName,
                "isolated source quality name/index schema differs; do not substitute fresh default quality0");
            QualitySettings.SetQualityLevel(value.sourceQualityIndex, false);
            PlayerSettings.colorSpace = (ColorSpace)value.colorSpace;
            EditorUserBuildSettings.webGLBuildSubtarget = (WebGLTextureSubtarget)value.webGLSubtarget;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WebGL, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.WebGL, value.graphicsApis.Select(x => (GraphicsDeviceType)x).ToArray());
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WebGL, value.useDefaultGraphicsApis);
            PlayerSettings.WebGL.compressionFormat = (WebGLCompressionFormat)value.compression;
            PlayerSettings.WebGL.dataCaching = value.dataCaching; PlayerSettings.WebGL.decompressionFallback = value.decompressionFallback;
            PlayerSettings.WebGL.threadsSupport = value.threads; PlayerSettings.WebGL.initialMemorySize = value.initialMiB;
            PlayerSettings.WebGL.maximumMemorySize = value.maximumMiB; PlayerSettings.WebGL.memoryGrowthMode = (WebGLMemoryGrowthMode)value.growthMode;
            PlayerSettings.WebGL.linearMemoryGrowthStep = value.linearStepMiB; PlayerSettings.WebGL.geometricMemoryGrowthStep = value.geometricStep;
            PlayerSettings.WebGL.memoryGeometricGrowthCap = value.geometricCapMiB; PlayerSettings.WebGL.powerPreference = (WebGLPowerPreference)value.powerPreference;
            QualitySettings.globalTextureMipmapLimit = value.mipmapLimit; QualitySettings.streamingMipmapsActive = value.streaming;
            QualitySettings.anisotropicFiltering = (AnisotropicFiltering)value.anisotropic; QualitySettings.asyncUploadTimeSlice = value.uploadTimeSlice;
            QualitySettings.asyncUploadBufferSize = value.uploadBufferMiB; QualitySettings.asyncUploadPersistentBuffer = value.uploadPersistent;
            QualitySettings.resolutionScalingFixedDPIFactor = value.resolutionScalingFixedDPIFactor;
            Need(JsonUtility.ToJson(Capture()) == JsonUtility.ToJson(value), "isolated typed values do not exactly reproduce source profile");
        }
    }
}
#endif
