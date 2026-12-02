using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Behavior fixtures and optional audits of saved actual paving; never saves or repairs a scene.</summary>
    public static class RoaUrbanGroundPresentationProbe
    {
        private static RoaRuntimeSectorCatalog _savedCatalog;
        private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        public static void Run() => RunCore(true);
        public static void RunForAcceptance() => RunCore(false);
        private static void RunCore(bool exitBatch)
        {
            try
            {
                int fixtures = Fixtures();
                string[] ids = (Environment.GetEnvironmentVariable("ROA_URBAN_PROBE_LOCATIONS") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                var scenes = new JArray();
                foreach (string id in ids) scenes.Add(AuditSaved(id.Trim()));
                var receipt = new JObject { ["schema"]="roa.urbanGroundPresentationAudit.v1", ["status"]="PASS",
                    ["behaviorFixtures"]=fixtures, ["savedSceneCount"]=scenes.Count, ["actualScenesAudited"]=scenes.Count>0, ["scenes"]=scenes };
                string output=Environment.GetEnvironmentVariable("ROA_URBAN_PRESENTATION_OUT");
                if(!string.IsNullOrEmpty(output))File.WriteAllText(output,receipt.ToString(Formatting.Indented)+"\n");
                Debug.Log("[URBAN GROUND PRESENTATION] "+fixtures+" behavior fixtures; "+scenes.Count+" saved actual scenes audited");
                if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(exitBatch&&Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        private static int Fixtures()
        {
            int count=0;var holder=new GameObject("UrbanGroundFixture");Mesh flat=null,conforming=null;
            try
            {
                holder.transform.position=new Vector3(11,23,-7);holder.transform.rotation=Quaternion.Euler(0,37,0);
                flat=RoaUrbanGroundPresentation.CreateFootprintMesh(holder.transform,new Vector2(4,4));
                Require(flat.vertexCount==4 && flat.triangles.Length==6 && (flat.bounds.size-new Vector3(4,0,4)).sqrMagnitude<1e-8f,"Source street footprint is not canonical 4x4");count++;
                Vector3 originalPosition=holder.transform.position;Quaternion originalRotation=holder.transform.rotation;
                Func<float,float,float> ground=(x,z)=>2+x*.07f+z*.02f+.03f*Mathf.Sin(x);
                conforming=RoaUrbanGroundPresentation.CreateFootprintMesh(holder.transform,new Vector2(4,4),ground);
                Require(conforming.vertexCount==81 && conforming.triangles.Length==384,"Street tessellation must sample at <=.5m");count++;
                foreach(Vector3 vertex in conforming.vertices)
                {
                    Vector3 p=holder.transform.TransformPoint(vertex);
                    Require(Mathf.Abs(p.y-ground(p.x,p.z)-RoaUrbanGroundPresentation.SurfaceLift)<.00002f,"Street vertex lost contact with sampled surface");
                }
                Require(holder.transform.position==originalPosition && holder.transform.rotation==originalRotation && holder.transform.localScale==Vector3.one,"Street mesh changed authored root TRS");count++;
                var filter=holder.AddComponent<MeshFilter>();filter.sharedMesh=flat;
                holder.AddComponent<RoaUrbanGroundPresentation>().Configure(new Vector2(4,4));
                Require(RoaUrbanGroundPresentation.ConformCityStreets(holder.transform,ground)==1 && filter.sharedMesh.vertexCount==81,"Runtime street dispatch failed");count++;
                CheckOverlayRetirement();count++;
                bool rejected=false;holder.transform.localScale=Vector3.one*2;
                try{RoaUrbanGroundPresentation.CreateFootprintMesh(holder.transform,new Vector2(4,4));}catch(InvalidOperationException){rejected=true;}
                holder.transform.localScale=Vector3.one;Require(rejected,"Nonunit authored paving was silently resized");count++;
                rejected=false;try{RoaUrbanGroundPresentation.CreateFootprintMesh(holder.transform,new Vector2(4,4),(x,z)=>float.NaN);}catch(InvalidOperationException){rejected=true;}
                Require(rejected,"Missing actual ground silently accepted");count++;
                var mask=new RoaUrbanGroundPresentation.MaintainedMask();
                mask.AddPolygon(new[]{new Vector2(-2,-2),new Vector2(2,-2),new Vector2(2,2),new Vector2(-2,2)});
                Require(mask.Contains(Vector2.zero,.5f) && mask.Contains(new Vector2(2.5f,0),.5f) && !mask.Contains(new Vector2(4,0),.5f),"Maintained cores failed full-cover radius reservation");count++;
                mask.AddRoad(new Vector2(-8,8),new Vector2(8,8),2);
                Require(mask.Contains(new Vector2(0,10.4f),.5f) && !mask.Contains(new Vector2(0,12),.5f),"Actual road width/caps failed");count++;
                LocationDefinition zone=JsonConvert.DeserializeObject<LocationDefinition>("{\"id\":\"fixture\",\"zone\":{\"cityWall\":{\"minX\":-70,\"maxX\":70,\"minZ\":-70,\"maxZ\":70}},\"objects\":[{\"id\":\"court\",\"model\":\"roadTile\",\"tags\":[\"city-plot\"],\"position\":{\"x\":10,\"y\":0,\"z\":10},\"rotation\":{\"x\":0,\"y\":0.785398163,\"z\":0},\"footprint\":{\"x\":14,\"z\":14}}]}");
                var actual=RoaUrbanGroundPresentation.CreateMaintainedMask(zone,null);
                Require(actual.Contains(new Vector2(10,10),.5f) && actual.Contains(new Vector2(18,10),.5f) && !actual.Contains(new Vector2(-40,-40),.5f),"Rotated court mask or city-wall exclusion regressed");count++;
                return count;
            }
            finally
            {
                Mesh dispatched=holder.GetComponent<MeshFilter>()?.sharedMesh;
                if(dispatched!=null&&dispatched!=flat)Object.DestroyImmediate(dispatched);
                Object.DestroyImmediate(holder);
                if(flat!=null)Object.DestroyImmediate(flat);if(conforming!=null)Object.DestroyImmediate(conforming);
            }
        }

        private static void CheckOverlayRetirement()
        {
            var root=new GameObject("StreetOverlayFixture");
            try
            {
                Renderer Add(string id,string tag)
                {
                    var floor=GameObject.CreatePrimitive(PrimitiveType.Quad);floor.name=id;floor.transform.SetParent(root.transform,false);
                    floor.AddComponent<Kromka.Authoring.KromkaPlacedObjectAuthoring>().Configure(id,"roadTile","scenery",new[]{tag},true,false,false);
                    return floor.GetComponent<Renderer>();
                }
                var street=Add("street","city-street");var plot=Add("plot","city-plot");var bank=Add("bank","bank");
                var streetObject=street.gameObject;var collider=street.GetComponent<Collider>();
                Require(RoaUrbanGroundPresentation.RetireLegacyStreetOverlays(root.transform)==1 && streetObject.GetComponent<Renderer>()==null && streetObject.GetComponent<MeshFilter>()==null,"Old street graphics were not removed");
                Require(plot.enabled && bank.enabled && collider.enabled && streetObject.GetComponent<Kromka.Authoring.KromkaPlacedObjectAuthoring>()!=null,"Removal changed another floor, collider or authored ID");
                Require(RoaUrbanGroundPresentation.RetireLegacyStreetOverlays(root.transform)==0,"Overlay retirement is not repeatable");
            }
            finally{Object.DestroyImmediate(root);}
        }

        private static JObject AuditSaved(string id)
        {
            string scenePath=KromkaLocationSceneCatalog.ScenePath(id);
            EditorSceneManager.OpenScene(scenePath);
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            Require(location!=null&&location.GroundRenderer!=null,"Missing saved actual ground "+id);
            var ground=location.GroundRenderer.GetComponent<MeshFilter>();Require(ground?.sharedMesh!=null,"Missing saved terrain mesh "+id);
            var streets=location.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true).Where(m=>m.ServerArchetypeId=="roadTile"&&m.GameplayTags.Contains("city-street")).ToArray();
            Require(streets.Length==88,"Missing authored street descriptors "+id);
            foreach(var street in streets)
                Require(street.GetComponentsInChildren<Renderer>(true).Length==0 && street.GetComponentsInChildren<MeshFilter>(true).Length==0 && street.GetComponent<RoaUrbanGroundPresentation>()==null,"Obsolete street graphics remain "+id+"/"+street.name);
            var profile=(_savedCatalog??(_savedCatalog=new RoaRuntimeSectorCatalog())).Find(id);
            Require(profile!=null && profile.roads.Any(r=>!r.blocked && r.type!="pipeline" && r.type!="railway"),"No replacement terrain road network "+id);
            Require(location.GroundRenderer.sharedMaterial.HasProperty("_SurfaceMask") && location.GroundRenderer.sharedMaterial.GetTexture("_SurfaceMask")!=null,"Terrain road texture missing "+id);
            string absolute=Path.GetFullPath(scenePath);string hash;
            using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(absolute))).Replace("-","").ToLowerInvariant();
            return new JObject{["locationId"]=id,["scene"]=scenePath,["sceneSHA256"]=hash,["retainedStreetDescriptors"]=streets.Length,["visibleLegacyOverlays"]=0,["terrainRoads"]=profile.roads.Length};
        }
    }
}
