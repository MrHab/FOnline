using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Security.Cryptography;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Measures native visual envelopes without changing scenes or collision.</summary>
    public static class RoaSectorVisualClearanceProbe
    {
        public static void Run()
        {
            try
            {
                var profiles=new List<object>();
                var restoredArchives=new List<object>();
                string archiveDirectory=Environment.GetEnvironmentVariable("ROA_VISUAL_BOUNDS_ARCHIVE_DIR");
                string sourceDirectory=Environment.GetEnvironmentVariable("ROA_VISUAL_BOUNDS_SOURCE_DIR");
                string requested=Environment.GetEnvironmentVariable("ROA_VISUAL_BOUNDS_IDS");
                string requestedZones=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS");
                if(!string.IsNullOrWhiteSpace(requestedZones))
                {
                    if(!string.IsNullOrWhiteSpace(requested))throw new InvalidOperationException("Choose location IDs or sector IDs for native visual measurement");
                    string[] zoneIds=requestedZones.Split(',');
                    if(zoneIds.Length==0||zoneIds.Distinct(StringComparer.Ordinal).Count()!=zoneIds.Length||zoneIds.Any(id=>string.IsNullOrWhiteSpace(id)||!RoaSectorSurface.AllProfiles.Any(p=>!p.legacyDam&&p.zoneId==id)))
                        throw new InvalidOperationException("Unknown or duplicate ROA_SECTOR_IDS visual-bound selection");
                    requested=string.Join(",",zoneIds.Select(id=>RoaSectorSurface.AllProfiles.Single(p=>!p.legacyDam&&p.zoneId==id).locationId));
                }
                var selection=string.IsNullOrWhiteSpace(requested)?null:new HashSet<string>(requested.Split(','),StringComparer.Ordinal);
                if(selection!=null && (selection.Count==0 || selection.Any(id=>!RoaSectorSurface.AllProfiles.Any(p=>!p.legacyDam&&p.locationId==id))))
                    throw new InvalidOperationException("Unknown native visual-bound selection");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                if(!string.IsNullOrEmpty(sourceDirectory))
                {
                    sourceDirectory=Path.GetFullPath(sourceDirectory);
                    if(selection==null||!Directory.Exists(sourceDirectory)||!string.IsNullOrEmpty(archiveDirectory)
                        ||sourceDirectory.Equals(repo,StringComparison.OrdinalIgnoreCase)
                        ||sourceDirectory.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Source design measurement requires selected owners and an external source directory without archive restoration");
                }
                if(!string.IsNullOrEmpty(archiveDirectory))
                {
                    archiveDirectory=Path.GetFullPath(archiveDirectory);
                    if(selection==null||!Directory.Exists(archiveDirectory)||Directory.EnumerateFileSystemEntries(archiveDirectory).Any()
                        ||archiveDirectory.StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Archived native measurement requires an explicit selection and a new empty external scratch directory");
                }
                foreach(var p in RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal))
                {
                    if(p.legacyDam)continue;
                    if(selection!=null&&!selection.Contains(p.locationId))continue;
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    RoaSectorSurface.RestoreSource(location.GroundRenderer);
                    string source=p.locationId==p.zoneId?"data/zones/authored/":"data/locations/";
                    string sourcePath=string.IsNullOrEmpty(sourceDirectory)?Path.Combine(repo,source+p.locationId+".json"):Path.Combine(sourceDirectory,p.locationId+".json");
                    byte[] sourceBytes=File.ReadAllBytes(sourcePath);
                    string sourceText=System.Text.Encoding.UTF8.GetString(sourceBytes).TrimStart('\uFEFF');
                    var sourceDocument=JObject.Parse(sourceText);
                    if(sourceDocument.Value<string>("id")!=p.locationId)throw new InvalidOperationException("Native source owner ID differs: "+p.locationId);
                    RoaCanonicalSourceTransforms.Apply(location,sourceDocument);
                    if(!string.IsNullOrEmpty(archiveDirectory))
                    {
                        var retired=RoaCanonicalSourceTransforms.AuthoredRetiredObjects(sourceDocument);
                        var archive=(sourceDocument["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToArray();
                        var before=new HashSet<string>(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Select(m=>m.StableObjectId),StringComparer.Ordinal);
                        var activeIds=new HashSet<string>((sourceDocument["objects"] as JArray??new JArray()).OfType<JObject>().Select(row=>row.Value<string>("id")),StringComparer.Ordinal);
                        if(archive.Any(row=>!retired.ContainsKey(row.Value<string>("id"))&&before.Contains(row.Value<string>("id"))&&!activeIds.Contains(row.Value<string>("id"))))
                            throw new InvalidOperationException("Saved scene contains an archived-only marker without an active canonical source pose; measure from a clean source scene");
                        var eligible=archive.Where(row=>!retired.ContainsKey(row.Value<string>("id"))&&!before.Contains(row.Value<string>("id"))).ToArray();
                        if(eligible.Any(row=>(row["entity"]!=null&&row["entity"].Type!=JTokenType.Null)||row.Value<bool?>("interactive")==true||row.Value<bool?>("nativeSupport")==true))
                            throw new InvalidOperationException("Archived measurement only restores ordinary optional source objects");
                        string scratch=Path.Combine(archiveDirectory,p.locationId+"-restored-definition.json");
                        if(File.Exists(scratch))throw new InvalidOperationException("Preserve prior archived native measurement scratch");
                        var transient=new RoaSectorSurface.Profile{placements=eligible.Select(row=>new RoaSectorSurface.Placement{id=row.Value<string>("id"),remove=false}).ToArray()};
                        RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects(location,transient,sourceDocument,scratch);
                        var actual=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToArray();
                        foreach(var row in eligible)if(actual.Count(m=>m.StableObjectId==row.Value<string>("id"))!=1)
                            throw new InvalidOperationException("Actual archived source constructor omitted or duplicated "+row.Value<string>("id"));
                        var restoredRows=(sourceDocument["objects"] as JArray??throw new InvalidOperationException("Restorer lost the source object array")).OfType<JObject>().ToArray();
                        foreach(var row in eligible)if(restoredRows.Count(v=>v.Value<string>("id")==row.Value<string>("id")&&JToken.DeepEquals(v,row))!=1)
                            throw new InvalidOperationException("Actual archived native constructor lost the canonical source row "+row.Value<string>("id"));
                        if(eligible.Length>0&&!JToken.DeepEquals(JObject.Parse(File.ReadAllText(scratch)),sourceDocument))
                            throw new InvalidOperationException("Restored source document and actual exported scratch differ");
                        restoredArchives.Add(new{p.zoneId,p.locationId,restoredIds=eligible.Select(row=>row.Value<string>("id")).OrderBy(id=>id,StringComparer.Ordinal).ToArray(),sourceDefinitionScratch=eligible.Length>0?scratch:null,
                            realProducer="RoaSectorSurfaceBaker.RestoreArchivedOptionalObjects",savedSceneChanged=false,productionContactAccepted=false});
                    }
                    var definition=JsonConvert.DeserializeObject<LocationDefinition>(sourceText);
                    RoaWaterCistern.Ensure(definition,location.GroundRenderer);
                    var rows=new List<object>();
                    foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                    {
                        if(marker.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()!=null)continue;
                        if(marker.GameplayTags.Contains("urban-retired"))continue;
                        bool cistern=marker.GetComponentInChildren<RoaWaterCistern>(true)!=null;
                        var renderers=marker.GetComponentsInChildren<Renderer>(true).Where(r=>!(r is ParticleSystemRenderer)&&!(r is TrailRenderer)&&!(r is LineRenderer)
                            &&(!cistern||(r.enabled&&r.gameObject.activeInHierarchy))).ToArray();
                        if(renderers.Length==0)continue;
                        Bounds bounds=renderers[0].bounds;foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);
                        Vector3 delta=bounds.center-marker.transform.position;
                        rows.Add(new{id=marker.StableObjectId,tags=marker.GameplayTags.ToArray(),role=marker.Role,
                            sourceX=marker.transform.position.x,sourceY=marker.transform.position.y,sourceZ=marker.transform.position.z,
                            sourceRotation=new{x=marker.transform.eulerAngles.x*Mathf.Deg2Rad,y=marker.transform.eulerAngles.y*Mathf.Deg2Rad,z=marker.transform.eulerAngles.z*Mathf.Deg2Rad},
                            sourceScale=new{x=marker.transform.lossyScale.x,y=marker.transform.lossyScale.y,z=marker.transform.lossyScale.z},
                            centerX=delta.x,centerZ=delta.z,halfX=bounds.extents.x,halfZ=bounds.extents.z,
                            minY=bounds.min.y-marker.transform.position.y,maxY=bounds.max.y-marker.transform.position.y});
                    }
                    if(!File.ReadAllBytes(sourcePath).SequenceEqual(sourceBytes))throw new InvalidOperationException("Native source changed during measurement: "+p.locationId);
                    using(var hash=SHA256.Create())profiles.Add(new{p.zoneId,p.locationId,sourceFile=source+p.locationId+".json",sourceSHA256=BitConverter.ToString(hash.ComputeHash(sourceBytes)).Replace("-","").ToLowerInvariant(),measuredSourcePath=Path.GetFullPath(sourcePath),externalSourceDesign=!string.IsNullOrEmpty(sourceDirectory),objects=rows});
                    if(profiles.Count%10==0)Debug.Log("[VISUAL ENVELOPES] Measured "+profiles.Count);
                }
                string output=Environment.GetEnvironmentVariable("ROA_VISUAL_BOUNDS_OUT")
                    ??Path.GetFullPath(Path.Combine(Application.dataPath,"../../Build/sector-visual-envelopes.json"));
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.sectorVisualEnvelopes.v1",sourceTransformSchema="roa.nativeSourceTRS.v1",selectedLocationIds=selection?.OrderBy(id=>id,StringComparer.Ordinal).ToArray(),profiles,restoredArchives},Formatting.Indented));
                Debug.Log("[VISUAL ENVELOPES] PASS: native visual bounds measured; scene geometry and gameplay collision unchanged.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
