using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    /// <summary>Apply live caravan and patrol positions without rebuilding the world map.</summary>
    public static class RoaMobilePartyMapMarkers
    {
        public static void ReplaceWorldSites(Dictionary<string, JObject> zones, JObject snapshot)
        {
            if (zones == null || !(snapshot?["sites"] is JArray live)) return;
            foreach (JObject zone in zones.Values)
                RemoveMobileParties(zone["alifeSites"] as JArray);
            foreach (JToken token in live)
            {
                if (!(token is JObject site) || !IsMobileParty(site)) continue;
                string locationId = site["locationId"]?.ToString();
                if (string.IsNullOrEmpty(locationId) || !zones.TryGetValue(locationId, out JObject zone)) continue;
                JArray sites = zone["alifeSites"] as JArray;
                if (sites == null) { sites = new JArray(); zone["alifeSites"] = sites; }
                sites.Add(site.DeepClone());
            }
        }

        public static void ReplaceLocationSites(JObject alife, string locationId, JObject snapshot)
        {
            if (alife == null || string.IsNullOrEmpty(locationId) || !(snapshot?["sites"] is JArray live)) return;
            JArray sites = alife["sites"] as JArray;
            if (sites == null) { sites = new JArray(); alife["sites"] = sites; }
            RemoveMobileParties(sites);
            foreach (JToken token in live)
                if (token is JObject site && IsMobileParty(site)
                    && string.Equals(site["locationId"]?.ToString(), locationId, StringComparison.Ordinal))
                    sites.Add(site.DeepClone());
        }

        private static bool IsMobileParty(JObject site)
        {
            string kind = site?["kind"]?.ToString();
            return kind == "caravan" || kind == "patrol";
        }

        private static void RemoveMobileParties(JArray sites)
        {
            if (sites == null) return;
            for (int i = sites.Count - 1; i >= 0; i--)
                if (IsMobileParty(sites[i] as JObject)) sites.RemoveAt(i);
        }
    }
}
