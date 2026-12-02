using System;
using System.Collections.Generic;

namespace Kromka
{
    /// <summary>
    /// Stable scene-name contract for the Unity-authored Kromka world. Runtime
    /// encounter instances intentionally fall back to server-authored geometry.
    /// </summary>
    public static class KromkaLocationSceneCatalog
    {
        /// <summary>3D-карта мира: рельеф, реки, дороги и города, по которым лежит сетка зон.</summary>
        public const string WorldMapSceneName = "KromkaGlobalMap";
        public const string WorldMapScenePath = "Assets/Scenes/Kromka/KromkaGlobalMap.unity";
        public const string WorldMapDetailsSceneName = "KromkaGlobalMapDetails";
        public const string WorldMapDetailsScenePath = "Assets/Scenes/Kromka/KromkaGlobalMapDetails.unity";

        private static readonly HashSet<string> LocationIds = new HashSet<string>(
            new[]
            {
                "settlement", "caravanCamp", "scrapTown", "relayStation",
                "klimAmmoWorks", "scrapOutpost", "scrapFoundry", "relayOutpost",
                "relayWorkshop", "solarArray", "oldDepot", "resourceDryWaterPump",
                "resourceChemSpring", "resourceIronMine", "resourceKlimQuarry",
                "resourceOilPump", "resourceOldKlimFarm", "resourceScrapFields",
                "resourceSiliconRidge", "resourceTireDepot", "antHive", "geckoCanyon",
                "radscorpionNest", "mutantCrater", "randomAshGrove", "randomDryBasin",
                "randomRuinedRoad", "randomEncounter", "wasteland", "tutorialCaravanYard",
                "sluiceCity", "stvorBank", "secondHaven", "balanceBunker", "cascadeRegenerator",
                "vectorLab", "personalBase", "clanHydroNode2", "clanFilterT6",
                "clanOreExchange", "clanFactoryCycle", "clanDepotBypass",
                "clanChalkSluice", "clanRelayEast", "clanFortZero",
                "coreZone", "coreLabSprout", "coreLabCircuit", "coreLabAlloy",
                "coreLabSpectrum", "coreLabCenterService", "coreLabCenterResearch",
                "coreLabCenterReactor", "clanSiege"
            },
            StringComparer.Ordinal);

        /// <summary>
        /// Сектор мира: `z_CC_RR`. Закреплённый сектор живёт в своей сцене, как
        /// и всякая авторская локация, и его id не перечисляют поимённо — их 197.
        /// </summary>
        public static bool IsZoneId(string locationId)
        {
            if (string.IsNullOrWhiteSpace(locationId) || locationId.Length != 7) return false;
            if (locationId[0] != 'z' || locationId[1] != '_' || locationId[4] != '_') return false;
            for (int index = 2; index < locationId.Length; index++)
            {
                if (index == 4) continue;
                if (locationId[index] < '0' || locationId[index] > '9') return false;
            }
            return true;
        }

        public static bool Contains(string locationId)
        {
            return !string.IsNullOrWhiteSpace(locationId)
                && (LocationIds.Contains(locationId) || IsZoneId(locationId)
                    || KromkaIntegratedSceneAliases.TryGet(locationId, out _));
        }

        public static string SceneName(string locationId)
        {
            if (!Contains(locationId)) return null;
            if (KromkaIntegratedSceneAliases.TryGet(locationId, out string host)) return host;
            // LoadSceneAsync ignores case: "wasteland" collided with the Wasteland bootstrap.
            return locationId == "wasteland" ? "KromkaGloomDetour" : locationId;
        }

        public static string ScenePath(string locationId)
        {
            string name = SceneName(locationId);
            return name == null ? null : "Assets/Scenes/Kromka/Locations/" + name + ".unity";
        }

        public static int Count => LocationIds.Count;
    }
}
