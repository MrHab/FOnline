#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSkinningPolicyProbe
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static void BuildPair()
        {
            Verify();
            var output=Environment.GetEnvironmentVariable("ROA_SKINNING_BUILD_ROOT");
            if(string.IsNullOrEmpty(output))throw new InvalidOperationException("Explicit skinning build root required");
            foreach(var mode in new[]{MeshDeformation.CPU,MeshDeformation.GPUBatched})
            {
                Environment.SetEnvironmentVariable("ROA_CROWD_DEFORMATION",mode.ToString());
                Environment.SetEnvironmentVariable("ROA_CROWD_PLAYER_OUTPUT",System.IO.Path.Combine(output,"player-"+mode));
                RoaCrowdPlayerProbeBuild.Build();
            }
        }
        public static void Verify()
        {
            var original=PlayerSettings.meshDeformation;
            Need(RoaSkinningBuildPolicy.ForTarget(BuildTarget.WebGL)==MeshDeformation.CPU,"WebGL lost supported CPU skinning");
            Need(RoaSkinningBuildPolicy.ForTarget(BuildTarget.StandaloneWindows64)==MeshDeformation.GPUBatched,"Native crowd lost batched skinning");
            RoaSkinningBuildPolicy.WithMode(MeshDeformation.CPU,()=>Need(PlayerSettings.meshDeformation==MeshDeformation.CPU,"CPU build scope did not apply"));
            Need(PlayerSettings.meshDeformation==original,"Successful build scope leaked its skinning mode");
            bool expected=false;
            try{RoaSkinningBuildPolicy.WithMode(MeshDeformation.GPUBatched,()=>{Need(PlayerSettings.meshDeformation==MeshDeformation.GPUBatched,"GPU build scope did not apply");throw new ApplicationException("Intentional probe build failure");});}
            catch(ApplicationException){expected=true;}
            Need(expected&&PlayerSettings.meshDeformation==original,"Failed build scope leaked its skinning mode");
            RoaSkinningBuildPolicy.ConfigureEditor();
            Debug.Log("[SKINNING POLICY] PASS: native batching, WebGL CPU path and restoration after success/failure.");
        }
    }
}
#endif
