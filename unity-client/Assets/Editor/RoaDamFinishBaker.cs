#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.EditorTools;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaDamFinishBaker
    {
        const string Work="D:/FOnline-work-runtime/dam-finish";
        static readonly string[] Zones={"z_09_13","z_10_13"};
        static string Phase=>Environment.GetEnvironmentVariable("ROA_DAM_FINISH_PHASE")??"before";
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Dam finish: "+why);}
        static readonly Dictionary<string,(long length,long ticks,string hash)> Hashes=new Dictionary<string,(long,long,string)>();
        static string Sha(string path)
        {var info=new FileInfo(path);if(Hashes.TryGetValue(path,out var old)&&old.length==info.Length&&old.ticks==info.LastWriteTimeUtc.Ticks)return old.hash;using(var h=System.Security.Cryptography.SHA256.Create())using(var input=File.OpenRead(path)){string hash=BitConverter.ToString(h.ComputeHash(input)).Replace("-","").ToLowerInvariant();Hashes[path]=(info.Length,info.LastWriteTimeUtc.Ticks,hash);return hash;}}
        static JArray V(Vector3 p)=>new JArray(p.x,p.y,p.z);
        static T Save<T>(T value,string path)where T:Object
        {var saved=AssetDatabase.LoadAssetAtPath<T>(path);if(saved==null){AssetDatabase.CreateAsset(value,path);saved=value;}else{EditorUtility.CopySerialized(value,saved);EditorUtility.SetDirty(saved);}return saved;}
        static Texture2D Read(Texture value,bool linear)
        {
            var r=RenderTexture.GetTemporary(value.width,value.height,0,RenderTextureFormat.ARGB32,linear?RenderTextureReadWrite.Linear:RenderTextureReadWrite.sRGB);var old=RenderTexture.active;
            try{Graphics.Blit(value,r);RenderTexture.active=r;var t=new Texture2D(value.width,value.height,TextureFormat.RGBA32,true,linear);t.ReadPixels(new Rect(0,0,value.width,value.height),0,0);t.Apply();return t;}
            finally{RenderTexture.active=old;RenderTexture.ReleaseTemporary(r);}
        }
        static string Structures(RoaUnityLocationScene location)
        {
            var ground=location.GroundRenderer.transform;
            return Newtonsoft.Json.JsonConvert.SerializeObject(location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.transform!=ground&&f.name!="SectorWater_DamFaceJoin"&&f.name!=RoaDamArrivalFacingBaker.Name).Select(f=>new{f.name,asset=AssetDatabase.GetAssetPath(f.sharedMesh),position=V(f.transform.position),rotation=new JArray(f.transform.rotation.x,f.transform.rotation.y,f.transform.rotation.z,f.transform.rotation.w),scale=V(f.transform.lossyScale),vertices=f.sharedMesh.vertices.Select(v=>V(v)),indices=f.sharedMesh.triangles}));
        }
        static JObject Repaint(RoaUnityLocationScene location,bool restrictEast=false)
        {
            var ground=location.GroundRenderer;var material=ground.sharedMaterial;string bank=AssetDatabase.GetAssetPath(material.GetTexture("_RiverBankMask")),bankHash=Sha(bank);
            var old=restrictEast?(Texture2D)material.GetTexture("_SurfaceMask"):Read(material.GetTexture("_SurfaceMask"),true);
            var oldPixels=old.GetPixels32();
            var bind=typeof(RoaSectorSurface).GetMethod("Bind",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);bind.Invoke(ground.GetComponent<RoaSectorSurface>(),new object[]{location.LocationId});
            var go=new GameObject("Dam concrete road finish painter");
            Texture2D albedo=null,mask=null;
            try
            {
            var painter=go.AddComponent<RoaLocalTerrain>();
            var definition=Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText("../data/zones/authored/"+location.LocationId+".json"));
            painter.RepaintAuthoredGround(definition,ground);
            var painted=ground.sharedMaterial;
            albedo=restrictEast?Object.Instantiate((Texture2D)material.GetTexture("_BaseMap")):Read(painted.GetTexture("_BaseMap"),false);
            mask=restrictEast?Object.Instantiate(old):Read(painted.GetTexture("_SurfaceMask"),true);
            var pixels=restrictEast?((Texture2D)painted.GetTexture("_SurfaceMask")).GetPixels32():mask.GetPixels32();
            Need(pixels.Length==oldPixels.Length,"mask dimensions changed");int roadRemoved=0;
            if(restrictEast)KeepOtherPaint(location,painter,albedo,(Texture2D)painted.GetTexture("_BaseMap"),oldPixels,pixels);
            for(int i=0;i<pixels.Length;i++){if(oldPixels[i].r>0&&pixels[i].r==0)roadRemoved++;pixels[i].g=oldPixels[i].g;pixels[i].b=oldPixels[i].b;pixels[i].a=oldPixels[i].a;}mask.SetPixels32(pixels);mask.Apply();
            var probes=new JArray();
            var dryPaint=new JArray();
            if(restrictEast)foreach(var point in ShandorOldTrackAndConcrete())
            {
                var uv=painter.SurfaceUv(point);
                float red=mask.GetPixelBilinear(uv.x,uv.y).r;
                Need(red<=.02f,"old east track or concrete crest retained a dirt stripe");
                probes.Add(new JObject{["position"]=V(point),["u"]=uv.x,["v"]=uv.y,["roadMask"]=red});
            }
            if(restrictEast)foreach(var point in ShandorEastDrySoil)
            {
                var uv=painter.SurfaceUv(point);
                float red=mask.GetPixelBilinear(uv.x,uv.y).r;
                Need(red>=.5f,$"dry approach lost its local road layer at {point}");
                dryPaint.Add(new JObject{["position"]=V(point),["u"]=uv.x,["v"]=uv.y,["roadMask"]=red});
            }
            const string folder="Assets/Art/Kromka/DamFinish";if(!AssetDatabase.IsValidFolder(folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","DamFinish");
            albedo.name=location.LocationId+"_ConcreteRoadAlbedo";mask.name=location.LocationId+"_ConcreteRoadMask";
            var savedAlbedo=Save(albedo,folder+"/"+location.LocationId+"-albedo.asset");
            var savedMask=Save(mask,folder+"/"+location.LocationId+"-mask.asset");
            if(!restrictEast)
            {
                material.SetTexture("_BaseMap",savedAlbedo);
                if(material.HasProperty("_MainTex"))material.SetTexture("_MainTex",savedAlbedo);
                material.SetTexture("_SurfaceMask",savedMask);
                EditorUtility.SetDirty(material);
            }
            Need(Sha(bank)==bankHash,"authored sandy shore changed");
            var result=new JObject{["removedRoadPixels"]=roadRemoved,["shoreMaskAsset"]=bank,["shoreMaskSHA256"]=bankHash,["otherSurfaceChannelsUnchanged"]=true,["probes"]=probes};
            if(restrictEast)
            {
                result["beforeNonRoadChannelsSHA256"]=NonRoadChannelsSha(oldPixels);
                result["dryPaint"]=dryPaint;
            }
            return result;
            }
            finally
            {
                ground.sharedMaterial=material;
                if(!restrictEast)Object.DestroyImmediate(old);
                if(albedo!=null&&!AssetDatabase.Contains(albedo))Object.DestroyImmediate(albedo);
                if(mask!=null&&!AssetDatabase.Contains(mask))Object.DestroyImmediate(mask);
                Object.DestroyImmediate(go);
            }
        }
        static string NonRoadChannelsSha(Color32[] pixels)
        {
            var gba=new byte[pixels.Length*3];
            for(int i=0;i<pixels.Length;i++){gba[3*i]=pixels[i].g;gba[3*i+1]=pixels[i].b;gba[3*i+2]=pixels[i].a;}
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(gba)).Replace("-","").ToLowerInvariant();
        }
        static readonly Vector3 ShandorEastAbutment=new Vector3(80,0,120.08696f);
        static readonly Vector3[] ShandorEastDrySoil={new Vector3(58,0,122.37692f),new Vector3(105,0,117.55978f)};
        static Vector3[] ShandorOldTrackAndConcrete()
            =>new[]{new Vector3(49.5f,0,123.230f),new Vector3(50,0,123.186f),new Vector3(49.5f,0,125f),ShandorEastAbutment};

        static void KeepOtherPaint(RoaUnityLocationScene location,RoaLocalTerrain painter,
            Texture2D albedo,Texture2D painted,Color32[] oldMask,Color32[] newMask)
        {
            var sector=location.GroundRenderer.GetComponent<RoaSectorSurface>().Sector;
            var original=sector.roads.Single(road=>road.id=="gate_east");
            var current=RoaRoadPresentation.Routes(sector).Single(road=>road.id==original.id);
            Need(albedo.width==painted.width&&albedo.height==painted.height&&albedo.width*albedo.height==oldMask.Length,
                "old and new Shandor paint frames differ");
            var oldColor=albedo.GetPixels32();
            var newColor=painted.GetPixels32();
                bool mirrorX=painter.SurfaceUv(Vector3.right).x<.5f;
                bool mirrorZ=painter.SurfaceUv(Vector3.forward).y<.5f;
                for(int row=0;row<albedo.height;row++)for(int column=0;column<albedo.width;column++)
                {
                    int i=row*albedo.width+column;
                    // This repaint replaces the road contribution only.
                    if(oldMask[i].r!=newMask[i].r)
                    {
                        float x=(column/(albedo.width-1f)-.5f)*sector.width*(mirrorX?-1:1);
                        float z=(row/(albedo.height-1f)-.5f)*sector.depth*(mirrorZ?-1:1);
                        if(InsideRoad(original,x,z,.5f)||InsideRoad(current,x,z,0))continue;
                        newMask[i].r=oldMask[i].r;
                    }
                    newColor[i]=oldColor[i];
                }
            albedo.SetPixels32(newColor);albedo.Apply();

            static bool InsideRoad(RoaSectorSurface.Route road,float x,float z,float feather)
            {
                var point=new Vector2(x,z);
                var controls=road.points;
                for(int i=1;i<controls.Length;i++)
                {
                    var a=new Vector2(controls[i-1].x,controls[i-1].z);
                    var b=new Vector2(controls[i].x,controls[i].z);
                    var delta=b-a;
                    float t=Mathf.Clamp01(Vector2.Dot(point-a,delta)/delta.sqrMagnitude);
                    float limit=Mathf.Lerp(RoaRoadPresentation.HalfWidthAt(road,i-1),RoaRoadPresentation.HalfWidthAt(road,i),t)+feather;
                    if((point-a-delta*t).sqrMagnitude<=limit*limit)return true;
                }
                return false;
            }
        }

        [MenuItem("Realm of Ashes/Zones/Repaint Shandor east approach")]
        public static void RepaintShandorEast()
        {
            const string id="z_10_13";
            string path=KromkaLocationSceneCatalog.ScenePath(id);
            string worldPath=KromkaLocationSceneCatalog.WorldMapScenePath;
            string evidence=Environment.GetEnvironmentVariable("ROA_SHANDOR_ROAD_EVIDENCE")??Work;
            Directory.CreateDirectory(evidence);
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires Edit mode");
            Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT"))&&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT")),"requires published soil and road inputs");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"save open user scenes before preparing Shandor");
            RoaSectorSurface.ReloadAuthoredCatalog();
            RoaRoadPresentation.Reload();
            string localSceneHash=Sha(path),worldSceneHash=Sha(worldPath);
            EditorSceneManager.OpenScene(worldPath);
            var local=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            var location=local.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var ground=location.GroundRenderer;
            var material=ground.sharedMaterial;
            var mesh=ground.GetComponent<MeshFilter>().sharedMesh;
            Need(mesh==ground.GetComponent<MeshCollider>().sharedMesh,"saved visual and collision ground use distinct meshes");
            string groundPath=AssetDatabase.GetAssetPath(mesh),groundHash=Sha(groundPath),structures=Structures(location);
            var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
            var appearance=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==id+"_LocalAppearance");
            var roadMeshes=appearance.GetComponentsInChildren<MeshFilter>(true)
                .Where(f=>f.name.StartsWith("WorldSectorRoads_"+id+"_",StringComparison.Ordinal)).Select(f=>f.sharedMesh).Distinct().ToArray();
            Need(roadMeshes.Length==2&&roadMeshes.All(AssetDatabase.Contains),"expected two persistent overview road LODs");
            const string paintFolder="Assets/Art/Kromka/DamFinish/";
            var oldAlbedo=material.GetTexture("_BaseMap");
            var oldMask=material.GetTexture("_SurfaceMask");
            string materialPath=AssetDatabase.GetAssetPath(material),materialHash=Sha(materialPath);
            string albedoPath=AssetDatabase.GetAssetPath(oldAlbedo),maskPath=AssetDatabase.GetAssetPath(oldMask);
            Need(albedoPath==paintFolder+id+"-albedo.asset"&&maskPath==paintFolder+id+"-mask.asset","unexpected Shandor finish asset owners");
            string overviewAsset=AssetDatabase.GetAssetPath(roadMeshes[0]);
            var overviewMain=AssetDatabase.LoadMainAssetAtPath(overviewAsset);
            Need(overviewMain!=null,"missing Shandor overview asset owner");
            var ids=roadMeshes.Select(road=>
            {
                Need(AssetDatabase.GetAssetPath(road)==overviewAsset,"overview road LOD has a different asset owner");
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(road,out string _,out long fileId),
                    "overview road LOD lost its persistent asset identity");
                return fileId;
            }).ToArray();
            var concrete=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);
            Need(concrete.Contains(ShandorEastAbutment.x,ShandorEastAbutment.z)&&
                ShandorEastDrySoil.All(point=>!concrete.Contains(point.x,point.z)),
                "the saved concrete abutment or its two soil approaches moved");
            var fresh=RoaWorldSurfaceBaker.BuildPreparedRoadMesh(RoaSectorSurface.Find(id),mesh,concrete,location.transform,connected:false);
            var touched=new Object[]{oldAlbedo,oldMask,roadMeshes[0],roadMeshes[1]};
            var previous=touched.Select(asset=>Object.Instantiate(asset)).ToArray();
            try
            {
                Need(fresh.vertexCount>0,"new road has no overview triangles");
                CheckShandorOverview(fresh,"generated");
                var paint=Repaint(location,restrictEast:true);
                // Finish texture imports before editing the overview subassets.
                // Save their owning file once, including both native meshes.
                AssetDatabase.SaveAssetIfDirty(oldAlbedo);
                AssetDatabase.SaveAssetIfDirty(oldMask);
                foreach(var road in roadMeshes)
                {
                    fresh.name=road.name;
                    EditorUtility.CopySerialized(fresh,road);
                    EditorUtility.SetDirty(road);
                    CheckShandorOverview(road,"updated");
                }
                Need(Structures(location)==structures&&Sha(groundPath)==groundHash
                    &&mesh==ground.GetComponent<MeshCollider>().sharedMesh,"road repaint changed native structures or ground");
                EditorUtility.SetDirty(overviewMain);
                AssetDatabase.SaveAssetIfDirty(overviewMain);
                Need(Sha(path)==localSceneHash&&Sha(worldPath)==worldSceneHash&&Sha(materialPath)==materialHash,
                    "road repaint rewrote a scene or material");
                AssetDatabase.ImportAsset(overviewAsset,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                var overviewProof=new JArray();
                foreach(var savedRoad in AssetDatabase.LoadAllAssetsAtPath(overviewAsset).OfType<Mesh>())
                {
                    if(!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(savedRoad,out string _,out long fileId)||!ids.Contains(fileId))continue;
                    CheckShandorOverview(savedRoad,"reloaded "+fileId);
                    Need(savedRoad.vertices.SequenceEqual(fresh.vertices)&&savedRoad.triangles.SequenceEqual(fresh.triangles),
                        "saved overview road geometry differs for "+fileId);
                    overviewProof.Add(new JObject{["fileId"]=fileId.ToString(),["triangles"]=savedRoad.triangles.Length/3});
                }
                Need(overviewProof.Count==2,"could not reload both overview road files");
                AssetDatabase.ImportAsset(maskPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                var savedMask=AssetDatabase.LoadAssetAtPath<Texture2D>(maskPath);
                string savedChannels=NonRoadChannelsSha(savedMask.GetPixels32());
                Need(savedChannels==paint.Value<string>("beforeNonRoadChannelsSHA256"),"saved Shandor mask changed G/B/A channels");
                paint["savedNonRoadChannelsSHA256"]=savedChannels;
                foreach(var sample in paint["probes"])
                    Need(savedMask.GetPixelBilinear(sample.Value<float>("u"),sample.Value<float>("v")).r<=.02f,
                        "saved Shandor road mask differs from reviewed paint");
                foreach(var sample in paint["dryPaint"])
                    Need(savedMask.GetPixelBilinear(sample.Value<float>("u"),sample.Value<float>("v")).r>=.5f,
                        "saved Shandor dry approach lost its local road layer");
                string[] paths={materialPath,albedoPath,maskPath,overviewAsset};
                var assetHashes=new JObject();
                foreach(string assetPath in paths)assetHashes[assetPath]=Sha(assetPath);
                string receipt=new JObject
                {
                    ["schema"]="roa.shandorEastRoadBake.v1",["status"]="SAVED_RELOADED",["locationId"]=id,["roadId"]="gate_east",
                    ["routeSourceSHA256"]=Sha("../data/kromka/shandor-east-foot-route.json"),
                    ["runtimeRecipeSHA256"]=Sha("Assets/Resources/RealmOfAshes/ShandorEastFootRoute.json"),
                    ["paint"]=paint,["physicalGroundAsset"]=groundPath,["physicalGroundSHA256"]=groundHash,
                    ["localSceneSHA256"]=localSceneHash,["worldSceneSHA256"]=worldSceneHash,
                    ["overviewAsset"]=overviewAsset,["overviewLods"]=overviewProof,["assetSHA256"]=assetHashes
                }.ToString()+"\n";
                File.WriteAllText(Path.Combine(evidence,"shandor-east-road-bake.json"),receipt);
                File.WriteAllText(paintFolder+id+"-road-receipt.json",receipt);
                Debug.Log("[DAM FINISH] Shandor east approach paint and both overview LODs saved");
            }
            catch
            {
                for(int i=0;i<touched.Length;i++)
                {
                    previous[i].name=touched[i].name;
                    EditorUtility.CopySerialized(previous[i],touched[i]);
                    EditorUtility.SetDirty(touched[i]);
                }
                AssetDatabase.SaveAssetIfDirty(oldAlbedo);
                AssetDatabase.SaveAssetIfDirty(oldMask);
                EditorUtility.SetDirty(overviewMain);
                AssetDatabase.SaveAssetIfDirty(overviewMain);
                ground.sharedMaterial=material;
                throw;
            }
            finally
            {
                foreach(var asset in previous)Object.DestroyImmediate(asset);
                Object.DestroyImmediate(fresh);
                EditorSceneManager.CloseScene(local,true);
            }
        }
        static void CheckShandorOverview(Mesh mesh,string stage)
        {
            var ribbon=new RoaMeshSurfaceHeight(mesh);
            foreach(var point in ShandorOldTrackAndConcrete())
                Need(!ribbon.TryHeight(point.x,point.z,out _),$"{stage} {mesh.name} retained old east paint or dirt on concrete at {point}");
            foreach(var point in ShandorEastDrySoil)
                Need(ribbon.TryHeight(point.x,point.z,out _),$"{stage} {mesh.name} lost the dirt approach at {point}");
            Need(ribbon.TryHeight(159.7f,112.03f,out _),$"{stage} {mesh.name} lost the paired east boundary");
        }
        static JObject UpdatePreparedSoil(RoaUnityLocationScene location)
        {
            var ground=location.GroundRenderer;var stamp=ground.GetComponent<RoaDamExcavationSource>();var p=RoaSectorSurface.Find(location.LocationId);
            Need(stamp!=null&&stamp.OriginalGround!=null&&stamp.PreparedGround!=null&&stamp.WaterJoin!=null&&(stamp.Revision==2||stamp.Revision==RoaDamGroundExcavation.Revision),"missing prepared excavation input");
            Need(ground.transform.localToWorldMatrix==Matrix4x4.identity&&ground.GetComponent<MeshFilter>().sharedMesh==stamp.PreparedGround&&ground.GetComponent<MeshCollider>().sharedMesh==stamp.PreparedGround,"prepared soil frame/collider differs");
            var source=new RoaMeshSurfaceHeight(stamp.OriginalGround);var prepared=Object.Instantiate(stamp.PreparedGround);prepared.name=stamp.PreparedGround.name;var vertices=prepared.vertices;var modified=new bool[vertices.Length];int count=0;
            for(int i=0;i<vertices.Length;i++)
            {
                var v=vertices[i];Need(source.TryHeight(v.x,v.z,out float original),"prepared vertex has no canonical source");float y=RoaDamGroundExcavation.Apply(p,v.x,v.z,original);Need(y<=v.y+.005f,"finish would raise the retained terrain");
                if(v.y-y>.0001f){vertices[i].y=y;modified[i]=true;count++;}
            }
            prepared.vertices=vertices;prepared.RecalculateBounds();
            var changed=new List<Vector3>();var triangles=new List<int>();var indices=prepared.triangles;
            for(int i=0;i<indices.Length;i+=3)if(modified[indices[i]]||modified[indices[i+1]]||modified[indices[i+2]])for(int j=0;j<3;j++){triangles.Add(changed.Count);changed.Add(vertices[indices[i+j]]);}
            if(count>0)
            {
                var patch=RoaSectorWaterMesh.Build(p,changed.ToArray(),128,triangles.ToArray());var existing=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name=="SectorWater"||f.name=="SectorWater_DamFaceJoin");
                var cuts=RoaWorldSurfaceMeshClip.WaterFootprints(existing.Select(f=>(f.sharedMesh,f.transform)),ground.transform);var added=RoaWorldSurfaceMeshClip.SubtractWater(patch,ground.transform,ground.transform,cuts);
                var floor=new RoaMeshSurfaceHeight(prepared);var flow=new List<Vector3>();foreach(var v in added.vertices){var w=RoaSectorSurface.WaterAt(p,v.x,v.z);float distance=w.Distance;if(floor.TryHeight(v.x,v.z,out float h)&&v.y-h<.003f)distance=0;var map=RoaSectorSurface.MapPoint(p,v.x,v.z);flow.Add(new Vector3(map.x*16,-map.y*16,float.IsInfinity(distance)?100:distance));}added.SetUVs(1,flow);
                var merged=new Mesh{name=stamp.WaterJoin.name,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};merged.CombineMeshes(new[]{new CombineInstance{mesh=stamp.WaterJoin,transform=Matrix4x4.identity},new CombineInstance{mesh=added,transform=Matrix4x4.identity}},true,true);Save(merged,AssetDatabase.GetAssetPath(stamp.WaterJoin));Object.DestroyImmediate(patch);Object.DestroyImmediate(added);
            }
            Save(prepared,AssetDatabase.GetAssetPath(stamp.PreparedGround));stamp.Revision=RoaDamGroundExcavation.Revision;EditorUtility.SetDirty(stamp);ground.GetComponent<MeshCollider>().sharedMesh=null;ground.GetComponent<MeshCollider>().sharedMesh=stamp.PreparedGround;
            return new JObject{["zoneId"]=p.zoneId,["changedVertices"]=count,["changedWaterSourceTriangles"]=triangles.Count/3,["originalIndexedTopologyRetained"]=true};
        }
        public static void Bake()
        {
            try
            {
                Directory.CreateDirectory(Work);Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires Edit mode");RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                foreach(string id in Zones)
                {
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();string structures=Structures(location);Debug.Log("[DAM FINISH] bounded soil update "+id);var row=UpdatePreparedSoil(location);Debug.Log("[DAM FINISH] repaint "+id);row["paint"]=Repaint(location);Need(Structures(location)==structures,"finish changed concrete, props or colliders");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"local save failed");rows.Add(row);
                }
                RoaDamGroundExposureBaker.AuditSaved();
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Zones));Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");RoaWorldSurfaceBaker.Run(false);
                var world=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
                foreach(var a in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>Zones.Contains(a.name.Replace("_LocalAppearance",""))))RoaStvorShoreSandBaker.RefreshJunctionShoreOverlay(a,AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/ShoreSand/"+a.name.Replace("_LocalAppearance","")+".mat"));
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(world);Need(EditorSceneManager.SaveScene(world),"global save failed");File.WriteAllText(Work+"/bake-result.json",new JObject{["status"]="SAVED",["zones"]=rows,["canonicalSubstrateAndAuthoredDataUnchanged"]=true}.ToString());
                Environment.SetEnvironmentVariable("ROA_DAM_FINISH_PHASE","after");Survey();
            }
            catch(Exception e){File.WriteAllText(Work+"/bake-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void FinishWorld()
        {
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var rows=new JArray();
                foreach(string id in Zones)
                {
                    var appearance=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==id+"_LocalAppearance");var target=appearance.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name.StartsWith("SectorArchitecture_Kromka_GlobalWater_Clean_MEP_",StringComparison.Ordinal));
                    var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id),OpenSceneMode.Additive);var location=local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    var waters=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name=="SectorWater"||f.name=="SectorWater_DamFaceJoin").ToArray();Need(waters.Any(f=>f.sharedMesh==location.GroundRenderer.GetComponent<RoaDamExcavationSource>().WaterJoin),"saved join water absent");
                    var combined=new Mesh{name=target.sharedMesh.name,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};combined.CombineMeshes(waters.Select(f=>new CombineInstance{mesh=f.sharedMesh,transform=f.transform.localToWorldMatrix}).ToArray(),true,true);
                    Need(combined.vertexCount==waters.Sum(f=>f.sharedMesh.vertexCount),"overview water lost native vertices");int before=target.sharedMesh.vertexCount;EditorUtility.CopySerialized(combined,target.sharedMesh);EditorUtility.SetDirty(target.sharedMesh);Object.DestroyImmediate(combined);
                    rows.Add(new JObject{["zoneId"]=id,["previousWaterVertices"]=before,["waterVertices"]=target.sharedMesh.vertexCount,["nativeWaterSources"]=waters.Length});EditorSceneManager.CloseScene(local,true);
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"joined water save failed");File.WriteAllText(Work+"/world-water-result.json",new JObject{["status"]="SAVED",["rows"]=rows}.ToString());
                Environment.SetEnvironmentVariable("ROA_DAM_FINISH_PHASE","final");Environment.SetEnvironmentVariable("ROA_DAM_FINISH_KEEP_OPEN","1");Survey();RoaDamFinishRuntimeProbe.Run();
            }
            catch(Exception e){File.WriteAllText(Work+"/world-water-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void DiagnoseRenderers()
        {
            try
            {
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);RoaSectorSurface.ReloadAuthoredCatalog();var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var a=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(q=>q.name=="z_10_13_LocalAppearance");
                foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))appearance.SetMobile(false);
                var p=RoaSectorSurface.Find("z_10_13");var focus=a.transform.TransformPoint(new Vector3(((214.8f-p.mapMinX)/p.mapSpan-.5f)*p.width,(.352f-p.datum)*p.gain,(.5f-(262f-p.mapMinY)/p.mapSpan)*p.depth));float unit=a.transform.lossyScale.x;
                var body=a.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name.StartsWith("SectorArchitecture_StvorFormworkConcreteBody_",StringComparison.Ordinal));var bounds=body.bounds;bounds.Expand(2);var renderers=Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude).Where(r=>r.enabled&&r.bounds.Intersects(bounds)&&r.GetComponent<MeshFilter>()?.sharedMesh!=null).ToArray();
                string Parent(Transform t)=>t.parent==null?t.name:Parent(t.parent)+"/"+t.name;
                File.WriteAllText(Work+"/renderer-owners.json",new JArray(renderers.Select(r=>{var row=MeshRow(r.GetComponent<MeshFilter>(),false);row["hierarchy"]=Parent(r.transform);return row;})).ToString());
                var cameraObject=new GameObject("Dam actual renderer diagnosis");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=28*unit;camera.nearClipPlane=.01f;camera.farClipPlane=3000;camera.transform.position=focus+new Vector3(-24*unit,38*unit,-60*unit);camera.transform.LookAt(focus);
                try
                {
                    foreach(string group in new[]{"baseline","ground","water","body","wet","joint","rock","other-map"})
                    {
                        var hidden=renderers.Where(r=>group=="ground"?r.name.StartsWith("ExposedDamSoil",StringComparison.Ordinal):group=="water"?r.name.Contains("GlobalWater"):group=="body"?r.name.Contains("FormworkConcreteBody"):group=="wet"?r.name.Contains("FormworkConcreteWet"):group=="joint"?r.name.Contains("StvorJointRecess"):group=="rock"?r.name.Contains("StvorRockContact"):group=="other-map"?!r.GetComponentInParent<RoaWorldMapSectorAppearance>():false).ToArray();
                        foreach(var r in hidden)r.enabled=false;KromkaSceneShot.Capture(camera,Work+"/isolate-hide-"+group+".png",1280,720);foreach(var r in hidden)r.enabled=true;
                    }
                }
                finally{Object.DestroyImmediate(cameraObject);}if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/renderer-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void TrimRoads()
        {
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var rows=new JArray();
                foreach(string id in Zones.Where(id=>string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_DAM_FINISH_ROAD_ZONE"))||id==Environment.GetEnvironmentVariable("ROA_DAM_FINISH_ROAD_ZONE")))
                {
                    var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id),OpenSceneMode.Additive);var location=local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    string structures=Structures(location);var ground=location.GroundRenderer.GetComponent<MeshFilter>();string groundHash=Sha(AssetDatabase.GetAssetPath(ground.sharedMesh));
                    if(id=="z_10_13"&&Environment.GetEnvironmentVariable("ROA_DAM_FINISH_ROADS_ONLY")!="1"){RoaDamArrivalFacingBaker.Apply(location);Repaint(location);Need(Structures(location)==structures,"arrival facing moved existing structures");Need(Sha(AssetDatabase.GetAssetPath(ground.sharedMesh))==groundHash,"arrival facing changed physical ground");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(local);Need(EditorSceneManager.SaveScene(local),"arrival scene save failed");}
                    var snapshot=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);var fresh=RoaWorldSurfaceBaker.BuildPreparedRoadMesh(RoaSectorSurface.Find(id),ground.sharedMesh,snapshot,location.transform,connected:false);
                    var appearance=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==id+"_LocalAppearance");
                    foreach(var filter in appearance.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)))
                    {
                        var mesh=filter.sharedMesh;int before=mesh.triangles.Length/3;fresh.name=mesh.name;EditorUtility.CopySerialized(fresh,mesh);EditorUtility.SetDirty(mesh);
                        rows.Add(new JObject{["zoneId"]=id,["name"]=filter.name,["beforeTriangles"]=before,["afterTriangles"]=mesh.triangles.Length/3,["concreteGuardMetres"]=.01,["maximumDecorationSlopeDegrees"]=50});
                    }
                    Object.DestroyImmediate(fresh);
                    if(id=="z_10_13")
                    {
                        var old=appearance.transform.Find(RoaDamArrivalFacingBaker.Name);if(old!=null)Object.DestroyImmediate(old.gameObject);var source=location.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name==RoaDamArrivalFacingBaker.Name);var go=new GameObject(RoaDamArrivalFacingBaker.Name,typeof(MeshFilter),typeof(MeshRenderer)){layer=RoaWorldMap3D.MapLayer};go.transform.SetParent(appearance.transform,false);go.GetComponent<MeshFilter>().sharedMesh=source.sharedMesh;go.GetComponent<MeshRenderer>().sharedMaterial=appearance.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name.StartsWith("SectorArchitecture_StvorFormworkConcreteBody_",StringComparison.Ordinal)).sharedMaterial;
                    }
                    EditorSceneManager.CloseScene(local,true);
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"road finish save failed");File.WriteAllText(Work+"/road-regeneration-result.json",new JObject{["status"]="SAVED",["rows"]=rows,["physicalGroundAndExistingStructuresUnchanged"]=true}.ToString());
                Environment.SetEnvironmentVariable("ROA_DAM_FINISH_PHASE","ready");Environment.SetEnvironmentVariable("ROA_DAM_FINISH_KEEP_OPEN","1");Environment.SetEnvironmentVariable("ROA_DAM_FINISH_WORLD_ONLY","1");Survey();
                if(Environment.GetEnvironmentVariable("ROA_DAM_FINISH_ROADS_ONLY")=="1"){RoaWorldMapOverviewBaker.BakeSaved();if(Application.isBatchMode)EditorApplication.Exit(0);}
                else{Environment.SetEnvironmentVariable("ROA_DAM_FINISH_ONLY","z_10_13");RoaDamFinishRuntimeProbe.Run();}
            }
            catch(Exception e){File.WriteAllText(Work+"/road-sliver-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static JObject MeshRow(MeshFilter f,bool vertices)
        {
            var mesh=f.sharedMesh;var r=f.GetComponent<Renderer>();
            var row=new JObject{["name"]=f.name,["asset"]=AssetDatabase.GetAssetPath(mesh),["assetSHA256"]=Sha(AssetDatabase.GetAssetPath(mesh)),["verticesCount"]=mesh.vertexCount,["boundsMin"]=V(r.bounds.min),["boundsMax"]=V(r.bounds.max),["position"]=V(f.transform.position),["scale"]=V(f.transform.lossyScale),["materials"]=new JArray(r.sharedMaterials.Select(m=>new JObject{["name"]=m.name,["asset"]=AssetDatabase.GetAssetPath(m),["shader"]=m.shader.name}))};
            if(vertices){row["vertices"]=new JArray(mesh.vertices.Select(p=>V(f.transform.TransformPoint(p))));row["indices"]=JArray.FromObject(mesh.triangles);}
            return row;
        }
        static void Shot(Vector3 focus,Vector3 offset,float size,string name)
        {
            var go=new GameObject("Dam close inspection camera");var c=go.AddComponent<Camera>();c.enabled=false;c.orthographic=true;c.orthographicSize=size;c.nearClipPlane=.01f;c.farClipPlane=3000;c.transform.position=focus+offset;c.transform.LookAt(focus);
            try{foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(c,Work+"/"+name+(mobile?"-mobile":"-desktop")+".png",mobile?844:1600,mobile?390:900);}
            finally{Object.DestroyImmediate(go);}
        }
        public static void Survey()
        {
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Survey requires saved Edit scenes");
                Directory.CreateDirectory(Work);RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                foreach(string id in Environment.GetEnvironmentVariable("ROA_DAM_FINISH_WORLD_ONLY")=="1"?Array.Empty<string>():Zones)
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id);if(!File.Exists(Work+"/before-"+id+".unity"))File.Copy(path,Work+"/before-"+id+".unity");
                    EditorSceneManager.OpenScene(path);var owner=Object.FindAnyObjectByType<RoaUnityLocationScene>();var ground=owner.GroundRenderer.GetComponent<MeshFilter>();
                    var meshes=owner.GetComponentsInChildren<MeshFilter>(true).Where(f=>f==ground||f.name.StartsWith("Stvor",StringComparison.Ordinal)||f.name=="SectorWater_DamFaceJoin"||f.name=="SectorWater").ToArray();
                    var row=new JObject{["zoneId"]=id,["sceneSHA256"]=Sha(path),["meshes"]=new JArray(meshes.Select(f=>MeshRow(f,true)))};File.WriteAllText(Work+"/"+(Phase=="before"?"survey":Phase)+"-"+id+".json",row.ToString(Newtonsoft.Json.Formatting.None));rows.Add(new JObject{["zoneId"]=id,["meshCount"]=meshes.Length,["sceneSHA256"]=Sha(path)});
                    var body=meshes.Single(f=>f.name=="StvorDamConcreteBody").GetComponent<Renderer>().bounds;float span=Mathf.Max(body.size.x,body.size.z),size=Mathf.Max(14,span*.33f);var focus=body.center;
                    Shot(focus,new Vector3(0,span*.25f,-span*.65f),size,Phase+"-local-"+id+"-upstream");
                    Shot(focus,new Vector3(0,span*.35f,span*.65f),size,Phase+"-local-"+id+"-downstream");
                    Shot(focus,new Vector3(span*.65f,span*.35f,0),size,Phase+"-local-"+id+"-end");
                    if(id=="z_10_13")foreach(float side in new[]{-1f,1f})Shot(new Vector3(-64.46f,-5.8f,137.83f),new Vector3(side*4.48f-4.47f,12,side*8.94f+2.24f),9,Phase+"-local-outlet-"+side);
                }
                string worldPath=KromkaLocationSceneCatalog.WorldMapScenePath;if(!File.Exists(Work+"/before-world.unity"))File.Copy(worldPath,Work+"/before-world.unity");
                EditorSceneManager.OpenScene(worldPath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>Zones.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();
                var architecture=appearances.SelectMany(a=>a.GetComponentsInChildren<MeshFilter>(true)).Where(f=>f.sharedMesh!=null).ToArray();
                File.WriteAllText(Work+"/"+(Phase=="before"?"survey":Phase)+"-world.json",new JArray(architecture.Select(f=>MeshRow(f,false))).ToString());
                var hydro=JObject.Parse(File.ReadAllText("../data/kromka/stvor-hydrology.json"));float y=hydro["dam"].Value<float>("crestWorld");
                var a0=appearances.Single(a=>a.name=="z_10_13_LocalAppearance");var p=RoaSectorSurface.Find("z_10_13");
                Vector3 At(float x,float z)=>a0.transform.TransformPoint(new Vector3(((x-p.mapMinX)/p.mapSpan-.5f)*p.width,(y-p.datum)*p.gain,(.5f-(z-p.mapMinY)/p.mapSpan)*p.depth));
                float unit=a0.transform.lossyScale.x;var centre=At(206.8f,262.1f);float length=256*unit;
                foreach(bool mobile in new[]{false,true})
                {
                    foreach(var a in appearances)a.SetMobile(mobile);
                    // Shot records both viewport sizes; these passes also select the real overview LOD.
                    string suffix=mobile?"-lod-mobile":"-lod-desktop";
                    Shot(centre,new Vector3(0,65*unit,-190*unit),length*.33f,Phase+"-world-upstream"+suffix);
                    Shot(centre,new Vector3(0,90*unit,180*unit),length*.33f,Phase+"-world-downstream"+suffix);
                    foreach(var target in new[]{("west",198.5f,262f),("east",214.8f,262f),("gates",206.8f,261.75f),("arrival",209.25f,262.75f)})
                    {var focus=At(target.Item2,target.Item3);bool arrival=target.Item1=="arrival";Shot(focus,new Vector3((arrival?-10:-24)*unit,(arrival?16:38)*unit,(arrival?-20:-60)*unit),(arrival?12:28)*unit,Phase+"-world-"+target.Item1+suffix);}
                }
                File.WriteAllText(Work+"/"+Phase+"-survey-result.json",new JObject{["status"]="CAPTURED",["zones"]=rows,["worldSHA256"]=Sha(worldPath)}.ToString());if(Application.isBatchMode&&Environment.GetEnvironmentVariable("ROA_DAM_FINISH_KEEP_OPEN")!="1")EditorApplication.Exit(0);
            }
            catch(Exception e){Directory.CreateDirectory(Work);File.WriteAllText(Work+"/survey-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
