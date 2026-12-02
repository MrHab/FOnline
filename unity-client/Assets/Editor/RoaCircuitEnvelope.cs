using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    // Architectural modules are measured in metres. The ceiling is drawn only
    // from below so the gameplay camera sees a cut section at every zoom level.
    public static class RoaCircuitEnvelope
    {
        internal const string Folder = "Assets/Art/Kromka/CircuitEnvelope/";
        const string Concrete = "Assets/ThirdParty/PolyHaven/ConcreteWall009/concrete_wall_009_diff_2k.jpg";
        const string Flooring = "Assets/ThirdParty/OpenGameArt/MajadroidApocalypticBuildings/Textures/Concrete031_1K_Color.jpg";
        static readonly Dictionary<string,Material> palette = new Dictionary<string,Material>();
        public static void BakeAndVerify()
        {
            try
            {
                string repository=System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath,"../.."));
                string recipe=System.IO.Path.Combine(repository,"data/kromka/room-appearance-layouts/coreLabCircuit.json");
                RoaRoomAppearanceBaker.Bake(repository,Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(recipe)));
                Environment.SetEnvironmentVariable("ROA_ROOM_IDS","coreLabCircuit");
                RoaRoomAppearanceProbe.Run();
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        internal static void Build()
        {
            palette.Clear();
            Paint("Concrete",new Color(.57f,.57f,.52f),Concrete,.05f);
            Paint("Slab",new Color(.56f,.54f,.48f),Flooring,.09f);
            Paint("LowerWall",new Color(.33f,.42f,.40f),Concrete,.18f);
            Paint("Iron",new Color(.17f,.20f,.19f),Concrete,.32f);
            Paint("Duct",new Color(.44f,.47f,.46f),Concrete,.38f);
            Paint("Void",new Color(.075f,.085f,.086f),null,.08f);
            Paint("Copper",new Color(.63f,.31f,.15f),Concrete,.45f);
            Paint("Safety",new Color(.93f,.64f,.17f),Concrete,.22f);
            Paint("Sign",Color.white,Folder+"Wayfinding.png",.24f);
            Paint("Glass",new Color(.20f,.32f,.34f),null,.87f);
            Emitter("Lamp","CircuitStrip",new Color(.76f,.89f,.94f),2.7f);
            Emitter("Amber","CircuitPilot",new Color(1f,.55f,.18f),2.3f);
            Make("Perimeter",m=>Wall(m,12.5f,7.05f,true));
            Make("Partition",m=>Wall(m,8,3.75f,false));
            Make("Bulkhead",Bulkhead);
            Make("EntryBulkhead",EntryBulkhead);
            Make("VestibuleTail",m=>Wall(m,3.5f,3.75f,false));
            Make("ExitSill",m=>ExitSill(m,2.9f,.9f));
            Make("Operator",Operator);
            Make("LightGallery",LightGallery);
            Make("Crane",Crane);
            Make("Deck",Deck);
            Make("Ceiling",Ceiling,false);
            Make("TestBed",TestBed);
            Make("Feed",Feed);
            Make("FanBank",FanBank);
            Make("Entry",m=>Plate(m,1,0,3.1f,0,4.6f));
            Make("Archive",m=>Plate(m,5,0,2.85f,0,3.6f));
            Make("Vent",m=>Plate(m,6,0,2.83f,0,3.6f));
            Make("BoardA",m=>BoardSign(m,3));
            Make("BoardB",m=>BoardSign(m,4));
        }
        internal static void VerifyEnclosure(Transform root)
        {
            var faces=new List<MeshCollider>();
            bool backfaces=Physics.queriesHitBackfaces;
            try
            {
                Physics.queriesHitBackfaces=false;
                foreach(var mesh in root.GetComponentsInChildren<MeshFilter>())
                    if(mesh.sharedMesh && mesh.sharedMesh.name=="Ceiling")
                    {
                        var witness=mesh.gameObject.AddComponent<MeshCollider>();
                        witness.sharedMesh=mesh.sharedMesh;faces.Add(witness);
                    }
                Physics.SyncTransforms();
                for(int x=-37;x<=37;x+=2)for(int z=-37;z<=37;z+=2)
                {
                    var up=new Ray(new Vector3(x,1.75f,z),Vector3.up);
                    var down=new Ray(new Vector3(x,12f,z),Vector3.down);
                    if(!faces.Any(f=>f.Raycast(up,out _,6))||faces.Any(f=>f.Raycast(down,out _,7)))
                        throw new InvalidOperationException("Missing ceiling or obstructed overhead camera at "+up.origin);
                }
                foreach(var direction in new[]{Vector3.forward,Vector3.back,Vector3.right,Vector3.left})
                    for(int step=-37;step<=37;step+=2)
                    {
                        Vector3 near=direction*36+Vector3.Cross(direction,Vector3.up)*step+Vector3.up*5.5f;
                        if(!Physics.Raycast(near,direction,2.1f))throw new InvalidOperationException("Open exterior wall at "+near);
                    }
                foreach(string name in new[]{"room_coreLabCircuit_load_bank","node_a","node_b"})
                {
                    var marker=root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>().Single(m=>m.StableObjectId==name);
                    var body=marker.GetComponentsInChildren<BoxCollider>().Single(c=>c.enabled && !c.isTrigger);
                    if(!body.Raycast(new Ray(body.bounds.center-Vector3.forward*4,Vector3.forward),out _,4))
                        throw new InvalidOperationException("Missing machine body collision at "+name);
                }
                Debug.Log("[CIRCUIT] Enclosure verified at 1444 tile centres and 152 outer wall samples.");
            }
            finally
            {
                Physics.queriesHitBackfaces=backfaces;
                foreach(var face in faces)UnityEngine.Object.DestroyImmediate(face);
            }
        }
        static void Paint(string key,Color tint,string texture,float smooth)
        {
            string path=Folder+key+".mat";
            var mat=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(!mat){mat=new Material(Shader.Find("Universal Render Pipeline/Lit"));AssetDatabase.CreateAsset(mat,path);}
            mat.SetColor("_BaseColor",tint);
            mat.SetTexture("_BaseMap",texture==null?null:AssetDatabase.LoadAssetAtPath<Texture2D>(texture));
            mat.SetFloat("_Smoothness",smooth);
            mat.SetFloat("_Metallic",key=="Copper"||key=="Duct"||key=="Glass"?.36f:.06f);
            EditorUtility.SetDirty(mat);palette[key]=mat;
        }
        static void Emitter(string key,string asset,Color colour,float power)
        {
            Paint(asset,colour,null,.18f);
            var mat=palette[asset];
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor",colour*power);
            mat.globalIlluminationFlags=MaterialGlobalIlluminationFlags.RealtimeEmissive;
            EditorUtility.SetDirty(mat);palette[key]=mat;
        }
        sealed class Part
        {
            public readonly List<Vector3> vertices=new List<Vector3>();
            public readonly List<Vector2> uv=new List<Vector2>();
            public readonly Dictionary<string,List<int>> groups=new Dictionary<string,List<int>>();
            public readonly List<Bounds> solids=new List<Bounds>();
            public void Face(string material,Vector3 a,Vector3 b,Vector3 c,Vector3 d,Rect? mapped=null)
            {
                var rect=mapped??new Rect(0,0,Vector3.Distance(a,d)/3.2f,Vector3.Distance(a,b)/3.2f);
                int start=vertices.Count;vertices.AddRange(new[]{a,b,c,d});
                uv.AddRange(new[]{new Vector2(rect.xMin,rect.yMin),new Vector2(rect.xMin,rect.yMax),new Vector2(rect.xMax,rect.yMax),new Vector2(rect.xMax,rect.yMin)});
                if(!groups.TryGetValue(material,out var indices))groups[material]=indices=new List<int>();
                indices.AddRange(new[]{start,start+1,start+2,start,start+2,start+3});
            }
            public void Box(string k,float x,float y,float z,float w,float h,float d,bool solid=false)
            {
                float l=x-w/2,r=x+w/2,b=y-h/2,t=y+h/2,f=z-d/2,n=z+d/2;
                var a=V(l,b,f);var bb=V(l,t,f);var c=V(r,t,f);var dd=V(r,b,f);
                var e=V(l,b,n);var g=V(l,t,n);var i=V(r,t,n);var j=V(r,b,n);
                Face(k,a,bb,c,dd);Face(k,j,i,g,e);Face(k,e,g,bb,a);Face(k,dd,c,i,j);
                Face(k,bb,g,i,c);Face(k,e,a,dd,j);
                if(solid)solids.Add(new Bounds(V(x,y,z),V(w,h,d)));
            }
            public void Pipe(string k,Vector3 a,Vector3 b,float radius,int sides=10)
            {
                Vector3 axis=(b-a).normalized;
                Vector3 e=Vector3.Cross(axis,Mathf.Abs(axis.y)>.9f?Vector3.forward:Vector3.up).normalized;
                Vector3 f=Vector3.Cross(axis,e);
                Vector3 Rim(int i)=>radius*(Mathf.Cos(i*2*Mathf.PI/sides)*e+Mathf.Sin(i*2*Mathf.PI/sides)*f);
                for(int i=0;i<sides;i++)Face(k,a+Rim(i+1),b+Rim(i+1),b+Rim(i),a+Rim(i));
            }
        }
        static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
        static void Make(string key,Action<Part> draw,bool shadows=true)
        {
            Part p=new Part();draw(p);
            string path=Folder+key+".asset";var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(!mesh){mesh=new Mesh();AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
            mesh.name=key;mesh.SetVertices(p.vertices);mesh.SetUVs(0,p.uv);mesh.subMeshCount=p.groups.Count;
            int sub=0;foreach(var tri in p.groups.Values)mesh.SetTriangles(tri,sub++);
            mesh.RecalculateNormals();mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);
            var go=new GameObject(key);
            try
            {
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                var rd=go.AddComponent<MeshRenderer>();rd.sharedMaterials=p.groups.Keys.Select(k=>palette[k]).ToArray();
                if(!shadows)rd.shadowCastingMode=ShadowCastingMode.Off;
                foreach(var bounds in p.solids){var box=go.AddComponent<BoxCollider>();box.center=bounds.center;box.size=bounds.size;}
                PrefabUtility.SaveAsPrefabAsset(go,Folder+key+".prefab");
            }
            finally{UnityEngine.Object.DestroyImmediate(go);}
        }
        static void LightBar(Part m,float x,float y,float z)
        {
            m.Box("Iron",x,y,z,2.7f,.34f,.24f);m.Box("Lamp",x,y,z-.13f,2.50f,.16f,.04f);
            for(int i=-3;i<=3;i++)m.Box("Iron",x+i*.36f,y,z-.165f,.045f,.24f,.05f);
        }
        static void Plate(Part m,int index,float x,float y,float z,float width)
        {
            float h=width*.19f;
            m.Box("Iron",x,y,z,width+.08f,h+.08f,.09f);
            float f=z-.05f;m.Face("Sign",V(x-width/2,y-h/2,f),V(x-width/2,y+h/2,f),V(x+width/2,y+h/2,f),V(x+width/2,y-h/2,f),new Rect(.002f,1-(index+1)/8f+.001f,.996f,.123f));
        }
        static void BoardSign(Part m,int index)
        {
            foreach(float x in new[]{-1.14f,1.14f})m.Box("Iron",x,2.68f,.03f,.07f,.52f,.07f);
            Plate(m,index,0,2.94f,0,3.2f);
        }
        static void Wall(Part m,float width,float height,bool outer)
        {
            m.Box("Concrete",0,height*.5f,0,width,height,.66f,true);
            m.Box("LowerWall",0,.95f,-.33f,width,1.88f,.14f);
            m.Box("Iron",0,.20f,-.41f,width,.24f,.14f);
            m.Box("Concrete",0,height-.20f,0,width,.4f,1.02f);
            foreach(float x in new[]{-width*.25f,width*.25f})
            {
                m.Box("Concrete",x,height/2,-.48f,.48f,height,.6f);
                m.Box("LowerWall",x,.92f,-.54f,.50f,1.8f,.56f);
                m.Box("Duct",x,height-.82f,-.78f,.50f,.45f,.50f);
                for(int k=0;k<2;k++)m.Box("Iron",x+(k==0?-.16f:.16f),2.35f,-.79f,.055f,.11f,.04f);
            }
            float py=outer?4.2f:2.8f;
            for(int i=0;i<2;i++)
                m.Pipe(i==0?"Duct":"Copper",V(-width/2,py+i*.34f,-.82f),V(width/2,py+i*.34f,-.82f),i==0?.16f:.095f);
            for(int i=-1;i<=1;i++)m.Box("Iron",i*width*.40f,py+.17f,-.81f,.13f,.75f,.45f);
            if(outer)m.Box("Duct",0,5.92f,-.64f,width,.62f,.64f);
            LightBar(m,0,outer?3.12f:2.13f,-.48f);
        }
        static void EntryBulkhead(Part m)
        {
            Bulkhead(m);
            // Inner ends meet the jambs at 3.65 m; outer ends overlap the
            // longitudinal concrete walls whose centre lines are at +/-6 m.
            foreach(int side in new[]{-1,1})
            {
                float x=side*4.83f;
                m.Box("Concrete",x,1.875f,0,2.40f,3.75f,.92f,true);
                foreach(float face in new[]{-.46f,.46f})
                {
                    m.Box("LowerWall",x,.93f,face,2.35f,1.84f,.07f);
                    m.Box("Iron",x,.19f,face*1.09f,2.35f,.22f,.065f);
                }
                m.Box("Concrete",x,3.67f,0,2.4f,.18f,1.02f);
            }
        }

        internal static void BuildExteriorSill()
        {
            foreach(string key in new[]{"Iron","Safety","Duct"})
                palette[key]=AssetDatabase.LoadAssetAtPath<Material>(Folder+key+".mat");
            Make("ExteriorSill",m=>ExitSill(m,1.4f,.6f));
        }

        static void ExitSill(Part m,float width,float depth)
        {
            // Recessed steel joint with painted corner ticks marking the
            // interaction footprint. All markings lie below ankle height.
            m.Box("Iron",0,.055f,0,width,.025f,.16f);
            foreach(int side in new[]{-1,1})
            {
                foreach(int end in new[]{-1,1})
                {
                    m.Box("Safety",side*(width/2-.14f),.057f,end*(depth/2-.025f),.28f,.014f,.05f);
                    m.Box("Safety",side*(width/2-.025f),.057f,end*(depth/2-.115f),.05f,.014f,.13f);
                }
                m.Box("Duct",side*(width/2-.18f),.073f,0,.07f,.012f,.07f);
            }
        }

        static void Bulkhead(Part m)
        {
            for(int side=-1;side<=1;side+=2)
            {
                float x=side*3.10f;m.Box("Concrete",x,2.25f,0,1.1f,4.5f,1.4f,true);
                m.Box("LowerWall",x,1.0f,-.72f,1.12f,1.98f,.12f);
                m.Box("Iron",side*2.60f,2.1f,0,.24f,4.15f,1.52f);
                m.Box("Safety",side*2.60f,1.1f,-.76f,.24f,.84f,.045f);
                m.Box("Amber",x,2.7f,-.76f,.14f,.24f,.06f);
            }
            m.Box("Iron",0,4.18f,0,7.2f,.42f,1.52f);
            m.Box("Concrete",0,4.55f,0,7.3f,.33f,1.62f);
            LightBar(m,0,4.12f,-.74f);
        }
        static void Deck(Part m)
        {
            // One 19m tile, repeated on the construction grid. Broken-up UVs
            // keep the aggregate readable at game scale without extra objects.
            for(int i=0;i<4;i++)for(int j=0;j<4;j++)
            {
                float x=-9.5f+i*4.75f,z=-9.5f+j*4.75f;
                float xx=x+4.75f,zz=z+4.75f;
                m.Face("Slab",V(x,.026f,z),V(x,.026f,zz),V(xx,.026f,zz),V(xx,.026f,z),
                    new Rect((i*.37f+j*.16f)%1,(i*.23f+j*.41f)%1,1.3f,1.3f));
                m.Box("Iron",x+.014f,.031f,z+2.375f,.026f,.003f,4.75f);
                m.Box("Iron",x+2.375f,.031f,z+.014f,4.75f,.003f,.026f);
            }
            m.Box("Iron",-5.1f,.04f,0,.53f,.016f,19);
            for(int n=0;n<95;n++)m.Box("Duct",-5.1f,.055f,-9.4f+n*.20f,.40f,.014f,.064f);
        }
        static void Ceiling(Part m)
        {
            m.Face("Iron",V(-9.5f,7.05f,9.5f),V(-9.5f,7.05f,-9.5f),V(9.5f,7.05f,-9.5f),V(9.5f,7.05f,9.5f));
            // Downward-facing flanges and duct cladding retain the covered
            // volume from interior angles without crossing an overhead sightline.
            for(int i=-1;i<=1;i++)
            {
                float z=i*6f;
                m.Face("Duct",V(-9.5f,6.7f,z+.18f),V(-9.5f,6.7f,z-.18f),V(9.5f,6.7f,z-.18f),V(9.5f,6.7f,z+.18f));
            }
            m.Face("Void",V(-2.1f,6.66f,.33f),V(-2.1f,6.66f,-.33f),V(2.1f,6.66f,-.33f),V(2.1f,6.66f,.33f));
            foreach(float z in new[]{-.13f,.13f})
                for(int i=0;i<8;i++)
                {
                    float x=-1.98f+i*.5f;
                    m.Face("Lamp",V(x,6.64f,z+.055f),V(x,6.64f,z-.055f),V(x+.45f,6.64f,z-.055f),V(x+.45f,6.64f,z+.055f));
                }
        }
        static void LightGallery(Part m)
        {
            Wall(m,8,6.85f,false);
            m.Box("Iron",0,4.87f,-.64f,6.48f,1.38f,.32f);
            m.Box("Lamp",0,4.87f,-.82f,6.23f,1.13f,.054f);
            for(int i=0;i<5;i++)m.Box("Duct",0,4.38f+i*.24f,-.91f,6.32f,.1f,.22f);
            foreach(float x in new[]{-2.08f,0f,2.08f})m.Box("Iron",x,4.86f,-.96f,.085f,1.22f,.24f);
        }
        static void Operator(Part m)
        {
            m.Box("Concrete",0,3.01f,1.75f,10.8f,6.02f,.55f,true);
            m.Box("LowerWall",0,1.13f,0,10.8f,2.26f,.48f,true);
            m.Box("Iron",0,2.26f,-.04f,10.9f,.13f,.70f);
            m.Box("Iron",0,4.38f,0,10.9f,.18f,.48f);
            for(int i=-3;i<=3;i++)
            {
                float x=i*1.46f;m.Box("Iron",x,3.3f,0,.11f,2.10f,.19f);
                if(i<3)
                {
                    m.Box("Glass",x+.73f,4.14f,.03f,1.34f,.29f,.06f);
                    m.Box("Duct",x+.74f,3.98f,-.01f,1.34f,.045f,.048f);
                    m.Box("LowerWall",x+.73f,3.06f,1.4f,1.26f,1.36f,.17f);
                    for(int j=0;j<4;j++)m.Box(j%3==0?"Amber":"Iron",x+.28f+j*.25f,3.42f,1.29f,.10f,.12f,.06f);
                    m.Box("Duct",x+.71f,2.67f,.88f,1.42f,.11f,.44f);
                }
            }
            m.Box("Concrete",0,5.13f,0,11.16f,1.48f,1f);
            Plate(m,0,0,5.10f,-.52f,7.3f);
            foreach(int side in new[]{-1,1})
            {
                m.Box("Concrete",side*5.45f,2.93f,.79f,.62f,5.86f,2.55f,true);
                m.Box("Amber",side*4.72f,4.92f,-.54f,.24f,.33f,.08f);
                m.Box("Amber",side*2.7f,3.92f,1.36f,1.18f,.10f,.12f);
            }
        }
        static void Crane(Part m)
        {
            for(int s=-1;s<=1;s+=2)
            {
                float x=s*6.7f;
                m.Box("Iron",x,2.68f,0,.40f,5.36f,.46f,true);
                m.Box("Safety",x,.87f,0,.43f,1.74f,.49f);
                m.Box("Iron",x,.12f,0,.80f,.24f,.80f);
            }
            m.Box("Safety",0,5.30f,0,13.9f,.64f,.28f);
            foreach(float y in new[]{5.01f,5.64f})m.Box("Iron",0,y,0,14.14f,.11f,.67f);
            for(int i=-6;i<=6;i++)m.Box("Safety",i,5.3f,-.18f,.09f,.55f,.12f);
            m.Box("Iron",2.7f,5.01f,0,1.42f,.57f,.92f);
            m.Pipe("Iron",V(2.53f,4.9f,0),V(2.53f,3.85f,0),.034f);
            m.Pipe("Iron",V(2.84f,4.9f,0),V(2.84f,3.85f,0),.034f);
            m.Box("Safety",2.68f,3.79f,0,.48f,.3f,.3f);
        }
        static void TestBed(Part m)
        {
            m.Box("Void",0,.085f,0,11.3f,.10f,5.7f);
            for(int i=-34;i<=34;i++)m.Box("Iron",i*.158f,.15f,0,.048f,.10f,5.42f);
            foreach(float z in new[]{-2.72f,2.72f})
            {
                m.Box("Safety",0,.14f,z,11.5f,.18f,.15f);
                // Keep open access in each rail to service the rig.
                foreach(float x in new[]{-3.72f,3.72f})
                {
                    for(int i=-1;i<=1;i++)m.Box("Safety",x+i*.85f,.64f,z,.072f,1.05f,.072f);
                    foreach(float y in new[]{.58f,1.13f})m.Pipe("Safety",V(x-.86f,y,z),V(x+.86f,y,z),.045f);
                    m.solids.Add(new Bounds(V(x,.56f,z),V(1.8f,1.05f,.12f)));
                }
            }
        }
        static void Feed(Part m)
        {
            // Paired floor busbars, carried on insulated saddles.
            m.Box("Void",0,.068f,0,6.3f,.06f,1.05f);
            foreach(float z in new[]{-.23f,.23f})
            {
                m.Pipe("Copper",V(-3.15f,.23f,z),V(3.15f,.23f,z),.125f);
                foreach(float x in new[]{-2.5f,0,2.5f})
                {m.Box("Iron",x,.115f,z,.22f,.14f,.37f);m.Box("Duct",x,.32f,z,.09f,.075f,.27f);}
            }
        }
        static void FanBank(Part m)
        {
            m.Box("LowerWall",0,1.55f,0,5.65f,3.1f,1.0f,true);
            m.Box("Iron",0,1.68f,-.53f,5.25f,2.36f,.15f);
            foreach(float x in new[]{-1.27f,1.27f}){
                m.Box("Void",x,1.7f,-.63f,2.32f,1.91f,.1f);
                for(int i=0;i<10;i++)m.Box("Duct",x,.9f+i*.177f,-.70f,2.18f,.068f,.17f);
                m.Box("Iron",x,1.7f,-.8f,.08f,1.85f,.08f);
            }
            LightBar(m,0,3.08f,-.4f);
        }
    }
}
