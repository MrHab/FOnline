using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Saved, solid outside perimeter. Gameplay collision is also authoritative on the server.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaWorldPerimeterWall : MonoBehaviour
    {
        public string SourceHash;
        public string LocationId;
        public int NativePanels;
        public int NativeColumns;
        public int NativeWires;
        public int WaterPanelsOmitted;
        public string WaterVisualPolicy;
        public string[] SectionIds;
        void Start(){if(Application.isPlaying)RoaBoundaryStorm.Ensure(this);}
    }
}
