using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Authored machinery with explicit dimensions. Imported environment models
    // are never altered to stand in for a different industrial machine.
    public static class RoaSiteIndustryAssets
    {
        const string Folder="Assets/Art/Kromka/SiteInfrastructure";
        static readonly Dictionary<string,Material> Materials=new Dictionary<string,Material>();
        static GameObject Root;
        public static void RunServices()
        {
            RunRooms();
            Build("Kromka_ServiceRegistrarBay",()=>ServiceBay("registrar"));
            Build("Kromka_ServiceMedicalBay",()=>ServiceBay("medical"));
            Build("Kromka_ServiceLabBay",()=>ServiceBay("lab"));
            Build("Kromka_ServiceSupplyBay",()=>ServiceBay("supply"));
            Build("Kromka_ServiceBayRoof",()=>Box("ServiceRoof",Vector3.zero,new Vector3(6.2f,.18f,5.2f),Steel,false));
            Build("Kromka_MetroPlatform",()=>{Box("Platform",new Vector3(0,.09f,0),new Vector3(2,.18f,12),Concrete);for(int i=0;i<12;i++)Box("WarningEdge"+i,new Vector3(.94f,.19f,-5.5f+i),new Vector3(.08f,.025f,.6f),Rust,false);});
            Build("Kromka_MetroTunnel",MetroTunnel);
            Build("Kromka_MetroTunnelRoof",()=>Box("TunnelCeiling",new Vector3(0,4.15f,0),new Vector3(6.15f,.3f,4),Concrete,false));
            Build("Kromka_ServiceCorridor",()=>{for(int s=-1;s<=1;s+=2){Box("Wall"+s,new Vector3(s*1.55f,1.4f,0),new Vector3(.15f,2.8f,6),Concrete);for(int z=-2;z<=2;z+=2)Box("Rib"+s+z,new Vector3(s*1.4f,1.4f,z),new Vector3(.12f,2.8f,.12f),Steel);}Box("EndHeader",new Vector3(0,2.7f,-2.95f),new Vector3(3.2f,.2f,.18f),Steel,false);});
            Build("Kromka_ServiceCorridorRoof",()=>Box("Roof",Vector3.zero,new Vector3(3.2f,.16f,6),Steel,false));
            AssetDatabase.SaveAssets();Debug.Log("[ROA SERVICE ASSETS] PASS: distinct service bays, platform, tunnel and sanitary corridor");
        }
        static void ServiceBay(string purpose)
        {
            for(int side=-1;side<=1;side+=2)
            {
                Box("RearPost"+side,new Vector3(side*2.85f,1.45f,2.25f),new Vector3(.16f,2.9f,.16f),Steel);
                Box("FrontPost"+side,new Vector3(side*2.85f,1.45f,-2.25f),new Vector3(.16f,2.9f,.16f),Steel);
            }
            Box("BackWall",new Vector3(0,1.45f,2.42f),new Vector3(5.85f,2.9f,.12f),purpose=="medical"?Concrete:Steel);
            if(purpose=="registrar")
            {
                Box("RecordsDesk",new Vector3(0,.8f,1.45f),new Vector3(2.4f,.12f,.8f),Rust);
                for(int s=-1;s<=1;s+=2)Box("DeskFoot"+s,new Vector3(s,.4f,1.45f),new Vector3(.08f,.8f,.6f),Steel);
                for(int i=0;i<4;i++)Box("Ledger"+i,new Vector3(-.75f+i*.35f,.91f,1.45f),new Vector3(.25f,.06f,.35f),Mat("OfficeLedgers",new Color(.47f,.42f,.28f)),false);
                Box("NoticeBoard",new Vector3(0,2.05f,2.31f),new Vector3(2.3f,.75f,.05f),Concrete,false);
            }
            else if(purpose=="medical")
            {
                Box("ExaminationBed",new Vector3(1.55f,.7f,.65f),new Vector3(1.05f,.18f,2),Mat("MedicalCanvas",new Color(.5f,.53f,.46f)));
                for(int s=-1;s<=1;s+=2)Box("BedFoot"+s,new Vector3(1.55f,.35f,.65f+s*.8f),new Vector3(.75f,.7f,.08f),Steel);
                Box("MedicineCabinet",new Vector3(-1.65f,1.1f,1.8f),new Vector3(.7f,2.2f,.7f),Concrete);
                var red=Mat("MedicalCross",new Color(.47f,.13f,.09f));Box("MedicalSignH",new Vector3(0,2.2f,2.3f),new Vector3(.85f,.24f,.04f),red,false);Box("MedicalSignV",new Vector3(0,2.2f,2.29f),new Vector3(.24f,.85f,.04f),red,false);
            }
            else if(purpose=="lab")
            {
                Box("InstrumentRack",new Vector3(0,1.25f,1.8f),new Vector3(4.5f,2.5f,.6f),Steel);
                for(int i=-2;i<=2;i++){Box("SamplePort"+i,new Vector3(i*.8f,1.55f,1.45f),new Vector3(.5f,.5f,.09f),Mat("LaboratoryPorts",new Color(.16f,.27f,.24f)),false);Box("LabGauge"+i,new Vector3(i*.8f,2.1f,1.44f),new Vector3(.3f,.16f,.03f),Concrete,false);}
                Box("LabSymbolH",new Vector3(0,2.7f,2.3f),new Vector3(1.3f,.1f,.04f),Rust,false);
            }
            else
            {
                for(int side=-1;side<=1;side+=2){Box("StorageFrame"+side,new Vector3(side*1.95f,1.15f,1.5f),new Vector3(1.5f,2.3f,1.2f),Rust);for(int i=0;i<3;i++)Box("SealedGoods"+side+i,new Vector3(side*1.95f,.4f+i*.7f,.84f),new Vector3(1.25f,.5f,.08f),Concrete,false);}
                Box("DispatchDesk",new Vector3(0,.85f,1.3f),new Vector3(1.8f,.12f,.8f),Steel);
            }
        }
        static void MetroTunnel()
        {
            foreach(int side in new[]{-1,1})Box("TunnelSide"+side,new Vector3(side*2.9f,2.1f,0),new Vector3(.35f,4.2f,4),Concrete);
            Box("TunnelDepth",new Vector3(0,2.1f,1.92f),new Vector3(5.45f,4.1f,.08f),Mat("TunnelUnlit",new Color(.035f,.04f,.035f)));
            for(int side=-1;side<=1;side+=2)Box("PortalRib"+side,new Vector3(side*2.65f,2.1f,-1.93f),new Vector3(.2f,4.2f,.2f),Steel);
        }
        public static void RunComplexes()
        {
            Run();
            Build("Kromka_HydroTurbine",HydroTurbine);
            Build("Kromka_FilterBasin",FilterBasin);
            Build("Kromka_ReactionColumn",ReactionColumn);
            Build("Kromka_ServiceRail",ServiceRail);
            Build("Kromka_ChalkFilterRack",ChalkFilterRack);
            Build("Kromka_ModuleSocketMarker",()=>{for(int side=-1;side<=1;side+=2){Box("SocketLineX"+side,new Vector3(0,.015f,side*1.5f),new Vector3(3.1f,.03f,.1f),Rust,false);Box("SocketLineZ"+side,new Vector3(side*1.5f,.015f,0),new Vector3(.1f,.03f,3.1f),Rust,false);}});
            Build("Kromka_ServiceWaterFlume",()=>WaterFlume(12));
            Build("Kromka_ServiceWaterFlume4",()=>WaterFlume(4));
            Build("Kromka_WaterCulvert",()=>{foreach(int side in new[]{-1,1})Box("CulvertPier"+side,new Vector3(side*2,1.2f,0),new Vector3(.4f,2.4f,1.1f),Concrete);Box("CulvertHeader",new Vector3(0,2.45f,0),new Vector3(4.4f,.35f,1.1f),Concrete);});
            Build("Kromka_FreightOreCar",FreightOreCar);
            Build("Kromka_FreightMilitaryCar",()=>
            {
                FreightChassis();
                for(int i=-1;i<=1;i++)
                {
                    var holder=new GameObject("SealedMilitaryStores"+i);holder.transform.SetParent(Root.transform,false);
                    holder.transform.localPosition=new Vector3(0,1.13f,i*3);
                    RoaCityAppearanceBaker.Native(holder,"SM_Prop_Crate_Large_01");
                    Box("CargoStrap"+i,new Vector3(0,1.15f,i*3),new Vector3(3.05f,.025f,.12f),Steel,false);
                }
            });
            Build("Kromka_RailBufferStop",()=>
            {
                for(int side=-1;side<=1;side+=2)
                {
                    Beam("BufferBrace"+side,new Vector3(side*.72f,.1f,-1.4f),new Vector3(side*.72f,1.1f,.3f),.18f,Steel);
                    Box("RailFoot"+side,new Vector3(side*.72f,.08f,0),new Vector3(.3f,.16f,2.8f),Rust);
                }
                Box("StopBeam",new Vector3(0,1.1f,.3f),new Vector3(2.7f,.4f,.3f),Rust);
                for(int side=-1;side<=1;side+=2)Box("StopBuffer"+side,new Vector3(side*.75f,1.1f,.58f),new Vector3(.38f,.38f,.25f),Rubber);
            });
            Build("Kromka_ArchiveHall",()=>
            {
                Box("ArchiveFoundation",new Vector3(0,-.09f,0),new Vector3(32,.18f,12),Concrete,false);
                Box("RearShell",new Vector3(0,1.65f,5.9f),new Vector3(32,3.3f,.2f),Concrete);
                foreach(int s in new[]{-1,1})
                {
                    Box("SideShell"+s,new Vector3(s*15.9f,1.65f,0),new Vector3(.2f,3.3f,12),Concrete);
                    Box("EntryShell"+s,new Vector3(s*9.2f,1.65f,-5.9f),new Vector3(13.4f,3.3f,.2f),Concrete);
                    for(int i=0;i<4;i++)
                    {
                        float x=s*(4.2f+i*3);
                        Box("ArchiveCabinet"+s+i,new Vector3(x,1.2f,5.15f),new Vector3(1.6f,2.4f,1.2f),Steel);
                        for(int shelf=0;shelf<5;shelf++)Box("SealedLedgerDrawer"+s+i+shelf,new Vector3(x,.3f+shelf*.45f,4.53f),new Vector3(1.45f,.34f,.05f),Rust,false);
                    }
                }
                Box("ArchiveStatusPanel",new Vector3(0,2.3f,5.76f),new Vector3(3.2f,1.0f,.06f),Mat("ArchiveStatusGlass",new Color(.12f,.24f,.20f)),false);
                for(int i=-2;i<=2;i++)Box("StatusIndicator"+i,new Vector3(i*.4f,2.25f,5.71f),new Vector3(.13f,.13f,.025f),Mat("ArchiveStatusLight",new Color(.53f,.57f,.31f)),false);
            });
            Build("Kromka_ArchiveHallRoof",()=>Box("ArchiveRoof",Vector3.zero,new Vector3(32.3f,.18f,12.3f),Steel,false));
            Build("Kromka_BlackWaterRing",()=>
            {
                const int n=40;var v=new List<Vector3>();var t=new List<int>();
                for(int i=0;i<=n;i++)
                {
                    float a=i*Mathf.PI*2/n;
                    foreach(float r in new[]{3.8f,4.24f})v.Add(new Vector3(Mathf.Sin(a)*r,.8f,Mathf.Cos(a)*r));
                    if(i<n){int j=i*2;t.AddRange(new[]{j,j+1,j+2,j+1,j+3,j+2});}
                    if(i<n){float mid=(i+.5f)*Mathf.PI*2/n;var wall=Box("SettlingRingWall"+i,new Vector3(Mathf.Sin(mid)*4.04f,.4f,Mathf.Cos(mid)*4.04f),new Vector3(.45f,.8f,.67f),Concrete);wall.transform.localRotation=Quaternion.Euler(0,mid*Mathf.Rad2Deg+90,0);}
                }
                MeshPart("ConcreteRingLip",v,t,Concrete,false);
                Cylinder("OpaqueProcessLiquid",new Vector3(0,.26f,0),3.82f,.035f,Mat("R12BlackProcessWater",new Color(.055f,.085f,.075f),true),false);
                Box("SurfaceGauge",new Vector3(-2.6f,1.0f,3.0f),new Vector3(.16f,.75f,.16f),Steel);
            });
            Build("Kromka_DistortionFieldRing",()=>
            {
                for(int ring=0;ring<2;ring++)for(int i=0;i<40;i++)
                {
                    if(ring==1&&i%9==0)continue;
                    float a=i*Mathf.PI/20,b=(i+1)*Mathf.PI/20,r=ring==0?3.8f:5.4f;
                    Beam("BuriedFieldRing"+ring+"_"+i,new Vector3(Mathf.Sin(a)*r,.08f,Mathf.Cos(a)*r),new Vector3(Mathf.Sin(b)*r,.08f,Mathf.Cos(b)*r),.13f,Steel);
                }
                for(int i=0;i<6;i++)
                {
                    float a=i*Mathf.PI/3;Vector3 foot=new Vector3(Mathf.Sin(a)*5.4f,0,Mathf.Cos(a)*5.4f);
                    Beam("OffsetLattice"+i,foot,foot+new Vector3(-Mathf.Cos(a)*.55f,1.8f,Mathf.Sin(a)*.55f),.09f,Rust);
                }
            });
            Build("Kromka_ServiceStairEntry",()=>
            {
                for(int i=0;i<7;i++)Box("AccessStep"+i,new Vector3(0,(i+1)*.1f,.35f+i*.65f),new Vector3(3.4f,(i+1)*.2f,.65f),Concrete);
                foreach(int s in new[]{-1,1}){Box("UpperPortal"+s,new Vector3(s*1.9f,2.6f,5),new Vector3(.35f,2.4f,1),Concrete);Beam("StairRail"+s,new Vector3(s*1.65f,1,0),new Vector3(s*1.65f,2.4f,4.5f),.08f,Steel);}
                Box("ShaftLintel",new Vector3(0,3.88f,5),new Vector3(4.2f,.2f,1),Concrete);
                Box("UpperShaftDark",new Vector3(0,2.6f,5.48f),new Vector3(3.45f,2.4f,.04f),Mat("UpperShaftDark",new Color(.025f,.03f,.03f)));
            });
            Build("Kromka_ServiceLiftPortal",()=>
            {
                foreach(int s in new[]{-1,1}){Box("LiftGuide"+s,new Vector3(s*1.5f,1.6f,.4f),new Vector3(.28f,3.2f,1.8f),Concrete);Box("CageRail"+s,new Vector3(s*1.27f,1.5f,.2f),new Vector3(.12f,3,.12f),Steel);}
                Box("LiftHead",new Vector3(0,3.27f,.4f),new Vector3(3.4f,.22f,1.8f),Steel);
                Box("LiftShaftDark",new Vector3(0,1.55f,1.25f),new Vector3(2.72f,3.1f,.08f),Mat("LiftShaftDark",new Color(.03f,.04f,.035f)));
                for(int i=-4;i<=4;i++)Box("CageBar"+i,new Vector3(i*.29f,1.45f,.75f),new Vector3(.045f,2.9f,.045f),Steel);
                Box("LiftCallPanel",new Vector3(1.68f,1.3f,-.3f),new Vector3(.24f,.5f,.08f),Rust,false);
                Box("LiftIndicator",new Vector3(0,3.26f,-.53f),new Vector3(.8f,.12f,.04f),Mat("LiftStatus",new Color(.44f,.52f,.27f)),false);
            });
            Build("Kromka_ServiceAirlock",()=>
            {
                foreach(int s in new[]{-1,1})Box("AirlockSide"+s,new Vector3(s*1.55f,1.4f,0),new Vector3(.18f,2.8f,4.5f),Concrete);
                foreach(float z in new[]{-2.15f,2.15f})
                {
                    Box("SealedHeader"+z,new Vector3(0,2.68f,z),new Vector3(3.2f,.24f,.2f),Steel);
                    foreach(int s in new[]{-1,1}){Box("SealJamb"+s+z,new Vector3(s*1.37f,1.35f,z),new Vector3(.2f,2.7f,.2f),Steel);Box("RetractedSeal"+s+z,new Vector3(s*1.1f,1.33f,z),new Vector3(.35f,2.65f,.08f),Rust);}
                }
                Box("AirlockStatus",new Vector3(1.4f,1.7f,-1.8f),new Vector3(.06f,.45f,.28f),Mat("AirlockStatus",new Color(.19f,.35f,.27f)),false);
            });
            Build("Kromka_ServiceAirlockRoof",()=>Box("AirlockRoof",Vector3.zero,new Vector3(3.4f,.15f,4.6f),Steel,false));
            Build("Kromka_VentilationShaft",()=>
            {
                Box("VentFoot",new Vector3(0,.12f,0),new Vector3(1.6f,.24f,1.6f),Concrete);
                Box("VerticalAirDuct",new Vector3(0,1.65f,0),new Vector3(1.2f,3.0f,1.2f),Steel);
                Box("VentWeatherCap",new Vector3(0,3.32f,0),new Vector3(1.65f,.18f,1.65f),Rust);
                foreach(int s in new[]{-1,1})for(int i=0;i<5;i++)Box("IntakeLouvre"+s+i,new Vector3(0,2.66f+i*.1f,s*.63f),new Vector3(1.1f,.05f,.06f),Concrete,false);
            });
            Build("Kromka_ServiceWaterPump",()=>
            {
                Box("PumpFoundation",new Vector3(0,.12f,0),new Vector3(2.7f,.24f,1.8f),Concrete);
                Box("PumpMotor",new Vector3(0,.6f,.3f),new Vector3(1.2f,.72f,.85f),Steel);
                var chamber=Cylinder("PressureChamber",new Vector3(0,.65f,-.4f),.35f,1.8f,Rust);chamber.transform.localRotation=Quaternion.Euler(0,0,90);
                foreach(int s in new[]{-1,1}){var flange=Cylinder("PipeFlange"+s,new Vector3(s*1.2f,.65f,0),.23f,.18f,Steel);flange.transform.localRotation=Quaternion.Euler(0,0,90);Box("MotorCooling"+s,new Vector3(s*.43f,.8f,.78f),new Vector3(.08f,.45f,.05f),Concrete,false);}
                Box("PumpGauge",new Vector3(0,1.3f,0),new Vector3(.3f,.32f,.1f),Concrete,false);
            });
            Build("Kromka_DepotTurntable",DepotTurntable);
            Build("Kromka_KarstSluice",KarstSluice);
            Build("Kromka_SplitDish",SplitDish);
            Build("Kromka_AtmosphereSensor",AtmosphereSensor);
            Build("Kromka_CommandBastion",CommandBastion);
            Build("Kromka_RailCurve9",RailCurve9);
            Build("Kromka_PipeSupport3",()=>{for(int side=-1;side<=1;side+=2){Box("Post"+side,new Vector3(side*.38f,1.45f,0),new Vector3(.13f,2.9f,.13f),Steel);Box("Foot"+side,new Vector3(side*.38f,.06f,0),new Vector3(.4f,.12f,.4f),Concrete);}Box("PipeSaddle",new Vector3(0,2.86f,0),new Vector3(1.0f,.1f,.16f),Rust,false);});
            Build("Kromka_CableTunnelPortal",()=>{foreach(int s in new[]{-1,1}){Box("Pier"+s,new Vector3(s*2.5f,1.5f,0),new Vector3(.45f,3,2.5f),Concrete);Box("CableTray"+s,new Vector3(s*1.85f,2.15f,0),new Vector3(.45f,.16f,2.5f),Rust,false);}Box("Lintel",new Vector3(0,3.12f,0),new Vector3(5.45f,.3f,2.5f),Concrete);Box("DarkTunnel",new Vector3(0,1.5f,1.2f),new Vector3(4.55f,3,.1f),Mat("BuriedTunnelDark",new Color(.045f,.04f,.035f)));});
            Build("Kromka_NestRubbleRing",EarthNest);
            Build("Kromka_ExcavatedNestEntrance",()=>EarthNest(true));
            Build("Kromka_OreTransferChute",OreTransferChute);
            Build("Kromka_CeramicOutcrop",()=>NaturalOutcrop(11,2.8f,new Color(.72f,.68f,.53f)));
            Build("Kromka_CeramicFallenOutcrop",()=>NaturalOutcrop(7,1.3f,new Color(.63f,.60f,.47f)));
            Build("Kromka_ServiceRuinedRoof",()=>{foreach(int x in new[]{-1,1})foreach(int z in new[]{-1,1})if(x!=1||z!=1){var plate=Box("BrokenRoof"+x+z,new Vector3(x*1.55f,.1f*(x+z),z*1.3f),new Vector3(3,.13f,2.5f),Rust,false);plate.transform.localRotation=Quaternion.Euler(z*6,x*4,x*5);} });
            Build("Kromka_ScorchedPylon",()=>{var charred=Mat("HeatBlackenedSteel",new Color(.12f,.13f,.115f),true);for(int s=-1;s<=1;s+=2){Box("BrokenFoot"+s,new Vector3(s*1.1f,.18f,0),new Vector3(1,.36f,1.2f),Concrete);Beam("BentColumn"+s,new Vector3(s*1.1f,.36f,0),new Vector3(s*.8f,3.8f,.5f),.2f,charred);Beam("MeltedUpper"+s,new Vector3(s*.8f,3.8f,.5f),new Vector3(s*1.6f,5.3f,1.5f),.18f,charred);}Beam("SeveredCrossBrace",new Vector3(-.8f,3.8f,.5f),new Vector3(1.6f,4.4f,.9f),.16f,Rust);});
            AssetDatabase.SaveAssets();Debug.Log("[ROA COMPLEX ASSETS] PASS: authored turbine, settling basin, reaction tower, ballast track and cloth filters");
        }
        // Rebuild the shared authored landmark without touching the unrelated
        // industrial prefabs while the sector catalogue is being verified.
        public static void RunKarstSluice()
        {
            Directory.CreateDirectory(Folder);
            Build("Kromka_KarstSluice",KarstSluice);
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA KARST SLUICE] PASS: authored rock and gate prefab saved");
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }
        static void EarthNest(){EarthNest(false);}
        // Gecko's exposed karst uses its own assets. Shared ceramic outcrops in
        // other rooms retain their accepted appearance and authored colliders.
        public static void RunGeckoOutcrops()
        {
            Directory.CreateDirectory(Folder);
            Build("Kromka_KarstOutcrop",()=>KarstOutcrop("Kromka_CeramicOutcrop",11,2.8f,new Color(.60f,.57f,.47f)));
            Build("Kromka_KarstFallenOutcrop",()=>KarstOutcrop("Kromka_CeramicFallenOutcrop",7,1.3f,new Color(.53f,.51f,.43f)));
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA GECKO OUTCROPS] PASS: eroded chalk profiles; visual-only prefabs for existing placed collision");
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }
        static void KarstOutcrop(string original,float span,float height,Color color)
        {
            if(AssetDatabase.LoadAssetAtPath<GameObject>(Folder+"/"+original+".prefab")==null)
                throw new InvalidOperationException("Missing accepted outcrop: "+original);
            // Visual overlay only. The placed sector instances already carry
            // the accepted primitive masks; copying the old source MeshColliders
            // would reintroduce a different collision model.
            const int count=36;
            Vector3 Point(int i,int row)
            {
                float x=Mathf.Lerp(-span*.5f-.85f,span*.5f+.85f,i/(float)count);
                float t=Mathf.Clamp((x/span+.5f)*9,0,9),station=Mathf.Floor(t);
                float peak=Mathf.Lerp(.72f+.22f*Mathf.Sin(station*1.2f),.72f+.22f*Mathf.Sin(Mathf.Min(9,station+1)*1.2f),t-station);
                float end=Mathf.Clamp01((span*.5f+.85f-Mathf.Abs(x))/.85f);
                float h=height*(peak+.07f+.035f*Mathf.Sin(x*2.13f))*end;
                float wave=.24f*Mathf.Sin(x*.67f)+.11f*Mathf.Sin(x*2.21f);
                // Short sloping talus at either end buries the previous square caps.
                if(row==0)return new Vector3(x,-.16f,-2.35f+wave);
                if(row==4)return new Vector3(x,-.16f,3.25f+wave*.3f);
                float u=row/3f,layer=.035f*Mathf.Sin(x*1.47f+row*.83f);
                return new Vector3(x,h*u,-2+u*3+wave+layer);
            }
            for(int band=0;band<4;band++)
            {
                var vertices=new List<Vector3>();var triangles=new List<int>();
                for(int i=0;i<=count;i++)
                {
                    vertices.Add(Point(i,band));vertices.Add(Point(i,band+1));
                    if(i<count){int k=i*2;triangles.AddRange(new[]{k,k+1,k+2,k+1,k+3,k+2});}
                }
                Color stone=Color.Lerp(color,new Color(.29f,.28f,.23f),band==1?.18f:band==3?.25f:.04f);
                string name="ErodedChalkLayer"+band;
                MeshPart(name,vertices,triangles,Mat("NaturalChalkGecko"+band,stone),false);
                var uv=new List<Vector2>();
                for(int i=0;i<=count;i++)for(int row=band;row<=band+1;row++)
                {
                    float distance=0;
                    for(int j=1;j<=row;j++)distance+=Vector3.Distance(Point(i,j-1),Point(i,j));
                    uv.Add(new Vector2(Point(i,row).x/1.6f,distance/1.6f));
                }
                Mesh mesh=Root.transform.Find(name).GetComponent<MeshFilter>().sharedMesh;
                mesh.SetUVs(0,uv);mesh.RecalculateTangents();EditorUtility.SetDirty(mesh);
            }
            var caps=new List<Vector3>();var indices=new List<int>();
            foreach(int i in new[]{0,count})for(int row=1;row<4;row++)
            {
                int k=caps.Count;caps.Add(Point(i,0));caps.Add(Point(i,row));caps.Add(Point(i,row+1));
                indices.AddRange(i==0?new[]{k,k+2,k+1}:new[]{k,k+1,k+2});
            }
            MeshPart("BuriedKarstEnds",caps,indices,Mat("NaturalChalkGeckoEnds",color),false);
        }
        static void EarthNest(bool excavated)
        {
            const int n=32;var v=new List<Vector3>();var t=new List<int>();
            for(int ring=0;ring<3;ring++)for(int i=0;i<=n;i++)
            {
                float a=i*Mathf.PI*2/n,noise=Mathf.Sin(i*1.81f),r=(ring==0?2.6f:ring==1?3.7f:5.4f)+noise*(ring==0?.12f:.3f);
                float h=ring==0?(excavated?-.5f:.02f):ring==1?.32f+noise*.12f:.01f;
                v.Add(new Vector3(Mathf.Cos(a)*r,h,Mathf.Sin(a)*r));
            }
            for(int r=0;r<2;r++)for(int i=0;i<n;i++){int a=r*(n+1)+i,b=a+n+1;t.AddRange(new[]{a,a+1,b,a+1,b+1,b});}
            MeshPart("ExcavatedEarthLip",v,t,Mat("NestExcavatedEarth",new Color(.28f,.235f,.16f)),true);
            if(excavated)
            {
                var floor=new List<Vector3>{new Vector3(0,-.55f,0)};var triangles=new List<int>();
                for(int i=0;i<=n;i++){float a=i*Mathf.PI*2/n;floor.Add(new Vector3(Mathf.Cos(a)*2.65f,-.55f,Mathf.Sin(a)*2.65f));if(i<n)triangles.AddRange(new[]{0,i+2,i+1});}
                MeshPart("NestDarkSoil",floor,triangles,Mat("NestSubsoil",new Color(.12f,.105f,.075f)),false);
            }
            for(int i=0;i<4;i++){float a=i*1.7f;var piece=Box("BrokenInsulation"+i,new Vector3(Mathf.Cos(a)*3.7f,.16f,Mathf.Sin(a)*3.7f),new Vector3(.32f,.18f,.7f),Rust,false);piece.transform.localRotation=Quaternion.Euler(8,i*43,13);}
        }
        static void NaturalOutcrop(float span,float height,Color color)
        {
            const int n=9;
            for(int band=0;band<3;band++)
            {
                var v=new List<Vector3>();var t=new List<int>();
                for(int i=0;i<=n;i++)
                {
                    float x=(i/(float)n-.5f)*span,w=Mathf.Sin(i*1.7f)*.3f,peak=height*(.72f+.22f*Mathf.Sin(i*1.2f));
                    float lo=band/3f,hi=(band+1)/3f;
                    v.Add(new Vector3(x,peak*lo,-2+lo*3+w));v.Add(new Vector3(x,peak*hi,-2+hi*3+w));
                    if(i<n){int a=i*2;t.AddRange(new[]{a,a+1,a+2,a+1,a+3,a+2});}
                }
                MeshPart("NaturalStratum"+band,v,t,Mat("NaturalChalkBand"+band,Color.Lerp(color,new Color(.28f,.27f,.22f),band==1?.35f:.08f)),true);
            }
            var top=new List<Vector3>();var indices=new List<int>();
            for(int i=0;i<=n;i++){float x=(i/(float)n-.5f)*span,h=height*(.72f+.22f*Mathf.Sin(i*1.2f));top.Add(new Vector3(x,h,1+Mathf.Sin(i*1.7f)*.3f));top.Add(new Vector3(x,0,3));if(i<n){int a=i*2;indices.AddRange(new[]{a,a+1,a+2,a+1,a+3,a+2});}}
            MeshPart("SedimentaryTop",top,indices,Mat("NaturalChalkTop",Color.Lerp(color,new Color(.37f,.34f,.23f),.35f)),true);
            var ends=new List<Vector3>();var caps=new List<int>();
            foreach(int i in new[]{0,n})
            {
                float x=(i/(float)n-.5f)*span,w=Mathf.Sin(i*1.7f)*.3f,h=height*(.72f+.22f*Mathf.Sin(i*1.2f));
                int start=ends.Count;ends.Add(new Vector3(x,0,-2+w));ends.Add(new Vector3(x,h,1+w));ends.Add(new Vector3(x,0,3));
                caps.AddRange(i==0?new[]{start,start+2,start+1}:new[]{start,start+1,start+2});
            }
            // Outcrop instances have their authored primitive server collision mask.
            // The irregular visual end caps must not add a client-only wall.
            MeshPart("SedimentaryEndCaps",ends,caps,Mat("NaturalChalkEnds",Color.Lerp(color,new Color(.37f,.34f,.23f),.2f)),false);
        }
        static void WaterFlume(float length)
        {
            Box("ChannelBed",new Vector3(0,.08f,0),new Vector3(3.2f,.16f,length),Concrete);
            for(int s=-1;s<=1;s+=2)Box("ChannelWall"+s,new Vector3(s*1.5f,.55f,0),new Vector3(.2f,1.1f,length),Concrete);
            Box("OpaqueWater",new Vector3(0,.42f,0),new Vector3(2.8f,.12f,length),Mat("ChannelDeepWater",new Color(.10f,.19f,.18f),true));
        }
        static void FreightOreCar()
        {
            FreightChassis();
            for(int i=0;i<7;i++)Shape("OreLoad"+i,PrimitiveType.Sphere,new Vector3(Mathf.Sin(i*2.1f)*.6f,1.7f,-3.8f+i*1.25f),new Vector3(1.6f,.9f,1.8f),Mat("FreightOre",new Color(.28f,.24f,.19f)));
        }
        static void FreightChassis()
        {
            Box("Chassis",new Vector3(0,.8f,0),new Vector3(3,.3f,10.8f),Steel);
            Box("CargoDeck",new Vector3(0,1.04f,0),new Vector3(3.1f,.18f,10.2f),Rust);
            for(int side=-1;side<=1;side+=2)
            {
                Box("CargoSide"+side,new Vector3(side*1.48f,1.55f,0),new Vector3(.16f,1.05f,10.2f),Steel);
                Box("CargoEnd"+side,new Vector3(0,1.55f,side*5.0f),new Vector3(3,.98f,.16f),Steel);
                for(int axle=-1;axle<=1;axle+=2)
                {
                    var wheel=Cylinder("FreightWheel"+side+axle,new Vector3(side*1.06f,.42f,axle*3.7f),.42f,.22f,Rubber);
                    wheel.transform.localRotation=Quaternion.Euler(0,0,90);
                }
                Box("Coupler"+side,new Vector3(0,.8f,side*5.45f),new Vector3(.25f,.2f,.65f),Steel);
            }
        }
        static void DepotTurntable()
        {
            var rim=Cylinder("ConcreteRoundPit",new Vector3(0,-.12f,0),7.1f,.24f,Concrete,false);
            Cylinder("DarkPit",new Vector3(0,.013f,0),6.6f,.025f,Mat("TurntablePit",new Color(.11f,.12f,.11f)),false);
            Box("TurningBridge",new Vector3(0,.035f,0),new Vector3(3.1f,.07f,13.2f),Steel,false);
            for(int s=-1;s<=1;s+=2)Box("TurntableRail"+s,new Vector3(s*.7175f,.115f,0),new Vector3(.1f,.09f,13.2f),Rust,false);
            for(int i=0;i<32;i++)
            {
                float a=i*Mathf.PI/16;var block=Box("RingEdge"+i,new Vector3(Mathf.Sin(a)*6.85f,.025f,Mathf.Cos(a)*6.85f),new Vector3(.42f,.05f,.65f),Rust,false);block.transform.localRotation=Quaternion.Euler(0,i*11.25f,0);
            }
            Box("OperatorCabinet",new Vector3(5.5f,.9f,0),new Vector3(.65f,1.8f,.6f),Steel);
        }
        static void KarstSluice()
        {
            Material chalk=Mat("SluiceChalk",new Color(.63f,.58f,.47f));
            Material darkChalk=Mat("SluiceDarkChalk",new Color(.38f,.35f,.29f));
            for(int s=-1;s<=1;s+=2)
            {
                FacetedKarst("KarstWall"+s,new Vector3(s*2.6f,0,0),chalk);
                Box("SluicePost"+s,new Vector3(s*1.3f,1.25f,-1.5f),new Vector3(.25f,2.5f,.35f),Concrete);
                // The side walls and high arch are visual stone. The original
                // two rock colliders and clear walkable mouth remain authoritative.
                Beam("KarstArch"+s,new Vector3(s*2.14f,3.30f,.82f),new Vector3(0,3.95f,.82f),.58f,darkChalk,false);
                Box("GateGuide"+s,new Vector3(s*1.08f,1.47f,-1.51f),new Vector3(.11f,2.25f,.1f),Rust,false);
            }
            Box("WaterCave",new Vector3(0,.95f,1),new Vector3(2.6f,1.6f,.12f),Mat("KarstCavity",new Color(.04f,.07f,.06f)));
            Box("SpringPool",new Vector3(0,.25f,-.25f),new Vector3(2.4f,.5f,3.0f),Mat("KarstWater",new Color(.16f,.25f,.23f),true));
            Box("VisibleOverflow",new Vector3(0,.515f,-1.32f),new Vector3(2.12f,.03f,.7f),Mat("KarstOverflow",new Color(.13f,.24f,.22f),true),false);
            Box("GateLeaf",new Vector3(0,1.18f,-1.5f),new Vector3(2.3f,.65f,.13f),Steel);
            Beam("SluiceCrossbar",new Vector3(-1.5f,2.5f,-1.5f),new Vector3(1.5f,2.5f,-1.5f),.16f,Rust);
            Cylinder("GateScrew",new Vector3(0,2.35f,-1.5f),.08f,1.3f,Steel,false);
            Cylinder("GateHandwheel",new Vector3(1.45f,2.43f,-1.5f),.23f,.13f,Rust,false);
        }
        static void FacetedKarst(string name,Vector3 at,Material material)
        {
            // The limestone is an eroded cliff beside the sluice mouth. Its
            // outer edge falls to a low buttress while the inner edge carries
            // the arch. Different ridge heights break the silo silhouette.
            int direction=at.x<0?-1:1;
            bool left=direction<0;
            Vector2[] footprint={new Vector2(-.10f,.20f),new Vector2(0,-1.32f),
                new Vector2(.84f,-1.55f),new Vector2(2.40f,-1.24f),
                new Vector2(2.75f,-.18f),new Vector2(2.52f,1.20f),
                new Vector2(1.42f,1.38f),new Vector2(.27f,1.03f)};
            float[] ridge=left
                ?new[]{3.55f,3.82f,4.18f,2.02f,1.30f,2.23f,3.12f,3.70f}
                :new[]{3.82f,3.55f,3.74f,2.40f,1.56f,2.03f,3.68f,4.24f};
            Vector3 Point(int i,float t)
            {
                float u=footprint[i].x;
                float z=footprint[i].y;
                float lean=(i==3||i==4||i==5?-.31f:.09f)*t;
                return new Vector3(direction*(1.25f+u+lean),ridge[i]*t,
                    z+(i==2||i==3?.25f:-.09f)*t);
            }
            for(int side=0;side<footprint.Length;side++)
            {
                int next=(side+1)%footprint.Length;
                Vector3 a=Point(side,0),b=Point(next,0),
                    c=Point(side,.49f),d=Point(next,.53f),
                    e=Point(side,1),f=Point(next,1);
                var facet=new List<Vector3>{a,b,c,d,e,f};
                var faces=direction>0
                    ?new List<int>{0,2,1,1,2,3,2,4,3,3,4,5}
                    :new List<int>{0,1,2,1,3,2,2,3,4,3,5,4};
                float shade=side%3==0?.85f:side%3==1?1.04f:.94f;
                var color=new Color(material.color.r*shade,material.color.g*shade,material.color.b*shade);
                MeshPart(name+"CliffFace"+side,facet,faces,Mat("SluiceCliffFace"+side,color),false);
            }
            var crown=new List<Vector3>();
            for(int i=0;i<footprint.Length;i++)crown.Add(Point(i,1));
            crown.Add(new Vector3(direction*2.50f,left?2.93f:3.12f,.05f));
            var cap=new List<int>();int center=crown.Count-1;
            for(int side=0;side<footprint.Length;side++)
            {
                int next=(side+1)%footprint.Length;
                if(direction>0)cap.AddRange(new[]{side,center,next});
                else cap.AddRange(new[]{side,next,center});
            }
            MeshPart(name+"BrokenCrown",crown,cap,Mat("SluiceBrokenCrown",new Color(.57f,.53f,.44f)),false);
            // Three short, broken limestone seams follow exposed front facets.
            Material seam=Mat("SluiceErosion",new Color(.72f,.66f,.53f));
            Beam(name+"SeamA",new Vector3(direction*1.68f,.86f,-1.44f),
                new Vector3(direction*2.47f,.97f,-1.56f),.035f,seam,false);
            Beam(name+"SeamB",new Vector3(direction*2.27f,1.79f,-1.54f),
                new Vector3(direction*3.13f,1.64f,-1.40f),.032f,seam,false);
            Beam(name+"SeamC",new Vector3(direction*1.43f,2.55f,-1.32f),
                new Vector3(direction*2.12f,2.66f,-1.46f),.028f,seam,false);
            // Native walking geometry follows the faceted rock, with separate
            // feet so the open spring mouth retains its physical clearance.
            var collision=new GameObject(name+"Collision");collision.transform.SetParent(Root.transform,false);collision.transform.localPosition=at+Vector3.up*1.75f;
            collision.AddComponent<BoxCollider>().size=new Vector3(2.7f,3.5f,2.7f);
        }
        static void RailCurve9()
        {
            const int count=30;Material ballast=Mat("RailBallast",new Color(.34f,.31f,.27f)),timber=Mat("TrackTimber",new Color(.21f,.18f,.13f));
            Vector3 At(float t,float radius=9)=>new Vector3(4.5f-radius*Mathf.Cos(t),0,4.5f-radius*Mathf.Sin(t));
            for(int i=0;i<count;i++)
            {
                float t0=i*Mathf.PI/2/count,t1=(i+1)*Mathf.PI/2/count;
                Vector3 a=At(t0),b=At(t1),mid=(a+b)*.5f;
                var bed=Box("CurvedBallast"+i,mid+Vector3.up*-.14f,new Vector3(3.2f,.22f,Vector3.Distance(a,b)+.035f),ballast,false);bed.transform.localRotation=Quaternion.LookRotation(b-a);
                var tie=Box("CurvedSleeper"+i,At((t0+t1)*.5f)+Vector3.up*.01f,new Vector3(2.65f,.16f,.22f),timber,false);tie.transform.localRotation=Quaternion.LookRotation(b-a);
                foreach(int side in new[]{-1,1}){Beam("CurveRail"+side+"_"+i,At(t0,9+side*.7175f)+Vector3.up*.19f,At(t1,9+side*.7175f)+Vector3.up*.19f,.1f,Steel,false);}
            }
        }
        static void SplitDish()
        {
            for(int s=-1;s<=1;s+=2)Beam("TowerLeg"+s,new Vector3(s*1.6f,0,0),new Vector3(s*.65f,6.6f,0),.15f,Steel);
            for(int y=1;y<=6;y++)Beam("CrossTie"+y,new Vector3(-1.5f+y*.13f,y,0),new Vector3(1.5f-y*.13f,y,0),.1f,Rust);
            var verts=new List<Vector3>();var tris=new List<int>();
            for(int half=-1;half<=1;half+=2)for(int ring=0;ring<8;ring++)for(int angular=0;angular<24;angular++)
            {
                int start=verts.Count;
                for(int corner=0;corner<4;corner++)
                {
                    float r=(ring+((corner==1||corner==2)?1:0))*3.4f/8;
                    float a=(angular+((corner>=2)?1:0))*Mathf.PI/24-Mathf.PI/2;
                    float xx=half*(.16f+r*Mathf.Cos(a)),yy=r*Mathf.Sin(a);
                    verts.Add(new Vector3(xx,6.5f+yy,.8f-r*r*.085f));
                }
                tris.AddRange(new[]{start,start+1,start+2,start,start+2,start+3,start+2,start+1,start,start+3,start+2,start});
            }
            MeshPart("SplitReflector",verts,tris,Mat("AntennaAluminium",new Color(.59f,.61f,.57f),true),false);
            Beam("FeedHornSupport",new Vector3(0,6.5f,.7f),new Vector3(0,6.5f,2.6f),.1f,Steel,false);
            Shape("Receiver",PrimitiveType.Sphere,new Vector3(0,6.5f,2.6f),Vector3.one*.35f,Rust,false);
            Box("AntennaFoot",new Vector3(0,.12f,0),new Vector3(4,.24f,2.5f),Concrete);
        }
        static void AtmosphereSensor()
        {
            Cylinder("InstrumentMast",new Vector3(0,1.7f,0),.07f,3.4f,Steel);
            Box("SensorCabinet",new Vector3(0,.7f,0),new Vector3(.45f,.6f,.3f),Concrete);
            Beam("AnemometerArm",new Vector3(-.55f,3.4f,0),new Vector3(.55f,3.4f,0),.04f,Steel,false);
            for(int i=0;i<3;i++){float a=i*Mathf.PI*2/3;Shape("WindCup"+i,PrimitiveType.Sphere,new Vector3(Mathf.Cos(a)*.5f,3.4f,Mathf.Sin(a)*.5f),new Vector3(.15f,.09f,.15f),Rust,false);}
            Cylinder("LightningRod",new Vector3(0,3.8f,0),.025f,.8f,Steel,false);
        }
        static void CommandBastion()
        {
            for(int s=-1;s<=1;s+=2)
            {
                Box("ArmouredCheek"+s,new Vector3(s*4.8f,1.4f,0),new Vector3(1.2f,2.8f,7.0f),Concrete);
                Box("RaisedParapet"+s,new Vector3(s*4.8f,3.0f,0),new Vector3(1.3f,.5f,7.2f),Steel);
                for(int i=0;i<3;i++)Box("FiringSlit"+s+i,new Vector3(s*5.42f,1.95f,-2+i*2),new Vector3(.02f,.15f,.75f),Rubber,false);
            }
            Box("RearArmour",new Vector3(0,1.4f,3.55f),new Vector3(10.5f,2.8f,.8f),Concrete);
            Box("OpenEntranceHeader",new Vector3(0,3.0f,-3.4f),new Vector3(10.5f,.5f,.65f),Steel,false);
        }
        static void HydroTurbine()
        {
            Box("MachineFoundation",new Vector3(0,.12f,0),new Vector3(5.8f,.24f,5.2f),Concrete);
            Cylinder("TurbineVolute",new Vector3(0,1.2f,-.7f),1.7f,1.2f,Mat("TurbineEnamel",new Color(.18f,.31f,.29f),true));
            Cylinder("InspectionLid",new Vector3(0,1.88f,-.7f),1.35f,.15f,Steel);
            Cylinder("VerticalGenerator",new Vector3(0,2.85f,-.7f),.85f,1.75f,Steel);
            Cylinder("GeneratorCap",new Vector3(0,3.76f,-.7f),.96f,.18f,Rust);
            var input=Cylinder("PenstockMouth",new Vector3(0,.85f,1.35f),.65f,2.2f,Steel);input.transform.localRotation=Quaternion.Euler(90,0,0);
            var flange=Cylinder("PenstockFlange",new Vector3(0,.85f,2.42f),.8f,.14f,Rust);flange.transform.localRotation=Quaternion.Euler(90,0,0);
            for(int i=0;i<8;i++){float a=i*Mathf.PI/4;Box("FlangeBolt"+i,new Vector3(Mathf.Cos(a)*.72f,.85f+Mathf.Sin(a)*.72f,2.5f),new Vector3(.09f,.09f,.11f),Steel,false);}
            for(int side=-1;side<=1;side+=2)
            {
                Box("BearingFoot"+side,new Vector3(side*1.25f,.45f,-.7f),new Vector3(.55f,.65f,2.5f),Rust);
                for(int i=0;i<7;i++)Box("CoolingFin"+side+i,new Vector3(side*.91f,2.9f,-1.38f+i*.22f),new Vector3(.12f,1.15f,.08f),Rust,false);
            }
            Box("LocalPanel",new Vector3(2.2f,1.1f,-1.4f),new Vector3(.6f,1.9f,.5f),Steel);
            for(int i=0;i<3;i++)Box("PanelGauge"+i,new Vector3(2.2f,1.65f-i*.2f,-1.67f),new Vector3(.28f,.1f,.035f),Concrete,false);
        }
        static void FilterBasin()
        {
            Box("Bed",new Vector3(0,.08f,0),new Vector3(8.4f,.16f,5.4f),Concrete);
            foreach(int side in new[]{-1,1})
            {
                Box("SideWall"+side,new Vector3(side*4,.67f,0),new Vector3(.35f,1.18f,5.2f),Concrete);
                Box("EndWall"+side,new Vector3(0,.67f,side*2.5f),new Vector3(8,1.18f,.35f),Concrete);
            }
            Box("SettlingLiquid",new Vector3(0,.52f,0),new Vector3(7.6f,.12f,4.5f),Mat("SettlingOpaqueWater",new Color(.16f,.21f,.18f),true));
            for(int i=-1;i<=1;i++)Box("FilterBaffle"+i,new Vector3(i*1.8f,.74f,0),new Vector3(.15f,.9f,4.55f),Steel);
            var outlet=Cylinder("Outlet",new Vector3(4.33f,.4f,1.2f),.22f,.8f,Rust);outlet.transform.localRotation=Quaternion.Euler(0,0,90);
            for(int side=-1;side<=1;side+=2)Box("ServiceRail"+side,new Vector3(side*4.04f,1.55f,0),new Vector3(.06f,.06f,4.8f),Steel,false);
        }
        static void ReactionColumn()
        {
            Box("ConcreteFoot",new Vector3(0,.12f,0),new Vector3(4.6f,.24f,4.6f),Concrete);
            Cylinder("ReactionShell",new Vector3(0,3.1f,0),1.25f,5.3f,Steel);
            for(int i=0;i<4;i++)Cylinder("PressureRing"+i,new Vector3(0,1.1f+i*1.25f,0),1.34f,.16f,Rust);
            Cylinder("ManholeCap",new Vector3(0,5.85f,0),1.3f,.2f,Steel);
            for(int i=0;i<12;i++)Box("LadderStep"+i,new Vector3(1.6f,.45f+i*.42f,0),new Vector3(.055f,.055f,.65f),Rust,false);
            for(int side=-1;side<=1;side+=2)Box("LadderRail"+side,new Vector3(1.6f,2.8f,side*.32f),new Vector3(.07f,5.2f,.07f),Steel,false);
            var neck=Cylinder("ReturnNeck",new Vector3(0,1.1f,1.52f),.26f,1.05f,Rust);neck.transform.localRotation=Quaternion.Euler(90,0,0);
            var cap=Cylinder("Flange",new Vector3(0,1.1f,2.04f),.39f,.1f,Steel);cap.transform.localRotation=Quaternion.Euler(90,0,0);
            for(int side=-1;side<=1;side+=2)Box("Gauge"+side,new Vector3(side*.45f,3.3f,1.27f),new Vector3(.28f,.28f,.07f),Concrete,false);
        }
        static void ServiceRail()
        {
            Box("Ballast",new Vector3(0,-.14f,0),new Vector3(3.2f,.22f,12),Mat("RailBallast",new Color(.34f,.31f,.27f)),false);
            for(int i=0;i<19;i++)Box("Sleeper"+i,new Vector3(0,.01f,-5.7f+i*.6f),new Vector3(2.65f,.16f,.22f),Mat("TrackTimber",new Color(.21f,.18f,.13f)),false);
            for(int side=-1;side<=1;side+=2)
            {
                Box("RailWeb"+side,new Vector3(side*.7175f,.13f,0),new Vector3(.06f,.17f,12),Steel,false);
                Box("RailHead"+side,new Vector3(side*.7175f,.225f,0),new Vector3(.1f,.06f,12),Steel,false);
                for(int i=0;i<19;i++)Box("Chair"+side+i,new Vector3(side*.7175f,.09f,-5.7f+i*.6f),new Vector3(.22f,.045f,.25f),Rust,false);
            }
        }
        static void ChalkFilterRack()
        {
            for(int side=-1;side<=1;side+=2)
            {
                Box("Foot"+side,new Vector3(side*2.6f,.12f,0),new Vector3(.6f,.24f,1.3f),Concrete);
                Box("Post"+side,new Vector3(side*2.6f,1.55f,0),new Vector3(.14f,2.9f,.14f),Rust);
            }
            Box("UpperFrame",new Vector3(0,2.9f,0),new Vector3(5.3f,.14f,.14f),Steel);
            for(int i=-2;i<=2;i++)Box("ClothFilter"+i,new Vector3(i,1.7f,0),new Vector3(.86f,2.1f,.05f),Mat("ChalkFilterCloth",new Color(.61f,.57f,.42f)),false);
            Box("DrainTrough",new Vector3(0,.28f,0),new Vector3(5.2f,.28f,.75f),Concrete);
        }
        public static void RunRooms()
        {
            Directory.CreateDirectory(Folder);AssetDatabase.Refresh();
            Build("Kromka_ServiceMetroCar",ServiceMetroCar);
            Build("Kromka_ServiceMetroCarRoof",()=>Box("SheetRoof",new Vector3(0,3.4f,0),new Vector3(3.15f,.16f,10.3f),Steel,false));
            Build("Kromka_ServiceGateFrame",ServiceGateFrame);
            AssetDatabase.SaveAssets();Debug.Log("[ROA ROOM ASSETS] PASS: authored metro carriage, separate roof and service portal");
        }
        static void ServiceGateFrame()
        {
            for(int side=-1;side<=1;side+=2)
            {
                Box("Foot"+side,new Vector3(side*4.8f,.15f,0),new Vector3(.9f,.3f,1.6f),Concrete);
                Box("Post"+side,new Vector3(side*4.8f,1.9f,0),new Vector3(.4f,3.5f,.45f),Steel);
                Beam("Brace"+side,new Vector3(side*4.8f,3.2f,0),new Vector3(side*3.3f,3.75f,0),.18f,Rust,false);
            }
            Box("GateLintel",new Vector3(0,3.75f,0),new Vector3(10.2f,.35f,.55f),Steel,false);
            for(int side=-1;side<=1;side+=2)Box("SignalPlate"+side,new Vector3(side*4.1f,3.4f,-.31f),new Vector3(.4f,.55f,.08f),Rust,false);
        }
        static void ServiceMetroCar()
        {
            var paint=Mat("MetroServiceEnamel",new Color(.19f,.26f,.24f),true);
            Box("Chassis",new Vector3(0,.48f,0),new Vector3(2.7f,.25f,9.7f),Steel);
            Box("Floor",new Vector3(0,.68f,0),new Vector3(2.75f,.16f,9.9f),Steel);
            for(int side=-1;side<=1;side+=2)
            {
                Box("LowerBody"+side,new Vector3(side*1.42f,1.25f,0),new Vector3(.14f,1,10),paint);
                Box("Header"+side,new Vector3(side*1.42f,3.02f,0),new Vector3(.14f,.55f,10),paint);
                for(int i=0;i<7;i++)
                {
                    float z=-4.5f+i*1.5f;
                    Box("WindowPillar"+side+i,new Vector3(side*1.42f,2.25f,z),new Vector3(.18f,1.1f,.12f),Steel);
                    if(i<6)Box("Window"+side+i,new Vector3(side*1.43f,2.3f,z+.75f),new Vector3(.07f,.85f,1.2f),Mat("MetroWindow",new Color(.06f,.105f,.105f)),false);
                }
                for(int bogie=-1;bogie<=1;bogie+=2)for(int axle=-1;axle<=1;axle+=2)
                {
                    var wheel=Cylinder("Wheel"+side+bogie+axle,new Vector3(side*1.18f,.33f,bogie*3.3f+axle*.65f),.33f,.16f,Steel);
                    wheel.transform.localRotation=Quaternion.Euler(0,0,90);
                }
                Box("RunningStripe"+side,new Vector3(side*1.5f,1.55f,0),new Vector3(.025f,.10f,9.8f),Rust,false);
            }
            for(int end=-1;end<=1;end+=2)
            {
                Box("EndBody"+end,new Vector3(0,2.0f,end*4.95f),new Vector3(2.9f,2.6f,.15f),paint);
                Box("ServiceDoor"+end,new Vector3(0,1.9f,end*5.06f),new Vector3(1.15f,2.35f,.08f),Steel);
                Box("DoorWindow"+end,new Vector3(0,2.4f,end*5.11f),new Vector3(.7f,.65f,.035f),Mat("MetroWindow",new Color(.06f,.105f,.105f)),false);
                Box("Coupler"+end,new Vector3(0,.35f,end*5.2f),new Vector3(.55f,.3f,.4f),Steel);
                for(int side=-1;side<=1;side+=2)Box("TailLamp"+end+side,new Vector3(side*.95f,1.1f,end*5.06f),new Vector3(.17f,.17f,.045f),Rust,false);
            }
        }
        public static void Run()
        {
            Directory.CreateDirectory(Folder);AssetDatabase.Refresh();
            Build("Kromka_OilPumpJack",PumpJack);
            Build("Kromka_MineHeadframe",MineHeadframe);
            Build("Kromka_OreConveyor",Conveyor);
            Build("Kromka_FoundryFurnace",Furnace);
            Build("Kromka_DecontaminationGallery",DecontaminationGallery);
            Build("Kromka_DecontaminationRoof",DecontaminationRoof);
            Build("Kromka_RailSignal",RailSignal);
            Build("Kromka_GuardLookout",GuardLookout);
            Build("Kromka_CropRow",CropRow);
            Build("Kromka_TextileBale",TextileBale);
            Build("Kromka_QuarryFace",()=>RockFace(new Color(.49f,.43f,.32f),false));
            Build("Kromka_OreFace",()=>RockFace(new Color(.24f,.19f,.16f),true));
            Build("Kromka_CeramicFace",()=>RockFace(new Color(.68f,.65f,.53f),false));
            AssetDatabase.SaveAssets();Debug.Log("[ROA INDUSTRY ASSETS] PASS: thirteen authored machinery/landform prefabs, root scale one");
        }
        static void Build(string id,Action build)
        {
            Root=new GameObject(id);
            try{build();PrefabUtility.SaveAsPrefabAsset(Root,Folder+"/"+id+".prefab");}
            finally{Object.DestroyImmediate(Root);Root=null;}
        }
        public static void RunSurfaceMaterials()
        {
            Materials.Clear();
            Mat("IndustrialFoundation", new Color(.45f,.43f,.37f));
            Mat("DecontaminationLining", new Color(.51f,.49f,.27f));
            Mat("IndustrialSteel", new Color(.22f,.24f,.23f), true);
            Mat("IndustrialOxide", new Color(.39f,.23f,.13f), true);
            AssetDatabase.SaveAssets();
            Debug.Log("[INDUSTRIAL SURFACES] PASS: textured concrete, steel and oxide; native meshes and collision untouched.");
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }

        static bool IsGeologySurface(string key)
        {
            return key.StartsWith("NaturalChalk",StringComparison.Ordinal)
                ||key.StartsWith("CeramicStratum",StringComparison.Ordinal)||key=="CeramicFace"
                ||key.StartsWith("QuarryStratum",StringComparison.Ordinal)||key=="QuarryFace"
                ||key.StartsWith("IronStratum",StringComparison.Ordinal)||key=="IronFace"
                ||key=="SluiceChalk"||key=="SluiceDarkChalk"
                ||key.StartsWith("SluiceCliffFace",StringComparison.Ordinal)
                ||key=="SluiceBrokenCrown"||key=="SluiceErosion";
        }

        public static void RunGeologyMaterials()
        {
            int count=0;
            foreach(string guid in AssetDatabase.FindAssets("t:Material",new[]{Folder}))
            {
                Material material=AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                if(material==null||!IsGeologySurface(material.name))continue;
                Color authored=material.color;
                if(material.shader.name==RealmOfAshes.World.RoaGroundTextures.ShaderName)
                    authored=new Color(authored.r*.45f,authored.g*.45f,authored.b*.45f,1);
                ConfigureSurfaceMaterial(material,material.name,authored);
                EditorUtility.SetDirty(material);count++;
            }
            if(count==0)throw new InvalidOperationException("No authored geological materials");
            AssetDatabase.SaveAssets();
            Debug.Log("[GEOLOGY SURFACES] PASS: "+count+" persistent strata materials; native size, meshes and collision unchanged.");
            if(Application.isBatchMode)EditorApplication.Exit(0);
        }

        static void ConfigureSurfaceMaterial(Material result,string key,Color color)
        {
            bool steel=key=="IndustrialSteel",oxide=key=="IndustrialOxide";
            bool geology=IsGeologySurface(key);
            if(!geology&&!steel&&!oxide&&key!="IndustrialFoundation"&&key!="DecontaminationLining")return;
            string preset=geology?(key.StartsWith("Iron",StringComparison.Ordinal)?"iron_scree":"chalk"):"wet_concrete";
            Material recipe=RealmOfAshes.World.RoaGroundTextures.CreateMaterial(preset,key+"_Recipe",false);
            if(recipe==null)throw new InvalidOperationException("Infrastructure surface texture set unavailable: "+key);
            try
            {
                if(key.StartsWith("NaturalChalkGecko",StringComparison.Ordinal))
                {
                    // Metric surface UVs keep the same grain density on the
                    // steep exposed strata and their sloping crown.
                    result.shader=Shader.Find("Universal Render Pipeline/Lit");
                    result.SetTexture("_BaseMap",recipe.GetTexture("_GroundAlbedo"));
                    result.SetTexture("_BumpMap",recipe.GetTexture("_GroundNormal"));
                    result.SetTextureScale("_BaseMap",Vector2.one);
                    result.SetTextureOffset("_BaseMap",Vector2.zero);
                    result.SetColor("_BaseColor",new Color(color.r/.45f,color.g/.45f,color.b/.45f,1));
                    result.SetFloat("_BumpScale",.75f);result.EnableKeyword("_NORMALMAP");
                    result.SetFloat("_Metallic",0);result.SetFloat("_Smoothness",.12f);
                    return;
                }
                result.shader=recipe.shader;
                result.CopyPropertiesFromMaterial(recipe);
                result.SetFloat("_MacroStrength",0f);
                result.SetFloat("_GroundTiling",geology?1.6f:steel||oxide?1.1f:2.3f);
                result.SetFloat("_GroundSaturation",geology?.35f:steel?.12f:.5f);
                result.SetFloat("_NormalStrength",geology?.9f:steel||oxide?.22f:.75f);
                result.SetFloat("_Metallic",steel?.55f:oxide?.16f:0f);
                result.SetFloat("_DrySmoothness",steel?.52f:oxide?.24f:.16f);
                result.SetColor("_BaseColor",new Color(color.r/.45f,color.g/.45f,color.b/.45f,1));
            }
            finally{Object.DestroyImmediate(recipe);}
        }

        static Material Mat(string key,Color color,bool metal=false)
        {
            if(Materials.TryGetValue(key,out Material existing))return existing;
            string path=Folder+"/"+key+".mat";
            Material result=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(result==null){result=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=key};AssetDatabase.CreateAsset(result,path);}
            result.color=color;result.SetFloat("_Metallic",metal?.55f:0);result.SetFloat("_Smoothness",metal?.25f:.08f);
            ConfigureSurfaceMaterial(result,key,color);
            Materials[key]=result;EditorUtility.SetDirty(result);return result;
        }
        static Material Steel=>Mat("IndustrialSteel",new Color(.22f,.24f,.23f),true);
        static Material Rust=>Mat("IndustrialOxide",new Color(.39f,.23f,.13f),true);
        static Material Concrete=>Mat("IndustrialFoundation",new Color(.45f,.43f,.37f));
        static Material Rubber=>Mat("IndustrialBelt",new Color(.07f,.08f,.075f));
        static GameObject Shape(string name,PrimitiveType kind,Vector3 at,Vector3 size,Material material,bool collider=true)
        {
            GameObject go=GameObject.CreatePrimitive(kind);go.name=name;go.transform.SetParent(Root.transform,false);
            go.transform.localPosition=at;go.transform.localScale=size;go.GetComponent<Renderer>().sharedMaterial=material;
            if(!collider)Object.DestroyImmediate(go.GetComponent<Collider>());return go;
        }
        static GameObject Box(string name,Vector3 at,Vector3 size,Material material,bool collider=true)=>Shape(name,PrimitiveType.Cube,at,size,material,collider);
        static GameObject Cylinder(string name,Vector3 at,float radius,float length,Material material,bool collider=true)=>Shape(name,PrimitiveType.Cylinder,at,new Vector3(radius*2,length*.5f,radius*2),material,collider);
        static void Beam(string name,Vector3 a,Vector3 b,float width,Material material,bool collider=true)
        {
            GameObject go=Box(name,(a+b)*.5f,new Vector3(width,Vector3.Distance(a,b),width),material,collider);
            go.transform.localRotation=Quaternion.FromToRotation(Vector3.up,(b-a).normalized);
        }
        static void PumpJack()
        {
            Box("ConcreteBed",new Vector3(0,.12f,0),new Vector3(13,.24f,4.8f),Concrete);
            for(int side=-1;side<=1;side+=2)
            {
                Beam("AFootRear"+side,new Vector3(-1.9f,.24f,side*1.25f),new Vector3(0,4.85f,side*.8f),.3f,Steel);
                Beam("AFootFront"+side,new Vector3(2,.24f,side*1.25f),new Vector3(0,4.85f,side*.8f),.3f,Steel);
                Beam("Brace"+side,new Vector3(-1.3f,1.7f,side*1.12f),new Vector3(1.3f,1.7f,side*1.12f),.18f,Rust);
                Beam("BraceDiagonal"+side,new Vector3(-1.3f,1.7f,side*1.12f),new Vector3(.5f,3.6f,side*.9f),.12f,Steel);
            }
            Beam("WalkingBeam",new Vector3(-4.5f,5.1f,0),new Vector3(4.9f,4.75f,0),.48f,Rust);
            Box("PivotBearing",new Vector3(0,4.85f,0),new Vector3(.9f,.65f,1.9f),Steel);
            // Curved horsehead follows the rod's vertical tangent; two cheek plates.
            for(int side=-1;side<=1;side+=2)
            {
                var v=new List<Vector3>();var t=new List<int>();
                for(int i=0;i<=12;i++){float a=Mathf.Lerp(-70,65,i/12f)*Mathf.Deg2Rad;v.Add(new Vector3(4.7f+.75f*Mathf.Cos(a),4.55f+1.3f*Mathf.Sin(a),side*.37f));v.Add(new Vector3(4.7f+.43f*Mathf.Cos(a),4.55f+.96f*Mathf.Sin(a),side*.37f));}
                for(int i=0;i<12;i++)t.AddRange(new[]{i*2,i*2+1,i*2+2,i*2+1,i*2+3,i*2+2});
                MeshPart("Horsehead"+side,v,t,Rust,false);
            }
            Box("Wellhead",new Vector3(5.45f,.55f,0),new Vector3(.75f,.6f,.8f),Steel);
            Beam("PolishedRod",new Vector3(5.45f,.8f,0),new Vector3(5.45f,4.35f,0),.075f,Steel,false);
            Beam("Bridle",new Vector3(5.35f,5.1f,.37f),new Vector3(5.45f,4.35f,0),.045f,Rubber,false);
            Beam("BridleOther",new Vector3(5.35f,5.1f,-.37f),new Vector3(5.45f,4.35f,0),.045f,Rubber,false);
            Box("DriveMotor",new Vector3(-4.6f,.78f,0),new Vector3(1.7f,1.05f,1.5f),Steel);
            for(int side=-1;side<=1;side+=2)
            {
                var crank=Cylinder("Crank"+side,new Vector3(-3.3f,1.65f,side*.9f),.78f,.2f,Rust);crank.transform.localRotation=Quaternion.Euler(90,0,0);
                Box("Counterweight"+side,new Vector3(-3.3f,1.15f,side*.94f),new Vector3(1.35f,.65f,.3f),Steel);
                Beam("Pitman"+side,new Vector3(-3.6f,2.1f,side*.9f),new Vector3(-3.2f,5.05f,side*.5f),.16f,Steel);
            }
            for(int i=0;i<4;i++)Box("ServiceStep"+i,new Vector3(-5.7f,.16f+i*.11f,-1.7f+i*.25f),new Vector3(.8f,.15f,.3f),Steel);
        }
        static void MineHeadframe()
        {
            for(int x=-1;x<=1;x+=2)for(int z=-1;z<=1;z+=2)
            {
                Box("Foot"+x+z,new Vector3(x*2.4f,.2f,z*2.4f),new Vector3(1,.4f,1),Concrete);
                Beam("Leg"+x+z,new Vector3(x*2.4f,.4f,z*2.4f),new Vector3(x*1.4f,9,z*1.3f),.32f,Steel);
                Beam("SideBrace"+x+z,new Vector3(x*2.1f,2.5f,z*2.1f),new Vector3(-x*1.65f,7,z*1.55f),.16f,Rust);
            }
            Box("ShaftCollarNorth",new Vector3(0,.3f,1.9f),new Vector3(3.8f,.6f,.55f),Concrete);
            Box("ShaftCollarSouth",new Vector3(0,.3f,-1.9f),new Vector3(3.8f,.6f,.55f),Concrete);
            Box("ShaftCollarEast",new Vector3(1.9f,.3f,0),new Vector3(.55f,.6f,3.8f),Concrete);
            Box("ShaftCollarWest",new Vector3(-1.9f,.3f,0),new Vector3(.55f,.6f,3.8f),Concrete);
            Box("ShaftSafetyGrate",new Vector3(0,.13f,0),new Vector3(3.3f,.16f,3.3f),Steel);
            Box("TopPlatform",new Vector3(0,8.8f,0),new Vector3(4.3f,.22f,4.2f),Steel);
            var sheave=Cylinder("WindingSheave",new Vector3(0,9.65f,0),.8f,.3f,Steel,false);sheave.transform.localRotation=Quaternion.Euler(0,0,90);
            Beam("RopeToCage",new Vector3(0,9.65f,.7f),new Vector3(0,.3f,.7f),.04f,Rubber,false);
            Beam("RopeToWinch",new Vector3(0,10.4f,0),new Vector3(0,1.3f,-7),.04f,Rubber,false);
            Box("WindingEngine",new Vector3(0,.7f,-7),new Vector3(2.4f,1.4f,2.4f),Steel);
            for(int i=0;i<18;i++)Beam("LadderRung"+i,new Vector3(2.1f,i*.45f+.5f,-1.6f),new Vector3(2.7f,i*.45f+.5f,-1.6f),.06f,Rust,false);
            Box("WeatherRoof",new Vector3(0,10.8f,0),new Vector3(4.6f,.14f,4.4f),Rust,false);
        }
        static void OreTransferChute()
        {
            var vertices=new List<Vector3>();var triangles=new List<int>();
            for(int i=0;i<2;i++){float x=i*7f,y=4.3f-i*.9f;vertices.Add(new Vector3(x,y,-.7f));vertices.Add(new Vector3(x,y,.7f));}
            triangles.AddRange(new[]{0,1,2,1,3,2});
            MeshPart("TransferBed",vertices,triangles,Steel,true);
            foreach(int side in new[]{-1,1}){Beam("ChuteSide"+side,new Vector3(0,4.6f,side*.73f),new Vector3(7,3.7f,side*.73f),.16f,Rust,false);Beam("ChuteBrace"+side,new Vector3(0,0,side*.8f),new Vector3(0,4.3f,side*.8f),.16f,Steel);}
            Box("OutletHood",new Vector3(7,3.28f,0),new Vector3(1.25f,.55f,1.55f),Rust,false);
        }
        static void Conveyor()
        {
            Beam("BeltFrame",new Vector3(0,1.3f,-9),new Vector3(0,4.3f,9),1.6f,Steel);
            var belt=Box("MovingBelt",new Vector3(0,2.95f,0),new Vector3(1.3f,.09f,18.3f),Rubber);belt.transform.localRotation=Quaternion.Euler(-9.46f,0,0);
            for(int i=0;i<=6;i++)for(int side=-1;side<=1;side+=2){float z=-9+i*3,h=1.3f+i*.5f;Beam("Support"+i+side,new Vector3(side*.95f,0,z),new Vector3(side*.95f,h,z),.15f,Steel);Beam("SideRail"+i+side,new Vector3(side*.85f,h+.18f,z),new Vector3(side*.85f,h+.68f,z),.09f,Rust);}
            Box("ReceivingHopper",new Vector3(0,1.2f,-9),new Vector3(2.5f,1.5f,2.5f),Rust);
            Box("DriveHousing",new Vector3(1.2f,4.25f,8),new Vector3(.9f,.8f,1),Steel);
        }
        static void Furnace()
        {
            Box("RefractoryBed",new Vector3(0,.18f,0),new Vector3(7,.36f,8),Concrete);
            Box("FurnaceHousing",new Vector3(0,2.25f,0),new Vector3(4.7f,4.1f,5.5f),Rust);
            Box("ChargeDoor",new Vector3(0,1.7f,-2.8f),new Vector3(2.1f,2.5f,.12f),Steel);
            Box("ChargeApron",new Vector3(0,.28f,-3.5f),new Vector3(2.8f,.2f,1.4f),Steel);
            Cylinder("ExhaustStack",new Vector3(1,8,1.2f),.55f,9,Steel);
            Box("ExhaustCap",new Vector3(1,12.6f,1.2f),new Vector3(1.8f,.16f,1.8f),Steel,false);
            for(int i=0;i<4;i++)Box("CladdingSeam"+i,new Vector3(0,.9f+i,.0f),new Vector3(4.82f,.08f,5.62f),Steel,false);
            Cylinder("TapLadle",new Vector3(3.05f,.75f,0),.8f,1.4f,Steel);
            Beam("TapChannel",new Vector3(2.3f,1.3f,0),new Vector3(3.1f,1.15f,0),.35f,Rust);
        }
        static void TextileBale()
        {
            var cloth=Mat("CanvasBale",new Color(.52f,.47f,.34f));
            Box("FoldedCanvas",new Vector3(0,.43f,0),new Vector3(1.3f,.86f,1.6f),cloth);
            for(int side=-1;side<=1;side+=2){Box("PackingBand"+side,new Vector3(side*.36f,.435f,0),new Vector3(.075f,.875f,1.62f),Rubber,false);}
        }
        static void RailSignal()
        {
            Box("Foundation",new Vector3(0,.17f,0),new Vector3(.9f,.34f,.9f),Concrete);
            Cylinder("SignalPost",new Vector3(0,2.3f,0),.12f,4.3f,Steel);
            Box("SignalHousing",new Vector3(0,4.1f,0),new Vector3(.52f,1.35f,.38f),Steel);
            for(int i=0;i<3;i++)
            {
                var lens=Cylinder("Lamp"+i,new Vector3(0,4.55f-i*.4f,-.22f),.14f,.04f,
                    Mat("SignalLens"+i,i==0?new Color(.51f,.09f,.04f):i==1?new Color(.45f,.34f,.04f):new Color(.1f,.31f,.14f)),false);
                lens.transform.localRotation=Quaternion.Euler(90,0,0);
                Box("LampHood"+i,new Vector3(0,4.72f-i*.4f,-.32f),new Vector3(.4f,.07f,.34f),Steel,false);
            }
            Box("SwitchBox",new Vector3(.3f,.85f,0),new Vector3(.3f,.7f,.5f),Steel);
        }
        static void GuardLookout()
        {
            for(int x=-1;x<=1;x+=2)for(int z=-1;z<=1;z+=2)
            {
                Box("Foot"+x+z,new Vector3(x*1.7f,.15f,z*1.7f),new Vector3(.65f,.3f,.65f),Concrete);
                Beam("Leg"+x+z,new Vector3(x*1.7f,.3f,z*1.7f),new Vector3(x*1.5f,5,z*1.5f),.17f,Steel);
                Beam("CrossBrace"+x+z,new Vector3(x*1.7f,.7f,z*1.7f),new Vector3(-x*1.5f,4.7f,z*1.5f),.1f,Rust);
            }
            Box("WatchDeck",new Vector3(0,5,0),new Vector3(3.8f,.18f,3.8f),Steel,false);
            for(int side=-1;side<=1;side+=2){Box("RailX"+side,new Vector3(0,5.8f,side*1.8f),new Vector3(3.7f,.12f,.12f),Steel,false);Box("RailZ"+side,new Vector3(side*1.8f,5.8f,0),new Vector3(.12f,.12f,3.7f),Steel,false);Beam("RoofPost"+side,new Vector3(side*1.55f,5,1.55f),new Vector3(side*1.55f,7.1f,1.55f),.12f,Steel,false);}
            Box("WeatherRoof",new Vector3(0,7.1f,0),new Vector3(4.3f,.16f,4.3f),Rust,false);
            for(int i=0;i<12;i++)Beam("LadderRung"+i,new Vector3(1.95f,.5f+i*.4f,-1.45f),new Vector3(1.95f,.5f+i*.4f,-.8f),.055f,Steel,false);
        }
        static void DecontaminationGallery()
        {
            var lining=Mat("DecontaminationLining",new Color(.51f,.49f,.27f));
            Box("FloorTray",new Vector3(0,.06f,0),new Vector3(4.6f,.12f,22),Steel,false);
            for(int side=-1;side<=1;side+=2)
            {
                Box("SealedSideWall"+side,new Vector3(side*2.3f,1.4f,0),new Vector3(.16f,2.8f,22),lining);
                for(int i=0;i<5;i++)Box("PortalLeg"+side+i,new Vector3(side*2.1f,1.4f,-10.5f+i*5.25f),new Vector3(.15f,2.8f,.15f),Steel);
                Beam("SupplyPipe"+side,new Vector3(side*1.94f,2.2f,-7),new Vector3(side*1.94f,2.2f,3.5f),.08f,Steel,false);
                for(int i=0;i<5;i++)Beam("SprayNozzle"+side+i,new Vector3(side*1.94f,2.2f,-6+i*2.2f),new Vector3(side*1.72f,2.06f,-6+i*2.2f),.05f,Steel,false);
                Box("Drain"+side,new Vector3(side*1.8f,.125f,0),new Vector3(.2f,.035f,21.5f),Rubber,false);
            }
            for(int i=0;i<5;i++)Box("PortalHeader"+i,new Vector3(0,2.8f,-10.5f+i*5.25f),new Vector3(4.5f,.16f,.16f),Steel,false);
            // Open portals at both ends, with inspection, wash and clean-dry
            // bays between them. Walking clearance is 4.2 m under the frame.
            for(int i=0;i<3;i++)Box("BayMarker"+i,new Vector3(0,2.68f,-9+i*8),new Vector3(1,.18f,.055f),i==2?Mat("CleanZone",new Color(.22f,.38f,.29f)):Rust,false);
        }
        static void DecontaminationRoof()
        {
            var lining=Mat("DecontaminationLining",new Color(.55f,.57f,.51f));
            for(int i=0;i<11;i++)Box("RoofPanel"+i,new Vector3(0,2.91f,-10+i*2),new Vector3(4.85f,.12f,1.94f),lining,false);
        }
        static void CropRow()
        {
            var soil=Mat("CultivatedSoil",new Color(.24f,.2f,.14f));
            Box("RaisedSoil",new Vector3(0,.09f,0),new Vector3(1.8f,.18f,18),soil,false);
            var vertices=new List<Vector3>();var triangles=new List<int>();
            for(int r=0;r<2;r++)for(int i=0;i<24;i++)
            {
                float x=r==0?-.45f:.45f,z=-8.6f+i*.74f,h=.43f+(i%3)*.08f;int k=vertices.Count;
                vertices.AddRange(new[]{new Vector3(x-.25f,.18f,z),new Vector3(x,h,z),new Vector3(x+.25f,.18f,z),new Vector3(x,.18f,z-.3f),new Vector3(x,.18f,z+.3f)});
                triangles.AddRange(new[]{k,k+1,k+2,k+3,k+1,k+4});
                int back=vertices.Count;
                for(int j=0;j<5;j++)vertices.Add(vertices[k+j]);
                triangles.AddRange(new[]{back+2,back+1,back,back+4,back+1,back+3});
            }
            MeshPart("CropLeaves",vertices,triangles,Mat("FieldCropLeaves",new Color(.27f,.34f,.15f)),false);
        }
        static void RockFace(Color color,bool ore)
        {
            var vertices=new List<Vector3>();var triangles=new List<int>();
            for(int i=0;i<=12;i++)
            {
                float x=-17+i*34/12f,wobble=Mathf.Sin(i*1.73f)*.8f;
                vertices.Add(new Vector3(x,0,-5+wobble));vertices.Add(new Vector3(x,1.2f+(i%3)*.1f,-4.7f+wobble));
                vertices.Add(new Vector3(x,1.3f+(i%3)*.1f,-1+wobble));vertices.Add(new Vector3(x,2.8f+(i%4)*.07f,-.65f+wobble));vertices.Add(new Vector3(x,2.8f,4));
            }
            for(int layer=0;layer<4;layer++)
            {
                int bands=layer%2==0?3:1;
                for(int band=0;band<bands;band++)
                {
                    var strip=new List<Vector3>();var indices=new List<int>();
                    for(int i=0;i<=12;i++)
                    {
                        Vector3 a=vertices[i*5+layer],b=vertices[i*5+layer+1];
                        float Boundary(int j)=>j==0?0:j==bands?1:(float)j/bands+Mathf.Sin(i*1.31f+j*.7f)*.035f;
                        strip.Add(Vector3.Lerp(a,b,Boundary(band)));strip.Add(Vector3.Lerp(a,b,Boundary(band+1)));
                    }
                    for(int i=0;i<12;i++){int k=i*2;indices.AddRange(new[]{k,k+1,k+2,k+1,k+3,k+2});}
                    Color stone=layer==3?Color.Lerp(color,new Color(.31f,.30f,.23f),.45f):
                        Color.Lerp(color,new Color(.21f,.22f,.19f),bands==1?.08f:new[]{.15f,.48f,.27f}[band]);
                    string key=(ore?"IronStratum":color.r>.6f?"CeramicStratum":"QuarryStratum")+layer+"Band"+band;
                    // The placed cut face already carries its authored primitive collision mask.
                    // These irregular strata are visual detail; a MeshCollider cannot be exported
                    // as the matching authoritative server collisionParts.
                    MeshPart(layer==0&&band==0?"GeologicalBenches":"GeologicalLayer"+layer+"Band"+band,strip,indices,Mat(key,stone),false);
                }
            }
            var ends=new List<int>{0,1,2,0,2,3,0,3,4,60,62,61,60,63,62,60,64,63};
            MeshPart("GeologicalEnds",vertices,ends,Mat(ore?"IronFace":color.r>.6f?"CeramicFace":"QuarryFace",color),false);
        }
        static void MeshPart(string name,List<Vector3> vertices,List<int> triangles,Material material,bool collide)
        {
            // Each mesh is a persistent authored asset, so reopening or building
            // WebGL does not depend on a transient editor object.
            string path=Folder+"/"+Root.name+"_"+name+".asset";
            Mesh mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(mesh==null){mesh=new Mesh {name=name};AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
            mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);mesh.RecalculateNormals();mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);
            var part=new GameObject(name);part.transform.SetParent(Root.transform,false);part.AddComponent<MeshFilter>().sharedMesh=mesh;
            part.AddComponent<MeshRenderer>().sharedMaterial=material;if(collide)part.AddComponent<MeshCollider>().sharedMesh=mesh;
        }
    }
}
