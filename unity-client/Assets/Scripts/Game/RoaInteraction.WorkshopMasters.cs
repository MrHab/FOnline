using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaInteraction
    {
        private readonly Dictionary<string, JObject> _masterWorkshops = new Dictionary<string, JObject>();

        internal static bool IsWorkshopDecoration(LocationObject entry)
        {
            return entry?.Interactive?["kind"]?.ToString() == "workshopDecoration"
                || HasTag(entry, "workshop-decoration");
        }

        internal static JObject MasterCraftingTarget(LocationObject entry, string locationId)
        {
            if (entry?.Entity?["kind"]?.ToString() != "npc"
                || entry.Entity["service"]?.ToString() != "stationMaster") return null;
            string stationId = entry.Entity["stationObjectId"]?.ToString();
            string station = CraftingStationId(entry);
            if (string.IsNullOrEmpty(stationId) || string.IsNullOrEmpty(station)) return null;
            return new JObject
            {
                ["id"] = stationId, ["masterObjectId"] = entry.Id,
                ["name"] = entry.Name, ["station"] = station,
                ["plotId"] = entry.Entity["plotId"]?.ToString() ?? string.Empty,
                ["locationId"] = locationId
            };
        }

        private void RegisterWorkshopMasters(LocationDefinition location)
        {
            _masterWorkshops.Clear();
            foreach (var entry in location?.Objects ?? new List<LocationObject>())
            {
                var target = MasterCraftingTarget(entry, location.Id);
                if (target == null) continue;
                _masterWorkshops[target.Value<string>("id")] = target;
            }
        }

        /// <summary>The selected living NPC owns the recipe list. The building is never a target.</summary>
        private bool TryOpenMasterStation(JObject actor)
        {
            if (actor?["service"]?.ToString() != "stationMaster"
                || actor.Value<bool?>("dead") == true) return false;
            string stationId = actor.Value<string>("stationObjectId");
            string npcId = actor.Value<string>("id");
            if (string.IsNullOrEmpty(stationId) || string.IsNullOrEmpty(npcId)
                || !_masterWorkshops.TryGetValue(stationId, out var target)) return false;
            var active = (JObject)target.DeepClone();
            active["craftingNpcId"] = npcId;
            active["name"] = actor.Value<string>("name") ?? target.Value<string>("name");
            OpenCrafting(active);
            return true;
        }
    }
}
