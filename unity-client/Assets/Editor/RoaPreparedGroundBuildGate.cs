#if UNITY_EDITOR
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace RealmOfAshes.EditorTools
{
    public sealed class RoaPreparedGroundBuildGate : IPreprocessBuildWithReport
    {
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report)
        {
            RoaPreparedSettlementGroundBaker.ValidateFresh();
        }
    }
}
#endif
