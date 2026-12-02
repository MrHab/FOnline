#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>One authoring pass followed by the ordinary native map capture.</summary>
    public static class RoaRoadOverlayMapRefresh
    {
        public static void RemoveOnly()
        {
            try { RoaRoadSurfaceAudit.RemoveAll(); EditorApplication.Exit(0); }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void VerifyOnly()
        {
            try { RoaRoadSurfaceAudit.Verify(); EditorApplication.Exit(0); }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void Run()
        {
            try
            {
                RoaRoadSurfaceAudit.RemoveAll();
                RoaZoneMapBaker.RunBatch();
            }
            catch(Exception error)
            {
                Debug.LogException(error);
                if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }
    }
}
#endif
