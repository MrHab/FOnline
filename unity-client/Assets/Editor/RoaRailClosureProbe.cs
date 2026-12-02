using System;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRailClosureProbe
    {
        public static void Run()
        {
            try
            {
                string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_RAIL_CLOSURE_CAPTURE")??Path.Combine(root,"Build/RailClosures");Directory.CreateDirectory(output);
                int gates=0,attempts=0,recovered=0,feet=0;
                foreach(var p in RoaSectorSurface.AllProfiles.Where(v=>v.railBarriers?.Length>0||v.railSupports?.Length>0))
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    string file=p.locationId==p.zoneId?"data/zones/authored/"+p.zoneId+".json":"data/locations/"+p.locationId+".json";
                    var painter=new GameObject("RailClosureTerrain").AddComponent<RoaLocalTerrain>();
                    painter.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(root,file))),null,location.GroundRenderer);Physics.SyncTransforms();
                    var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                    foreach(var pier in p.railSupports??Array.Empty<RoaSectorSurface.RailStructure>())
                    {
                        if(Math.Abs(pier.x)>p.width/2-3||Math.Abs(pier.z)>p.depth/2-3)continue;
                        Vector3 along=new Vector3(Mathf.Cos(pier.rotationY),0,Mathf.Sin(pier.rotationY)),side=new Vector3(-along.z,0,along.x);
                        foreach(float a in new[]{-pier.halfLength,pier.halfLength})foreach(float b in new[]{-pier.halfWidth,pier.halfWidth})
                        {
                            Vector3 at=new Vector3(pier.x,0,pier.z)+along*a+side*b;
                            var ground=location.GroundRenderer.GetComponent<MeshCollider>();
                            if(!ground.Raycast(new Ray(new Vector3(at.x,500,at.z),Vector3.down),out RaycastHit hit,1000))throw new InvalidOperationException("Pier missing ground "+p.zoneId+" "+pier.id);
                            if(pier.g>hit.point.y-.01f)throw new InvalidOperationException("Pier foot hangs above ground "+p.zoneId+" "+pier.id+" foot "+pier.g+" soil "+hit.point.y);
                            feet++;
                        }
                    }
                    foreach(var gate in (p.railBarriers??Array.Empty<RoaSectorSurface.RailStructure>()).Where(g=>g.kind!="tunnel"))
                    {
                        Vector3 direction=new Vector3(Mathf.Cos(gate.rotationY),0,Mathf.Sin(gate.rotationY)),side=new Vector3(-direction.z,0,direction.x);
                        foreach(bool surface in new[]{false,true})
                        {
                            if(surface&&Math.Abs(gate.g-gate.h)<1)continue;
                            foreach(float lane in new[]{-1.25f,0,1.25f})foreach(float radius in new[]{.4f,1.3f})
                            {
                                Vector3 centre=new Vector3(gate.x,0,gate.z)+side*lane;
                                centre.y=(surface?RoaSectorSurface.Height(p,relief,centre.x,centre.z,false,false):gate.h)+1.05f;
                                foreach(float sign in new[]{-1f,1f})
                                {
                                    Vector3 start=centre+direction*(sign*4);
                                    var hits=Physics.CapsuleCastAll(start-Vector3.up*.35f,start+Vector3.up*.35f,radius,-direction*sign,8);
                                    if(!hits.Any(hit=>hit.collider.name=="FreightLockedServiceGates"))throw new InvalidOperationException("Freight gate admits body "+p.zoneId+" "+gate.id+" surface="+surface+" radius="+radius+" lane="+lane);
                                    attempts++;
                                }
                            }
                            Vector3 eye=new Vector3(gate.x,0,gate.z);eye.y=(surface?gate.g:gate.h)+2.2f;
                            var camera=new GameObject("FreightClosureCamera").AddComponent<Camera>();camera.farClipPlane=1000;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.35f,.37f,.36f);
                            camera.transform.position=eye-direction*12+side*6;camera.transform.LookAt(eye);camera.fieldOfView=58;
                            foreach(Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))light.enabled=false;
                            RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.38f,.37f,.34f);
                            var sun=new GameObject("FreightClosureSun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.1f;sun.transform.rotation=Quaternion.Euler(52,-35,0);
                            string label=p.zoneId+"-"+gate.id+(surface?"-surface":"-floor");
                            KromkaSceneShot.Capture(camera,Path.Combine(output,label+"-desktop.png"),1280,720);KromkaSceneShot.Capture(camera,Path.Combine(output,label+"-mobile.png"),844,390);
                            Object.DestroyImmediate(camera.gameObject);Object.DestroyImmediate(sun.gameObject);
                        }
                        gates++;
                    }
                    foreach(var rail in p.railInfrastructure??Array.Empty<RoaSectorSurface.RailInfrastructure>())
                    {
                        var point=rail.points.FirstOrDefault(v=>v.kind=="viaduct"&&Math.Abs(v.x)<p.width/2-15&&Math.Abs(v.z)<p.depth/2-15&&Math.Abs(v.surfaceH-v.h)>8);
                        if(point==null)continue;
                        var player=new GameObject("OldFreightSaveRecovery");var body=player.AddComponent<CharacterController>();body.height=RoaGameBootstrap.PlayerHeight;RoaPlayerController.ConfigureAuthoritativeCollision(body);
                        var controller=player.AddComponent<RoaPlayerController>();float surface=RoaZoneReliefProjection.GroundHeightAt(point.x,point.z);
                        controller.TeleportToSafeSpawn(new Vector3(point.x,point.h+body.height/2,point.z));
                        surface=RoaZoneReliefProjection.GroundHeightAt(player.transform.position.x,player.transform.position.z);
                        if(Math.Abs(player.transform.position.y-body.height/2-surface)>2)throw new InvalidOperationException("Saved freight position not recovered to public surface "+p.zoneId+" at "+point.x+","+point.z+" floor="+point.h+" expected="+surface+" reached="+player.transform.position+" closed="+RoaSectorSurface.IsClosedFreightAt(point.x,point.z));
                        Object.DestroyImmediate(player);recovered++;break;
                    }
                    Debug.Log("[FREIGHT CLOSURE] Completed "+p.zoneId);
                }
                Debug.Log($"[FREIGHT CLOSURE] PASS: {gates} service gates, {attempts} bidirectional player/vehicle casts at both layers, {feet} grounded pier corners, {recovered} saved freight positions returned to public surface.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
