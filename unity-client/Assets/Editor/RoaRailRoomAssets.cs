using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Separate architectural parts. Imported railway models retain their original TRS and cross-section.
    public static class RoaRailRoomAssets
    {
        const string Folder="Assets/Art/Kromka/RailRooms";
        static GameObject _root;
        static readonly Dictionary<string,Material> _materials=new Dictionary<string,Material>();
        public static void BuildAssets()
        {
            EnsureFolder(Folder);_materials.Clear();
            Build("RailFoundation12",()=>RailFoundation(false));
            Build("RailFoundationCurve9",()=>RailFoundation(true));
            Build("ConcourseFloor12",()=>Floor(12,12));
            Build("ServiceWalk12",()=>Floor(6,12));
            Build("StationApron12",()=>Floor(4,12));
            // The original boarding slab has a short cantilever over the excavated rail bed.
            // This toe begins at rail-local X=1.75, outside the protected +/-1.7 m interval.
            Build("StationCantileverToe12",()=>Box("BoardingCantileverSupport",new Vector3(0,-.36f,0),new Vector3(1,.36f,12),Concrete));
            Build("ConcoursePier",()=>
            {
                Box("BuriedFoot",new Vector3(0,.05f,0),new Vector3(1.7f,.2f,1.7f),Concrete);
                Box("ReinforcedPier",new Vector3(0,3.1f,0),new Vector3(1.25f,6.3f,1.25f),Concrete);
                Box("SpringingCap",new Vector3(0,6.35f,0),new Vector3(1.8f,.4f,1.8f),Concrete);
                foreach(int side in new[]{-1,1})Box("SteelBrace"+side,new Vector3(side*.64f,2.8f,0),new Vector3(.07f,5.7f,.26f),Steel,false);
                Box("RouteBand",new Vector3(0,1.25f,-.64f),new Vector3(.95f,.17f,.025f),Warning,false);
            });
            Build("ConcourseArch",()=>Arch(36));Build("StationArch",()=>Arch(22.4f));
            Build("ConcourseBrokenRoof",()=>BrokenRoof(36));Build("StationBrokenRoof",()=>BrokenRoof(22.4f));
            Build("RuinedWall4",()=>
            {
                Box("WallFoot",new Vector3(0,.02f,0),new Vector3(.65f,.14f,4),Concrete);
                for(int i=0;i<4;i++)Box("BrokenPanel"+i,new Vector3(0,.55f+i*.18f,-1.5f+i),new Vector3(.48f,1.2f+i*.36f,.98f),Concrete);
                for(int i=0;i<5;i++)Box("ExposedRebar"+i,new Vector3(.1f,1.5f+i*.13f,-1.5f+i*.7f),new Vector3(.025f,.9f,.025f),Steel,false);
            });
            Build("ExcavatedHallWall12",()=>
            {
                for(int i=0;i<6;i++)
                {
                    float h=5.2f+(i%3)*.65f;
                    Box("BrokenRetainingPanel"+i,new Vector3(0,h*.5f-.05f,-5+i*2),new Vector3(.65f,h,1.95f),Concrete);
                    Box("ExposedStratum"+i,new Vector3(.46f,h*.42f,-5+i*2),new Vector3(.55f,h*.83f,1.98f),Rock);
                    Box("WaterStain"+i,new Vector3(-.335f,h*.35f,-5+i*2),new Vector3(.015f,h*.65f,.25f+i*.09f),Dark,false);
                }
            });
            Build("GallerySideWall4",GalleryWall);
            Build("GalleryArch26",()=>TunnelArch(26));
            Build("StationGalleryArch24",()=>TunnelArch(24));
            Build("RingArch14",()=>TunnelArch(14));
            Build("ServiceArch8",()=>TunnelArch(8));
            Build("GalleryCeilingFragment",()=>CeilingFragment(26));
            Build("StationCeilingFragment",()=>CeilingFragment(24));
            Build("RingCeilingFragment",()=>CeilingFragment(14));
            Build("ServiceCeilingFragment",()=>CeilingFragment(8));
            AssetDatabase.SaveAssets();
            Debug.Log("[RAIL ROOM ASSETS] Built dedicated railway foundations and underground transport architecture; shared industrial materials untouched.");
        }
        public static void Run()
        {
            try{BuildAssets();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void EnsureFolder(string folder)
        {
            string current="Assets";foreach(string part in folder.Substring(7).Split('/')){string next=current+"/"+part;if(!AssetDatabase.IsValidFolder(next))AssetDatabase.CreateFolder(current,part);current=next;}
        }
        static void Build(string name,Action build)
        {
            _root=new GameObject("Kromka_"+name);
            try{build();PrefabUtility.SaveAsPrefabAsset(_root,Folder+"/Kromka_"+name+".prefab");}
            finally{Object.DestroyImmediate(_root);_root=null;}
        }
        static Material Surface(string key,string preset,Color tint,float tile=1)
        {
            if(_materials.TryGetValue(key,out var cached))return cached;
            string file=Folder+"/RailRoom_"+key+".mat";
            Material material=AssetDatabase.LoadAssetAtPath<Material>(file);
            Material recipe=RealmOfAshes.World.RoaGroundTextures.CreateMaterial(preset,"RailRoom_"+key,false);
            if(recipe==null)throw new InvalidOperationException("Missing textured railway surface: "+preset);
            try
            {
                if(material==null){material=new Material(recipe){name="RailRoom_"+key};AssetDatabase.CreateAsset(material,file);}
                else{material.shader=recipe.shader;material.CopyPropertiesFromMaterial(recipe);}
                material.SetFloat("_MacroStrength",0);material.SetFloat("_GroundTiling",tile);material.SetFloat("_GroundSaturation",.45f);
                material.SetColor("_BaseColor",tint);EditorUtility.SetDirty(material);_materials[key]=material;return material;
            }
            finally{Object.DestroyImmediate(recipe);}
        }
        static Material Concrete=>Surface("AgedTunnelConcrete","wet_concrete",new Color(.75f,.76f,.7f),2.3f);
        static Material Gravel
        {
            get
            {
                // World-space metres cover both the native top skin and its broad shoulders.
                var material=Surface("TrackAggregate","rockyHills",new Color(.58f,.64f,.68f),.65f);
                material.SetFloat("_NormalStrength",2);material.SetFloat("_DrySmoothness",.03f);material.SetFloat("_GroundPrints",0);
                material.SetFloat("_GrainMacroContrast",1);material.SetFloat("_GroundSaturation",.18f);EditorUtility.SetDirty(material);return material;
            }
        }
        static Material Rock=>Surface("ExcavatedRock","chalk",new Color(.54f,.52f,.46f),1.8f);
        static Material Steel=>Surface("LocalOxidisedSteel","wet_concrete",new Color(.24f,.27f,.26f),1.4f);
        static Material Dark=>Surface("TunnelDamp","wet_concrete",new Color(.17f,.2f,.19f),1.4f);
        static Material Warning=>Surface("RouteOchre","wet_concrete",new Color(1.08f,.85f,.29f),2);
        static Material Pebble=>LocalLit("RailStone",new Color(.37f,.41f,.44f),Color.black);
        static Material BlueLight=>LocalLit("EmergencyBlue",new Color(.14f,.52f,.72f),new Color(.15f,1.1f,1.9f));
        static Material LocalLit(string key,Color color,Color emission)
        {
            if(_materials.TryGetValue(key,out var cached))return cached;
            string file=Folder+"/RailRoom_"+key+".mat";var material=AssetDatabase.LoadAssetAtPath<Material>(file);
            if(material==null){material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="RailRoom_"+key};AssetDatabase.CreateAsset(material,file);}
            material.SetColor("_BaseColor",color);material.SetFloat("_Smoothness",.07f);material.SetFloat("_Metallic",0);
            material.SetColor("_EmissionColor",emission);if(emission.maxColorComponent>0)material.EnableKeyword("_EMISSION");else material.DisableKeyword("_EMISSION");
            material.globalIlluminationFlags=MaterialGlobalIlluminationFlags.BakedEmissive;EditorUtility.SetDirty(material);_materials[key]=material;return material;
        }
        static void GalleryWall()
        {
            Box("BuriedWallFoot",new Vector3(0,-.005f,0),new Vector3(.8f,.09f,4),Concrete);
            Box("RetainingWall",new Vector3(0,2.38f,0),new Vector3(.65f,4.86f,4),Concrete);
            Box("VaultSpringing",new Vector3(0,4.93f,0),new Vector3(.95f,.24f,4),Concrete);
            foreach(int side in new[]{-1,1})
            {
                Box("DampFoot"+side,new Vector3(side*.333f,.35f,0),new Vector3(.014f,.72f,4),Dark,false);
                Box("ServiceCable"+side,new Vector3(side*.36f,3.72f,0),new Vector3(.09f,.12f,4),Steel,false);
                Box("EmergencyWayfinding"+side,new Vector3(side*.37f,2.82f,0),new Vector3(.04f,.045f,2.65f),BlueLight,false);
            }
            Box("ConcreteVerticalJoint",new Vector3(-.335f,2.42f,1.96f),new Vector3(.014f,4.8f,.035f),Dark,false);
        }
        static void TunnelArch(float width)
        {
            // The side walls carry the rib; all colliding overhead geometry starts above 5 m.
            foreach(int side in new[]{-1,1})Box("WallToVaultSpring"+side,new Vector3(side*(width*.5f-.5f),5.24f,0),new Vector3(1,.7f,.5f),Concrete);
            for(int i=0;i<16;i++)
            {
                float x=-width*.5f+(i+.5f)*width/16,h=5.18f+1.6f*(1-Mathf.Pow(x/(width*.5f),2));
                Box("ConnectedVaultRib"+i,new Vector3(x,h,0),new Vector3(width/16+.035f,.3f,.5f),Concrete);
            }
            foreach(int side in new[]{-1,1})Box("CeilingBlueServiceLight"+side,new Vector3(side*(width*.5f-1.15f),5.14f,0),new Vector3(1.2f,.075f,.15f),BlueLight,false);
        }
        static void CeilingFragment(float width)
        {
            // Separate roof roots use cutaway; broken edge strips leave the middle of the route readable.
            foreach(int side in new[]{-1,1})for(int part=0;part<2;part++)
            {
                float w=width*.22f,z=-2.7f+part*5.2f;
                Box("SurvivingTunnelCeiling"+side+part,new Vector3(side*(width*.5f-w*.5f),6.22f+.12f*part,z),new Vector3(w,.18f,4.6f-part*.4f),Concrete,false);
                Box("CeilingFractureRebar"+side+part,new Vector3(side*(width*.5f-w),6.13f,z),new Vector3(.045f,.09f,5.0f),Steel,false);
                Box("BlueCeilingStrip"+side+part,new Vector3(side*(width*.5f-w*.55f),6.1f,z),new Vector3(.1f,.04f,3.1f),BlueLight,false);
            }
        }
        static GameObject Box(string name,Vector3 at,Vector3 size,Material material,bool collide=true)
        {
            var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;go.transform.SetParent(_root.transform,false);go.transform.localPosition=at;go.transform.localScale=size;go.GetComponent<Renderer>().sharedMaterial=material;
            if(!collide)Object.DestroyImmediate(go.GetComponent<Collider>());return go;
        }
        static void Floor(float width,float length)
        {
            Box("ConcreteBed",new Vector3(0,-.075f,0),new Vector3(width,.08f,length),Concrete,false);
            for(int i=0;i<4;i++)Box("PanelJoint"+i,new Vector3(0,-.033f,-4.5f+i*3),new Vector3(width,.003f,.035f),Dark,false);
            foreach(int side in new[]{-1,1})
            {
                Box("WalkEdge"+side,new Vector3(side*(width*.5f-.28f),-.031f,0),new Vector3(.09f,.005f,length),Warning,false);
                Box("DrainSlot"+side,new Vector3(side*(width*.5f-.08f),-.032f,0),new Vector3(.08f,.004f,length),Dark,false);
            }
        }
        static void Arch(float width)
        {
            // The independent piers carry this clear overhead rib; no low transverse collider crosses the route.
            for(int i=0;i<12;i++)
            {
                float x=-width*.5f+(i+.5f)*width/12,curve=1-Mathf.Pow(x/(width*.5f),2);
                Box("VaultRib"+i,new Vector3(x,6.4f+curve*1.6f,0),new Vector3(width/12+.03f,.32f,.6f),Concrete);
                if(i%3==0)Box("ServiceLuminaire"+i,new Vector3(x,6.17f+curve*1.6f,-.05f),new Vector3(.8f,.08f,.25f),Warning,false);
            }
            foreach(int side in new[]{-1,1})Box("HighCableTray"+side,new Vector3(side*(width*.5f-2),5.9f,0),new Vector3(.4f,.12f,4),Steel,false);
        }
        static void BrokenRoof(float width)
        {
            // Missing middle panels expose gameplay from the overhead camera; the remainder has standard roof cutaway semantics.
            for(int side=-1;side<=1;side+=2)for(int part=0;part<3;part++)
            {
                float w=width*.17f,x=side*(width*.5f-w*.5f),z=-4+part*4;
                Box("SurvivingVaultPanel"+side+part,new Vector3(x,7.2f-part*.15f,z),new Vector3(w,.22f,3.5f-part*.25f),Concrete,false);
                Box("BrokenSteelTie"+side+part,new Vector3(x-side*w*.4f,7.0f-part*.15f,z),new Vector3(.06f,.12f,4.1f),Steel,false);
            }
        }
        sealed class NativeRailFrame
        {
            public Vector3 offset;
            public float ballastBottom,ballastTop,sleeperBottom;
        }
        static NativeRailFrame ReadNativeRailFrame(bool curved)
        {
            string file="Assets/Art/Kromka/SiteInfrastructure/Kromka_"+(curved?"RailCurve9":"ServiceRail")+".prefab";
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(file);
            if(asset==null)throw new InvalidOperationException("Missing native rail cross-section "+file);
            var temporary=(GameObject)PrefabUtility.InstantiatePrefab(asset);
            try
            {
                temporary.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                Bounds bounds=new Bounds();bool first=true;
                foreach(Renderer renderer in temporary.GetComponentsInChildren<Renderer>(true))
                {
                    if(first){bounds=renderer.bounds;first=false;}else bounds.Encapsulate(renderer.bounds);
                }
                if(first)throw new InvalidOperationException("Native railway visual has no renderer "+file);
                // This is the existing SiteInfrastructure Native normalization, read without changing that asset or helper.
                var offset=new Vector3(-bounds.center.x,-bounds.min.y,-bounds.center.z);
                float ballastBottom=float.PositiveInfinity,ballastTop=float.NegativeInfinity,sleeperBottom=float.PositiveInfinity;
                foreach(MeshFilter filter in temporary.GetComponentsInChildren<MeshFilter>(true))
                {
                    bool ballast=filter.name.Contains("Ballast"),sleeper=filter.name.Contains("Sleeper");if(!ballast&&!sleeper)continue;
                    foreach(Vector3 vertex in filter.sharedMesh.vertices)
                    {
                        float y=filter.transform.TransformPoint(vertex).y+offset.y-.25f;
                        if(ballast){ballastBottom=Mathf.Min(ballastBottom,y);ballastTop=Mathf.Max(ballastTop,y);}
                        else sleeperBottom=Mathf.Min(sleeperBottom,y);
                    }
                }
                if(float.IsInfinity(ballastBottom)||float.IsInfinity(sleeperBottom))throw new InvalidOperationException("Native rail contact faces unavailable "+file);
                Debug.Log("[RAIL FOUNDATION FRAME] "+file+" normalizedXZ="+new Vector2(offset.x,offset.z)+" ballast="+ballastBottom+".."+ballastTop+" sleeperFoot="+sleeperBottom);
                return new NativeRailFrame{offset=new Vector3(offset.x,0,offset.z),ballastBottom=ballastBottom,ballastTop=ballastTop,sleeperBottom=sleeperBottom};
            }
            finally{Object.DestroyImmediate(temporary);}
        }
        static void RailFoundation(bool curved)
        {
            // Use actual normalized native geometry; preserve the old rail marker and car transforms.
            var native=ReadNativeRailFrame(curved);const float foundationBottom=-.54f;float foundationTop=native.ballastBottom+.005f;
            const int segments=30;int count=curved?segments:1;
            Vector3 At(float t)=>curved?new Vector3(4.5f-9*Mathf.Cos(t),0,4.5f-9*Mathf.Sin(t)):Vector3.zero;
            for(int i=0;i<count;i++)
            {
                float t0=i*Mathf.PI*.5f/segments,t1=(i+1)*Mathf.PI*.5f/segments;
                Vector3 a=At(t0),b=At(t1),mid=(curved?(a+b)*.5f:Vector3.zero)+native.offset;
                Quaternion rotation=curved?Quaternion.LookRotation(b-a):Quaternion.identity;
                float length=curved?Vector3.Distance(a,b)+.05f:12;
                Part("BuriedRailBase"+i,new Vector3(0,(foundationBottom+foundationTop)*.5f,0),new Vector3(3.35f,foundationTop-foundationBottom,length),Concrete);
                Part("UnderSleeperAggregate"+i,new Vector3(0,(foundationTop+native.sleeperBottom)*.5f,0),new Vector3(3.3f,native.sleeperBottom-foundationTop,length),Gravel);
                foreach(int side in new[]{-1,1})
                {
                    Part("DrainageEdge"+side+"_"+i,new Vector3(side*2.75f,-.478f,0),new Vector3(.15f,.035f,length),Concrete);
                    Part("DrainageSlot"+side+"_"+i,new Vector3(side*2.61f,-.479f,0),new Vector3(.08f,.004f,length),Dark);
                }
                void Part(string name,Vector3 at,Vector3 size,Material mat){GameObject go=Box(name,mid+rotation*at,size,mat,false);go.transform.localRotation=rotation;}
            }
            RailSkin(curved,native);
        }
        static void SavedVisualMesh(string name,List<Vector3> vertices,List<int> triangles,Material material)
        {
            var mesh=new Mesh{name="RailRoom_"+name};if(vertices.Count>65535)mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);var uv=new List<Vector2>();foreach(var v in vertices)uv.Add(new Vector2(v.x,v.z));mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();
            string file=Folder+"/"+mesh.name+".asset";var existing=AssetDatabase.LoadAssetAtPath<Mesh>(file);
            if(existing==null)AssetDatabase.CreateAsset(mesh,file);else{EditorUtility.CopySerialized(mesh,existing);Object.DestroyImmediate(mesh);mesh=existing;EditorUtility.SetDirty(mesh);}
            var go=new GameObject(name);go.transform.SetParent(_root.transform,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
        }
        static void RailSkin(bool curved,NativeRailFrame native)
        {
            // A visual skin exposes gravel above the old flat ballast. Support boxes and native meshes stay unchanged.
            float skinY=native.ballastTop+.003f;int count=curved?120:48;
            Vector3 At(float t,float lateral,float y)
            {
                if(!curved)return new Vector3(lateral,y,-6+12*t)+native.offset;
                float angle=t*Mathf.PI*.5f;return new Vector3(4.5f-(9+lateral)*Mathf.Cos(angle),y,4.5f-(9+lateral)*Mathf.Sin(angle))+native.offset;
            }
            void Strip(string name,float left,float right,float leftY,float rightY)
            {
                var vertices=new List<Vector3>();var triangles=new List<int>();
                for(int i=0;i<=count;i++){vertices.Add(At((float)i/count,left,leftY));vertices.Add(At((float)i/count,right,rightY));}
                for(int i=0;i<count;i++){int a=i*2;triangles.AddRange(new[]{a,a+2,a+1,a+1,a+2,a+3});}
                SavedVisualMesh(name+"_"+curved,vertices,triangles,Gravel);
            }
            Strip("ContinuousNativeBallastSkin",-1.6f,1.6f,skinY,skinY);
            Strip("ContinuousBallastShoulderInner",-2.6f,-1.6f,-.505f,skinY);
            Strip("ContinuousBallastShoulderOuter",1.6f,2.6f,skinY,-.505f);
            float ShoulderY(Vector3 at)
            {
                float lateral=curved?new Vector2(at.x-native.offset.x-4.5f,at.z-native.offset.z-4.5f).magnitude-9:at.x-native.offset.x;
                return Mathf.Lerp(skinY,-.505f,Mathf.Clamp01((Mathf.Abs(lateral)-1.6f)));
            }
            Vector3 StoneFoot(Vector3 at){at.y=ShoulderY(at)+.001f;return at;}
            var stones=new List<Vector3>();var faces=new List<int>();int rows=curved?105:90;
            // Stone geometry covers the entire 5.2 m bed, not only the strip between sleepers.
            for(int row=0;row<rows;row++)for(int col=0;col<38;col++)
            {
                int seed=row*131+col*29+17;float jitter=(Mathf.Sin(seed*12.17f)*.5f+.5f),t=(row+.25f+.5f*jitter)/rows,lateral=-2.56f+(col+.25f+.5f*(1-jitter))*5.12f/38;
                Vector3 center=StoneFoot(At(t,lateral,skinY));float radius=.025f+.018f*jitter,height=.008f+.006f*(1-jitter);
                for(int side=0;side<5;side++)
                {
                    float a=(side+jitter)*Mathf.PI*.4f,b=(side+1+jitter)*Mathf.PI*.4f;int start=stones.Count;
                    stones.Add(StoneFoot(center+new Vector3(Mathf.Cos(a)*radius,0,Mathf.Sin(a)*radius)));stones.Add(center+new Vector3(0,height,0));stones.Add(StoneFoot(center+new Vector3(Mathf.Cos(b)*radius,0,Mathf.Sin(b)*radius)));faces.AddRange(new[]{start,start+1,start+2});
                }
            }
            SavedVisualMesh("FineRailGravel_"+curved,stones,faces,Pebble);
        }
    }
}


