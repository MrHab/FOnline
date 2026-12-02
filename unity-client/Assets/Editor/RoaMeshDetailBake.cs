#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaMeshDetailBake
    {
        const string Output = "Assets/Resources/RealmOfAshes/MeshDetails.asset";
        public static void Run()
        {
            var sources = new HashSet<Mesh>();
            void Collect(GameObject prefab)
            {
                if (prefab == null) return;
                foreach (MeshFilter f in prefab.GetComponentsInChildren<MeshFilter>(true)) if (f.sharedMesh != null) sources.Add(f.sharedMesh);
                foreach (SkinnedMeshRenderer r in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (r.sharedMesh != null) sources.Add(r.sharedMesh);
            }
            var palette = Resources.Load<RoaApocalypseModels>(RoaApocalypseModels.ResourcePath);
            var serialized = new SerializedObject(palette); var property = serialized.GetIterator();
            while (property.Next(true)) if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue is GameObject go) Collect(go);
            foreach (string guid in AssetDatabase.FindAssets("t:Mesh",new[] { "Assets/Resources/RealmOfAshes/ArmorLayers" }))
                foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid))) if (asset is Mesh mesh) sources.Add(mesh);
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
            foreach (GameObject root in scene.GetRootGameObjects()) Collect(root);
            var catalog = AssetDatabase.LoadAssetAtPath<RoaMeshDetailCatalog>(Output);
            if (catalog == null) { catalog = ScriptableObject.CreateInstance<RoaMeshDetailCatalog>(); AssetDatabase.CreateAsset(catalog,Output); }
            var previous = new Dictionary<Mesh,Mesh>();var previousCrowd=new Dictionary<Mesh,Mesh>();
            foreach (var entry in catalog.Entries) if (entry.Source != null){previous[entry.Source] = entry.Far;previousCrowd[entry.Source]=entry.Crowd;}
            var entries = new List<RoaMeshDetailCatalog.Entry>(); long before = 0, after = 0;
            foreach (Mesh source in sources)
            {
                if (source.blendShapeCount != 0 || source.vertexCount < 150) continue;
                // Skinned imports here use four weights. Do not silently discard
                // any additional authored bone influence or unusual topology.
                bool supported = true; int originalIndices = 0;
                for (int s = 0; s < source.subMeshCount; s++)
                { if (source.GetTopology(s) != MeshTopology.Triangles) supported = false; originalIndices += (int)source.GetIndexCount(s); }
                if (!supported || originalIndices < 600) continue;
                Mesh generated = UnityEngine.Object.Instantiate(source);
                try
                {
                    MeshLodUtility.GenerateMeshLods(generated, 2);
                    int level = Math.Min(1, generated.GetLods(0).Length-1);
                    if (level < 1) continue;
                    var indices = new int[generated.subMeshCount][]; int total = 0;
                    for (int s = 0; s < indices.Length; s++) { indices[s] = generated.GetIndices(s,Math.Min(level,generated.GetLods(s).Length-1),true); total += indices[s].Length; }
                    if (total >= originalIndices * .8f || total <= 0) continue;
                    Mesh compact = Compact(generated,indices);
                    compact.name = source.name + "_Far";
                    if (previous.TryGetValue(source,out Mesh old) && old != null)
                    { EditorUtility.CopySerialized(compact,old); UnityEngine.Object.DestroyImmediate(compact); compact = old; }
                    else AssetDatabase.AddObjectToAsset(compact,catalog);
                    EditorUtility.SetDirty(compact); entries.Add(new RoaMeshDetailCatalog.Entry { Source = source, Far = compact,
                        Crowd=previousCrowd.TryGetValue(source,out Mesh crowd)?crowd:null });
                    before += originalIndices/3; after += total/3;
                }
                finally { UnityEngine.Object.DestroyImmediate(generated); }
            }
            entries.Sort((a,b)=>string.CompareOrdinal(AssetDatabase.GetAssetPath(a.Source)+a.Source.name,AssetDatabase.GetAssetPath(b.Source)+b.Source.name));
            catalog.Entries = entries.ToArray(); EditorUtility.SetDirty(catalog); AssetDatabase.SaveAssets();
            Debug.Log($"[MESH DETAIL] Generated {entries.Count} meshes: {before} -> {after} triangles; original positions, UVs, normals and skin weights retained.");
            BakeCrowdTier();
        }
        public static void BakeCrowdTier()
        {
            var catalog=AssetDatabase.LoadAssetAtPath<RoaMeshDetailCatalog>(Output);
            if(catalog==null)throw new InvalidOperationException("Existing mesh detail catalog missing");
            int approved=0,rejected=0;long before=0,after=0;float worst=1;
            foreach(var entry in catalog.Entries)
            {
                Mesh source=entry.Source;
                if(source==null||entry.Far==null||!source.isReadable||source.blendShapeCount>0||source.bindposes.Length==0)continue;
                Mesh generated=UnityEngine.Object.Instantiate(source),compact=null;
                try
                {
                    // Retain intermediate levels: the default generator can
                    // discard odd levels, leaving an unnecessarily large jump.
                    MeshLodUtility.GenerateMeshLods(generated,(MeshLodUtility.LodGenerationFlags)0,6);
                    long reference=0;for(int s=0;s<entry.Far.subMeshCount;s++)reference+=entry.Far.GetIndexCount(s);
                    long count=reference;float overlap=1;
                    for(int level=1;level<generated.GetLods(0).Length;level++)
                    {
                        var indices=new int[generated.subMeshCount][];long nextCount=0;
                        for(int s=0;s<indices.Length;s++)
                        {
                            int lod=Math.Min(level,generated.GetLods(s).Length-1);
                            indices[s]=generated.GetIndices(s,lod,true);nextCount+=indices[s].Length;
                        }
                        if(nextCount<=0||nextCount>=reference*.9||nextCount>=count)continue;
                        Mesh next=Compact(generated,indices);float score=SilhouetteOverlap(entry.Far,next);
                        if(score<.965f){UnityEngine.Object.DestroyImmediate(next);continue;}
                        if(compact!=null)UnityEngine.Object.DestroyImmediate(compact);
                        compact=next;count=nextCount;overlap=score;
                    }
                    if(compact==null){rejected++;continue;}
                    compact.name=source.name+"_Crowd";
                    if(entry.Crowd!=null){EditorUtility.CopySerialized(compact,entry.Crowd);UnityEngine.Object.DestroyImmediate(compact);compact=null;}
                    else{entry.Crowd=compact;AssetDatabase.AddObjectToAsset(compact,catalog);compact=null;}
                    EditorUtility.SetDirty(entry.Crowd);approved++;before+=reference/3;after+=count/3;worst=Mathf.Min(worst,overlap);
                    Debug.Log($"[CROWD MESH ITEM] {source.name}: {reference/3} -> {count/3}; IoU {overlap:F4}");
                }
                finally{UnityEngine.Object.DestroyImmediate(generated);if(compact!=null)UnityEngine.Object.DestroyImmediate(compact);}
            }
            EditorUtility.SetDirty(catalog);AssetDatabase.SaveAssets();
            Debug.Log($"[CROWD MESH] PASS: {approved} approved, {rejected} rejected; {before} -> {after} triangles; minimum 8-view bind-pose silhouette IoU {worst:F4}");
        }
        static float SilhouetteOverlap(Mesh reference,Mesh candidate)
        {
            float minimum=1;Vector3 center=reference.bounds.center;float scale=96/Mathf.Max(.001f,reference.bounds.size.magnitude);
            for(int view=0;view<8;view++)
            {
                Quaternion rotation=Quaternion.Euler(45,view*45,0);
                bool[] a=Silhouette(reference,center,scale,rotation),b=Silhouette(candidate,center,scale,rotation);
                int intersection=0,union=0;for(int i=0;i<a.Length;i++){if(a[i]&&b[i])intersection++;if(a[i]||b[i])union++;}
                if(union>0)minimum=Mathf.Min(minimum,intersection/(float)union);
            }
            return minimum;
        }
        static float Edge(Vector2 a,Vector2 b,Vector2 p)=>(p.x-a.x)*(b.y-a.y)-(p.y-a.y)*(b.x-a.x);
        static bool[] Silhouette(Mesh mesh,Vector3 center,float scale,Quaternion rotation)
        {
            const int size=128;var mask=new bool[size*size];Vector3[] vertices=mesh.vertices;var points=new Vector2[vertices.Length];
            for(int i=0;i<vertices.Length;i++){Vector3 p=rotation*(vertices[i]-center);points[i]=new Vector2(p.x*scale+64,p.y*scale+64);}
            int[] triangles=mesh.triangles;
            for(int i=0;i<triangles.Length;i+=3)
            {
                Vector2 a=points[triangles[i]],b=points[triangles[i+1]],c=points[triangles[i+2]];float area=Edge(a,b,c);
                if(Mathf.Abs(area)<.00001f)continue;
                int x0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x,Mathf.Min(b.x,c.x))),0,size-1),x1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x,Mathf.Max(b.x,c.x))),0,size-1);
                int y0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y,Mathf.Min(b.y,c.y))),0,size-1),y1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y,Mathf.Max(b.y,c.y))),0,size-1);
                for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
                {
                    var p=new Vector2(x+.5f,y+.5f);float e0=Edge(a,b,p),e1=Edge(b,c,p),e2=Edge(c,a,p);
                    if(area>0?e0>=0&&e1>=0&&e2>=0:e0<=0&&e1<=0&&e2<=0)mask[y*size+x]=true;
                }
            }
            return mask;
        }
        static Mesh Compact(Mesh source, int[][] indices)
        {
            var map = new Dictionary<int,int>(); var order = new List<int>();
            foreach (int[] sub in indices) for (int i = 0; i < sub.Length; i++)
            { int old = sub[i]; if (!map.TryGetValue(old,out int next)) { next=order.Count; map.Add(old,next); order.Add(old); } sub[i]=next; }
            T[] Select<T>(T[] values) { if (values.Length == 0) return Array.Empty<T>(); var result = new T[order.Count]; for (int i=0;i<result.Length;i++) result[i]=values[order[i]]; return result; }
            var mesh = new Mesh { indexFormat = order.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.vertices=Select(source.vertices); mesh.normals=Select(source.normals); mesh.tangents=Select(source.tangents); mesh.colors32=Select(source.colors32);
            var uv = new List<Vector4>();
            for(int c=0;c<8;c++)
            {
                source.GetUVs(c,uv); if(uv.Count==0)continue;
                int dimension=source.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0+c);
                if(dimension==2){var next=new List<Vector2>(order.Count);foreach(int index in order)next.Add(uv[index]);mesh.SetUVs(c,next);}
                else if(dimension==3){var next=new List<Vector3>(order.Count);foreach(int index in order)next.Add(uv[index]);mesh.SetUVs(c,next);}
                else{var next=new List<Vector4>(order.Count);foreach(int index in order)next.Add(uv[index]);mesh.SetUVs(c,next);}
            }
            mesh.bindposes=source.bindposes;
            using(var counts=source.GetBonesPerVertex()) using(var weights=source.GetAllBoneWeights())
            {
                if(counts.Length>0)
                {
                    int[] offsets=new int[counts.Length];int offset=0;for(int i=0;i<counts.Length;i++){offsets[i]=offset;offset+=counts[i];}
                    int total=0;foreach(int index in order)total+=counts[index];
                    var nextCounts=new Unity.Collections.NativeArray<byte>(order.Count,Unity.Collections.Allocator.Temp);
                    var nextWeights=new Unity.Collections.NativeArray<BoneWeight1>(total,Unity.Collections.Allocator.Temp);
                    try { int at=0;for(int i=0;i<order.Count;i++){int index=order[i];nextCounts[i]=counts[index];for(int j=0;j<counts[index];j++)nextWeights[at++]=weights[offsets[index]+j];}mesh.SetBoneWeights(nextCounts,nextWeights); }
                    finally { nextCounts.Dispose(); nextWeights.Dispose(); }
                }
            }
            mesh.subMeshCount=indices.Length;for(int s=0;s<indices.Length;s++)mesh.SetTriangles(indices[s],s,false);
            mesh.bounds=source.bounds;return mesh;
        }
    }
}
#endif
