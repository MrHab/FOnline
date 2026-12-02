using System;
using Kromka;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Transient WebGL-only string/number binding. Contains no Unity object or Mesh reference.</summary>
    [Serializable]
    public sealed class RoaWorldMapPackedHeightMetadataBinding
    {
        [Serializable] sealed class Slot
        {
            public bool Present;
            public RoaWorldMapHeightCatalog.Entry Source;
            public RoaWorldMapPackedHeightCatalog.Entry Packed;
        }
        [SerializeField] string _name, _sceneFingerprint, _target;
        [SerializeField] bool _exterior; // false preserves all existing sector bindings.
        [SerializeField] Vector2 _minimum, _maximum;
        [SerializeField] Slot _ground;
        [SerializeField] Slot[] _covers;
        [NonSerialized] int _sourceRevision = -1, _packedRevision = -1;
        [NonSerialized] RoaWorldMapPackedHeightCatalog.Entry _resolvedGround;
        [NonSerialized] RoaWorldMapPackedHeightCatalog.Entry[] _resolvedCovers;

        static void Need(bool valid, string message)
        { if (!valid) throw new InvalidOperationException("Meshless packed height binding: " + message); }
        static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool Same(Vector2 a, Vector2 b) => Same(a.x,b.x) && Same(a.y,b.y);
        static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i=0;i<a.Length;i++) if (!Same(a[i],b[i])) return false;
            return true;
        }
        static bool Same(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i=0;i<a.Length;i++) if (a[i] != b[i]) return false;
            return true;
        }
        static bool Same(RoaWorldMapHeightCatalog.Entry a, RoaWorldMapHeightCatalog.Entry b) => a != null && b != null
            && a.Context==b.Context && a.MeshName==b.MeshName && a.SourceGuid==b.SourceGuid && a.SourcePath==b.SourcePath
            && a.SourceDependencyHash==b.SourceDependencyHash && a.GeometryFingerprint==b.GeometryFingerprint && a.ResourceKey==b.ResourceKey
            && a.SourceLocalId==b.SourceLocalId && a.IndexBytes==b.IndexBytes && a.VertexCount==b.VertexCount && a.IndexCount==b.IndexCount
            && a.PositionStream==b.PositionStream && a.PositionOffset==b.PositionOffset && a.PositionStride==b.PositionStride
            && a.IndexFormat==b.IndexFormat && Same(a.Bounds,b.Bounds) && Same(a.SubMeshes,b.SubMeshes);
        static bool Same(RoaWorldMapPackedHeightCatalog.Entry a, RoaWorldMapPackedHeightCatalog.Entry b) => a != null && b != null
            && a.Context==b.Context && a.GeometryFingerprint==b.GeometryFingerprint && a.PayloadFingerprint==b.PayloadFingerprint
            && a.BundleFile==b.BundleFile && a.AssetName==b.AssetName && a.Crc==b.Crc && a.IndexBytes==b.IndexBytes
            && a.VertexCount==b.VertexCount && a.TriangleCount==b.TriangleCount && a.SubMeshCount==b.SubMeshCount && Same(a.Bounds,b.Bounds);
        string Context(string role) => RoaWorldMapHeightCatalog.SectorContext(_name,_minimum,_maximum,role);
        public void RequirePacked(RoaWorldMapSectorAppearance owner)
        { Need(!_exterior && owner != null && owner.PackedHeights,"readable/grid fallback forbidden after reference stripping"); }
        public void RequireMobile(bool mobile) => Need(mobile,"desktop fallback forbidden after reference stripping");
        public void Resolve(RoaWorldMapSectorAppearance owner, bool mobile,
            out RoaWorldMapPackedHeightCatalog.Entry ground, out RoaWorldMapPackedHeightCatalog.Entry[] covers)
        {
            RequirePacked(owner); RequireMobile(mobile);
            Need(owner.gameObject.scene.path==KromkaLocationSceneCatalog.WorldMapScenePath && owner.name==_name
                && Same(owner.MapMin,_minimum) && Same(owner.MapMax,_maximum),"owner context changed");
            Need(owner.DesktopGround==null && owner.MobileGround==null && _covers!=null
                && (owner.SurfaceCovers?.Length??0)==_covers.Length,"a source Mesh was reattached or slots changed");
            for(int i=0;i<_covers.Length;i++) Need(owner.SurfaceCovers[i]==null,"a cover Mesh was reattached");
            Need(_target==RoaWorldMapPackedHeightCatalog.RuntimeTarget
                && _sceneFingerprint==RoaWorldMapHeightCatalog.SourceSceneFingerprint
                && _sceneFingerprint==RoaWorldMapPackedHeightCatalog.SourceSceneFingerprint,"publication target/source scene changed");
            if(_resolvedGround==null || _sourceRevision!=RoaWorldMapHeightCatalog.Revision || _packedRevision!=RoaWorldMapPackedHeightCatalog.Revision)
            {
                _resolvedGround=Resolve(_ground,Context(RoaWorldMapHeightCatalog.MobileRole));
                _resolvedCovers=new RoaWorldMapPackedHeightCatalog.Entry[_covers.Length];
                for(int i=0;i<_covers.Length;i++)
                {
                    Need(_covers[i]!=null,"missing cover-slot presence metadata");
                    if(_covers[i].Present) _resolvedCovers[i]=Resolve(_covers[i],Context(RoaWorldMapHeightCatalog.CoverRole(i)));
                }
                _sourceRevision=RoaWorldMapHeightCatalog.Revision; _packedRevision=RoaWorldMapPackedHeightCatalog.Revision;
            }
            ground=_resolvedGround; covers=_resolvedCovers;
        }
        public void RequirePacked(RoaWorldExteriorSurface owner)
        { Need(_exterior && owner != null && owner.PackedHeights,"readable exterior fallback forbidden after reference stripping"); }
        string ExteriorContext => RoaWorldMapHeightCatalog.ExteriorContext(_name,RoaWorldMapHeightCatalog.MobileRole);
        // Shared by the typed runtime entry and the focused metadata probe. The
        // runtime owner/path/ref guards always execute before this private resolver.
        RoaWorldMapPackedHeightCatalog.Entry ResolveExteriorEntry()
        {
            Need(_exterior && _covers!=null && _covers.Length==0 && _ground!=null && _ground.Present
                && _ground.Source!=null && _ground.Packed!=null && _ground.Source.Context==ExteriorContext
                && _ground.Packed.Context==ExteriorContext,"invalid exterior metadata domain");
            Need(_target==RoaWorldMapPackedHeightCatalog.RuntimeTarget
                && _sceneFingerprint==RoaWorldMapHeightCatalog.SourceSceneFingerprint
                && _sceneFingerprint==RoaWorldMapPackedHeightCatalog.SourceSceneFingerprint,"publication target/source scene changed");
            // Recheck the exact current records even after a warm lookup. These
            // public catalog records contain mutable arrays; no cached pointer
            // is authority for a changed metadata value.
            return Resolve(_ground,ExteriorContext);
        }
        public void Resolve(RoaWorldExteriorSurface owner,bool mobile,out RoaWorldMapPackedHeightCatalog.Entry ground)
        {
            RequirePacked(owner); RequireMobile(mobile);
            Need(owner.gameObject.scene.path==KromkaLocationSceneCatalog.WorldMapScenePath && owner.name==_name,"exterior owner context changed");
            Need(owner.DesktopMesh==null && owner.MobileMesh==null,"an exterior source Mesh was reattached");
            ground=ResolveExteriorEntry();
        }
        public bool TryGetSourceMetadata(RoaWorldExteriorSurface owner,bool mobile,string context,out RoaWorldMapHeightCatalog.Entry current)
        {
            current=null; Resolve(owner,mobile,out _);
            return context==ExteriorContext && RoaWorldMapHeightCatalog.TryGetMetadata(context,out current);
        }
        static RoaWorldMapPackedHeightCatalog.Entry Resolve(Slot slot,string context)
        {
            Need(slot!=null && slot.Present && slot.Source!=null && slot.Packed!=null && slot.Source.Context==context && slot.Packed.Context==context,
                "missing frozen slot: "+context);
            bool hasSource=RoaWorldMapHeightCatalog.TryGetMetadata(context,out var source);
            bool hasPacked=RoaWorldMapPackedHeightCatalog.TryGet(context,out var packed);
            Need(hasSource && hasPacked && Same(slot.Source,source) && Same(slot.Packed,packed),"catalog changed: "+context);
            return packed;
        }
        /// <summary>Validate the complete frozen binding, then expose the current catalog record (never the private snapshot).
        /// False denotes an intentionally absent slot. A changed/stale binding throws before identity can be reused.</summary>
        public bool TryGetSourceMetadata(RoaWorldMapSectorAppearance owner,bool mobile,string context,out RoaWorldMapHeightCatalog.Entry current)
        {
            current=null;Resolve(owner,mobile,out _,out _);
            bool present=_ground.Source.Context==context;
            for(int i=0;i<_covers.Length&&!present;i++) present=_covers[i].Present&&_covers[i].Source.Context==context;
            return present&&RoaWorldMapHeightCatalog.TryGetMetadata(context,out current);
        }
