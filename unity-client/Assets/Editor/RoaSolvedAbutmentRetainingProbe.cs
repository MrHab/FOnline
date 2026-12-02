using System;
using System.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSolvedAbutmentRetainingProbe
    {
        [MenuItem("Realm of Ashes/Probes/Bounded dry abutment volumes")]
        public static void Run()
        {
            GameObject root=null;Material material=null;Mesh[] meshes=null;Mesh deckMesh=null,nativeMesh=null;
            try
            {
                var p=new RoaSectorSurface.Profile{zoneId="dry-fixture",width=100,depth=100,gain=160,hasGroundLattice=true,
                    groundLattice=new RoaSectorSurface.GroundLattice{geometryHash=new string('a',64),profileGeometryHash=new string('b',64)}};
                var bridge=new RoaSectorSurface.Route{id="test",style="metalService",halfWidth=3,points=new[]{P(-10,0,10),P(10,0,10)}};
                var source=new[]{P(0,0,0),P(0,1,0),P(1,0,2)};var ground=source.Select(q=>q.Vector).ToArray();int[] groundIds={0,1,2};
                RoaSolvedAbutmentRetaining.RibbonGeometry(bridge,out Vector3[] deck,out int[] deckIds);
                var data=Data(p,bridge,source);p.solvedAbutmentRetainingMeshes=new[]{data};p.bridges=new[]{bridge};
                void Validate()=>RoaSolvedAbutmentRetaining.Validate(p,bridge,data,ground,groundIds,deck,deckIds);
                Validate();int checks=1;
                void Reject(Action action,string message=null)
                {
                    bool rejected=false;try{action();}catch(InvalidOperationException e){rejected=message==null||e.Message.IndexOf(message,StringComparison.OrdinalIgnoreCase)>=0;}
                    if(!rejected)throw new InvalidOperationException("Invalid dry abutment fixture accepted or wrong guard: "+message);checks++;
                }
                string originalId=data.id,originalGeometry=data.geometryHash;data.id="changed-identity";Reject(Validate,"stale concrete geometry");data.id=originalId;data.geometryHash=originalGeometry;
                string hash=data.geometryHash;data.geometryHash=new string('0',64);Reject(Validate);data.geometryHash=hash;
                string groundHash=p.groundLattice.geometryHash;p.groundLattice.geometryHash=new string('c',64);Reject(Validate);p.groundLattice.geometryHash=groundHash;
                int[] faces=data.indices;data.indices=faces.Take(faces.Length-3).ToArray();data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);Reject(Validate);data.indices=faces;data.geometryHash=hash;
                data.sourceVertices[0].h+=.001f;data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);Reject(Validate,"exact saved indexed triangle");data.sourceVertices[0].h-=.001f;data.geometryHash=hash;
                data.sourceTriangleIds[0]=1;data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);Reject(Validate,"source triangle is absent");data.sourceTriangleIds[0]=0;data.geometryHash=hash;
                float thickness=data.thickness;data.thickness=0;data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);Reject(Validate);data.thickness=thickness;data.geometryHash=hash;
                var originalDeck=bridge.points;bridge.points=new[]{P(-10,0,1),P(10,0,1)};
                RoaSolvedAbutmentRetaining.RibbonGeometry(bridge,out deck,out deckIds);Reject(Validate,"actual ribbon triangle");bridge.points=originalDeck;
                RoaSolvedAbutmentRetaining.RibbonGeometry(bridge,out deck,out deckIds);
                // This real Float32 ribbon corner lies outside both source
                // rectangles. Checking only those rectangles accepted it.
                var curve=new RoaSectorSurface.Route{id="test",style="metalService",halfWidth=1,points=new[]{P(-10,0,0),P(0,0,0),P(0,10,0)}};
                var cornerSource=new[]{P(.65f,-.65f,2.3f),P(.69f,-.65f,2.38f),P(.65f,-.69f,2.3f)};
                var corner=Data(p,curve,cornerSource);RoaSolvedAbutmentRetaining.RibbonGeometry(curve,out Vector3[] curvedDeck,out int[] curvedIds);
                Reject(()=>RoaSolvedAbutmentRetaining.Validate(p,curve,corner,cornerSource.Select(q=>q.Vector).ToArray(),groundIds,curvedDeck,curvedIds),"actual ribbon triangle");
                root=new GameObject("BoundedDryAbutmentFixture");
                Shader shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");if(shader==null)throw new InvalidOperationException("Missing fixture shader");material=new Material(shader);
                deckMesh=new Mesh{name="FixtureActualRibbon"};deckMesh.vertices=deck;deckMesh.triangles=deckIds;deckMesh.RecalculateBounds();
                var deckObject=new GameObject("SectorBridge_"+bridge.id);deckObject.transform.SetParent(root.transform,false);deckObject.AddComponent<MeshFilter>().sharedMesh=deckMesh;
                meshes=RoaSolvedAbutmentRetaining.Build(root.transform,p,bridge,material,ground,groundIds);
                var collider=root.GetComponentInChildren<MeshCollider>();
                if(meshes.Length!=1||collider?.sharedMesh==null||collider.sharedMesh.triangles.Length!=24)throw new InvalidOperationException("Concrete volume or physical collider missing");checks++;
                Vector3 normal=Vector3.Cross(source[1].Vector-source[0].Vector,source[2].Vector-source[0].Vector).normalized;
                Physics.SyncTransforms();Vector3 centre=(source[0].Vector+source[1].Vector+source[2].Vector)/3;
                if(!collider.Raycast(new Ray(centre+normal*2,-normal),out RaycastHit hit,3)||Mathf.Abs(hit.distance-(2-data.cover))>.005f)throw new InvalidOperationException("Concrete face has no expected native ray contact");checks++;
                // Producer must also notice tiny source water wholly inside
                // one native face, away from the old seven sample positions.
                var seatBridge=new RoaSectorSurface.Route{id="test",style="metalService",halfWidth=3,points=new[]{P(0,0,10),P(10,0,10)}};
                p.foundations=new[]{new RoaSectorSurface.Foundation{id="test_abutment",shape="ellipse",x=0,z=0,halfX=2,halfZ=2,blend=.25f}};
                nativeMesh=new Mesh{name="FixtureActualNative"};nativeMesh.vertices=ground;nativeMesh.triangles=groundIds;nativeMesh.RecalculateBounds();
                var produced=RoaSolvedAbutmentRetainingProducer.BuildData(p,seatBridge,nativeMesh,(x,z)=>2*x);
                if(produced.Length!=1||!produced[0].bearingSeat||produced[0].sourceTriangleIds[0]!=0)throw new InvalidOperationException("Producer omitted actual indexed bearing seat");checks++;
                p.waterVertices=new[]{P(.20f,.20f,10),P(.22f,.20f,10),P(.20f,.22f,10)};p.waterIndices=groundIds;
                Reject(()=>RoaSolvedAbutmentRetainingProducer.BuildData(p,seatBridge,nativeMesh,(x,z)=>2*x),"actual source water");
                Debug.Log("[BOUNDED DRY ABUTMENT] PASS "+checks+" focused geometry/guard/physical-ray fixtures; no world scene acceptance.");
            }
            catch(Exception e){Debug.LogException(e);throw;}
            finally
            {
                if(root!=null)Object.DestroyImmediate(root);if(material!=null)Object.DestroyImmediate(material);
                foreach(var mesh in meshes??Array.Empty<Mesh>())if(mesh!=null)Object.DestroyImmediate(mesh);
                if(deckMesh!=null)Object.DestroyImmediate(deckMesh);if(nativeMesh!=null)Object.DestroyImmediate(nativeMesh);
            }
        }
        private static RoaSolvedAbutmentRetaining.MeshData Data(RoaSectorSurface.Profile p,RoaSectorSurface.Route bridge,RoaSectorSurface.Point[] source)
        {
            Vector3 normal=Vector3.Cross(source[1].Vector-source[0].Vector,source[2].Vector-source[0].Vector).normalized;
            var data=new RoaSolvedAbutmentRetaining.MeshData{schema=RoaSolvedAbutmentRetaining.Schema,id="test-a",bridge=bridge.id,end="a",ownerZoneId=p.zoneId,
                sourceGroundHash=p.groundLattice.geometryHash,sourceProfileHash=p.groundLattice.profileGeometryHash,thickness=.2f,cover=.015f,
                sourceVertices=source,sourceTriangleIds=new[]{0},vertices=source.Select(q=>From(q.Vector+normal*.015f)).Concat(source.Select(q=>From(q.Vector-normal*.2f))).ToArray(),
                indices=new[]{0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0}};
            data.geometryHash=RoaSolvedAbutmentRetaining.GeometryHash(data);return data;
        }
        private static RoaSectorSurface.Point P(float x,float z,float h)=>new RoaSectorSurface.Point{x=x,z=z,h=h};
        private static RoaSectorSurface.Point From(Vector3 v)=>P(v.x,v.z,v.y);
    }
}
