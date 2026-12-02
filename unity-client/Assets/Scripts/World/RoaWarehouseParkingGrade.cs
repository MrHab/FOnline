using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Authored Stvor driveway cut/fill, shared with the authoritative terrain query.</summary>
    public static class RoaWarehouseParkingGrade
    {
        [Serializable] public sealed class Grading { public float minX, riseStartX, endX, endBlend, centerZ, halfWidth, blend, startY, endY; }
        [Serializable] sealed class Plan { public string locationId; public Grading grading; }
        static Plan plan;
        public static Grading Settings { get { Load(); return plan.grading; } }
        static void Load()
        {
            if (plan != null) return;
            var asset = Resources.Load<TextAsset>("RealmOfAshes/StvorWarehouseParking");
            if (asset == null) throw new InvalidOperationException("Missing authored warehouse driveway grade");
            plan = JsonUtility.FromJson<Plan>(asset.text);
        }
        public static float Apply(string locationId, float x, float z, float height)
        {
            if (locationId != "sluiceCity") return height;
            Load(); var g = plan.grading; float d = Mathf.Abs(z - g.centerZ);
            if (x < g.minX || x > g.endX + g.endBlend || d >= g.halfWidth + g.blend) return height;
            float edge = Mathf.Clamp01((d - g.halfWidth) / g.blend), along = Mathf.Clamp01((x - g.endX) / g.endBlend);
            float weight = (1 - edge * edge * (3 - 2 * edge)) * (1 - along * along * (3 - 2 * along));
            float target = Mathf.Lerp(g.startY, g.endY, Mathf.Clamp01((x - g.riseStartX) / (g.endX - g.riseStartX)));
            return Mathf.Lerp(height, target, weight);
        }
    }
}
