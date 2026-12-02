using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.World
{
    public sealed partial class RoaLocationLoader
    {
        private sealed class PreparedTransition
        {
            public string LocationId, OriginId, SceneName;
            public LocationDefinition Definition;
            public Scene Scene;
            public GameObject[] Roots;
            public bool[] RootActive;
            public RoaUnityLocationScene Marker;
            public RoaLocalTerrain Terrain;
            public RoaSurfaceOverlaySampler Sampler;
            public GameObject RuntimeRoot;
            public AsyncOperation PendingLoad;
            public bool Ready, Cancelled, Released, Unsupported;
            public void Activate()
            {
                for (int i=0;i<Roots.Length;i++) if (Roots[i]!=null) Roots[i].SetActive(RootActive[i]);
            }
        }

        private PreparedTransition _transitionWarmup, _preparedTransition;
        private readonly HashSet<string> _nonWarmableLocations = new HashSet<string>(StringComparer.Ordinal);
        private float _nextPrefetchCheck, _prefetchSuspendedUntil;
        private string _prefetchOrigin;
        private Vector3 _prefetchPosition;
        private float _prefetchSampleTime, _prefetchSpeed;
        public bool LastLoadUsedPreparedScene { get; private set; }
        public string PreparedLocationId => _preparedTransition?.LocationId;
        public bool HasPreparedLocation(string id) => _preparedTransition != null && _preparedTransition.LocationId == id
            && _preparedTransition.Ready && !_preparedTransition.Cancelled && _preparedTransition.Scene.IsValid() && _preparedTransition.Scene.isLoaded
            && ReferenceEquals(_preparedTransition.Definition, GetDefinition(id));

        private void OnEnable()
        {
            Application.lowMemory += SuspendTransitionWarmup;
            // Deactivating a GameObject stops its coroutines. A cancelled worker
            // from that lifetime must not strand a later load behind its handle.
            if (_transitionWarmup != null && _transitionWarmup.Cancelled)
                StartCoroutine(FinishCancelledWarmup(_transitionWarmup));
        }
        private IEnumerator FinishCancelledWarmup(PreparedTransition state)
        {
            // Keep ownership until sceneLoaded has consumed this request. A new
            // load of the same scene name must not capture the cancelled scene.
            while (state.PendingLoad != null && !state.PendingLoad.isDone) yield return null;
            ReleasePrepared(state);
            if (_transitionWarmup == state) _transitionWarmup = null;
            RestoreCurrentGroundProvider();
        }
        private void OnDisable() { Application.lowMemory -= SuspendTransitionWarmup; CancelPreparedTransition(); }
        private void SuspendTransitionWarmup()
        {
            _prefetchSuspendedUntil = Time.realtimeSinceStartup + 60;
            CancelPreparedTransition();
        }
        public void CancelPreparedTransition()
        {
            if (_transitionWarmup != null)
            {
                _transitionWarmup.Cancelled = true;
                // A scene that has already arrived also needs cleanup when its
                // owning GameObject is disabled and its coroutine cannot resume.
                if (_transitionWarmup.Scene.IsValid()) ReleasePrepared(_transitionWarmup);
            }
            ReleasePrepared(_preparedTransition); _preparedTransition = null;
        }
        private static void ReleasePrepared(PreparedTransition prepared)
        {
            if (prepared == null || prepared.Released) return;
            prepared.Released = true;
            if (prepared.Roots != null) foreach (var root in prepared.Roots) if (root != null) root.SetActive(false);
            if (prepared.Scene.IsValid() && prepared.Scene.isLoaded) SceneManager.UnloadSceneAsync(prepared.Scene);
        }
        private PreparedTransition TakePreparedTransition(string id, LocationDefinition definition)
        {
            var prepared = _preparedTransition;
            _preparedTransition = null;
            if (prepared != null && prepared.LocationId == id && ReferenceEquals(prepared.Definition, definition)
                && prepared.Ready && !prepared.Cancelled && prepared.Scene.isLoaded) return prepared;
            ReleasePrepared(prepared); return null;
        }

        private float TransitionDistance(LocationTransition row, Vector3 at)
        {
            if (row.ActivationBounds?.IsValid == true) return row.ActivationBounds.Distance(at);
            if (row.IsEdgeStrip)
            {
                switch (row.Direction)
                {
                    case "north": return Mathf.Abs(Current.WorldDepth*.5f-at.z);
                    case "south": return Mathf.Abs(-Current.WorldDepth*.5f-at.z);
                    case "east": return Mathf.Abs(Current.WorldWidth*.5f-at.x);
                    case "west": return Mathf.Abs(-Current.WorldWidth*.5f-at.x);
                }
            }
            float x=(row.Tx-Current.TileWidth*.5f+.5f)*RoaCoords.Tile;
            float z=(row.Tz-Current.TileDepth*.5f+.5f)*RoaCoords.Tile;
            return Vector2.Distance(new Vector2(at.x,at.z),new Vector2(x,z));
        }
        /// <summary>One nearby native destination only; this never joins a room or requests entry.</summary>
        public void PrefetchNear(Vector3 player)
        {
            if (IsLoading || Current == null || !isActiveAndEnabled || Time.realtimeSinceStartup < _prefetchSuspendedUntil
                || Time.realtimeSinceStartup < _nextPrefetchCheck) return;
            _nextPrefetchCheck = Time.realtimeSinceStartup + .25f;
            float now=Time.realtimeSinceStartup;
            if(_prefetchOrigin!=Current.Id){_prefetchOrigin=Current.Id;_prefetchSampleTime=now;_prefetchPosition=player;_prefetchSpeed=0;}
            float elapsed=now-_prefetchSampleTime;
            if(elapsed>.05f){float speed=Vector2.Distance(new Vector2(player.x,player.z),new Vector2(_prefetchPosition.x,_prefetchPosition.z))/elapsed;
                _prefetchSpeed=Mathf.Lerp(_prefetchSpeed,Mathf.Min(speed,30),.5f);_prefetchPosition=player;_prefetchSampleTime=now;}
            // Keep one hidden neighbour, but start its native I/O early enough
            // for a running/mounted player instead of waiting until the last 24m.
            float approach=Mathf.Clamp(32+_prefetchSpeed*6,40,Mathf.Min(Current.WorldWidth,Current.WorldDepth)*.3f);
            LocationTransition nearest=null;float distance=approach;
            foreach (var row in Current.Transitions)
            {
                if (row==null || string.IsNullOrEmpty(row.To) || row.To==Current.Id || _nonWarmableLocations.Contains(row.To)) continue;
                float d=TransitionDistance(row,player);if(d<distance){distance=d;nearest=row;}
            }
            ParentZoneInfo parent = Current.ExitZone;
            float edgeDistance = Mathf.Min(Current.WorldWidth*.5f-Mathf.Abs(player.x), Current.WorldDepth*.5f-Mathf.Abs(player.z));
            if (parent != null && !string.IsNullOrEmpty(parent.Id) && !_nonWarmableLocations.Contains(parent.Id)
                && edgeDistance < distance)
                nearest = new LocationTransition { To = parent.Id };
            string existing=_transitionWarmup?.LocationId??_preparedTransition?.LocationId;
            if (nearest==null) return;
            if (existing==nearest.To) return;
            // At corners keep the already chosen neighbour until it is well
            // outside the approach window, instead of cycling four scenes.
            if(existing!=null)foreach(var row in Current.Transitions)
                if(row!=null && row.To==existing && TransitionDistance(row,player)<approach+12)return;
            if(_transitionWarmup!=null){_transitionWarmup.Cancelled=true;return;}
            StartTransitionWarmup(nearest.To);
        }
        public IEnumerator PrepareTransition(string id, Action<bool> completed)
        {
            if (string.IsNullOrEmpty(id) || Current == null || !isActiveAndEnabled || Time.realtimeSinceStartup < _prefetchSuspendedUntil
                || _nonWarmableLocations.Contains(id)) { completed?.Invoke(false); yield break; }
            string origin=Current.Id;
            while(_transitionWarmup!=null && _transitionWarmup.LocationId!=id)
            { _transitionWarmup.Cancelled=true;yield return null;if(Current?.Id!=origin){completed?.Invoke(false);yield break;} }
            if(!HasPreparedLocation(id) && _transitionWarmup==null)StartTransitionWarmup(id);
            while(_transitionWarmup!=null)
            {
                if(Current?.Id!=origin){_transitionWarmup.Cancelled=true;completed?.Invoke(false);yield break;}
                yield return null;
            }
            completed?.Invoke(Current?.Id==origin && HasPreparedLocation(id));
        }
        /// <summary>Warm the saved destination while the first Socket.IO join is in flight.</summary>
        public IEnumerator PrepareInitialLocation(string id)
        {
            if (string.IsNullOrEmpty(id) || Current != null || !isActiveAndEnabled || IsLoading
                || _transitionWarmup != null || _preparedTransition != null) yield break;
            StartTransitionWarmup(id);
            while (_transitionWarmup != null && Current == null) yield return null;
        }
        private void StartTransitionWarmup(string id)
        {
            ReleasePrepared(_preparedTransition);_preparedTransition=null;
            var state=new PreparedTransition{LocationId=id,OriginId=Current?.Id};_transitionWarmup=state;
            StartCoroutine(GuardTransitionWarmup(state));
        }
        private IEnumerator GuardTransitionWarmup(PreparedTransition state)
        {
            IEnumerator work=BuildPreparedTransition(state);
            while(true)
            {
                bool more;object yielded=null;
                try{more=work.MoveNext();if(more)yielded=work.Current;}
                catch(Exception error){Debug.LogWarning("[ROA] Neighbour preparation failed for "+state.LocationId+": "+error.Message);state.Cancelled=true;more=false;}
                if(!more)break;yield return yielded;
            }
            (work as IDisposable)?.Dispose();
            if(_transitionWarmup==state)_transitionWarmup=null;
            if(state.Unsupported)_nonWarmableLocations.Add(state.LocationId);
            if(!state.Ready && !state.Unsupported) _nextPrefetchCheck = Time.realtimeSinceStartup + 5f;
            if(state.Ready && !state.Cancelled && Current?.Id==state.OriginId)_preparedTransition=state;
            else ReleasePrepared(state);
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(this, "Warmup.RestoreCurrentGroundProvider"))
#endif
            RestoreCurrentGroundProvider();
        }
        private bool WarmupValid(PreparedTransition state) => !state.Cancelled && Current?.Id==state.OriginId;
        private IEnumerator BuildPreparedTransition(PreparedTransition state)
        {
            if(GetDefinition(state.LocationId)==null)
            {
                bool fetched=false;var fetch=FetchDefinition(state.LocationId,(ok,error)=>fetched=ok);
                while (true)
                {
                    bool more;
#if UNITY_EDITOR
                    using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(this, "Warmup.FetchDefinition.MoveNext", state.LocationId))
#endif
                    more = fetch.MoveNext();
                    if (!more) break;
                    yield return fetch.Current;
                }
                if(!fetched)yield break;
            }
            if(!WarmupValid(state))yield break;
            state.Definition=GetDefinition(state.LocationId);state.SceneName=state.Definition.Generated?null:UnitySceneName(state.LocationId);
            if(CurrentGroundRenderer!=null && CurrentGroundRenderer.GetComponent<RoaZoneReliefProjection>()!=null) yield break;
            if(string.IsNullOrEmpty(state.SceneName) || (_unityLocationScene.IsValid() && state.SceneName==_unityLocationScene.name)
                || !Application.CanStreamedLevelBeLoaded(state.SceneName))
            {state.Unsupported=true;yield break;}
            // Rooms and legacy painting cannot use the prepared sector path.
            // Reject them before I/O instead of loading, discarding and loading
            // the same native scene again during the foreground entry.
            if (state.LocationId == "settlement") { state.Unsupported = true; yield break; }
            RoaSectorSurface.Profile profile;
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(this, "Warmup.FindSectorProfile", state.LocationId))
#endif
            profile = RoaSectorSurface.Find(state.LocationId);
            if (profile == null || profile.legacyDam)
            { state.Unsupported = true; yield break; }

            // sceneLoaded runs before Start/physics/rendering. Disable every root
            // there, so neighbour colliders/lights never enter the current room.
            // The callback owns cleanup even if the loader is destroyed mid-I/O.
            UnityEngine.Events.UnityAction<Scene,LoadSceneMode> loaded=null;
            loaded=(scene,mode)=>{
                if(scene.name!=state.SceneName)return;
                SceneManager.sceneLoaded-=loaded;state.Scene=scene;state.Roots=scene.GetRootGameObjects();state.RootActive=new bool[state.Roots.Length];
                for(int i=0;i<state.Roots.Length;i++){state.RootActive[i]=state.Roots[i].activeSelf;state.Roots[i].SetActive(false);}
                if(this==null || state.Cancelled)ReleasePrepared(state);
                if(this!=null)RestoreCurrentGroundProvider();
            };
            SceneManager.sceneLoaded+=loaded;
            AsyncOperation load=null;
            try{load=SceneManager.LoadSceneAsync(state.SceneName,LoadSceneMode.Additive);}
            catch{SceneManager.sceneLoaded-=loaded;throw;}
            if(load==null){SceneManager.sceneLoaded-=loaded;yield break;}
            state.PendingLoad = load;
            while(!load.isDone)yield return null;
            SceneManager.sceneLoaded-=loaded;
            if(!WarmupValid(state) || state.Released)yield break;
            state.Marker=FindUnityLocationScene(state.Scene,state.LocationId);
            if(state.Marker==null || !state.Marker.ReplaceServerStaticGeometry
                || !RoaLocalTerrain.CanUsePreparedSurface(state.Definition,state.Marker.GroundRenderer))
            {state.Unsupported=true;yield break;}
            RoaCoreZoneSceneFilter.HideRetired(state.Marker);state.Marker.RebuildIndex();
            int checkedObjects = 0;float batchStarted=Time.realtimeSinceStartup;
            foreach (LocationObject entry in state.Definition.Objects)
            {
                if (entry == null || entry.IsLiveEntity()) continue;
                if (state.Marker.TryGetObject(entry.Id, out GameObject native))
                    RealmOfAshes.Game.RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(native.transform, entry.Model, entry.Prefab, entry);
                // A small authored city used to burn one whole frame per 24
                // trivial lookups even when its native objects needed no repair.
                // Spend at most 2ms (or 128 rows) before returning to gameplay.
                if (++checkedObjects % 128 == 0 || Time.realtimeSinceStartup-batchStarted>.002f)
                { yield return null; if (!WarmupValid(state)) yield break;batchStarted=Time.realtimeSinceStartup; }
            }
            yield return null;if(!WarmupValid(state))yield break;
            var painter=new GameObject("PreparedNeighbourGround");painter.transform.SetParent(state.Marker.GroundRenderer.transform,false);
            state.Terrain=painter.AddComponent<RoaLocalTerrain>();
            try{state.Terrain.InitializeAuthoredSurface(state.Definition,null,state.Marker.GroundRenderer);}
            finally{RestoreCurrentGroundProvider();}
            yield return null;if(!WarmupValid(state))yield break;
            state.Sampler=new RoaSurfaceOverlaySampler(state.Marker.GroundRenderer,state.Terrain.UsesPreparedSurface);
            state.RuntimeRoot = new GameObject("Location:" + state.LocationId);
            state.RuntimeRoot.transform.SetParent(state.Marker.transform, false);
            try
            {
                RoaSectorSurface.Project(state.LocationId, state.Marker.GroundRenderer);
                BuildExitBoundary(state.Definition, state.RuntimeRoot, state.Marker.GroundRenderer, state.Sampler);
            }
            finally { RestoreCurrentGroundProvider(); }
            state.Ready=true;
        }
        private void RestoreCurrentGroundProvider()
        {
            if(CurrentGroundRenderer==null || Current==null)return;
            if(CurrentGroundRenderer.GetComponent<RoaSectorSurface>()!=null)RoaSectorSurface.Project(Current.Id,CurrentGroundRenderer);
            else if(CurrentGroundRenderer.GetComponent<RoaRoomSurface>()!=null)RoaRoomSurface.Project(Current.Id,CurrentGroundRenderer);
        }
    }
}
