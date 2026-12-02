#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Behavior of the actual route painter on translated prepared ground, with real deck/collider snapshots.</summary>
    public static class RoaRoadPaintFrameProbe
    {
        const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
        static void Need(bool yes,string reason){if(!yes)throw new InvalidOperationException("Translated road paint fixture: "+reason);}
        static void Set(RoaLocalTerrain painter,string name,object value)=>typeof(RoaLocalTerrain).GetField(name,Fields).SetValue(painter,value);
        static Mesh Plane(string name,float minX,float maxX,float minZ,float maxZ)
        {
            var mesh=new Mesh{name=name,vertices=new[]{new Vector3(minX,0,minZ),new Vector3(minX,0,maxZ),new Vector3(maxX,0,minZ),new Vector3(maxX,0,maxZ)},triangles=new[]{0,1,2,2,1,3}};
            mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }
        public static JObject Verify()
        {
            const int side=65;const float span=20;var rows=new JArray();GameObject owner=null;Mesh ground=null,deck=null;
            try
            {
                var source=RoaSectorSurface.Find("z_12_02");Need(source!=null,"actual profile missing");var bridge=source.bridges.First(b=>b.style!="railViaduct");
                owner=new GameObject("RoadPaintTranslatedGroundFixture");owner.transform.SetPositionAndRotation(new Vector3(11,6,-13),Quaternion.Euler(0,23,0));
                var location=owner.AddComponent<RoaUnityLocationScene>();var groundObject=new GameObject("ActualGround");groundObject.transform.SetParent(owner.transform,false);groundObject.transform.localPosition=new Vector3(0,-.3f,0);
                ground=Plane("UnchangedGround",-10,10,-10,10);groundObject.AddComponent<MeshFilter>().sharedMesh=ground;var groundRenderer=groundObject.AddComponent<MeshRenderer>();groundObject.AddComponent<MeshCollider>().sharedMesh=ground;location.Configure(source.locationId,null,groundRenderer,true);
                var deckObject=new GameObject("SectorBridge_"+bridge.id);deckObject.transform.SetParent(owner.transform,false);deckObject.transform.localPosition=new Vector3(0,-.3f,0);deck=Plane("ActualCoplanarDeck",-3,3,-3,3);deckObject.AddComponent<MeshFilter>().sharedMesh=deck;var deckRenderer=deckObject.AddComponent<MeshRenderer>();deckObject.AddComponent<MeshCollider>().sharedMesh=deck;
                var painter=owner.AddComponent<RoaLocalTerrain>();Set(painter,"<GroundRenderer>k__BackingField",groundRenderer);Set(painter,"_visualWidth",span);Set(painter,"_visualDepth",span);Set(painter,"_textureSize",side);
                var profile=new RoaSectorSurface.Profile{zoneId="translatedPaintFixture",locationId="translatedPaintFixture",width=span,depth=span,roads=new[]{new RoaSectorSurface.Route{id="fixtureTrack",type="track",halfWidth=1.5f,a=new RoaSectorSurface.Point{x=-9,z=0},b=new RoaSectorSurface.Point{x=9,z=0}}}};
                var originalVertices=ground.vertices;var originalNormals=ground.normals;var originalIndices=ground.triangles;var originalMatrix=groundObject.transform.localToWorldMatrix;
                var method=typeof(RoaLocalTerrain).GetMethod("PaintSectorRoutes",Fields);Need(method!=null,"actual painter unavailable");
                foreach(string mode in new[]{"coplanarDryDeck","noDeckControl","dryUnderpassControl"})
                {
                    deckRenderer.enabled=mode!="noDeckControl";deckObject.transform.localPosition=new Vector3(0,mode=="dryUnderpassControl"?3:-.3f,0);
                    var basePixel=new Color32(207,163,101,255);var pixels=Enumerable.Repeat(basePixel,side*side).ToArray();var mask=Enumerable.Repeat(new Color32(0,17,23,255),side*side).ToArray();Set(painter,"_maskPixels",mask);
                    method.Invoke(painter,new object[]{pixels,profile});int centre=(side/2)*side+side/2;bool deckSuppressed=mode=="coplanarDryDeck";
                    Need(deckSuppressed?mask[centre].r==0:mask[centre].r>240,"incorrect actual R layer "+mode);
                    Need(deckSuppressed?pixels[centre].Equals(basePixel):!pixels[centre].Equals(basePixel),"incorrect actual albedo "+mode);
                    // Exclusion must remain local to the deck, preserving dry approaches.
                    int approach=(side/2)*side+6;Need(mask[approach].r>240&&!pixels[approach].Equals(basePixel),"approach lost "+mode);
                    Need(mask.All(v=>v.g==17&&v.b==23&&v.a==255),"other channels changed");
                    rows.Add(new JObject{["mode"]=mode,["centreR"]=mask[centre].r,["centreAlbedoUnchanged"]=pixels[centre].Equals(basePixel),["approachR"]=mask[approach].r});
                }
                Need(ground.vertices.SequenceEqual(originalVertices)&&ground.normals.SequenceEqual(originalNormals)&&ground.triangles.SequenceEqual(originalIndices)&&groundObject.transform.localToWorldMatrix==originalMatrix,"actual ground changed");
                Need(groundObject.GetComponent<MeshCollider>().sharedMesh==ground&&groundObject.GetComponent<MeshFilter>().sharedMesh==ground,"ground collider pairing changed");
                return new JObject{["status"]="PASS",["actualPaintSectorRoutesInvoked"]=true,["groundTranslationY"]=-.3,["ownerTranslatedAndRotated"]=true,["dryDeckCoplanar"]=true,["groundGeometryAndColliderUnchanged"]=true,["cases"]=rows};
            }
            finally{if(owner!=null)Object.DestroyImmediate(owner);if(ground!=null)Object.DestroyImmediate(ground);if(deck!=null)Object.DestroyImmediate(deck);}
        }
        public static void Run()
        {
            string file="D:/FOnline-work-runtime/world-road-cleanup/translated-ground-paint-fixture.json";
            try{var result=Verify();File.WriteAllText(file,result.ToString());Debug.Log("[ROAD PAINT FRAME] "+result);if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception e){File.WriteAllText(file,new JObject{["status"]="FAIL",["error"]=e.ToString()}.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
