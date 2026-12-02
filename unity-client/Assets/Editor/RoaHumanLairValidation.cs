#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    internal static class RoaHumanLairValidation
    {
        internal static void Check(RoaLairSiteState root)
        {
            var state=root.GetComponent<RoaLairModelState>();
            if(state==null)throw new Exception("Legacy Polygon camp remained: "+root.name);
            JObject row=state.Definition;
            var model=root.transform.Find("NativeLair_"+row["id"]);
            if(model==null||model.localScale!=Vector3.one)throw new Exception("Missing unit-scale native camp");
            var renderers=model.GetComponentsInChildren<Renderer>();
            if(!renderers.SelectMany(r=>r.sharedMaterials).Any(m=>m.name.Contains("model")))throw new Exception("Native prop PBR material missing");
            if(root.GetComponentsInChildren<BoxCollider>().Length!=((JArray)row["collisionParts"]).Count)throw new Exception("Client/server blocker count differs");
            Vector3 expected=new Vector3(row["bounds"]["max"][0].Value<float>()-row["bounds"]["min"][0].Value<float>(),0,row["bounds"]["max"][2].Value<float>()-row["bounds"]["min"][2].Value<float>());
            var bounds=renderers.First().bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
            // Compare in model space: authored site yaw may exchange world X/Z.
            var points=model.GetComponentsInChildren<MeshFilter>().SelectMany(f=>f.sharedMesh.vertices.Select(v=>root.transform.InverseTransformPoint(f.transform.TransformPoint(v)))).ToArray();
            if(Mathf.Abs(points.Max(p=>p.x)-points.Min(p=>p.x)-expected.x)>.01f||Mathf.Abs(points.Max(p=>p.z)-points.Min(p=>p.z)-expected.z)>.01f)throw new Exception("Native camp footprint changed");
            var colliders=model.GetComponentsInChildren<MeshFilter>().Select(f=>{var c=f.gameObject.AddComponent<MeshCollider>();c.sharedMesh=f.sharedMesh;return c;}).ToArray();
            Physics.SyncTransforms();
            try
            {
                foreach(float across in new[]{-.3f,0,.3f})foreach(float height in new[]{.55f,1.65f})
                {
                    var from=root.transform.TransformPoint(new Vector3(row["mouth"]["x"].Value<float>()+across,0,row["mouth"]["z"].Value<float>()));
                    var end=root.transform.TransformPoint(new Vector3(row["spawn"]["x"].Value<float>()+across,0,row["spawn"]["z"].Value<float>()));
                    from.y=RoaZoneReliefProjection.GroundHeightAt(from.x,from.z)+height;end.y=RoaZoneReliefProjection.GroundHeightAt(end.x,end.z)+height;
                    var ray=new Ray(from,(end-from).normalized);
                    foreach(var c in colliders)if(c.Raycast(ray,out var hit,Vector3.Distance(from,end)))throw new Exception("Native mesh blocks human exit: "+root.name+" at "+hit.point+" height "+height);
                }
                string site=root.name.Substring(root.name.IndexOf("lair_",StringComparison.Ordinal));
                RoaLairModelState.ApplySites(new JArray(new JObject{["id"]=site,["active"]=false}),false);
                if(state.Active)throw new Exception("Cleared state ignored");
                RoaLairModelState.ApplySites(new JArray(new JObject{["id"]=site,["active"]=true}),false);
                if(!state.Active)throw new Exception("Respawn state ignored");
            }
            finally {foreach(var c in colliders)UnityEngine.Object.DestroyImmediate(c);}
        }
    }
}
#endif
