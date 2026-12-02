using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Concrete finish shared by saved dam parts and their overview copies.</summary>
    public static class RoaStvorConcreteFinish
    {
        public static void Apply(Transform owner)
        {
            if (owner == null) return;
            foreach (var renderer in owner.GetComponentsInChildren<MeshRenderer>(true))
            {
                var materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i=0;i<materials.Length;i++)
                {
                    string name = materials[i]?.name;
                    if (name == null || !name.StartsWith("Stvor", StringComparison.Ordinal) || !name.Contains("Concrete")) continue;
                    string variant = name.Contains("Wet") ? "Wet" : name.Contains("Crest") ? "Crest" : "Body";
                    var finish = Resources.Load<Material>("RealmOfAshes/StvorFormworkConcrete" + variant);
                    if (finish == null) throw new InvalidOperationException("Missing Stvor concrete finish: " + variant);
                    materials[i] = finish; changed = true;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
        }
    }
}
