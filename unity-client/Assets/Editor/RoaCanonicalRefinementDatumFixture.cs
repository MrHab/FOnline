#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Actual production terrain/patch builder and actual MeshCollider rays.
    // Input relief is explicitly synthetic; this is never a world/native-road acceptance.
    public static class RoaCanonicalRefinementDatumFixture
    {
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        static string Hash(byte[] b){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(b)).Replace("-","").ToLowerInvariant();}
        static string Key(Vector3 v)=>BitConverter.SingleToInt32Bits(v.x).ToString("x8")+BitConverter.SingleToInt32Bits(v.y).ToString("x8")+BitConverter.SingleToInt32Bits(v.z).ToString("x8");
        static string Face(Vector3 a,Vector3 b,Vector3 c){var k=new[]{Key(a),Key(b),Key(c)};Array.Sort(k,StringComparer.Ordinal);return string.Join(":",k);}
        public static void Validate()
        {
            RoaGlobalMapRelief relief=null;var results=new JArray();
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_REFINEMENT_DATUM_INPUT"),expected=Environment.GetEnvironmentVariable("ROA_REFINEMENT_DATUM_INPUT_SHA256"),output=Environment.GetEnvironmentVariable("ROA_REFINEMENT_DATUM_OUT");
                Need(!string.IsNullOrEmpty(input)&&!string.IsNullOrEmpty(output)&&!File.Exists(output),"fresh external input/output required");byte[] bytes=File.ReadAllBytes(input);Need(Hash(bytes)==expected,"changed refinement fixture input");var data=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));Need(data.Value<string>("schema")=="roa.canonicalRefinementDatumNativeFixtureInput.v373"&&data.Value<bool>("explicitSyntheticRelief"),"wrong fixture scope");
                var field=(JObject)data["field"];relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.SamplesX=field.Value<int>("samplesX");relief.SamplesY=field.Value<int>("samplesY");relief.WidthPoints=field.Value<float>("width");relief.HeightPoints=field.Value<float>("depth");relief.Heights=field["heights"].Values<float>().ToArray();Need(relief.Ready,"fixture relief invalid");
                foreach(JObject row in (JArray)data["cases"])
                {
                    Mesh mesh=null,old=null;GameObject go=null;
                    try
                    {
                        var p=RoaFiniteRoadFormation.DecodeProfile(row["profile"].ToString());var legacy=RoaFiniteRoadFormation.DecodeProfile(row["oldProfile"].ToString());Need(p.surfacePatches?.Length>0,"fixture has no actual patch triangles");
                        mesh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(p,relief);var vertices=mesh.vertices;var indices=mesh.triangles;var faces=new HashSet<string>();for(int i=0;i<indices.Length;i+=3)faces.Add(Face(vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]));
                        go=new GameObject("ExplicitCanonicalRefinementCollider");var collider=go.AddComponent<MeshCollider>();collider.sharedMesh=mesh;Physics.SyncTransforms();int triangles=0;float maxRayError=0,maxCornerError=0;
                        foreach(var cell in p.surfacePatches)
                        {
                            for(int i=0;i<cell.indices.Length;i+=3)
                            {
                                Vector3 a=cell.vertices[cell.indices[i]].Vector,b=cell.vertices[cell.indices[i+1]].Vector,c=cell.vertices[cell.indices[i+2]].Vector;Need(faces.Contains(Face(a,b,c)),"serialized patch triangle absent/altered in actual native terrain");var q=(a+b+c)/3f;
                                Need(collider.Raycast(new Ray(q+Vector3.up*100,Vector3.down),out var hit,200),"actual native patch collider ray missing");float e=Mathf.Abs(hit.point.y-q.y);maxRayError=Mathf.Max(maxRayError,e);Need(e<.00005f,"native patch collider deviates from serialized triangle");triangles++;
                            }
                            foreach(var pair in new[]{new[]{cell.ix,cell.iz},new[]{cell.ix+1,cell.iz},new[]{cell.ix,cell.iz+1},new[]{cell.ix+1,cell.iz+1}})
                            {
                                var actual=RoaSectorSurface.GridVertex(p,relief,pair[0],pair[1],128);var v=cell.vertices.First(q=>Mathf.Abs(q.x-actual.x)<.000001f&&Mathf.Abs(q.z-actual.z)<.000001f);float e=Mathf.Abs(v.h-actual.y);maxCornerError=Mathf.Max(maxCornerError,e);Need(e<.000002f,"patch retains old offset from actual canonical GridVertex");
                            }
                        }
                        bool oldRejected=false;float oldGap=0;
                        try{old=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(legacy,relief);var oldHeight=new RoaMeshSurfaceHeight(old);var nextHeight=new RoaMeshSurfaceHeight(mesh);foreach(var cell in p.surfacePatches){var v=cell.vertices[0].Vector;if(oldHeight.TryHeight(v.x,v.z,out float h)&&nextHeight.TryHeight(v.x,v.z,out float n))oldGap=Mathf.Max(oldGap,Mathf.Abs(n-h));}}catch(InvalidOperationException){oldRejected=true;}
                        Need(oldRejected||oldGap>.02f,"actual negative old-skin patches did not reveal incorrect datum");
                        results.Add(new JObject{{"gain",p.gain},{"nativeVertices",mesh.vertexCount},{"exactSerializedPatchTriangles",triangles},{"actualColliderMaxError",maxRayError},{"canonicalCornerMaxError",maxCornerError},{"oldOffsetPatchesRejected",oldRejected},{"oldOffsetGap",oldGap}});
                    }
                    finally{if(go!=null)Object.DestroyImmediate(go);if(mesh!=null)Object.DestroyImmediate(mesh);if(old!=null)Object.DestroyImmediate(old);}
                }
                Need(Hash(File.ReadAllBytes(input))==expected,"fixture input changed during actual run");Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var w=new StreamWriter(f))w.Write(new JObject{{"schema","roa.actualCanonicalRefinementDatumFixture.v377"},{"status","PASS"},{"inputSHA256",expected},{"explicitSyntheticRelief",true},{"worldAccepted",false},{"cases",results}}.ToString());Debug.Log("[CANONICAL REFINEMENT DATUM] actual terrain triangles/collider PASS");
            }
            finally{if(relief!=null)Object.DestroyImmediate(relief);}
        }
        public static void Run()
        {
            try{Validate();EditorApplication.Exit(0);}
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}
        }
    }
}
#endif
