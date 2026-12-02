using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldLighting
    {
        // Deliberately scoped to the authored bank; surface locations and other
        // interiors retain their existing profiles and outdoor weather behaviour.
        public bool BankInteriorActive => _location != null && _location.Id == "stvorBank";

        /// <summary>
        /// Artificial light in the roofless presentation of the underground bank.
        /// The reused main-light slot supplies ceiling bounce and object silhouettes.
        /// Authored cutaway walls never cast onto the hall; their contact shade is baked.
        /// Authored point lights shape the hall and vault; static floor contact
        /// shading and actor contact shadows remain independent of shadow-map quality.
        /// </summary>
        public static LightingSample EvaluateBankInterior(float hour)
        {
            return new LightingSample
            {
                Hour = NormalizeHour(hour),
                SunAltitude = 1f,
                Daylight = 0f,
                Twilight = 0f,
                Night = 0f,
                MoonAmount = 0f,
                SunIntensity = 0.60f,
                MoonIntensity = 0f,
                RimIntensity = 0f,
                HemiIntensity = 0.55f,
                FillIntensity = 0f,
                FogDensity = 0f,
                Exposure = 1.02f,
                GroundTintMix = 0f,
                SunShadows = true,
                SkyColor = HexColor(0x17232b),
                FogColor = HexColor(0x17232b),
                // Neutral artificial bounce preserves concrete/paint hues. Warmth
                // belongs to the authored vault lamps, not the whole room's white balance.
                HemiSkyColor = HexColor(0x8b8783),
                HemiGroundColor = HexColor(0x35322e),
                FillColor = HexColor(0x68635c),
                SunColor = HexColor(0xf6f2ee),
                MoonColor = Color.black,
                RimColor = Color.black
            };
        }
    }
}
