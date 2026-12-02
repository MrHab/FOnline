// Compare the production adaptive overview against the
// exact indexed playable terrain, without saving or publishing Unity assets.
using System;
using System.IO;
using Newtonsoft.Json;
using RealmOfAshes.World;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSurfacePatchLodProbe
    {
        public static void Run()
        {
            try{Audit();if(Application.isBatchMode)UnityEditor.EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)UnityEditor.EditorApplication.Exit(1);else throw;}
        }
        private static void Audit()
        {
            string zone=Environment.GetEnvironmentVariable("ROA_PATCH_LOD_ZONE")??"z_16_04";
            string output=Environment.GetEnvironmentVariable("ROA_PATCH_LOD_REPORT")
                ??"D:/FOnline-work-runtime/world-map-sync/"+zone+"-adaptive-lod-actual-v425.json";
            var p=RoaSectorSurface.Find(zone);
            if(p?.surfacePatches==null||p.surfacePatches.Length==0)
                throw new InvalidOperationException("No indexed patch candidate "+zone);
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            Mesh full=RoaSurfaceCellPatches.BuildOverview(p,relief,p.surfacePatches);
            var source=new RoaMeshSurfaceHeight(full);
            object[] lods=new object[2];
            for(int pass=0;pass<2;pass++)
            {
                int segments=pass==0?32:16;
                Mesh lod=RoaWorldSurfaceGround.Build(p,relief,segments);
                var sampler=new RoaMeshSurfaceHeight(lod);
                int tested=0,holes=0;float maxPatch=0,maxShared=0;
                foreach(var cell in p.surfacePatches)
                foreach(var v in cell.vertices)
                {
                    if(!source.TryHeight(v.x,v.z,out float expected)||
                       !sampler.TryHeight(v.x,v.z,out float actual)){holes++;continue;}
                    maxPatch=Mathf.Max(maxPatch,Mathf.Abs(actual-expected));tested++;
                }
                int n=p.terrainSegments==256?256:128;
                for(int i=0;i<=n;i++)for(int edge=0;edge<4;edge++)
                {
                    float x=edge==0?-p.width/2:edge==1?p.width/2:(i/(float)n-.5f)*p.width;
                    float z=edge==2?-p.depth/2:edge==3?p.depth/2:(i/(float)n-.5f)*p.depth;
                    if(!source.TryHeight(x,z,out float expected)||
                       !sampler.TryHeight(x,z,out float actual)){holes++;continue;}
                    maxShared=Mathf.Max(maxShared,Mathf.Abs(actual-expected));tested++;
                }
                double area=0;Vector3[] vtx=lod.vertices;int[] ids=lod.triangles;
                for(int i=0;i<ids.Length;i+=3){Vector3 a=vtx[ids[i]],b=vtx[ids[i+1]],c=vtx[ids[i+2]];
                    area+=Math.Abs((b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x))*.5;}
                double expectedArea=p.width*p.depth,areaDifference=area-expectedArea;
                lods[pass]=new {segments,vertices=lod.vertexCount,triangles=ids.Length/3,tested,holes,
                    maxPatch,maxShared,area,areaDifference};
                if(holes>0||maxPatch>.0015f||maxShared>.0015f||Math.Abs(areaDifference)>.2)
                    throw new InvalidOperationException("Adaptive overview mismatch "+zone+" "+segments+" "+JsonConvert.SerializeObject(lods[pass]));
                Object.DestroyImmediate(lod);
            }
            var report=new {schema="roa.adaptiveOverviewActual.v1",zoneId=zone,
                fullVertices=full.vertexCount,fullTriangles=full.triangles.Length/3,lods};
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.WriteAllText(output,JsonConvert.SerializeObject(report,Formatting.Indented));
            Debug.Log("[ADAPTIVE OVERVIEW] "+JsonConvert.SerializeObject(report));
            Object.DestroyImmediate(full);
        }
    }
}
