#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    public static class RoaTerrainMapCapabilityAudit
    {
        public static void RunThenGeometry()
        {
            try
            {
                RoaCanonicalRefinementDatumFixture.Validate();
                RoaImportedPartLocalFrameFixture.RunThenGeometry();
            }
            catch(Exception e)
            {
                Debug.LogException(e);
                if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }
    }
}
#endif
