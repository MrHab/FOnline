using System;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Native behavioural regression for underground light and surface restoration.</summary>
    public static class RoaBankInteriorLightingProbe
    {
        public static void Run()
        {
            var host = new GameObject("BankInteriorLightingProbe");
            try
            {
                var lighting = host.AddComponent<RoaWorldLighting>();
                typeof(RoaWorldLighting).GetMethod("Awake", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(lighting, null);
                lighting.FollowServerWorldHour = false;
                var bank = new LocationDefinition { Id = "stvorBank", Kind = "interior", Safe = true };
                var surface = new LocationDefinition { Id = "sluiceCity", Kind = "settlement", Safe = true };
                lighting.SetLocation(surface, null);
                lighting.SetLocalWorldActive(true);
                Quaternion surfaceDirection = lighting.Sun.transform.rotation;
                float surfaceIntensity = lighting.Sun.intensity;
                Need(lighting.Sun.shadows == LightShadows.Soft, "Surface sun no longer requests shadows");

                lighting.SetLocation(bank, null);
                Need(lighting.BankInteriorActive, "Bank profile was not selected");
                Quaternion bankDirection = lighting.Sun.transform.rotation;
                Need(Vector3.Dot(-lighting.Sun.transform.forward, Vector3.back) > 0.35f,
                    "Bank ceiling bounce does not illuminate the vault-facing vertical surfaces");
                Color bankAmbient = RenderSettings.ambientSkyColor;
                Need(Mathf.Abs(lighting.Sun.color.r - lighting.Sun.color.b) < .04f,
                    "Bank main bounce introduces a room-wide warm or cold colour cast");
                Need(Mathf.Abs(bankAmbient.r - bankAmbient.b) < .04f,
                    "Bank ambient introduces a room-wide colour cast");
                foreach (float hour in new[] { 0f, 6f, 12f, 18f })
                {
                    lighting.FixedWorldHour = hour;
                    lighting.SetLocation(bank, null);
                    lighting.SetRain(1f, 1f, 1f, 1f, 1f);
                    lighting.SetWeather(1f, 1f);
                    lighting.SetLightningFlash(1f);
                    lighting.RefreshWeather();
                    Need(lighting.Sun.shadows == LightShadows.Soft, "Bank key no longer requests furniture/actor silhouettes");
                    Need(Mathf.Abs(lighting.Sun.intensity - 0.60f) < .0001f, "Underground key changes with hour/weather");
                    Need(Quaternion.Angle(lighting.Sun.transform.rotation, bankDirection) < .001f, "Underground key rotates with time");
                    Need(RenderSettings.ambientSkyColor == bankAmbient, "Underground ambient changes with weather");
                    Need(RenderSettings.fogDensity == 0f, "Outdoor storm fog entered the bank");
                    Need(!lighting.Moon.enabled && !lighting.ReliefRim.enabled && !lighting.LightningLight.enabled,
                        "Outdoor light entered the underground bank");
                    Need(lighting.WetReflection == null || !lighting.WetReflection.enabled, "Outdoor wet sky reflection entered the bank");
                }

                lighting.SetRain(0f, 0f, 0f);
                lighting.SetWeather(0f, 0f);
                lighting.SetLightningFlash(0f);
                lighting.FixedWorldHour = RoaWorldLighting.WebFixedWorldHour;
                lighting.SetLocation(surface, null);
                lighting.RefreshWeather();
                Need(!lighting.BankInteriorActive, "Bank override persisted outside");
                Need(Mathf.Abs(lighting.Sun.intensity - surfaceIntensity) < .0001f, "Surface sun intensity was not restored");
                Need(Quaternion.Angle(lighting.Sun.transform.rotation, surfaceDirection) < .001f, "Surface sun direction was not restored");
                Need(lighting.Sun.shadows == LightShadows.Soft, "Surface shadows were not restored");
                lighting.SetWeather(1f, 1f);
                lighting.RefreshWeather();
                Need(RenderSettings.fogDensity > 0f, "Outdoor weather was disabled by the bank override");
                lighting.SetLocalWorldActive(false);
                Debug.Log("[ROA] Bank interior lighting PASS: day/rain/storm/flash exclusion, fixed object-shadow key, surface restored. Authored shell casting is checked by RoaBankOpticalLighting.AssertRuntime.");
            }
            finally
            {
                var lighting = host.GetComponent<RoaWorldLighting>();
                if (lighting != null) typeof(RoaWorldLighting).GetMethod("OnDestroy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(lighting, null);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
