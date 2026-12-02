using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Small stationary occupational motions. No root motion, item grants or gameplay state.</summary>
    public static class RoaNpcOccupationalPose
    {
        public struct Frame
        {
            public Vector3 Spine,Head,RightArm,LeftArm;
            // Offsets from the corresponding visible shoulder, in character axes.
            public Vector3 RightHand,LeftHand;
            public float HandsWeight,RightWrist,LeftWrist;
            public static Frame Rest => new Frame{RightHand=new Vector3(.04f,-.57f,.04f),LeftHand=new Vector3(-.04f,-.57f,.04f)};
            public static Frame Lerp(Frame a,Frame b,float t)=>new Frame{Spine=Vector3.Lerp(a.Spine,b.Spine,t),Head=Vector3.Lerp(a.Head,b.Head,t),RightArm=Vector3.Lerp(a.RightArm,b.RightArm,t),LeftArm=Vector3.Lerp(a.LeftArm,b.LeftArm,t),RightHand=Vector3.Lerp(a.RightHand,b.RightHand,t),LeftHand=Vector3.Lerp(a.LeftHand,b.LeftHand,t),HandsWeight=Mathf.Lerp(a.HandsWeight,b.HandsWeight,t),RightWrist=Mathf.Lerp(a.RightWrist,b.RightWrist,t),LeftWrist=Mathf.Lerp(a.LeftWrist,b.LeftWrist,t)};
        }
        public static bool Contains(string activity)=>activity=="clerk"||activity=="inspect"||activity=="repair"||activity=="converse"||activity=="sentry";
        public static float Period(string activity)=>activity=="clerk"||activity=="repair"?5f:activity=="inspect"?7.5f:10f;
        public static Frame Sample(string activity,float seconds,float actorPhase01)
        {
            var frame=Frame.Rest;if(!Contains(activity))return frame;
            float p=Mathf.Repeat(seconds/Period(activity)+actorPhase01,1f)*Mathf.PI*2,s=Mathf.Sin(p),c=Mathf.Cos(p),twice=Mathf.Sin(p*2),detail=Mathf.Sin(p*3);
            switch(activity)
            {
                case "clerk":
                    frame.Spine=new Vector3(.025f+.009f*c,.012f*s,0);frame.Head=new Vector3(.055f+.012f*c,.022f*s,0);frame.RightArm=new Vector3(-.025f,0,.045f);frame.LeftArm=new Vector3(-.02f,0,-.035f);
                    frame.RightHand=new Vector3(-.13f+.008f*twice,-.31f+.006f*detail,.26f+.012f*s);frame.LeftHand=new Vector3(.14f,-.34f,.23f);frame.HandsWeight=1;frame.RightWrist=.045f*twice;break;
                case "inspect":
                    frame.Spine=new Vector3(.018f,.018f*s,0);frame.Head=new Vector3(.035f+.024f*c,.06f*s,.008f*twice);
                    frame.RightHand=new Vector3(-.13f+.018f*s,-.27f+.015f*c,.25f);frame.LeftHand=new Vector3(.16f,-.34f+.012f*c,.21f+.018f*s);frame.HandsWeight=.85f;frame.RightWrist=.10f*s;frame.LeftWrist=-.055f*s;break;
                case "repair":
                    // Calm inspection/adjustment in the hands, without striking a nonexistent workbench.
                    frame.Spine=new Vector3(.035f+.008f*c,.012f*s,0);frame.Head=new Vector3(.065f+.015f*c,.024f*s,0);
                    frame.RightHand=new Vector3(-.16f+.010f*c,-.29f+.010f*twice,.27f+.013f*s);frame.LeftHand=new Vector3(.17f,-.31f,.26f);frame.HandsWeight=1;frame.RightWrist=.11f*twice;frame.LeftWrist=-.025f*twice;break;
                case "converse":
                    float gesture=.5f-.5f*c;frame.Spine=new Vector3(-.008f,.022f*s,0);frame.Head=new Vector3(.012f*twice,.045f*s,.012f*s);
                    frame.RightHand=new Vector3(.03f,-.56f+.035f*gesture,.05f+.035f*gesture);frame.LeftHand=new Vector3(-.045f-.045f*gesture,-.52f+.20f*gesture,.08f+.15f*gesture);frame.HandsWeight=.8f;frame.LeftWrist=.09f*s;break;
                case "sentry":
                    frame.Spine=new Vector3(-.012f,.016f*s,0);frame.Head=new Vector3(-.010f+.006f*c,.11f*s,.005f*twice);
                    // The normal weapon presentation retains both grips and the current firearm stance.
                    break;
            }
            return frame;
        }
        public sealed class Motion
        {
            string target=string.Empty;float phase,start;Frame from=Frame.Rest;
            public void Set(string activity,float actorPhase01,float now)
            {
                string next=Contains(activity)?activity:string.Empty;if(next==target)return;
                from=At(now);target=next;phase=actorPhase01;start=now;
            }
            public Frame At(float now)=>Frame.Lerp(from,Sample(target,now,phase),Mathf.SmoothStep(0,1,Mathf.Clamp01((now-start)/.35f)));
            public bool Fading(float now)=>!string.IsNullOrEmpty(target)||now-start<.35f;
        }
    }
}
