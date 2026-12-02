using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldLighting
    {
        // Also used by the paired native visual/performance probe. Never changes resolution.
        public bool StreetPresentationEnabled = true;
        public bool StvorStreetActive => StreetPresentationEnabled && _localWorldActive && _location?.Id == "sluiceCity";
        public void RefreshStreetPresentation() => ApplyCurrentHour(true);
        private LightingSample StreetSample(LightingSample sample)
        {
            if (!StreetPresentationEnabled || _location?.Id != "sluiceCity") return sample;
            float day = sample.Daylight;
            sample.SunColor = Color.Lerp(sample.SunColor, new Color(1f,.94f,.84f), day*.7f);
            sample.FillColor = Color.Lerp(sample.FillColor, new Color(.77f,.83f,.87f), day*.58f);
            sample.HemiSkyColor = Color.Lerp(sample.HemiSkyColor, new Color(.73f,.80f,.86f), day*.45f);
            sample.HemiGroundColor = Color.Lerp(sample.HemiGroundColor, new Color(.40f,.37f,.32f), day*.3f);
            sample.FillIntensity *= 1-.12f*day;
            sample.FogColor = Color.Lerp(sample.FogColor, new Color(.57f,.61f,.63f), day*.65f);
            sample.FogDensity = Mathf.Max(sample.FogDensity, .0026f*day);
            return sample;
        }
    }
}