#if UNITY_EDITOR
        // Called only after the complete saved-source/payload publication preflight.
        // Clone numeric/string records; never retain a Mesh or owner in this value.
        static RoaWorldMapHeightCatalog.Entry Copy(RoaWorldMapHeightCatalog.Entry e) => new RoaWorldMapHeightCatalog.Entry {
            Context=e.Context,MeshName=e.MeshName,SourceGuid=e.SourceGuid,SourcePath=e.SourcePath,SourceDependencyHash=e.SourceDependencyHash,
            GeometryFingerprint=e.GeometryFingerprint,ResourceKey=e.ResourceKey,SourceLocalId=e.SourceLocalId,IndexBytes=e.IndexBytes,
            VertexCount=e.VertexCount,IndexCount=e.IndexCount,PositionStream=e.PositionStream,PositionOffset=e.PositionOffset,
            PositionStride=e.PositionStride,IndexFormat=e.IndexFormat,Bounds=(float[])e.Bounds.Clone(),SubMeshes=(int[])e.SubMeshes.Clone() };
        static RoaWorldMapPackedHeightCatalog.Entry Copy(RoaWorldMapPackedHeightCatalog.Entry e) => new RoaWorldMapPackedHeightCatalog.Entry {
            Context=e.Context,GeometryFingerprint=e.GeometryFingerprint,PayloadFingerprint=e.PayloadFingerprint,BundleFile=e.BundleFile,
            AssetName=e.AssetName,Crc=e.Crc,IndexBytes=e.IndexBytes,Bounds=(float[])e.Bounds.Clone(),VertexCount=e.VertexCount,
            TriangleCount=e.TriangleCount,SubMeshCount=e.SubMeshCount };
        static Slot Capture(Mesh mesh,string context,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            if(mesh==null) return new Slot();
            bool hasSource=sources.TryGetValue(context,out var source), hasPacked=entries.TryGetValue(context,out var packed);
            Need(hasSource && hasPacked && source.GeometryFingerprint==packed.GeometryFingerprint && source.VertexCount==packed.VertexCount
                && source.IndexCount==(long)packed.TriangleCount*3 && source.SubMeshes.Length/6==packed.SubMeshCount
                && mesh.name==source.MeshName && mesh.vertexCount==source.VertexCount && mesh.subMeshCount==packed.SubMeshCount
                && Same(source.Bounds,packed.Bounds),"unverified captured source: "+context);
            Bounds b=mesh.bounds;
            Need(Same(new[]{b.center.x,b.center.y,b.center.z,b.extents.x,b.extents.y,b.extents.z},packed.Bounds),"source bounds changed");
            return new Slot{Present=true,Source=Copy(source),Packed=Copy(packed)};
        }
        public static RoaWorldMapPackedHeightMetadataBinding CaptureForBuild(RoaWorldMapSectorAppearance owner,
            RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            Need(packed!=null && packed.Target=="WebGL","production capture is WebGL-only");
            return CaptureCore(owner,original,packed,sources,entries,"WebGL");
        }
        /// <summary>Editor-only native fixture. No player target exception or serialized bypass flag exists.</summary>
        public static RoaWorldMapPackedHeightMetadataBinding CaptureForNativeProbe(RoaWorldMapSectorAppearance owner,
            RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            Need(!Application.isPlaying && Application.isEditor && RoaWorldMapPackedHeightCatalog.RuntimeTarget=="StandaloneWindows64"
                && packed!=null && packed.Target=="StandaloneWindows64","native capture requires an owned Windows Edit-mode fixture");
            RoaWorldMapHeightCatalog.Validate(original); RoaWorldMapPackedHeightCatalog.Validate(packed);
            return CaptureCore(owner,original,packed,sources,entries,"StandaloneWindows64");
        }
        static RoaWorldMapPackedHeightMetadataBinding CaptureCore(RoaWorldMapSectorAppearance owner,
            RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries,string target)
        {
            Need(owner!=null && owner.PackedHeights && owner.PackedMetadata==null && owner.MobileGround!=null
                && owner.gameObject.scene.path==KromkaLocationSceneCatalog.WorldMapScenePath && packed.Target==target
                && original.SourceSceneFingerprint==packed.SourceSceneFingerprint,"invalid build capture scope");
            var value=new RoaWorldMapPackedHeightMetadataBinding{_name=owner.name,_minimum=owner.MapMin,_maximum=owner.MapMax,
                _sceneFingerprint=original.SourceSceneFingerprint,_target=packed.Target};
            value._ground=Capture(owner.MobileGround,value.Context(RoaWorldMapHeightCatalog.MobileRole),sources,entries);
            value._covers=new Slot[owner.SurfaceCovers?.Length??0];
            for(int i=0;i<value._covers.Length;i++)
                value._covers[i]=Capture(owner.SurfaceCovers[i],value.Context(RoaWorldMapHeightCatalog.CoverRole(i)),sources,entries);
            return value;
        }
        // A data-only value factory also used by the bounded Editor probe via
        // reflection. It grants no owner/path exception to the runtime API.
        static RoaWorldMapPackedHeightMetadataBinding CaptureExteriorValue(string name,Mesh source,
            RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries,string target)
        {
            Need(!string.IsNullOrEmpty(name) && source!=null && packed!=null && original!=null
                && packed.Target==target && original.SourceSceneFingerprint==packed.SourceSceneFingerprint,"invalid exterior metadata capture");
            return new RoaWorldMapPackedHeightMetadataBinding {
                _name=name,_exterior=true,_sceneFingerprint=original.SourceSceneFingerprint,_target=target,
                _ground=Capture(source,RoaWorldMapHeightCatalog.ExteriorContext(name,RoaWorldMapHeightCatalog.MobileRole),sources,entries),
                _covers=Array.Empty<Slot>() };
        }
        public static RoaWorldMapPackedHeightMetadataBinding CaptureForBuild(RoaWorldExteriorSurface owner,
            RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            Need(owner!=null && owner.PackedHeights && owner.PackedMetadata==null && owner.MobileMesh!=null
                && owner.gameObject.scene.path==KromkaLocationSceneCatalog.WorldMapScenePath && packed!=null && packed.Target=="WebGL",
                "production exterior capture is canonical WebGL-only");
            return CaptureExteriorValue(owner.name,owner.MobileMesh,original,packed,sources,entries,"WebGL");
        }
        public void VerifyBuildCapture(RoaWorldExteriorSurface owner,RoaWorldMapHeightCatalog.Document original,
            RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            RequirePacked(owner);
            Need(owner.gameObject.scene.path==KromkaLocationSceneCatalog.WorldMapScenePath && owner.name==_name
                && owner.MobileMesh==null && owner.DesktopMesh==null && _covers!=null && _covers.Length==0
                && original.SourceSceneFingerprint==_sceneFingerprint && packed.SourceSceneFingerprint==_sceneFingerprint && packed.Target==_target,
                "transient exterior metadata capture changed");
            Need(sources.TryGetValue(ExteriorContext,out var source) && entries.TryGetValue(ExteriorContext,out var entry)
                && Same(_ground.Source,source) && Same(_ground.Packed,entry),"exterior capture/catalog coverage changed");
        }
        public string[] CapturedContexts()
        {
            var result=new System.Collections.Generic.List<string>{_ground.Packed.Context};
            foreach(var slot in _covers) if(slot.Present) result.Add(slot.Packed.Context);
            return result.ToArray();
        }
        public void VerifyBuildCapture(RoaWorldMapSectorAppearance owner,RoaWorldMapHeightCatalog.Document original,
            RoaWorldMapPackedHeightCatalog.Document packed,
            System.Collections.Generic.IDictionary<string,RoaWorldMapHeightCatalog.Entry> sources,
            System.Collections.Generic.IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
        {
            RequirePacked(owner);
            Need(owner.name==_name && Same(owner.MapMin,_minimum) && Same(owner.MapMax,_maximum) && owner.MobileGround==null
                && owner.DesktopGround==null && (owner.SurfaceCovers?.Length??0)==_covers.Length
                && original.SourceSceneFingerprint==_sceneFingerprint && packed.SourceSceneFingerprint==_sceneFingerprint && packed.Target==_target,
                "transient metadata capture changed");
            void Verify(Slot slot,string context)
            {
                bool a=sources.TryGetValue(context,out var source),b=entries.TryGetValue(context,out var entry);
                Need(a&&b&&Same(slot.Source,source)&&Same(slot.Packed,entry),"capture/catalog coverage changed: "+context);
            }
            Verify(_ground,Context(RoaWorldMapHeightCatalog.MobileRole));
            for(int i=0;i<_covers.Length;i++)
            { Need(owner.SurfaceCovers[i]==null,"cover source not cleared"); if(_covers[i].Present) Verify(_covers[i],Context(RoaWorldMapHeightCatalog.CoverRole(i))); }
        }
#endif
    }
}
