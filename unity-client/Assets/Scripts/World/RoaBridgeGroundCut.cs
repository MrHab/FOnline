using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Provenance of a visual child-only soil cut at a coplanar bridge deck.
    /// Source MeshFilter, MeshCollider, transforms and height-provider inputs
    /// remain native. This component only synchronizes the child's material.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RoaBridgeGroundCut : MonoBehaviour
    {
        [SerializeField] private Mesh _sourceMesh;
        [SerializeField] private Mesh _renderedMesh;
        [SerializeField] private MeshRenderer _visualRenderer;
        [SerializeField] private string _frozenSourceDigest;
        [SerializeField] private string _frozenDeckDigest;
        [SerializeField] private string[] _bridgeIds=Array.Empty<string>();
        [SerializeField] private float _guardMetres;
        [SerializeField] private float _heightTolerance=.12f;
        private MeshRenderer _sourceRenderer;

        public Mesh SourceMesh=>_sourceMesh;
        public Mesh RenderedMesh=>_renderedMesh;
        public MeshRenderer VisualRenderer=>_visualRenderer;
        public MeshFilter SourceFilter=>GetComponent<MeshFilter>();
        public string FrozenSourceDigest=>_frozenSourceDigest;
        public string FrozenDeckDigest=>_frozenDeckDigest;
        public string[] BridgeIds=>_bridgeIds==null?Array.Empty<string>():(string[])_bridgeIds.Clone();
        public float GuardMetres=>_guardMetres;
        public float HeightTolerance=>_heightTolerance;

        public void Configure(Mesh source,Mesh rendered,MeshRenderer visualRenderer,
            string frozenSourceDigest,string frozenDeckDigest,float guardMetres=0,float heightTolerance=.12f,string[] bridgeIds=null)
        {
            if(source==null||rendered==null||source==rendered)throw new ArgumentException("Separate native source and visual cut mesh required");
            if(visualRenderer==null||visualRenderer.transform==transform||!visualRenderer.transform.IsChildOf(transform))throw new ArgumentException("Visual cut must belong to a separate child renderer");
            if(!Digest(frozenSourceDigest)||!Digest(frozenDeckDigest))throw new ArgumentException("Frozen source/deck SHA256 binding required");
            if(!float.IsFinite(guardMetres)||guardMetres<0||guardMetres>.005f||!float.IsFinite(heightTolerance)||heightTolerance<0||heightTolerance>.12f)throw new ArgumentOutOfRangeException("Visual cut exceeds its reviewed envelope");
            var sourceFilter=GetComponent<MeshFilter>();var visualFilter=visualRenderer.GetComponent<MeshFilter>();var physical=GetComponent<MeshCollider>();
            if(sourceFilter==null||sourceFilter.sharedMesh!=source||visualFilter==null||visualFilter.sharedMesh!=rendered||physical!=null&&physical.sharedMesh!=source)throw new ArgumentException("Native source/physical pair or child visual mesh differs");
            if(visualRenderer.GetComponentsInChildren<Collider>(true).Length!=0)throw new ArgumentException("Visual cut cannot own colliders");
            var ids=bridgeIds==null?Array.Empty<string>():(string[])bridgeIds.Clone();var unique=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach(string id in ids)if(string.IsNullOrWhiteSpace(id)||!unique.Add(id))throw new ArgumentException("Unique exact bridge IDs required");
            _sourceMesh=source;_renderedMesh=rendered;_visualRenderer=visualRenderer;_frozenSourceDigest=frozenSourceDigest;_frozenDeckDigest=frozenDeckDigest;_guardMetres=guardMetres;_heightTolerance=heightTolerance;_bridgeIds=ids;
            SynchronizeMaterial();
        }
        private static bool Digest(string value)
        {
            if(value==null||value.Length!=64)return false;
            foreach(char c in value)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F')))return false;return true;
        }
        public bool SourcePairIntact()
        {
            var source=GetComponent<MeshFilter>();var physical=GetComponent<MeshCollider>();var visual=_visualRenderer==null?null:_visualRenderer.GetComponent<MeshFilter>();
            var pond=GetComponent<RoaLairGroundCut>();
            if(_sourceMesh!=null&&_renderedMesh!=null&&source!=null&&physical!=null&&physical.sharedMesh==_sourceMesh&&visual!=null
                &&_visualRenderer.transform!=transform&&_visualRenderer.transform.IsChildOf(transform)
                &&pond!=null&&pond.OriginalGroundMesh==_sourceMesh&&pond.PondGroundMesh!=null&&source.sharedMesh==pond.PondGroundMesh
                &&pond.VisualSourceMesh==_renderedMesh&&pond.VisualPondMesh!=null&&visual.sharedMesh==pond.VisualPondMesh)return true;
            return _sourceMesh!=null&&_renderedMesh!=null&&source!=null&&source.sharedMesh==_sourceMesh
                &&(physical==null||physical.sharedMesh==_sourceMesh)&&visual!=null&&visual.sharedMesh==_renderedMesh
                &&_visualRenderer.transform!=transform&&_visualRenderer.transform.IsChildOf(transform);
        }
        public void SynchronizeMaterial()
        {
            if(_sourceRenderer==null)_sourceRenderer=GetComponent<MeshRenderer>();
            if(_sourceRenderer!=null&&_visualRenderer!=null&&_visualRenderer.sharedMaterial!=_sourceRenderer.sharedMaterial)
                _visualRenderer.sharedMaterials=_sourceRenderer.sharedMaterials;
        }
        private void Awake()=>SynchronizeMaterial();
        private void OnEnable()=>SynchronizeMaterial();
        private void LateUpdate()=>SynchronizeMaterial();
    }
}
