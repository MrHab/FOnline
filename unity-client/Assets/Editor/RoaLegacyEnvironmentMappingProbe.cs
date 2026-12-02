#if UNITY_EDITOR
using System;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaLegacyEnvironmentMappingProbe
    {
        public static void Run()
        {
            int code=1;
            try
            {
                Check();
                Debug.Log("[LEGACY ENVIRONMENT] PASS: four model-only aliases, three exact authored identities and missing-key rejection");code=0;
            }
            catch(Exception e){Debug.LogException(e);}
            if(Application.isBatchMode)EditorApplication.Exit(code);
        }
        internal static void Check()
        {
                foreach(string alias in new[]{"perimeterDebris","rubbleRock","utilityPole","dryBush"})
                {
                    var expected=RoaApocalypseModels.Environment(alias);
                    if(expected==null||RoaApocalypseModels.EnvironmentForSource(null,alias)!=expected)
                        throw new InvalidOperationException("Legacy model palette mismatch: "+alias);
                }
                foreach(string key in new[]{"storage_chest","storageChest","fence_segment"})
                {
                    if(!RoaApocalypseModels.TryEnvironmentExact(key,out var expected)||
                        RoaApocalypseModels.EnvironmentForSource(key,"perimeterDebris")!=expected)
                        throw new InvalidOperationException("Explicit authored prefab identity changed: "+key);
                }
                if(RoaApocalypseModels.EnvironmentForSource("missing_probe_prefab","rubbleRock")!=null)
                    throw new InvalidOperationException("Missing explicit prefab silently fell back");
                if(RoaApocalypseModels.EnvironmentForSource(null,null)!=null)
                    throw new InvalidOperationException("Absent source identity selected a generic prefab");
        }
    }
}
#endif
