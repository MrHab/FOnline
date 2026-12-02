using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.Game
{
    /// <summary>Opt-in two-source exact road ownership. No terrain/height/texture/mesh generation.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaWorldMapRoadConsumer : MonoBehaviour, RoaWorldMapPreparedRenderCache.IVisibilityOwner
    {
        public const string SourceCatalogSHA256 = "6707dbe826657c861b327f2ffc4a9f9465cd12ff3bb54abfd7a6e8df380471ec";
        public const string SourceSceneSHA256 = "bcb948e9b4cf8618bac787fb6285602503c205099d3f4f4946c19e009a510ade";
        public const string SourceNearRecipeSHA256 = "468863fa5899318f108880d27b7368f6be4678345462d96a4e30c613e8c8d73e";
        public const long CompleteRoadReservationBytes = 28610628, CompleteRoadRawBytes = 9946452;
        public static string[] RoadKeys => Enumerable.Range(333,12).Concat(Enumerable.Range(712,9)).Select(i=>"c_"+i.ToString("D6")).ToArray();

        // Only a verified transient build strip may populate this binding. No prefab/Mesh/material refs.
        [SerializeField] TextAsset _catalog;
        [SerializeField] string _catalogSHA256, _sourceSceneSHA256, _nearRecipeSHA256, _bundleRoot;
        [SerializeField] string _stripReceiptSHA256;
        [SerializeField] string[] _strippedRendererPaths;
        [SerializeField] bool _twoOriginalRoadSourcesStripped;
        RoaWorldMapPreparedRenderCatalog.Document _document;
        TextAsset _boundCatalog;
        RoaWorldMapPreparedRenderCache _cache;
#if UNITY_EDITOR
        RoaWorldMapPreparedRenderCatalog.Document _nativeProbeMirror;
        string _nativeProbeRoot;
#endif
        Camera _camera;
        Matrix4x4 _mapFrame;
        bool _preparing, _committing, _ready, _destroying;
        long _generation;
        readonly HashSet<string> _bound = new HashSet<string>(StringComparer.Ordinal);
        public long Generation => _generation;
        public string LastIssue { get; private set; }
        public bool IsPreparing => _preparing;
        public bool IsDrained => _cache == null || _cache.IsDrained;
        public long AccountedBytes => _cache?.AccountedBytes ?? 0;
        public bool CanPresent => _ready && !_preparing && !_destroying && _cache != null && !_cache.IsDisposed
            && _cache.IsSelectionReady && SameFrame(_mapFrame,transform.localToWorldMatrix) && RoadKeys.All(k=>_cache.TryGetInstance(k,out _));
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Prepared roads: "+why);}
        static bool SameFrame(Matrix4x4 a,Matrix4x4 b){for(int i=0;i<16;i++)if(BitConverter.SingleToInt32Bits(a[i])!=BitConverter.SingleToInt32Bits(b[i]))return false;return true;}
        static string SHA(byte[] bytes){using var h=SHA256.Create();return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        void VerifyStripMarker()
        {
            Need(_twoOriginalRoadSourcesStripped&&RoaWorldMapPreparedRenderCatalog.IsHash(_stripReceiptSHA256)
                &&_strippedRendererPaths!=null&&_strippedRendererPaths.Length==2&&_strippedRendererPaths.Distinct(StringComparer.Ordinal).Count()==2,"missing exact2-source strip receipt");
            foreach(string path in _strippedRendererPaths)
            {
                Need(!string.IsNullOrEmpty(path)&&!path.StartsWith("/",StringComparison.Ordinal)&&!path.Contains("..")&&!path.Contains("\\"),"unsafe strip renderer path");
                var node=transform.Find(path);var filter=node!=null?node.GetComponent<MeshFilter>():null;var renderer=node!=null?node.GetComponent<MeshRenderer>():null;
                Need(filter!=null&&renderer!=null&&filter.sharedMesh==null&&!renderer.enabled,"original road was not stripped or was reattached: "+path);
            }
        }

        public static RoaWorldMapRoadConsumer FindConfigured()
        {
            var scene=SceneManager.GetSceneByName(Kromka.KromkaLocationSceneCatalog.WorldMapSceneName);
            if(!scene.IsValid()||!scene.isLoaded)return null;
            var found=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaWorldMapRoadConsumer>(true)).ToArray();
            Need(found.Length<=1,"ambiguous transient road binding");return found.Length==0?null:found[0];
        }
        RoaWorldMapPreparedRenderCatalog.Document ReadBinding()
        {
            VerifyStripMarker();
            Need(_twoOriginalRoadSourcesStripped&&_catalog!=null&&_catalogSHA256==SourceCatalogSHA256
                &&_sourceSceneSHA256==SourceSceneSHA256&&_nearRecipeSHA256==SourceNearRecipeSHA256,"missing verified transient-strip binding; do not duplicate authored roads");
            if(_document!=null){Need(_boundCatalog==_catalog,"catalog reference changed");return _document;}
            Need(SHA(_catalog.bytes)==SourceCatalogSHA256,"catalog bytes changed");
            var document=RoaWorldMapPreparedRenderCatalog.Parse(_catalog);
            Need(document.Target=="WebGL"&&document.SourceSceneSHA256==SourceSceneSHA256,"wrong source target/scene");
            var keys=new HashSet<string>(RoadKeys,StringComparer.Ordinal);
            var selected=document.Chunks.Where(c=>keys.Contains(c.Key)).ToArray();
            Need(selected.Length==21&&selected.All(c=>c.Role==null||c.Role==""||c.Role=="Near")
                &&selected.All(c=>c.SharedKeys.SequenceEqual(new[]{"s_00022"})),"complete exact21 source closure required");
            Need(selected.All(c=>c.ZoneId=="z_10_07"&&c.SourceGuid=="21eba8edb22461f4fbc2aeb8bf2052a4"&&c.SourceLocalId=="4300000"
                ||c.ZoneId=="z_15_10"&&c.SourceGuid=="acf4fe1be6ebd234ba989ae2dacc9339"&&c.SourceLocalId=="2793694184320785093"),"foreign road source identity");
            var shared=document.Shared.Single(s=>s.Key=="s_00022");
            Need(shared.AssetNames.Length==1&&shared.AssetNames[0].EndsWith("/material_0022/worldsectordirtroad_1.mat",StringComparison.Ordinal)
                &&selected.Sum(c=>c.RawGeometryBytes)==CompleteRoadRawBytes
                &&selected.Sum(c=>c.NativeReservationBytes)+shared.NativeReservationBytes==CompleteRoadReservationBytes
                &&CompleteRoadReservationBytes<=RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,"road reservation/asset closure changed");
            _boundCatalog=_catalog;_document=document;return document;
        }
        public IEnumerator PrepareFor(Camera camera)
        {
            if(CanPresent){Need(_camera==camera,"prepared roads belong to another camera");yield break;}
            Need(camera!=null&&!camera.enabled,"camera must stay disabled until all21 exact road parts commit");
            while(_preparing){yield return null;Need(camera!=null&&!camera.enabled,"camera enabled while another preparation is pending");}
            if(CanPresent){Need(_camera==camera,"prepared roads belong to another camera");yield break;}
            _preparing=true;_camera=camera;LastIssue=null;
            var work=PrepareCore(++_generation);Exception failure=null;bool completed=false;
            try
            {
                while(true)
                {
                    bool more;
                    try{more=work.MoveNext();}catch(Exception e)when(!(e is OutOfMemoryException)){failure=e;break;}
                    if(!more){completed=true;break;}yield return work.Current;
                }
            }
            finally
            {
                (work as IDisposable)?.Dispose();_preparing=false;
                if(failure!=null||!completed)Fail(failure?.Message??"preparation coroutine was interrupted");
            }
        }
        IEnumerator PrepareCore(long generation)
        {
            _ready=false;_bound.Clear();double deadline=Time.realtimeSinceStartupAsDouble+120;
            Need(_camera!=null&&!_camera.enabled,"camera must be off before replacing an earlier cache generation");_cache?.Dispose();
            while(_cache!=null&&!_cache.IsDrained)
            { Need(generation==_generation,"preparation canceled while draining");_cache.Pump();yield return null;Need(Time.realtimeSinceStartupAsDouble<deadline,"previous generation did not drain"); }
            _cache?.Dispose();_cache=null;
            var document=ReadBinding();string bundleRoot=_bundleRoot;long groupReservation=CompleteRoadReservationBytes;
#if UNITY_EDITOR
            if(_nativeProbeMirror!=null)
            {
                Need(!Application.isPlaying&&UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene),"native mirror escaped owned editor preview");
                document=_nativeProbeMirror;bundleRoot=_nativeProbeRoot;
                groupReservation=checked(document.Chunks.Sum(c=>c.NativeReservationBytes)+document.Shared.Sum(b=>b.NativeReservationBytes));
            }
#endif
            _mapFrame=transform.localToWorldMatrix;
            Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes+groupReservation<=RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,"complete21 road set cannot fit alongside current native ownership");
            Need(_camera!=null&&!_camera.enabled&&gameObject.activeInHierarchy,"inactive camera/active map owner required");
            _cache=new RoaWorldMapPreparedRenderCache();_cache.Configure(document,transform,bundleRoot,RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,this);
            _cache.SetSelection(RoadKeys,RoadKeys);
            while(!RoadKeys.All(k=>_cache.TryGetPrepared(k,out _,out _)))
            {
                Need(generation==_generation&&!_destroying&&_camera!=null&&!_camera.enabled,"canceled or prematurely visible map");
                Need(SameFrame(_mapFrame,transform.localToWorldMatrix),"map frame changed while staging");
                _cache.Pump();Need(_cache.IssueCount==0,string.Join("; ",_cache.IssuesSnapshot().Select(x=>x.Key+": "+x.Value)));
                Need(Time.realtimeSinceStartupAsDouble<deadline,"complete21 road preparation timed out");yield return null;
            }
            Need(_bound.SetEquals(RoadKeys)&&generation==_generation&&_camera!=null&&!_camera.enabled,"all21 inactive bindings must precede every commit");
            _committing=true;
            try{foreach(string key in RoadKeys){Need(_cache.TryGetPrepared(key,out _,out long token)&&token==generation,"staged generation changed");Need(_cache.CommitVisibility(key,token),"atomic-group commit failed: "+key);}}
            finally{_committing=false;}
            Need(generation==_generation&&_cache.IsSelectionReady&&_cache.LiveCount==21&&_camera!=null&&!_camera.enabled,"complete21 commit fence failed");_ready=true;
        }
        void Fail(string why)
        {
            if(_camera!=null)_camera.enabled=false;
            LastIssue=why;_ready=false;_generation++;_cache?.Dispose();
        }
        public void StopForClose()
        {
            Need(_camera==null||!_camera.enabled,"disable map camera via Close before releasing road coverage");
            _ready=false;_generation++;_cache?.Dispose();
        }
        void Update()
        {
            if(_cache==null)return;
            try
            {
                if(_preparing&&_camera!=null&&_camera.enabled)Fail("camera was enabled before complete21 readiness");
                if(_ready&&!SameFrame(_mapFrame,transform.localToWorldMatrix))Fail("map frame changed after road binding");
                _cache.Pump();
            }
            catch(Exception e)when(!(e is OutOfMemoryException)){Fail(e.Message);}
        }
        void OnDisable(){if(_camera!=null)_camera.enabled=false;_ready=false;_generation++;_cache?.Dispose();}
        void OnDestroy(){_destroying=true;if(_camera!=null)_camera.enabled=false;_ready=false;_generation++;_cache?.Dispose();}
        public void PrepareInactive(string key,GameObject candidate,long generation)
        {
            Need(generation==_generation&&RoadKeys.Contains(key)&&_camera!=null&&!_camera.enabled&&!candidate.activeInHierarchy&&!candidate.activeSelf,"unexpected active/stale staged road");
            foreach(var t in candidate.GetComponentsInChildren<Transform>(true))t.gameObject.layer=RoaWorldMap3D.MapLayer;
            Need(_bound.Add(key),"duplicate staged road binding");
        }
        public void CommitVisible(string key,GameObject candidate,long generation)
        {Need(_committing&&generation==_generation&&_bound.SetEquals(RoadKeys)&&_camera!=null&&!_camera.enabled,"road group became visible before complete21 fence");}
        public void BeforeRetire(string key,GameObject visible,long generation)
        {Need(_camera==null||!_camera.enabled,"visible exact road coverage cannot retire while map camera draws");}

