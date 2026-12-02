using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Cut only hidden ground under a blocked pond, never a walkable route.</summary>
    public sealed class RoaLairGroundCut : MonoBehaviour
    {
        sealed class Hole {public Transform pose;public Vector2 center,size;}
        readonly Dictionary<string,Hole> _holes=new Dictionary<string,Hole>();
        Mesh _original,_owned;MeshFilter _filter;
        Mesh _visualSource,_visualOwned;MeshFilter _visualFilter;
        public Mesh OriginalGroundMesh=>_original;
        public Mesh PondGroundMesh=>_owned;
        public Mesh VisualSourceMesh=>_visualSource;
        public Mesh VisualPondMesh=>_visualOwned;
        public int RemovedTriangles {get;private set;}
        public void Add(string id,Transform pose,JObject cut)
        {
            _holes[id]=new Hole{pose=pose,center=new Vector2(cut["x"].Value<float>(),cut["z"].Value<float>()),size=new Vector2(cut["halfX"].Value<float>(),cut["halfZ"].Value<float>())};
            _filter=GetComponent<MeshFilter>();if(_original==null)_original=_filter.sharedMesh;
            Rebuild();
        }
        public void Remove(string id){if(_holes.Remove(id))Rebuild();}
        void Rebuild()
        {
            RestoreVisualPondMesh();
            if(_original==null||!_original.isReadable)return;
            if(_owned!=null){_filter.sharedMesh=_original;Destroy(_owned);_owned=null;}
            RemovedTriangles=0;if(_holes.Count==0)return;
            _owned=Instantiate(_original);_owned.name=_original.name+" pond opening";
            Vector3[] vertices=_original.vertices;
            for(int sub=0;sub<_original.subMeshCount;sub++)
            {
                int[] triangles=_original.GetTriangles(sub);var kept=new List<int>(triangles.Length);
                for(int i=0;i<triangles.Length;i+=3)
                {
                    Vector3 center=transform.TransformPoint((vertices[triangles[i]]+vertices[triangles[i+1]]+vertices[triangles[i+2]])/3);
                    bool remove=false;
                    foreach(var hole in _holes.Values)
                    {
                        if(hole.pose==null)continue;
                        Vector3 local=hole.pose.InverseTransformPoint(center);
                        float x=(local.x-hole.center.x)/hole.size.x,z=(local.z-hole.center.y)/hole.size.y;
                        if(x*x+z*z<1&&local.y<.5f){remove=true;break;}
                    }
                    if(remove)RemovedTriangles++;else{kept.Add(triangles[i]);kept.Add(triangles[i+1]);kept.Add(triangles[i+2]);}
                }
                _owned.SetTriangles(kept,sub);
            }
            _filter.sharedMesh=_owned;
            RebuildVisualPondMesh();
        }
        void RestoreVisualPondMesh()
        {
            if(_visualFilter!=null&&_visualOwned!=null&&_visualFilter.sharedMesh==_visualOwned)_visualFilter.sharedMesh=_visualSource;
            if(_visualOwned!=null)Destroy(_visualOwned);
            _visualOwned=null;_visualSource=null;_visualFilter=null;
        }
        void RebuildVisualPondMesh()
        {
            var bridge=GetComponent<RoaBridgeGroundCut>();if(bridge==null||bridge.VisualRenderer==null||bridge.RenderedMesh==null||!bridge.RenderedMesh.isReadable)return;
            var physical=GetComponent<MeshCollider>();var visual=bridge.VisualRenderer.GetComponent<MeshFilter>();
            // Compose only this real producer's native pond cut with the
            // separately owned bridge visual. Never adopt an arbitrary mesh.
            if(_original!=bridge.SourceMesh||_owned==null||_filter==null||_filter.sharedMesh!=_owned||physical==null||physical.sharedMesh!=bridge.SourceMesh||visual==null||visual.sharedMesh!=bridge.RenderedMesh)return;
            _visualSource=bridge.RenderedMesh;_visualFilter=visual;_visualOwned=Instantiate(_visualSource);_visualOwned.name=_visualSource.name+" pond opening visual";
            Vector3[] vertices=_visualSource.vertices;
            for(int sub=0;sub<_visualSource.subMeshCount;sub++)
            {
                int[] triangles=_visualSource.GetTriangles(sub);var kept=new List<int>(triangles.Length);
                for(int i=0;i<triangles.Length;i+=3)
                {
                    Vector3 center=_visualFilter.transform.TransformPoint((vertices[triangles[i]]+vertices[triangles[i+1]]+vertices[triangles[i+2]])/3);
                    bool remove=false;
                    foreach(var hole in _holes.Values)
                    {
                        if(hole.pose==null)continue;
                        Vector3 local=hole.pose.InverseTransformPoint(center);
                        float x=(local.x-hole.center.x)/hole.size.x,z=(local.z-hole.center.y)/hole.size.y;
                        if(x*x+z*z<1&&local.y<.5f){remove=true;break;}
                    }
                    if(!remove){kept.Add(triangles[i]);kept.Add(triangles[i+1]);kept.Add(triangles[i+2]);}
                }
                _visualOwned.SetTriangles(kept,sub);
            }
            _visualFilter.sharedMesh=_visualOwned;
        }
        void OnDestroy(){RestoreVisualPondMesh();if(_filter!=null&&_filter.sharedMesh==_owned)_filter.sharedMesh=_original;if(_owned!=null)Destroy(_owned);}
    }
}
