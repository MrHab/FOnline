#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaVredefortBackdropBaker
    {
        sealed class EffectInput {public MeshRenderer renderer;public Mesh mesh;public bool enabled;}
        static EffectInput[] PreserveEffects(out Scene details)
        {
            details=EditorSceneManager.OpenScene(RoaWorldMapSceneSplitBaker.DetailPath,OpenSceneMode.Additive);
            string archivePath=Folder+"/EffectSources.asset";var archive=AssetDatabase.LoadAssetAtPath<RoaWorldExteriorEffectSources>(archivePath);
            var rows=details.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.GetComponent<MeshFilter>()?.sharedMesh!=null).OrderBy(r=>PathOf(r.transform,null),StringComparer.Ordinal).ToArray();
            if(archive==null)
            {
                archive=ScriptableObject.CreateInstance<RoaWorldExteriorEffectSources>();archive.Paths=rows.Select(r=>PathOf(r.transform,null)).ToArray();archive.Meshes=rows.Select(r=>r.GetComponent<MeshFilter>().sharedMesh).ToArray();archive.Enabled=rows.Select(r=>r.enabled).ToArray();
                Need(archive.Meshes.All(m=>!AssetDatabase.GetAssetPath(m).StartsWith(Folder+"/",StringComparison.Ordinal)),"Missing immutable effect sources");AssetDatabase.CreateAsset(archive,archivePath);AssetDatabase.SaveAssets();
            }
            Need(rows.Length==archive.Paths.Length&&rows.Select(r=>PathOf(r.transform,null)).SequenceEqual(archive.Paths),"Global detail source identities changed");
            return rows.Select((r,i)=>new EffectInput{renderer=r,mesh=archive.Meshes[i],enabled=archive.Enabled[i]}).ToArray();
        }
        static int ClipEffects(EffectInput[] sources,Scene details,RoaUnityGlobalMapScene map,Landscape land)
        {
            int clipped=0;
            foreach(var input in sources)
            {
                var renderer=input.renderer;var bounds=input.mesh.bounds;var points=new List<Vector3>();
                for(int ix=0;ix<2;ix++)for(int iy=0;iy<2;iy++)for(int iz=0;iz<2;iz++)points.Add(map.transform.InverseTransformPoint(renderer.transform.TransformPoint(new Vector3(ix==0?bounds.min.x:bounds.max.x,iy==0?bounds.min.y:bounds.max.y,iz==0?bounds.min.z:bounds.max.z))));
                int x0=Mathf.FloorToInt((points.Min(p=>p.x)*10+190)/20),x1=Mathf.FloorToInt((points.Max(p=>p.x)*10+190)/20);
                int y0=Mathf.FloorToInt((150-points.Max(p=>p.z)*10)/20),y1=Mathf.FloorToInt((150-points.Min(p=>p.z)*10)/20);
                Need((long)(x1-x0+1)*(y1-y0+1)<20000,"Unbounded deferred effect extent");var outside=new List<Rect>();
                for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)if(!land.cells.Contains((x,y)))outside.Add(Rect.MinMaxRect((x*20-190)*.1f,(150-(y+1)*20)*.1f,((x+1)*20-190)*.1f,(150-y*20)*.1f));
                var mesh=RoaWorldSurfaceMeshClip.Subtract(input.mesh,renderer.transform,map.transform,outside.ToArray());
                renderer.GetComponent<MeshFilter>().sharedMesh=SaveMesh(mesh,"Prepared-only deferred effect "+clipped);renderer.enabled=input.enabled&&mesh.triangles.Length>0;clipped++;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);PrefabUtility.RecordPrefabInstancePropertyModifications(renderer.GetComponent<MeshFilter>());
            }
            EditorSceneManager.MarkSceneDirty(details);Need(EditorSceneManager.SaveScene(details,RoaWorldMapSceneSplitBaker.DetailPath),"Cannot save clipped deferred effects");return clipped;
        }
    }
}
#endif
