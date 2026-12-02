using System;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Облегчённые модели: tools/optimize-glb.js кладёт копии GLB с JPEG-текстурами
    /// в public/assets/models-lite/, сервер отдаёт их по /assets/models-lite/* с
    /// фолбэком на оригинал (server.js). Оригиналы и их утверждённые хэши не трогаются.
    /// </summary>
    public static class RoaModelUrl
    {
        public static bool UseLite = true;
        public const string WeaponCatalogVersion = "3-e5d409ce";
        public const string BurnedModelVersion = "polygon-2";
        public const string ListenerModelVersion = "reference-1";
        public const string DustlingModelVersion = "reference-1";
        public const string RykhlyakModelVersion = "reference-1";
        public const string GariModelVersion = "rodin-1";
        public const string MournerModelVersion = "waterworks-1";

        public static string Lite(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            // Local editor previews have no HTTP cache or models-lite fallback.
            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return url;

            string resolved = UseLite
                ? url.Replace("/assets/models/", "/assets/models-lite/")
                : url;

            if (resolved.IndexOf("/npc_kromka_burned.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=burned-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=burned-" + BurnedModelVersion;

            if (resolved.IndexOf("/npc_kromka_listener.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=listener-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=listener-" + ListenerModelVersion;

            if (resolved.IndexOf("/npc_kromka_dustling.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=dustling-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=dustling-" + DustlingModelVersion;

            if (resolved.IndexOf("/npc_kromka_rykhlyak.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=rykhlyak-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=rykhlyak-" + RykhlyakModelVersion;

            if (resolved.IndexOf("/npc_kromka_gari.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=gari-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=gari-" + GariModelVersion;

            if (resolved.IndexOf("/npc_kromka_mourner.glb", StringComparison.OrdinalIgnoreCase) >= 0
                && resolved.IndexOf("v=mourner-", StringComparison.OrdinalIgnoreCase) < 0)
                resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?") + "v=mourner-" + MournerModelVersion;

            // Weapon GLB filenames remain stable between catalog rebuilds. Give the
            // browser a catalog revision so an older cached model cannot survive a
            // deployment while a newly requested weapon already shows the new art.
            if (resolved.IndexOf("/assets/models-lite/weapons/", StringComparison.OrdinalIgnoreCase) >= 0
                || resolved.IndexOf("/assets/models/weapons/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (resolved.IndexOf("?v=", StringComparison.OrdinalIgnoreCase) < 0
                    && resolved.IndexOf("&v=", StringComparison.OrdinalIgnoreCase) < 0)
                    resolved += (resolved.IndexOf('?') >= 0 ? "&" : "?")
                        + "v=weapon-catalog-" + WeaponCatalogVersion;
            }

            return resolved;
        }
    }
}
