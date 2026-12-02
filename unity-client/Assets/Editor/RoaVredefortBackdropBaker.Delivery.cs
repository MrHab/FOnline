#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaVredefortBackdropBaker
    {
        const string Folder="Assets/Art/Kromka/WorldExterior";
        const string RootName="WorldExterior_AUTHORED";
        static Mesh bundle;
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException(why);}
        static void EnsureFolder(string path){if(AssetDatabase.IsValidFolder(path))return;int slash=path.LastIndexOf('/');EnsureFolder(path.Substring(0,slash));AssetDatabase.CreateFolder(path.Substring(0,slash),path.Substring(slash+1));}
        static Mesh SaveMesh(Mesh mesh,string name){mesh.name=name;AssetDatabase.AddObjectToAsset(mesh,bundle);return mesh;}
        static Material SaveMaterial(string name,Shader shader)
        {
            Need(shader!=null,"Missing exterior shader: "+name);string path=Folder+"/"+name+".mat";
            var material=AssetDatabase.LoadAssetAtPath<Material>(path);if(material==null){material=new Material(shader);AssetDatabase.CreateAsset(material,path);}material.shader=shader;return material;
        }
        static GameObject Node(string name,Transform parent){var g=new GameObject(name);g.transform.SetParent(parent,false);g.layer=RoaWorldMap3D.MapLayer;return g;}
        static void RenderMesh(string name,Transform parent,Mesh mesh,Material material)
        {
            var g=Node(name,parent);g.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=g.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
        }
        static int RemoveLegacy(RoaUnityGlobalMapScene map)
        {
            var preserve=new HashSet<Transform>(map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Select(p=>p.transform));
            foreach(var t in new[]{map.DynamicContentRoot,map.CameraAnchor,map.PlayerMarker?.transform,map.SelectionMarker?.transform,map.SelectionSurface?.transform})if(t!=null)preserve.Add(t);
            foreach(var light in map.GetComponentsInChildren<Light>(true).Where(l=>l.type==LightType.Directional))preserve.Add(light.transform);
            int removed=0;
            void StripVisual(Transform t)
            {
                foreach(var renderer in t.GetComponents<Renderer>()){Object.DestroyImmediate(renderer);removed++;}
                foreach(var filter in t.GetComponents<MeshFilter>())Object.DestroyImmediate(filter);
            }
            bool Prune(Transform t)
            {
                if(preserve.Contains(t))return true;
                bool keep=t==map.StaticContentRoot||t.GetComponent<RoaGlobalMapNodeAnchor>()!=null;
                foreach(var child in t.Cast<Transform>().ToArray())keep=Prune(child)||keep;
                StripVisual(t);
                if(!keep)Object.DestroyImmediate(t.gameObject);return keep;
            }
            foreach(var owner in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)){owner.OriginalRenderers=Array.Empty<MeshRenderer>();owner.OriginalMeshes=Array.Empty<Mesh>();owner.OriginalEnabled=Array.Empty<bool>();EditorUtility.SetDirty(owner);}
            if(map.SelectionSurface!=null)StripVisual(map.SelectionSurface.transform);
            foreach(var child in map.transform.Cast<Transform>().ToArray())Prune(child);
            return removed;
        }
        static Mesh Ribbon(JArray paths,bool water,Landscape landscape,RoaMeshSurfaceHeight ground)
        {
            var vertices=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();
            foreach(var row in paths)
            {
                var points=(JArray)row["points"];float station=0;
                for(int i=1;i<points.Count;i++)
                {
                    var from=points[i-1];var to=points[i];Vector2 a=P(from),b=P(to),direction=(b-a).normalized,normal=new Vector2(-direction.y,direction.x);
                    CrossSection(points,i-1,water,water?0:(float)row["halfWidth"],out var leftA,out var rightA);
                    CrossSection(points,i,water,water?0:(float)row["halfWidth"],out var leftB,out var rightB);
                    if(!water&&i==1){a-=direction;leftA-=direction;rightA-=direction;}
                    int steps=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(a,b)));
                    for(int j=0;j<=steps;j++)
                    {
                        float t=(float)j/steps;Vector2 centre=Vector2.Lerp(a,b,t);float half=water?Mathf.Lerp((float)from[3],(float)to[3],t):(float)row["halfWidth"];
                        foreach(float side in new[]{-1f,1f})
                        {
                            Vector2 p=side<0?Vector2.Lerp(leftA,leftB,t):Vector2.Lerp(rightA,rightB,t);float h;
                            if(water)h=Mathf.Lerp((float)from[2],(float)to[2],t);
                            else{Vector3 q=V(p,0);h=ground.TryHeight(q.x,q.z,out var found)?found:landscape.Height(p);h+=.0018f;}
                            vertices.Add(V(p,h));uv.Add(new Vector2(side<0?0:1,station+j/(float)steps*Vector2.Distance(a,b)));
                        }
                        if(j>0){int n=vertices.Count-4;indices.AddRange(new[]{n,n+2,n+1,n+1,n+2,n+3});}
                    }
                    station+=Vector2.Distance(a,b);
                }
            }
            if(water)foreach(var junction in landscape.source["waterJunctions"]??new JArray())
            {
                var polygon=((JArray)junction["points"]).Select(P).ToArray();int start=vertices.Count;
                Vector2 centre=polygon.Aggregate(Vector2.zero,(a,b)=>a+b)/polygon.Length;
                vertices.Add(V(centre,(float)junction["level"]));uv.Add(Vector2.zero);
                foreach(var p in polygon){vertices.Add(V(p,(float)junction["level"]));uv.Add(Vector2.zero);}
                for(int i=0;i<polygon.Length;i++)indices.AddRange(new[]{start,start+1+i,start+1+(i+1)%polygon.Length});
            }
            var mesh=new Mesh{indexFormat=IndexFormat.UInt32};mesh.SetVertices(vertices);mesh.SetTriangles(indices,0);mesh.SetUVs(0,uv);mesh.RecalculateBounds();mesh.RecalculateNormals();return mesh;
        }
        static Mesh Outside(Mesh mesh,Transform frame,Landscape landscape)
        {
            Rect[] cells=landscape.cells.Select(c=>Rect.MinMaxRect((c.Item1*20-190)*.1f,(150-(c.Item2+1)*20)*.1f,((c.Item1+1)*20-190)*.1f,(150-c.Item2*20)*.1f)).ToArray();
            var outside=RoaWorldSurfaceMeshClip.Subtract(mesh,frame,frame,cells);Object.DestroyImmediate(mesh);return outside;
        }
        sealed class Decoration {public Vector2 point;public string prefab;public float yaw;}
        static Decoration[] PlanPlants(Landscape landscape,RoaMeshSurfaceHeight ground)
        {
            var rng=new System.Random((int)landscape.source["seed"]);var rows=new List<Decoration>();
            for(int attempt=0;attempt<20000&&rows.Count<(int)landscape.source["ecology"]["desktopBudget"];attempt++)
            {
                Vector2 p=new Vector2(-75+(float)rng.NextDouble()*530,-75+(float)rng.NextDouble()*450);
                if(landscape.Inside(p)||landscape.Boundary(p,out _,out _)<3||landscape.RoadDistance(p)<2)continue;
                float river=landscape.RiverDistance(p,out _,out float width);if(river<width*1.6f+1)continue;
                Vector3 at=V(p,0);if(!ground.TryHeight(at.x,at.z,out float h))continue;
                float slope=Mathf.Max(Mathf.Abs(landscape.Height(p+Vector2.right)-landscape.Height(p-Vector2.right)),Mathf.Abs(landscape.Height(p+Vector2.up)-landscape.Height(p-Vector2.up)))/.2f;
                landscape.Natural(p,out float ridge);string type;
                if(ridge>.28f){if(slope>1.3f)continue;type="Rock_0"+(1+rng.Next(3));}
                else if(river<width+30&&slope<.4f)type="Tree_0"+(1+rng.Next(4));
                else{if(slope>.45f)continue;type="Bushes_0"+(1+rng.Next(4));}
                // Patchy habitats and shared spacing replace the old uniform ring.
                if(Mathf.PerlinNoise(p.x*.04f+31,p.y*.04f+14)<.45f||rows.Any(r=>Vector2.Distance(r.point,p)<3.5f))continue;
                rows.Add(new Decoration{point=p,prefab="Assets/Synty/PolygonApocalypse/Prefabs/Environment/SM_Env_"+type+".prefab",yaw=(float)rng.NextDouble()*360});
            }
            return rows.ToArray();
        }
        static int PlacePlants(Transform parent,Decoration[] rows,RoaMeshSurfaceHeight ground,int stride)
        {
            var group=Node("Native habitat groups",parent);group.transform.localScale=Vector3.one/160f;int count=0;
            for(int i=0;i<rows.Length;i+=stride)
            {
                var row=rows[i];var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(row.prefab);Need(prefab!=null,"Missing native habitat model: "+row.prefab);
                Vector3 p=V(row.point,0);Need(ground.TryHeight(p.x,p.z,out float height),"Habitat has no saved ground");
                var item=(GameObject)PrefabUtility.InstantiatePrefab(prefab,group.transform);item.name="Habitat_"+i.ToString("D3")+"_"+prefab.name;
                item.transform.localPosition=Vector3.zero;item.transform.localRotation=Quaternion.Euler(0,row.yaw,0);
                var renderers=item.GetComponentsInChildren<Renderer>(true);float bottom=float.PositiveInfinity;
                foreach(var r in renderers)bottom=Mathf.Min(bottom,group.transform.InverseTransformPoint(new Vector3(r.bounds.center.x,r.bounds.min.y,r.bounds.center.z)).y);
                item.transform.localPosition=new Vector3(p.x*160,height*160-bottom,p.z*160);
                foreach(var t in item.GetComponentsInChildren<Transform>(true))t.gameObject.layer=RoaWorldMap3D.MapLayer;
                foreach(var component in item.GetComponentsInChildren<Component>(true))if(component is Collider||component is Rigidbody||component is Light||component is AudioSource||component is Animator)Object.DestroyImmediate(component);
                Need(item.transform.localScale==prefab.transform.localScale,"Native habitat model was resized");count++;
            }
            return count;
        }
        static bool probeAfterBake;
        public static void RunAndProbe(){probeAfterBake=true;Run();}
        [MenuItem("Realm of Ashes/World map/Rebuild Vredefort exterior")]
        public static void Run()
        {
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play before rebuilding exterior");
                Directory.CreateDirectory(Output);EnsureFolder(Folder);
                var config=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/world-exterior-landscape.json"))));
                Need(config.Value<string>("schema")=="roa.worldExteriorLandscape.v1","Unknown exterior source");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
                var owners=authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);Need(owners.Length==197,"Complete saved local map required");
                var ids=authored.GetComponentsInChildren<RoaGlobalMapNodeAnchor>(true).Select(n=>n.NodeId).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                var old=authored.transform.Find(RootName);if(old!=null)Object.DestroyImmediate(old.gameObject);
                var desktop=new Landscape(config,owners,false);var mobile=new Landscape(config,owners,true);
                var effects=PreserveEffects(out var detailScene);
                Mesh d=desktop.BuildGround(),m=mobile.BuildGround();
                int removed=RemoveLegacy(authored);var root=Node(RootName,authored.transform);var surface=root.AddComponent<RoaWorldExteriorSurface>();
                string meshPath=Folder+"/ExteriorMeshes.asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if(bundle==null){bundle=new Mesh{name="Vredefort exterior asset bundle"};AssetDatabase.CreateAsset(bundle,meshPath);}else foreach(var part in AssetDatabase.LoadAllAssetsAtPath(meshPath))if(part!=bundle)Object.DestroyImmediate(part,true);
                d=SaveMesh(d,"Vredefort exterior desktop");m=SaveMesh(m,"Vredefort exterior mobile");
                var material=SaveMaterial("VredefortTerrain",Shader.Find("Realm of Ashes/Kromka Global Terrain"));
                material.CopyPropertiesFromMaterial(AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalTerrain_MEP.mat"));EditorUtility.SetDirty(material);
                var dg=Node("DesktopDetail",root.transform);var mg=Node("MobileDetail",root.transform);RenderMesh("Eroded quartzite ridges and valleys",dg.transform,d,material);RenderMesh("Eroded quartzite ridges and valleys",mg.transform,m,material);
                surface.DesktopMesh=d;surface.MobileMesh=m;surface.DesktopDetail=dg;surface.MobileDetail=mg;surface.SetMobile(false);
                var dHeight=new RoaMeshSurfaceHeight(d);var mHeight=new RoaMeshSurfaceHeight(m);
                Mesh water=Outside(Ribbon((JArray)config["rivers"],true,desktop,dHeight),root.transform,desktop);
                Mesh road=Outside(Ribbon((JArray)config["roads"],false,desktop,dHeight),root.transform,desktop);
                Mesh roadMobile=Outside(Ribbon((JArray)config["roads"],false,mobile,mHeight),root.transform,mobile);
                var roadFit=RoaWorldSurfaceMeshClip.ProjectGround(road,root.transform,root.transform,d,root.transform);Object.DestroyImmediate(road);road=roadFit;
                var roadMobileFit=RoaWorldSurfaceMeshClip.ProjectGround(roadMobile,root.transform,root.transform,m,root.transform);Object.DestroyImmediate(roadMobile);roadMobile=roadMobileFit;
                var waterMaterial=SaveMaterial("ExteriorWater",Shader.Find("Realm of Ashes/Kromka Global Water"));
                waterMaterial.CopyPropertiesFromMaterial(AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/Materials/Kromka_GlobalWater_Clean_MEP.mat"));EditorUtility.SetDirty(waterMaterial);
                var roadMaterial=SaveMaterial("ExteriorGravel",Shader.Find("Universal Render Pipeline/Lit"));roadMaterial.SetTexture("_BaseMap",Resources.Load<Texture2D>("RealmOfAshes/Ground/rocky_trail_albedo"));roadMaterial.SetColor("_BaseColor",new Color(.34f,.31f,.24f));roadMaterial.SetFloat("_Smoothness",.02f);EditorUtility.SetDirty(roadMaterial);
                RenderMesh("Rivers through eroded ridge gaps",root.transform,SaveMesh(water,"Exterior river continuations"),waterMaterial);
                RenderMesh("Two accepted tract continuations",dg.transform,SaveMesh(road,"Exterior accepted road continuations desktop"),roadMaterial);
                RenderMesh("Two accepted tract continuations",mg.transform,SaveMesh(roadMobile,"Exterior accepted road continuations mobile"),roadMaterial);
                var plants=PlanPlants(desktop,dHeight);int plantsPC=PlacePlants(dg.transform,plants,dHeight,1),plantsMobile=PlacePlants(mg.transform,plants,mHeight,2);
                int effectsClipped=ClipEffects(effects,detailScene,authored,desktop);
                Need(ids.SequenceEqual(authored.GetComponentsInChildren<RoaGlobalMapNodeAnchor>(true).Select(n=>n.NodeId).OrderBy(x=>x,StringComparer.Ordinal)),"Location anchors changed during exterior cleanup");
                Need(authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Length==197,"Prepared sectors changed");
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                File.WriteAllText(Output+"/bake.json",new JObject{["status"]="PASS_SAVED",["removedLegacyRenderers"]=removed,["effectsClippedToPreparedCells"]=effectsClipped,["preparedSectors"]=owners.Length,["anchors"]=ids.Length,["desktopVertices"]=d.vertexCount,["mobileVertices"]=m.vertexCount,["desktopModels"]=plantsPC,["mobileModels"]=plantsMobile,["source"]=config.DeepClone()}.ToString());
                Debug.Log("[VREDEFORT] Saved rebuilt exterior; removed "+removed+" old renderers; preserved197 sectors.");
                if(probeAfterBake)
                {
                    ProbeSaved();
                    RoaWorldMapOverviewBaker.BakeSaved();
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                }
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
