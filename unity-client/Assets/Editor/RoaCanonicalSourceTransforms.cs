#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Source transforms describe authored roots. Baked ground offsets and an
    // older city's layout must never become the next bake's source poses.
    internal static class RoaCanonicalSourceTransforms
    {
        // Canonical rows use world position/rotation. A proper rigid parent preserves authored local scale.
        // Scaled, sheared or reflected frames cannot silently resize an imported native assembly.
        private static void RequireCanonicalParentFrame(Transform parent,string id)
        {
            if(parent==null)return;
            Matrix4x4 m=parent.localToWorldMatrix;
            for(int i=0;i<16;i++)if(float.IsNaN(m[i])||float.IsInfinity(m[i]))
                throw new InvalidOperationException("Nonfinite canonical parent frame: "+id);
            Vector3 x=new Vector3(m.m00,m.m10,m.m20),y=new Vector3(m.m01,m.m11,m.m21),z=new Vector3(m.m02,m.m12,m.m22);
            const float e=.00001f;
            if((parent.lossyScale-Vector3.one).sqrMagnitude>1e-8f
                ||Mathf.Abs(x.sqrMagnitude-1)>e||Mathf.Abs(y.sqrMagnitude-1)>e||Mathf.Abs(z.sqrMagnitude-1)>e
                ||Mathf.Abs(Vector3.Dot(x,y))>e||Mathf.Abs(Vector3.Dot(x,z))>e||Mathf.Abs(Vector3.Dot(y,z))>e
                ||Mathf.Abs(Vector3.Dot(Vector3.Cross(x,y),z)-1)>e)
                throw new InvalidOperationException("Canonical native root requires a proper unit rigid parent frame: "+id);
        }

        internal static void ValidateNonrenderedHazard(KromkaPlacedObjectAuthoring marker,JObject row)
        {
            var anomaly=marker.GetComponent<KromkaAnomalyAuthoring>();
            if(row.Value<string>("id")!=marker.StableObjectId||row["urbanPlacement"]?.Value<string>("kind")!="nonrendered-hazard"||row.Value<string>("role")!="anomaly"||row.Value<string>("collision")!="none"||marker.Role!="anomaly"||marker.ServerArchetypeId!=row.Value<string>("model")||anomaly==null||anomaly.StableAnomalyId!=marker.StableObjectId||anomaly.AnomalyTypeId!=row.Value<string>("model")||float.IsNaN(anomaly.Radius)||float.IsInfinity(anomaly.Radius)||anomaly.Radius<=0||marker.GetComponentsInChildren<Renderer>(true).Length!=0)throw new InvalidOperationException("Invalid authored nonrendered hazard recovery contract: "+marker.StableObjectId);
        }

        internal static void Apply(RoaUnityLocationScene location,JObject definition)
        {
            var retired=AuthoredRetiredObjects(definition);
            if(retired.Count>0)RoaSectorSurface.RestoreSource(location.GroundRenderer);
            var rows=(definition["objects"] as JArray??throw new InvalidOperationException("Missing source objects"))
                .OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
            var sourceMarkers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
            if(sourceMarkers.Where(m=>retired.ContainsKey(m.StableObjectId)).GroupBy(m=>m.StableObjectId,StringComparer.Ordinal).Any(g=>g.Count()!=1))throw new InvalidOperationException("Duplicate retired native source marker");
            foreach(var retiredMarker in sourceMarkers.Where(m=>retired.ContainsKey(m.StableObjectId)))ValidateRetiredNativeRoot(retiredMarker,retired[retiredMarker.StableObjectId]);
            foreach(var marker in sourceMarkers)
            {
                if(marker==null)continue;
                if(marker.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()!=null)continue;
                if(retired.ContainsKey(marker.StableObjectId)){UnityEngine.Object.DestroyImmediate(marker.gameObject);continue;}
                if(!rows.TryGetValue(marker.StableObjectId,out JObject row))continue;
                Transform parent=marker.transform.parent;
                RequireCanonicalParentFrame(parent,marker.StableObjectId);
                marker.transform.position=Vector(row["surfaceSourcePosition"]??row["position"],Vector3.zero,true);
                marker.transform.rotation=Quaternion.Euler(Vector(row["rotation"],Vector3.zero,false)*Mathf.Rad2Deg);
                Vector3 scale=Vector(row["scale"],Vector3.one,false);
                if(scale.x<=0||scale.y<=0||scale.z<=0)throw new InvalidOperationException("Invalid authored native scale: "+marker.StableObjectId);
                marker.transform.localScale=scale;
                if(row["urbanPlacement"]?.Value<string>("kind")=="nonrendered-hazard")ValidateNonrenderedHazard(marker,row);
                else RealmOfAshes.Game.RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(marker.transform,row.Value<string>("model"),row.Value<string>("prefab"),row.Value<string>("model")=="waterTank"?row.ToObject<RealmOfAshes.World.LocationObject>():null);
                // Match runtime LateUpdate immediately after restoring the authored root scale.
                foreach(var nativeSize in marker.GetComponentsInChildren<RealmOfAshes.Game.RoaApocalypseNativeScale>(true))
                    nativeSize.EnsureNativeSize();
                string[] tags=(row["tags"] as JArray??new JArray()).Select(t=>t.ToString()).ToArray();
                if(tags.Contains("urban-retired")&&row["urbanPlacement"]?.Value<bool?>("active")!=false)
                    throw new InvalidOperationException("Active city source carries a retired tag: "+marker.StableObjectId);
                marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,tags,
                    marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
                if(row["urbanPlacement"]?.Value<bool?>("active")==false)
                {
                    if(!tags.Contains("urban-retired"))throw new InvalidOperationException("Inactive city object has no retirement contract: "+marker.StableObjectId);
                    foreach(var collider in marker.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                    marker.gameObject.SetActive(false);
                }
                else if(row["urbanPlacement"]!=null)marker.gameObject.SetActive(true);
            }
            var anchors=(definition["unitySpawns"] as JArray??new JArray()).OfType<JObject>()
                .ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
            foreach(var anchor in location.GetComponentsInChildren<KromkaSpawnAuthoring>(true))
            {
                if(anchor.GetComponentInParent<KromkaPlacedObjectAuthoring>()!=null)continue;
                if(!anchors.TryGetValue(anchor.SpawnId,out JObject row))continue;
                // Living actors use canonical row XZ; their previous exported Y
                // is presentation output, not a second terrain datum.
                JToken source=rows.TryGetValue(anchor.SpawnId,out JObject actor)?actor["surfaceSourcePosition"]??actor["position"]:row["position"];
                Vector3 p=Vector(source,Vector3.zero,true);p.y=0;
                if(anchor.Kind==KromkaSpawnKind.PlayerArrival||anchor.Kind==KromkaSpawnKind.MigrationArrival)
                {
                    JToken authoredSpawn=definition["surfaceSource"]?["spawn"]??definition["spawn"];
                    if(authoredSpawn!=null)p.y=Vector(authoredSpawn,Vector3.zero,true).y;
                }
                anchor.transform.position=p;
                anchor.transform.rotation=Quaternion.Euler(0,(row.Value<float?>("rotationY")??0)*Mathf.Rad2Deg,0);
            }
        }

        // Authored source retirement is distinct from a temporary placement
        // deletion. Only explicit optional archived props may disappear here.
        internal static IReadOnlyDictionary<string,JObject> AuthoredRetiredObjects(JObject definition)
        {
            var result=new Dictionary<string,JObject>(StringComparer.Ordinal);
            var active=(definition["objects"] as JArray??new JArray()).OfType<JObject>().ToArray();
            var archive=(definition["surfaceSource"]?["removedObjects"] as JArray??new JArray()).OfType<JObject>().ToArray();
            JToken rawDecisions=definition["surfaceSource"]?["authoredObjectRetirements"];if(rawDecisions!=null&&!(rawDecisions is JArray))throw new InvalidOperationException("Malformed source retirement decisions");
            var decisions=rawDecisions as JArray??new JArray();if(decisions.Any(v=>!(v is JObject)))throw new InvalidOperationException("Malformed source retirement entry");
            foreach(var decision in decisions.OfType<JObject>())
            {
                string id=decision.Value<string>("id");
                if(decision.Value<string>("schema")!="roa.authoredOptionalPropRetirement.v1"||decision.Value<string>("reason")!="reviewed-road-formation-source-authoring"||string.IsNullOrEmpty(id)||result.ContainsKey(id)||!Digest(decision.Value<string>("reviewSHA256"))||!Digest(decision.Value<string>("canonicalObjectSHA256")))throw new InvalidOperationException("Invalid explicit source retirement");
                if(active.Any(r=>r.Value<string>("id")==id))throw new InvalidOperationException("Retired source prop remains active: "+id);
                var originals=archive.Where(r=>r.Value<string>("id")==id).ToArray();if(originals.Length!=1)throw new InvalidOperationException("Retirement requires exactly one archived original: "+id);var row=originals[0];
                if(row["entity"]!=null||row.Value<bool?>("interactive")==true||row.Value<bool?>("nativeSupport")==true||row.Value<string>("role")!="cover"||row.Value<string>("model")!="barrelCluster"||!(row["tags"] as JArray??new JArray()).Any(v=>v.ToString()=="zone-kit")||(definition["containers"] as JArray??new JArray()).OfType<JObject>().Any(c=>c.Value<string>("visualObjectId")==id))throw new InvalidOperationException("Functional/native source cannot retire as optional prop: "+id);
                var canonical=new JObject();foreach(string key in new[]{"id","model","prefab","nativePrefab","type","kind","geometry","size","width","depth","height","collision","collisionParts","footprint"})if(row[key]!=null)canonical[key]=row[key].DeepClone();
                canonical["position"]=(row["surfaceSourcePosition"]??row["position"])?.DeepClone()??new JObject(new JProperty("x",row["x"]),new JProperty("y",row["y"]),new JProperty("z",row["z"]));
                canonical["rotation"]=row["rotation"]?.DeepClone()??new JObject{{"x",0},{"y",0},{"z",0}};canonical["scale"]=row["scale"]?.DeepClone()??new JObject{{"x",1},{"y",1},{"z",1}};
                string literal=decision.Value<string>("canonicalObjectJSON");if(string.IsNullOrEmpty(literal))throw new InvalidOperationException("Missing exact Node canonical source literal: "+id);
                using(var hash=System.Security.Cryptography.SHA256.Create()){string measured=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(literal))).Replace("-","").ToLowerInvariant();if(measured!=decision.Value<string>("canonicalObjectSHA256"))throw new InvalidOperationException("Retired source literal SHA differs: "+id);}
                var parsed=JToken.Parse(literal,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});if(!SameCanonicalValue(parsed,canonical))throw new InvalidOperationException("Retired source original model/TRS changed: "+id);
                result.Add(id,row);
            }
            return result;
        }

        internal static void ValidateRetiredNativeRoot(KromkaPlacedObjectAuthoring marker,JObject original)
        {
            string id=original.Value<string>("id");
            if(marker.StableObjectId!=id||marker.ServerArchetypeId!=original.Value<string>("model")||marker.Role!=original.Value<string>("role"))throw new InvalidOperationException("Retired native source model/role identity differs: "+id);
            Transform frame=marker.transform.parent;RequireCanonicalParentFrame(frame,id);
            Vector3 expected=Vector(original["surfaceSourcePosition"]??original["position"],Vector3.zero,true),baseline=marker.transform.position;var projection=marker.GetComponent<RoaTerrainPlacement>();if(projection!=null)baseline.y-=projection.GroundOffset;
            // Apply first restores RoaSectorSurface's serialized original poses.
            // A remaining explicit GroundOffset is removed; projected world Y
            // is never treated as the canonical source identity.
            if((baseline-expected).sqrMagnitude>.00000003f||Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(Vector(original["rotation"],Vector3.zero,false)*Mathf.Rad2Deg))>.0005f||(marker.transform.localScale-Vector(original["scale"],Vector3.one,false)).sqrMagnitude>1e-10f)throw new InvalidOperationException("Retired native source canonical model/TRS differs: "+id);
            if(marker.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Any(m=>m!=marker)||marker.GetComponentsInChildren<RoaUnityLocationObject>(true).Any(m=>!string.IsNullOrEmpty(m.ObjectId)&&m.ObjectId!=id))throw new InvalidOperationException("Retired root owns another canonical native object: "+id);
            if(marker.GetComponentsInChildren<KromkaSpawnAuthoring>(true).Length>0||marker.GetComponentsInChildren<KromkaNpcAuthoring>(true).Length>0||marker.GetComponentsInChildren<KromkaAnomalyAuthoring>(true).Length>0)throw new InvalidOperationException("Retired root owns a functional authoring marker, including dormant entities: "+id);
        }

        private static bool Digest(string value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        // Node binds exact canonical bytes. C# only checks their SHA and the
        // numeric/object meaning against the actual archived source; no V8 serializer.
        internal static bool SameCanonicalValue(JToken a,JToken b)
        {
            if(a==null||b==null)return a==b;
            bool an=a.Type==JTokenType.Integer||a.Type==JTokenType.Float,bn=b.Type==JTokenType.Integer||b.Type==JTokenType.Float;
            if(an||bn){if(!an||!bn)return false;double x=a.Value<double>(),y=b.Value<double>();return !double.IsNaN(x)&&!double.IsInfinity(x)&&!double.IsNaN(y)&&!double.IsInfinity(y)&&x==y;}
            if(a is JObject ao&&b is JObject bo){var ap=ao.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal).ToArray();var bp=bo.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal).ToArray();return ap.Length==bp.Length&&ap.Zip(bp,(x,y)=>x.Name==y.Name&&SameCanonicalValue(x.Value,y.Value)).All(v=>v);}
            if(a is JArray aa&&b is JArray ba)return aa.Count==ba.Count&&aa.Zip(ba,SameCanonicalValue).All(v=>v);
            return a.Type==b.Type&&JToken.DeepEquals(a,b);
        }

        private static Vector3 Vector(JToken value,Vector3 fallback,bool required)
        {
            if(value==null){if(required)throw new InvalidOperationException("Missing canonical root position");return fallback;}
            var result=new Vector3(value.Value<float>("x"),value.Value<float>("y"),value.Value<float>("z"));
            if(float.IsNaN(result.x)||float.IsNaN(result.y)||float.IsNaN(result.z)||float.IsInfinity(result.x)||float.IsInfinity(result.y)||float.IsInfinity(result.z))
                throw new InvalidOperationException("Nonfinite authored transform");
            return result;
        }
    }
}
#endif
