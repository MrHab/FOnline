#if UNITY_EDITOR
using System;
using RealmOfAshes.Game;
using UnityEngine;
using UnityEngine.UI;
namespace RealmOfAshes.EditorTools
{
    public static class RoaMeshDetailProbe
    {
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        public static void Run()
        {
            var catalog=Resources.Load<RoaMeshDetailCatalog>(RoaMeshDetailCatalog.ResourcePath);
            Need(catalog!=null && catalog.Entries.Length>0,"No generated mesh details");
            int skinned=0;
            foreach(var entry in catalog.Entries)
            {
                Need(entry.Source!=null && entry.Far!=null,"Missing LOD asset");
                Need(entry.Source.subMeshCount==entry.Far.subMeshCount,"LOD changed material slots");
                Need(entry.Source.bounds==entry.Far.bounds,"LOD changed authored extents");
                Need(RoaMeshDetailCatalog.Detail(entry.Far,false)==entry.Source,"LOD cannot restore the original mesh");
                Need(entry.Source.bindposes.Length==entry.Far.bindposes.Length,"LOD changed the skin skeleton");
                if(entry.Source.bindposes.Length>0)
                {
                    using(var counts=entry.Far.GetBonesPerVertex())using(var weights=entry.Far.GetAllBoneWeights())
                    { Need(counts.Length==entry.Far.vertexCount,"Skin weights missing from compacted LOD");int at=0;for(int i=0;i<counts.Length;i++){float sum=0;for(int j=0;j<counts[i];j++)sum+=weights[at++].weight;Need(Mathf.Abs(sum-1)<.002f,"LOD skin weights no longer normalized");} }
                    skinned++;
                }
            }
            Need(skinned>=2,"No native male/female mesh LODs generated");
            var host=new GameObject("Shared plate mesh probe",typeof(RectTransform),typeof(Canvas));
            try
            {
                var root=(RectTransform)host.transform;root.sizeDelta=new Vector2(800,450);
                var plate=new GameObject("Plate",typeof(RectTransform));plate.transform.SetParent(root,false);
                var image=new GameObject("Fill",typeof(RectTransform),typeof(Image));image.transform.SetParent(plate.transform,false);
                var rect=(RectTransform)image.transform;rect.anchorMin=rect.anchorMax=Vector2.zero;rect.pivot=Vector2.zero;rect.sizeDelta=new Vector2(100,10);
                var graphic=image.GetComponent<Image>();graphic.color=new Color(.8f,.2f,.1f,1);
                var graphics=new RoaNameplateGraphics(root);var shapes=graphics.Capture(plate,(RectTransform)plate.transform,graphic);
                Need(shapes.Length==1 && shapes[0].Vertices.Length==4 && shapes[0].Indices.Length==6 && !graphic.enabled,"Per-actor health image did not move into shared geometry");
                graphics.Begin();graphics.Draw(shapes,new Vector2(20,30),.75f,.5f);graphics.Draw(shapes,new Vector2(40,60),1,1);graphics.End();
                Need(shapes[0].Batch.TriangleVertices==12,"Two actors did not share one UI mesh");
                var update=typeof(RoaNameplateBatchGraphic).GetMethod("UpdateGeometry",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                update.Invoke(shapes[0].Batch,null);
                var meshField=typeof(RoaNameplateBatchGraphic).GetField("_mesh",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                var direct=(Mesh)meshField.GetValue(shapes[0].Batch);
                Need(direct.vertexCount==8 && direct.triangles.Length==12,"Direct UI mesh changed quad topology");
                var positions=direct.vertices;
                Need(Mathf.Abs(positions[2].x-positions[0].x-50)<.01f,"Direct UI mesh lost the health fraction");
                graphics.Begin();graphics.Draw(shapes,new Vector2(30,30),.75f,.5f);graphics.Draw(shapes,new Vector2(40,60),1,1);graphics.End();
                update.Invoke(shapes[0].Batch,null);
                Need(ReferenceEquals(meshField.GetValue(shapes[0].Batch),direct) && Mathf.Abs(direct.vertices[0].x-positions[0].x-10)<.01f,
                    "Position-only UI movement recreated the mesh or failed to move its vertices");
                using(var helper=new UnityEngine.UI.VertexHelper())
                {
                    typeof(RoaNameplateBatchGraphic).GetMethod("OnPopulateMesh",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,
                        null,new[]{typeof(UnityEngine.UI.VertexHelper)},null)
                        .Invoke(shapes[0].Batch,new object[]{helper});
                    var vertices=new System.Collections.Generic.List<UnityEngine.UIVertex>();helper.GetUIVertexStream(vertices);
                    float min=float.MaxValue,max=float.MinValue;
                    for(int i=0;i<6;i++){min=Mathf.Min(min,vertices[i].position.x);max=Mathf.Max(max,vertices[i].position.x);Need(vertices[i].color.a==191,"Per-actor alpha was lost in shared UI geometry");}
                    Need(Mathf.Abs(max-min-50)<.01f,"Shared health fill did not follow HP fraction");
                }
                graphics.Begin();graphics.End();update.Invoke(shapes[0].Batch,null);
                Need(shapes[0].Batch.TriangleVertices==0 && direct.vertexCount==0,"Hidden actors left stale health bars");
            }
            finally{UnityEngine.Object.DestroyImmediate(host);}
            Debug.Log($"[MESH AND LABEL DETAIL] PASS: {catalog.Entries.Length} mesh variants, {skinned} skins; bounds/material slots/normalized weights/restoration; shared and cleared health geometry.");
        }
    }
}
#endif
