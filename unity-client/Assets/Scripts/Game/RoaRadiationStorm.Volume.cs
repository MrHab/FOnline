using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaRadiationStorm
    {
        private const int FrontSamples = 49;
        private const float FrontHalfSpan = 120f;
        private const float FrontHeight = 68f;
        private UniversalAdditionalCameraData _stormDepthCamera;
        private CameraOverrideOption _previousStormDepth;
        private Material _volumeMaterial;
        private Texture2D _frontProfile;
        private Texture3D _stormDensity;
        private readonly Renderer[] _frontVolumes = new Renderer[2];
        private MaterialPropertyBlock _frontProperties;
        private readonly Color[] _frontPixels = new Color[FrontSamples * 2];

        private void EnsureStormVolumes()
        {
            if (_volumeMaterial != null) return;
            _frontProperties = new MaterialPropertyBlock();
            _frontProfile = new Texture2D(FrontSamples, 2, TextureFormat.RGBAHalf, false, true)
            { name = "Storm moving front profile", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            const int size = 32;
            var pixels = new Color32[size * size * size];
            for (int z = 0; z < size; z++) for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                // Periodic value noise is filtered in three dimensions by the GPU.
                uint hash = unchecked((uint)x * 374761393u + (uint)y * 668265263u + (uint)z * 2246822519u);
                hash = unchecked((hash ^ (hash >> 13)) * 1274126177u);
                byte n = (byte)(hash >> 24);
                pixels[(z * size + y) * size + x] = new Color32(n, n, n, 255);
            }
            _stormDensity = new Texture3D(size, size, size, TextureFormat.RGBA32, false)
            { name = "Storm 3D density", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            _stormDensity.SetPixels32(pixels); _stormDensity.Apply(false, true);
            _volumeMaterial = new Material(LoadShader("RealmOfAshes/StormVolume", "RealmOfAshes/Storm Volume")) { name = "Storm volume" };
            _volumeMaterial.SetTexture("_FrontProfile", _frontProfile);
            _volumeMaterial.SetTexture("_DensityNoise", _stormDensity);
            for (int edge = 0; edge < 2; edge++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = edge == 0 ? "Storm leading volume" : "Storm trailing volume";
                go.transform.SetParent(_visualRoot.transform, false);
                Collider collider = go.GetComponent<Collider>();
                collider.enabled = false;
                if (Application.isPlaying) Destroy(collider); else DestroyImmediate(collider);
                Renderer renderer = go.GetComponent<Renderer>();
                renderer.sharedMaterial = _volumeMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
                renderer.enabled = false; _frontVolumes[edge] = renderer;
            }
        }

        private void UpdateStormVolumes(Vector3 player, bool local, Vector2 dl, Vector2 nl, float kmPerMetre, double now)
        {
            if (!local) { HideStormVolumes(); return; }
            Camera camera = Camera.main;
            if (camera != null && (_stormDepthCamera == null || _stormDepthCamera.gameObject != camera.gameObject))
            {
                RestoreStormDepth();
                _stormDepthCamera = camera.GetUniversalAdditionalCameraData();
                _previousStormDepth = _stormDepthCamera.requiresDepthOption;
                _stormDepthCamera.requiresDepthOption = CameraOverrideOption.On;
            }
            Vector2 origin = new Vector2(player.x, player.z);
            float baseY = player.y - 1.2f;
            for (int edge = 0; edge < 2; edge++)
            {
                bool lead = edge == 0;
                float min = float.MaxValue, max = float.MinValue, nearest = float.MaxValue;
                for (int i = 0; i < FrontSamples; i++)
                {
                    float across = Mathf.Lerp(-FrontHalfSpan, FrontHalfSpan, i / (float)(FrontSamples - 1));
                    Vector2 b = origin + nl * across, g = Frame.LocalToGlobal(b.x, b.y);
                    double boundary = lead ? Path.LeadAt(Path.Across(g.x, g.y), now) : Path.TrailAt(Path.Across(g.x, g.y), now);
                    float distance = (float)((boundary - Path.Along(g.x, g.y)) / kmPerMetre);
                    min = Mathf.Min(min, distance); max = Mathf.Max(max, distance); nearest = Mathf.Min(nearest, Mathf.Abs(distance));
                    _frontPixels[edge * FrontSamples + i] = new Color(distance, 0f, 0f, 1f);
                }
                Renderer renderer = _frontVolumes[edge];
                renderer.enabled = nearest < 650f;
                if (!renderer.enabled) continue;
                float low = min - (lead ? 100f : 18f), high = max + (lead ? 18f : 100f);
                Vector2 center = origin + dl * ((low + high) * .5f);
                renderer.transform.SetPositionAndRotation(new Vector3(center.x, baseY + FrontHeight * .5f, center.y),
                    Quaternion.LookRotation(new Vector3(dl.x, 0f, dl.y), Vector3.up));
                renderer.transform.localScale = new Vector3(FrontHalfSpan * 2f, FrontHeight, high - low);
                _frontProperties.Clear();
                _frontProperties.SetVector("_FrontOrigin", new Vector4(origin.x, baseY, origin.y, FrontHalfSpan));
                _frontProperties.SetVector("_FrontAxes", new Vector4(dl.x, dl.y, nl.x, nl.y));
                _frontProperties.SetVector("_FrontSettings", new Vector4(lead ? 1f : -1f, lead ? .25f : .75f,
                    _lowQuality ? 10f : 24f, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(540f, 650f, nearest))));
                renderer.SetPropertyBlock(_frontProperties);
            }
            _frontProfile.SetPixels(_frontPixels); _frontProfile.Apply(false, false);
        }

        private void HideStormVolumes()
        {
            RestoreStormDepth();
            foreach (Renderer renderer in _frontVolumes) if (renderer != null) renderer.enabled = false;
        }

        private void RestoreStormDepth()
        {
            if (_stormDepthCamera != null) _stormDepthCamera.requiresDepthOption = _previousStormDepth;
            _stormDepthCamera = null;
        }

        private void ReleaseStormVolumes()
        {
            RestoreStormDepth();
            if (_volumeMaterial != null) Destroy(_volumeMaterial);
            if (_frontProfile != null) Destroy(_frontProfile);
            if (_stormDensity != null) Destroy(_stormDensity);
            _volumeMaterial = null; _frontProfile = null; _stormDensity = null;
        }
    }
}
