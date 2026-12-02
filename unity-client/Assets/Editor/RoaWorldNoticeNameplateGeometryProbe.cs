#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Scoped fixture extension to existing real-Canvas notice probe. This deliberately
    // tests production placement and uploaded batch geometry, not live actor collection.
    public sealed class RoaWorldNoticeNameplateGeometryProbe : IDisposable
    {
        const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        GameObject root;
        RoaNameplateGraphics graphics;
        RoaNameplateGraphics.Shape[] names,body,badge,level;
        Camera camera;
        int height;
        object plate;
        Vector2 position;
        Rect safe;
        readonly List<Rect> occupied=new List<Rect>(48);
        static object Get(object o,string name)=>o.GetType().GetField(name,F).GetValue(o);
        static object Call(object o,string name,params object[] args)=>o.GetType().GetMethod(name,F).Invoke(o,args);
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static JObject R(Rect r)=>new JObject{["x"]=r.x,["y"]=r.y,["width"]=r.width,["height"]=r.height};

        public static IDisposable Attach(GameObject parent,Camera camera,int width,int height,bool mobile,
            RoaHudCanvas hud,RoaKromkaShiftAndDetector shift,RoaWorldActivityCanvas activity,
            RoaCombatFeedbackCanvas feedback,JArray cases,int page)
        {
            var fixture=new RoaWorldNoticeNameplateGeometryProbe();
            try { fixture.Build(parent,camera,width,height,mobile,hud,shift,activity,feedback,cases,page);return fixture; }
            catch { fixture.Dispose();throw; }
        }
        void Build(GameObject parent,Camera view,int width,int captureHeight,bool mobile,
            RoaHudCanvas hud,RoaKromkaShiftAndDetector shift,RoaWorldActivityCanvas activity,
            RoaCombatFeedbackCanvas feedback,JArray cases,int page)
        {
            camera=view;height=captureHeight;safe=new Rect(0,0,width,height);
            root=new GameObject("Owned notice nameplate geometry fixture");root.transform.SetParent(parent.transform,false);
            var labels=root.AddComponent<RoaActorNameplates>();labels.enabled=false;
            Call(labels,"EnsureCanvas");plate=Call(labels,"AcquirePlate",0);
            var canvas=(Canvas)Get(labels,"_canvas");canvas.renderMode=RenderMode.ScreenSpaceCamera;
            canvas.worldCamera=camera;canvas.planeDistance=1f;
            var scaler=canvas.GetComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ConstantPixelSize;scaler.scaleFactor=1f;
            Canvas.ForceUpdateCanvases();
            var entry=new RoaActorNameplates.Entry{Name="Боецstvor",IsPlayer=true,IsSelf=true,Level=1,Hp=85,MaxHp=100};
            Call(labels,"UpdateSharedText",plate,entry);
            graphics=(RoaNameplateGraphics)Get(labels,"_graphics");
            names=(RoaNameplateGraphics.Shape[])Get(plate,"NameShapes");body=(RoaNameplateGraphics.Shape[])Get(plate,"Shapes");
            badge=(RoaNameplateGraphics.Shape[])Get(plate,"BadgeShapes");level=(RoaNameplateGraphics.Shape[])Get(plate,"LevelShapes");
            Need(names!=null && names.Length>0 && body!=null && body.Length>0,"Actual imported glyph/body geometry absent");
            Need((bool)Get(plate,"HasNameBounds") && (bool)Get(plate,"HasBodyBounds"),"Production cached bounds missing");
            var font=(TMPro.TMP_Text)Get(plate,"ApocalypseEnemyName");float fontSize=font.fontSize;
            RectTransform notice=(RectTransform)Get(feedback,"_noticeRect");Rect noticeBounds=Panel(notice);
            Collect(hud,shift,activity,feedback);
            position=new Vector2(width*.36f,height*.5f);Draw(0);
            Rect initial=Uploaded(names);
            // Place the actual fixture glyphs at the observed mobile edge overlap.
            // This is explicit fixture positioning, not a fabricated live-player witness.
            float desiredTop=noticeBounds.yMax+(mobile?-6f:12f);
            position+=new Vector2(noticeBounds.xMin+16f-initial.xMin,initial.yMin-desiredTop);
            Draw(0);Rect normal=Uploaded(names), originalBody=BodyBounds();
            Need(normal.Overlaps(noticeBounds)==mobile,"Actual fixture normal glyph/notice intersection differs from intended case");
            float offset=Offset();Draw(offset);Rect final=Uploaded(names);
            if(mobile)
            {
                Need(offset<0 && offset>=-64 && final.yMin>normal.yMin && final.yMin-normal.yMin<=64.01f,"Actual uploaded glyph movement is not bounded downward");
                Need(!final.Overlaps(noticeBounds),"Mobile final glyph still covered by notice");
            }
            else Need(offset==0 && final==normal,"Clear desktop title moved");
            Need(Mathf.Abs(final.xMin-normal.xMin)<.01f && BodyBounds()==originalBody,"Name detached horizontally or body moved");
            foreach(Rect r in occupied)Need(!final.Overlaps(r),"Uploaded name overlaps actual collected HUD/activity/shift/notice");
            Need(font.fontSize==fontSize && Mathf.Approximately(canvas.scaleFactor,1f),"Font or physical pixel scale changed");
            // Real visible/hidden panel state, restored synchronously; no invented rectangle list.
            bool active=notice.gameObject.activeSelf;Vector2 size=notice.sizeDelta;
            try
            {
                notice.gameObject.SetActive(false);Collect(hud,shift,activity,feedback);
                Need(Offset()==0,"Hidden notice retained displacement or this fixture intersects another real panel");
                notice.gameObject.SetActive(active);
                notice.sizeDelta=new Vector2(size.x,size.y+160f/((Canvas)Get(feedback,"_canvas")).scaleFactor);
                Canvas.ForceUpdateCanvases();Collect(hud,shift,activity,feedback);
                Need(Offset()==0,"Both blocked placements must retain original, not hide or unboundedly shift name");
                Draw(0);Need(Uploaded(names).Overlaps(Panel(notice)),"Negative fixture did not actually cover original glyph");
            }
            finally {notice.sizeDelta=size;notice.gameObject.SetActive(active);Canvas.ForceUpdateCanvases();Collect(hud,shift,activity,feedback);Draw(offset);}
            Need(Uploaded(names)==final && BodyBounds()==originalBody && font.fontSize==fontSize,"Fixture negative failed restoration");
            cases.Add(new JObject{["nameplateGeometryPage"]=page,["viewport"]=mobile?"mobile":"desktop",
                ["normal"]=R(normal),["finalUploadedGlyph"]=R(final),["notice"]=R(noticeBounds),["offset"]=offset,
                ["unchangedBody"]=true,["hiddenResets"]=true,["noFitRetainsOriginal"]=true,
                ["scope"]="Imported actual glyphs + production offset + actual uploaded batch mesh. Explicit fixture placement; does not prove live actor collection, physical travel or RefreshPlates wiring."});
        }
        void Collect(RoaHudCanvas hud,RoaKromkaShiftAndDetector shift,RoaWorldActivityCanvas activity,RoaCombatFeedbackCanvas feedback)
        {
            occupied.Clear();hud.CollectOccupiedScreenRects(occupied);shift.CollectOccupiedScreenRects(occupied);
            activity.CollectOccupiedScreenRects(occupied);feedback.CollectNoticeScreenRects(occupied);
            // Existing collectors use Screen.height, while this established batch fixture
            // renders to camera.targetTexture. Normalize only the top-left origin.
            for(int i=0;i<occupied.Count;i++){Rect r=occupied[i];r.y+=height-Screen.height;occupied[i]=r;}
        }
        float Offset()
        {
            var method=typeof(RoaActorNameplates).GetMethod("AdjacentNameOffset",BindingFlags.Static|BindingFlags.NonPublic);
            Need(method!=null,"Installed production placement missing");
            return (float)method.Invoke(null,new object[]{(Rect)Get(plate,"NameBounds"),(Rect)Get(plate,"BodyBounds"),position,occupied,safe,(float)height});
        }
        void Draw(float offset)
        {
            graphics.Begin();graphics.Draw(body,position,1f,RoaActorNameplates.HealthFillFraction(85,100));
            graphics.Draw(badge,position,1f,1f);graphics.Draw(names,position+new Vector2(0,offset),1f,1f);
            graphics.Draw(level,position,1f,1f);graphics.End();Canvas.ForceUpdateCanvases();
        }
        Rect BodyBounds()=>Union(Union(Uploaded(body),Uploaded(badge)),Uploaded(level));
        static Rect Union(Rect a,Rect b)=>Rect.MinMaxRect(Mathf.Min(a.xMin,b.xMin),Mathf.Min(a.yMin,b.yMin),Mathf.Max(a.xMax,b.xMax),Mathf.Max(a.yMax,b.yMax));
        Rect Uploaded(RoaNameplateGraphics.Shape[] shapes)
        {
            bool found=false;Vector2 min=default,max=default;
            Need(shapes!=null && shapes.Length>0,"Missing actual shape group");
            foreach(var shape in shapes)
            {
                var mesh=(Mesh)Get(shape.Batch,"_mesh");Need(mesh!=null,"Actual batch upload did not run");
                Vector3[] uploaded=mesh.vertices;int at=0;bool drawFound=false;
                foreach(object draw in (IList)Get(shape.Batch,"_draws"))
                {
                    var captured=(UIVertex[])Get(draw,"Vertices");
                    if(ReferenceEquals(captured,shape.Vertices))
                    {
                        drawFound=true;
                        for(int i=0;i<captured.Length;i++)
                        {
                            Vector2 p=RectTransformUtility.WorldToScreenPoint(camera,shape.Batch.rectTransform.TransformPoint(uploaded[at+i]));p.y=height-p.y;
                            if(!found){min=max=p;found=true;}else{min=Vector2.Min(min,p);max=Vector2.Max(max,p);}
                        }
                        break;
                    }
                    at+=captured.Length;
                }
                Need(drawFound,"Actual shape is absent from uploaded batch draw list");
            }
            Need(found,"No uploaded vertices measured");return Rect.MinMaxRect(min.x,min.y,max.x,max.y);
        }
        Rect Panel(RectTransform rect)
        {
            var c=new Vector3[4];rect.GetWorldCorners(c);
            Vector2 a=RectTransformUtility.WorldToScreenPoint(camera,c[0]), b=RectTransformUtility.WorldToScreenPoint(camera,c[2]);
            return new Rect(a.x,height-b.y,b.x-a.x,b.y-a.y);
        }
        public void Dispose(){if(root!=null){Object.DestroyImmediate(root);root=null;}}
    }
}
#endif
