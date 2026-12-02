#if UNITY_EDITOR
using UnityEditor;
namespace RealmOfAshes.EditorTools
{
    // Kept as a menu/API alias; the procedural lair preview is retired.
    public static class RoaMournerLairProbe
    {
        [MenuItem("Realm of Ashes/Checks/Mourner wet lair")]
        public static void Run() => RoaLairIntegrationProbe.Run();
        [MenuItem("Realm of Ashes/Checks/Finish Mourner batch")]
        public static void FinishBatch() { if (UnityEngine.Application.isBatchMode) EditorApplication.Exit(0); }
    }
}
#endif