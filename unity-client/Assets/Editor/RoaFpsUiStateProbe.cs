#if UNITY_EDITOR
using System;
using System.Reflection;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFpsUiStateProbe
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        public static void Build(){Run();RoaMeshDetailProbe.Run();RoaCrowdPlayerProbeBuild.Build();}
        public static void Run()
        {
            var clock=new RoaRemotePresentationClock();
            Need(clock.Due(0,false,false,false,out _),"First remote state was delayed");
            Need(!clock.Due(.02f,false,false,false,out _),"Far state still updates every render frame");
            Need(clock.Due(.051f,false,false,false,out float elapsed)&&Mathf.Abs(elapsed-.051f)<.0001f,"Far animation lost accumulated delta time");
            Need(clock.Due(.06f,false,true,false,out _),"A movement/crouch/heading transition waited for cadence");
            Need(clock.Due(.07f,true,false,false,out _),"Detailed pose stopped updating every frame");
            VerifyCrowdCadence();
            var host=new GameObject("Shared glyph and state probe");
            var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var labels=host.AddComponent<RoaActorNameplates>();labels.enabled=false;
                typeof(RoaActorNameplates).GetMethod("EnsureCanvas",Private).Invoke(labels,null);
                object plate=typeof(RoaActorNameplates).GetMethod("AcquirePlate",Private).Invoke(labels,new object[]{0});
                var entry=new RoaActorNameplates.Entry{Name="Странник Alpha",IsPlayer=true,Level=12,Hp=100,MaxHp=100};
                typeof(RoaActorNameplates).GetMethod("UpdateSharedText",Private).Invoke(labels,new object[]{plate,entry});
                Type type=plate.GetType();
                var name=(RoaNameplateGraphics.Shape[])type.GetField("NameShapes").GetValue(plate);
                var level=(RoaNameplateGraphics.Shape[])type.GetField("LevelShapes").GetValue(plate);
                var badge=(RoaNameplateGraphics.Shape[])type.GetField("BadgeShapes").GetValue(plate);
                var health=(RoaNameplateGraphics.Shape[])type.GetField("Shapes").GetValue(plate);
                Need(name.Length>0 && name[0].Vertices.Length>=24 && level.Length>0,"Inactive labels lost Latin/Cyrillic glyph geometry");
                foreach(var shape in health)Need(shape.Batch.transform.parent.GetSiblingIndex()<badge[0].Batch.transform.parent.GetSiblingIndex(),
                    "A health fill covers the black level badge");
                Need(level[0].Batch.transform.parent.GetSiblingIndex()>badge[0].Batch.transform.parent.GetSiblingIndex(),
                    "Level glyphs render behind their badge");
                Need(Mathf.Abs(name[0].Vertices[0].uv0.w)>.001f,"Shared text lost its SDF scale");
                Vector2 min=new Vector2(float.PositiveInfinity,float.PositiveInfinity),max=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
                foreach(var shape in badge)foreach(var vertex in shape.Vertices){min=Vector2.Min(min,vertex.position);max=Vector2.Max(max,vertex.position);}
                Vector2 textMin=new Vector2(float.PositiveInfinity,float.PositiveInfinity),textMax=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
                foreach(var shape in level)foreach(var vertex in shape.Vertices){textMin=Vector2.Min(textMin,vertex.position);textMax=Vector2.Max(textMax,vertex.position);}
                Vector2 center=(textMin+textMax)*.5f;
                Need(badge.Length>0 && center.x>=min.x-1 && center.x<=max.x+1 && center.y>=min.y-1 && center.y<=max.y+1,
                    $"Level glyphs left their badge: glyph center {center}, badge {min}..{max}");
                var levelLabel=(TMPro.TextMeshProUGUI)type.GetField("ApocalypseLevel").GetValue(plate);
                Need(levelLabel.textInfo.lineCount==1,"Level digits wrapped onto separate lines");
                object compact=typeof(RoaActorNameplates).GetMethod("AcquirePlate",Private).Invoke(labels,new object[]{1});
                typeof(RoaActorNameplates).GetMethod("UpdateSharedText",Private).Invoke(labels,new object[]{compact,entry});
                foreach(string field in new[]{"NameShapes","LevelShapes"})
                {
                    var expected=(RoaNameplateGraphics.Shape[])type.GetField(field).GetValue(plate);
                    var actual=(RoaNameplateGraphics.Shape[])type.GetField(field).GetValue(compact);
                    Need(expected.Length==actual.Length,"A compact label lost a fallback font");
                    for(int part=0;part<expected.Length;part++)
                    {
                        Need(expected[part].Vertices.Length==actual[part].Vertices.Length,"A compact label changed glyph count");
                        for(int v=0;v<expected[part].Vertices.Length;v++)
                            Need(Vector3.Distance(expected[part].Vertices[v].position,actual[part].Vertices[v].position)<.01f,
                                "A disabled compact label shifted glyphs away from its source layout: "+field);
                    }
                }
                var root=(GameObject)type.GetField("Root").GetValue(plate);
                foreach(var graphic in root.GetComponentsInChildren<Graphic>(true))Need(!graphic.isActiveAndEnabled,"A source actor graphic still rebuilds the Canvas");
                var hurt=entry;hurt.Hp=50;
                Need((bool)typeof(RoaActorNameplates).GetMethod("SameTextContent",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{entry,hurt}),
                    "Health updates rebuild unchanged glyphs");
                var shadows=host.AddComponent<RoaCityPropShadows>();
                var renderer=cube.GetComponent<MeshRenderer>();renderer.shadowCastingMode=ShadowCastingMode.TwoSided;
                shadows.Register(renderer);Need(shadows.Tracked==1,"Small fixed prop shadow was not registered");
                shadows.Refresh(new Vector3(25,20,0),2);
                Need(renderer.shadowCastingMode==ShadowCastingMode.Off && renderer.enabled && cube.GetComponent<Collider>().enabled,"Distant shadows hid geometry or collision");
                shadows.Refresh(Vector3.zero,2);Need(renderer.shadowCastingMode==ShadowCastingMode.TwoSided,"Nearby authored shadow mode did not return");
                shadows.Refresh(new Vector3(100,20,0),3);Need(renderer.shadowCastingMode==ShadowCastingMode.TwoSided,"High quality lost authored shadows");
                shadows.Refresh(Vector3.zero,1);
                typeof(RoaCityPropShadows).GetMethod("OnDisable",Private).Invoke(shadows,null);
                Need(renderer.shadowCastingMode==ShadowCastingMode.TwoSided,"Disabling the shadow policy did not restore authored settings");
                Need(!RoaCityPropShadows.Small(new Bounds(Vector3.zero,new Vector3(10,8,10))),"Building shadows were classified as small props");
                Need(!RoaCityPropShadows.Reduce(2,19*19,false)&&RoaCityPropShadows.Reduce(2,19*19,true),"Shadow hysteresis was lost");
            }
            finally{UnityEngine.Object.DestroyImmediate(host);UnityEngine.Object.DestroyImmediate(cube);}
            Debug.Log("[UI AND REMOTE STATE] PASS: shared Cyrillic/Latin/SDF glyphs inside badges, hidden source UI, health-independent text caches; accumulated remote state time and urgent changes; small-prop shadow hysteresis/restoration with geometry and collision intact.");
        }
        static void VerifyCrowdCadence()
        {
            foreach(bool reduced in new[]{false,true})
            {
                var clocks=new RoaRemotePresentationClock[200];var elapsed=new float[200];
                for(int i=0;i<clocks.Length;i++){clocks[i]=new RoaRemotePresentationClock(i+1);clocks[i].Due(0,false,false,reduced,out _);}
                int peak=0,total=0;
                for(int frame=1;frame<=500;frame++)
                {
                    int count=0;
                    for(int i=0;i<clocks.Length;i++)if(clocks[i].Due(frame*.01f,false,false,reduced,out float dt))
                    { count++;total++;elapsed[i]+=dt; }
                    peak=Mathf.Max(peak,count);
                }
                Need(peak<80,"Remote state updates still synchronize across the whole crowd: "+peak);
                Need(total>(reduced?12000:19500),"Spreading remote state updates reduced their cadence");
                foreach(float seconds in elapsed)Need(seconds>4.90f&&seconds<5.01f,"Staggered state lost accumulated animation time");
                Need(clocks[0].Due(5.001f,false,true,reduced,out _),"Urgent combat/movement change was deferred");
                Need(clocks[0].Due(0,false,false,reduced,out _),"Clock rewind left an actor stalled");
            }
        }
    }
}
#endif
