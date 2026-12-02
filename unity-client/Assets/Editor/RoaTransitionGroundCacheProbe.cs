#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Native mutation/activation contracts before the existing Play transition audit.</summary>
    public static class RoaTransitionGroundCacheProbe
    {
        const string Work="D:/FOnline-work-runtime/seamless-transitions/optimized-20261026";
        public static void RunBatch()
        {
            Directory.CreateDirectory(Work);
            try
            {
                var rows=new JArray();
                foreach(string id in new[]{"sluiceCity","z_10_13"})
                {
                    EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/"+id+".unity");
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var ground=location.GroundRenderer;
                    // RoaSectorSurface is not ExecuteAlways: opening the asset
                    // in Edit Mode has not performed its first runtime Bind yet.
                    RoaSectorSurface.Project(id,ground);
                    var component=ground.GetComponent<RoaSectorSurface>();int before=component.SurfaceCacheBuildCount;
                    var timer=System.Diagnostics.Stopwatch.StartNew();for(int i=0;i<3;i++)RoaSectorSurface.Project(id,ground);
                    Need(component.SurfaceCacheBuildCount==before,"Unchanged native terrain rebuilt its index");double rebind=timer.Elapsed.TotalMilliseconds;
                    var filter=ground.GetComponent<MeshFilter>();Mesh original=filter.sharedMesh,fixture=Object.Instantiate(original);filter.sharedMesh=fixture;
                    RoaSectorSurface.Project(id,ground);Need(component.SurfaceCacheBuildCount==before+1,"Replacing mesh retained stale index");
                    var points=new[]{new Vector2(50,50),new Vector2(30,-30),new Vector2(-35,20),new Vector2(-55,-40)};
                    var heights=points.Select(p=>RoaSectorSurface.GroundHeightAt(p.x,p.y)).ToArray();
                    var vertices=fixture.vertices;for(int i=0;i<vertices.Length;i++)vertices[i].y+=.5f;fixture.vertices=vertices;fixture.RecalculateBounds();
                    RoaSectorSurface.Project(id,ground);Need(component.SurfaceCacheBuildCount==before+2,"Editing same mesh retained stale index");
                    Need(points.Select((p,i)=>Mathf.Abs(RoaSectorSurface.GroundHeightAt(p.x,p.y)-heights[i]-.5f)<.02f).Any(ok=>ok),"Actual height provider ignored same-mesh vertex edit");
                    heights=points.Select(p=>RoaSectorSurface.GroundHeightAt(p.x,p.y)).ToArray();var originalPosition=ground.transform.position;ground.transform.position+=Vector3.up*.7f;
                    RoaSectorSurface.Project(id,ground);Need(component.SurfaceCacheBuildCount==before+3,"Moving terrain frame retained stale index");
                    Need(points.Select((p,i)=>Mathf.Abs(RoaSectorSurface.GroundHeightAt(p.x,p.y)-heights[i]-.7f)<.02f).Any(ok=>ok),"Actual height provider ignored terrain frame movement");
                    ground.transform.position=originalPosition;filter.sharedMesh=original;RoaSectorSurface.Project(id,ground);Object.DestroyImmediate(fixture);
                    rows.Add(new JObject{{"id",id},{"threeUnchangedRebindMs",rebind},{"unchangedIndexRebuilds",0},{"meshReplacementInvalidated",true},{"sameMeshMutationChangesActualHeight",true},{"frameMovementChangesActualHeight",true}});
                }
                File.WriteAllText(Work+"/cache-contract.json",new JObject{{"status","PASS"},{"cases",rows}}.ToString());
                RoaSeamlessTransitionProbe.RunBatch();
            }
            catch(Exception e){File.WriteAllText(Work+"/cache-contract.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    }
}
#endif
