using System;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>One municipal lighting circuit with a bounded realtime light budget.</summary>
    public sealed class RoaStvorInfrastructureLighting : MonoBehaviour
    {
        [SerializeField] Light[] fixtures = Array.Empty<Light>();
        [SerializeField] Renderer[] bulbs = Array.Empty<Renderer>();
        [SerializeField] float[] fixturePowers = Array.Empty<float>();
        static readonly int Emission = Shader.PropertyToID("_EmissionColor");
        readonly int[] nearest = new int[6];
        readonly float[] distances = new float[6];
        MaterialPropertyBlock properties;
        RoaWorldLighting world;
        RoaPlayerController player;
        float nextUpdate, nextLookup;
        bool probing;
        float lastNight = -1f;
        Light previewSun;
        bool previewSunWasEnabled;

        public int ActiveLightCount { get; private set; }
        public int FixtureCount => fixtures.Length;

        void OnEnable()
        {
            if (!Application.isPlaying) return;
            // The saved city keeps a sun for authoring. In a running game its
            // light must not add permanent daylight over RoaWorldLighting.
            foreach (var root in gameObject.scene.GetRootGameObjects())
                foreach (var light in root.GetComponentsInChildren<Light>(true))
                    if (light.type == LightType.Directional && light.name == "Sun_AUTHORED")
                    {
                        previewSun = light;
                        previewSunWasEnabled = light.enabled;
                        light.enabled = false;
                        return;
                    }
        }

        public void Configure(Light[] lights, Renderer[] luminousSurfaces)
        {
            fixtures = lights ?? Array.Empty<Light>();
            bulbs = luminousSurfaces ?? Array.Empty<Renderer>();
            fixturePowers = new float[fixtures.Length];
            for (int i = 0; i < fixtures.Length; i++)
            {
                if (fixtures[i] == null) continue;
                fixturePowers[i] = fixtures[i].intensity;
                fixtures[i].shadows = LightShadows.None;
            }
        }

        void Update()
        {
            if (probing || Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + .25f;
            if (Time.unscaledTime >= nextLookup)
            {
                nextLookup = Time.unscaledTime + 2f;
                if (world == null) world = FindFirstObjectByType<RoaWorldLighting>();
                if (player == null) player = FindFirstObjectByType<RoaPlayerController>();
            }
            var camera = Camera.main;
            var focus = player != null ? player.transform.position : camera != null ? camera.transform.position : transform.position;
            Apply(world != null && world.LocalWorldActive ? world.CurrentSample.Night : 0f, Application.isMobilePlatform, focus);
        }

        public void ApplyForProbe(float night, bool mobile, Vector3 focus)
        {
            probing = true;
            Apply(night, mobile, focus);
        }

        public void ReleaseProbe() { probing = false; nextUpdate = 0f; }

        void Apply(float night, bool mobile, Vector3 focus)
        {
            night = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.05f, .65f, night));
            int budget = mobile ? 3 : 6;
            for (int i = 0; i < nearest.Length; i++) { nearest[i] = -1; distances[i] = float.PositiveInfinity; }
            if (night > .01f)
            {
                for (int i = 0; i < fixtures.Length; i++)
                {
                    var light = fixtures[i];
                    if (light == null) continue;
                    var delta = light.transform.position - focus;
                    float distance = delta.x * delta.x + delta.z * delta.z;
                    // Do not light an unloaded/distant part of the city.
                    if (distance > 55f * 55f) continue;
                    for (int slot = 0; slot < budget; slot++)
                    {
                        if (distance >= distances[slot]) continue;
                        for (int j = budget - 1; j > slot; j--) { distances[j] = distances[j - 1]; nearest[j] = nearest[j - 1]; }
                        distances[slot] = distance; nearest[slot] = i; break;
                    }
                }
            }
            ActiveLightCount = 0;
            for (int i = 0; i < fixtures.Length; i++)
            {
                var light = fixtures[i];
                if (light == null) continue;
                bool active = false;
                for (int j = 0; j < budget; j++) active |= nearest[j] == i;
                light.enabled = active;
                if (!active) continue;
                light.shadows = LightShadows.None;
                light.intensity = (i < fixturePowers.Length ? fixturePowers[i] : 2f) * night;
                ActiveLightCount++;
            }
            if (Mathf.Abs(lastNight - night) < .01f) return;
            lastNight = night;
            if (properties == null) properties = new MaterialPropertyBlock();
            foreach (var bulb in bulbs)
            {
                if (bulb == null) continue;
                bulb.GetPropertyBlock(properties);
                properties.SetColor(Emission, new Color(1f, .64f, .27f) * Mathf.Lerp(.015f, 3f, night));
                bulb.SetPropertyBlock(properties);
            }
        }

        void OnDisable()
        {
            foreach (var light in fixtures) if (light != null) light.enabled = false;
            if (previewSun != null) previewSun.enabled = previewSunWasEnabled;
            previewSun = null;
            ActiveLightCount = 0; lastNight = -1f;
        }
    }
}
