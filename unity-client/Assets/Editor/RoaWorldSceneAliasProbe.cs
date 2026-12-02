#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldSceneAliasProbe
    {
        public static void Run()
        {
            try
            {
                string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                JObject graph=JObject.Parse(File.ReadAllText(Path.Combine(root,"data/kromka/zone-graph.json")));
                JObject catalog=JObject.Parse(File.ReadAllText(Path.Combine(root,"data/kromka/locations.json")));
                KromkaWorldSceneBuilder.ConfigureBuildSettings(catalog);
                var retired=new[]{"coreBaseUprava","coreBaseArtels","coreBaseContour","coreBaseLeague","coreMarket"}.Select(id=>new JObject{["id"]=id}).ToArray();
                JObject retiredCatalog=new JObject{["locations"]=new JArray(retired.Select(row=>row.DeepClone()))};
                if(KromkaWorldSceneBuilder.BuildLocations(retiredCatalog,true)!=0)
                    throw new InvalidOperationException("Migration-only locations were recreated");
                foreach(var row in retired)
                {
                    string id=row.Value<string>("id");
                    if(KromkaLocationSceneCatalog.Contains(id)||KromkaLocationSceneCatalog.ScenePath(id)!=null
                        ||AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Kromka/Locations/"+id+".unity")!=null)
                        throw new InvalidOperationException("Retired location is still loadable: "+id);
                }
                var expected=new Dictionary<string,string>(StringComparer.Ordinal);
                var sites=new HashSet<string>(StringComparer.Ordinal);
                foreach(JObject zone in ((JArray)graph["zones"]).OfType<JObject>())
                {
                    string zoneId=zone.Value<string>("id"),host=zone.Value<string>("city")??zoneId;
                    if(host!=zoneId)expected.Add(zoneId,host);
                    foreach(JObject place in (zone["places"] as JArray??new JArray()).OfType<JObject>())
                        if(place.Value<bool?>("site")==true)
                        {string id=place.Value<string>("locationId");expected.Add(id,host);sites.Add(id);}
                }
                JObject integratedCatalog=new JObject { ["locations"]=new JArray(((JArray)catalog["locations"]).OfType<JObject>()
                    .Where(row=>sites.Contains(row.Value<string>("id"))).Select(row=>row.DeepClone())) };
                if(KromkaWorldSceneBuilder.BuildLocations(integratedCatalog,true)!=0)
                    throw new InvalidOperationException("Separate place rebuild overwrote an integrated sector");
                foreach(var alias in expected)
                {
                    if(!KromkaLocationSceneCatalog.Contains(alias.Key)||KromkaLocationSceneCatalog.SceneName(alias.Key)!=alias.Value)
                        throw new InvalidOperationException("Wrong runtime scene alias: "+alias.Key);
                    string scenePath=KromkaLocationSceneCatalog.ScenePath(alias.Key);
                    EditorSceneManager.OpenScene(scenePath);
                    var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(location==null||location.LocationId!=alias.Value)
                        throw new InvalidOperationException("Saved scene belongs to another location: "+alias.Key);
                    if(sites.Contains(alias.Key)&&!location.GetComponentsInChildren<KromkaSiteAuthoring>(true).Any(s=>s.SiteId==alias.Key))
                        throw new InvalidOperationException("Integrated site missing from its actual saved host: "+alias.Key);
                }
                var enabled=EditorBuildSettings.scenes.Where(s=>s.enabled).Select(s=>s.path).ToArray();
                if(enabled.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=enabled.Length
                    ||enabled.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=enabled.Length)
                    throw new InvalidOperationException("Duplicate scene paths or runtime scene names in Build Settings");
                var required=((JArray)graph["zones"]).OfType<JObject>().Select(z=>z.Value<string>("city")??z.Value<string>("id"))
                    .Concat(((JArray)catalog["locations"]).OfType<JObject>().Select(z=>z.Value<string>("id"))).Concat(new[]{"clanSiege"});
                foreach(string id in required)
                    if(!enabled.Contains(KromkaLocationSceneCatalog.ScenePath(id)))throw new InvalidOperationException("Missing build scene: "+id);
                foreach(string id in sites)
                    if(enabled.Contains("Assets/Scenes/Kromka/Locations/"+id+".unity"))
                        throw new InvalidOperationException("Obsolete separate site scene remains enabled: "+id);
                foreach(string id in new[]{"coreZone","coreLabSprout","tutorialCaravanYard","personalBase","clanSiege"})
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var marker=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(marker==null||marker.LocationId!=id)throw new InvalidOperationException("Required room marker lost: "+id);
                }
                Debug.Log("[WORLD SCENE ALIASES] PASS: "+sites.Count+" actual integrated sites, "+(expected.Count-sites.Count)+" city sectors; all world, room and private arena build paths covered.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
