using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Distant native rigs advance clip phase and fades without evaluating bones
    /// between visible samples. The final IK pose survives until the next sample.
    /// Near, riding, death and RenderTexture previews use normal Unity playback.
    /// </summary>
    public sealed class RoaNativeAnimationClock
    {
        private sealed class State
        {
            public AnimationState Clip;
            public string Name;
            public float From, To, Duration;
            public double Started;
        }
        private readonly Animation _animation;
        private readonly List<State> _active = new List<State>(4);
        private readonly int _seed;
        private RoaRemotePoseCadence _cadence;
        private double _advancedAt;
        private bool _first;
        private bool _wasHidden;
        public bool Manual { get; private set; }
        public int Samples { get; private set; }
        public RoaNativeAnimationClock(Animation animation,int seed) { _animation=animation;_seed=seed; }
        State Find(AnimationState clip,string name)
        {
            foreach(State state in _active)if(state.Name==name)return state;
            var next=new State{Clip=clip,Name=name,From=clip.weight,To=clip.weight};_active.Add(next);return next;
        }
        public void SetManual(bool manual,string current,double now,string upper = null)
        {
            if(Manual==manual)return;
            if(manual)
            {
                _animation.enabled=false;_active.Clear();_advancedAt=now;Manual=true;_first=true;_cadence.Reset();
                foreach(AnimationState clip in _animation)
                {
                    if(!clip.enabled)continue;
                    State state=Find(clip,clip.name);
                    // The upper layer may already be fading out in Unity. Its
                    // current weight is a sample, not the intended final weight.
                    if(clip.layer==1)Fade(state,state.Name==upper?1:0,.1f,now);
                }
                // Finish an in-progress Unity crossfade in the manual clock.
                if(!string.IsNullOrEmpty(current) && _animation[current]!=null)
                    CrossFade(current,.1f,now);
            }
            else
            {
                Advance(now);_animation.Sample();Manual=false;_wasHidden=false;_animation.enabled=true;
                // Unity knows only the sampled weights. Resume the remaining
                // blend without restarting either clip or resetting its time.
                foreach(State state in _active)
                {
                    float remaining=state.Duration-(float)(now-state.Started);
                    if(remaining<=0)continue;
                    float distance=Mathf.Abs(state.Clip.weight-state.To);
                    if(distance<.0001f)continue;
                    // Legacy Animation takes the duration of a full 0..1 blend.
                    float duration=remaining/distance;
                    if(state.To==1)_animation.CrossFade(state.Name,duration);
                    else if(state.Clip.layer!=0 || state.To>0)_animation.Blend(state.Name,state.To,duration);
                }
                _active.Clear();_cadence.Reset();
            }
        }
        public void Advance(double now)
        {
            if(!Manual)return;
            float dt=(float)System.Math.Max(0,now-_advancedAt);_advancedAt=now;
            for(int i=_active.Count-1;i>=0;i--)
            {
                State state=_active[i];AnimationState clip=state.Clip;
                clip.time+=dt*clip.speed;
                float blend=state.Duration>0?Mathf.Clamp01((float)(now-state.Started)/state.Duration):1;
                clip.weight=Mathf.Lerp(state.From,state.To,blend);
                if(state.To<=0 && blend>=1){clip.enabled=false;_active.RemoveAt(i);}
            }
        }
        static void Fade(State state,float to,float seconds,double now)
        {
            state.From=state.Clip.weight;state.To=to;state.Duration=seconds;state.Started=now;
        }
        public void CrossFade(string name,float seconds,double now)
        {
            if(!Manual){_animation.CrossFade(name,seconds);return;}
            Advance(now);AnimationState clip=_animation[name];if(clip==null)return;
            foreach(State state in _active)if(state.Clip.layer==clip.layer)Fade(state,0,seconds,now);
            State next=Find(clip,name);if(!clip.enabled)clip.weight=0;clip.enabled=true;Fade(next,1,seconds,now);
        }
        public void Blend(string name,float weight,float seconds,double now)
        {
            if(!Manual){_animation.Blend(name,weight,seconds);return;}
            Advance(now);AnimationState clip=_animation[name];if(clip==null)return;
            State state=Find(clip,name);if(!clip.enabled)clip.weight=0;clip.enabled=true;Fade(state,weight,seconds,now);
        }
        public bool Sample(double now,float interval,bool hidden)
        {
            if(!Manual)return false;
            if(hidden){_wasHidden=true;return false;}
            if(_wasHidden){_wasHidden=false;_first=true;_cadence.Reset();}
            bool due=_cadence.Due(now,interval,_seed);
            if(!due && !_first)return false;
            _first=false;Advance(now);_animation.Sample();Samples++;return true;
        }
    }
}
