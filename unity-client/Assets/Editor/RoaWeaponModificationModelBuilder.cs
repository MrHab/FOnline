#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWeaponModificationModelBuilder
    {
        [MenuItem("Realm of Ashes/PolygonApocalypse/Rebuild weapon modification models")]
        public static void Build()
        {
            JObject catalog = JObject.Parse(File.ReadAllText(Path.GetFullPath(
                "../data/generated/kromka/weapon-modifications.json")));
            var parts = new List<RoaWeaponModificationModels.Part>();
            foreach (JObject row in catalog["modifications"])
            {
                JObject visual = (JObject)row["visual"];
                string assetPath = visual["prefab"].ToString();
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                string node = visual["nodePath"].ToString();
                if (prefab == null || (node != "" && prefab.transform.Find(node) == null))
                    throw new InvalidOperationException("Weapon modification model unavailable: " + assetPath + "/" + node);
                parts.Add(new RoaWeaponModificationModels.Part { id = row["id"].ToString(), prefab = prefab, nodePath = node });
            }
            const string output = "Assets/Resources/RealmOfAshes/WeaponModificationModels.asset";
            var models = AssetDatabase.LoadAssetAtPath<RoaWeaponModificationModels>(output);
            if (models == null)
            {
                models = ScriptableObject.CreateInstance<RoaWeaponModificationModels>();
                AssetDatabase.CreateAsset(models, output);
            }
            models.parts = parts.ToArray();
            EditorUtility.SetDirty(models);
            AssetDatabase.SaveAssets();
            Debug.Log("[ROA WEAPON MODS] Runtime part catalog: " + parts.Count);
        }
    }
}
#endif
