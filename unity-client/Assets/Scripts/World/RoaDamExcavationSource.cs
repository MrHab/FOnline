using UnityEngine;
namespace RealmOfAshes.World
{
    /// <summary>Saved finite soil finish. The original is retained for repeatable authoring.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaDamExcavationSource : MonoBehaviour
    {
#if UNITY_EDITOR
        public Mesh OriginalGround;
#endif
        public Mesh PreparedGround;
        public Mesh WaterJoin;
        public int Revision;
    }
}
