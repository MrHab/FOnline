#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Debug = UnityEngine.Debug;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Compares actual authoritative-self visual work after the staged optimization. IO edges are fixture-owned.</summary>
    public static class RoaAuthoritativeSelfVisualComparisonProbe
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string ProbeOrigin = "file:///__roa_authoritative_self_probe__";
        const string Output = "Logs/game-quality-goal/authoritative-self-visuals/comparison.json";
        static bool _running;

        [MenuItem("Realm of Ashes/Checks/Authoritative self visual comparison")]
        public static async void Run()
        {
            Need(!_running, "Authoritative-self visual probe is already running.");
            _running = true;
            var report = new JObject { ["schema"] = "roa.authoritativeSelfVisualComparison.v1", ["phase"] = "comparison",
                ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("O"),
                ["scope"] = "Actual HandleAuthoritativeSelf, real project native bodies; isolated Edit-mode fixtures; one read-only public catalog HTTP GET, no account/socket traffic",
                ["performanceAcceptance"] = "200 unchanged real authoritative-self ACKs must produce zero appearance refresh, visual revision and notifications; timing is diagnostic." };
            Write(report);
            try
            {
                report["captureProvenance"] = CaptureProvenance(); Write(report);
                await Verify(report);
                report["status"] = "PASS_COMPARISON_BEHAVIOR_AND_UNCHANGED_VISUAL_WORK";
                Debug.Log("[AUTHORITATIVE SELF VISUALS] PASS comparison: " + report["unchanged"]);
            }
            catch (Exception error)
            {
                report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error);
            }
            finally { report["finishedUtc"] = DateTime.UtcNow.ToString("O"); Write(report); _running = false; }
        }

        static async Task Verify(JObject report)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                "Authoritative-self visual baseline requires an idle Edit-mode Editor.");
            var preserved = new Preservation();
            var catalog = new CatalogFixture();
            Scene preview = EditorSceneManager.NewPreviewScene(); GameObject host = null;
            try
            {
                await catalog.Load(report);
                host = new GameObject("AuthoritativeSelfVisualBaseline"); host.SetActive(false);
                SceneManager.MoveGameObjectToScene(host, preview);
                var bootstrap = host.AddComponent<RoaGameBootstrap>(); bootstrap.enabled = false;
                var audio = host.AddComponent<RoaAudio>(); audio.enabled = false;
                var controller = host.AddComponent<RoaPlayerController>(); controller.enabled = false;
                bootstrap.Audio = audio; bootstrap.BaseUrl = ProbeOrigin;
                Set(bootstrap, "_controller", controller);
                RoaCharacterView view = LoadBody(host, "male"); controller.View = view;
                Set(bootstrap, "_playerView", view);
                var applyMethod = typeof(RoaGameBootstrap).GetMethod("HandleAuthoritativeSelf", Instance);
                Need(applyMethod != null, "Missing production authoritative-self entry point.");
                var apply = (Action<JObject>)Delegate.CreateDelegate(typeof(Action<JObject>), bootstrap, applyMethod);
                JObject self = Self();
                apply(self); Complete(view, "initial native outfit");
                AssertOutfit(view, "leather", true);
                var skin = view.GetComponent<RoaApocalypseCharacterSkin>();
                Need(skin != null && skin.NativeAnimation, "Fixture did not bind the real native body/animation.");
                var before = Renderers(view); string payload = self.ToString();
                int notifications = 0; Action changed = () => notifications++;
                view.OnVisualChanged += changed;
                long allocStart = GC.GetAllocatedBytesForCurrentThread(); var availabilitySample = new byte[1024];
                bool allocationAvailable = GC.GetAllocatedBytesForCurrentThread() > allocStart; GC.KeepAlive(availabilitySample);
                int revision = view.VisualRevision, refresh = skin.AppearanceRefreshCount;
                allocStart = allocationAvailable ? GC.GetAllocatedBytesForCurrentThread() : 0;
                var elapsed = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) { apply(self); Need(!view.PendingEquipmentVisuals, "Unchanged ACK unexpectedly started equipment IO."); }
                elapsed.Stop();
                long allocated = allocationAvailable ? GC.GetAllocatedBytesForCurrentThread() - allocStart : 0;
                view.OnVisualChanged -= changed;
                AssertOutfit(view, "leather", true);
                Need(before.SequenceEqual(Renderers(view)), "Unchanged ACKs replaced native body/equipment renderer instances.");
                Need(self.ToString() == payload, "Authoritative visual application mutated the input ACK.");
                Need(view.VisualRevision == revision && skin.AppearanceRefreshCount == refresh && notifications == 0,
                    "200 unchanged authoritative ACKs still refreshed/notified native equipment.");
                report["unchanged"] = new JObject { ["acknowledgements"] = 200, ["sameBodyInstances"] = 1,
                    ["visualRevisionDelta"] = view.VisualRevision - revision,
                    ["appearanceRefreshDelta"] = skin.AppearanceRefreshCount - refresh,
                    ["visualNotifications"] = notifications, ["rendererInstanceCount"] = before.Length,
                    ["rendererInstancesStable"] = true, ["rendererScanCounterAvailable"] = false,
                    ["rendererScanCounterNote"] = "Production exposes no HideLegacyVisuals scan counter; notification and appearance counts are measured directly.",
                    ["allocationCounterAvailable"] = allocationAvailable,
                    ["managedBytes"] = allocationAvailable ? new JValue(allocated) : JValue.CreateNull(),
                    ["totalMilliseconds"] = elapsed.Elapsed.TotalMilliseconds,
                    ["meanMilliseconds"] = elapsed.Elapsed.TotalMilliseconds / 200,
                    ["timingIncludes"] = "Bound production delegate, synchronous native work and readiness assertion; excludes fixture creation and renderer enumeration.",
                    ["redundantVisualWorkObserved"] = view.VisualRevision != revision || skin.AppearanceRefreshCount != refresh };

                // Semantically identical decoded messages must not depend on JObject identity.
                apply((JObject)self.DeepClone()); Complete(view, "equivalent decoded ACK"); AssertOutfit(view, "leather", true);
                Need(view.VisualRevision == revision && skin.AppearanceRefreshCount == refresh, "Equivalent decoded ACK bypassed the projection guard.");
                report["equivalentDecodedAcknowledgement"] = true;
                VerifyAllNativeSlotsAndTier(apply, self, view);
                report["sixSlotsTierAndEmptyRemoval"] = true;
                VerifySynchronousReentrancy(apply, self, view);
                report["synchronousTaskPublicationAndLatestSerial"] = true;

                JObject changedGear = (JObject)self.DeepClone(); Gear(changedGear)["armor"] = "ui_metalArmor_fixture_2";
                Gear(changedGear)["helmet"] = ""; Gear(changedGear)["boots"] = ""; Gear(changedGear)["backpack"] = "";
                apply(changedGear); Complete(view, "changed and removed native gear"); AssertOutfit(view, "metalArmor", false);
                apply(self); Complete(view, "restored outfit"); AssertOutfit(view, "leather", true);
                report["changedAndRemovedEquipment"] = true;

                VerifyNativeRetry(apply, self, view);
                report["nativeFailedModelRetry"] = new JObject { ["passed"] = true,
                    ["fixture"] = "One requested outfit donor is unavailable through a scoped nonserialized palette cache; restore it and replay the identical ACK.",
                    ["savedAssetsModified"] = false, ["unknownItemRemainsRetryable"] = true,
                    ["failedNewerProjectionCannotReuseStaleAppliedTierOrEmptySlot"] = true };

                VerifyNonVisualUpdates(apply, self, controller, audio, view);
                report["audioSpecialInjuries"] = true;
                VerifyModifications(apply, self, view);
                report["physicalWeaponModificationUpdateAndRemoval"] = true;
                await VerifyPendingOffhand(apply, self, view);
                report["offhand"] = new JObject { ["sameRequestDuringPendingLoad"] = true, ["removalDuringLoad"] = true,
                    ["failureCanRetryIdenticalAck"] = true, ["pendingCounterSettles"] = true,
                    ["sameActualPendingTask"] = true, ["revisedOutfitWaitsForSamePhysicalOffhand"] = true,
                    ["latestCompletionOnlyNotifiesOnce"] = true, ["controlledNewBodyEpochCancelsPendingBinding"] = true,
                    ["fixture"] = "Actual offhand loader awaits controlled cached import tasks; no external import, grip setup or HTTP.",
                    ["successfulOffhandArtAndGripCoverage"] = "Existing Free item/offhand probes; this probe tests pending/failure/removal semantics." };

                // Same normalized gear, different real body: a future projection cache must reapply it.
                string unchangedBodyGear = Gear(self).ToString();
                DestroyBody(view);
                view = LoadBody(host, "female"); controller.View = view; Set(bootstrap, "_playerView", view);
                apply(self); Complete(view, "replacement native body"); AssertOutfit(view, "leather", true);
                Need(Gear(self).ToString() == unchangedBodyGear, "Body replacement changed desired equipment.");
                report["replacementSourceBodySameEquipment"] = true;
                report["bodyInstancesCreated"] = 2;
            }
            finally
            {
                if (host != null) {
                    foreach (var ownedView in host.GetComponentsInChildren<RoaCharacterView>(true)) DestroyInjuryMaterials(ownedView);
                    Object.DestroyImmediate(host);
                }
                EditorSceneManager.ClosePreviewScene(preview);
                catalog.Restore();
                report["catalogAndTierStateRestored"] = true;
                preserved.AssertUnchanged();
                report["userScenesQualityPreferencesPreserved"] = true;
                report["savedScenesOrAssetsWritten"] = false;
            }
        }

        // A tiered outfit must use the same catalog as gameplay. An idle Editor
        // otherwise has only fallback base IDs, so a T4 helmet has no visual alias.
        sealed class CatalogFixture
        {
            readonly IDictionary items = (IDictionary)typeof(RoaItemData).GetField("ById", Static).GetValue(null);
            readonly DictionaryEntry[] entries;
            readonly FieldInfo version = typeof(RoaItemData).GetField("<CatalogVersion>k__BackingField", Static);
            readonly object previousVersion;
            readonly List<(IList list, object[] values)> lists = new List<(IList, object[])>();
            public CatalogFixture()
            {
                var saved = new List<DictionaryEntry>();
                var cursor = items.GetEnumerator(); while (cursor.MoveNext()) saved.Add(cursor.Entry);
                entries = saved.ToArray(); previousVersion = version.GetValue(null);
                foreach (string name in new[] { "Tiers", "Professions" })
                {
                    var list = (IList)typeof(RoaTierData).GetField(name, Static).GetValue(null);
                    lists.Add((list, list.Cast<object>().ToArray()));
                }
            }
            public async Task Load(JObject report)
            {
                string text;
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                    text = await client.GetStringAsync("http://127.0.0.1:3000/api/kromka/items");
                JObject response = JObject.Parse(text);
                Need(response.Value<bool?>("ok") == true, "Actual public item catalog is unavailable.");
                Need(RoaItemData.ApplyCatalog(response["catalog"] as JObject, out string error), error);
                RoaTierData.Apply(response["tiers"] as JObject);
                Need(RoaItemData.Tier("tacticalHelmetT4") == 4 && RoaItemData.VisualId("tacticalHelmetT4") == "tacticalHelmet",
                    "The actual catalog did not provide the tested tiered helmet.");
                using var sha = SHA256.Create();
                report["catalogFixture"] = new JObject { ["source"] = "http://127.0.0.1:3000/api/kromka/items",
                    ["httpGets"] = 1, ["rows"] = (response["catalog"]?["items"] as JArray)?.Count,
                    ["responseSha256"] = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant() };
            }
            public void Restore()
            {
                items.Clear(); foreach (DictionaryEntry entry in entries) items.Add(entry.Key, entry.Value);
                version.SetValue(null, previousVersion);
                foreach (var state in lists) { state.list.Clear(); foreach (object value in state.values) state.list.Add(value); }
                Need(items.Count == entries.Length && entries.All(entry => items.Contains(entry.Key) && ReferenceEquals(items[entry.Key], entry.Value))
                    && Equals(version.GetValue(null), previousVersion) && lists.All(state => state.list.Cast<object>().SequenceEqual(state.values)),
                    "Catalog/tier fixture did not restore borrowed state.");
            }
        }

        static JObject CaptureProvenance()
        {
            var sources = new JObject();
            foreach (string path in new[] { "Assets/Scripts/Game/RoaCharacterView.cs", "Assets/Scripts/Game/RoaOffhandWeaponView.cs",
                "Assets/Scripts/Game/RoaGameBootstrap.cs", "Assets/Scripts/Game/RoaApocalypseCharacterSkin.cs",
                "Assets/Editor/RoaAuthoritativeSelfVisualComparisonProbe.cs" })
            { Need(File.Exists(path), "Missing source provenance input: " + path); sources[path] = Sha256(path); }
            var assemblies = new JArray();
            foreach (Assembly assembly in new[] { typeof(RoaCharacterView).Assembly, typeof(RoaAuthoritativeSelfVisualComparisonProbe).Assembly }.Distinct())
            {
                string location = assembly.Location; Need(!string.IsNullOrEmpty(location) && File.Exists(location), "Loaded assembly has no disk provenance.");
                assemblies.Add(new JObject { ["name"] = assembly.FullName, ["loadedModuleVersionId"] = assembly.ManifestModule.ModuleVersionId.ToString(),
                    ["path"] = location, ["diskSha256"] = Sha256(location) });
            }
            const string baseline = "Logs/game-quality-goal/authoritative-self-visuals/baseline-original.json";
            return new JObject { ["capturedUtcBeforeBehavior"] = DateTime.UtcNow.ToString("O"), ["unityVersion"] = Application.unityVersion,
                ["sourcesSha256"] = sources, ["loadedAssemblies"] = assemblies,
                ["baselineReference"] = File.Exists(baseline) ? new JObject { ["path"] = baseline, ["sha256"] = Sha256(baseline),
                    ["captureSourceHashLimitation"] = "Original baseline did not capture source/DLL hashes; later provenance is not presented as capture-time proof." } : null };
        }
        static string Sha256(string path)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }

        static void VerifyAllNativeSlotsAndTier(Action<JObject> apply, JObject self, RoaCharacterView view)
        {
            var skin = view.GetComponent<RoaApocalypseCharacterSkin>();
            JObject full = (JObject)self.DeepClone(); Gear(full)["detector"] = "ui_artifactDetectorMk1_fixture_5";
            Gear(full)["artifactBelt"] = "ui_artifactBelt2_fixture_5";
            apply(full); Complete(view, "all six native slots");
            foreach (string slot in new[] { "armor", "helmet", "boots", "backpack", "detector", "artifactBelt" })
                Need(view.HasLoadedEquipment(slot, RoaInventory.BaseId(Gear(full)[slot]?.ToString())), "Native slot not mounted: " + slot);
            Need(view.LoadedEquipmentSlotCount == 6, "Full native outfit omitted a utility slot.");
            int revision = view.VisualRevision, refresh = skin.AppearanceRefreshCount;
            apply((JObject)full.DeepClone()); Complete(view, "identical six-slot native outfit");
            Need(view.VisualRevision == revision && skin.AppearanceRefreshCount == refresh, "Six-slot equivalent ACK refreshed native equipment.");
            JObject tier = (JObject)full.DeepClone(); Gear(tier)["helmet"] = "ui_tacticalHelmetT4_fixture_6";
            apply(tier); Complete(view, "native helmet tier-only change");
            Need(view.EquippedItemId("helmet") == "tacticalHelmetT4" && view.HasLoadedEquipment("helmet", "tacticalHelmetT4"),
                "Native projection discarded a changed tier.");
            Need(view.VisualRevision > revision && skin.AppearanceRefreshCount > refresh, "Tier-only change skipped physical appearance application.");
            var helmet = (GameObject)Get(skin, "_helmet"); Color expected = RoaTierData.TierColor(4);
            Need(helmet.GetComponentsInChildren<Renderer>(true).Any(renderer => RoaTierMark.IsSprayed(renderer, out Color color)
                && Vector4.Distance(color, expected) < .001f), "Tier-only helmet change did not update its physical spray color.");
            revision = view.VisualRevision; refresh = skin.AppearanceRefreshCount;
            apply((JObject)tier.DeepClone()); Complete(view, "identical tiered outfit");
            Need(view.VisualRevision == revision && skin.AppearanceRefreshCount == refresh, "Identical tiered outfit refreshed again.");
            JObject empty = (JObject)self.DeepClone();
            foreach (string slot in new[] { "armor", "helmet", "boots", "backpack", "detector", "artifactBelt" }) Gear(empty)[slot] = "";
            apply(empty); Complete(view, "remove all six native slots");
            Need(view.LoadedEquipmentSlotCount == 0 && string.IsNullOrEmpty(view.EquippedItemId("detector"))
                && string.IsNullOrEmpty(view.EquippedItemId("artifactBelt")), "Empty native slots retained requested equipment.");
            Need(!(bool)Get(skin, "_nativeDetectorMounted") && !(bool)Get(skin, "_nativeBeltMounted"), "Empty utility slots retained mounted native parts.");
            revision = view.VisualRevision; refresh = skin.AppearanceRefreshCount;
            apply((JObject)empty.DeepClone()); Complete(view, "identical empty outfit");
            Need(view.VisualRevision == revision && skin.AppearanceRefreshCount == refresh, "Successfully applied empty outfit was not reusable.");
            apply(self); Complete(view, "six-slot fixture cleanup"); AssertOutfit(view, "leather", true);
        }

        static void VerifySynchronousReentrancy(Action<JObject> apply, JObject self, RoaCharacterView view)
        {
            JObject changed = (JObject)self.DeepClone(); Gear(changed)["armor"] = "ui_metalArmor_fixture_7";
            Task nested = null; bool entered = false;
            Action same = () => { if (!entered) { entered = true; nested = view.EquipItems(ProbeOrigin, Gear(changed)); } };
            view.OnVisualChanged += same;
            Task outer;
            try { outer = view.EquipItems(ProbeOrigin, Gear(changed)); }
            finally { view.OnVisualChanged -= same; }
            Need(entered && ReferenceEquals(outer, nested) && outer.IsCompleted && !view.PendingEquipmentVisuals,
                "Synchronous native completion did not publish one stable task before callbacks.");
            outer.GetAwaiter().GetResult();
            apply(self); Complete(view, "reentrant same-task cleanup");
            entered = false; nested = null;
            Action revised = () => { if (!entered) { entered = true; nested = view.EquipItems(ProbeOrigin, Gear(self)); } };
            view.OnVisualChanged += revised;
            try { outer = view.EquipItems(ProbeOrigin, Gear(changed)); }
            finally { view.OnVisualChanged -= revised; }
            Need(entered && outer.IsCompleted && nested != null && nested.IsCompleted && !view.PendingEquipmentVisuals,
                "Reentrant revised projection did not settle both operations.");
            outer.GetAwaiter().GetResult(); nested.GetAwaiter().GetResult(); AssertOutfit(view, "leather", true);
            int revision = view.VisualRevision;
            apply((JObject)self.DeepClone()); Complete(view, "latest reentrant state reused");
            Need(view.VisualRevision == revision, "Old synchronous completion overwrote or cleared the newer applied projection.");
        }

        static RoaCharacterView LoadBody(GameObject host, string sex)
        {
            var child = new GameObject("NativeBody_" + sex); child.transform.SetParent(host.transform, false);
            var view = child.AddComponent<RoaCharacterView>(); view.enabled = false;
            Task task = view.Load("", new JObject { ["sex"] = sex, ["hairId"] = "short_crop" });
            Need(task.IsCompleted, "Body fixture unexpectedly requested external IO."); task.GetAwaiter().GetResult();
            Need(view.Ready && view.UsesProjectPrefab && view.GetComponent<RoaApocalypseCharacterSkin>()?.NativeAnimation == true,
                "Actual project native body did not become ready synchronously: " + sex);
            return view;
        }
        static void DestroyInjuryMaterials(RoaCharacterView view)
        {
            // These are created by this fixture's actual injury update. Its runtime OnDestroy uses
            // deferred Destroy; release only these owned materials before destroying an Edit-mode body.
            var materials = (Material[])Get(view, "_injuryMaterials");
            for (int i = 0; i < materials.Length; i++) { if (materials[i] != null) Object.DestroyImmediate(materials[i]); materials[i] = null; }
        }
        static void DestroyBody(RoaCharacterView view) { DestroyInjuryMaterials(view); Object.DestroyImmediate(view.gameObject); }
        static JObject Self() => new JObject {
            ["equipmentRuntime"] = new JObject { ["weapon"] = "fists", ["offhand"] = "", ["armor"] = "ui_leather_fixture_1",
                ["helmet"] = "ui_tacticalHelmet_fixture_1", ["boots"] = "ui_assaultBoots_fixture_1", ["backpack"] = "ui_backpack_fixture_1" },
            ["weaponVisuals"] = new JObject { ["weapon"] = new JObject { ["weaponMods"] = new JObject() }, ["offhand"] = new JObject { ["weaponMods"] = new JObject() } },
            ["special"] = new JObject { ["agi"] = 5, ["per"] = 5 }, ["talentRanks"] = new JObject(), ["traits"] = new JArray(),
            ["injuries"] = new JObject(), ["foodEffects"] = new JObject { ["perception"] = 0 },
            ["artifactEffects"] = new JObject { ["hearingRangePct"] = 0, ["movementNoisePct"] = 0, ["speedPct"] = 0 }
        };
        static JObject Gear(JObject self) => (JObject)self["equipmentRuntime"];
        static void AssertOutfit(RoaCharacterView view, string armor, bool accessories)
        {
            Need(view.HasLoadedEquipment("armor", armor), "Missing requested native armor: " + armor);
            foreach (var slot in new[] { ("helmet", "tacticalHelmet"), ("boots", "assaultBoots"), ("backpack", "backpack") })
                Need(view.HasLoadedEquipment(slot.Item1, slot.Item2) == accessories, "Wrong native accessory state: " + slot.Item1);
            Need(view.LoadedEquipmentSlotCount == (accessories ? 4 : 1), "Wrong visible native slot count.");
        }
        static void Complete(RoaCharacterView view, string phase) => Need(!view.PendingEquipmentVisuals, "Unexpected pending equipment IO: " + phase);
        static Renderer[] Renderers(RoaCharacterView view) => view.GetComponentsInChildren<Renderer>(true);

        static void VerifyNativeRetry(Action<JObject> apply, JObject self, RoaCharacterView view)
        {
            RoaApocalypseModels.CharacterOutfit(false, "combatArmor");
            var palette = (RoaApocalypseModels)typeof(RoaApocalypseModels).GetProperty("Instance", Static).GetValue(null);
            var original = (Dictionary<string, RoaApocalypseModels.ArmorEntry>)Get(palette, "_armor");
            Need(original.ContainsKey("combatArmor"), "Retry fixture lost its authored outfit donor.");
            var unavailable = new Dictionary<string, RoaApocalypseModels.ArmorEntry>(original, StringComparer.Ordinal) {
                ["combatArmor"] = new RoaApocalypseModels.ArmorEntry { itemId = "combatArmor" } };
            JObject desired = (JObject)self.DeepClone(); Gear(desired)["armor"] = "ui_combatArmor_fixture_3";
            try {
                Set(palette, "_armor", unavailable); apply(desired); Complete(view, "missing native donor");
                Need(!view.HasLoadedEquipment("armor", "combatArmor") && view.GetComponent<RoaApocalypseCharacterSkin>().ActiveArmorId == null,
                    "Unavailable donor did not leave the real native loader retryable.");
            }
            finally { Set(palette, "_armor", original); }
            apply(desired); Complete(view, "retry identical requested armor"); AssertOutfit(view, "combatArmor", true);
            apply(self); Complete(view, "outfit after retry"); AssertOutfit(view, "leather", true);

            // A newer unmounted request must not make an older cached outfit
            // reusable while its tier/empty-slot projection is still different.
            JObject unknown = (JObject)self.DeepClone(); Gear(unknown)["helmet"] = "ui_tacticalHelmetT4_fixture_9";
            Gear(unknown)["detector"] = "ui_probeUnavailableDetector_fixture_9";
            apply(unknown); Complete(view, "unknown native item remains unmounted");
            Need(!view.HasLoadedEquipment("detector", "probeUnavailableDetector") && view.EquippedItemId("helmet") == "tacticalHelmetT4",
                "Unknown-item fixture did not reach the changed native projection.");
            int revision = view.VisualRevision;
            apply((JObject)unknown.DeepClone()); Complete(view, "unknown native item identical retry");
            Need(view.VisualRevision > revision, "Unknown native item was incorrectly cached as successfully mounted.");
            apply(self); Complete(view, "return to previously applied outfit after failed newer request");
            Need(string.IsNullOrEmpty(view.EquippedItemId("detector")) && view.EquippedItemId("helmet") == "tacticalHelmet",
                "Old applied cache skipped removal/tier restoration after an unmounted newer request.");
            var helmet = (GameObject)Get(view.GetComponent<RoaApocalypseCharacterSkin>(), "_helmet");
            Color expected = RoaTierData.TierColor(RoaItemData.Tier("tacticalHelmet"));
            Need(helmet.GetComponentsInChildren<Renderer>(true).Any(renderer => RoaTierMark.IsSprayed(renderer, out Color color)
                && Vector4.Distance(color, expected) < .001f), "Restored native helmet retained the failed request's physical tier spray.");
            revision = view.VisualRevision; apply((JObject)self.DeepClone()); Complete(view, "restored native outfit reusable");
            Need(view.VisualRevision == revision, "Restored successful outfit was not reusable after an unknown-item retry.");
        }
        static void VerifyNonVisualUpdates(Action<JObject> apply, JObject self, RoaPlayerController controller, RoaAudio audio, RoaCharacterView view)
        {
            JObject changed = (JObject)self.DeepClone();
            changed["special"] = new JObject { ["agi"] = 9, ["per"] = 8 };
            changed["talentRanks"] = new JObject { ["specialPer"] = 1, ["vigilance"] = 2 };
            changed["foodEffects"] = new JObject { ["perception"] = 3 };
            changed["artifactEffects"] = new JObject { ["hearingRangePct"] = 0.4f, ["movementNoisePct"] = -0.3f, ["speedPct"] = 0.1f };
            changed["injuries"] = new JObject { ["brokenLeg"] = true, ["infection"] = true };
            apply(changed); Complete(view, "nonvisual authority fields");
            Need(Mathf.Abs(audio.HearingMultiplier - 1.4f) < .0001f && Mathf.Abs((float)Get(audio, "_movementNoiseMultiplier") - .7f) < .0001f,
                "Same gear suppressed changed authoritative audio effects.");
            Need(controller.Perception == 9 && controller.Vigilance == 2 && controller.FoodPerception == 3
                && controller.HasBrokenLeg && controller.HasInfection, "Same gear suppressed SPECIAL/food/injury updates.");
            float expected = (4.35f + 9 * .13f + .12f) * .68f * .92f * 1.1f;
            Need(Mathf.Abs(controller.Speed - expected) < .0001f && (bool)Get(view, "_brokenLeg"), "Authoritative speed/injury presentation did not update.");
            apply(self); Complete(view, "nonvisual field recovery");
            Need(!controller.HasBrokenLeg && !controller.HasInfection && Mathf.Abs(audio.HearingMultiplier - 1f) < .0001f,
                "Same gear suppressed recovery of authoritative effects.");
        }
        static void VerifyModifications(Action<JObject> apply, JObject self, RoaCharacterView view)
        {
            // Mount the real authored visual directly. This bypasses only the unrelated GLB/grip IO edge;
            // both authoritative dispatch and physical modification application remain production code.
            RoaWeaponView weapon = view.HeldWeapon; Need(weapon != null, "Initial authoritative fists did not initialize the primary controller.");
            GameObject prefab = RoaApocalypseModels.Weapon("pistol"); Need(prefab != null, "Missing authored pistol visual.");
            var modelRoot = (Transform)Get(view, "_modelRoot");
            GameObject model = Object.Instantiate(prefab, modelRoot, false); model.name = "ProbeAuthoredPistol";
            Set(weapon, "<WeaponId>k__BackingField", "pistol"); Set(weapon, "<Ready>k__BackingField", true);
            Set(weapon, "_weapon", model.transform); Set(weapon, "_modVisual", model);
            Set(weapon, "_owner", modelRoot.root); Set(weapon, "_bones", Get(view, "_bones"));
            var definition = RoaWeaponModificationData.All.FirstOrDefault(mod => RoaWeaponModificationData.Compatible(mod, "pistol")
                && RoaWeaponModificationModels.Find(mod.Id)?.prefab != null);
            Need(definition != null, "No authored physical pistol modification is available.");
            Gear(self)["weapon"] = "pistol";
            JObject desired = (JObject)self.DeepClone(); desired["weaponVisuals"]["weapon"]["weaponMods"] = new JObject { [definition.Slot] = definition.Id };
            apply(desired); Complete(view, "physical mod update with unchanged equipment");
            var visual = model.GetComponent<RoaWeaponModificationVisual>();
            Need(visual != null && visual.Parts.Count > 0 && visual.Parts.Any(part => part.name.Contains(definition.Id)),
                "Unchanged equipped weapon suppressed physical modification update.");
            GameObject[] parts = visual.Parts.ToArray();
            apply((JObject)desired.DeepClone()); Complete(view, "equivalent physical mods");
            Need(parts.SequenceEqual(visual.Parts), "Identical mod snapshot rebuilt physical parts.");
            apply(self); Complete(view, "physical mod removal");
            Need(visual.Parts.Count == 0 && view.HeldWeapon == weapon && view.WeaponId == "pistol", "Mod removal reloaded/lost equipped weapon.");
            Gear(self)["weapon"] = "fists";
            apply(self); Complete(view, "primary fixture cleanup");
        }
        static async Task VerifyPendingOffhand(Action<JObject> apply, JObject self, RoaCharacterView view)
        {
            var cache = (Dictionary<string, Task<GltfImport>>)typeof(RoaItemModelCatalog).GetField("Cache", Static).GetValue(null);
            string url = ProbeOrigin + RoaItemModelCatalog.ModelPath("medkit");
            bool hadPrevious = cache.TryGetValue(url, out var previous);
            var sources = new List<TaskCompletionSource<GltfImport>>();
            TaskCompletionSource<GltfImport> Pending() { var source = new TaskCompletionSource<GltfImport>(); sources.Add(source); cache[url] = source.Task; return source; }
            JObject desired = (JObject)self.DeepClone(); Gear(desired)["offhand"] = "ui_medkit_fixture_4";
            try
            {
                var source = Pending(); apply(desired);
                Need(view.PendingEquipmentVisuals, "Offhand fixture did not reach the actual asynchronous item loader.");
                var offhand = view.HeldOffhand; int request = (int)Get(offhand, "_loadRequest");
                Task first = view.EquipItems(ProbeOrigin, Gear(desired));
                Need(!first.IsCompleted && ReferenceEquals(first, view.EquipItems(ProbeOrigin, Gear((JObject)desired.DeepClone()))),
                    "Identical pending native projection did not return the same actual completion task.");
                int revision = view.VisualRevision;
                apply((JObject)desired.DeepClone());
                Need(view.HeldOffhand == offhand && (int)Get(offhand, "_loadRequest") == request && view.PendingEquipmentVisuals,
                    "Identical ACK restarted/lost a concurrent offhand request.");
                Need(view.VisualRevision == revision, "Pending identical ACK notified before its import completed.");
                JObject revised = (JObject)desired.DeepClone(); Gear(revised)["armor"] = "ui_metalArmor_fixture_8";
                foreach (string slot in new[] { "helmet", "boots", "backpack" }) Gear(revised)[slot] = "";
                apply(revised); Task latest = view.EquipItems(ProbeOrigin, Gear(revised));
                Need(view.PendingEquipmentVisuals && !latest.IsCompleted && !ReferenceEquals(first, latest)
                    && ReferenceEquals(latest, view.EquipItems(ProbeOrigin, Gear((JObject)revised.DeepClone())))
                    && (int)Get(offhand, "_loadRequest") == request,
                    "Changed native outfit failed to await/share the still-pending physical offhand import.");
                source.SetResult(null); await Until(() => !view.PendingEquipmentVisuals);
                first.GetAwaiter().GetResult(); latest.GetAwaiter().GetResult(); AssertOutfit(view, "metalArmor", false);
                Need(view.VisualRevision == revision + 1, "A stale pending projection notified or latest completion did not apply exactly once.");
                apply(self); Complete(view, "revised pending fixture cleanup");

                source = Pending(); apply(desired); request = (int)Get(offhand, "_loadRequest");
                apply(self); Need(!view.OffhandWeaponReady, "Removing pending offhand left a ready weapon.");
                Need((int)Get(offhand, "_loadRequest") > request, "Empty offhand did not invalidate the actual pending import.");
                revision = view.VisualRevision;
                source.SetResult(null); await Until(() => !view.PendingEquipmentVisuals);
                Need(!view.OffhandWeaponReady && string.IsNullOrEmpty(view.OffhandWeaponId) && view.VisualRevision == revision,
                    "Late removed offhand survived or notified over the applied empty state.");

                source = Pending(); apply(desired); Need(view.PendingEquipmentVisuals, "Offhand retry fixture did not request its model.");
                source.SetResult(null); await Until(() => !view.PendingEquipmentVisuals);
                Need(!view.OffhandWeaponReady, "A failed offhand import was marked ready.");
                request = (int)Get(offhand, "_loadRequest");
                source = Pending(); apply(desired);
                Need(view.PendingEquipmentVisuals && (int)Get(view.HeldOffhand, "_loadRequest") > request,
                    "Identical desired offhand did not retry its failed model load.");
                apply(self); source.SetResult(null); await Until(() => !view.PendingEquipmentVisuals);
                Need(!view.OffhandWeaponReady, "Offhand reappeared after retry removal.");

                // Keep the real body/root but advance its request epoch: this controlled
                // fixture isolates epoch invalidation from the separate actual body replacement.
                source = Pending(); apply(desired); first = view.EquipItems(ProbeOrigin, Gear(desired));
                request = (int)Get(offhand, "_loadRequest");
                Set(view, "_loadRequest", (int)Get(view, "_loadRequest") + 1);
                apply((JObject)desired.DeepClone()); latest = view.EquipItems(ProbeOrigin, Gear(desired));
                Need(view.PendingEquipmentVisuals && !ReferenceEquals(first, latest) && !latest.IsCompleted
                    && (int)Get(offhand, "_loadRequest") > request,
                    "A changed body request epoch reused a pending offhand binding from the previous epoch.");
                apply(self); revision = view.VisualRevision;
                source.SetResult(null); await Until(() => !view.PendingEquipmentVisuals);
                first.GetAwaiter().GetResult(); latest.GetAwaiter().GetResult();
                Need(!view.OffhandWeaponReady && string.IsNullOrEmpty(view.OffhandWeaponId) && view.VisualRevision == revision,
                    "A stale body-epoch offhand completion changed the current empty projection.");
            }
            finally
            {
                try { foreach (var source in sources) source.TrySetResult(null); await Until(() => !view.PendingEquipmentVisuals); }
                finally { if (hadPrevious) cache[url] = previous; else cache.Remove(url); }
            }
        }
        static async Task Until(Func<bool> condition)
        {
            var timer = Stopwatch.StartNew();
            while (!condition()) { Need(timer.Elapsed.TotalSeconds < 5, "Controlled offhand completion did not settle."); await Task.Delay(10); }
        }
        static object Get(object owner, string field) => owner.GetType().GetField(field, Instance)?.GetValue(owner)
            ?? throw new InvalidOperationException("Missing/non-null fixture field: " + owner.GetType().Name + "." + field);
        static void Set(object owner, string field, object value)
        {
            FieldInfo target = owner.GetType().GetField(field, Instance); Need(target != null, "Missing fixture field: " + field); target.SetValue(owner, value);
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static void Write(JObject report) { Directory.CreateDirectory(Path.GetDirectoryName(Output)); File.WriteAllText(Output, report.ToString() + "\n"); }

        sealed class Preservation
        {
            readonly int _quality = QualitySettings.GetQualityLevel();
            readonly UnityEngine.Rendering.RenderPipelineAsset _pipeline = QualitySettings.renderPipeline;
            readonly UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset _activePipeline =
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            readonly float? _renderScale = (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)?.renderScale;
            readonly float _volume = AudioListener.volume;
            readonly RoaAudio _audio = RoaAudio.Active;
            readonly RoaGameBootstrap _bootstrap = RoaGameBootstrap.Active;
            readonly Scene _active = SceneManager.GetActiveScene();
            readonly Dictionary<Scene, bool> _dirty = Enumerable.Range(0, SceneManager.sceneCount)
                .ToDictionary(index => SceneManager.GetSceneAt(index), index => SceneManager.GetSceneAt(index).isDirty);
            readonly Dictionary<string, string> _preferences = Preferences();
            static Dictionary<string, string> Preferences() => new Dictionary<string, string> {
                ["roa.graphicsQuality"] = PlayerPrefs.HasKey("roa.graphicsQuality") ? PlayerPrefs.GetInt("roa.graphicsQuality").ToString() : "<missing>",
                ["roa.audio.master.v1"] = PlayerPrefs.HasKey("roa.audio.master.v1") ? PlayerPrefs.GetFloat("roa.audio.master.v1").ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "<missing>" };
            public void AssertUnchanged()
            {
                Need(QualitySettings.GetQualityLevel() == _quality && QualitySettings.renderPipeline == _pipeline && AudioListener.volume == _volume,
                    "Probe changed quality/pipeline/audio settings.");
                Need((UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset) == _activePipeline
                    && _activePipeline?.renderScale == _renderScale, "Probe changed the active render pipeline/render scale.");
                Need(RoaAudio.Active == _audio && RoaGameBootstrap.Active == _bootstrap && SceneManager.GetActiveScene() == _active,
                    "Probe replaced active user services/scene.");
                Need(SceneManager.sceneCount == _dirty.Count, "Probe left a scene open.");
                for (int i = 0; i < SceneManager.sceneCount; i++) { Scene scene = SceneManager.GetSceneAt(i);
                    Need(_dirty.TryGetValue(scene, out bool wasDirty) && scene.isDirty == wasDirty, "Probe changed a user scene's dirty state."); }
                Need(_preferences.OrderBy(pair => pair.Key).SequenceEqual(Preferences().OrderBy(pair => pair.Key)), "Probe changed preferences.");
            }
        }
    }
}
#endif
