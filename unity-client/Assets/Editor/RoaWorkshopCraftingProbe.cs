#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exercises real interaction registration in an owned preview scene, allowing dirty user scenes.</summary>
    public static class RoaWorkshopCraftingProbe
    {
        const string Folder = "Library/WorkshopCraftingProbe";
        static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        [MenuItem("Realm of Ashes/Checks/Workshop crafting through NPC only")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
            Directory.CreateDirectory(Folder);
            var report = new JObject { ["status"] = "RUNNING", ["mode"] = "edit-mode-owned-preview-not-live-client" };
            var before = EditorSceneManager.GetSceneManagerSetup().Select(s => s.path).ToArray();
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            try
            {
                Require(RoaItemData.ApplyCatalog(JObject.Parse(File.ReadAllText(Folder + "/items.json")), out string itemError), itemError);
                Require(RoaCraftingData.ApplyCatalog(JObject.Parse(File.ReadAllText(Folder + "/recipes.json")), out string recipeError), recipeError);
                var location = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Folder + "/location.json"));
                root = new GameObject("WorkshopCraftingOwnedProbe") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(root, preview);
                var interaction = root.AddComponent<RoaInteraction>();
                interaction.SetLocation(location);
                var targets = (ICollection)typeof(RoaInteraction).GetField("_staticTargets", PrivateInstance).GetValue(interaction);
                Require(targets.Count == 0, "Neither shells nor runtime NPC authoring rows may register a static crafting target");
                var open = typeof(RoaInteraction).GetMethod("TryOpenMasterStation", PrivateInstance);
                var results = new JArray();
                foreach (var master in location.Objects.Where(e => e.Entity?.Value<string>("service") == "stationMaster"))
                {
                    var actor = new JObject { ["id"] = "live_" + master.Id, ["name"] = master.Name,
                        ["service"] = "stationMaster", ["stationObjectId"] = master.Entity.Value<string>("stationObjectId") };
                    Require((bool)open.Invoke(interaction, new object[] { actor }), "Master did not open crafting: " + master.Id);
                    string station = master.Entity["craftingStations"][0].ToString();
                    Require(interaction.CraftingOpen && interaction.CraftingStation == station, "Wrong profession opened for " + master.Id);
                    var active = (JObject)typeof(RoaInteraction).GetField("_active", PrivateInstance).GetValue(interaction);
                    Require(active.Value<string>("craftingNpcId") == actor.Value<string>("id"), "Live NPC identity was not retained for the server request");
                    Require(active.Value<string>("plotId") == master.Entity.Value<string>("plotId"), "Plot fee binding lost");
                    int recipes = RoaCraftingData.Recipes.Count(r => r.Station == interaction.CraftingStation);
                    Require(recipes > 0, "Master has no recipes");
                    results.Add(new JObject { ["master"] = master.Id, ["station"] = station, ["allProfessionRecipes"] = recipes });
                    interaction.CraftingClose();
                    actor["dead"] = true;
                    Require(!(bool)open.Invoke(interaction, new object[] { actor }), "Dead master opens crafting");
                }
                Require(results.Count == 6, "Expected all six professions");
                var removed = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Folder + "/location.json"));
                removed.Objects.Clear();
                interaction.RefreshPlotBuildings(removed);
                Require(!(bool)open.Invoke(interaction, new object[] { new JObject { ["id"] = "old", ["service"] = "stationMaster", ["stationObjectId"] = "station_plot_0" } }), "Demolished workshop retains a recipe binding");
                report["status"] = "PASS"; report["professions"] = results; report["staticCraftTargets"] = targets.Count;
                report["removedMasterRejected"] = true;
                Debug.Log("[WORKSHOP NPC CRAFTING] PASS: six professions, all recipes on their masters, zero decorative static targets");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(preview);
                report["openScenePathsUnchanged"] = before.SequenceEqual(EditorSceneManager.GetSceneManagerSetup().Select(s => s.path));
                File.WriteAllText(Folder + "/result.json", report.ToString());
            }
        }
    }
}
#endif
