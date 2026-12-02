using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Saved, same-producer paint for the authored Klyuchi ground only.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaPreparedGroundSurface : MonoBehaviour
    {
        public const int CurrentVersion=1;
        [SerializeField] int _version;
        [SerializeField] string _locationId,_revision,_preset;
        [SerializeField] long _seed;
        [SerializeField] float _width,_depth;
        [SerializeField] int _pathConnections;
        [SerializeField] Material _desktop,_mobile;
        public Material DesktopMaterial=>_desktop;
        public Material MobileMaterial=>_mobile;

        public bool TrySelect(LocationDefinition definition,bool mobile,out Material material,out int pathConnections)
        {
            material=null;pathConnections=0;
            if(_version!=CurrentVersion||definition==null||definition.Id!="settlement"||_locationId!=definition.Id
                ||!string.Equals(_revision,definition.Revision,StringComparison.Ordinal)||_seed!=definition.Seed
                ||_width!=definition.WorldWidth||_depth!=definition.WorldDepth
                ||!string.Equals(_preset,definition.Ground?.Preset,StringComparison.Ordinal)||_pathConnections<0)return false;
            var source=mobile?_mobile:_desktop;int size=RoaLocalTerrain.AlbedoResolution(mobile);
            if(source==null||source.shader==null||source.shader.name!=RoaGroundTextures.ShaderName
                ||!source.name.StartsWith("AuthoredLocalGround:settlement_",StringComparison.Ordinal)
                ||!source.HasProperty("_BaseMap")||!source.HasProperty("_SurfaceMask")||!source.HasProperty("_RiverBankMask")
                ||!source.HasProperty("_MacroMean"))return false;
            var albedo=source.GetTexture("_BaseMap") as Texture2D;
            var mask=source.GetTexture("_SurfaceMask") as Texture2D;
            var bank=source.GetTexture("_RiverBankMask") as Texture2D;
            if(!Square(albedo,size)||!Square(mask,size)||!Square(bank,size)
                ||!albedo.isDataSRGB||mask.isDataSRGB||bank.isDataSRGB)return false;
            material=source;pathConnections=_pathConnections;return true;
        }
        const int UvMirrorVersion=2;
        [Serializable] sealed class UvMirrorPose
        {
            public Transform node;
            public Vector3 position,scale;
            public Quaternion rotation;
        }
        [SerializeField] int _uvMirrorVersion;
        [SerializeField] Mesh _uvMirrorMesh;
        [SerializeField] string _uvMirrorGeometryHash128;
        [SerializeField] bool _uvMirrorX,_uvMirrorZ;
        [SerializeField] UvMirrorPose[] _uvMirrorPoses;

        public bool TrySelectUvMirror(LocationDefinition definition,bool mobile,Renderer target,out bool mirrorX,out bool mirrorZ)
        {
            mirrorX=false;mirrorZ=false;
            if(!TrySelect(definition,mobile,out _,out _)||!UvMirrorMetadataMatches(target))return false;
            var sector=target.GetComponent<RoaSectorSurface>();
            if(sector==null||!sector.MatchesPreparedUvMirror(_uvMirrorMesh,_uvMirrorGeometryHash128))return false;
            mirrorX=_uvMirrorX;mirrorZ=_uvMirrorZ;return true;
        }
        static bool Same(float a,float b)=>!float.IsNaN(a)&&!float.IsInfinity(a)&&!float.IsNaN(b)&&!float.IsInfinity(b)
            &&BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);
        static bool Same(Vector3 a,Vector3 b)=>Same(a.x,b.x)&&Same(a.y,b.y)&&Same(a.z,b.z);
        static bool Same(Quaternion a,Quaternion b)=>Same(a.x,b.x)&&Same(a.y,b.y)&&Same(a.z,b.z)&&Same(a.w,b.w);
        bool UvMirrorMetadataMatches(Renderer target)
        {
            if(_uvMirrorVersion!=UvMirrorVersion||target==null||target.gameObject!=gameObject
                ||target!=GetComponent<Renderer>()||_uvMirrorMesh==null||_uvMirrorGeometryHash128==null
                ||_uvMirrorGeometryHash128.Length!=32||_uvMirrorPoses==null||_uvMirrorPoses.Length==0)return false;
            var filter=target.GetComponent<MeshFilter>();if(filter==null||filter.sharedMesh!=_uvMirrorMesh)return false;
            Transform current=target.transform;
            foreach(var pose in _uvMirrorPoses)
            {
                if(pose==null||current==null||pose.node!=current||!Same(pose.position,current.localPosition)
                    ||!Same(pose.rotation,current.localRotation)||!Same(pose.scale,current.localScale))return false;
                current=current.parent;
            }
            return current==null;
        }
#if UNITY_EDITOR
        public bool HasUvMirrorMetadataForBake=>_uvMirrorVersion!=0;
        public void ClearUvMirrorForBake()
        {
            _uvMirrorVersion=0;_uvMirrorMesh=null;_uvMirrorGeometryHash128=null;_uvMirrorPoses=null;
        }
        public void ConfigureUvMirrorForBake(Renderer target,bool mirrorX,bool mirrorZ,string geometryHash128)
        {
            if(target==null||target.gameObject!=gameObject||target!=GetComponent<Renderer>())throw new InvalidOperationException("Prepared UV target differs.");
            var filter=target.GetComponent<MeshFilter>();
            if(filter==null||filter.sharedMesh==null||geometryHash128==null||geometryHash128.Length!=32)throw new InvalidOperationException("Prepared UV source/digest absent.");
            var poses=new System.Collections.Generic.List<UvMirrorPose>();
            for(Transform node=target.transform;node!=null;node=node.parent)
                poses.Add(new UvMirrorPose{node=node,position=node.localPosition,rotation=node.localRotation,scale=node.localScale});
            _uvMirrorVersion=UvMirrorVersion;_uvMirrorMesh=filter.sharedMesh;_uvMirrorGeometryHash128=geometryHash128;
            _uvMirrorX=mirrorX;_uvMirrorZ=mirrorZ;_uvMirrorPoses=poses.ToArray();
            if(!UvMirrorMetadataMatches(target))throw new InvalidOperationException("Prepared UV pose/source is not exact and finite.");
        }
        public bool UvMirrorBindingMatchesForBake(Renderer target,bool mirrorX,bool mirrorZ,string geometryHash128)
            =>UvMirrorMetadataMatches(target)&&_uvMirrorX==mirrorX&&_uvMirrorZ==mirrorZ
                &&string.Equals(_uvMirrorGeometryHash128,geometryHash128,StringComparison.Ordinal);
#endif

        static bool Square(Texture2D texture,int size)=>texture!=null&&texture.width==size&&texture.height==size;
#if UNITY_EDITOR
        public void ConfigureForBake(LocationDefinition definition,Material desktop,Material mobile,int pathConnections)
        {
            if(definition==null||definition.Id!="settlement")throw new InvalidOperationException("Only authored Klyuchi has a prepared paint binding");
            _version=CurrentVersion;_locationId=definition.Id;_revision=definition.Revision;_seed=definition.Seed;
            _width=definition.WorldWidth;_depth=definition.WorldDepth;_preset=definition.Ground?.Preset;
            _pathConnections=pathConnections;_desktop=desktop;_mobile=mobile;
            if(!TrySelect(definition,false,out _,out _)||!TrySelect(definition,true,out _,out _))
                throw new InvalidOperationException("Prepared Klyuchi paint variants do not match the authored definition");
        }
#endif
    }
}
