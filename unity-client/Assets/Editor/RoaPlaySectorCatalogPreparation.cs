#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using System;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaPlaySectorCatalogPreparation
    {
        static RoaPlaySectorCatalogPreparation()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode
                    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT"))) return;
                try
                {
                    RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();
                    RoaPreparedSettlementGroundBaker.ValidateFresh();
                    RoaWorldMapHeightCatalogAuthoring.ValidatePlayInputs();
                    // The project disables domain reload. Each Play session must
                    // read the current split assets, while explicit probe/profile
                    // dictionaries remain intact.
                    RealmOfAshes.World.RoaSectorSurface.ReloadPlayCatalog();
                }
                catch (Exception error)
                {
                    EditorApplication.isPlaying = false;
                    Debug.LogError("[ROA] Cannot prepare current Play sector data: " + error);
                }
            };
        }
    }
}
#endif
