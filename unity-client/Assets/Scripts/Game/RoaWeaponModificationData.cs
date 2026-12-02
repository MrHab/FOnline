using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Presentation of the shared authored physical modification catalog.</summary>
    public static class RoaWeaponModificationData
    {
        public sealed class Definition
        {
            public string Id, Slot, Name, Effect;
            public Dictionary<string, int> Cost;
        }

        public sealed class Effects
        {
            public readonly string Description;
            public readonly float DamageMul, RangeMul, AccuracyBonus, MagazineMul, FireRateMul;
            public readonly float AutoPenaltyReduction, NoiseMul;
            public readonly int MagazineBonus, ReloadApDelta;
            public Effects(string description, float damageMul, float rangeMul, float accuracyBonus,
                float magazineMul, int magazineBonus, float fireRateMul, int reloadApDelta,
                float autoPenaltyReduction = 0f, float noiseMul = 1f)
            {
                Description = description; DamageMul = damageMul; RangeMul = rangeMul;
                AccuracyBonus = accuracyBonus; MagazineMul = magazineMul; MagazineBonus = magazineBonus;
                FireRateMul = fireRateMul; ReloadApDelta = reloadApDelta;
                AutoPenaltyReduction = autoPenaltyReduction; NoiseMul = noiseMul;
            }
        }

        public static readonly IReadOnlyList<Definition> All;
        private static readonly Dictionary<string, Effects> EffectsById = new Dictionary<string, Effects>();
        private static readonly Dictionary<string, JObject> Profiles = new Dictionary<string, JObject>();
        private static readonly Dictionary<string, string> SlotLabels = new Dictionary<string, string>();
        private static readonly Effects NoEffects = new Effects(string.Empty, 1f, 1f, 0f, 1f, 0, 1f, 0);

        static RoaWeaponModificationData()
        {
            TextAsset asset = Resources.Load<TextAsset>("RealmOfAshes/weapon-modifications");
            if (asset == null) throw new InvalidOperationException("Physical weapon modification catalog is missing.");
            JObject catalog = JObject.Parse(asset.text);
            var definitions = new List<Definition>();
            foreach (JObject row in catalog["modifications"])
            {
                string id = row["id"].ToString();
                var effects = (JObject)row["effects"];
                definitions.Add(new Definition
                {
                    Id = id, Slot = row["slot"].ToString(), Name = row["name"].ToString(),
                    Effect = row["effect"].ToString(), Cost = row["cost"].ToObject<Dictionary<string, int>>()
                });
                EffectsById[id] = new Effects(row["effect"].ToString(),
                    Number(effects, "damageMul", 1f), Number(effects, "rangeMul", 1f),
                    Number(effects, "accuracyBonus", 0f), Number(effects, "magMul", 1f), 0,
                    Number(effects, "fireRateMul", 1f), (int)Number(effects, "reloadApDelta", 0f),
                    Number(effects, "autoPenaltyReduction", 0f), Number(effects, "noiseMul", 1f));
            }
            All = definitions;
            foreach (JObject row in catalog["weapons"]) Profiles[row["id"].ToString()] = row;
            foreach (JObject row in catalog["slots"]) SlotLabels[row["id"].ToString()] = row["name"].ToString();
        }

        private static float Number(JObject row, string key, float fallback) => row[key]?.ToObject<float>() ?? fallback;
        public static JObject ProfileFor(string weaponId)
        {
            string visualId = RoaItemData.VisualId(RoaInventory.BaseId(weaponId));
            return visualId != null && Profiles.TryGetValue(visualId, out JObject row) ? row : null;
        }
        public static Effects EffectsOf(string id) => id != null && EffectsById.TryGetValue(id, out Effects effects) ? effects : NoEffects;
        public static bool IsFirearm(string id) => ProfileFor(id)?["slots"] is JObject slots && slots.Count > 0;
        public static bool IsTwoHanded(string id)
        {
            string combatId = RoaApocalypseModels.WeaponCombatId(id);
            return combatId != "pistol" && combatId != "revolver" && combatId != "laserPistol" && combatId != "sawedOffShotgun";
        }
        public static string[] SlotsFor(string id)
        {
            JObject slots = ProfileFor(id)?["slots"] as JObject;
            if (slots == null) return Array.Empty<string>();
            var result = new List<string>();
            foreach (string slot in SlotLabels.Keys) if (slots[slot] is JArray options && options.Count > 0) result.Add(slot);
            return result.ToArray();
        }
        public static bool Compatible(Definition definition, string weaponId)
        {
            return definition != null && ProfileFor(weaponId)?["placements"]?[definition.Id] != null;
        }
        public static Definition Find(string id)
        {
            foreach (Definition definition in All) if (definition.Id == id) return definition;
            return null;
        }
        public static string SlotLabel(string slot) => slot != null && SlotLabels.TryGetValue(slot, out string label) ? label : slot;

        private static readonly Dictionary<string, (int mag, float rate)> BaseStats = new Dictionary<string, (int, float)>
        {
            { "pistol", (1, 0.48f) }, { "revolver", (6, 0.55f) }, { "sawedOffShotgun", (2, 0.6f) },
            { "smg", (24, 0.26f) }, { "rifle", (5, 0.9f) }, { "assaultRifle", (30, 0.42f) },
            { "machineGun", (45, 0.58f) }, { "laserPistol", (12, 0.62f) }, { "flamethrower", (30, 0.34f) },
            { "plasmaRifle", (14, 0.48f) }, { "shotgun", (6, 0.52f) }, { "rocketLauncher", (1, 1.1f) }
        };
        public static int MagazineSize(string id) => BaseStats.TryGetValue(RoaApocalypseModels.WeaponCombatId(id) ?? "", out var row) ? row.mag : 0;
        public static float FireRate(string id) => BaseStats.TryGetValue(RoaApocalypseModels.WeaponCombatId(id) ?? "", out var row) ? row.rate : 0f;
    }
}
