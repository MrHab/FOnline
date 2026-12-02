using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Projects the accepted legacy source at runtime and checks its saved overview without saving either scene.</summary>
    public static class RoaLegacyOilOverviewProbe
    {
        private sealed class Part
        {
            public string material;
            public Vector3[] vertices;
        }
        private sealed class Zone
        {
            public string id;
            public int generated,existing;
            public readonly List<Part> parts=new List<Part>();
        }
        public static void Run()
        {
            try
            {
                string reference=Environment.GetEnvironmentVariable("ROA_LEGACY_OIL_REFERENCE"),output=Environment.GetEnvironmentVariable("ROA_LEGACY_OIL_REPORT");
                if(string.IsNullOrEmpty(reference)||string.IsNullOrEmpty(output))throw new InvalidOperationException("Set ROA_LEGACY_OIL_REFERENCE and ROA_LEGACY_OIL_REPORT");
                var proof=JObject.Parse(File.ReadAllText(reference));
                if(proof.Value<int>("failed")!=0)throw new InvalidOperationException("Legacy overview requires successful final physical oil reference");
                var physical=((JArray)proof["reports"]).OfType<JObject>().Where(r=>r.Value<bool>("legacy")).ToArray();
                if(physical.Length!=1||physical[0].Value<string>("zone")!="z_10_10"||physical[0].Value<string>("id")!="s61_p1"
                    ||!physical[0].Value<bool>("ownExtractionGeometry")||!physical[0].Value<bool>("originalControllerPreserved")
                    ||((JArray)physical[0]["issues"]).Count!=0||physical[0]["nativeMaxGap"]==null||physical[0]["nativeMaxBurial"]==null
                    ||physical[0].Value<float>("nativeMaxGap")>.35f||physical[0].Value<float>("nativeMaxBurial")<-.35f)
                    throw new InvalidOperationException("Reference must prove exactly allowlisted legacy oil footprint/native base/contact/overlap/repeat");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var profile=RoaSectorSurface.AllProfiles.Single(p=>p.legacyDam);
                if(profile.zoneId!="z_10_10")throw new InvalidOperationException("Unknown legacy profile");
                string relative=profile.locationId==profile.zoneId?"data/zones/authored/":"data/locations/";
                var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,relative+profile.locationId+".json")));
                var rows=definition.Objects.Where(r=>r.Model=="oilPumpJack"&&r.ResourceType=="oil").ToArray();
                if(rows.Length!=1||rows[0].Id!="s61_p1")throw new InvalidOperationException("Unexpected legacy oil scope");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="s61_p1");
                string nativeBefore=NativeSignature(marker);
                int markerCount=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length;
                // Intentional one-location runtime projection; never save the accepted legacy source scene.
                new GameObject("LegacyOilOverviewReadOnlyPainter").AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                Physics.SyncTransforms();
                if(NativeSignature(marker)!=nativeBefore||location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length!=markerCount)
                    throw new InvalidOperationException("Legacy projection altered native controller or authoring markers");
                var equipment=location.GetComponentsInChildren<RoaOilExtraction>(true).Where(e=>e.gameObject.activeInHierarchy).ToArray();
                if(equipment.Length!=1||equipment[0].StableObjectId!="s61_p1")throw new InvalidOperationException("Legacy oil missing or duplicated");
                string assemblyBefore=AssemblySignature(equipment[0]);
                RoaOilExtraction.Ensure(definition,location.GroundRenderer);Physics.SyncTransforms();
                equipment=location.GetComponentsInChildren<RoaOilExtraction>(true).Where(e=>e.gameObject.activeInHierarchy).ToArray();
                if(equipment.Length!=1||AssemblySignature(equipment[0])!=assemblyBefore||NativeSignature(marker)!=nativeBefore)
                    throw new InvalidOperationException("Legacy Ensure repeat differs or changes native source");
                var assembly=equipment[0];
                if(assembly.transform.IsChildOf(marker.transform)||assembly.GetComponentsInChildren<Collider>(true).Length!=0)
                    throw new InvalidOperationException("Legacy addon changes native footer or authoritative collision");
                var visible=assembly.GetComponentsInChildren<MeshRenderer>(true).Where(SelectedOverviewRenderer).ToArray();
                if(visible.Length==0)throw new InvalidOperationException("Legacy oil has no visible geometry");
                var runtimeVertices=visible.SelectMany(r=>r.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v=>r.transform.TransformPoint(v))).ToArray();
                var local=runtimeVertices.Select(v=>Quaternion.Inverse(marker.transform.rotation)*(v-marker.transform.position)).ToArray();
                if(local.Any(v=>Mathf.Abs(v.x)>rows[0].Footprint.X*.5f+.001f||Mathf.Abs(v.z)>rows[0].Footprint.Z*.5f+.001f))
                    throw new InvalidOperationException("Legacy oil outside original footprint");
                if(runtimeVertices.Any(v=>RoaDamRoadWaterProjection.Contains(v.x,v.z)))throw new InvalidOperationException("Legacy oil vertex intersects actual Dam water footprint");
                var measuredBounds=new Bounds(runtimeVertices[0],Vector3.zero);foreach(var v in runtimeVertices)measuredBounds.Encapsulate(v);
                var referenceMin=(JArray)physical[0]["boundsMin"];var referenceMax=(JArray)physical[0]["boundsMax"];
                if(referenceMin==null||referenceMax==null
                    ||Vector3.Distance(measuredBounds.min,new Vector3(referenceMin[0].Value<float>(),referenceMin[1].Value<float>(),referenceMin[2].Value<float>()))>.025f
                    ||Vector3.Distance(measuredBounds.max,new Vector3(referenceMax[0].Value<float>(),referenceMax[1].Value<float>(),referenceMax[2].Value<float>()))>.025f)
                    throw new InvalidOperationException("Legacy geometry differs from accepted actual physical reference");
                var ground=location.GroundRenderer.GetComponents<Collider>().First(c=>c.enabled);
                float Soil(Vector3 at){if(!ground.Raycast(new Ray(at+Vector3.up*1000,Vector3.down),out var hit,2500))throw new InvalidOperationException("No actual legacy oil soil");return hit.point.y;}
                if(Mathf.Abs(Soil(assembly.SoilContact)-assembly.SoilContact.y)>.01f)throw new InvalidOperationException("Legacy casing contact differs from actual soil");
                var casing=assembly.transform.Find("WellCasing_GroundContact");
                if(casing==null||Mathf.Abs(assembly.SoilContact.y-(casing.position.y-casing.localScale.y)-.22f)>.005f)
                    throw new InvalidOperationException("Legacy casing does not enter real soil");
                foreach(var other in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m!=marker&&m.gameObject.activeInHierarchy))
                {
                    var parts=other.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&r!=location.GroundRenderer&&r.bounds.size.y>.04f).ToArray();
                    if(RoaOilExtractionProbe.GeometryOverlap(visible,parts))throw new InvalidOperationException("Legacy assembly intersects "+other.StableObjectId);
                }
                var stationZone=new Zone{id=profile.zoneId,generated=1};
                foreach(var renderer in visible)
                {
                    var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;if(mesh==null)throw new InvalidOperationException("Missing runtime oil mesh");
                    for(int sub=0;sub<mesh.subMeshCount;sub++)
                    {
                        var material=renderer.sharedMaterials[Mathf.Min(sub,renderer.sharedMaterials.Length-1)];string asset=AssetDatabase.GetAssetPath(material);
                        if(material==null||string.IsNullOrEmpty(asset))throw new InvalidOperationException("Legacy material is not an asset");
                        var values=mesh.vertices;stationZone.parts.Add(new Part{material=asset,vertices=mesh.GetIndices(sub).Distinct().Select(i=>renderer.transform.TransformPoint(values[i])).ToArray()});
                    }
                }
                var zones=new List<Zone>{stationZone};
                var world=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var transforms=world.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
                var report=new List<object>();
                foreach(var zone in zones)
                {
                    var root=transforms.Single(t=>t.name==zone.id+"_LocalAppearance");
                    var actual=new Dictionary<string,List<Vector3>>(StringComparer.Ordinal);
                    foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;if(mesh==null)continue;
                        if(!AssetDatabase.Contains(mesh))throw new InvalidOperationException("Unsaved overview mesh "+zone.id+"/"+renderer.name);
                        for(int sub=0;sub<mesh.subMeshCount;sub++)
                        {
                            var material=renderer.sharedMaterials[Mathf.Min(sub,renderer.sharedMaterials.Length-1)];string asset=AssetDatabase.GetAssetPath(material);
                            if(!zone.parts.Any(p=>p.material==asset))continue;
                            if(!actual.TryGetValue(asset,out var list))actual.Add(asset,list=new List<Vector3>());
                            var vertices=mesh.vertices;
                            list.AddRange(mesh.GetIndices(sub).Distinct().Select(i=>root.InverseTransformPoint(renderer.transform.TransformPoint(vertices[i]))));
                        }
                    }
                    int expected=0,matched=0;
                    foreach(var material in zone.parts.GroupBy(p=>p.material))
                    {
                        if(!actual.TryGetValue(material.Key,out var observed))throw new InvalidOperationException("Oil material missing from saved overview "+zone.id+"/"+material.Key);
                        var cells=new Dictionary<(int,int,int),List<Vector3>>();
                        foreach(var point in observed){var cell=Cell(point);if(!cells.TryGetValue(cell,out var list))cells.Add(cell,list=new List<Vector3>());list.Add(point);}
                        foreach(var point in material.SelectMany(p=>p.vertices))
                        {
                            expected++;var cell=Cell(point);bool found=false;
                            for(int x=-1;x<=1&&!found;x++)for(int y=-1;y<=1&&!found;y++)for(int z=-1;z<=1&&!found;z++)
                                if(cells.TryGetValue((cell.Item1+x,cell.Item2+y,cell.Item3+z),out var neighbors))found=neighbors.Any(v=>(v-point).sqrMagnitude<=.025f*.025f);
                            if(!found)throw new InvalidOperationException("Oil source vertex omitted from saved overview "+zone.id+": "+point+"/"+material.Key);
                            matched++;
                        }
                    }
                    report.Add(new{zone=zone.id,zone.generated,zone.existing,expectedVertices=expected,matchedVertices=matched});
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.legacyOilOverview.v1",status="PASS",runtimeCount=1,exactAllowlist=new[]{"z_10_10/s61_p1"},projectionDuringProbe=true,sourceSceneSavedDuringProbe=false,nativeBefore,nativeAfter=NativeSignatureMemory,actualDamWaterDry=true,footprintUnchanged=true,noAddedCollider=true,repeatDeterministic=true,physicalReference=reference,savedOverviewVertexCoverage=true,reports=report},Formatting.Indented)+"\n");
                Debug.Log("[LEGACY OIL OVERVIEW] PASS: one projected legacy station, preserved source native geometry, saved overview vertices");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static string NativeSignatureMemory;
        private static string NativeSignature(KromkaPlacedObjectAuthoring marker)
        {
            string value=JsonConvert.SerializeObject(new{marker.StableObjectId,marker.ServerArchetypeId,marker.Role,marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover,tags=marker.GameplayTags,
                scale=marker.transform.localScale.ToString("F6"),
                native=marker.GetComponentsInChildren<MeshFilter>(true).Select(f=>new{f.name,mesh=f.sharedMesh?.GetEntityId().ToString(),vertices=f.sharedMesh?.vertices.Select(v=>v.ToString("F6")).ToArray(),scale=f.transform.localScale.ToString("F6"),position=f.transform.localPosition.ToString("F6"),rotation=f.transform.localRotation.ToString("F6")}).ToArray(),
                colliders=marker.GetComponentsInChildren<Collider>(true).Select(c=>new{c.name,type=c.GetType().Name,c.enabled,c.isTrigger,position=c.transform.localPosition.ToString("F6"),rotation=c.transform.localRotation.ToString("F6"),scale=c.transform.localScale.ToString("F6"),serialized=EditorJsonUtility.ToJson(c)}).ToArray()});
            NativeSignatureMemory=value;return value;
        }
        private static string AssemblySignature(RoaOilExtraction assembly)=>JsonConvert.SerializeObject(new{assembly.StableObjectId,position=assembly.transform.position.ToString("F6"),rotation=assembly.transform.rotation.ToString("F6"),scale=assembly.transform.lossyScale.ToString("F6"),soil=assembly.SoilContact.ToString("F6"),
            meshes=assembly.GetComponentsInChildren<MeshFilter>(true).Select(f=>new{f.name,position=f.transform.localPosition.ToString("F6"),rotation=f.transform.localRotation.ToString("F6"),scale=f.transform.localScale.ToString("F6"),vertices=f.sharedMesh.vertices.Select(v=>v.ToString("F6")).ToArray(),triangles=f.sharedMesh.triangles}).ToArray()});
        private static (int,int,int) Cell(Vector3 point)=>(Mathf.FloorToInt(point.x/.025f),Mathf.FloorToInt(point.y/.025f),Mathf.FloorToInt(point.z/.025f));
        private static bool SelectedOverviewRenderer(MeshRenderer renderer)
        {
            if(!renderer.enabled||!renderer.gameObject.activeInHierarchy||renderer.GetComponent<MeshFilter>()?.sharedMesh==null)return false;
            var lod=renderer.GetComponentInParent<LODGroup>();return lod==null||lod.GetLODs().Length==0||lod.GetLODs().Last().renderers.Contains(renderer);
        }
    }
}
