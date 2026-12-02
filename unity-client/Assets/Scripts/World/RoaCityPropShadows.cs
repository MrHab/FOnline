using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>Only small fixed props lose distant shadows. Original meshes and visibility stay intact.</summary>
    public sealed class RoaCityPropShadows : MonoBehaviour
    {
        struct Entry { public MeshRenderer Renderer;public Vector3 Center;public ShadowCastingMode Original;public bool Reduced; }
        readonly List<Entry> _entries=new List<Entry>();
        Camera _camera;
        int _cursor;
        public int Tracked=>_entries.Count;
        public int ReducedCount { get { int count=0;foreach(var entry in _entries)if(entry.Reduced)count++;return count; } }
        public static bool Small(Bounds bounds)=>bounds.size.y<=2.2f && Mathf.Max(bounds.size.x,bounds.size.z)<=2.5f;
        public static bool Reduce(int quality,float distanceSquared,bool previous)
            => quality<=1 || quality==2 && distanceSquared>(previous?17f*17f:20f*20f);
        public void Register(MeshRenderer renderer)
        {
            if(renderer==null || renderer.shadowCastingMode==ShadowCastingMode.Off || !Small(renderer.bounds)
                || renderer.GetComponentInParent<Animator>()!=null || renderer.GetComponentInParent<Animation>()!=null
                || renderer.GetComponentInParent<Rigidbody>()!=null || renderer.GetComponent<TMPro.TMP_Text>()!=null)return;
            for(Transform up=renderer.transform;up!=null;up=up.parent)
            {
                string name=up.name.ToLowerInvariant();
                if(name.Contains("gate") || name.Contains("door") || name.Contains("wall") || name.Contains("roof")
                    || name.Contains("wire") || name.Contains("cable"))return;
            }
            _entries.Add(new Entry{Renderer=renderer,Center=renderer.bounds.center,Original=renderer.shadowCastingMode});
        }
        void Update()
        {
            if(_camera==null)_camera=Camera.main;
            if(_camera==null || _entries.Count==0)return;
            Refresh(_camera.transform.position,QualitySettings.GetQualityLevel());
        }
        public void Refresh(Vector3 observer,int quality)
        {
            int count=Mathf.Min(64,_entries.Count);
            for(int i=0;i<count;i++)
            {
                int index=_cursor;_cursor=(_cursor+1)%_entries.Count;Entry entry=_entries[index];
                if(entry.Renderer==null)continue;
                Vector3 delta=entry.Center-observer;
                bool reduced=Reduce(quality,delta.x*delta.x+delta.z*delta.z,entry.Reduced);
                if(reduced==entry.Reduced)continue;
                entry.Renderer.shadowCastingMode=reduced?ShadowCastingMode.Off:entry.Original;
                entry.Reduced=reduced;_entries[index]=entry;
            }
        }
        void OnDisable()
        {
            for(int i=0;i<_entries.Count;i++)
            {
                Entry entry=_entries[i];if(entry.Renderer!=null)entry.Renderer.shadowCastingMode=entry.Original;
                entry.Reduced=false;_entries[i]=entry;
            }
        }
    }
}
