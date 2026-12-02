#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaZoneMapRefreshProbe
    {
        [MenuItem("Realm of Ashes/Checks/Refreshed local map views")]
        public static void Run()
        {
            const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
            string folder=Path.GetFullPath("Library/ZoneMapRefresh");Directory.CreateDirectory(folder);
            var report=new StringBuilder();var setup=EditorSceneManager.GetSceneManagerSetup();int code=1;
            Scene world=default;
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before map UI probes");
                for(int i=0;i<SceneManager.sceneCount;i++)if(SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
                RoaLegacyEnvironmentMappingProbe.Check();report.AppendLine("PASS legacy aliases, explicit prefab identities and missing-key rejection");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                var failures=(List<string>)typeof(RoaMinimapZoomProbe).GetMethod("CheckAll",flags).Invoke(null,null);
                if(failures.Count!=0)throw new InvalidOperationException(string.Join("\n",failures));
                report.AppendLine("PASS actual baked minimap and local map UI, zoom, markers and desktop/mobile landscape captures");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                string views=Path.GetFullPath("Library/AgentCaptures/ZoneWindow");
                object[] args={views,report,null};
                try{typeof(RoaWorldZoneWindowProbe).GetMethod("Check",flags).Invoke(null,args);}
                finally{if(args[2] is Scene s)world=s;}
                report.AppendLine("PASS world map location cards, current baked images and desktop/mobile landscape captures");
                report.AppendLine("RESULT OK");code=0;Debug.Log("[ZONE MAP REFRESH] "+report);
            }
            catch(Exception e){report.AppendLine("RESULT FAIL "+e);Debug.LogException(e);}
            finally
            {
                if(world.IsValid()&&world.isLoaded)EditorSceneManager.CloseScene(world,true);
                File.WriteAllText(folder+"/report.txt",report.ToString());
                if(setup.Any(s=>s.isLoaded)&&setup.Count(s=>s.isActive)==1)EditorSceneManager.RestoreSceneManagerSetup(setup);
                else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            }
            if(Application.isBatchMode)EditorApplication.Exit(code);
        }
    }
}
#endif
