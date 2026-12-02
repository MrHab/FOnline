#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;
namespace RealmOfAshes.EditorTools
{
 public static class RoaEcologicalHabitatSafetyProbe
 {
  static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
  public static void Run()
  {
   int fixtures=0;var p=new RoaSectorSurface.Profile{physicalShore=new[]{new RoaSectorSurface.Edge{a=new RoaSectorSurface.Point{x=10,z=0,h=2},b=new RoaSectorSurface.Point{x=10,z=10,h=6}}}};
   var raw=new RoaSectorSurface.WaterSample{Distance=1,Height=30,Inside=true};
   var a=RoaEcologicalHabitat.ShoreContactAt(p,14,4,raw);
   Require(a.AcceptedPhysicalShore&&Mathf.Abs(a.Distance-4)<1e-5f&&Mathf.Abs(a.Height-3.6f)<1e-5f,"Engineered accepted shore must pair its distance and interpolated height");fixtures++;
   Require(raw.Inside&&raw.Height==30&&raw.Distance==1,"Habitat must not mutate actual wet-triangle classification");fixtures++;
   p.physicalShore=new[]{p.physicalShore[0],new RoaSectorSurface.Edge{a=new RoaSectorSurface.Point{x=13,z=0,h=-4},b=new RoaSectorSurface.Point{x=13,z=10,h=-2}}};
   a=RoaEcologicalHabitat.ShoreContactAt(p,14,4,raw);
   Require(Mathf.Abs(a.Distance-1)<1e-5f&&Mathf.Abs(a.Height+3.2f)<1e-5f,"Nearest accepted edge must supply both paired fields");fixtures++;
   p.physicalShore=Array.Empty<RoaSectorSurface.Edge>();a=RoaEcologicalHabitat.ShoreContactAt(p,14,4,raw);
   Require(!a.AcceptedPhysicalShore&&a.Distance==1&&a.Height==30,"No accepted physical shore keeps actual raw pair");fixtures++;
   GameObject owner=new GameObject("HabitatSafetyFixture"),authored=GameObject.CreatePrimitive(PrimitiveType.Cube),coverObject=new GameObject("GroundCover");
   try
   {
    authored.transform.SetParent(owner.transform,false);authored.transform.localPosition=new Vector3(7,3,-8);authored.transform.localScale=Vector3.one;coverObject.transform.SetParent(owner.transform,false);
    var cover=coverObject.AddComponent<RoaZoneGroundCover>();Matrix4x4 before=authored.transform.localToWorldMatrix;int rendererId=authored.GetComponent<Renderer>().GetEntityId().GetHashCode();
    var roots=new Dictionary<string,GameObject>{{"authored_native_root",authored}};
    foreach(bool mobile in new[]{false,true})
    {
     cover.Build(null,mobile,roots);
     Require(!RoaZoneGroundCover.RenderOnlyAugmentationEnabled&&cover.InstanceCount==0&&cover.ActivePieces==0&&cover.CreatedPieces==0&&cover.transform.childCount==0,"Actor-sized render-only augmentation produced geometry");
     Require(authored!=null&&authored.activeSelf&&authored.transform.localToWorldMatrix==before&&authored.GetComponent<Renderer>().GetEntityId().GetHashCode()==rendererId&&authored.GetComponent<Collider>()!=null,"Disabling augmentation changed an authored renderer/collider/TRS");fixtures++;
    }
   }
   finally{UnityEngine.Object.DestroyImmediate(owner);}
   string output=Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_HABITAT_SAFETY_OUT");if(string.IsNullOrEmpty(output))throw new InvalidOperationException("Explicit external safety output required");
   Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.ecologicalHabitatSafetyProbe.v1",status="PASS",fixtures,simulation="focused native behavior fixtures",actualAssetMeasurementRepeated=false,sceneSaved=false,renderOnlyAugmentationEnabled=false,continuousCoverFootprintClaimed=false,savedVisualAccepted=false})+"\n");
  }
 }
}
#endif
