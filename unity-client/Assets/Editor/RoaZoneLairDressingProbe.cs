#if UNITY_EDITOR
using UnityEditor;
namespace RealmOfAshes.EditorTools
{
    public static class RoaZoneLairDressingProbe
    {
        [MenuItem("Realm of Ashes/Проверить оформление логов")]
        public static void Run() => RoaLairIntegrationProbe.Run();
    }
}
#endif