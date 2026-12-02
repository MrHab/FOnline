using System;
using System.Collections.Generic;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Finite presentation conversion of an accepted dry crossing to a grounded
    /// gravel road. Its existing thin indexed floor and matching collider remain
    /// the road foundation. Authoritative IDs, height queries and terrain do not
    /// change. The sidecar owns which crossing has this presentation.
    /// </summary>
    public static class RoaBridgeRoadFinish
    {
        public static Material CreateMaterial(RoaSectorSurface.Profile profile)
        {
            var material=RoaGroundTextures.CreateMaterial("rockyHills","GroundedRoadFinish_"+profile.zoneId,Application.isMobilePlatform);
            if(material==null)throw new InvalidOperationException("Grounded road needs actual gravel textures: "+profile.zoneId);
            // The road is a thin gravel finish with world-space PBR sampling.
            // Do not reuse a river/deck concrete shader or its ribbon UV scale.
            material.SetFloat("_MacroStrength",0);
            material.SetFloat("_DrySmoothness",.06f);
            material.SetFloat("_Metallic",0);
            material.SetFloat("_NormalStrength",.65f);
            return material;
        }

        /// <summary>
        /// Apply to existing prepared geometry. The caller owns newly created
        /// materials and must persist them during an editor bake or destroy
        /// them with the runtime owner. Existing physical meshes are untouched.
        /// </summary>
        public static Material[] ApplyPrepared(Transform owner,RoaSectorSurface.Profile profile)
        {
            var materials=new List<Material>();
            if(owner==null||profile?.bridges==null)return materials.ToArray();
            foreach(var bridge in profile.bridges)
            {
                if(!RoaRoadPresentation.GroundedBridge(profile.zoneId,bridge.id))continue;
                MeshFilter deck=null;int count=0;
                foreach(var filter in owner.GetComponentsInChildren<MeshFilter>(true))
                    if(filter.name=="SectorBridge_"+bridge.id){deck=filter;count++;}
                if(count!=1||deck==null||deck.sharedMesh==null||!deck.sharedMesh.isReadable)
                    throw new InvalidOperationException("Exactly one actual dry road floor required: "+profile.zoneId+"/"+bridge.id);
                var renderer=deck.GetComponent<MeshRenderer>();var collider=deck.GetComponent<MeshCollider>();
                if(renderer==null||collider==null||!collider.enabled||collider.isTrigger||collider.sharedMesh!=deck.sharedMesh)
                    throw new InvalidOperationException("Dry road floor must keep matching physical mesh: "+bridge.id);
                // These owners currently have no actual native water at all.
                // Refuse a silent future conversion if the saved hydrology
                // changes; a wet crossing needs new actual proof and review.
                foreach(var filter in owner.GetComponentsInChildren<MeshFilter>(true))
                    if((filter.name=="SectorWater"||filter.name=="SectorWater_DamFaceJoin")&&filter.gameObject.activeInHierarchy
                        &&filter.GetComponent<Renderer>()?.enabled==true&&filter.sharedMesh!=null&&filter.sharedMesh.vertexCount>0)
                        throw new InvalidOperationException("Grounded road hydrology requires renewed proof: "+profile.zoneId);
                Transform parent=deck.transform.parent;
                foreach(string prefix in new[]{"BridgeStructure_","BridgeHandrails_","BridgeAbutments_","BridgeWaterSideGuards_"})
                {
                    var node=parent.Find(prefix+bridge.id);if(node==null)continue;
                    // Current old structure and handrails are render-only;
                    // neither a water guard nor an abutment collider exists.
                    // Never turn a formerly physical structure invisible.
                    foreach(var physical in node.GetComponentsInChildren<Collider>(true))
                        if(physical.enabled&&physical.gameObject.activeInHierarchy)
                            throw new InvalidOperationException("Grounded road has an unreviewed structural collider: "+node.name);
                    node.gameObject.SetActive(false);
                }
                Material material=CreateMaterial(profile);materials.Add(material);renderer.sharedMaterial=material;
            }
            return materials.ToArray();
        }
    }
}
