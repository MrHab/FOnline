#if UNITY_EDITOR
using System;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    public static class RoaNativeEquipmentProbe
    {
        public static void Run()
        {
            int outfits=0;
            foreach(string sex in new[]{"male","female"})
            {
                var host=new GameObject("Native equipment "+sex);
                try
                {
                    var view=host.AddComponent<RoaCharacterView>();var load=view.Load("",new JObject{["sex"]=sex,["hairId"]="short_crop"});
                    if(!load.IsCompleted)throw new InvalidOperationException("Equipment probe requested external body I/O");load.GetAwaiter().GetResult();
                    var skin=host.GetComponent<RoaApocalypseCharacterSkin>();if(!skin.NativeAnimation)throw new InvalidOperationException("Not a native rig");
                    foreach(string armor in new[]{"leather","metalArmor","ballisticVest","combatArmor","heavyArmor","hazmatSuit","energySuit"})
                    {
                        var gear=new JObject{["armor"]=armor,["helmet"]="tacticalHelmet",["boots"]="assaultBoots",["backpack"]="backpack",["detector"]="artifactDetectorMk3",["artifactBelt"]="artifactBelt4"};
                        var equip=view.EquipItems("",gear);
                        if(!equip.IsCompleted)throw new InvalidOperationException("Native gear unexpectedly requested legacy GLB I/O");equip.GetAwaiter().GetResult();
                        foreach(var slot in gear.Properties())if(!view.HasLoadedEquipment(slot.Name,slot.Value.ToString()))
                            throw new InvalidOperationException(sex+"/"+armor+": missing native slot "+slot.Name);
                        if(view.LoadedEquipmentSlotCount!=6 || view.AnyHairVisible)throw new InvalidOperationException("Native gear count/head coverage mismatch");
                        foreach(Transform node in host.GetComponentsInChildren<Transform>(true))
                            if(node.name.StartsWith("EquipmentSource:")||node.name.StartsWith("Equipment:"))throw new InvalidOperationException("Legacy equipment rig still instantiated");
                        view.SetPresentationLod(RoaActorPresentationTier.Far);skin.SyncPose();view.SetPresentationLod(RoaActorPresentationTier.Near);skin.SyncPose();
                        if(skin.ActiveArmorId!=armor)throw new InvalidOperationException("LOD changed native equipment");
                        outfits++;
                    }
                    var clear=view.EquipItems("",new JObject());clear.GetAwaiter().GetResult();
                    if(view.LoadedEquipmentSlotCount!=0 || skin.ActiveArmorId!=null || (skin.NativeHairCount>0 && !view.AnyHairVisible))
                        throw new InvalidOperationException($"Native unequip did not restore body/hair: slots={view.LoadedEquipmentSlotCount}, armor={skin.ActiveArmorId}, hair={view.AnyHairVisible}/{skin.NativeHairCount}, covered={skin.NativeCoversHair}");
                }
                finally{UnityEngine.Object.DestroyImmediate(host);}
            }
            Debug.Log("[NATIVE EQUIPMENT] PASS: "+outfits+" six-slot outfits, both bodies, no legacy model I/O or staging rigs; LOD, unequip and hair coverage.");
        }
    }
}
#endif
