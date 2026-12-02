using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRailRoomContactProbe
    {
        public static void Run()
        {
            try{
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_RAIL_ROOM_CONTACT_REPORT")??Path.Combine(repo,"Build/RailRoomContacts.json");
                var rows=new List<object>();var failures=new List<string>();
                foreach(string id in new[]{"oldDepot","clanDepotBypass","clanOreExchange","coreZone"}){
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,"data/locations/"+id+".json")));
                    var painter=new GameObject("RailContactRuntime").AddComponent<RoaLocalTerrain>();
                    painter.InitializeAuthoredSurface(definition,null,location.GroundRenderer);Physics.SyncTransforms();
                    var roots=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var support=roots.Where(r=>r.StableObjectId.StartsWith("room_"+id+"_transport_bed_",StringComparison.Ordinal)).SelectMany(r=>r.GetComponentsInChildren<MeshFilter>(true)).ToArray();
                    var rails=roots.Where(r=>!r.StableObjectId.Contains("_transport_")).SelectMany(r=>r.GetComponentsInChildren<MeshFilter>(true))
                        .Where(f=>f.name.Contains("Ballast")||f.name.Contains("Sleeper")).ToArray();
                    if(rails.Length==0||support.Length==0)throw new InvalidOperationException("Rail contact geometry missing "+id);
                    var supportCache=support.Select(filter=>new SavedSupport(filter)).ToArray();
                    int points=0;float maxGap=0,maxBurial=0,minBallast=float.PositiveInfinity,minSleeper=float.PositiveInfinity;
                    foreach(var filter in rails){
                        var mesh=filter.sharedMesh;var world=mesh.vertices.Select(filter.transform.TransformPoint).ToArray();float bottom=world.Min(v=>v.y);
                        bool ballast=filter.name.Contains("Ballast");if(ballast)minBallast=Mathf.Min(minBallast,bottom);else minSleeper=Mathf.Min(minSleeper,bottom);
                        var feet=ContactFeet(world,mesh.triangles,bottom);
                        foreach(var at in feet){
                            float ground=Ground(location.GroundRenderer,at);maxBurial=Mathf.Max(maxBurial,ground-bottom);
                            if(!ballast){if(ground>bottom+.015f)failures.Add(id+" buried sleeper "+filter.name+" at "+at);continue;}
                            float height=ground;
                            foreach(var under in supportCache)height=Mathf.Max(height,under.Height(at,bottom+.015f));
                            float gap=bottom-height;maxGap=Mathf.Max(maxGap,gap);points++;
                            if(gap>.030005f||gap<-.0151f)failures.Add(id+" unsupported ballast "+filter.name+" gap="+gap+" at "+at);
                        }
                    }
                    rows.Add(new{id,points,minBallast,minSleeper,maxGap,maxBurial,savedSceneOpened=true,currentRuntimeApplied=true});
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllText(output,JsonConvert.SerializeObject(new{pass=failures.Count==0,rows,failures},Formatting.Indented));
                if(failures.Count>0)throw new InvalidOperationException("Rail room native contacts failed: "+failures.Count+"; first="+failures[0]);
                Debug.Log("[RAIL ROOM CONTACT] PASS: saved native ballast is supported and sleepers remain exposed.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static float Ground(Renderer renderer,Vector2 at){
            foreach(var collider in renderer.GetComponents<Collider>())if(collider.enabled&&collider.Raycast(new Ray(new Vector3(at.x,1000,at.y),Vector3.down),out var hit,2000))return hit.point.y;
            throw new InvalidOperationException("Rail room ground hole");
        }
        static Vector2[] ContactFeet(Vector3[] world,int[] triangles,float bottom)
        {
            // Original native corner witnesses remain mandatory; interiors are additional geometry witnesses.
            var feet=new HashSet<Vector2>(world.Where(v=>Mathf.Abs(v.y-bottom)<.0001f).Select(v=>new Vector2(v.x,v.z)));
            var bottomFaces=new List<(Vector3 a,Vector3 b,Vector3 c)>();
            for(int i=0;i<triangles.Length;i+=3)
            {
                Vector3 a=world[triangles[i]],b=world[triangles[i+1]],c=world[triangles[i+2]];
                if(Mathf.Abs(a.y-bottom)<.0001f&&Mathf.Abs(b.y-bottom)<.0001f&&Mathf.Abs(c.y-bottom)<.0001f)bottomFaces.Add((a,b,c));
            }
            float minX=feet.Min(v=>v.x),maxX=feet.Max(v=>v.x),minZ=feet.Min(v=>v.y),maxZ=feet.Max(v=>v.y);
            for(float x=minX;x<=maxX+.0001f;x+=.25f)for(float z=minZ;z<=maxZ+.0001f;z+=.25f)
            {
                var at=new Vector2(x,z);
                foreach(var face in bottomFaces)if(Barycentric(face.a,face.b,face.c,at,out _,out _)){feet.Add(at);break;}
            }
            return feet.ToArray();
        }
        static bool Barycentric(Vector3 a,Vector3 b,Vector3 c,Vector2 at,out float u,out float v)
        {
            float determinant=(b.z-c.z)*(a.x-c.x)+(c.x-b.x)*(a.z-c.z);u=v=0;
            if(Mathf.Abs(determinant)<1e-8f)return false;
            u=((b.z-c.z)*(at.x-c.x)+(c.x-b.x)*(at.y-c.z))/determinant;
            v=((c.z-a.z)*(at.x-c.x)+(a.x-c.x)*(at.y-c.z))/determinant;
            return u>=-.0001f&&v>=-.0001f&&u+v<=1.0001f;
        }
        sealed class SavedSupport
        {
            readonly Vector3[] vertices;
            readonly int[] triangles;
            readonly float minX,maxX,minZ,maxZ;
            public SavedSupport(MeshFilter filter)
            {
                vertices=filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();triangles=filter.sharedMesh.triangles;
                minX=vertices.Min(v=>v.x);maxX=vertices.Max(v=>v.x);minZ=vertices.Min(v=>v.z);maxZ=vertices.Max(v=>v.z);
            }
            public float Height(Vector2 at,float ceiling)
            {
                if(at.x<minX-.0001f||at.x>maxX+.0001f||at.y<minZ-.0001f||at.y>maxZ+.0001f)return float.NegativeInfinity;
                float result=float.NegativeInfinity;
                for(int i=0;i<triangles.Length;i+=3)
                {
                    Vector3 a=vertices[triangles[i]],b=vertices[triangles[i+1]],c=vertices[triangles[i+2]];
                    if(!Barycentric(a,b,c,at,out float u,out float v))continue;
                    float y=u*a.y+v*b.y+(1-u-v)*c.y;if(y<=ceiling)result=Mathf.Max(result,y);
                }
                return result;
            }
        }
        static float Height(MeshFilter filter,Vector2 at,float ceiling){
            var vertices=filter.sharedMesh.vertices;var triangles=filter.sharedMesh.triangles;float result=float.NegativeInfinity;
            for(int i=0;i<triangles.Length;i+=3){
                Vector3 a=filter.transform.TransformPoint(vertices[triangles[i]]),b=filter.transform.TransformPoint(vertices[triangles[i+1]]),c=filter.transform.TransformPoint(vertices[triangles[i+2]]);
                float determinant=(b.z-c.z)*(a.x-c.x)+(c.x-b.x)*(a.z-c.z);if(Mathf.Abs(determinant)<1e-8f)continue;
                float u=((b.z-c.z)*(at.x-c.x)+(c.x-b.x)*(at.y-c.z))/determinant;
                float v=((c.z-a.z)*(at.x-c.x)+(a.x-c.x)*(at.y-c.z))/determinant;
                if(u<-.0001f||v<-.0001f||u+v>1.0001f)continue;
                float y=u*a.y+v*b.y+(1-u-v)*c.y;if(y<=ceiling)result=Mathf.Max(result,y);
            }
            return result;
        }
    }
}

