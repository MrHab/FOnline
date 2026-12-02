using System;

namespace RoaTextureDiagnostic
{
    [Serializable] public sealed class Pin { public string path, sha256; }
    [Serializable] public sealed class TextureSpec
    {
        public string key, guid, sourcePath, sourceSHA256, metaSHA256, assetName, file, bundleSHA256;
        public string automaticImporterFormat, importedEditorFormat, importedGraphicsFormat, effectivePlatformSettingsJson, originalImporterSettingsJson;
        public long bundleBytes;
        public uint crc;
        public int width, height, mipCount;
        public bool readable, streaming;
    }
    [Serializable] public sealed class TextureProfile
    {
        public string schema, id, status, engine, sourceProject, sourceAuditSHA256, target, graphicsApi;
        public int webGLSubtarget;
        public string subtargetName, sourcePlayerSettingsJson, sourceQualitySettingsJson;
        public string sourceWebGLProfileSHA256, sourceSettingsSHA256, sourceQualitySHA256;
        public ScalarProfile scalarProfile;
        public Pin[] inputs;
        public TextureSpec[] textures;
        public bool originalInputsUnchanged, vertexPolicyRestored, productionAdmission;
    }
    [Serializable] public sealed class ScalarProfile
    {
        public int colorSpace, webGLSubtarget, compression, initialMiB, maximumMiB, growthMode, linearStepMiB, geometricCapMiB, powerPreference;
        public float geometricStep, resolutionScalingFixedDPIFactor;
        public bool dataCaching, decompressionFallback, threads, useDefaultGraphicsApis, streaming, uploadPersistent;
        public int mipmapLimit, anisotropic, uploadTimeSlice, uploadBufferMiB;
        public int[] graphicsApis;
        public string serializedPlayerDefaultTextureCompressionList;
        public bool editorOverridesObserved;
        public int editorMaxTextureSizeOverride, editorTextureCompressionOverride;
        public int sourceQualityIndex;
        public string sourceQualityName;
        public string[] sourceQualityNames;
    }
    [Serializable] public sealed class MipObservation { public int level, width, height; public long bytes; }
    [Serializable] public sealed class FormatSupport { public string format, error; public bool available, supported; }
    [Serializable] public sealed class TextureObservation
    {
        public string stage, key, bundleId, textureId, format, graphicsFormat;
        public int width, height, mipCount, loadedMipmapLevel;
        public bool readable, streaming, formatSupported, profilerTextureAvailable, profilerBundleAvailable, aliveInFullSet, actualUnloadCompleted, destroyedAfterUnload;
        public long profilerTextureBytes, formatMipStorageBytes, profilerBundleBytes;
        public MipObservation[] mips;
    }
    [Serializable] public sealed class MemoryObservation
    {
        public string stage, browserJson;
        public int frame, held, nativeOperations;
        public double seconds;
        public long allocated, reserved, managedUsed;
        public bool allocatedAvailable, reservedAvailable, managedUsedAvailable;
    }
    [Serializable] public sealed class DiagnosticReport
    {
        public string schema, id, status, error, profileSHA256, engine, platform, deviceName, deviceType;
        public string graphicsVersion, operatingSystem, qualityName, startedUtc, finishedUtc;
        public int qualityIndex, mipmapLimit, nativePending, maximumNativeOperations, maximumHeld, actualUnloadCallbacks, screenWidth, screenHeight;
        public bool renderScale100, cleanupVerified, expectedAll25Observed, all25AliveTogether;
        public bool fullMipCoverage, browserSupportRequiredForCompressedCost, productionAdmission, gpuAllocatorHighwaterMeasured, mapFPSAccepted;
        public long peakObservedAllocated, peakObservedReserved;
        public TextureObservation[] rows;
        public MemoryObservation[] observations;
        public FormatSupport[] formatSupport;
        public string[] warnings, limitations, unreleasedObjects;
    }
}
