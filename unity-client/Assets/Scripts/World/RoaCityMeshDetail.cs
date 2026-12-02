using RealmOfAshes.Game;
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.World
{
    public static class RoaCityMeshDetail
    {
        // Only fixed, unbatched city models receive a real mesh LOD. Ground,
        // gates, lettering, colliders and small props keep their original data.
        public static IEnumerator Install(Scene scene, Action<int> completed)
        {
            int count = 0, scanned = 0;
            foreach (Transform root in RoaCityRenderBatches.FixedRoots(scene))
            {
            if(root==null)continue;
            foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>())
            {
                if(++scanned%32==0)yield return null;
                if(renderer==null)continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy || filter == null || filter.sharedMesh == null || renderer.isPartOfStaticBatch
                    || renderer.additionalVertexStreams != null
                    || RoaCityRenderBatches.Eligible(renderer)) continue;
                bool cutaway=false;
                foreach(Material material in renderer.sharedMaterials)
                    if(material!=null && material.name.IndexOf("(roof cutaway)",StringComparison.Ordinal)>=0){cutaway=true;break;}
                if(cutaway)continue;
                bool movable = false;
                for (Transform node = renderer.transform; node != null; node = node.parent)
                {
                    string name = node.name.ToLowerInvariant();
                    if (node.GetComponent<RoaAuthoredWalkFloor>() != null || node.GetComponent<LODGroup>() != null
                        || node.GetComponent<Animator>() != null || node.GetComponent<Animation>() != null
                        || name.Contains("gate") || name.Contains("door") || name.Contains("plot")
                        || name.Contains("wire") || name.Contains("cable") || name.Contains("floor")
                        || name.Contains("ground") || name.Contains("road") || name.Contains("sidewalk")
                        || name.Contains("pavement") || name.Contains("foundation") || name.Contains("apron")
                        || name.Contains("curb") || name.Contains("stair") || name.Contains("wall")
                        || name.Contains("roof")) { movable = true; break; }
                }
                if (movable) continue;
                Mesh far = RoaMeshDetailCatalog.Detail(filter.sharedMesh,true);
                if (far == filter.sharedMesh) continue;
                var child = new GameObject("Distant authored mesh",typeof(MeshFilter),typeof(MeshRenderer));
                child.layer = renderer.gameObject.layer; child.transform.SetParent(renderer.transform,false);
                child.GetComponent<MeshFilter>().sharedMesh = far;
                MeshRenderer low = child.GetComponent<MeshRenderer>(); low.sharedMaterials = renderer.sharedMaterials;
                low.shadowCastingMode = renderer.shadowCastingMode; low.receiveShadows = renderer.receiveShadows;
                low.lightProbeUsage = renderer.lightProbeUsage; low.reflectionProbeUsage = renderer.reflectionProbeUsage;
                low.renderingLayerMask=renderer.renderingLayerMask;low.lightmapIndex=renderer.lightmapIndex;low.lightmapScaleOffset=renderer.lightmapScaleOffset;
                low.sortingLayerID=renderer.sortingLayerID;low.sortingOrder=renderer.sortingOrder;
                var group = renderer.gameObject.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.16f,new Renderer[] { renderer }), new LOD(0f,new Renderer[] { low }) });
                group.RecalculateBounds(); count++;
            }
            }
            completed(count);
        }
    }
}
