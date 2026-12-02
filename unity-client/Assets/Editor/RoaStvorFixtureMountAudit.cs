#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only measurement of real saved fixture lenses and supporting triangles.</summary>
    public static partial class RoaStvorFixtureMountAudit
    {
        const string Report="D:/FOnline-work-runtime/stvor-infrastructure/fixture-mount-audit.json";
        internal sealed class Shape { public Vector3[] vertices; public int[] indices; }
        internal sealed class Hit { public MeshFilter filter; public Vector3 point,normal,a,b,c; public float distance=float.PositiveInfinity; public int triangle; }
        internal static readonly Dictionary<Mesh,Shape> cache=new Dictionary<Mesh,Shape>();
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static string PathOf(Transform t,Transform root){var names=new List<string>();while(t!=null&&t!=root){names.Add(t.name);t=t.parent;}names.Reverse();return string.Join("/",names);}
        internal static Shape Read(Mesh mesh)
        {
            if(cache.TryGetValue(mesh,out var saved))return saved;
            using(var data=MeshUtility.AcquireReadOnlyMeshData(mesh))
            using(var vertices=new NativeArray<Vector3>(data[0].vertexCount,Allocator.Temp))
            {
                data[0].GetVertices(vertices);var indices=new List<int>();
                for(int s=0;s<data[0].subMeshCount;s++)
                {
                    var sub=data[0].GetSubMesh(s);if(sub.topology!=MeshTopology.Triangles)continue;
                    for(int i=0;i<sub.indexCount;i++){int at=sub.indexStart+i;indices.Add((mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex);}
                }
                saved=new Shape{vertices=vertices.ToArray(),indices=indices.ToArray()};cache.Add(mesh,saved);return saved;
            }
        }
        // Closest point on an actual triangle, including edge and vertex regions.
        static Vector3 Closest(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;float d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);if(d1<=0&&d2<=0)return a;
            var bp=p-b;float d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);if(d3>=0&&d4<=d3)return b;
            float vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return a+ab*(d1/(d1-d3));
            var cp=p-c;float d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);if(d6>=0&&d5<=d6)return c;
            float vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return a+ac*(d2/(d2-d6));
            float va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return b+(c-b)*((d4-d3)/((d4-d3)+(d5-d6)));
            float inv=1/(va+vb+vc);return a+ab*(vb*inv)+ac*(vc*inv);
        }
        internal static Hit Nearest(Vector3 p,IEnumerable<MeshFilter> filters,Func<MeshFilter,Vector3,Vector3,bool> accept=null)
        {
            var hit=new Hit();foreach(var filter in filters)
            {
                var mesh=filter.sharedMesh;if(mesh==null)continue;var data=Read(mesh);var world=World(filter);
                for(int i=0;i<data.indices.Length;i+=3)
                {
                    Vector3 a=world[data.indices[i]],b=world[data.indices[i+1]],c=world[data.indices[i+2]],normal=Vector3.Cross(b-a,c-a).normalized;
                    if(normal.sqrMagnitude<.5f||accept!=null&&!accept(filter,(a+b+c)/3,normal))continue;
                    Vector3 q=Closest(p,a,b,c);float distance=Vector3.Distance(p,q);if(distance>=hit.distance)continue;
                    hit=new Hit{filter=filter,point=q,normal=normal,distance=distance,a=a,b=b,c=c,triangle=i/3};
                }
            }
            return hit;
        }
        internal static JObject HitRow(Hit h,Transform root)=>h.filter==null?null:new JObject{{"mesh",AssetDatabase.GetAssetPath(h.filter.sharedMesh)},{"meshName",h.filter.sharedMesh.name},{"renderer",PathOf(h.filter.transform,root)},{"triangle",h.triangle},{"point",V(h.point)},{"normal",V(h.normal)},{"distance",h.distance},{"triangleWorld",new JArray(V(h.a),V(h.b),V(h.c))}};
        [MenuItem("Realm of Ashes/Stvor/Audit fixture mounts (read only)")]
        public static void RunMenu()
        {
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Audit requires edit mode");
                var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if(location==null||!location.gameObject.scene.path.EndsWith("/sluiceCity.unity",StringComparison.Ordinal)||location.gameObject.scene.isDirty)throw new InvalidOperationException("Open the clean saved Stvor scene for this read-only audit");
                cache.Clear();worldCache.Clear();var circuit=location.GetComponentInChildren<RoaStvorInfrastructureLighting>(true);if(circuit==null)throw new InvalidOperationException("Missing infrastructure circuit");
                var state=new SerializedObject(circuit);var fixtures=state.FindProperty("fixtures");var lenses=state.FindProperty("bulbs");if(fixtures.arraySize!=40||lenses.arraySize!=40)throw new InvalidOperationException("Expected 40 saved fixture/lens pairs");
                var allLenses=new HashSet<Renderer>();for(int i=0;i<lenses.arraySize;i++)allLenses.Add(lenses.GetArrayElementAtIndex(i).objectReferenceValue as Renderer);
                var records=new JArray();int detached=0;
                for(int i=0;i<fixtures.arraySize;i++)
                {
                    var light=fixtures.GetArrayElementAtIndex(i).objectReferenceValue as Light;var lens=lenses.GetArrayElementAtIndex(i).objectReferenceValue as Renderer;if(light==null||lens==null)throw new InvalidOperationException("Unbound fixture/lens pair "+i);
                    var marker=light.GetComponentInParent<KromkaPlacedObjectAuthoring>();if(marker==null||lens.GetComponentInParent<KromkaPlacedObjectAuthoring>()!=marker)throw new InvalidOperationException("Light/lens parents differ "+i);
                    var root=marker.transform;var supports=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f!=null&&f.sharedMesh!=null&&f.gameObject.activeInHierarchy&&f.GetComponent<Renderer>() is Renderer r&&r.enabled&&!allLenses.Contains(r)).ToArray();
                    var center=lens.bounds.center;var nearest=Nearest(center,supports);if(nearest.filter==null)throw new InvalidOperationException("Fixture has no real support mesh "+marker.StableObjectId);
                    var lensFilter=lens.GetComponent<MeshFilter>();var lensGeometry=Read(lensFilter.sharedMesh);float surfaceGap=float.PositiveInfinity;
                    foreach(var v in lensGeometry.vertices){var h=Nearest(lensFilter.transform.TransformPoint(v),supports);surfaceGap=Mathf.Min(surfaceGap,h.distance);}
                    bool native=marker.StableObjectId.StartsWith("stvor_infra_lamp_",StringComparison.Ordinal),tower=marker.StableObjectId.StartsWith("gate_tower_",StringComparison.Ordinal);
                    Hit anchor;
                    if(native)
                    {
                        var pole=supports.Where(f=>!AssetDatabase.GetAssetPath(f.sharedMesh).Contains("StvorInfrastructure")).ToArray();
                        anchor=Nearest(center,pole,(f,p,n)=>n.y<-.3f&&f.transform.InverseTransformPoint(p).y>f.sharedMesh.bounds.min.y+f.sharedMesh.bounds.size.y*.75f);
                    }
                    else if(tower)anchor=Nearest(center,supports.Where(f=>f.name=="GuardCanopy"),(f,p,n)=>n.y<-.5f);
                    else anchor=Nearest(center,supports,(f,p,n)=>Mathf.Abs(n.y)<.25f);
                    if(anchor.filter==null)throw new InvalidOperationException("No measurable mounting face for "+marker.StableObjectId);
                    // Lens thickness along this measured face normal. Imported models are untouched.
                    float lensRadius=lensGeometry.vertices.Max(v=>Mathf.Abs(Vector3.Dot(lensFilter.transform.TransformPoint(v)-center,anchor.normal)));
                    var proposedLens=anchor.point+anchor.normal*(lensRadius+.002f);var proposedLight=proposedLens+anchor.normal*(lensRadius+.03f);
                    if(surfaceGap>.015f)detached++;
                    var record=new JObject{{"id",marker.StableObjectId},{"kind",native?"native-streetlamp":tower?"guard-tower":"cabin"},{"lightWorld",V(light.transform.position)},{"lensWorld",V(center)},{"lensMinimumVertexSurfaceGap",surfaceGap},{"nearestSupport",HitRow(nearest,root)},{"mountFace",HitRow(anchor,root)},{"proposedLensWorld",V(proposedLens)},{"proposedLensLocal",V(root.InverseTransformPoint(proposedLens))},{"proposedLightWorld",V(proposedLight)},{"proposedLightLocal",V(root.InverseTransformPoint(proposedLight))},{"lensSupportRadius",lensRadius},{"visibleMountRequired",!native},{"supportMeshes",new JArray(supports.Select(f=>new JObject{{"path",PathOf(f.transform,root)},{"asset",AssetDatabase.GetAssetPath(f.sharedMesh)},{"vertices",Read(f.sharedMesh).vertices.Length},{"triangles",Read(f.sharedMesh).indices.Length/3},{"worldBoundsMin",V(f.GetComponent<Renderer>().bounds.min)},{"worldBoundsMax",V(f.GetComponent<Renderer>().bounds.max)}}))}};
                    if(native)
                    {
                        var pole=supports.Where(f=>!AssetDatabase.GetAssetPath(f.sharedMesh).Contains("StvorInfrastructure")).ToArray();record["currentPoleVolumes"]=PoleVolumes(location,marker,pole,Vector3.zero);
                        if(marker.StableObjectId=="stvor_infra_lamp_11"||marker.StableObjectId=="stvor_infra_lamp_16")
                        {
                            var candidate=marker.StableObjectId=="stvor_infra_lamp_11"?new Vector3(15.5f,0,67):new Vector3(-72.5f,0,-16.5f);var ground=location.GroundRenderer.GetComponent<MeshFilter>();var point=ground.transform.InverseTransformPoint(candidate);var surface=new RoaMeshSurfaceHeight(ground.sharedMesh);if(!surface.TryHeight(point.x,point.z,out float height))throw new InvalidOperationException("No saved ground at candidate pole");candidate.y=ground.transform.TransformPoint(new Vector3(point.x,height,point.z)).y;record["proposedPolePosition"]=V(candidate);record["proposedPoleVolumes"]=PoleVolumes(location,marker,pole,candidate-root.position);
                        }
                    }
                    records.Add(record);
                }
                File.WriteAllText(Report,new JObject{{"status","MEASURED_NOT_ACCEPTED"},{"readOnly",true},{"scenePath",location.gameObject.scene.path},{"fixtureCount",records.Count},{"detachedLensCount",detached},{"fixtures",records}}.ToString());
                Debug.Log("[STVOR FIXTURE MOUNTS] MEASURED: "+records.Count+" fixtures; detached lenses "+detached);
            }
            catch(Exception e){File.WriteAllText(Report,new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);}
        }
    }
}
#endif