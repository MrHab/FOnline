#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static class RoaImportedPartLocalFrameFixture
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static float Difference(Matrix4x4 a,Matrix4x4 b){float max=0;for(int i=0;i<16;i++)max=Mathf.Max(max,Mathf.Abs(a[i]-b[i]));return max;}
        public static void RunThenGeometry()
        {
            GameObject parent=null;
            try
            {
                string file=Environment.GetEnvironmentVariable("ROA_URBAN_BEARING_GEOMETRY_REQUEST");var request=JObject.Parse(File.ReadAllText(file));string output=request.Value<string>("localFrameFixtureOutput");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"New external local-frame fixture output required");
                var prefab=RoaApocalypseModels.Environment("rustBarrelV1");Need(prefab!=null,"Actual current imported barrel missing");parent=new GameObject("ActualImportedPartLocalFrameFixture");var visual=Object.Instantiate(prefab,parent.transform).transform;visual.name=RoaApocalypseVisuals.ChildName;
                parent.transform.rotation=Quaternion.Euler(0,251.8178f,0);parent.transform.localScale=new Vector3(1.2f,1.2f,1.2f);visual.localPosition=new Vector3(-.105378f,-.012500048f,.12253401f);
                var positions=new[]{Vector3.zero,new Vector3(151.12345f,0,-159.9876f),new Vector3(4096.125f,13.25f,-8192.375f),new Vector3(1048576.25f,-13.25f,-1048576.375f)};
                float oldMax=0;var cases=new JArray();foreach(Vector3 position in positions){parent.transform.position=position;Matrix4x4 before=visual.localToWorldMatrix;Matrix4x4 old=visual.worldToLocalMatrix*visual.localToWorldMatrix;Matrix4x4 current=RoaApocalypseVisuals.ImportedPartMatrix(visual,visual);float delta=Difference(old,Matrix4x4.identity);oldMax=Mathf.Max(oldMax,delta);Need(current==Matrix4x4.identity,"Actual imported root must have exact identity in itself");Need(visual.localToWorldMatrix==before,"Local frame query changed actual pose");cases.Add(new JObject{{"x",position.x},{"y",position.y},{"z",position.z},{"oldInverseWorldIdentityError",delta},{"newLocalIdentityError",0}});}
                Need(oldMax>.00002f,"Regression did not reproduce old world inverse cancellation beyond unchanged tolerance");
                var a=new GameObject("ActualNestedLocalA").transform;a.SetParent(visual,false);a.localPosition=new Vector3(.32f,.14f,-.65f);a.localRotation=Quaternion.Euler(11,27,-3);a.localScale=new Vector3(.8f,1.3f,1.1f);
                var b=new GameObject("ActualNestedLocalB").transform;b.SetParent(a,false);b.localPosition=new Vector3(-.21f,.36f,.43f);b.localRotation=Quaternion.Euler(-8,14,9);b.localScale=new Vector3(1.2f,.9f,.7f);
                Matrix4x4 expected=Matrix4x4.TRS(a.localPosition,a.localRotation,a.localScale)*Matrix4x4.TRS(b.localPosition,b.localRotation,b.localScale);Need(Difference(RoaApocalypseVisuals.ImportedPartMatrix(b,visual),expected)==0,"Nested local chain order/scale differs");Matrix4x4 nested=RoaApocalypseVisuals.ImportedPartMatrix(b,visual);foreach(Vector3 position in positions){parent.transform.position=position;Need(RoaApocalypseVisuals.ImportedPartMatrix(b,visual)==nested,"Local frame changed with world translation");}
                b.localPosition+=Vector3.right*.001f;Need(Difference(RoaApocalypseVisuals.ImportedPartMatrix(b,visual),expected)>.00002f,"Actual changed nested local frame passed the unchanged tolerance");
                bool escaped=false;try{RoaApocalypseVisuals.ImportedPartMatrix(b,parent.transform.Find("MissingVisualRoot"));}catch(InvalidOperationException){escaped=true;}Need(escaped,"Missing declared visual root accepted");escaped=false;var foreign=new GameObject("ForeignVisualRoot");foreign.transform.SetParent(parent.transform,false);try{RoaApocalypseVisuals.ImportedPartMatrix(b,foreign.transform);}catch(InvalidOperationException){escaped=true;}Need(escaped,"Part outside declared visual frame accepted");
                var result=new JObject{{"schema","roa.actualImportedPartLocalFrameFixture.v284"},{"actualMappedPrefab",true},{"cases",cases},{"oldMaximumInverseWorldCancellation",oldMax},{"unchangedMatrixTolerance",.00002f},{"nestedChainAndTranslationInvariance",true},{"changedNestedFrameRejected",true},{"foreignRootRejected",true},{"sourcePoseMutated",false},{"nativeContactAccepted",false}};File.WriteAllText(output,result.ToString(Formatting.None)+"\n",new System.Text.UTF8Encoding(false));Object.DestroyImmediate(parent);parent=null;
                RoaUrbanNativeBearingGeometryProbe.Run();
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{if(parent!=null)Object.DestroyImmediate(parent);}
        }
    }
}
#endif