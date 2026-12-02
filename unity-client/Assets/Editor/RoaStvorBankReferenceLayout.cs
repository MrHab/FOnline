#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // A compact service area; the existing entrance vestibule and room boundary remain intact.
    public static class RoaStvorBankReferenceLayout
    {
        static readonly Dictionary<string,float> Z = new Dictionary<string,float> {
            ["bank_registry"]=-.5f,["bank_registry_chair"]=-.5f,
            ["bank_archive_-1"]=1,["bank_archive_2"]=3.5f,["bank_archive_5"]=6,
            ["bank_waiting_-4"]=-1,["bank_waiting_-2"]=1
        };
        static void Need(bool value,string message) { if(!value)throw new InvalidOperationException("Bank reference layout: "+message); }
        public static JArray Apply(RoaUnityLocationScene location)
        {
            var source=JObject.Parse(File.ReadAllText(Path.Combine(Application.dataPath,"../../data/locations/stvorBank.json")));
            return Audit(location,source["objects"].ToObject<LocationObject[]>(),true);
        }
        public static JArray Audit(RoaUnityLocationScene location,IEnumerable<LocationObject> definitions,bool apply=false)
        {
            var proof=new JArray();var occupied=new List<Bounds>();
            foreach(var pair in Z)
            {
                var row=definitions.Single(o=>o.Id==pair.Key);
                Need(Mathf.Abs(row.Position.Z-pair.Value)<.001f,"authoritative position differs: "+pair.Key);
                var node=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==pair.Key);
                var beforeScale=node.localScale;var beforeRotation=node.rotation;
                var renderers=node.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled).ToArray();
                Need(renderers.Length>0,"missing native furniture: "+pair.Key);
                Bounds visual=renderers[0].bounds;foreach(var r in renderers.Skip(1))visual.Encapsulate(r.bounds);
                var originalSize=visual.size;
                var position=new Vector3(row.Position.X,row.Position.Y,row.Position.Z);
                if(apply){node.position=position;EditorUtility.SetDirty(node);if(PrefabUtility.IsPartOfPrefabInstance(node))PrefabUtility.RecordPrefabInstancePropertyModifications(node);}
                Need(Vector3.Distance(node.position,position)<.001f,"scene/server mismatch: "+pair.Key);
                Need(node.localScale==beforeScale && node.rotation==beforeRotation,"model resized or rotated");
                visual=renderers[0].bounds;foreach(var r in renderers.Skip(1))visual.Encapsulate(r.bounds);
                Need(Vector3.Distance(visual.size,originalSize)<.001f,"native dimensions changed");
                Need(visual.min.x> -7.4f && visual.max.x<7.4f && visual.min.z> -6 && visual.max.z<9,"outside service area");
                Need(visual.max.x< -2 || visual.min.x>2,"central four-metre approach obstructed");
                var boxes=node.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&!c.isTrigger).ToArray();
                Need(boxes.Length==1,"expected one authoritative furniture collider: "+pair.Key);
                var box=boxes[0];var local=box.center;var world=box.transform.TransformPoint(local);
                var size=Vector3.Scale(box.size,box.transform.lossyScale);
                // Generated furniture colliders are aligned to the room axes.
                Need(Quaternion.Angle(box.transform.rotation,Quaternion.identity)<.01f,"unexpected collider frame");
                Need(Mathf.Abs(size.x-row.Footprint.X)<.002f && Mathf.Abs(size.z-row.Footprint.Z)<.002f,"server footprint dimensions differ");
                Need(Mathf.Abs(world.x-position.x)<.002f && Mathf.Abs(world.z-position.z)<.002f,"server footprint centre differs");
                var bounds=new Bounds(world,size);
                foreach(var other in occupied)Need(!bounds.Intersects(other),"furniture colliders overlap: "+pair.Key);
                occupied.Add(bounds);
                proof.Add(new JObject{["id"]=pair.Key,["x"]=position.x,["z"]=position.z,["authoredSizePreserved"]=true,["serverColliderAligned"]=true});
            }
            return proof;
        }
    }
}
#endif
