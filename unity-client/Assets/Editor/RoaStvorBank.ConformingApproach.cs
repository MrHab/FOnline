#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        // Same authored paving clearance as the original WorldQuad. This is not
        // a bank/model lift: only the generated approach surface follows its soil.
        const float ApproachClearance=.018f;
        const string LegacyApproachFingerprint="f2e5001dbfdeb63ee8c275ed6d161380f3bff78ed04946f5c29573efdd1921af";
        const string SavedSoilFingerprint="e72ef73a1520439289c249ccb67fbf507408ed1f6a26199cfbabddc1be5bee4e";
        const string ApproachAsset="Assets/Art/Kromka/StvorBank/Geometry.asset";
        const string ApproachMeshKey="e75ab673537801c47b751e059c4357f4:-4533885082931566190";
        // Exact six local vertices from the independently observed native legacy
        // triangles 44/45. Retaining this finite source makes the focused updater
        // idempotent; an unrelated mesh edit is refused, not overwritten.
        static readonly Vector3[] LegacyRamp={
            new Vector3(-.8500003814697266f,-.13561925292015076f,-4.25f),
            new Vector3(-.8500003814697266f,0,-1.2000007629394531f),
            new Vector3(.8500003814697266f,0,-1.2000007629394531f),
            new Vector3(-.8500003814697266f,-.13561925292015076f,-4.25f),
            new Vector3(.8500003814697266f,0,-1.2000007629394531f),
            new Vector3(.8500003814697266f,-.03170117735862732f,-4.25f)};
        readonly struct ApproachPoint
        {
            public readonly double x,z,ramp,soil;
            public ApproachPoint(double x,double z,double ramp,double soil){this.x=x;this.z=z;this.ramp=ramp;this.soil=soil;}
            public static ApproachPoint Lerp(ApproachPoint a,ApproachPoint b,double t)=>new ApproachPoint(a.x+(b.x-a.x)*t,a.z+(b.z-a.z)*t,a.ramp+(b.ramp-a.ramp)*t,a.soil+(b.soil-a.soil)*t);
        }
        static double ApproachArea(Vector3 a,Vector3 b,Vector3 c)=>((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);
        static double ApproachPlane(Vector3 a,Vector3 b,Vector3 c,double x,double z)
        {
            double den=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);
            Need(Math.Abs(den)>1e-10,"Degenerate authored approach plane");
            double u=(((double)b.z-c.z)*(x-c.x)+((double)c.x-b.x)*(z-c.z))/den;
            double v=(((double)c.z-a.z)*(x-c.x)+((double)a.x-c.x)*(z-c.z))/den;
            return u*a.y+v*b.y+(1-u-v)*c.y;
        }
        static List<ApproachPoint> SplitApproach(List<ApproachPoint> input,bool rampSide)
        {
            var output=new List<ApproachPoint>(input.Count+2);var previous=input[input.Count-1];double pd=(previous.ramp-previous.soil)*(rampSide?1:-1);
            foreach(var current in input){double cd=(current.ramp-current.soil)*(rampSide?1:-1);if((pd>=0)!=(cd>=0))output.Add(ApproachPoint.Lerp(previous,current,pd/(pd-cd)));if(cd>=0)output.Add(current);previous=current;pd=cd;}
            return output;
        }
        // Returns only a small world-coordinate ramp triangle list. The existing
        // saved ground is borrowed once; its complete mesh is never persisted twice.
        internal static Vector3[] ConformingApproachTriangles(Mesh soil,Transform soilFrame,Vector3[] originalWorld,out JObject proof)
        {
            Need(soil!=null&&soilFrame!=null&&originalWorld.Length==6,"Exact saved soil and two original approach triangles required");
            var clip=new RoaStvorConformingPavement(soil,soilFrame);var result=new List<Vector3>();double expectedArea=0,coveredArea=0;int clippedTriangles=0;
            for(int offset=0;offset<6;offset+=3)
            {
                var a=originalWorld[offset];var b=originalWorld[offset+1];var c=originalWorld[offset+2];double authoredArea=Math.Abs(ApproachArea(a,b,c))*.5;Need(authoredArea>1e-7,"Nonempty original ramp footprint required");expectedArea+=authoredArea;
                var boundary=new[]{new Vector2(a.x,a.z),new Vector2(b.x,b.z),new Vector2(c.x,c.z)};double selectedArea=0;
                clip.Clip(boundary,ApproachClearance,(sa,sb,sc)=>{
                    double area=Math.Abs(ApproachArea(sa,sb,sc))*.5;if(area<1e-10)return;selectedArea+=area;clippedTriangles++;
                    var polygon=new[]{sa,sb,sc}.Select(p=>new ApproachPoint(p.x,p.z,ApproachPlane(a,b,c,p.x,p.z),p.y)).ToList();
                    var sides=polygon.All(p=>p.ramp>=p.soil)?new[]{true}:polygon.All(p=>p.ramp<=p.soil)?new[]{false}:new[]{true,false};
                    foreach(bool rampSide in sides)
                    {
                        var part=SplitApproach(polygon,rampSide);if(part.Count<3)continue;
                        Vector3 Position(ApproachPoint p){var value=new Vector3((float)p.x,(float)Math.Max(p.ramp,p.soil),(float)p.z);foreach(var corner in originalWorld)if(value.x.Equals(corner.x)&&value.z.Equals(corner.z)&&Math.Abs(value.y-corner.y)<.000002f)return corner;return value;}
                        for(int i=1;i+1<part.Count;i++){var p=Position(part[0]);var q=Position(part[i]);var r=Position(part[i+1]);if(Math.Abs(ApproachArea(p,q,r))<1e-10)continue;if(Vector3.Cross(q-p,r-p).y<0){var swap=q;q=r;r=swap;}result.Add(p);result.Add(q);result.Add(r);Need(result.Count<=12288,"Focused approach exceeded4096triangle bound");}
                    }
                });
                Need(Math.Abs(selectedArea-authoredArea)<=Math.Max(.00001,authoredArea*.00001),"Saved soil does not cover the exact original approach footprint once");coveredArea+=selectedArea;
            }
            Need(result.Count>=6,"Conforming approach unexpectedly empty");
            float front=originalWorld.Min(v=>v.z),back=originalWorld.Max(v=>v.z);float door=originalWorld.Where(v=>v.z==back).Max(v=>v.y);var sample=new RoaMeshSurfaceHeight(soil.vertices.Select(soilFrame.TransformPoint).ToArray(),soil.triangles);
            foreach(var p in result){Need(float.IsFinite(p.x)&&float.IsFinite(p.y)&&float.IsFinite(p.z),"Nonfinite conformed approach");Need(sample.TryHeight(p.x,p.z,out float h)&&p.y>=h+ApproachClearance-.00002f,"Conforming approach lost its authored ground clearance");if(p.z==front)Need(Math.Abs(p.y-h-ApproachClearance)<=.00002f,"Front edge must follow actual soil, not a raised straight chord");if(p.z==back)Need(Math.Abs(p.y-door)<=.00002f,"Existing door landing height changed");}
            proof=new JObject{["algorithm"]="exact-saved-soil-clip-and-piecewise-linear-upper-envelope-v1",["authoredClearanceMetres"]=ApproachClearance,["originalTriangles"]=2,["clippedSoilTriangles"]=clippedTriangles,["newRampTriangles"]=result.Count/3,["expectedFootprintArea"]=expectedArea,["coveredSoilArea"]=coveredArea,["sourceGroundDuplicatedAsOverview"]=false,["frontFollowsSavedSoil"]=true,["doorLevelPreserved"]=true,["nativeSaveReloadOrPixelsAccepted"]=false};return result.ToArray();
        }
        static string ApproachKey(Object value)=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long id)?guid+":"+id:null;
        static string ApproachHash(Mesh mesh)=>RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
        static string FoundationPrefixHash(Mesh mesh)
        {
            var v=mesh.vertices;var n=mesh.normals;var uv=mesh.uv;Need(v.Length>=132&&n.Length==v.Length&&uv.Length==v.Length,"Known foundation vertex channels required");
            using var stream=new MemoryStream(132*32);using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))for(int i=0;i<132;i++){writer.Write(v[i].x);writer.Write(v[i].y);writer.Write(v[i].z);writer.Write(n[i].x);writer.Write(n[i].y);writer.Write(n[i].z);writer.Write(uv[i].x);writer.Write(uv[i].y);}using var hash=SHA256.Create();return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
        }
        static Mesh ReplaceOnlyApproachRamp(Mesh current,Transform frame,Vector3[] worldRamp)
        {
            var positions=current.vertices;var normals=current.normals;var uv=current.uv;var ids=current.triangles;
            Need(current.subMeshCount==1&&positions.Length>=132&&normals.Length==positions.Length&&uv.Length==positions.Length&&ids.Length>=132,"Known approach foundation channels required");
            Need(Enumerable.Range(0,132).All(i=>ids[i]==i),"Existing44foundationtriangle index order changed");
            var v=positions.Take(132).ToList();var n=normals.Take(132).ToList();var u=uv.Take(132).ToList();var indices=ids.Take(132).ToList();
            for(int i=0;i<worldRamp.Length;i+=3){var a=worldRamp[i];var b=worldRamp[i+1];var c=worldRamp[i+2];var normal=frame.InverseTransformDirection(Vector3.Cross(b-a,c-a).normalized);foreach(var p in new[]{a,b,c}){var local=frame.InverseTransformPoint(p);indices.Add(v.Count);v.Add(local);n.Add(normal);u.Add(new Vector2(local.x,local.z));}}
            var result=new Mesh{name=current.name,indexFormat=v.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};result.SetVertices(v);result.SetNormals(n);result.SetUVs(0,u);result.SetTriangles(indices,0);result.RecalculateBounds();return result;
        }
        // Focused saved repair only. It neither regenerates the bank/interior nor
        // changes the bank root, renderer IDs, material, terrain, or authored JSON.
        [MenuItem("Realm of Ashes/Stvor/Conform saved bank approach only (save)")]
        public static void ConformSavedBankApproach()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating,"Idle editor required");var scene=SceneManager.GetActiveScene();Need(scene.path==CityScene&&!scene.isDirty,"Open clean saved Stvor; preserve other edits first");
            var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId=="stvor_bank_approach");
            var renderer=marker.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.enabled&&r.gameObject.activeInHierarchy);var filter=renderer.GetComponent<MeshFilter>();var target=filter!=null?filter.sharedMesh:null;var ground=location.GroundRenderer.GetComponent<MeshFilter>();
            Need(target!=null&&ApproachKey(target)==ApproachMeshKey&&AssetDatabase.GetAssetPath(target)==ApproachAsset&&!EditorUtility.IsDirty(target),"Exact clean persistent saved approach identity required");Need(ground!=null&&ground.sharedMesh!=null&&!EditorUtility.IsDirty(ground.sharedMesh)&&ApproachHash(ground.sharedMesh)==SavedSoilFingerprint,"Native-proved saved local ground changed; renew authority before another repair");
            int[] expectedFrame={1065353216,0,0,0,0,1065353216,0,0,0,0,1065353216,0,-1041891328,1053508846,1107755008,1065353216};var actualFrame=renderer.transform.localToWorldMatrix;Need(Enumerable.Range(0,16).All(i=>BitConverter.SingleToInt32Bits(actualFrame[i])==expectedFrame[i]),"Native-proved saved approach frame changed; preserve authored placement");
            Need(renderer.GetComponent<RoaAuthoredWalkFloor>()!=null,"Existing authored walk floor must remain on the same renderer");
            Need(FoundationPrefixHash(target)=="8c1660efacd7789171ec60465dee45fc886ffb59d4db4d0bb9a15d8e8cce9a6c","Native-proved44foundationtriangles changed; refusing focused repair");
            var oldBox=marker.GetComponentsInChildren<BoxCollider>(true).Single(c=>c.name=="Bank access ramp collision");var originalWorld=LegacyRamp.Select(renderer.transform.TransformPoint).ToArray();Mesh candidate=null;
            try
            {
                var ramp=ConformingApproachTriangles(ground.sharedMesh,ground.transform,originalWorld,out var proof);candidate=ReplaceOnlyApproachRamp(target,renderer.transform,ramp);string before=ApproachHash(target),after=ApproachHash(candidate);Need(before==LegacyApproachFingerprint||before==after,"Saved approach has unrelated authored changes; refusing overwrite");
                bool geometryChanged=before!=after;var collider=renderer.GetComponent<MeshCollider>();bool colliderCurrent=collider!=null&&collider.enabled&&!collider.isTrigger&&!collider.convex&&ReferenceEquals(collider.sharedMesh,target)&&ReferenceEquals(collider.sharedMaterial,oldBox.sharedMaterial)&&!oldBox.enabled;
                if(geometryChanged){EditorUtility.CopySerialized(candidate,target);EditorUtility.SetDirty(target);}
                if(geometryChanged||!colliderCurrent){if(collider==null)collider=renderer.gameObject.AddComponent<MeshCollider>();collider.sharedMaterial=oldBox.sharedMaterial;collider.convex=false;collider.isTrigger=false;collider.sharedMesh=null;collider.sharedMesh=target;collider.enabled=true;oldBox.enabled=false;}
                renderer.GetComponent<RoaAuthoredWalkFloor>().Invalidate();Need(ReferenceEquals(collider.sharedMesh,filter.sharedMesh)&&!oldBox.enabled,"Visual and collision mesh must share exact persistent native geometry");
                if(geometryChanged||!colliderCurrent){AssetDatabase.SaveAssetIfDirty(target);EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Cannot save focused approach scene");}
                string folder="Logs/game-quality-goal/bank-approach-conformance-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(folder);proof["targetMesh"]=ApproachKey(target);proof["beforeFingerprint"]=before;proof["afterFingerprint"]=ApproachHash(target);proof["geometryChanged"]=geometryChanged;proof["idempotentNoWrite"]=!geometryChanged&&colliderCurrent;proof["original44FoundationTrianglesRetained"]=true;proof["sameVisualAndColliderMesh"]=true;proof["legacyAveragedRampBoxDisabled"]=true;proof["writes"]=new JArray(ApproachAsset,CityScene);File.WriteAllText(folder+"/report.json",proof.ToString()+"\n");
            }
            finally{if(candidate!=null)Object.DestroyImmediate(candidate);}
        }
    }
}
#endif
