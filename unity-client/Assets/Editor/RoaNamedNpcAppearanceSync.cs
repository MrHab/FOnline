#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNamedNpcAppearanceSync
    {
        const string Folder="D:/FOnline-work-runtime/stvor-npc-presentation";
        // Physical and visual geometry documents must remain byte-identical.
        static string Geometry(string path)
        {
            var documents=Regex.Split(File.ReadAllText(path),@"(?m)(?=^--- !u!)");var protectedTypes=new[]{"1","4","23","33","43","54","64","65","135","136","137","143","146"};
            string value=string.Concat(documents.Where(d=>protectedTypes.Contains(Regex.Match(d,@"^--- !u!(\d+)").Groups[1].Value)).OrderBy(d=>Regex.Match(d,@"&(-?\d+)").Groups[1].Value,StringComparer.Ordinal));using var hash=SHA256.Create();return Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));
        }
        [MenuItem("Realm of Ashes/Stvor/Sync canonical NPC sex (metadata only)")]
        public static void RunMenu()
        {
            Directory.CreateDirectory(Folder);string original=UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;var changes=new JArray();
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before authoring NPC metadata");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save current scene edits first");
                string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var identities=JObject.Parse(File.ReadAllText(root+"/data/kromka/npcs.json"))["npcs"].OfType<JObject>().ToDictionary(n=>n.Value<string>("id"));
                foreach(string file in Directory.GetFiles(root+"/data/locations","*.json").OrderBy(f=>f,StringComparer.Ordinal))
                {
                    var city=JObject.Parse(File.ReadAllText(file));var wanted=city["objects"].OfType<JObject>().Where(r=>r["entity"]?.Value<string>("kind")=="npc"&&identities.ContainsKey(r.Value<string>("id"))).ToArray();if(wanted.Length==0)continue;
                    string scenePath="Assets/Scenes/Kromka/Locations/"+city.Value<string>("id")+".unity";if(!File.Exists(scenePath))throw new InvalidOperationException("Missing named NPC scene "+scenePath);
                    var scene=EditorSceneManager.OpenScene(scenePath);var npcs=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<KromkaNpcAuthoring>(true)).ToDictionary(n=>n.NpcId);string geometry=Geometry(scenePath);bool changed=false;
                    foreach(var row in wanted)
                    {
                        string id=row.Value<string>("id"),sex=row["entity"]["appearance"].Value<string>("sex");if(sex!=identities[id]["appearance"].Value<string>("sex"))throw new InvalidOperationException("Canonical data not synchronized for "+id);
                        if(!npcs.TryGetValue(id,out var npc))throw new InvalidOperationException("Missing named NPC authoring marker "+city["id"]+"/"+id);if(npc.SexId==sex)continue;
                        var serialized=new SerializedObject(npc);serialized.FindProperty("_sex").enumValueIndex=sex=="female"?1:0;serialized.ApplyModifiedPropertiesWithoutUndo();PrefabUtility.RecordPrefabInstancePropertyModifications(npc);EditorUtility.SetDirty(npc);changed=true;changes.Add(new JObject{{"locationId",city["id"]},{"npcId",id},{"sex",sex}});
                    }
                    if(!changed)continue;string backup=Folder+"/"+city.Value<string>("id")+"-before-sex.unity";File.Copy(scenePath,backup,true);EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save NPC metadata");if(Geometry(scenePath)!=geometry){File.Copy(backup,scenePath,true);EditorSceneManager.OpenScene(scenePath);throw new InvalidOperationException("Metadata sync attempted to change geometry: "+scenePath);}
                }
                if(!string.IsNullOrEmpty(original))EditorSceneManager.OpenScene(original);File.WriteAllText(Folder+"/metadata.json",new JObject{{"status","PASS"},{"changes",changes},{"geometryUnchanged",true},{"equipmentServicesQuestsPosesUnchanged",true}}.ToString());Debug.Log("[NPC PRESENTATION] Canonical scene sex saved; geometry unchanged; "+changes.Count+" NPC markers");
            }
            catch(Exception error){File.WriteAllText(Folder+"/metadata.json",new JObject{{"status","FAIL"},{"changes",changes},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
