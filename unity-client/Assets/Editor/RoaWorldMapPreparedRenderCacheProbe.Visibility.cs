#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedRenderCacheProbe
    {
        public static void RunVisibilityFixtureProbe() => BeginVisibilityFixtureProbe(true);
        sealed class VisibilityOwner : RoaWorldMapPreparedRenderCache.IVisibilityOwner
        {
            public long Generation { get; set; } = 1;
            public readonly GameObject Far;
            public readonly JArray Events = new JArray();
            public GameObject Candidate;
            public bool RefusePrepare, RefuseCommit, RefuseRetire;
            public Action RetireReentry;
            public Action<string,long> CommitReentry;
            public int Prepared, Committed, Retired;
            public VisibilityOwner()
            {
                Far = new GameObject("Owned logical far coverage witness");
                SceneManager.MoveGameObjectToScene(Far, _preview); Far.transform.SetParent(_parent.transform, false);
            }
            void Record(string phase, GameObject candidate) => Events.Add(new JObject {
                ["phase"] = phase, ["generation"] = Generation, ["farActive"] = Far.activeSelf,
                ["nearAlive"] = candidate != null, ["nearActiveInHierarchy"] = candidate != null && candidate.activeInHierarchy });
            public void PrepareInactive(string key, GameObject candidate, long generation)
            {
                Prepared++; Candidate = candidate; Record("prepare-before-bind", candidate);
                Need(generation == Generation && !candidate.activeSelf && !candidate.activeInHierarchy && Far.activeSelf,
                    "Binding began after activation or after fallback was removed.");
                var leaf = candidate.GetComponentInChildren<MeshRenderer>(true);
                Need(candidate.transform.parent != _parent.transform && !candidate.transform.parent.gameObject.activeInHierarchy
                    && leaf != null && leaf.enabled && leaf.gameObject.activeSelf && !leaf.gameObject.activeInHierarchy,
                    "Actual native prefab active render child was not protected by an inactive ancestor.");
                var expected = (JObject)Expected[key].DeepClone(); ((JObject)((JArray)expected["transforms"])[0])["active"] = false;
                Need(JToken.DeepEquals(expected, Snapshot(candidate)), "Staging changed authored native hierarchy/TRS/material/geometry metadata.");
                if (RefusePrepare) throw new InvalidOperationException("owned prepare rejection");
                Record("bound-still-inactive", candidate);
            }
            public void CommitVisible(string key, GameObject candidate, long generation)
            {
                Committed++; Record("commit-near-enabled-before-far-hide", candidate);
                Need(generation == Generation && candidate.activeInHierarchy && candidate.transform.parent == _parent.transform && Far.activeSelf,
                    "Explicit commit did not activate exact near before switching matching fallback.");
                var reentry = CommitReentry; CommitReentry = null; reentry?.Invoke(key, generation);
                Far.SetActive(false); Record("commit-far-hidden", candidate);
                if (RefuseCommit) throw new InvalidOperationException("owned commit rejection");
            }
            public void BeforeRetire(string key, GameObject visible, long generation)
            {
                Record("before-retire-near-still-enabled", visible);
                Need(visible != null && visible.activeInHierarchy, "Pre-retire callback ran after hiding/destroying near.");
                if (RefuseRetire) throw new InvalidOperationException("owned fallback not ready");
                Far.SetActive(true); Retired++; Record("fallback-restored-before-near-hide", visible);
                var reentry = RetireReentry; RetireReentry = null; reentry?.Invoke();
            }
        }
        sealed class PairedVisibilityOwner : RoaWorldMapPreparedRenderCache.IVisibilityOwner
        {
            public long Generation => 1;
            public readonly VisibilityOwner First = new VisibilityOwner(), Second = new VisibilityOwner();
            VisibilityOwner Owner(string key) => key == _keys[0] ? First : key == _keys[1] ? Second
                : throw new InvalidOperationException("Unexpected paired visibility fixture key.");
            public void PrepareInactive(string key, GameObject candidate, long generation) => Owner(key).PrepareInactive(key, candidate, generation);
            public void CommitVisible(string key, GameObject candidate, long generation) => Owner(key).CommitVisible(key, candidate, generation);
            public void BeforeRetire(string key, GameObject visible, long generation) => Owner(key).BeforeRetire(key, visible, generation);
        }
        static IEnumerator Prepared(RoaWorldMapPreparedRenderCache cache, string key) => Until(
            () => cache.TryGetPrepared(key, out _, out _), "Hook-owned native chunk did not reach inactive prepared state.");
        static IEnumerator ExerciseVisibility()
        {
            // Reuse the existing owned three-chunk native fixture, accounting and actual-frame observer.
            Fixture();
            Need(!_published, "Visibility-only entry uses the existing isolated native fixture, not authored production assets.");
            var legacy = New(); legacy.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Ready(legacy, _keys[0]);
            AssertInstance(legacy, _keys[0]); Need(!legacy.TryGetPrepared(_keys[0], out _, out _), "Default immediate-live behavior changed.");
            Row("default-owner-null-preserves-native-immediate-live", State(legacy)); legacy.Dispose(); yield return Drain(legacy);

            var owner = new VisibilityOwner(); var cache = New(visibilityOwner: owner);
            cache.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Prepared(cache, _keys[0]);
            Need(cache.TryGetPrepared(_keys[0], out var candidate, out long generation) && !cache.TryGetInstance(_keys[0], out _)
                && !cache.IsSelectionReady && cache.LiveCount == 0 && cache.PendingCount == 1 && owner.Prepared == 1 && owner.Committed == 0,
                "Prepared inactive chunk was falsely reported visible/ready.");
            long reservations = cache.AccountedBytes;
            owner.CommitReentry = (key, epoch) => Need(!cache.CommitVisibility(key, epoch), "Recursive explicit commit of the same staged native chunk was accepted.");
            Need(cache.CommitVisibility(_keys[0], generation), "Explicit visibility commit refused a current bound candidate.");
            AssertInstance(cache, _keys[0]); Need(!owner.Far.activeSelf && owner.Committed == 1 && cache.AccountedBytes == reservations,
                "Commit changed accounting or failed to switch near/far.");
            owner.RefuseRetire = true; cache.Clear();
            Need(candidate != null && candidate.activeInHierarchy && !owner.Far.activeSelf && cache.AccountedBytes == reservations
                && cache.TryGetIssue(_keys[0], out string blocked) && blocked.StartsWith("blocked: visibility owner", StringComparison.Ordinal),
                "Failed fallback restoration hid near or released its native reservation.");
            owner.RefuseRetire = false; yield return Drain(cache);
            Need(candidate == null && owner.Far.activeSelf && owner.Retired == 1, "Far was not restored before actual near destruction.");
            Row("inactive-active-child-bind-explicit-commit-and-pre-retire-order", new JObject { ["events"] = owner.Events,
                ["blockedRetireKeptNearAndReservation"] = true, ["managedOnEnableCallbackTraceClaimed"] = false,
                ["actualNativeHierarchyInactiveUntilCommit"] = true, ["logicalFarWitnessNotFarVisualAcceptance"] = true,
                ["recursiveExplicitCommitSameChunkRefused"] = true });
            cache.Dispose(); Object.DestroyImmediate(owner.Far);

            var refusal = new VisibilityOwner { RefusePrepare = true }; var failed = New(visibilityOwner: refusal);
            failed.SetSelection(new[] { _keys[0] }, Array.Empty<string>());
            yield return Until(() => failed.TryGetIssue(_keys[0], out string issue) && issue.Contains("owned prepare rejection"), "Prepare refusal was not propagated.");
            yield return Drain(failed);
            Need(refusal.Prepared == 1 && refusal.Committed == 0 && refusal.Candidate == null && refusal.Far.activeSelf && failed.LiveCount == 0,
                "Failed inactive preparation exposed stale near or hid far.");
            Row("prepare-failure-never-publishes-native-candidate", new JObject { ["events"] = refusal.Events, ["state"] = State(failed) });
            failed.Dispose(); Object.DestroyImmediate(refusal.Far);

            var cancelOwner = new VisibilityOwner(); var cancelled = New(visibilityOwner: cancelOwner);
            cancelled.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Prepared(cancelled, _keys[0]);
            cancelled.TryGetPrepared(_keys[0], out var cancelledObject, out long cancelledGeneration); cancelled.Clear();
            Need(!cancelled.CommitVisibility(_keys[0], cancelledGeneration), "Explicit commit accepted cancelled generation."); yield return Drain(cancelled);
            Need(cancelledObject == null && cancelOwner.Committed == 0 && cancelOwner.Retired == 0 && cancelOwner.Far.activeSelf,
                "Cancelled staged near was activated or passed through visible-retirement hooks.");
            Row("cancel-staged-before-explicit-commit", new JObject { ["events"] = cancelOwner.Events, ["state"] = State(cancelled) });
            cancelled.Dispose(); Object.DestroyImmediate(cancelOwner.Far);

            var staleOwner = new VisibilityOwner(); var stale = New(visibilityOwner: staleOwner);
            stale.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Prepared(stale, _keys[0]);
            stale.TryGetPrepared(_keys[0], out var staleObject, out long staleGeneration); staleOwner.Generation++;
            Need(!stale.TryGetPrepared(_keys[0], out _, out _) && !stale.CommitVisibility(_keys[0], staleGeneration), "Stale owner epoch was published.");
            stale.Clear(); yield return Drain(stale);
            Need(staleObject == null && staleOwner.Committed == 0 && staleOwner.Far.activeSelf && stale.LiveCount == 0,
                "Stale generation became visible or lost fallback.");
            Row("stale-generation-cannot-commit-prepared-native-instance", new JObject { ["events"] = staleOwner.Events, ["state"] = State(stale) });
            stale.Dispose(); Object.DestroyImmediate(staleOwner.Far);

            var commitOwner = new VisibilityOwner { RefuseCommit = true }; var commitFailed = New(visibilityOwner: commitOwner);
            commitFailed.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Prepared(commitFailed, _keys[0]);
            commitFailed.TryGetPrepared(_keys[0], out var rejectedObject, out long commitGeneration);
            Need(!commitFailed.CommitVisibility(_keys[0], commitGeneration) && commitOwner.Far.activeSelf
                && (rejectedObject == null || !rejectedObject.activeInHierarchy), "Failed visible commit did not restore fallback before returning.");
            yield return Drain(commitFailed);
            Need(commitOwner.Committed == 1 && commitOwner.Retired == 1 && rejectedObject == null, "Commit failure did not retire its briefly enabled native object exactly once.");
            Row("commit-exception-restores-fallback-before-near-hide", new JObject { ["events"] = commitOwner.Events, ["state"] = State(commitFailed) });
            commitFailed.Dispose(); Object.DestroyImmediate(commitOwner.Far);

            foreach (bool throwAfterClear in new[] { false, true })
            {
                var nestedOwner = new VisibilityOwner { RefuseCommit = throwAfterClear }; var nested = New(visibilityOwner: nestedOwner);
                nested.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); yield return Prepared(nested, _keys[0]);
                nested.TryGetPrepared(_keys[0], out var near, out long epoch);
                bool remainedAliveDuringCallback = false;
                nestedOwner.CommitReentry = (key, generation) => {
                    nested.Clear();
                    remainedAliveDuringCallback = near != null && near.activeInHierarchy && nestedOwner.Retired == 0;
                    Need(remainedAliveDuringCallback, "Clear retired a committing near before the owner finished its later far-hide statements.");
                };
                Need(!nested.CommitVisibility(_keys[0], epoch) && remainedAliveDuringCallback && nestedOwner.Far.activeSelf
                    && (near == null || !near.activeInHierarchy) && nestedOwner.Committed == 1 && nestedOwner.Retired == 1,
                    "Reentrant Clear followed by far hide/return-or-throw left both near and far absent before CommitVisibility returned.");
                yield return Drain(nested);
                Need(near == null && nested.LiveCount == 0 && nested.PendingCount == 0 && nested.RetiringCount == 0 && nested.AccountedBytes == 0,
                    "Reentrant committing chunk failed exact-once accounting/native drain.");
                Row("commit-visible-clear-then-hide-far-" + (throwAfterClear ? "throws" : "returns"), new JObject {
                    ["events"] = nestedOwner.Events, ["nativeNearRetainedUntilCallbackExit"] = true,
                    ["farRestoredBeforeCommitReturns"] = true, ["retiredExactlyOnce"] = true, ["state"] = State(nested) });
                nested.Dispose(); Object.DestroyImmediate(nestedOwner.Far);
            }

            foreach (string action in new[] { "Clear", "Dispose" })
            {
                var paired = new PairedVisibilityOwner(); var reentrant = New(visibilityOwner: paired);
                reentrant.SetSelection(new[] { _keys[0], _keys[1] }, Array.Empty<string>());
                yield return Until(() => reentrant.TryGetPrepared(_keys[0], out _, out _) && reentrant.TryGetPrepared(_keys[1], out _, out _), "Two hook-owned native chunks did not both stage.");
                reentrant.TryGetPrepared(_keys[0], out var near0, out long epoch0); reentrant.TryGetPrepared(_keys[1], out var near1, out long epoch1);
                Need(reentrant.CommitVisibility(_keys[0], epoch0) && reentrant.CommitVisibility(_keys[1], epoch1) && reentrant.LiveCount == 2,
                    "Two native chunks did not commit before callback reentry fixture.");
                paired.First.RetireReentry = () => { if (action == "Clear") reentrant.Clear(); else reentrant.Dispose(); };
                reentrant.Clear(); yield return Drain(reentrant); CheckBounds();
                Need(near0 == null && near1 == null && paired.First.Retired == 1 && paired.Second.Retired == 1
                    && paired.First.Far.activeSelf && paired.Second.Far.activeSelf && reentrant.LiveCount == 0 && reentrant.PendingCount == 0
                    && reentrant.RetiringCount == 0 && reentrant.AccountedBytes == 0,
                    "BeforeRetire reentry repeated counters, skipped a cancellation victim, or lost fallback/native cleanup.");
                Row("two-live-before-retire-reenters-" + action.ToLowerInvariant(), new JObject { ["firstEvents"] = paired.First.Events,
                    ["secondEvents"] = paired.Second.Events, ["exactOnceRetirePerChunk"] = true, ["state"] = State(reentrant) });
                reentrant.Dispose(); Object.DestroyImmediate(paired.First.Far); Object.DestroyImmediate(paired.Second.Far);
            }
            _report["remaining"] = new JArray("Actual WebGL/end-of-frame lifecycle and browser visual pixels",
                "Authored paired-far geometry, full197 publication and whole-map OOM",
                "A logical active Far GameObject is an ordering witness, not proof that a far mesh covers the screen.",
                "Prefabs reject gameplay MonoBehaviours; this native active-child test proves inactive hierarchy, not an instrumented managed OnEnable trace.");
        }
    }
}
#endif
