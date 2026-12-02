#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Finite visual correction accepted by the road critic. Native height readers and collision never use the child.</summary>
    public static class RoaBridgeGroundCutBaker
    {
        const string Work="D:/FOnline-work-runtime/world-road-cleanup",Folder="Assets/Art/Kromka/RoadCleanup/BridgeGroundCuts",Child="BridgeGroundCut_VISUAL";
        static void Need(bool yes,string why){if(!yes)throw new InvalidOperationException("Bridge soil cut: "+why);}
        static string Hash(byte[] value){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(value)).Replace("-","").ToLowerInvariant();}
        static string Sha(string path){using(var h=SHA256.Create())using(var input=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(input)).Replace("-","").ToLowerInvariant();}
        static string Key(Object value)
        {
            if(value==null)return "null";
            if(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long fileId)&&!string.IsNullOrEmpty(guid))return guid+":"+fileId;
            return GlobalObjectId.GetGlobalObjectIdSlow(value).ToString();
        }
        static string PathOf(Transform t)=>t.parent==null?t.name:PathOf(t.parent)+"/"+t.name;
        static bool Visual(Transform t){for(;t!=null;t=t.parent)if(t.name==Child)return true;return false;}
        static string Snapshot(IEnumerable<GameObject> roots,HashSet<string> allowedHidden)
        {
            var fileHashes=new Dictionary<string,string>();var meshHashes=new Dictionary<Mesh,string>();
            string Asset(Object value){if(value==null)return "null";string path=AssetDatabase.GetAssetPath(value);if(!File.Exists(path))return Key(value);if(!fileHashes.TryGetValue(path,out string hash))fileHashes.Add(path,hash=Sha(path));return Key(value)+":"+hash;}
            string MeshHash(Mesh mesh)
            {
                if(mesh==null)return "null";if(meshHashes.TryGetValue(mesh,out string old))return old;
                using(var stream=new MemoryStream())using(var w=new BinaryWriter(stream))
                {
                    w.Write(Asset(mesh));w.Write(mesh.name);foreach(var v in mesh.vertices){w.Write(v.x);w.Write(v.y);w.Write(v.z);}foreach(var n in mesh.normals){w.Write(n.x);w.Write(n.y);w.Write(n.z);}foreach(var uv in mesh.uv){w.Write(uv.x);w.Write(uv.y);}foreach(var uv in mesh.uv2){w.Write(uv.x);w.Write(uv.y);}foreach(var t in mesh.tangents){w.Write(t.x);w.Write(t.y);w.Write(t.z);w.Write(t.w);}foreach(var c in mesh.colors32){w.Write(c.r);w.Write(c.g);w.Write(c.b);w.Write(c.a);}w.Write(mesh.subMeshCount);for(int s=0;s<mesh.subMeshCount;s++){w.Write((int)mesh.GetTopology(s));foreach(int i in mesh.GetIndices(s))w.Write(i);}w.Flush();meshHashes.Add(mesh,old=Hash(stream.ToArray()));return old;
                }
            }
            using(var stream=new MemoryStream())using(var w=new BinaryWriter(stream))
            {
                void V(Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
                var transforms=roots.SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).Where(t=>!Visual(t)).OrderBy(t=>Key(t),StringComparer.Ordinal);
                foreach(var t in transforms)
                {
                    w.Write(Key(t));w.Write(PathOf(t));w.Write(t.gameObject.activeSelf);w.Write(t.gameObject.layer);for(int i=0;i<16;i++)w.Write(t.localToWorldMatrix[i]);
                    var f=t.GetComponent<MeshFilter>();w.Write(f!=null);if(f!=null)w.Write(MeshHash(f.sharedMesh));
                    var r=t.GetComponent<MeshRenderer>();w.Write(r!=null);if(r!=null){w.Write(allowedHidden.Contains(PathOf(t))?true:r.enabled);foreach(var m in r.sharedMaterials)w.Write(Asset(m));}
                    foreach(var c in t.GetComponents<Collider>().OrderBy(c=>Key(c),StringComparer.Ordinal))
                    {
                        w.Write(Key(c));w.Write(c.GetType().FullName);w.Write(c.enabled);w.Write(c.isTrigger);w.Write(c.contactOffset);w.Write(Asset(c.sharedMaterial));
                        if(c is MeshCollider mc){w.Write(MeshHash(mc.sharedMesh));w.Write(mc.convex);w.Write((int)mc.cookingOptions);}
                        else if(c is BoxCollider box){V(box.center);V(box.size);}
                        else if(c is CapsuleCollider cap){V(cap.center);w.Write(cap.radius);w.Write(cap.height);w.Write(cap.direction);}
                        else if(c is SphereCollider sphere){V(sphere.center);w.Write(sphere.radius);}
                        else if(c is CharacterController cc){V(cc.center);w.Write(cc.radius);w.Write(cc.height);w.Write(cc.slopeLimit);w.Write(cc.stepOffset);w.Write(cc.skinWidth);}
                        else throw new InvalidOperationException("Unreviewed collider: "+c.GetType().Name);
                    }
                }
                w.Flush();return Hash(stream.ToArray());
            }
        }
        static RoaUnityLocationScene Location(UnityEngine.SceneManagement.Scene scene)=>scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
        static RoaPreparedBridgeRoadExclusion Decks(RoaUnityLocationScene location,string bridge)=>RoaPreparedBridgeRoadExclusion.Collect(location.transform,location.transform,id=>id==bridge);
        static double Area(Mesh mesh,Transform pose=null,Transform nativeFrame=null)
        {var vertices=mesh.vertices;if(pose!=null&&pose!=nativeFrame){var matrix=(nativeFrame!=null?nativeFrame.worldToLocalMatrix:Matrix4x4.identity)*pose.localToWorldMatrix;for(int i=0;i<vertices.Length;i++)vertices[i]=matrix.MultiplyPoint3x4(vertices[i]);}var indices=mesh.triangles;double area=0;for(int i=0;i<indices.Length;i+=3){var a=vertices[indices[i]];var b=vertices[indices[i+1]];var c=vertices[indices[i+2]];area+=Math.Abs(((double)b.x-a.x)*(c.z-a.z)-((double)b.z-a.z)*(c.x-a.x))*.5;}return area;}
        static JObject Fixture()
        {
            var host=new GameObject("Exact dry deck ground cut fixture");Mesh source=null,output=null;var rows=new JArray();
            try
            {
                var deck=new RoaPreparedBridgeRoadExclusion();deck.AddTopFace("dry",new Vector3(-2,0,-2),new Vector3(-2,0,2),new Vector3(2,0,-2));deck.AddTopFace("dry",new Vector3(2,0,-2),new Vector3(-2,0,2),new Vector3(2,0,2));
                foreach(float y in new[]{.05f,-3f,.13f})
                {
                    source=new Mesh{name="Native fixture",vertices=new[]{new Vector3(-5,y,-5),new Vector3(-5,y,5),new Vector3(5,y,-5),new Vector3(5,y,5)},triangles=new[]{0,1,2,2,1,3},uv=new[]{Vector2.zero,Vector2.up,Vector2.right,Vector2.one}};source.RecalculateNormals();
                    var original=source.vertices;var indices=source.triangles;output=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(source,host.transform,deck);float expected=y==.05f?84:100;
                    Need(Math.Abs(Area(output)-expected)<.001,"dry/coplanar/underpass area fixture");Need(source.vertices.SequenceEqual(original)&&source.triangles.SequenceEqual(indices),"fixture source mutated");
                    rows.Add(new JObject{["groundY"]=y,["remainingXZArea"]=Area(output),["expected"]=expected});Object.DestroyImmediate(output);Object.DestroyImmediate(source);output=null;source=null;
                }
                var scaled=new GameObject("Authored scaled ground");scaled.transform.SetParent(host.transform,false);scaled.transform.localPosition=new Vector3(0,-.3f,0);scaled.transform.localScale=new Vector3(320,.5f,320);
                source=new Mesh{name="Scaled native fixture",vertices=new[]{new Vector3(-5f/320,.7f,-5f/320),new Vector3(-5f/320,.7f,5f/320),new Vector3(5f/320,.7f,-5f/320),new Vector3(5f/320,.7f,5f/320)},triangles=new[]{0,1,2,2,1,3}};source.RecalculateNormals();output=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(source,scaled.transform,deck,nativeFrame:host.transform);double scaledArea=Area(output,scaled.transform,host.transform);Need(Math.Abs(scaledArea-84)<.001,"authored nonuniform scale/translation area fixture");rows.Add(new JObject{["groundTransformScale"]=new JArray(320,.5,320),["groundTransformY"]=-.3,["remainingNativeXZArea"]=scaledArea,["expected"]=84});Object.DestroyImmediate(output);Object.DestroyImmediate(source);output=null;source=null;
                return new JObject{["status"]="PASS",["cases"]=rows,["originalMeshesNotChanged"]=true,["noWaterRequired"]=true,["areasMeasuredInNativeMetres"]=true};
            }
            finally{if(source!=null)Object.DestroyImmediate(source);if(output!=null)Object.DestroyImmediate(output);Object.DestroyImmediate(host);}
        }
        static JObject Attach(MeshRenderer source,RoaPreparedBridgeRoadExclusion decks,string id,string suffix,string bridge,Transform nativeFrame=null)
        {
            Need(source!=null&&source.enabled&&source.GetComponent<RoaBridgeGroundCut>()==null,"one visible original owner required");var filter=source.GetComponent<MeshFilter>();Mesh original=filter.sharedMesh;
            string originalPath=AssetDatabase.GetAssetPath(original);Need(File.Exists(originalPath),"saved native source required");string sourceHash=Sha(originalPath);string deckHash=decks.CoplanarDeckDigest();Need(decks.DeckCount==1,"exact one confirmed deck required");
            var fresh=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(original,source.transform,decks,nativeFrame:nativeFrame);Transform areaFrame=nativeFrame!=null?nativeFrame:source.transform;double originalArea=Area(original,source.transform,areaFrame),removed=originalArea-Area(fresh,source.transform,areaFrame);Need(removed>.01&&removed<1500,"finite actual deck overlap area required: "+id+"/"+suffix+" nativeRemoved="+removed+" nativeSource="+originalArea);fresh.name="BridgeSoilCut_"+id+"_"+suffix;
            string path=Folder+"/"+id+"-"+suffix+".asset";Need(AssetDatabase.LoadMainAssetAtPath(path)==null,"no overwrite of existing visual cut");AssetDatabase.CreateAsset(fresh,path);
            var child=new GameObject(Child);child.layer=source.gameObject.layer;child.transform.SetParent(source.transform,false);child.AddComponent<MeshFilter>().sharedMesh=fresh;var renderer=child.AddComponent<MeshRenderer>();renderer.sharedMaterials=source.sharedMaterials;renderer.shadowCastingMode=source.shadowCastingMode;renderer.receiveShadows=source.receiveShadows;renderer.lightProbeUsage=source.lightProbeUsage;renderer.reflectionProbeUsage=source.reflectionProbeUsage;
            var marker=source.gameObject.AddComponent<RoaBridgeGroundCut>();marker.Configure(original,fresh,renderer,sourceHash,deckHash,bridgeIds:new[]{bridge});source.enabled=false;
            Need(marker.SourcePairIntact()&&filter.sharedMesh==original&&Sha(originalPath)==sourceHash,"native pair changed while attaching child");
            // Applying the exact same operation to the visible remainder must remove no further area.
            var again=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(fresh,source.transform,decks,nativeFrame:nativeFrame);double residual=Math.Abs(Area(again,source.transform,areaFrame)-Area(fresh,source.transform,areaFrame));Need(residual<.002,"visible soil still intersects coincident deck: "+residual+" native square metres");Object.DestroyImmediate(again);
            return new JObject{["zoneId"]=id,["kind"]=suffix,["bridgeId"]=bridge,["sourcePath"]=originalPath,["sourceSHA256"]=sourceHash,["sourceGUIDAndFileID"]=Key(original),["renderedPath"]=path,["deckSHA256"]=deckHash,["removedNativeXZSquareMetres"]=removed,["originalNativeXZSquareMetres"]=originalArea,["originalNativeMeshFilterAndColliderHeld"]=true,["childOwnsNoCollider"]=true,["actualCoplanarResidualNativeSquareMetres"]=residual,["coplanarResidualAreaBelow"]=.002};
        }
        static void VerifyMarker(RoaBridgeGroundCut marker)
        {Need(marker!=null&&marker.SourcePairIntact()&&!marker.GetComponent<MeshRenderer>().enabled&&marker.VisualRenderer.enabled,"saved visual/native split invalid");Need(Sha(AssetDatabase.GetAssetPath(marker.SourceMesh))==marker.FrozenSourceDigest,"saved native mesh bytes changed");Need(marker.VisualRenderer.sharedMaterial==marker.GetComponent<MeshRenderer>().sharedMaterial,"visual material differs");Need(marker.VisualRenderer.GetComponentsInChildren<Collider>(true).Length==0,"visual owns collider");}
        public static void Apply()
        {
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Edit mode required");var plan=JObject.Parse(File.ReadAllText(Work+"/bridge-ground-cut-plan.json"));foreach(JObject input in (JArray)plan["inputs"])Need(Sha(input.Value<string>("path"))==input.Value<string>("sha256"),"frozen input changed");
                RoaSectorSurface.ReloadAuthoredCatalog();File.WriteAllText(Work+"/bridge-ground-cut-fixture.json",Fixture().ToString());if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka/RoadCleanup","BridgeGroundCuts");
                var rows=new JArray();var nativeRows=new JArray();var targets=((JArray)plan["targets"]).OfType<JObject>().ToArray();
                foreach(var target in targets)
                {
                    string id=target.Value<string>("zoneId"),bridge=target.Value<string>("bridgeId");string path=KromkaLocationSceneCatalog.ScenePath(id);var scene=EditorSceneManager.OpenScene(path);var location=Location(scene);var ground=(MeshRenderer)location.GroundRenderer;var hidden=new HashSet<string>{PathOf(ground.transform)};string before=Snapshot(scene.GetRootGameObjects(),hidden);
                    rows.Add(Attach(ground,Decks(location,bridge),id,"local",bridge,location.transform));Need(Snapshot(scene.GetRootGameObjects(),hidden)==before,"local native data changed");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"local save failed");scene=EditorSceneManager.OpenScene(path);location=Location(scene);VerifyMarker(location.GroundRenderer.GetComponent<RoaBridgeGroundCut>());Need(Snapshot(scene.GetRootGameObjects(),hidden)==before,"saved local native data changed");nativeRows.Add(new JObject{["zoneId"]=id,["nativeBeforeAfterReloadSHA256"]=before});
                }
                var world=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var allowed=new HashSet<string>();
                foreach(var target in targets){var appearance=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==target.Value<string>("zoneId")+"_LocalAppearance");foreach(var detail in new[]{appearance.DesktopDetail,appearance.MobileDetail}){var f=detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.transform.parent==detail.transform&&!f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal));allowed.Add(PathOf(f.transform));}}
                string worldBefore=Snapshot(world.GetRootGameObjects(),allowed);
                foreach(var target in targets)
                {
                    string id=target.Value<string>("zoneId"),bridge=target.Value<string>("bridgeId");var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id),OpenSceneMode.Additive);var location=Location(local);var decks=Decks(location,bridge);var appearance=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==id+"_LocalAppearance");Mesh pickingDesktop=appearance.DesktopGround,pickingMobile=appearance.MobileGround;
                    foreach(bool mobile in new[]{false,true}){var detail=mobile?appearance.MobileDetail:appearance.DesktopDetail;var f=detail.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.transform.parent==detail.transform&&!f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal));rows.Add(Attach(f.GetComponent<MeshRenderer>(),decks,id,mobile?"mobile":"desktop",bridge));}
                    Need(appearance.DesktopGround==pickingDesktop&&appearance.MobileGround==pickingMobile,"picking source changed");EditorSceneManager.CloseScene(local,true);
                }
                Need(Snapshot(world.GetRootGameObjects(),allowed)==worldBefore,"unrelated world owners changed");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(world);Need(EditorSceneManager.SaveScene(world),"world save failed");RoaWorldMapSceneSplitBaker.BakeSavedScenes();world=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);Need(Snapshot(world.GetRootGameObjects(),allowed)==worldBefore,"saved world native owners changed");foreach(var marker in world.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaBridgeGroundCut>(true)))VerifyMarker(marker);
                foreach(JObject row in rows)row["renderedSHA256"]=Sha(row.Value<string>("renderedPath"));
                File.WriteAllText(Work+"/bridge-ground-cut-delivery.json",new JObject{["status"]="SAVED_RELOADED",["scope"]="three confirmed soil/deck intersections; visual child only",["planSHA256"]=Sha(Work+"/bridge-ground-cut-plan.json"),["rows"]=rows,["nativeLocalReceipts"]=nativeRows,["nativeWorldBeforeAfterReloadSHA256"]=worldBefore,["allOriginalMeshFiltersCollidersHeightInputsAndPickingHeld"]=true,["allOtherWorldOwnersHeld"]=true}.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/bridge-ground-cut-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void VerifyRuntime(RoaLocationLoader loader,string id,string directory)
        {
            if(id!="z_12_02"&&id!="z_13_02"&&id!="z_10_09")return;
            var ground=loader.CurrentGroundRenderer;var marker=ground.GetComponent<RoaBridgeGroundCut>();VerifyMarker(marker);var owner=ground.GetComponentInParent<RoaUnityLocationScene>();var decks=RoaPreparedBridgeRoadExclusion.Collect(owner.transform,owner.transform,b=>marker.BridgeIds.Contains(b));Need(decks.CoplanarDeckDigest()==marker.FrozenDeckDigest,"runtime deck differs");
            var native=ground.GetComponent<MeshFilter>().sharedMesh;var visible=marker.VisualRenderer.GetComponent<MeshFilter>().sharedMesh;var pond=ground.GetComponent<RoaLairGroundCut>();bool legacyPond=native!=marker.SourceMesh;
            int nativePondRemoved=0,visualPondRemoved=0;
            int ExactSubset(Mesh source,Mesh subset)
            {
                Need(source.vertices.SequenceEqual(subset.vertices)&&source.normals.SequenceEqual(subset.normals)&&source.uv.SequenceEqual(subset.uv)&&source.subMeshCount==subset.subMeshCount,"existing pond cut changed source vertices/attributes");int removed=0;
                for(int sub=0;sub<source.subMeshCount;sub++){var a=source.GetTriangles(sub);var b=subset.GetTriangles(sub);var actual=new HashSet<(int,int,int)>();for(int i=0;i<a.Length;i+=3)actual.Add((a[i],a[i+1],a[i+2]));for(int i=0;i<b.Length;i+=3)Need(actual.Contains((b[i],b[i+1],b[i+2])),"pond inserted a non-source face");removed+=(a.Length-b.Length)/3;}return removed;
            }
            if(legacyPond){Need(pond!=null&&pond.OriginalGroundMesh==marker.SourceMesh&&pond.PondGroundMesh==native&&pond.VisualSourceMesh==marker.RenderedMesh&&pond.VisualPondMesh==visible,"existing pond provenance lost");nativePondRemoved=ExactSubset(marker.SourceMesh,native);visualPondRemoved=ExactSubset(marker.RenderedMesh,visible);Need(nativePondRemoved==pond.RemovedTriangles&&nativePondRemoved>0&&visualPondRemoved>0,"existing native/visible pond subset differs");}
            var surface=ground.GetComponent<RoaSectorSurface>();var cached=typeof(RoaSectorSurface).GetField("_surfaceCachedMesh",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(surface) as Mesh;Need(cached==marker.SourceMesh||legacyPond&&cached==native,"runtime height reader left its existing native source chain");
            var again=RoaWorldSurfaceMeshClip.SubtractCoplanarDeckGround(visible,ground.transform,decks,nativeFrame:owner.transform);double residual=Math.Abs(Area(again,ground.transform,owner.transform)-Area(visible,ground.transform,owner.transform));Object.DestroyImmediate(again);Need(residual<.002,"runtime coplanar soil remains");
            File.WriteAllText(Path.Combine(directory,id+".bridge-soil-cut.json"),new JObject{["status"]="PASS",["locationId"]=id,["loadedThroughGameLoader"]=true,["originalHeightReaderAndColliderSourceHeld"]=true,["heightReaderUsesExistingPondMesh"]=cached==native&&legacyPond,["existingProducerPondCutRetained"]=legacyPond,["nativePondSourceTrianglesRemoved"]=nativePondRemoved,["visualPondSourceTrianglesRemoved"]=visualPondRemoved,["sourceRendererDisabled"]=true,["soleVisualChildEnabled"]=true,["actualPreparedMaterialSynchronized"]=true,["residualCoplanarXZArea"]=residual,["sourceSHA256"]=marker.FrozenSourceDigest,["deckSHA256"]=marker.FrozenDeckDigest}.ToString());
        }
    }
}
#endif
