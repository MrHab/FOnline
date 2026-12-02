using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Walkable civic architecture, built in metres without resizing imported models.</summary>
    public static class RoaStvorCivicGeometry
    {
        public static Font SignFont;
        public static Material SignMaterial;
        public static void WarehouseSign(GameObject holder, Material metal, Material plaster, Action<Object> save)
        {
            var builder = new Builder(holder.transform, save);
            // Use actual masonry faces, not the prefab's aggregate bounds
            // (which also include disconnected plants and alternate LODs).
            var faces = new List<(float z, float area, Vector3 a, Vector3 b, Vector3 c)>();
            foreach (var filter in holder.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh=filter.sharedMesh;if(mesh==null)continue;
                var vertices=mesh.vertices;var indices=mesh.triangles;
                for(int i=0;i<indices.Length;i+=3)
                {
                    Vector3 a=holder.transform.InverseTransformPoint(filter.transform.TransformPoint(vertices[indices[i]]));
                    Vector3 b=holder.transform.InverseTransformPoint(filter.transform.TransformPoint(vertices[indices[i+1]]));
                    Vector3 c=holder.transform.InverseTransformPoint(filter.transform.TransformPoint(vertices[indices[i+2]]));
                    Vector3 normal=Vector3.Cross(b-a,c-a);float area=normal.magnitude*.5f;
                    if(area>.01f&&Mathf.Abs(normal.normalized.z)>.995f&&Mathf.Max(a.y,b.y,c.y)>3&&Mathf.Min(a.y,b.y,c.y)<8)
                        faces.Add((Mathf.Round((a.z+b.z+c.z)/3*100)/100,area,a,b,c));
                }
            }
            foreach (float side in new[] { -1f, 1f })
            {
                var facade=faces.Where(f=>f.z*side>2).GroupBy(f=>f.z).OrderByDescending(g=>g.Sum(f=>f.area)).First();
                var points=facade.SelectMany(f=>new[]{f.a,f.b,f.c}).ToArray();
                float x=(points.Min(p=>p.x)+points.Max(p=>p.x))/2,y=5.8f;
                float z=facade.Key;
                builder.Sign(new Vector3(x,y,z+side*.23f), "СКЛАД  •  АУКЦИОН  /  РЕМОНТ", .07f, side < 0 ? 0 : 180);
            }
        }
        public static void Build(GameObject holder, JObject spec, Material brick, Material plaster,
            Material metal, Material concrete, Action<Object> save)
        {
            if (holder == null || spec == null) throw new ArgumentNullException();
            var builder = new Builder(holder.transform, save);
            bool clinic = (string)spec["kind"] == "clinic";
            float w = (float?)spec["width"] ?? (clinic ? 7.5f : 12.5f);
            float d = (float?)spec["depth"] ?? 7.5f;
            Material wall = clinic ? plaster : brick;
            builder.Box("GroundedPlinth", new Vector3(0, -.45f, 0), new Vector3(w, .9f, d), concrete, true).AddComponent<RoaAuthoredWalkFloor>();
            // The perimeter is made from real masonry pieces around actual openings.
            // There is no invisible whole-building box across the public interior.
            builder.Facade(true, -d / 2, w, wall, concrete, metal, false);
            builder.Facade(true, d / 2, w, wall, concrete, metal, false);
            builder.Facade(false, -w / 2, d, wall, concrete, metal, false);
            builder.Facade(false, w / 2, d, wall, concrete, metal, true);
            foreach (float z in new[] { -d / 2, d / 2 })
            {
                builder.Box("MasonryCornice", new Vector3(0, 2.93f, z), new Vector3(w + .25f, .18f, .4f), plaster, false);
                builder.Box("BlueEaves", new Vector3(0, 3.07f, z), new Vector3(w + .45f, .1f, .23f), metal, false);
            }
            foreach (float x in new[] { -w / 2, w / 2 })
                builder.Box("MasonryCornice", new Vector3(x, 2.93f, 0), new Vector3(.4f, .18f, d + .25f), plaster, false);
            if (clinic)
            {
                builder.Box("CivicRoof", new Vector3(0, 3.14f, 0), new Vector3(w + .3f, .18f, d + .3f), metal, false);
                foreach (float z in new[] { -d / 2, d / 2 })
                    builder.Box("CivicRoof", new Vector3(0, 3.36f, z), new Vector3(w + .28f, .32f, .24f), plaster, false);
                foreach (float x in new[] { -w / 2, w / 2 })
                    builder.Box("CivicRoof", new Vector3(x, 3.36f, 0), new Vector3(.24f, .32f, d + .28f), plaster, false);
                // A cross has physical depth, and remains readable from the street.
                builder.Box("MedicalSignBoard", new Vector3(w / 2 + .18f, 2.06f, -2.65f), new Vector3(.12f, 1.0f, 1.0f), metal, false);
                builder.Box("MedicalCross", new Vector3(w / 2 + .26f, 2.06f, -2.65f), new Vector3(.08f, .7f, .23f), plaster, false);
                builder.Box("MedicalCross", new Vector3(w / 2 + .27f, 2.06f, -2.65f), new Vector3(.08f, .23f, .7f), plaster, false);
            }
            else
            {
                const float rise = 1.25f;
                float run = d / 2 + .42f;
                float slope = Mathf.Atan2(rise, run) * Mathf.Rad2Deg;
                foreach (float side in new[] { -1f, 1f })
                {
                    var roof = builder.Box("CivicRoof", new Vector3(0, 3.12f + rise / 2, side * run / 2),
                        new Vector3(w + .85f, .14f, Mathf.Sqrt(run * run + rise * rise)), metal, false);
                    roof.transform.localRotation = Quaternion.Euler(side * slope, 0, 0);
                    // Standing seams belong to the roof cutaway group as well.
                    for (float x = -w / 2; x <= w / 2; x += .9f)
                    {
                        var seam = builder.Box("CivicRoof", new Vector3(x, 3.2f + rise / 2, side * run / 2),
                            new Vector3(.025f, .025f, Mathf.Sqrt(run * run + rise * rise)), metal, false);
                        seam.transform.localRotation = roof.transform.localRotation;
                    }
                }
                foreach (float x in new[] { -w / 2, w / 2 })
                    builder.Gable("CivicRoof", x, d, 3.05f, rise, plaster);
                builder.Box("CivicRoof", new Vector3(0, 4.4f, 0), new Vector3(w + .88f, .1f, .18f), metal, false);
            }
            // Narrow gutters and corner downpipes, grounded at the plinth.
            foreach (float z in new[] { -d / 2 - .15f, d / 2 + .15f })
            {
                builder.Box("Gutter", new Vector3(0, 3.01f, z), new Vector3(w + .4f, .1f, .11f), metal, false);
                builder.Box("Downpipe", new Vector3(-w / 2 + .18f, 1.48f, z), new Vector3(.085f, 2.95f, .085f), metal, false);
            }
            // East door is open permanently, 2.5m clear. The sill is flush with the floor.
            builder.Box("EntranceLintel", new Vector3(w / 2 + .08f, 2.62f, 0), new Vector3(.35f, .2f, 2.83f), metal, false);
            foreach (float z in new[] { -1.32f, 1.32f })
                builder.Box("EntranceJamb", new Vector3(w / 2 + .08f, 1.3f, z), new Vector3(.35f, 2.6f, .12f), metal, false);
            builder.Ramp(w / 2, 3, 2.7f, concrete);
            builder.Sign(new Vector3(w / 2 + .23f, 2.88f, 0), clinic ? "МЕДПУНКТ" : "УПРАВА СТВОРА", clinic ? .11f : .09f);
        }

        private sealed class Builder
        {
            private readonly Transform _root;
            private readonly Action<Object> _save;
            private int _part;
            public Builder(Transform root, Action<Object> save) { _root = root; _save = save; }

            public GameObject Box(string name, Vector3 center, Vector3 size, Material material, bool collision)
            {
                Vector3 h = size / 2;
                var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
                Quad(v, uv, t, new Vector3(-h.x,-h.y,-h.z),new Vector3(-h.x,h.y,-h.z),new Vector3(h.x,h.y,-h.z),new Vector3(h.x,-h.y,-h.z));
                Quad(v, uv, t, new Vector3(h.x,-h.y,h.z),new Vector3(h.x,h.y,h.z),new Vector3(-h.x,h.y,h.z),new Vector3(-h.x,-h.y,h.z));
                Quad(v, uv, t, new Vector3(-h.x,-h.y,h.z),new Vector3(-h.x,h.y,h.z),new Vector3(-h.x,h.y,-h.z),new Vector3(-h.x,-h.y,-h.z));
                Quad(v, uv, t, new Vector3(h.x,-h.y,-h.z),new Vector3(h.x,h.y,-h.z),new Vector3(h.x,h.y,h.z),new Vector3(h.x,-h.y,h.z));
                Quad(v, uv, t, new Vector3(-h.x,h.y,-h.z),new Vector3(-h.x,h.y,h.z),new Vector3(h.x,h.y,h.z),new Vector3(h.x,h.y,-h.z));
                Quad(v, uv, t, new Vector3(-h.x,-h.y,h.z),new Vector3(-h.x,-h.y,-h.z),new Vector3(h.x,-h.y,-h.z),new Vector3(h.x,-h.y,h.z));
                var go = Part(name, center, v, uv, t, material);
                if (collision) go.AddComponent<BoxCollider>().size = size;
                return go;
            }

            // A run of windows, with separate piers and lintels; east includes a true doorway.
            public void Facade(bool alongX, float at, float length, Material masonry, Material sill, Material frame, bool entrance)
            {
                var openings = new List<Vector3>(); // start, end, bottom; top is 2.25m (door 2.6m).
                if (entrance)
                {
                    openings.Add(new Vector3(-1.25f, 1.25f, 0));
                    foreach (float side in new[] { -1f, 1f })
                    { float c = side * (length / 2 - 1.05f); openings.Add(new Vector3(c - .58f, c + .58f, 1.05f)); }
                }
                else
                {
                    int count = length > 10 ? 4 : 2;
                    for (int i = 0; i < count; i++)
                    { float c = -length / 2 + length * (i + .5f) / count; openings.Add(new Vector3(c - .73f, c + .73f, 1.05f)); }
                }
                openings.Sort((a, b) => a.x.CompareTo(b.x));
                float cursor = -length / 2;
                foreach (Vector3 opening in openings)
                {
                    WallPiece(cursor, opening.x, 0, 3, alongX, at, masonry);
                    float top = opening.z == 0 ? 2.6f : 2.25f;
                    WallPiece(opening.x, opening.y, 0, opening.z, alongX, at, masonry);
                    WallPiece(opening.x, opening.y, top, 3, alongX, at, masonry);
                    if (opening.z > 0)
                    {
                        float c = (opening.x + opening.y) / 2, span = opening.y - opening.x;
                        Trim(c, opening.z, span + .2f, .11f, alongX, at, sill, "WindowSill");
                        Trim(c, top, span + .12f, .08f, alongX, at, frame, "WindowLintel");
                        foreach (float p in new[] { opening.x, opening.y })
                            Trim(p, (top + opening.z) / 2, .07f, top - opening.z, alongX, at, frame, "WindowFrame");
                        Trim(c, (top + opening.z) / 2, .045f, top - opening.z, alongX, at, frame, "WindowMullion");
                    }
                    cursor = opening.y;
                }
                WallPiece(cursor, length / 2, 0, 3, alongX, at, masonry);
            }

            private void WallPiece(float a,float b,float bottom,float top,bool alongX,float at,Material mat)
            {
                if (b - a < .001f || top - bottom < .001f) return;
                Box("MasonryWall", alongX ? new Vector3((a+b)/2,(bottom+top)/2,at) : new Vector3(at,(bottom+top)/2,(a+b)/2),
                    alongX ? new Vector3(b-a,top-bottom,.25f) : new Vector3(.25f,top-bottom,b-a),mat,true);
            }
            private void Trim(float c,float y,float span,float height,bool alongX,float at,Material mat,string name)
            {
                Box(name, alongX ? new Vector3(c,y,at) : new Vector3(at,y,c),
                    alongX ? new Vector3(span,height,.36f) : new Vector3(.36f,height,span),mat,false);
            }

            public void Gable(string name,float x,float depth,float bottom,float rise,Material mat)
            {
                var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
                // Double-sided triangular masonry infill under the pitched roof.
                for(int side=0;side<2;side++)
                {
                    int n=v.Count; float dx=x+(side==0?-.06f:.06f);
                    v.Add(new Vector3(dx,bottom,-depth/2));v.Add(new Vector3(dx,bottom,depth/2));v.Add(new Vector3(dx,bottom+rise,0));
                    uv.Add(new Vector2(0,0));uv.Add(new Vector2(depth,0));uv.Add(new Vector2(depth/2,rise));
                    if(side==0){t.Add(n);t.Add(n+1);t.Add(n+2);}else{t.Add(n);t.Add(n+2);t.Add(n+1);}
                }
                Part(name,Vector3.zero,v,uv,t,mat);
            }

            public void Ramp(float doorX,float length,float width,Material mat)
            {
                float half=width/2;
                Vector3 a=new Vector3(doorX,0,-half), b=new Vector3(doorX,0,half);
                Vector3 wc=_root.TransformPoint(new Vector3(doorX+length,0,-half));
                Vector3 wd=_root.TransformPoint(new Vector3(doorX+length,0,half));
                float cy=RoaSectorSurface.GroundHeightAt(wc.x,wc.z)+.025f-_root.position.y;
                float dy=RoaSectorSurface.GroundHeightAt(wd.x,wd.z)+.025f-_root.position.y;
                Vector3 c=new Vector3(doorX+length,cy,-half),d=new Vector3(doorX+length,dy,half);
                var v=new List<Vector3>();var uv=new List<Vector2>();var t=new List<int>();
                Quad(v,uv,t,a,b,d,c);
                Vector3 ab=a-Vector3.up*.15f,bb=b-Vector3.up*.15f,cb=c-Vector3.up*.15f,db=d-Vector3.up*.15f;
                Quad(v,uv,t,c,d,db,cb);Quad(v,uv,t,ab,bb,b,a);Quad(v,uv,t,a,c,cb,ab);Quad(v,uv,t,b,bb,db,d);Quad(v,uv,t,ab,cb,db,bb);
                var go=Part("AccessibleEntranceRamp",Vector3.zero,v,uv,t,mat);
                go.AddComponent<RoaAuthoredWalkFloor>();
                // Walkable floor colliders stay below the exported body band.
                // Boxes also keep the scene/data exporter on its supported shapes.
                for (int side=0;side<2;side++)
                {
                    float end=side==0?cy:dy;
                    var support=new GameObject("RampSupport");support.transform.SetParent(go.transform,false);
                    support.transform.localPosition=new Vector3(doorX+length/2,end/2-.06f,(side==0?-1:1)*half/2);
                    support.transform.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(end,length)*Mathf.Rad2Deg);
                    support.AddComponent<BoxCollider>().size=new Vector3(Mathf.Sqrt(length*length+end*end),.12f,half);
                }
            }

            public void Sign(Vector3 pos,string text,float size,float yaw=-90)
            {
                bool warehouse=text.StartsWith("СКЛАД",StringComparison.Ordinal);
                RoaMountedSign.Create(_root,text,pos,yaw,warehouse?6.8f:text=="МЕДПУНКТ"?2.7f:3.6f,warehouse?.65f:.38f,_save);
            }

            private GameObject Part(string name,Vector3 center,List<Vector3> vertices,List<Vector2> uv,List<int> triangles,Material mat)
            {
                var mesh=new Mesh{name=_root.name+"_"+name+"_"+_part++};
                mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetTriangles(triangles,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
                _save?.Invoke(mesh);
                var go=new GameObject(name);go.transform.SetParent(_root,false);go.transform.localPosition=center;
                go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=mat;
                return go;
            }
            private static void Quad(List<Vector3> v,List<Vector2> uv,List<int> t,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                int n=v.Count;v.Add(a);v.Add(b);v.Add(c);v.Add(d);
                float width=Vector3.Distance(a,d),height=Vector3.Distance(a,b);
                uv.Add(Vector2.zero);uv.Add(new Vector2(0,height));uv.Add(new Vector2(width,height));uv.Add(new Vector2(width,0));
                t.Add(n);t.Add(n+1);t.Add(n+2);t.Add(n);t.Add(n+2);t.Add(n+3);
            }
        }
    }
}
