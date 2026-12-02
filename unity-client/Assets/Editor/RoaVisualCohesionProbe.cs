#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaVisualCohesionProbe
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [MenuItem("Realm of Ashes/Проверить Visual Cohesion 4.9")]
        public static void Run()
        {
            // Gameplay HUD now remains fully visible in every context. Combat
            // and activities must not fade the map, weapon console or quickbar.
            foreach(RoaHudCanvas.HudFocusMode focus in Enum.GetValues(typeof(RoaHudCanvas.HudFocusMode)))
                foreach(RoaHudCanvas.HudVisualLayer layer in Enum.GetValues(typeof(RoaHudCanvas.HudVisualLayer)))
                    Require(Mathf.Approximately(RoaHudCanvas.FocusLayerAlpha(focus,layer),1f),
                        "always-visible HUD layer faded: "+focus+"/"+layer);

            GameObject hudHost = null;
            try
            {
                hudHost = new GameObject("VisualCohesion49_Hud");
                RoaHudCanvas hud = hudHost.AddComponent<RoaHudCanvas>();
                MethodInfo buildHud = typeof(RoaHudCanvas).GetMethod("Build", PrivateInstance);
                Require(buildHud != null, "adaptive HUD build hook is missing");
                buildHud.Invoke(hud, null);
                Canvas hudCanvas = hudHost.GetComponentInChildren<Canvas>(true);
                RectTransform minimap = hudHost.transform.Find(
                    "AdaptiveGameplayHud/SafeArea/Minimap") as RectTransform;
                RectTransform quickbar = hudHost.transform.Find(
                    "AdaptiveGameplayHud/SafeArea/Quickbar") as RectTransform;
                Text[] hudTexts = hudHost.GetComponentsInChildren<Text>(true);
                Require(hudCanvas != null && hudCanvas.pixelPerfect
                        && minimap?.GetComponent<CanvasGroup>() != null
                        && quickbar?.GetComponent<CanvasGroup>() != null,
                    "HUD focus layers are not pixel-perfect Canvas groups");
                Require(hudTexts.Length >= 20
                        && hudTexts.All(text => text.GetComponent<Shadow>() != null),
                    "small HUD text is missing the one-pixel contrast shadow");
            }
            finally
            {
                if (hudHost != null) UnityEngine.Object.DestroyImmediate(hudHost);
            }

            Debug.Log("[VISUAL COHESION 4.9] готово: HUD=постоянная видимость, текст=pixel-perfect+1px shadow.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("[VISUAL COHESION 4.9] " + message);
        }
    }
}
#endif
