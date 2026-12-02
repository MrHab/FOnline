using System;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldReliefBackgroundProbe
    {
        static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        public static void Run()
        {
            GameObject root = null; Mesh mesh = null, result = null, repeated = null; RoaGlobalMapRelief relief = null;
            try
            {
                root = new GameObject("BackgroundFrameProbe"); root.transform.SetPositionAndRotation(new Vector3(12,3,-7),Quaternion.Euler(0,31,0));
                var source = new GameObject("CanonicalTerrain"); source.transform.SetParent(root.transform,false);
                source.transform.localRotation=Quaternion.Euler(13,27,0);source.transform.localScale=new Vector3(.3f,2f,.7f);
                var points = new[]{new Vector3(-18,73,14),new Vector3(-16,73,14),new Vector3(-16,73,12),new Vector3(-18,73,12)};
                mesh=new Mesh {vertices=points.Select(p=>source.transform.InverseTransformPoint(root.transform.TransformPoint(p))).ToArray(),
                    triangles=new[]{0,2,1,0,3,2},uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up},
                    colors=new[]{Color.red,Color.green,Color.blue,Color.white}};
                var before=mesh.vertices;
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.SamplesX=2;relief.SamplesY=2;
                relief.WidthPoints=380;relief.HeightPoints=300;relief.Heights=new[]{1f,3f,5f,7f};
                result=RoaWorldReliefBackground.Project(mesh,source.transform,root.transform,relief,.002f);
                for(int i=0;i<points.Length;i++)
                {
                    Vector3 actual=root.transform.InverseTransformPoint(source.transform.TransformPoint(result.vertices[i]));
                    float expected=1+2*(points[i].x*10+190)/380+4*(150-points[i].z*10)/300+.002f;
                    Require(Math.Abs(actual.y-expected)<.0001f,"Shared field plane differs in transformed terrain frame");
                    Require(Math.Abs(actual.x-points[i].x)<.0001f&&Math.Abs(actual.z-points[i].z)<.0001f,"Background moved horizontal topology");
                    Require(mesh.vertices[i]==before[i],"Canonical mesh mutated");
                }
                Require(result.triangles.SequenceEqual(mesh.triangles)&&result.uv.SequenceEqual(mesh.uv)&&result.colors.SequenceEqual(mesh.colors),"Terrain attributes changed");
                repeated=RoaWorldReliefBackground.Project(result,source.transform,root.transform,relief,.002f);
                for(int i=0;i<points.Length;i++)Require((repeated.vertices[i]-result.vertices[i]).magnitude<.0001f,"Background height accumulated on repeat");
                bool failed=false;try{RoaWorldReliefBackground.Project(mesh,source.transform,root.transform,null);}catch(InvalidOperationException){failed=true;}
                Require(failed,"Missing relief accepted");
                Finish(new{passed=true,scope="transformed synthetic native meshes; actual saved-world acceptance remains pending",checks=5});
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{if(repeated!=null)Object.DestroyImmediate(repeated);if(result!=null)Object.DestroyImmediate(result);if(mesh!=null)Object.DestroyImmediate(mesh);if(relief!=null)Object.DestroyImmediate(relief);if(root!=null)Object.DestroyImmediate(root);}
        }
        public static void RunSaved()
        {
            try
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();Require(map!=null,"Missing saved global map");
                Require(map.GetComponentInChildren<RoaWorldExteriorSurface>(true)==null,
                    "Legacy shared-relief probe does not validate the standalone exterior; use its saved geometry and picking probes");
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Require(relief!=null&&relief.Ready,"Missing saved world relief");
                var banks=RoaNaturalBanks.LoadRequired();
                int count=0,vertices=0;float error=0;
                foreach(var renderer in map.GetComponentsInChildren<MeshRenderer>(true))
                {
                    bool land=renderer.name=="KromkaLandmass_Relief_100pct";
                    bool overlay=renderer.name.EndsWith("_SURFACE_MEP",StringComparison.Ordinal)&&renderer.sharedMaterials.Any(m=>m!=null&&m.shader!=null&&m.shader.name=="Realm of Ashes/Kromka Global Silent Ring");
                    if(!land&&!overlay||!renderer.enabled)continue;
                    var actual=renderer.GetComponent<MeshFilter>()?.sharedMesh;Require(actual!=null&&AssetDatabase.Contains(actual),"Unpersisted saved background terrain");count++;
                    foreach(var vertex in actual.vertices)
                    {
                        Vector3 point=map.transform.InverseTransformPoint(renderer.transform.TransformPoint(vertex));
                        Vector2 mapped=new Vector2(point.x*10+relief.WidthPoints/2,relief.HeightPoints/2-point.z*10);
                        Vector2 src=RoaSectorSurface.SourcePoint(mapped);
                        float expected=RoaNaturalBanks.HeightAt(banks,mapped,relief.HeightAt(src.x,src.y));
                        float difference=Math.Abs(point.y-expected-(land?0:.002f));
                        error=Math.Max(error,difference);vertices++;Require(difference<.00015f,"Saved background still uses old relief: "+renderer.name+" delta="+difference);
                    }
                }
                Finish(new{passed=true,scope="actual saved exposed world background terrain vertex heights",renderers=count,verticesChecked=vertices,maximumError=error,sceneSavePerformed=false});
            }
            catch(Exception exception){Debug.LogException(exception);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void Finish(object result)
        {
            string output=Environment.GetEnvironmentVariable("ROA_WORLD_BACKGROUND_PROBE_OUT");
            if(string.IsNullOrWhiteSpace(output))throw new InvalidOperationException("Background probe output required");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,JsonConvert.SerializeObject(result,Formatting.Indented)+"\n");
            Debug.Log("[WORLD BACKGROUND] PASS");if(Application.isBatchMode)EditorApplication.Exit(0);
        }
    }
}
