using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Metre-scale entrance module. The leading jamb is z=0; positive z descends into the lab.</summary>
    public static partial class RoaCircuitEntranceArt
    {
        private const string Folder = "Assets/Art/Kromka/CircuitEntrance/";
        private enum Finish
        {
            Painted, Concrete, Paving, Tread, Iron, Enamel, Rust, Cable, Seal, Galvanized,
            Plaque, Interior, Grille, Brass, Lamplit, Shadow, Amber, Fluorescent
        }

        public static void Build()
        {
            var albedo = Texture("EntranceSurfaces.jpg", false);
            var normal = Texture("EntranceNormal.jpg", true);
            var body = Material("Facade", Color.white);
            body.SetTexture("_BaseMap", albedo);
            body.SetTexture("_BumpMap", normal);
            body.SetFloat("_BumpScale", .72f);
            body.SetFloat("_Smoothness", .26f);
            body.SetFloat("_Metallic", .12f);
            body.EnableKeyword("_NORMALMAP");
            // The recessed stairwell receives little sky light. The low fixed bounce preserves the
            // nosings in shadow when a WebGL quality tier omits directional shadows under the roof.
            var stairFinish = Material("StairFinish", Color.white);
            stairFinish.CopyPropertiesFromMaterial(body);
            stairFinish.SetColor("_BaseColor",new Color(.34f,.36f,.35f));
            stairFinish.SetFloat("_Smoothness",.13f);
            stairFinish.SetFloat("_Metallic",.035f);
            stairFinish.EnableKeyword("_EMISSION");
            stairFinish.SetTexture("_EmissionMap",albedo);
            stairFinish.SetColor("_EmissionColor",new Color(.11f,.13f,.14f));
            var amber = Material("AmberGlass",new Color(.98f,.43f,.065f),new Color(1.15f,.25f,.022f));
            var white = Material("StairLight",new Color(.83f,.9f,.85f),new Color(.84f,1f,.92f));
            var root = new GameObject("CircuitEntrance");
            try
            {
                var finishes = new[] {body,amber,white};
                var frame = new Shape(); Frame(frame,root); frame.Save(root,"Headwall",finishes);
                var feed = new Shape(); Power(feed,root); feed.Save(root,"Switchgear",finishes);
                var tunnel = new Shape(); Stairs(tunnel,root); tunnel.Save(root,"Stairwell",new[]{stairFinish,amber,white});
                var apron = new Shape(); Apron(apron); apron.Save(root,"ApronAndDrain",finishes);
                PrefabUtility.SaveAsPrefabAsset(root,Folder+"CircuitEntrance.prefab");
                BuildServiceModules(finishes);
                AssetDatabase.SaveAssets();
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static Texture2D Texture(string filename,bool normal)
        {
            string path=Folder+filename;
            var importer=(TextureImporter)AssetImporter.GetAtPath(path);
            if(importer==null)throw new InvalidOperationException("Missing entrance texture "+path);
            var type=normal?TextureImporterType.NormalMap:TextureImporterType.Default;
            if(importer.textureType!=type || importer.wrapMode!=TextureWrapMode.Clamp || importer.anisoLevel!=4)
            {
                importer.textureType=type;
                importer.wrapMode=TextureWrapMode.Clamp;
                importer.anisoLevel=4;
                importer.mipmapEnabled=true;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static Material Material(string name,Color color,Color? emission=null)
        {
            string path=Folder+name+".mat";
            var mat=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(!mat){mat=new Material(Shader.Find("Universal Render Pipeline/Lit"));AssetDatabase.CreateAsset(mat,path);}
            mat.SetColor("_BaseColor",color);
            if(emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");mat.SetColor("_EmissionColor",emission.Value);
                mat.globalIlluminationFlags=MaterialGlobalIlluminationFlags.BakedEmissive;
            }
            EditorUtility.SetDirty(mat);return mat;
        }

        private static Vector3 P(float x,float y,float z)=>new Vector3(x,y,z);
        private static void Solid(GameObject holder,Vector3 center,Vector3 size)
        {
            var box=holder.AddComponent<BoxCollider>();box.center=center;box.size=size;
        }

        // Positions, projected scan UVs and lamp subsets are batched by architectural part.
        private sealed class Shape
        {
            private readonly List<Vector3> vertices=new List<Vector3>();
            private readonly List<Vector2> uv=new List<Vector2>();
            private readonly List<int>[] indices={new List<int>(),new List<int>(),new List<int>()};
            private static Vector2 Tile(Finish finish,float u,float v)
            {
                int i=(int)finish;
                const float pad=.008f,span=1-2*pad;
                return new Vector2(((i%4)+pad+Mathf.Clamp01(u)*span)*.25f,((3-i/4)+pad+Mathf.Clamp01(v)*span)*.25f);
            }
            private void Polygon(Finish f,Vector3[] p,Vector2[] custom=null)
            {
                var norm=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;
                bool horizontal=Mathf.Abs(norm.y)>.68f,side=Mathf.Abs(norm.x)>Mathf.Abs(norm.z);
                var projected=new Vector2[p.Length];
                Vector2 lo=new Vector2(float.MaxValue,float.MaxValue),hi=-lo;
                for(int j=0;j<p.Length;j++)
                {
                    projected[j]=horizontal?new Vector2(p[j].x,p[j].z):new Vector2(side?p[j].z:p[j].x,p[j].y);
                    lo=Vector2.Min(lo,projected[j]);hi=Vector2.Max(hi,projected[j]);
                }
                float repeat=f==Finish.Cable||f==Finish.Rust||f==Finish.Iron?.7f:2.5f;
                Vector2 span=hi-lo;
                float uSpan=Mathf.Min(1,span.x/repeat),vSpan=Mathf.Min(1,span.y/repeat);
                float u0=Mathf.Repeat(lo.x*.337f+.23f,1)*(1-uSpan),v0=Mathf.Repeat(lo.y*.413f+.41f,1)*(1-vSpan);
                bool wall=f==Finish.Painted || f==Finish.Lamplit || f==Finish.Interior;
                int start=vertices.Count;
                for(int j=0;j<p.Length;j++)
                {
                    vertices.Add(p[j]);
                    float u=u0+uSpan*(projected[j].x-lo.x)/Mathf.Max(.0001f,span.x);
                    float v=v0+vSpan*(projected[j].y-lo.y)/Mathf.Max(.0001f,span.y);
                    if(wall && !horizontal)v=f==Finish.Interior?(p[j].y+1.05f)/3.75f:p[j].y/3f;
                    // The lamp pool is painted on the front face. The jamb return needs its own depth axis.
                    if(f==Finish.Lamplit && !horizontal && !side && norm.z<-.5f)u=(p[j].x+1.61f)/.85f;
                    if(custom!=null){u=custom[j].x;v=custom[j].y;}
                    var faceFinish=f==Finish.Lamplit && (horizontal || side || norm.z>-.5f)?Finish.Painted:f;
                    uv.Add(Tile(faceFinish,u,v));
                }
                var tri=indices[f==Finish.Amber?1:f==Finish.Fluorescent?2:0];
                for(int i=1;i<p.Length-1;i++){tri.Add(start);tri.Add(start+i);tri.Add(start+i+1);}
            }
            public void Quad(Finish f,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
                =>Polygon(f,new[]{a,b,c,d});
            public void AtlasQuad(Finish f,Vector3 frontLeft,Vector3 backLeft,Vector3 backRight,Vector3 frontRight,
                float uLeft=0,float uRight=1)
                =>Polygon(f,new[]{frontLeft,backLeft,backRight,frontRight},
                    new[]{new Vector2(uLeft,0),new Vector2(uLeft,1),new Vector2(uRight,1),new Vector2(uRight,0)});
            public void Nameplate(Vector3 lb,Vector3 lt,Vector3 rt,Vector3 rb)
                =>AtlasQuad(Finish.Plaque,lb,lt,rt,rb);
            public void Box(Finish f,float x,float y,float z,float w,float h,float d,float bevel=0)
            {
                Vector3 c=P(x,y,z);float hw=w/2,hh=h/2,hd=d/2;
                if(bevel<=0)
                {
                    var a=c+P(-hw,-hh,-hd);var b=c+P(-hw,hh,-hd);var e=c+P(hw,hh,-hd);var g=c+P(hw,-hh,-hd);
                    var dz=P(0,0,d);
                    Quad(f,a,b,e,g);Quad(f,g+dz,e+dz,b+dz,a+dz);Quad(f,a+dz,b+dz,b,a);
                    Quad(f,g,e,e+dz,g+dz);Quad(f,b,b+dz,e+dz,e);Quad(f,a,g,g+dz,a+dz);return;
                }
                float edge=Mathf.Min(bevel,Mathf.Min(hw,Mathf.Min(hh,hd))*.42f);
                Vector3[] Ring(float inset,float depth)
                {
                    float l=x-hw+inset,r=x+hw-inset,b=y-hh+inset,t=y+hh-inset;
                    float cut=edge*(inset>0?.48f:1.08f);
                    return new[]{P(l+cut,b,depth),P(l,b+cut,depth),P(l,t-cut,depth),P(l+cut,t,depth),
                        P(r-cut,t,depth),P(r,t-cut,depth),P(r,b+cut,depth),P(r-cut,b,depth)};
                }
                var front=Ring(edge,z-hd);var frontLip=Ring(0,z-hd+edge);
                var rearLip=Ring(0,z+hd-edge);var rear=Ring(edge,z+hd);
                Polygon(f,front);
                for(int i=0;i<8;i++)
                {
                    int j=(i+1)%8;
                    Quad(f,front[i],frontLip[i],frontLip[j],front[j]);
                    Quad(f,frontLip[i],rearLip[i],rearLip[j],frontLip[j]);
                    Quad(f,rearLip[i],rear[i],rear[j],rearLip[j]);
                }
                Array.Reverse(rear);Polygon(f,rear);
            }
            public void Pipe(Finish f,float r,int sides,params Vector3[] points)
            {
                Vector3[] previous=null;
                Vector3 normal=Vector3.zero;
                for(int i=0;i<points.Length;i++)
                {
                    Vector3 axis=(points[Math.Min(i+1,points.Length-1)]-points[Math.Max(0,i-1)]).normalized;
                    if(i==0)normal=Mathf.Abs(Vector3.Dot(axis,Vector3.right))>.84f?Vector3.up:Vector3.right;
                    normal=Vector3.ProjectOnPlane(normal,axis).normalized;
                    Vector3 tangent=Vector3.Cross(axis,normal);
                    var circle=new Vector3[sides];
                    for(int j=0;j<sides;j++)
                    {
                        float a=(2*Mathf.PI/sides)*j;circle[j]=points[i]+r*(Mathf.Cos(a)*normal+Mathf.Sin(a)*tangent);
                    }
                    if(previous==null){var cap=(Vector3[])circle.Clone();Array.Reverse(cap);Polygon(f,cap);}
                    else for(int j=0;j<sides;j++)
                    {
                        int next=(j+1)%sides;Quad(f,previous[j],previous[next],circle[next],circle[j]);
                    }
                    previous=circle;
                }
                Polygon(f,previous);
            }
            public void Save(GameObject root,string name,Material[] finishes)
            {
                string path=Folder+name+".asset";
                var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if(!mesh){mesh=new Mesh();AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
                mesh.name=name;mesh.SetVertices(vertices);mesh.SetUVs(0,uv);
                var materials=new List<Material>();foreach(var group in indices)if(group.Count!=0)materials.Add(finishes[Array.IndexOf(indices,group)]);
                mesh.subMeshCount=materials.Count;int sub=0;
                foreach(var group in indices)if(group.Count!=0)mesh.SetTriangles(group,sub++);
                mesh.RecalculateNormals();mesh.RecalculateTangents();mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);
                var holder=new GameObject(name);holder.transform.SetParent(root.transform,false);
                holder.AddComponent<MeshFilter>().sharedMesh=mesh;
                holder.AddComponent<MeshRenderer>().sharedMaterials=materials.ToArray();
            }
        }

        private static void Frame(Shape s,GameObject root)
        {
            // The return wall steps behind the canopy. Wide pilasters cover its construction joints.
            foreach(int side in new[]{-1,1})
            {
                s.Box(Finish.Painted,side*2.71f,1.37f,.99f,2.48f,2.74f,.67f,.033f);
                Solid(root,P(side*2.71f,1.37f,.99f),P(2.48f,2.74f,.67f));
                s.Box(Finish.Concrete,side*2.72f,2.78f,.98f,2.52f,.12f,.75f,.016f);
                s.Box(Finish.Painted,side*3.63f,1.38f,.61f,.35f,2.76f,.43f,.024f);
                s.Box(Finish.Iron,side*3.63f,.16f,.38f,.35f,.3f,.05f,.006f);
                s.Box(Finish.Iron,side*2.64f,.12f,.643f,1.94f,.11f,.037f);
                foreach(float railX in new[]{1.9f,3.68f})
                    s.Pipe(Finish.Rust,.028f,6,P(side*railX,2.83f,1.16f),P(side*railX,3.34f,1.16f));
                foreach(float y in new[]{3.03f,3.32f})
                    s.Pipe(Finish.Iron,.024f,7,P(side*1.57f,y,1.16f),P(side*3.9f,y,1.16f));
                s.Box(side<0?Finish.Lamplit:Finish.Painted,side*1.19f,1.28f,.59f,.86f,2.56f,1.18f,.031f);
                // Inside the ground opening the returns bear on the stair cheek, down to the second tread.
                s.Box(Finish.Concrete,side*1.02f,-.23f,.86f,.52f,.46f,.64f,.008f);
                Solid(root,P(side*1.19f,1.28f,.59f),P(.86f,2.56f,1.18f));
                s.Box(Finish.Iron,side*.812f,1.22f,-.015f,.115f,2.44f,.11f,.012f);
                s.Box(Finish.Seal,side*.785f,1.14f,.023f,.046f,2.26f,.13f);
                s.Box(Finish.Rust,side*1.40f,.13f,-.028f,.23f,.24f,.05f,.01f);
                for(int i=0;i<3;i++)Bolt(s,side*1.40f,.07f+i*.065f,-.064f,.021f);
                // Just enough of each retracted leaf and its hinges protrude from the guide.
                s.Box(Finish.Iron,side*.85f,1.15f,.18f,.18f,2.30f,.16f,.016f);
                for(int i=0;i<3;i++)
                {
                    float y=.42f+i*.7f;
                    s.Box(Finish.Rust,side*.86f,y,.082f,.16f,.17f,.052f,.01f);
                    Bolt(s,side*.86f,y,.045f,.024f);
                }
            }
            s.Box(Finish.Painted,-1.78f,1.28f,.73f,.40f,2.56f,1.0f,.027f);
            s.Box(Finish.Rust,0,2.42f,.04f,1.66f,.16f,.24f,.012f);
            s.Box(Finish.Iron,0,2.49f,.10f,3.28f,.14f,.8f,.018f);
            s.Box(Finish.Concrete,-.14f,2.80f,.49f,3.68f,.62f,1.56f,.043f);
            s.Box(Finish.Paving,-.14f,3.115f,.49f,3.61f,.037f,1.49f,.007f);
            foreach(float x in new[]{-1.36f,.75f})
                s.Pipe(Finish.Rust,.021f,8,P(x,3.126f,.79f),P(x,3.20f,.79f),
                    P(x+.028f,3.23f,.79f),P(x+.08f,3.23f,.79f),P(x+.109f,3.20f,.79f),P(x+.109f,3.126f,.79f));

            // Main enamel board and a narrow return for the transverse game camera.
            s.Box(Finish.Rust,0,2.80f,-.304f,1.84f,.43f,.048f,.014f);
            s.Nameplate(P(-.90f,2.603f,-.332f),P(-.90f,3.00f,-.332f),P(.90f,3.00f,-.332f),P(.90f,2.603f,-.332f));
            foreach(float x in new[]{-.857f,.857f})foreach(float y in new[]{2.643f,2.955f})Bolt(s,x,y,-.346f,.015f);
            s.Box(Finish.Rust,-1.992f,2.82f,.73f,.045f,.22f,.81f,.009f);
            s.Nameplate(P(-2.016f,2.72f,1.12f),P(-2.016f,2.92f,1.12f),P(-2.016f,2.92f,.34f),P(-2.016f,2.72f,.34f));
            // The side returns connect the visible stairwell to the closed service bay behind it.
            foreach(int side in new[]{-1,1})
            {
                s.Box(Finish.Painted,side*1.315f,1.40f,2.945f,.11f,2.81f,3.59f,.012f);
                s.Box(Finish.Concrete,side*1.33f,.117f,2.97f,.125f,.23f,3.55f,.007f);
                foreach(float z in new[]{1.41f,3.91f})
                {
                    s.Box(Finish.Concrete,side*1.382f,1.40f,z,.067f,2.79f,.10f,.009f);
                    s.Box(Finish.Iron,side*1.397f,.12f,z,.057f,.22f,.13f,.004f);
                }
                // Box closes the tall, narrow space between the stair cheeks and service wall.
                s.Box(Finish.Interior,side*1.185f,.67f,4.25f,.16f,4.26f,.84f,.007f);
            }
        }

        private static void Bolt(Shape s,float x,float y,float z,float r)
            =>s.Pipe(Finish.Rust,r,6,P(x,y,z+r*.5f),P(x,y,z-r*.32f));

        private static void Power(Shape s,GameObject root)
        {
            s.Box(Finish.Iron,-1.77f,.63f,.012f,.58f,1.10f,.43f,.021f);
            Solid(root,P(-1.77f,.63f,.012f),P(.58f,1.10f,.43f));
            s.Box(Finish.Enamel,-1.77f,.64f,-.211f,.54f,1.02f,.046f,.012f);
            s.Box(Finish.Rust,-1.77f,1.19f,.016f,.60f,.055f,.46f,.009f);
            s.Box(Finish.Iron,-1.77f,.27f,-.24f,.35f,.13f,.015f);
            for(int i=0;i<5;i++)s.Box(Finish.Enamel,-1.77f,.225f+i*.024f,-.25f,.32f,.014f,.022f);
            s.Box(Finish.Galvanized,-1.978f,.64f,-.253f,.035f,.115f,.028f,.005f);
            for(int i=0;i<4;i++)
            {
                float x=-1.94f+i*.105f,offset=i*.012f;
                s.Pipe(Finish.Rust,.051f,10,P(x,1.177f,-.048f),P(x,1.245f,-.048f));
                s.Pipe(Finish.Cable,.041f,10,P(x,1.217f,-.048f),P(x,2.08f,-.048f),
                    P(x,2.20f,-.098f),P(x,2.38f,-.30f),P(x,2.48f,-.372f),P(x,2.60f,-.387f),
                    P(x,2.982f,-.387f),P(x,3.08f,-.357f),P(x+.01f,3.146f,-.292f),
                    P(x+.025f,3.176f,-.18f),P(x+.06f,3.185f,.055f),P(x+.41f+offset,3.185f,.41f+offset),
                    P(x+.52f+offset,3.185f,.48f+offset));
            }
            foreach(float y in new[]{1.55f,2.03f})
            {
                s.Box(Finish.Rust,-1.781f,y,-.098f,.47f,.061f,.028f,.007f);
                foreach(float x in new[]{-1.998f,-1.565f})Bolt(s,x,y,-.12f,.015f);
            }
            s.Box(Finish.Rust,-1.781f,2.76f,-.438f,.47f,.061f,.028f,.007f);
            foreach(float x in new[]{-1.998f,-1.565f})Bolt(s,x,2.76f,-.457f,.015f);
            s.Box(Finish.Iron,-1.27f,3.175f,.51f,.49f,.13f,.19f,.012f);
            // Amber glass, bronze cage rings and four bent longitudinal guards.
            const float lx=-1.08f,ly=1.82f;
            s.Box(Finish.Rust,lx,ly,-.049f,.21f,.38f,.08f,.021f);
            s.Pipe(Finish.Amber,.076f,12,P(lx,ly-.106f,-.134f),P(lx,ly+.106f,-.134f));
            foreach(float dy in new[]{-.129f,.129f})
                s.Pipe(Finish.Brass,.088f,12,P(lx,ly+dy-.012f,-.134f),P(lx,ly+dy+.012f,-.134f));
            for(int i=0;i<4;i++)
            {
                float a=(i+.25f)*Mathf.PI/4+.3f;
                float dx=Mathf.Cos(a)*.093f,dz=-Mathf.Sin(a)*.093f;
                s.Pipe(Finish.Iron,.007f,5,P(lx+dx*.72f,ly-.142f,-.134f+dz*.72f),P(lx+dx,ly-.097f,-.134f+dz),
                    P(lx+dx,ly+.097f,-.134f+dz),P(lx+dx*.72f,ly+.142f,-.134f+dz*.72f));
            }
            var cage=new Vector3[13];
            for(int i=0;i<cage.Length;i++){float a=i*Mathf.PI/6;cage[i]=P(lx+Mathf.Cos(a)*.093f,ly,-.134f+Mathf.Sin(a)*.093f);}
            s.Pipe(Finish.Brass,.006f,5,cage);
            s.Pipe(Finish.Iron,.016f,7,P(lx-.056f,.14f,-.048f),P(lx-.056f,ly-.2f,-.048f));
        }

        private static void Stairs(Shape s,GameObject root)
        {
            var treads=new GameObject("WalkableTreads");treads.transform.SetParent(root.transform,false);
            for(int i=0;i<6;i++)
            {
                float top=.02f-(i+1)*.17f,z=.55f+.38f*(i+.5f);
                s.Box(Finish.Tread,0,top-.115f,z,2.24f,.23f,.38f,.008f);
                s.Box(Finish.Galvanized,0,top-.006f,z+.165f,2.17f,.036f,.058f,.003f);
                Solid(treads,P(0,top-.115f,z),P(2.24f,.23f,.38f));
            }
            s.Box(Finish.Tread,0,-1.105f,3.39f,2.24f,.21f,1.14f,.008f);
            Solid(treads,P(0,-1.105f,3.39f),P(2.24f,.21f,1.14f));
            s.Box(Finish.Interior,0,.82f,3.93f,2.38f,4.07f,.14f);
            Solid(root,P(0,.82f,3.93f),P(2.38f,4.07f,.14f));
            s.Box(Finish.Iron,0,.21f,3.845f,1.68f,2.4f,.043f,.012f);
            s.Box(Finish.Seal,0,1.36f,3.806f,1.73f,.041f,.041f);
            s.Box(Finish.Galvanized,.66f,.08f,3.794f,.101f,.031f,.037f,.005f);
            foreach(int side in new[]{-1,1})
            {
                s.Box(Finish.Interior,side*1.18f,.76f,2.32f,.16f,4.02f,3.16f,.013f);
                Solid(root,P(side*1.235f,.76f,2.72f),P(.27f,4.02f,3.96f));
                s.Pipe(Finish.Galvanized,.032f,8,P(side*.972f,.96f,.63f),P(side*.972f,.96f,.80f),
                    P(side*.972f,-.008f,2.93f),P(side*.972f,-.008f,3.50f));
                for(int i=0;i<3;i++)
                {
                    float z=1+i*.90f,y=.86f-i*.405f;
                    s.Pipe(Finish.Iron,.014f,6,P(side*1.115f,y-.11f,z),P(side*.972f,y-.11f,z),P(side*.972f,y,z));
                }
                float lz=side<0?2.92f:1.73f,ly=side<0?1.14f:1.62f;
                s.Box(Finish.Iron,side*1.086f,ly,lz,.05f,.14f,.46f,.01f);
                s.Pipe(Finish.Fluorescent,.037f,10,P(side*1.046f,ly,lz-.175f),P(side*1.046f,ly,lz+.175f));
                foreach(float dz in new[]{-.17f,-.08f,.08f,.17f})
                    s.Box(Finish.Iron,side*1.005f,ly,lz+dz,.016f,.078f,.012f);
            }
            // The approach camera sees this fixture in the right-hand jamb reveal.
            s.Box(Finish.Iron,.754f,1.85f,.74f,.048f,.14f,.40f,.008f);
            s.Pipe(Finish.Fluorescent,.035f,10,P(.713f,1.85f,.585f),P(.713f,1.85f,.895f));
            foreach(float z in new[]{.588f,.668f,.817f,.892f})s.Box(Finish.Iron,.674f,1.85f,z,.012f,.073f,.010f);
        }

        private static void Apron(Shape s)
        {
            // Thin surfacing leaves the four existing threshold ticks and their physical bounds exposed.
            for(int row=0;row<2;row++)for(int col=0;col<4;col++)
            {
                float x=-2.31f+col*1.54f,z=-1.735f+row*.88f;
                s.Box(Finish.Paving,x,.005f,z,1.533f,.04f,.875f,.002f);
            }
            // Full-depth top riser shuts off the daylight slit below the approach slab.
            s.Box(Finish.Paving,0,-.104f,.066f,2.29f,.286f,.968f,.002f);
            s.Box(Finish.Galvanized,0,.035f,.524f,2.20f,.015f,.047f,.003f);
            foreach(int side in new[]{-1,1})
                s.Box(Finish.Paving,side*2.109f,.005f,.068f,1.919f,.04f,.96f,.002f);
            s.Box(Finish.Seal,-2.62f,.028f,-.79f,.71f,.012f,.19f);
            for(int i=0;i<18;i++)s.Box(Finish.Grille,-2.947f+i*.0385f,.039f,-.79f,.017f,.014f,.176f);
            foreach(float z in new[]{-.891f,-.689f})s.Box(Finish.Rust,-2.62f,.035f,z,.74f,.02f,.018f);
            foreach(int side in new[]{-1,1})
            {
                s.Box(Finish.Paving,side*3.60f,.002f,.11f,1.04f,.04f,.98f,.006f);
                for(int i=0;i<3;i++)
                    s.Box(Finish.Paving,side*1.617f,.002f,1.78f+i*1.12f,.57f,.04f,1.114f,.006f);
            }
        }
    }
}
