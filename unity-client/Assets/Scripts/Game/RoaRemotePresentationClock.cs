using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Presentation state cadence; transforms and authoritative events never wait for it.</summary>
    public struct RoaRemotePresentationClock
    {
        bool _initialized;
        float _last,_next;
        readonly double _phase;
        public RoaRemotePresentationClock(int seed)
        {
            _initialized=false;_last=_next=0;
            uint bits=unchecked((uint)seed);
            bits^=bits>>16;bits=unchecked(bits*0x7feb352dU);
            bits^=bits>>15;bits=unchecked(bits*0x846ca68bU);bits^=bits>>16;
            _phase=(bits&0xffffff)/16777216.0;
        }
        public bool Due(float now,bool detailed,bool urgent,bool reduced,out float delta)
        {
            delta=0;
            if(_initialized && !detailed && !urgent && now>=_last && now<_next)return false;
            delta=_initialized?Mathf.Clamp(now-_last,.001f,.1f):Mathf.Clamp(Time.deltaTime,.001f,.08f);
            _initialized=true;_last=now;
            // Keep each actor on its own phase. Scheduling from this frame's
            // time made a whole joining crowd update together every 50 ms.
            // Urgent transitions still run immediately without aligning peers.
            double period=reduced?.08:.05;
            _next=(float)((System.Math.Floor(now/period-_phase)+1+_phase)*period);
            if(_next<=now)_next=(float)(now+period);
            return true;
        }
    }
}
