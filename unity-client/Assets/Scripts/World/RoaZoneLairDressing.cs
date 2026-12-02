using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Existing PolygonApocalypse models placed around server-owned A-Life lairs.</summary>
    public static class RoaZoneLairDressing
    {
        private static readonly HashSet<string> Species = new HashSet<string>(StringComparer.Ordinal)
        {
            "raider_band", "gari_pack", "dustling_brood", "listener_pack", "rykhlyak_herd",
            "mourner_flock", "fold_cluster", "burned_drifters", "lantern_herd"
        };

        public static int ThemeCount => Species.Count;
        public static bool HasTheme(string speciesId) => speciesId != null && Species.Contains(speciesId);

        internal static GameObject BuildSite(Transform parent,string id,string species,float x,float z,float yaw)
        {
            var group=new GameObject("Lair_"+species+"_"+id);group.transform.SetParent(parent,false);
            group.transform.localPosition=RoaCoords.ToUnity(x,z);group.transform.localRotation=Quaternion.Euler(0,yaw,0);
            if(!RoaLairModels.Build(species,id,group.transform))Dress(species,group.transform,RoaLairPropCatalog.Instance);
            group.AddComponent<RoaLairSiteState>().Initialize(id,species,x,z,yaw);return group;
        }

        public static int Build(LocationDefinition definition, Transform parent)
        {
            JArray lairs = definition?.AlifeLairs ?? definition?.Zone?["lairs"] as JArray;
            if (lairs == null || parent == null) return 0;
            RoaLairPropCatalog catalog = RoaLairPropCatalog.Instance;
            if (catalog == null)
            {
                Debug.LogError("[ROA] PolygonApocalypse lair prefab references are missing.");
                return 0;
            }
            var root = new GameObject("LairDressing");
            root.transform.SetParent(parent, false);
            int built = 0;
            foreach (JToken token in lairs)
            {
                if (!(token is JObject row)) continue;
                string speciesId = row["speciesId"]?.ToString() ?? string.Empty;
                if (!Species.Contains(speciesId)) continue;
                int tx = row["tx"]?.Value<int>() ?? -1;
                int tz = row["tz"]?.Value<int>() ?? -1;
                if (tx < 0 || tx >= definition.TileWidth || tz < 0 || tz >= definition.TileDepth) continue;
                float x = (tx - definition.TileWidth / 2f + 0.5f) * definition.TileStep;
                float z = (tz - definition.TileDepth / 2f + 0.5f) * definition.TileStep;
                string anchorId = row["id"]?.ToString() ?? built.ToString();
                BuildSite(root.transform,anchorId,speciesId,x,z,row["yawDegrees"]?.Value<float>() ?? StableYaw(anchorId));
                built++;
            }
            return built;
        }

        private static float StableYaw(string id)
        {
            return RoaLairModels.Yaw(id);
        }

        private static void Dress(string id, Transform root, RoaLairPropCatalog kit)
        {
            // The tier-one layout is the baseline for these four species until
            // higher-tier variants are authored from zone.difficulty.
            if (DressTierOne(id, root, kit)) return;
            switch (id)
            {
                case "listener_pack":
                    Place(kit, root, "SM_Prop_Roof_Satellite_Dish_01", -2.6f, 0.6f, 40f);
                    Place(kit, root, "SM_Prop_Roof_Satellite_Dish_01", 2.6f, 0.6f, -40f);
                    Place(kit, root, "SM_Prop_Loud_Speaker_01", 0f, 1.9f, 180f);
                    Place(kit, root, "SM_Prop_Wire_01", 0f, -2f);
                    Place(kit, root, "SM_Prop_Bear_Trap_01", -2.2f, -3.3f);
                    Place(kit, root, "SM_Prop_Bear_Trap_01", 2.2f, -3.3f);
                    break;
                case "rykhlyak_herd":
                    Place(kit, root, "SM_Env_DirtPile_01", 0f, 0f, 22f);
                    Place(kit, root, "SM_Env_DirtPile_01", -3.2f, 1.6f, 65f);
                    Place(kit, root, "SM_Env_DirtPile_02", 2.7f, 2.4f, -35f);
                    Place(kit, root, "SM_Env_DirtPile_02", -1.3f, -2.4f, 110f);
                    Place(kit, root, "SM_Env_Rubble_Pebbles_01", 2.9f, -2.6f);
                    Place(kit, root, "SM_Env_Rock_01", -3.8f, -2.9f);
                    break;
                case "mourner_flock":
                    // Natural roots and flood-carried timber keep their authored size.
                    foreach (JObject prop in RoaMournerLairState.Layout["props"])
                        Place(kit, root, prop["key"].Value<string>(), prop["x"].Value<float>(),
                            prop["z"].Value<float>(), prop["yaw"].Value<float>(), prop["height"].Value<float>(),
                            prop["pitch"]?.Value<float>() ?? 0);
                    break;
                case "fold_cluster":
                    Place(kit, root, "SM_Prop_BodyBag_Pile_01", 0f, 1.5f);
                    Place(kit, root, "SM_Prop_Bed_Gurney_BodySheet_01", -2.1f, -1.1f, 40f);
                    Place(kit, root, "SM_Prop_BodyBag_Pile_01", 2.2f, -1.3f, -35f);
                    Place(kit, root, "SM_Prop_Medical_Container_Broken_01", -2.6f, -3.1f);
                    Place(kit, root, "SM_Prop_Chemical_02", 2.8f, -3.2f);
                    break;
                case "burned_drifters":
                    Place(kit, root, "SM_Prop_Tent_Dome_Damaged_01", 1.9f, 2.2f, -25f);
                    Place(kit, root, "SM_Prop_BurnPile_01", -1.6f, 0.4f);
                    Place(kit, root, "SM_Prop_BurnPile_Books_01", -2.7f, -2.2f, 40f);
                    Place(kit, root, "SM_Prop_Luggage_Open_01", 2.9f, -2.1f);
                    Place(kit, root, "SM_Prop_Sleeping_Bag_01", 0.2f, -2.9f, 95f);
                    Place(kit, root, "SM_Prop_BloodSplat_01", -0.5f, 2.6f);
                    break;
            }
        }

        private static bool DressTierOne(string id, Transform root, RoaLairPropCatalog kit)
        {
            switch (id)
            {
                case "raider_band":
                    Place(kit, root, "SM_Prop_Tent_Dome_01", -3.4f, 2f, 28f);
                    Place(kit, root, "SM_Prop_Tent_Dome_01", 3.4f, 2f, -28f);
                    Place(kit, root, "SM_Prop_Barricade_01", -3.3f, -2.9f);
                    Place(kit, root, "SM_Prop_Barricade_02", -1.8f, -2.9f);
                    Place(kit, root, "SM_Prop_Barricade_01", 1.8f, -2.9f);
                    Place(kit, root, "SM_Prop_Barricade_02", 3.3f, -2.9f);
                    Place(kit, root, "SM_Prop_Barricade_01", -4.7f, -0.6f, 90f);
                    Place(kit, root, "SM_Prop_Barricade_02", 4.7f, -0.6f, 90f);
                    Place(kit, root, "SM_Prop_Barricade_Corrugated_01", -4.9f, 1.3f, 90f);
                    Place(kit, root, "SM_Prop_Barricade_Corrugated_01", 4.9f, 1.3f, 90f);
                    Place(kit, root, "SM_Prop_Sandbag_Wall_01", -1.9f, 4.5f);
                    Place(kit, root, "SM_Prop_Sandbag_Wall_01", 1.9f, 4.5f);
                    Place(kit, root, "SM_Prop_FirePit_01", 0f, 0f);
                    AddLight(Place(kit, root, "FX_Fire_01", 0f, 0f),
                        new Color(1f, 0.46f, 0.18f), 1.5f, 6f);
                    Place(kit, root, "SM_Prop_Camp_Chair_01", -1.7f, 0.1f, 85f);
                    Place(kit, root, "SM_Prop_Sleeping_Bag_01", 2.6f, 1.8f, 25f);
                    Place(kit, root, "SM_Prop_SupplyPile_01", -2.7f, 3.9f);
                    Place(kit, root, "SM_Prop_Ammo_Box_Open_01", 2.6f, 0.3f, -20f);
                    Place(kit, root, "SM_Prop_Flag_Straight_01", 4.2f, 3.1f);
                    Place(kit, root, "SM_Prop_Bandit_Skull_01", -1.9f, -2.5f);
                    Place(kit, root, "SM_Prop_DeadBody_Spiked_Male_01", -3.6f, -3.4f, 45f);
                    Place(kit, root, "SM_Prop_Luggage_Open_01", 3.5f, -2.1f, -25f);
                    return true;
                case "gari_pack":
                    Place(kit, root, "SM_Env_Rock_01", -1.2f, 0.9f, 45f);
                    Place(kit, root, "SM_Env_Rock_01", 1.2f, 0.9f, -35f);
                    Place(kit, root, "SM_Env_Rock_01", 0f, 2.5f, 85f);
                    Place(kit, root, "SM_Env_DirtPile_01", -1.5f, 1.5f, 65f);
                    Place(kit, root, "SM_Env_DirtPile_02", 1.5f, 1.5f, -55f);
                    Place(kit, root, "SM_Env_DirtPile_01", -1.5f, -0.2f, 25f);
                    Place(kit, root, "SM_Env_DirtPile_02", 1.5f, -0.2f, -25f);
                    Place(kit, root, "SM_Prop_Skull_01", -0.8f, -0.5f);
                    Place(kit, root, "SM_Prop_BloodPool_01", 0.4f, -1f, 25f);
                    Place(kit, root, "SM_Prop_BloodSplat_01", 0.6f, -1.5f, -20f);
                    Place(kit, root, "SM_Prop_DeadBody_Laying_Male_01", 0.9f, -1.8f, 36f);
                    PlaceRemains(root, "kromkaGari", -2.6f, -0.55f, 40f, -0.18f, 78f);
                    return true;
                case "dustling_brood":
                    Place(kit, root, "SM_Prop_Vents_Exhaust_01", 0f, 0.8f);
                    Place(kit, root, "SM_Env_DirtPile_02", -1.1f, 0.9f, 40f);
                    Place(kit, root, "SM_Env_DirtPile_02", 1.1f, 0.9f, -55f);
                    Place(kit, root, "SM_Env_DirtPile_01", 0f, -1.3f, 150f);
                    Place(kit, root, "SM_Env_DirtPile_01", -1.2f, -0.6f, 25f);
                    Place(kit, root, "SM_Env_DirtPile_01", 1.2f, -0.6f, -25f);
                    Place(kit, root, "SM_Prop_CarBattery_01", 1.7f, -1.8f);
                    EmphasizeSwarm(Place(kit, root, "FX_Flies_01", -1f, 0.3f, 0f, 1.2f));
                    EmphasizeSwarm(Place(kit, root, "FX_Flies_01", 0f, -0.6f, 0f, 1.2f));
                    EmphasizeSwarm(Place(kit, root, "FX_Flies_01", 1f, 0.3f, 0f, 1.2f));
                    PlaceRemains(root, "kromkaDustling", 0f, -0.3f, 155f, -0.2f);
                    return true;
                case "lantern_herd":
                    Place(kit, root, "SM_Env_GrassBlob_11", -2.7f, 1.4f);
                    Place(kit, root, "SM_Env_GrassBlob_11", 2.7f, 1.4f, 60f);
                    Place(kit, root, "SM_Env_Bushes_02", -3f, -1.6f);
                    Place(kit, root, "SM_Env_Overgrowth_05", 3f, -1.6f, -35f);
                    Place(kit, root, "SM_Env_Grass_Tuft_01", -1.4f, -1.5f);
                    Place(kit, root, "SM_Env_Grass_Tuft_02", 1.4f, -1.5f);
                    AddLight(Place(kit, root, "SM_Env_Flowers_Large_01", -1.5f, 0.2f),
                        new Color(0.20f, 0.62f, 1f), 0.28f, 2.5f);
                    AddLight(Place(kit, root, "SM_Env_Flowers_Large_02", 1.6f, 0.4f),
                        new Color(0.20f, 0.62f, 1f), 0.28f, 2.5f);
                    AddLight(Place(kit, root, "SM_Env_Flowers_Large_01", 0f, -1.8f, 35f),
                        new Color(0.20f, 0.62f, 1f), 0.28f, 2.5f);
                    PlaceRemains(root, "kromkaLantern", -1.5f, -0.5f, 115f);
                    PlaceRemains(root, "kromkaLantern", 1.5f, -0.5f, 245f, 0f, 0f, true);
                    return true;
                default:
                    return false;
            }
        }

        private static void PlaceRemains(Transform parent, string modelKey,
            float x, float z, float yaw, float height = 0f, float roll = 0f,
            bool showBody = false)
        {
            var visual = new GameObject("LairRemains_" + modelKey);
            visual.transform.SetParent(parent, false);
            visual.transform.localPosition = new Vector3(x, height, z);
            AlignToTerrain(visual.transform, parent);
            visual.transform.localRotation = Quaternion.Euler(0f, yaw, roll);
            visual.AddComponent<RoaLairCreatureRemains>().Initialize(modelKey, showBody);
        }

        private static GameObject Place(RoaLairPropCatalog kit, Transform parent, string key,
            float x, float z, float yaw = 0f, float height = 0f, float pitch = 0f)
        {
            GameObject prefab = kit.Find(key);
            if (prefab == null)
            {
                Debug.LogError("[ROA] Missing PolygonApocalypse lair model: " + key);
                return null;
            }
            GameObject visual = UnityEngine.Object.Instantiate(prefab, parent);
            visual.name = "LairProp_" + key;
            visual.transform.localPosition = new Vector3(x, height, z);
            AlignToTerrain(visual.transform, parent);
            visual.transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
            foreach (Collider collider in visual.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            return visual;
        }

        private static void AlignToTerrain(Transform visual, Transform parent)
        {
            Vector3 world = visual.position;
            visual.position += Vector3.up *
                (RoaZoneReliefProjection.GroundHeightAt(world.x, world.z)
                    - RoaZoneReliefProjection.GroundHeightAt(parent.position.x, parent.position.z));
        }

        private static void AddLight(GameObject visual, Color color, float intensity, float range)
        {
            if (visual == null) return;
            Light light = visual.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = LightShadows.None;
        }

        private static void EmphasizeSwarm(GameObject visual)
        {
            if (visual == null) return;
            foreach (ParticleSystem particles in visual.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule main = particles.main;
                main.startSizeMultiplier *= 1.6f;
            }
        }
    }

    /// <summary>Atomically follows a server-authored relocation at the next refill.</summary>
    public sealed class RoaLairSiteState : MonoBehaviour
    {
        static readonly HashSet<RoaLairSiteState> Instances=new HashSet<RoaLairSiteState>();
        string _id,_species;float _x,_z,_yaw;
        readonly List<GameObject> _hidden=new List<GameObject>();
        public int ClearedDecorations=>_hidden.Count;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]static void Reset()=>Instances.Clear();
        void OnEnable()=>Instances.Add(this);
        void OnDisable(){Instances.Remove(this);foreach(var prop in _hidden)if(prop!=null)prop.SetActive(true);_hidden.Clear();}
        public void Initialize(string id,string species,float x,float z,float yaw)
        {
            _id=id;_species=species;_x=x;_z=z;_yaw=yaw;
            JObject model=RoaLairModels.Find(species);float radius=7;
            if(model!=null){var min=(JArray)model["bounds"]["min"];var max=(JArray)model["bounds"]["max"];radius=Mathf.Sqrt(Mathf.Pow(Mathf.Max(Mathf.Abs(min[0].Value<float>()),Mathf.Abs(max[0].Value<float>())),2)+Mathf.Pow(Mathf.Max(Mathf.Abs(min[2].Value<float>()),Mathf.Abs(max[2].Value<float>())),2));}
            foreach(var marker in transform.root.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
            {
                if(!marker.gameObject.activeSelf||marker.BlocksMovement||marker.BlocksVision||!marker.GameplayTags.Contains("scatter")||!new[]{"scenery","cover"}.Contains(marker.Role))continue;
                bool overlaps=false;
                foreach(var renderer in marker.GetComponentsInChildren<Renderer>(true))
                {
                    Bounds b=renderer.bounds;Vector3 q=b.ClosestPoint(new Vector3(x,b.center.y,z));
                    if(new Vector2(q.x-x,q.z-z).sqrMagnitude<(radius+.5f)*(radius+.5f)){overlaps=true;break;}
                    if(model!=null){Vector3 a=transform.TransformPoint(new Vector3(model["spawn"]["x"].Value<float>(),0,model["spawn"]["z"].Value<float>())),end=transform.TransformPoint(new Vector3(model["guard"]["x"].Value<float>(),0,model["guard"]["z"].Value<float>()));
                        for(int i=0;i<=8;i++){Vector3 p=Vector3.Lerp(a,end,i/8f);Vector3 nearest=b.ClosestPoint(new Vector3(p.x,b.center.y,p.z));if(new Vector2(nearest.x-p.x,nearest.z-p.z).sqrMagnitude<2.25f){overlaps=true;break;}}
                    }
                    if(overlaps)break;
                }
                if(overlaps){_hidden.Add(marker.gameObject);marker.gameObject.SetActive(false);}
            }
        }
        public static void ApplySites(JArray sites)
        {
            if(sites==null)return;
            foreach(var instance in new List<RoaLairSiteState>(Instances))
            {
                if(instance==null||instance._id==null)continue;
                JObject site=null;foreach(JObject row in sites)if(row["id"]?.ToString()==instance._id){site=row;break;}
                bool remove=site==null;
                string species=site?["speciesId"]?.ToString();
                float x=site?["x"]?.Value<float>()??instance._x,z=site?["z"]?.Value<float>()??instance._z;
                float yaw=site?["yawDegrees"]?.Value<float>()??RoaLairModels.Yaw(instance._id);
                if(!remove&&species==instance._species&&Mathf.Abs(x-instance._x)<.001f&&Mathf.Abs(z-instance._z)<.001f&&Mathf.Abs(Mathf.DeltaAngle(yaw,instance._yaw))<.001f)continue;
                Transform parent=instance.transform.parent;string id=instance._id;
                instance.gameObject.SetActive(false);
                if(Application.isPlaying)Destroy(instance.gameObject);else DestroyImmediate(instance.gameObject);
                if(!remove&&RoaZoneLairDressing.HasTheme(species))RoaZoneLairDressing.BuildSite(parent,id,species,x,z,yaw);
            }
        }
    }
}
