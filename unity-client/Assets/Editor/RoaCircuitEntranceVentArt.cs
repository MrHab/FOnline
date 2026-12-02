using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaCircuitEntranceArt
    {
        // Door approach is on the south side of this separate, world-aligned shaft.
        private const float VentBodyHalf=.652f, VentBodyBottom=.26f, VentBodyTop=2.47f;
        private static readonly Vector3[] VentFace={Vector3.back,Vector3.right,Vector3.forward,Vector3.left};
        private static readonly float[] BladeSampleStart={0f,.23f,.08f,.29f,.16f,.04f};

        public static void BuildVent()
        {
            var mat=Material("VentFinish",Color.white);
            mat.SetTexture("_BaseMap",Texture("VentSurfaces.jpg",false));
            mat.SetTexture("_BumpMap",Texture("VentNormal.jpg",true));
            mat.EnableKeyword("_NORMALMAP");
            mat.SetFloat("_BumpScale",.62f);
            mat.SetFloat("_Smoothness",.19f);
            mat.SetFloat("_Metallic",.12f);

            var root=new GameObject("CircuitVent");
            try
            {
                var mesh=new Shape();
                mesh.Box(Finish.Concrete,0,.133f,0,1.75f,.266f,1.75f,.032f);
                mesh.Box(Finish.Seal,0,.271f,0,1.397f,.027f,1.397f,.005f);
                mesh.Box(Finish.Iron,0,.328f,0,1.378f,.112f,1.378f,.009f);
                mesh.Box(Finish.Seal,0,2.75f,0,1.20f,.63f,1.20f);
                for(int face=0;face<4;face++) VentSide(mesh,face);
                VentAccessHatch(mesh);
                VentRainCap(mesh);
                mesh.Save(root,"VentAssembly",new[]{mat});
                ProjectVentWeather(root.GetComponentInChildren<MeshFilter>().sharedMesh);
                BakeVentGroundContact(root);
                Solid(root,P(0,1.731f,0),P(1.75f,3.462f,1.75f));
                PrefabUtility.SaveAsPrefabAsset(root,Folder+"CircuitVent.prefab");
                AssetDatabase.SaveAssets();
            }
            finally {Object.DestroyImmediate(root);}
        }

        private static Vector3 VentPoint(int face,float across,float y,float depth)
        {
            var normal=VentFace[face];
            return Vector3.Cross(normal,Vector3.up)*across+Vector3.up*y+normal*depth;
        }

        private static void VentBox(Shape s,Finish f,int face,float x,float y,float reach,float width,float height,float depth,float bevel=0)
        {
            var center=VentPoint(face,x,y,reach);bool side=(face&1)!=0;
            s.Box(f,center.x,center.y,center.z,side?depth:width,height,side?width:depth,bevel);
        }

        private static void VentBolt(Shape s,int face,float x,float y,float reach,float radius)
            =>s.Pipe(Finish.Rust,radius,6,VentPoint(face,x,y,reach-.008f),VentPoint(face,x,y,reach+.008f));

        private static void VentSide(Shape s,int face)
        {
            Vector3 At(float x,float y,float r)=>VentPoint(face,x,y,r);
            s.Quad(Finish.Enamel,At(-VentBodyHalf,VentBodyBottom,VentBodyHalf),At(-VentBodyHalf,VentBodyTop,VentBodyHalf),
                At(VentBodyHalf,VentBodyTop,VentBodyHalf),At(VentBodyHalf,VentBodyBottom,VentBodyHalf));
            foreach(float edge in new[]{-.632f,.632f})
                VentBox(s,Finish.Iron,face,edge,1.395f,.655f,.041f,2.02f,.018f,.003f);
            foreach(float x in new[]{-.57f,-.286f,0,.286f,.57f})VentBolt(s,face,x,.331f,.693f,.021f);
            VentBox(s,Finish.Iron,face,0,2.433f,.665f,1.36f,.063f,.057f,.007f);
            VentBox(s,Finish.Iron,face,0,3.051f,.665f,1.36f,.065f,.062f,.007f);
            for(int i=0;i<6;i++)
            {
                float y=2.49f+i*.096f;
                // Offset and alternate the lengthwise scan. The sheltered back of every blade stays at V=1.
                int sample=(i+face)%BladeSampleStart.Length;
                float start=BladeSampleStart[sample], end=start+.71f;
                if((sample&1)!=0)(start,end)=(end,start);
                // Each pitched blade has a folded front drip lip, a dark throat behind and open air below.
                s.AtlasQuad(Finish.Galvanized,At(-.64f,y,.684f),At(-.64f,y+.047f,.548f),At(.64f,y+.047f,.548f),At(.64f,y,.684f),start,end);
                s.AtlasQuad(Finish.Cable,At(.64f,y-.011f,.68f),At(.64f,y+.042f,.548f),At(-.64f,y+.042f,.548f),At(-.64f,y-.011f,.68f),start,end);
                VentBox(s,Finish.Grille,face,0,y-.006f,.681f,1.28f,.016f,.021f);
            }
            foreach(float edge in new[]{-.650f,.650f})
            {
                VentBox(s,Finish.Iron,face,edge,2.75f,.682f,.053f,.648f,.044f,.005f);
                for(int i=0;i<4;i++)VentBolt(s,face,edge,2.487f+i*.17f,.707f,.012f);
            }
        }

        private static void VentAccessHatch(Shape s)
        {
            const int face=0;
            const float cy=1.10f;
            VentBox(s,Finish.Rust,face,0,cy,.663f,.785f,1.07f,.033f,.012f);
            VentBox(s,Finish.Seal,face,0,cy,.683f,.741f,1.032f,.02f,.008f);
            VentBox(s,Finish.Painted,face,0,cy,.700f,.715f,1.004f,.024f,.011f);
            foreach(float y in new[]{.771f,1.411f})
            {
                VentBox(s,Finish.Rust,face,-.368f,y,.712f,.116f,.114f,.032f,.005f);
                s.Pipe(Finish.Iron,.021f,8,VentPoint(face,-.373f,y-.071f,.736f),VentPoint(face,-.373f,y+.071f,.736f));
                VentBolt(s,face,-.333f,y,.736f,.011f);
            }
            VentBox(s,Finish.Iron,face,.319f,1.098f,.731f,.091f,.113f,.034f,.007f);
            VentBox(s,Finish.Rust,face,.292f,1.113f,.755f,.170f,.038f,.040f,.007f);
            s.Pipe(Finish.Iron,.011f,7,VentPoint(face,.309f,1.085f,.753f),VentPoint(face,.309f,1.043f,.766f),
                VentPoint(face,.276f,1.037f,.767f),VentPoint(face,.272f,1.079f,.753f));
            foreach(float x in new[]{-.308f,.308f})foreach(float y in new[]{.653f,1.547f})VentBolt(s,face,x,y,.715f,.011f);
        }

        private static void VentRainCap(Shape s)
        {
            const float lip=.815f, shoulder=.741f, apex=.022f;
            s.Box(Finish.Seal,0,3.093f,0,1.546f,.093f,1.546f,.012f);
            for(int face=0;face<4;face++)
            {
                Vector3 At(float x,float y,float r)=>VentPoint(face,x,y,r);
                var a=At(-lip,3.085f,lip);var b=At(-shoulder,3.171f,shoulder);
                var c=At(shoulder,3.171f,shoulder);var d=At(lip,3.085f,lip);
                s.Quad(Finish.Brass,a,b,c,d);
                s.Quad(Finish.Brass,b,At(-apex,3.445f,apex),At(apex,3.445f,apex),c);
                s.Quad(Finish.Grille,d,At(lip,3.070f,lip),At(-lip,3.070f,lip),a);
                s.Quad(Finish.Grille,At(-lip,3.070f,lip),At(lip,3.070f,lip),At(.69f,3.082f,.69f),At(-.69f,3.082f,.69f));
                s.Pipe(Finish.Rust,.012f,7,a+Vector3.up*.005f,b+Vector3.up*.008f,At(-apex,3.453f,apex));
                foreach(float x in new[]{-.58f,0,.58f})VentBolt(s,face,x,3.124f,.783f,.011f);
            }
            s.Box(Finish.Brass,0,3.449f,0,.056f,.026f,.056f,.004f);
        }

        private static void ProjectVentWeather(Mesh mesh)
        {
            // Unique sheet scans carry the gravity-aligned chalk/rust runs from each louvre sill.
            // Top projection shares one continuous corrosion field across the four folded roof planes.
            var points=mesh.vertices;var normals=mesh.normals;var uv=mesh.uv;
            for(int i=0;i<uv.Length;i++)
            {
                int tile=Mathf.FloorToInt(uv[i].x*4)+4*(3-Mathf.FloorToInt(uv[i].y*4));
                float u,v;
                if(tile==(int)Finish.Enamel)
                {
                    var n=normals[i];
                    int side=Mathf.Abs(n.z)>Mathf.Abs(n.x)?(n.z<0?0:2):(n.x>0?1:3);
                    tile=side==0?5:side==1?10:side==2?11:15;
                    u=.5f+Vector3.Dot(points[i],Vector3.Cross(VentFace[side],Vector3.up))/(2*VentBodyHalf);
                    v=Mathf.InverseLerp(VentBodyBottom,VentBodyTop,points[i].y);
                }
                else if(tile==(int)Finish.Brass){u=.5f+points[i].x/1.63f;v=.5f+points[i].z/1.63f;}
                else if(tile==(int)Finish.Painted)
                {
                    u=.5f+points[i].x/.715f;
                    v=Mathf.InverseLerp(.598f,1.602f,points[i].y);
                }
                else if(tile==(int)Finish.Concrete)
                {
                    var p=points[i];
                    var n=normals[i];
                    if(n.y>.7f){u=.5f+p.x/1.75f;v=.5f+p.z/1.75f;}
                    else
                    {
                        tile=(int)Finish.Paving;
                        u=.5f+(Mathf.Abs(n.x)>Mathf.Abs(n.z)?p.z:p.x)/1.75f;
                        v=p.y/.266f;
                    }
                }
                else continue;
                uv[i]=new Vector2(((tile%4)+.008f+.984f*Mathf.Clamp01(u))*.25f,
                    ((3-tile/4)+.008f+.984f*Mathf.Clamp01(v))*.25f);
            }
            mesh.SetUVs(0,uv);mesh.RecalculateTangents();EditorUtility.SetDirty(mesh);
        }

        private static void BakeVentGroundContact(GameObject root)
        {
            // A short ambient contact band follows the plinth on the level ground at the airlock.
            // Keep its centre empty and its outside edge transparent on every quality tier.
            const string path=Folder+"VentGroundContact.asset";
            var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(mesh==null){mesh=new Mesh();AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
            float[] extents={.86f,.894f,.94f,1.014f};
            byte[] opacity={110,73,31,0};
            var vertices=new Vector3[extents.Length*8];
            var colors=new Color32[vertices.Length];
            var indices=new int[(extents.Length-1)*8*6];
            for(int ring=0;ring<extents.Length;ring++)
            {
                float r=extents[ring], bevel=.018f+(r-extents[0])*.52f;
                var corners=new[]{new Vector2(-r+bevel,-r),new Vector2(r-bevel,-r),
                    new Vector2(r,-r+bevel),new Vector2(r,r-bevel),new Vector2(r-bevel,r),
                    new Vector2(-r+bevel,r),new Vector2(-r,r-bevel),new Vector2(-r,-r+bevel)};
                for(int j=0;j<8;j++)
                {
                    int a=ring*8+j,b=ring*8+(j+1)%8;
                    vertices[a]=new Vector3(corners[j].x,.008f,corners[j].y);
                    colors[a]=new Color32(31,26,21,opacity[ring]);
                    if(ring+1==extents.Length)continue;
                    int t=a*6;
                    indices[t]=a;indices[t+1]=b;indices[t+2]=a+8;
                    indices[t+3]=b;indices[t+4]=b+8;indices[t+5]=a+8;
                }
            }
            mesh.name="VentGroundContact";
            mesh.vertices=vertices;mesh.colors32=colors;mesh.triangles=indices;mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            var band=new GameObject("VentGroundContact");
            band.transform.SetParent(root.transform,false);
            band.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=band.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/StvorVisualPilot/StaticContact.mat");
            if(renderer.sharedMaterial==null)throw new System.InvalidOperationException("Missing StaticContact material");
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
        }
    }
}
