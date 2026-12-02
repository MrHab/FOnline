#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSkinningBuildPolicy
    {
        public static MeshDeformation ForTarget(BuildTarget target)=>target==BuildTarget.WebGL?MeshDeformation.CPU:MeshDeformation.GPUBatched;
        public static void WithMode(MeshDeformation mode,Action action)
        {
            var previous=PlayerSettings.meshDeformation;
            try{PlayerSettings.meshDeformation=mode;action();}
            finally{PlayerSettings.meshDeformation=previous;}
        }
        [MenuItem("Realm of Ashes/Configure batched GPU skinning")]
        public static void ConfigureEditor()
        {
            PlayerSettings.meshDeformation=MeshDeformation.GPUBatched;
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA SKINNING] Editor/native deformation: "+PlayerSettings.meshDeformation);
        }
    }
}
#endif
