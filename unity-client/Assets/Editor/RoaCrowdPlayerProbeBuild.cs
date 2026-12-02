using System;
using System.IO;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCrowdPlayerProbeBuild
    {
        public static void Build()
        {
            string mode=Environment.GetEnvironmentVariable("ROA_CROWD_DEFORMATION");
            var deformation=string.IsNullOrEmpty(mode)?PlayerSettings.meshDeformation:(MeshDeformation)Enum.Parse(typeof(MeshDeformation),mode);
            RoaSkinningBuildPolicy.WithMode(deformation,BuildConfigured);
        }
        static void BuildConfigured()
        {
            string output=Environment.GetEnvironmentVariable("ROA_CROWD_PLAYER_OUTPUT");
            if(string.IsNullOrEmpty(output))throw new InvalidOperationException("Explicit standalone probe output is required");
            string scenePath="Assets/Scenes/Proposals/CrowdRuntimeProbe.unity";
            string modePath="Assets/Resources/CrowdProbeSkinningMode.txt";
            if(File.Exists(scenePath))throw new InvalidOperationException("Refusing to replace an existing probe scene");
            if(File.Exists(modePath))throw new InvalidOperationException("Refusing to replace an existing probe mode receipt");
            Directory.CreateDirectory(output);
            var target=NamedBuildTarget.Standalone;var backend=PlayerSettings.GetScriptingBackend(target);
            bool originalFrameTiming=PlayerSettings.enableFrameTimingStats;
            try
            {
                var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                File.WriteAllText(modePath,PlayerSettings.meshDeformation.ToString());AssetDatabase.ImportAsset(modePath);
                var probe=new GameObject("Explicit crowd benchmark").AddComponent<RoaCrowdPlayerProbe>();
                probe.BuiltWithFrameTimings=Environment.GetEnvironmentVariable("ROA_CROWD_FRAME_TIMING_BUILD")=="1";
                PlayerSettings.enableFrameTimingStats=probe.BuiltWithFrameTimings;
                EditorSceneManager.SaveScene(scene,scenePath);PlayerSettings.SetScriptingBackend(target,ScriptingImplementation.Mono2x);
                var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{scenePath,"Assets/Scenes/Kromka/Locations/sluiceCity.unity"},
                    target=BuildTarget.StandaloneWindows64,locationPathName=Path.Combine(output,"CrowdProbe.exe"),
                    options=Environment.GetEnvironmentVariable("ROA_CROWD_RELEASE")=="1"?BuildOptions.None:BuildOptions.Development});
                File.WriteAllText(Path.Combine(output,"build-result.txt"),report.summary.result+"\n"+report.summary.totalTime+"\n"+report.summary.totalSize);
                if(report.summary.result!=BuildResult.Succeeded)throw new BuildFailedException("Standalone crowd probe build failed");
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(target,backend);
                PlayerSettings.enableFrameTimingStats=originalFrameTiming;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                AssetDatabase.DeleteAsset(scenePath);
                AssetDatabase.DeleteAsset(modePath);
            }
        }
    }
}