#if UNITY_EDITOR
        public void ConfigureTransientBuild(TextAsset catalog,string bundleRoot,string stripReceiptSHA256,string[] strippedRendererPaths)
        {
            Need(!Application.isPlaying&&!UnityEditor.EditorUtility.IsPersistent(this)&&gameObject.scene.IsValid()
                &&(UnityEditor.BuildPipeline.isBuildingPlayer||UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene)),"only owned transient build/preview binding allowed");
            Need(_cache==null&&!_preparing,"cannot rebind a live consumer");
            _catalog=catalog;_catalogSHA256=SourceCatalogSHA256;_sourceSceneSHA256=SourceSceneSHA256;_nearRecipeSHA256=SourceNearRecipeSHA256;
            _bundleRoot=bundleRoot;_stripReceiptSHA256=stripReceiptSHA256;_strippedRendererPaths=(string[])strippedRendererPaths?.Clone();
            _twoOriginalRoadSourcesStripped=true;_document=null;ReadBinding();
            _nativeProbeMirror=null;_nativeProbeRoot=null;
        }
        /// <summary>Owned native IO fixture only. It cannot exist in a Player or replace production WebGL provenance.</summary>
        public void ConfigureNativeMirrorForProbe(RoaWorldMapPreparedRenderCatalog.Document mirror,string bundleRoot)
        {
            Need(!Application.isPlaying&&Application.platform==RuntimePlatform.WindowsEditor
                &&UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene)&&_cache==null&&!_preparing,"native mirror needs unused owned Windows preview");
            var production=ReadBinding();var frozen=RoaWorldMapPreparedRenderCatalog.Clone(mirror);
            Need(frozen.Target=="StandaloneWindows64"&&frozen.PublicationId!=production.PublicationId
                &&frozen.SourceSceneSHA256==production.SourceSceneSHA256&&frozen.ProducerFingerprint==production.ProducerFingerprint
                &&frozen.HeightPublicationSHA256==production.HeightPublicationSHA256&&frozen.Chunks.Length==21&&frozen.Shared.Length==1
                &&frozen.Shared[0].Key=="s_00022"&&frozen.Shared[0].AssetNames.SequenceEqual(production.Shared.Single(b=>b.Key=="s_00022").AssetNames),"native mirror closure differs");
            Need(frozen.Chunks.Select(c=>c.Key).OrderBy(k=>k,StringComparer.Ordinal).SequenceEqual(RoadKeys.OrderBy(k=>k,StringComparer.Ordinal)),"native mirror road coverage differs");
            foreach(var part in frozen.Chunks)
            {
                var expected=JsonUtility.FromJson<RoaWorldMapPreparedRenderCatalog.Chunk>(JsonUtility.ToJson(production.Chunks.Single(c=>c.Key==part.Key)));
                expected.Bundle=part.Bundle;expected.NativeReservationBytes=part.NativeReservationBytes;
                Need(JsonUtility.ToJson(expected)==JsonUtility.ToJson(part),"native mirror changed exact source/TRS bound specification: "+part.Key);
            }
            Need(!string.IsNullOrEmpty(bundleRoot)&&frozen.Chunks.Sum(c=>c.NativeReservationBytes)+frozen.Shared.Sum(b=>b.NativeReservationBytes)<=RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,"native mirror reservation/root invalid");
            _nativeProbeMirror=frozen;_nativeProbeRoot=bundleRoot;
        }
        public RoaWorldMapPreparedRenderCache CacheForProbe=>_cache;
#endif
    }
}
