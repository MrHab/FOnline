using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    // A newly authored ruin wall follows the saved room soil at its four feet.
    // Imported meshes and their transforms are never modified by this binder.
    public sealed class RoaRoomMasonryFooting : MonoBehaviour
    {
        public float Height = 1.5f;
        public static void Bind(string locationId, Renderer ground, List<Object> owned)
        {
            if (RoaRoomSurface.Find(locationId) == null) return;
            Material concrete=null;
            foreach (var footing in ground.transform.root.GetComponentsInChildren<RoaRoomMasonryFooting>(true))
            {
                var filter = footing.GetComponent<MeshFilter>();
                if (filter?.sharedMesh == null || filter.sharedMesh.vertexCount != 8)
                    throw new System.InvalidOperationException("Missing authored eight-corner ruin wall " + footing.name);
                Mesh mesh = Object.Instantiate(filter.sharedMesh);
                mesh.name = footing.name + "_GroundMatchedMasonry";
                Vector3[] points = mesh.vertices;
                float top=float.NegativeInfinity;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 bottom = footing.transform.TransformPoint(points[i]);
                    bottom.y = RoaRoomSurface.GroundHeightAt(bottom.x, bottom.z) - .05f - .06f;
                    points[i] = footing.transform.InverseTransformPoint(bottom);
                    top=Mathf.Max(top,bottom.y+footing.Height);
                }
                // The level cap keeps the rectangular collision exact above
                // ground; the extra lower part of the box stays buried.
                for(int i=0;i<4;i++){
                    Vector3 cap=footing.transform.TransformPoint(points[i]);cap.y=top;
                    points[i+4]=footing.transform.InverseTransformPoint(cap);
                }
                mesh.vertices = points; mesh.RecalculateNormals(); mesh.RecalculateBounds();
                filter.sharedMesh = mesh;
                var collider = footing.GetComponent<BoxCollider>();
                if(collider==null)throw new System.InvalidOperationException("Missing authored ruin box collision "+footing.name);
                collider.center=mesh.bounds.center;collider.size=mesh.bounds.size;
                owned.Add(mesh);
                if(concrete==null){
                    concrete=RoaGroundTextures.CreateMaterial("wet_concrete","RoomRuinedConcrete:"+locationId,Application.isMobilePlatform);
                    if(concrete==null)throw new System.InvalidOperationException("Ruined room concrete textures are missing "+locationId);
                    concrete.SetFloat("_MacroStrength",0);concrete.SetFloat("_DrySmoothness",.09f);
                    concrete.SetFloat("_NormalStrength",.55f);concrete.SetColor("_BaseColor",new Color(.86f,.85f,.79f,1));
                    owned.Add(concrete);
                }
                footing.GetComponent<MeshRenderer>().sharedMaterial=concrete;
            }
        }
    }
}
