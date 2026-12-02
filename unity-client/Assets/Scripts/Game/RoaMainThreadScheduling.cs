using System;
using UnityEngine;
using Thread = System.Threading.Thread;
using Priority = System.Threading.ThreadPriority;

namespace RealmOfAshes.Game
{
    /// <summary>Foreground frame/input work should not queue behind background CPU jobs on Windows.</summary>
    public sealed class RoaMainThreadScheduling : MonoBehaviour
    {
        static RoaMainThreadScheduling _instance;
        RoaMainThreadPriorityLease _lease;
        public static void Ensure()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if(!Application.isPlaying||_instance!=null)return;
            var host=new GameObject("Frame thread scheduling");
            DontDestroyOnLoad(host);_instance=host.AddComponent<RoaMainThreadScheduling>();
#endif
        }
        void OnEnable(){if(!Application.isPlaying)return;_lease=new RoaMainThreadPriorityLease();OnApplicationFocus(Application.isFocused);}
        void OnApplicationFocus(bool focused){_lease?.SetActive(focused);}
        void OnApplicationQuit(){_lease?.Dispose();}
        void OnDisable(){_lease?.Dispose();_lease=null;}
        void OnDestroy(){if(_instance==this)_instance=null;}
    }

    /// <summary>Owns only the calling thread's priority; restores it when focus or ownership ends.</summary>
    public sealed class RoaMainThreadPriorityLease : IDisposable
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        readonly Thread _thread=Thread.CurrentThread;
        Priority _saved;
        bool _changed;
        public bool Raised=>_changed;
        public void SetActive(bool active)
        {
            if(!ReferenceEquals(Thread.CurrentThread,_thread))throw new InvalidOperationException("Frame priority must be changed on its owner thread");
            if(active)
            {
                if(_changed||_thread.Priority>=Priority.Highest)return;
                _saved=_thread.Priority;_thread.Priority=Priority.Highest;_changed=true;
            }
            else if(_changed)
            {
                // Preserve an explicit change made by another owner after ours.
                if(_thread.Priority==Priority.Highest)_thread.Priority=_saved;
                _changed=false;
            }
        }
#else
        public bool Raised=>false;
        public void SetActive(bool active){}
#endif
        public void Dispose()=>SetActive(false);
    }
}
