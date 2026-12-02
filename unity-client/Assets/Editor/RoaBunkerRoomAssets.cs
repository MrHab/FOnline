using System;
using System.IO;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Narrowly rebuilds the four authored underground interiors. All meshes in
    // these prefabs are owned primitives; imported world and character assets
    // retain their authored meshes and scale.
    public static class RoaBunkerRoomAssets
    {
        private const string Folder = "Assets/Art/Kromka/BunkerInteriors";
        private static Transform root;
        private static Material wall, floor, steel, dark, light, warning;

        public static void Run()
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(Application.dataPath, "Art/Kromka/BunkerInteriors"));
                AssetDatabase.Refresh();
                SaveRoofTemplate();
                wall = Mat("BunkerWarmConcrete", new Color(.63f,.65f,.60f), 0);
                floor = Mat("BunkerStoneFloor", new Color(.48f,.53f,.56f), 0);
                steel = Mat("BunkerBlueSteel", new Color(.19f,.27f,.32f), .53f);
                dark = Mat("BunkerMachinery", new Color(.08f,.115f,.14f), .52f);
                light = Mat("BunkerColdLight", new Color(.47f,.81f,.94f), .08f, true);
                warning = Mat("BunkerSignalAmber", new Color(.93f,.49f,.13f), .17f, true);
                Save("CommitteeArchive", 33.5f, CommitteeArchive);
                Save("ResearchVault", 35.5f, ResearchVault);
                Save("ServiceVault", 35.5f, ServiceVault);
                Save("ReactorVault", 35.5f, ReactorVault);
                SaveProcessCore();
                SaveShieldPylon();
                AssetDatabase.SaveAssets();
                Debug.Log("[BUNKER ROOMS] PASS: four enclosed shells and four cutaway roofs; imported assets untouched.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        public static void RunRoofTemplate()
        {
            try{SaveRoofTemplate();AssetDatabase.SaveAssets();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static void SaveRoofTemplate()
        {
            const string path="Assets/Resources/RealmOfAshes/RoofCutawayTransparent.mat";
            var material=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(material==null){material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="RoofCutawayTransparent"};AssetDatabase.CreateAsset(material,path);}
            material.SetFloat("_Surface",1);material.SetFloat("_Blend",0);
            material.SetFloat("_SrcBlend",(float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend",(float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite",0);material.SetFloat("_AlphaClip",0);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");material.DisableKeyword("_ALPHATEST_ON");material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.SetOverrideTag("RenderType","Transparent");material.renderQueue=3000;EditorUtility.SetDirty(material);
        }

        private static void SaveProcessCore()
        {
            var holder=new GameObject("Kromka_ReactorProcessCore");root=holder.transform;
            try{
                Box("Buried machinery footing",new Vector3(0,-.02f,0),new Vector3(2.5f,.12f,2.5f),wall);
                Box("Shielded process vessel",new Vector3(0,1.7f,0),new Vector3(2.2f,3.4f,2.2f),dark);
                Box("Upper service flange",new Vector3(0,3.48f,0),new Vector3(2.5f,.16f,2.5f),steel,false);
                for(int side=-1;side<=1;side+=2){
                    Box("Cooling riser "+side,new Vector3(side*1.14f,1.6f,0),new Vector3(.16f,3.2f,.5f),steel);
                    Box("Status strip "+side,new Vector3(side*.65f,1.65f,-1.112f),new Vector3(.09f,2.3f,.035f),warning,false);
                }
                for(int y=0;y<3;y++)Box("Process inspection band "+y,new Vector3(0,.7f+y*.8f,-1.113f),new Vector3(1.8f,.06f,.025f),steel,false);
                PrefabUtility.SaveAsPrefabAsset(holder,Folder+"/Kromka_ReactorProcessCore.prefab");
            }finally{Object.DestroyImmediate(holder);}
        }

        private static void SaveShieldPylon()
        {
            var holder=new GameObject("Kromka_ReactorShieldPylon");root=holder.transform;
            try{
                Box("Buried mounting foot",new Vector3(0,-.025f,0),new Vector3(.9f,.19f,.9f),wall);
                Box("Shield conductor mast",new Vector3(0,1.35f,0),new Vector3(.28f,2.7f,.28f),steel);
                // The apparatus remains above the character's sight band;
                // the physical pole stays narrow at actual firing height.
                Box("Shield emitter housing",new Vector3(0,2.68f,0),new Vector3(.82f,.65f,.72f),dark);
                Box("Shield emitter lens",new Vector3(0,2.67f,-.371f),new Vector3(.62f,.4f,.035f),light,false);
                foreach(int side in new[]{-1,1})Box("Node status light "+side,new Vector3(side*.151f,1.22f,0),new Vector3(.03f,.75f,.09f),warning,false);
                PrefabUtility.SaveAsPrefabAsset(holder,Folder+"/Kromka_ReactorShieldPylon.prefab");
            }finally{Object.DestroyImmediate(holder);}
        }

        private static Material Mat(string name, Color color, float metal, bool emissive = false)
        {
            string path = Folder + "/" + name + ".mat";
            Material result = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (result == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null) throw new InvalidOperationException("URP Lit shader unavailable");
                result = name=="BunkerStoneFloor"
                    ? RoaGroundTextures.CreateMaterial("wet_concrete",name,false) : new Material(shader) { name = name };
                if(result==null)throw new InvalidOperationException("Bunker concrete textures unavailable");
                AssetDatabase.CreateAsset(result, path);
            }
            if(name=="BunkerWarmConcrete")
            {
                // Walls use native cube UVs; the floor keeps world-space mapping.
                result.shader=Shader.Find("Universal Render Pipeline/Lit");
                var albedo=Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder+"dirty_concrete_albedo");
                var normal=Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder+"dirty_concrete_normal");
                if(albedo==null || normal==null)throw new InvalidOperationException("Concrete wall textures unavailable");
                result.SetTexture("_BaseMap",albedo);result.SetTextureScale("_BaseMap",new Vector2(2,2));
                result.SetTexture("_BumpMap",normal);result.SetFloat("_BumpScale",.35f);result.EnableKeyword("_NORMALMAP");
            }
            result.SetColor("_BaseColor",color);
            if(result.HasProperty("_Metallic"))result.SetFloat("_Metallic", metal);
            if(result.HasProperty("_Smoothness"))result.SetFloat("_Smoothness", emissive ? .64f : .21f);
            if(name=="BunkerStoneFloor"){result.SetFloat("_MacroStrength",0);result.SetFloat("_GroundTiling",2.4f);result.SetFloat("_DrySmoothness",.12f);result.SetFloat("_NormalStrength",.55f);}
            if (emissive)
            {
                result.EnableKeyword("_EMISSION");
                result.SetColor("_EmissionColor", color * 1.3f);
            }
            EditorUtility.SetDirty(result);
            return result;
        }

        private static GameObject Box(string name, Vector3 at, Vector3 size, Material material, bool solid = true)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(root, false);
            go.transform.localPosition = at;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = material;
            if (!solid) Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        private static void Rail(string name, Vector3 a, Vector3 b, float width, Material material, bool solid = false)
        {
            Vector3 diff = b - a;
            var go = Box(name, (a + b) * .5f, new Vector3(width, diff.magnitude, width), material, solid);
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, diff.normalized);
        }

        private static void Save(string key, float half, Action room)
        {
            var holder = new GameObject("Kromka_" + key + "Shell");
            root = holder.transform;
            try
            {
                Envelope(half,key=="ReactorVault");
                room();
                PrefabUtility.SaveAsPrefabAsset(holder, Folder + "/Kromka_" + key + "Shell.prefab");
            }
            finally { Object.DestroyImmediate(holder); }
            holder = new GameObject("Kromka_" + key + "Roof");
            root = holder.transform;
            try
            {
                Roof(half, key);
                PrefabUtility.SaveAsPrefabAsset(holder, Folder + "/Kromka_" + key + "Roof.prefab");
            }
            finally { Object.DestroyImmediate(holder); }
        }

        private static void Envelope(float half,bool reactor)
        {
            // Floor is flush below the original Y=0 actor/transition anchors.
            Box("Continuous buried slab", new Vector3(0,-.16f,0), new Vector3(half*2-.7f,.24f,half*2-.7f), floor, false);
            for (int side = -1; side <= 1; side += 2)
            {
                // Entrance and return lift remain wide, physical, and unobstructed.
                Box("Front wall left " + side, new Vector3(side*(half+5f)*.5f,2.1f,-half),
                    new Vector3(half-5f,4.2f,.65f),wall);
                Box("Rear wall right " + side, new Vector3(side*(half+5f)*.5f,2.1f,half),
                    new Vector3(half-5f,4.2f,.65f),wall);
                Box("Side pressure wall " + side, new Vector3(side*half,2.1f,0),
                    new Vector3(.65f,4.2f,half*2-.65f),wall);
                for (int z = -24; z <= 24; z += 12)
                {
                    Box("Concrete pilaster " + side + " " + z,
                        new Vector3(side*(half-.38f),2.45f,z),new Vector3(.72f,4.9f,1.55f),steel);
                    Box("Cold safety strip " + side + " " + z,
                        new Vector3(side*(half-.8f),3.75f,z),new Vector3(.13f,.14f,2.4f),light,false);
                }
                Rail("Ceiling longitudinal service trunk " + side,
                    new Vector3(side*17f,4.75f,-half+2),new Vector3(side*17f,4.75f,half-2),.32f,steel,false);
            }
            for (int z = -24; !reactor && z <= 24; z += 12)
                Rail("Cross ceiling girder " + z,new Vector3(-half+1,4.55f,z),
                    new Vector3(half-1,4.55f,z),.48f,steel,false);
            for (int z = -28; !reactor && z <= 28; z += 7)
                Box("Central corridor lamp " + z,new Vector3(0,4.2f,z),new Vector3(2,.09f,.34f),light,false);
            // Floor seams, inset bands and door-threshold steel add interior
            // scale without introducing a step above the authored room floor.
            for (int x = -24; x <= 24; x += 8)
                Box("Floor expansion joint " + x,new Vector3(x,-.027f,0),
                    new Vector3(.08f,.018f,half*2-2),dark,false);
            for (int z = -24; z <= 24; z += 12)
                Box("Floor cross band " + z,new Vector3(0,-.023f,z),
                    new Vector3(half*2-2,.014f,.12f),steel,false);
            NumberPlate("Main entrance",new Vector3(0,3.4f,-half+.36f),1);
            FloorRoute("Main circulation",new Vector3(0,0,-half+3),new Vector3(0,0,-25),light);
        }

        private static void Roof(float half, string key)
        {
            for (int x = -2; x <= 2; x++)
            {
                Box("Reinforced overhead vault panel " + x,
                    new Vector3(x*(half*2f/5f),5.55f,0),
                    new Vector3(half*2f/5f-.12f,.55f,half*2f-.1f),wall,false);
                Box("Roof longitudinal web " + x,
                    new Vector3(x*(half*2f/5f),5.08f,0),
                    new Vector3(.19f,.55f,half*2f-.9f),steel,false);
            }
            for (int z = -24; z <= 24; z += 12)
                Box("Service inspection spine " + z,new Vector3(0,5.02f,z),
                    new Vector3(half*2f-.5f,.28f,.35f),dark,false);
            Box(key + " ingress plate",new Vector3(0,5.89f,-half+2),new Vector3(8,.1f,2),warning,false);
        }

        private static void BaySleeve(string name,float x,float z,int number)
        {
            // Existing 6.2 x 5.2 m bay roofs, rear walls and native furniture
            // remain in place. Four short walls join their corner posts.
            foreach(int side in new[]{-1,1})
            {
                Box(name+" side "+side,new Vector3(x+side*3f,1.4f,z),new Vector3(.22f,2.9f,5f),wall);
                Box(name+" entry return "+side,new Vector3(x+side*2.6f,1.4f,z-2.49f),new Vector3(1f,2.9f,.22f),wall);
                Box(name+" wall sill "+side,new Vector3(x+side*2.875f,.34f,z),new Vector3(.035f,.16f,4.55f),steel,false);
            }
            // Clear opening is 4.2 m, and the lintel is above standing height.
            Box(name+" vented header",new Vector3(x,2.76f,z-2.49f),new Vector3(4.2f,.18f,.22f),steel);
            for(int slot=-3;slot<=3;slot++)Box(name+" ventilation slot "+slot,new Vector3(x+slot*.48f,2.76f,z-2.61f),new Vector3(.31f,.055f,.018f),dark,false);
            NumberPlate(name+" room number",new Vector3(x,2.35f,z-2.625f),number);
            Box(name+" inset floor",new Vector3(x,-.034f,z-.2f),new Vector3(5.75f,.009f,4.4f),floor,false);
        }

        private static void NumberPlate(string name,Vector3 at,int number,float yaw=0)
        {
            // Geometry digits are saved with the prefab. No runtime font atlas
            // or texture generation can change the persistence signature.
            Transform parent=root;var holder=new GameObject(name);holder.transform.SetParent(parent,false);
            holder.transform.localPosition=at;holder.transform.localRotation=Quaternion.Euler(0,yaw,0);root=holder.transform;
            try
            {
                Box("Number plate frame",Vector3.zero,new Vector3(1.32f,.92f,.055f),steel,false);
                Box("Number plate backing",new Vector3(0,0,-.034f),new Vector3(1.24f,.84f,.02f),dark,false);
                int[] masks={63,6,91,79,102,109,125,7,127,111};
                for(int digit=0;digit<2;digit++)
                {
                    int value=digit==0?(number/10)%10:number%10,mask=masks[value];float x=digit==0?-.29f:.29f;
                    for(int bit=0;bit<7;bit++)if((mask&(1<<bit))!=0)
                    {
                        bool horizontal=bit==0 || bit==3 || bit==6;
                        float sx=bit==1 || bit==2?.18f:bit==4 || bit==5?-.18f:0;
                        float sy=bit==0?.3f:bit==3?-.3f:bit==6?0:bit==1 || bit==5?.15f:-.15f;
                        Box("Digit "+digit+" segment "+bit,new Vector3(x+sx,sy,-.052f),horizontal?new Vector3(.36f,.06f,.012f):new Vector3(.06f,.25f,.012f),light,false);
                    }
                }
            }
            finally{root=parent;}
        }

        private static void FloorRoute(string name,Vector3 from,Vector3 to,Material material)
        {
            Vector3 delta=to-from;delta.y=0;if(delta.magnitude<.3f)return;
            float yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
            var stripe=Box(name+" painted line",new Vector3((from.x+to.x)/2,-.024f,(from.z+to.z)/2),new Vector3(.1f,.008f,delta.magnitude),material,false);
            stripe.transform.localRotation=Quaternion.Euler(0,yaw,0);
            for(float distance=2;distance<delta.magnitude;distance+=4)
            {
                Vector3 point=from+delta.normalized*distance;
                foreach(int side in new[]{-1,1})
                {
                    Vector3 local=new Vector3(side*.19f,0,-.2f);local=Quaternion.Euler(0,yaw,0)*local;
                    var leg=Box(name+" direction "+distance+" "+side,new Vector3(point.x+local.x,-.022f,point.z+local.z),new Vector3(.075f,.008f,.5f),material,false);
                    leg.transform.localRotation=Quaternion.Euler(0,yaw-side*35,0);
                }
            }
        }

        private static void CommitteeArchive()
        {
            // Docket stacks flank the central 10 m aisle; original quest and
            // registrar targets at z=-18 and side records remain reachable.
            for (int side=-1;side<=1;side+=2)
            {
                for (int z=-10;z<=18;z+=7)
                {
                    float x=side*17f;
                    Box("Sealed record plinth " + side + " " + z,new Vector3(x,.18f,z),
                        new Vector3(5,.36f,4),wall);
                    Box("Ledger cabinet " + side + " " + z,new Vector3(x,1.25f,z),
                        new Vector3(4.5f,1.8f,3.5f),dark);
                    for(int shelf=0;shelf<3;shelf++)Box("Numbered drawer " + side + " " + z + " " + shelf,
                        new Vector3(x-side*2.31f,.76f+shelf*.45f,z),
                        new Vector3(.07f,.12f,2.6f),steel,false);
                    NumberPlate("Record bank " + side + " " + z,new Vector3(x-side*2.33f,1.45f,z),
                        (side<0?10:20)+(z+10)/7+1,side<0?-90:90);
                }
                Box("Registrar bulkhead " + side,new Vector3(side*24f,2.2f,-18),
                    new Vector3(.65f,4.4f,10),wall);
                Box("Committee seal relief " + side,new Vector3(side*23.6f,3.4f,-18),
                    new Vector3(.09f,.72f,3.8f),warning,false);
            }
            Box("Central administrative dais",new Vector3(0,.08f,26),new Vector3(12,.16f,3.2f),steel,false);
            Box("Census board",new Vector3(0,2.1f,31.8f),new Vector3(8,2.2f,.13f),dark,false);
            BaySleeve("West archive",-24,10,11);BaySleeve("East archive",23,12,21);
            foreach(int side in new[]{-1,1})Box("Archive ingress airlock side "+side,new Vector3(side*4.2f,1.55f,-28),new Vector3(.26f,3.2f,7),wall);
            Box("Archive ingress airlock header",new Vector3(0,3.07f,-31.4f),new Vector3(8.66f,.16f,.3f),steel);
            NumberPlate("Archive ingress",new Vector3(0,2.65f,-31.57f),1);
            FloorRoute("West archive approach",new Vector3(-8,0,6.8f),new Vector3(-24,0,6.8f),warning);
            FloorRoute("West archive entry",new Vector3(-24,0,6.8f),new Vector3(-24,0,8),warning);
            FloorRoute("East archive approach",new Vector3(8,0,6.8f),new Vector3(23,0,6.8f),warning);
            FloorRoute("East archive entry",new Vector3(23,0,6.8f),new Vector3(23,0,9.2f),warning);
        }

        private static void ResearchVault()
        {
            for(int side=-1;side<=1;side+=2)
            {
                for(int z=-20;z<=20;z+=13)
                {
                    // The retained native lab bay occupies z=-12.5..-7.5.
                    if(z==-7)continue;
                    float x=side*26f;
                    Box("Sealed experiment cubicle " + side + " " + z,new Vector3(x,.2f,z),
                        new Vector3(6,.36f,5),steel);
                    Box("Observation window " + side + " " + z,new Vector3(x,2.3f,z+2.53f),
                        new Vector3(4.7f,1.4f,.12f),dark,false);
                    Box("Measurement console " + side + " " + z,new Vector3(x,1.0f,z),
                        new Vector3(4,1.25f,1.15f),dark);
                    Box("Cold telemetry panel " + side + " " + z,new Vector3(x,1.55f,z-.61f),
                        new Vector3(2.8f,.2f,.04f),light,false);
                }
                Rail("Protected specimen conduit " + side,new Vector3(side*27,3.8f,-27),
                    new Vector3(side*27,3.8f,27),.22f,steel,false);
            }
            Box("Analytic bridge over experiment aisle",new Vector3(0,4.1f,1),
                new Vector3(20,.35f,1.0f),steel,false);
            foreach(int side in new[]{-1,1})
            {
                BaySleeve("Research wing "+side,side*25,-10,side<0?31:32);
                FloorRoute("Research approach "+side,new Vector3(side*8,0,-15),new Vector3(side*25,0,-15),light);
            }
        }

        private static void ServiceVault()
        {
            for(int side=-1;side<=1;side+=2)
            {
                for(int z=-18;z<=26;z+=11)
                {
                    // Keep the existing native stock furniture as the bay core.
                    if(z==15)continue;
                    float x=side*27f;
                    Box("Supply bay curb " + side + " " + z,new Vector3(x,.12f,z),
                        new Vector3(7,.24f,6),steel);
                    Box("Locking shutter " + side + " " + z,new Vector3(side*30.4f,2.05f,z),
                        new Vector3(.16f,3.65f,5.4f),dark);
                    for(int level=0;level<3;level++)
                        Box("Storage rack " + side + " " + z + " " + level,
                            new Vector3(x,1.0f+level*.84f,z),new Vector3(5,.12f,4),steel,false);
                    Box("Inventory indicator " + side + " " + z,
                        new Vector3(side*30.51f,3.15f,z),new Vector3(.04f,.38f,1.3f),light,false);
                }
            }
            Box("Repair distribution gantry",new Vector3(0,4f,-18),
                new Vector3(17,.42f,1.2f),steel,false);
            Box("Security checkpoint header",new Vector3(0,3.7f,12),
                new Vector3(10.5f,.6f,.45f),warning,false);
            NumberPlate("Distribution checkpoint",new Vector3(0,3.1f,11.7f),40);
            foreach(int side in new[]{-1,1})
            {
                BaySleeve("Stock wing "+side,side*25,16,side<0?41:42);
                FloorRoute("Dispatch approach "+side,new Vector3(side*6,0,11.1f),new Vector3(side*25,0,11.1f),warning);
                FloorRoute("Stock entry "+side,new Vector3(side*25,0,11.1f),new Vector3(side*25,0,13.2f),warning);
            }
        }

        private static void ReactorVault()
        {
            // Machine volume is overhead and at the lateral service edges:
            // boss (1.25,6), escorts and all four shield nodes stay visible.
            for(int side=-1;side<=1;side+=2)
            {
                float x=side*29f;
                for(int z=-18;z<=26;z+=11)
                {
                    Box("Reactor cooling pillar " + side + " " + z,new Vector3(x,2.1f,z),
                        new Vector3(2.2f,4.2f,2.2f),dark);
                    Box("Coolant inspection band " + side + " " + z,new Vector3(x,3.1f,z),
                        new Vector3(2.35f,.18f,2.35f),light,false);
                }
                Rail("Upper recirculation trunk " + side,new Vector3(side*28.5f,4.25f,-29),
                    new Vector3(side*28.5f,4.25f,29),.55f,steel,false);
                Box("Shield readout bank " + side,new Vector3(side*31f,2.1f,2),
                    new Vector3(.14f,2.1f,5),warning,false);
                Box("Shield return bank " + side,new Vector3(side*31f,2.1f,24),
                    new Vector3(.14f,2.1f,5),light,false);
            }
            // The core connects to both existing settling bowls. The lateral
            // drop is on the already blocked ring lip, outside the fighting area.
            foreach(int side in new[]{-1,1})
            {
                Rail("Core coolant connection "+side,new Vector3(side*1.22f,3.12f,12),new Vector3(side*21f,3.12f,12),.24f,steel,true);
                Rail("Bowl inlet drop "+side,new Vector3(side*21f,.76f,12),new Vector3(side*21f,3.12f,12),.24f,steel,true);
                Box("Bowl inlet flange "+side,new Vector3(side*21f,.92f,12),new Vector3(.24f,.2f,.24f),dark);
                NumberPlate("Process bowl "+side,new Vector3(side*28.5f,2.6f,7.6f),side<0?51:52);
                FloorRoute("Process service route "+side,new Vector3(side*10,0,-22),new Vector3(side*28.5f,0,-22),light);
            }
            Box("Control gallery bulkhead",new Vector3(0,2.2f,32.8f),
                new Vector3(12,4.0f,.3f),dark,false);
        }
    }
}
