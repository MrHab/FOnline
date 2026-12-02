#if UNITY_EDITOR
using RealmOfAshes.Game;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    public static class RoaFpsNativeAcceptance
    {
        public static void Build()
        {
            Run();
            RoaCrowdPlayerProbeBuild.Build();
        }
        public static void Prepare()
        {
            RoaMeshDetailBake.Run();
            Run();
        }
        public static void Run()
        {
            RoaNativeAnimationProbe.Run();
            RoaNativeEquipmentProbe.Run();
            RoaCrowdPerformanceProbe.Run();
            RoaFpsUiStateProbe.Run();
            RoaMeshDetailProbe.Run();
            RoaRemoteDeathProbe.Run();
            CheckNearestActors();
            CheckAnimationClock();
        }
        static void CheckAnimationClock()
        {
            var host=new GameObject("Native sampling clock probe");
            var first=new AnimationClip{legacy=true,name="first",wrapMode=WrapMode.Loop};
            var second=new AnimationClip{legacy=true,name="second",wrapMode=WrapMode.Loop};
            try
            {
                first.SetCurve("",typeof(Transform),"localPosition.x",AnimationCurve.Linear(0,0,2,2));
                second.SetCurve("",typeof(Transform),"localPosition.x",AnimationCurve.Linear(0,8,2,8));
                var animation=host.AddComponent<Animation>();animation.AddClip(first,"first");animation.AddClip(second,"second");
                animation.Play("first");var clock=new RoaNativeAnimationClock(animation,0);clock.SetManual(true,"first",0);
                clock.Sample(0,1,false);host.transform.localPosition=Vector3.right*42;
                if(clock.Sample(.1,1,false)||Mathf.Abs(host.transform.localPosition.x-42)>.001f||animation.enabled)
                    throw new System.InvalidOperationException("Native clip overwrote held IK between far samples");
                clock.CrossFade("second",.5f,.5);clock.Sample(1,1,false);
                if(Mathf.Abs(host.transform.localPosition.x-8)>.01f || animation["first"].enabled)
                    throw new System.InvalidOperationException("Manual native crossfade did not complete");
                host.transform.localPosition=Vector3.right*42;clock.Sample(2,1,true);
                if(Mathf.Abs(host.transform.localPosition.x-42)>.001f)throw new System.InvalidOperationException("Hidden rig sampled bones");
                clock.SetManual(false,"second",2);
                if(!animation.enabled || Mathf.Abs(animation["second"].time-1.5f)> .02f)
                    throw new System.InvalidOperationException("Near handoff lost native animation phase");
            }
            finally{Object.DestroyImmediate(host);Object.DestroyImmediate(first);Object.DestroyImmediate(second);}
            Debug.Log("[NATIVE CLOCK] PASS: far IK held between samples, phase preserved, fades complete, hidden bones unsampled, near handoff restored.");
        }
        static void CheckNearestActors()
        {
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var host=new GameObject("Nearest actor selection probe");
            try
            {
                var players=host.AddComponent<RoaRemotePlayers>();var type=typeof(RoaRemotePlayers).GetNestedType("Remote",System.Reflection.BindingFlags.NonPublic);
                var priority=type.GetField("PosePriority");var offer=typeof(RoaRemotePlayers).GetMethod("OfferDetailedPose",flags);
                for(int i=199;i>=0;i--){var remote=System.Activator.CreateInstance(type,true);priority.SetValue(remote,(float)i);offer.Invoke(players,new[]{remote,(object)24});}
                var heap=(System.Collections.IList)typeof(RoaRemotePlayers).GetField("_poseCandidates",flags).GetValue(players);
                if(heap.Count!=24)throw new System.InvalidOperationException("Nearest-actor budget changed");
                var selected=new System.Collections.Generic.HashSet<float>();foreach(var remote in heap)selected.Add((float)priority.GetValue(remote));
                for(int i=0;i<24;i++)if(!selected.Contains(i))throw new System.InvalidOperationException("Nearest actor selection lost actor "+i);
            }
            finally{Object.DestroyImmediate(host);}
            Debug.Log("[NEAREST ACTORS] PASS: closest 24 selected from 200 actors in reverse order.");
        }
    }
}
#endif
