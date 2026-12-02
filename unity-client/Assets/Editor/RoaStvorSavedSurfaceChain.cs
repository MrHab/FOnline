#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Saved-local authentication only: never stamps, projects, grades in place,
    // changes server terrain, or publishes geometry. Uses existing producers.
    internal static class RoaStvorSavedSurfaceChain
    {
        const BindingFlags Private=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic;
        internal static readonly List<JObject> Reports=new List<JObject>();
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Saved Stvor source chain: "+reason);}
        static string Identity(Object value)=>value!=null&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long id)?guid+":"+id:null;
        static JArray Matrix(Matrix4x4 value)=>new JArray(Enumerable.Range(0,16).Select(i=>BitConverter.SingleToInt32Bits(value[i])));
        static string Full(Mesh mesh)=>RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
        static string MaskHash(Texture2D mask){using var hash=SHA256.Create();return Convert.ToBase64String(hash.ComputeHash(mask.GetRawTextureData<byte>().ToArray()));}
        static JObject CanonicalProfile(string repo)
        {
            // Preserve independent canonical selection and original document text.
            // The existing splitter/header reader skips unselected geometry without constructing its token tree.
            string source=File.ReadAllText(Path.Combine(repo,"data/kromka/sector-surfaces.json"));
            foreach(string document in RoaSectorProfileSplit.Documents(source))
            {
                if(RoaSectorProfileSplit.Header(document).Value<string>("locationId")!="sluiceCity")continue;
                var row=JObject.Parse(document);Need(row.Value<string>("locationId")=="sluiceCity","canonical selected profile/header identity differs");return row;
            }
            throw new InvalidOperationException("Saved Stvor source chain: canonical selected profile absent");
        }
        internal static IEnumerable<string> ProtectedInputs()
        {
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            foreach(string path in new[]{Path.Combine(repo,"data/kromka/sector-surfaces.json"),Path.Combine(repo,"data/kromka/stvor-infrastructure-layout.json"),Path.Combine(repo,"data/kromka/stvor-warehouse-parking.json"),"Assets/Resources/RealmOfAshes/RuntimeSectors/sluiceCity.json","Assets/Resources/RealmOfAshes/RuntimeSectors/index.json","Assets/Resources/RealmOfAshes/StvorWarehouseParking.json","Assets/Art/Kromka/StvorStreetProfiles/Geometry.asset","Assets/Art/Kromka/StvorWarehouseParking/OriginalMeshes.asset","Assets/Art/Kromka/RoadCleanup/sluiceCity-mask.asset"})
            {Need(File.Exists(path),"required source file absent: "+path);yield return path;if(path.StartsWith("Assets/",StringComparison.Ordinal)){Need(File.Exists(path+".meta"),"required source meta absent: "+path);yield return path+".meta";}}
        }
        static string Faces(Mesh mesh,Matrix4x4 frame)
        {
            var vertices=mesh.vertices.Select(frame.MultiplyPoint3x4).Select(v=>Mathf.RoundToInt(v.x*1000)+","+Mathf.RoundToInt(v.y*1000)+","+Mathf.RoundToInt(v.z*1000)).ToArray();
            var ids=mesh.triangles;Need(ids.Length%3==0,"nontriangle source");var faces=new string[ids.Length/3];
            for(int i=0;i<ids.Length;i+=3){var face=new[]{vertices[ids[i]],vertices[ids[i+1]],vertices[ids[i+2]]};Array.Sort(face,StringComparer.Ordinal);faces[i/3]=string.Join(";",face);}
            Array.Sort(faces,StringComparer.Ordinal);using var hash=SHA256.Create();return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",faces))));
        }
        static JObject TargetState(MeshFilter target)=>new JObject{["filter"]=target.GetEntityId().ToString(),["mesh"]=Identity(target.sharedMesh),["frame"]=Matrix(target.transform.localToWorldMatrix),["colliders"]=new JArray(target.GetComponents<MeshCollider>().Select(c=>new JObject{["id"]=c.GetEntityId().ToString(),["mesh"]=Identity(c.sharedMesh),["enabled"]=c.enabled,["trigger"]=c.isTrigger,["convex"]=c.convex}))};
        internal static bool Matches(RoaSectorSurface.Profile profile,Renderer renderer,Mesh currentVisible)
        {
            if(profile?.locationId!="sluiceCity"||profile.zoneId!="z_08_13")return false;
            var report=new JObject{["schema"]="roa.savedStvorCurrentSourceChain.v1",["status"]="CHECKING",["versionStampChanged"]=false,["serverStreetSupportAccepted"]=false,["wholeWorldOrPixelsAccepted"]=false};Reports.Add(report);if(Reports.Count>4)Reports.RemoveAt(0);
            var owned=new List<Mesh>();var borrowed=new Dictionary<Mesh,string>();var states=new Dictionary<MeshFilter,JObject>();Texture2D mask=null;string maskBefore=null;JArray maskSettings=null;Exception error=null;bool valid=false;
            void Borrow(Mesh value){Need(value!=null&&EditorUtility.IsPersistent(value)&&!EditorUtility.IsDirty(value),"missing/dirty/nonpersistent mesh");if(!borrowed.ContainsKey(value))borrowed.Add(value,Full(value));}
            try
            {
                Need(renderer!=null&&currentVisible!=null,"ground/current generic absent");var ground=renderer.GetComponent<MeshFilter>();var location=renderer.GetComponentInParent<RoaUnityLocationScene>();
                Need(ground!=null&&location!=null&&location.LocationId=="sluiceCity","wrong saved local owner");
                var street=location.GetComponent<RoaStreetProfileSource>();var parking=location.GetComponentsInChildren<RoaWarehouseParkingSource>(true).SingleOrDefault();
                Need(street!=null&&street.Targets.Length==11&&street.Originals.Length==11&&street.Targets[0]==ground&&street.Targets.Distinct().Count()==11,"exact11 street source targets required");
                var ids=(HashSet<string>)typeof(RoaStvorStreetProfiles).GetField("TargetIds",Private).GetValue(null);var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                var expectedTargets=new[]{ground}.Concat(markers.Where(m=>ids.Contains(m.StableObjectId)).SelectMany(m=>m.GetComponentsInChildren<MeshFilter>(true))).Where(f=>f.sharedMesh!=null).ToArray();Need(expectedTargets.Length==11&&expectedTargets.SequenceEqual(street.Targets),"retained street targets differ from actual current complete producer selection");
                Need(parking!=null&&parking.Targets.Length==2&&parking.OriginalMeshes.Length==2,"exact2 warehouse source targets required");int baseIndex=Array.IndexOf(parking.Targets,ground);Need(baseIndex>=0,"warehouse base not bound to saved ground");
                var warehouseBase=parking.OriginalMeshes[baseIndex];Borrow(warehouseBase);
                var collisionGround=ground.GetComponent<MeshCollider>()?.sharedMesh;
                Need(collisionGround!=null,"ground collision absent");
                bool normalDerivative=collisionGround!=ground.sharedMesh;
                if(normalDerivative){report["renderOnlyNormalDerivative"]=RoaStvorGroundNormalPolish.VerifySavedDerivative(ground.sharedMesh,collisionGround);Borrow(collisionGround);}
                foreach(var target in street.Targets){Need(target!=null&&target.sharedMesh!=null,"street target absent");Borrow(target.sharedMesh);states.Add(target,TargetState(target));foreach(var collider in target.GetComponents<MeshCollider>())Need(collider.sharedMesh==(target==ground?collisionGround:target.sharedMesh),"saved target/collider geometry differs: "+target.name);}
                foreach(var original in street.Originals)Borrow(original);
                string wantedBase=Faces(warehouseBase,ground.transform.localToWorldMatrix),actualBase=Faces(currentVisible,Matrix4x4.identity);
                report["warehouseOriginalMesh"]=Identity(warehouseBase);report["warehouseOriginalCurrentGenericMillimetricFaces"]=wantedBase;report["currentGenericMillimetricFaces"]=actualBase;report["warehouseOriginalMatchesCurrentGeneric"]=wantedBase==actualBase;
                Need(wantedBase==actualBase,"retained warehouse original differs from current actual generic terrain; reconciliation required, no override exemption");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var runtime=JObject.Parse(File.ReadAllText("Assets/Resources/RealmOfAshes/RuntimeSectors/sluiceCity.json"));
                var sector=CanonicalProfile(repo);Need(JToken.DeepEquals(runtime,sector),"runtime/catalog selected source differs");
                var parkingAsset=Resources.Load<TextAsset>("RealmOfAshes/StvorWarehouseParking");Need(parkingAsset!=null&&JToken.DeepEquals(JObject.Parse(parkingAsset.text),JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/stvor-warehouse-parking.json")))),"parking runtime/server authoring plan differs");
                var carve=typeof(RoaStvorWarehouseParking).GetMethod("Carve",Private);Need(carve!=null,"existing warehouse producer absent");
                var carved=(Mesh)carve.Invoke(null,new object[]{ground,warehouseBase,null});Need(carved!=null,"warehouse producer returned no mesh");owned.Add(carved);carved.name=street.Originals[0].name;
                string carvedFull=Full(carved),streetBaseFull=Full(street.Originals[0]);report["warehouseCarveFingerprint"]=carvedFull;report["streetOriginalFingerprint"]=streetBaseFull;report["warehouseCarveEqualsStreetOriginalFullNative"]=carvedFull==streetBaseFull;report["ownedReplayNameNormalizedForFingerprintOnly"]=true;
                Need(carvedFull==streetBaseFull,"current warehouse Carve does not exactly reproduce retained street base");
                Texture sourceMask=renderer.sharedMaterial?.GetTexture("_SurfaceMask");Need(sourceMask!=null,"saved road mask absent");
                mask=RoaStvorStreetProfiles.ReadSavedRoadMask(sourceMask,out bool ownsMask);if(ownsMask){Object.DestroyImmediate(mask);mask=null;throw new InvalidOperationException("Saved Stvor source chain requires the actual readable native mask, not an owned encoded fallback");}Need(ReferenceEquals(mask,sourceMask)&&mask.isReadable&&EditorUtility.IsPersistent(mask)&&!EditorUtility.IsDirty(mask),"actual readable native mask must be borrowed unchanged");maskBefore=MaskHash(mask);maskSettings=new JArray(mask.width,mask.height,(int)mask.format,mask.mipmapCount,(int)mask.wrapMode,(int)mask.filterMode);
                report["borrowedMask"]=new JObject{["identity"]=Identity(mask),["sameNativeTexture"]=true,["rawMipSHA256Base64"]=maskBefore,["settings"]=maskSettings.DeepClone()};
                var rectangles=new List<Rect>();
                foreach(var marker in markers.Where(m=>!ids.Contains(m.StableObjectId)&&m.BlocksMovement))foreach(var collider in marker.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy)){var b=collider.bounds;rectangles.Add(Rect.MinMaxRect(b.min.x-.1f,b.min.z-.1f,b.max.x+.1f,b.max.z+.1f));}
                var soil=new RoaMeshSurfaceHeight(street.Originals[0].vertices.Select(ground.transform.TransformPoint).ToArray(),street.Originals[0].triangles);var layout=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/kromka/stvor-infrastructure-layout.json")));
                var benchType=typeof(RoaStvorStreetProfiles).GetNestedType("Bench",BindingFlags.NonPublic);Need(benchType!=null,"existing street Bench absent");
                object bench=Activator.CreateInstance(benchType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object[]{soil,layout,sector,mask,rectangles},null);var regrade=typeof(RoaStvorStreetProfiles).GetMethod("Regrade",Private);Need(regrade!=null,"existing street Regrade absent");
                var rows=new JArray();report["nativeReplays"]=rows;report["protectedBaseRectangleCount"]=rectangles.Count;
                for(int i=0;i<11;i++)
                {
                    var target=street.Targets[i];var expected=i==0&&normalDerivative?collisionGround:target.sharedMesh;var replay=(Mesh)regrade.Invoke(null,new object[]{target,street.Originals[i],bench,soil,i==0});Need(replay!=null,"street replay absent");owned.Add(replay);replay.name=expected.name;
                    string wanted=Full(expected),actual=Full(replay);rows.Add(new JObject{["ordinal"]=i,["target"]=target.name,["savedMesh"]=Identity(expected),["visibleMesh"]=Identity(target.sharedMesh),["originalMesh"]=Identity(street.Originals[i]),["savedFingerprint"]=wanted,["replayFingerprint"]=actual,["fullNativeReplayEqualsSaved"]=wanted==actual});Need(wanted==actual,"current street replay differs at ordinal "+i);
                }
                report["all11NativeStreetReplaysEqualSaved"]=true;valid=true;
            }
            catch(Exception e){error=e;}
            finally
            {
                var problems=new JArray();foreach(var value in owned.AsEnumerable().Reverse())try{if(value!=null)Object.DestroyImmediate(value);}catch(Exception e){problems.Add(e.ToString());}
                foreach(var pair in borrowed)try{if(pair.Key==null||EditorUtility.IsDirty(pair.Key)||Full(pair.Key)!=pair.Value)problems.Add("borrowed mesh changed: "+Identity(pair.Key));}catch(Exception e){problems.Add(e.ToString());}
                foreach(var pair in states)try{if(pair.Key==null||!JToken.DeepEquals(pair.Value,TargetState(pair.Key)))problems.Add("borrowed target/frame/collider changed");}catch(Exception e){problems.Add(e.ToString());}
                if(mask!=null&&maskBefore!=null)try{if(EditorUtility.IsDirty(mask)||MaskHash(mask)!=maskBefore||!JToken.DeepEquals(maskSettings,new JArray(mask.width,mask.height,(int)mask.format,mask.mipmapCount,(int)mask.wrapMode,(int)mask.filterMode)))problems.Add("borrowed native mask changed");}catch(Exception e){problems.Add(e.ToString());}
                report["borrowedStateProblems"]=problems;report["cleanupVerified"]=problems.Count==0;report["error"]=error?.ToString();valid&=error==null&&problems.Count==0;report["status"]=valid?"EXACT_CURRENT_BASE_PARKING_AND_STREET_CHAIN_MATCH_SAVED_LOCAL_ONLY":"FAIL";
            }
            if(!valid)Debug.LogWarning("[SAVED STVOR SOURCE CHAIN] "+report.ToString());return valid;
        }
    }
}
#endif
