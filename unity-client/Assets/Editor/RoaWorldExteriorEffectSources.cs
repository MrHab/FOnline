#if UNITY_EDITOR
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    // Immutable authoring inputs; never referenced by the shipped map.
    public sealed class RoaWorldExteriorEffectSources : ScriptableObject
    {
        public string[] Paths;
        public Mesh[] Meshes;
        public bool[] Enabled;
    }
}
#endif
