#if UNITY_EDITOR
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.Editor
{
    public static class RoaQuickbarProbe
    {
        [MenuItem("Realm of Ashes/Probe/Quickbar Contract")]
        public static void Run()
        {
            CheckLayout(1920, 1080);
            CheckLayout(896, 414);
            if (RoaInventory.BaseId("ui_pistol_a1_b2") != "pistol")
                throw new System.Exception("Runtime item id was not reduced to its base id.");
            if (RoaInventory.BaseId("ammo9") != "ammo9")
                throw new System.Exception("Stack item id changed unexpectedly.");
            if (RoaQuickbar.RadialSelection(new Vector2(0f, -100f), 8) != 0
                || RoaQuickbar.RadialSelection(new Vector2(100f, 0f), 8) != 2
                || RoaQuickbar.RadialSelection(new Vector2(0f, 100f), 8) != 4
                || RoaQuickbar.RadialSelection(new Vector2(-100f, 0f), 8) != 6
                || RoaQuickbar.RadialSelection(new Vector2(2f, 2f), 8) != -1)
                throw new System.Exception("Desktop radial selection differs from the browser contract.");
            Vector2 clamped = RoaQuickbar.ClampRadialCenter(Vector2.zero, 896, 414);
            if (clamped.x <= 0f || clamped.y <= 0f)
                throw new System.Exception("Desktop radial center was not clamped into the viewport.");
            CheckArtifactInstance();
            CheckArtifactCooldownAndAim();
            CheckLoadRace();
            CheckWorldInputWindows();
            Debug.Log("[ROA PROBE] Quickbar contract OK: six slots, artifact instance, radial and landscape bounds.");
        }

        private static void CheckWorldInputWindows()
        {
            var owner = new GameObject("QuickbarWindowProbe");
            owner.SetActive(false);
            var active = typeof(RoaGameBootstrap).GetProperty(nameof(RoaGameBootstrap.Active));
            var previous = RoaGameBootstrap.Active;
            try
            {
                var game = owner.AddComponent<RoaGameBootstrap>();
                active.SetValue(null, game);
                game.MapWindow = owner.AddComponent<RoaMapWindowCanvas>();
                game.Quickbar = owner.AddComponent<RoaQuickbar>();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance;
                var panelOpen = typeof(RoaQuickbar).GetMethod("AnyPanelOpen", flags);
                bool ShortcutsBlocked() => (bool)panelOpen.Invoke(game.Quickbar, null);
                game.MapWindow.Open();
                if (!ShortcutsBlocked())
                    throw new System.Exception("Local map lets quick-slot input through.");
                game.MapWindow.Close();
                if (ShortcutsBlocked())
                    throw new System.Exception("Closing the local map did not restore quick-slot input.");
                typeof(RoaQuickbar).GetField("_radialOpen", flags).SetValue(game.Quickbar, true);
                if (!RoaGameBootstrap.BlocksWorldHud || ShortcutsBlocked())
                    throw new System.Exception("The quick-slot wheel must block world actions and still accept its own selection.");
            }
            finally
            {
                active.SetValue(null, previous);
                Object.DestroyImmediate(owner);
            }
        }

        private static void CheckLoadRace()
        {
            var owner = new GameObject("QuickbarLoadRaceProbe"); owner.SetActive(false);
            try
            {
                var quickbar = owner.AddComponent<RoaQuickbar>();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                string[] slots = (string[])typeof(RoaQuickbar).GetField("_slots", flags).GetValue(quickbar);
                bool[] edited = (bool[])typeof(RoaQuickbar).GetField("_editedDuringLoad", flags).GetValue(quickbar);
                slots[0] = "new_artifact_instance"; edited[0] = true;
                slots[1] = string.Empty; edited[1] = true;
                typeof(RoaQuickbar).GetMethod("MergeLoadedSlots", flags).Invoke(quickbar,
                    new object[] { new JArray("old_instance", "cleared_instance", "preserved_instance") });
                if (slots[0] != "new_artifact_instance" || slots[1] != string.Empty || slots[2] != "preserved_instance")
                    throw new System.Exception("Late initial load lost a local assignment/clear or an untouched saved slot.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void CheckArtifactCooldownAndAim()
        {
            var owner = new GameObject("ArtifactCooldownAndAimProbe"); owner.SetActive(false);
            try
            {
                var inventory = owner.AddComponent<RoaInventory>();
                var socket = owner.AddComponent<RealmOfAshes.Net.RoaSocketClient>(); inventory.Socket = socket;
                var quickbar = owner.AddComponent<RoaQuickbar>();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(RoaQuickbar).GetField("_inventory", flags).SetValue(quickbar, inventory);
                ((string[])typeof(RoaQuickbar).GetField("_slots", flags).GetValue(quickbar))[0] = "spring";
                typeof(RealmOfAshes.Net.RoaSocketClient).GetField("<Phase>k__BackingField", flags).SetValue(socket,
                    RealmOfAshes.Net.RoaSocketClient.ConnectionPhase.Joined);
                var state = JObject.Parse(@"{'artifactRecords':[{'id':'spring','typeId':'spring','itemId':'artifactSpring',
                    'stabilized':true,'activeAbility':{'name':'Скачок'}}], 'artifactSlots':['spring'],
                    'artifactRuntime':{'serverTime':100000,'activeGlobalUntil':102000,'activeCooldowns':{'spring':160000}}}");
                var apply = typeof(RoaInventory).GetMethod("ApplySelf", flags);
                double started = Time.realtimeSinceStartupAsDouble;
                apply.Invoke(inventory, new object[] { state });
                float remaining = inventory.ArtifactCooldownSeconds("spring");
                double elapsed = Time.realtimeSinceStartupAsDouble - started;
                if (!inventory.IsQuickAssignable("spring") || quickbar.IsSlotAvailable(0)
                    || remaining <= 0f || remaining > 60.01f || remaining < 60d - elapsed - .01d
                    || inventory.BeginArtifactAbility(inventory.ArtifactRecord("spring")))
                    throw new System.Exception("Server-clock cooldown did not disable use while preserving assignment.");
                // Advance the local monotonic elapsed time, without changing system time.
                typeof(RoaInventory).GetField("_artifactClockReceivedAt", flags).SetValue(inventory, Time.realtimeSinceStartupAsDouble - 61d);
                if (!quickbar.IsSlotAvailable(0) || !inventory.BeginArtifactAbility(inventory.ArtifactRecord("spring")) || !inventory.IsArtifactAiming)
                    throw new System.Exception("Expired cooldown did not restore targeted activation.");
                JObject staleRecord = inventory.ArtifactRecord("spring");
                state["artifactSlots"] = new JArray(); apply.Invoke(inventory, new object[] { state });
                if (inventory.IsArtifactAiming || inventory.BeginArtifactAbility(staleRecord) || quickbar.SlotItemId(0) != "artifactSpring")
                    throw new System.Exception("Removing an artifact failed to cancel aim or lost its shortcut.");
                state["artifactSlots"] = new JArray("spring"); state["artifactRuntime"] = new JObject();
                state["artifactRecords"][0]["hot"] = true; apply.Invoke(inventory, new object[] { state });
                if (inventory.BeginArtifactAbility(staleRecord)) throw new System.Exception("Stale menu activated a now-hot artifact.");
                state["artifactRecords"][0]["hot"] = false;
                state["artifactRuntime"] = JObject.Parse("{'serverTime':100000,'activeGlobalUntil':102000,'activeCooldowns':{}}");
                apply.Invoke(inventory, new object[] { state });
                if (quickbar.IsSlotAvailable(0) || inventory.ArtifactCooldownSeconds("spring") < 1.8f)
                    throw new System.Exception("A different artifact's shared cooldown was ignored.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void CheckArtifactInstance()
        {
            var owner = new GameObject("QuickbarArtifactProbe");
            try
            {
                var inventory = owner.AddComponent<RoaInventory>();
                var quickbar = owner.AddComponent<RoaQuickbar>();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic;
                typeof(RoaInventory).GetField("_self", flags).SetValue(inventory, JObject.Parse(@"{
                    'artifactRecords':[{'id':'art_spring_1','itemId':'artifactSpring','displayName':'Пружина',
                      'tierShort':'Т5','stabilized':true,'hot':false,'activeAbility':{'name':'Прыжок'}}],
                    'artifactSlots':['art_spring_1']}"));
                typeof(RoaQuickbar).GetField("_inventory", flags).SetValue(quickbar, inventory);
                ((string[])typeof(RoaQuickbar).GetField("_slots", flags).GetValue(quickbar))[0] = "art_spring_1";
                if (!inventory.IsQuickAssignable("art_spring_1") || !quickbar.IsSlotAvailable(0)
                    || quickbar.SlotItemId(0) != "artifactSpring"
                    || !quickbar.SlotName(0).Contains("Т5"))
                    throw new System.Exception("Equipped artifact instance was not available with its art/name.");
                ((JObject)typeof(RoaInventory).GetField("_self", flags).GetValue(inventory))["artifactSlots"] = new JArray();
                if (quickbar.IsSlotAvailable(0) || quickbar.SlotItemId(0) != "artifactSpring")
                    throw new System.Exception("Unequipped artifact shortcut did not stay assigned and disabled.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void CheckLayout(int width, int height)
        {
            Rect rect = RoaQuickbar.BarRect(width, height);
            if (rect.x < 304f || rect.xMax > width - 11f || rect.y < 0f || rect.yMax > height)
                throw new System.Exception("Quickbar is outside " + width + "x" + height + ": " + rect);
            if (rect.width < 570f && width >= 896)
                throw new System.Exception("Quickbar slots are too narrow at " + width + "x" + height + ".");
        }
    }
}
#endif
