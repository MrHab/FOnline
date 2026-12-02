using System;
using System.Linq;
using Kromka;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCircuitEntranceGroundBake
    {
        public static void Apply()
        {
            string path=KromkaLocationSceneCatalog.ScenePath(RoaCircuitStairwell.LocationId);
            if(SceneManager.GetActiveScene().path!=path)EditorSceneManager.OpenScene(path);
            var room=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var ground=room.GroundRenderer;
            var door=RoaCircuitStairwell.FindDoor(ground);
            var mesh=ground.GetComponent<MeshFilter>().sharedMesh;
            var collider=ground.GetComponents<MeshCollider>().Single(c=>c.enabled && c.sharedMesh==mesh);
            if(door==null || AssetDatabase.GetAssetPath(mesh)!="Assets/Art/Kromka/RoomSurfaces/coreZone.asset")
                throw new InvalidOperationException("Missing Circuit doorway or authored room surface");
            Physics.SyncTransforms();
            bool Hit(float x,float z)=>collider.Raycast(new Ray(door.TransformPoint(new Vector3(x,3,z)),Vector3.down),out _,5);
            if(Hit(0,1))
            {
                var clipped=RoaCircuitStairwell.CutGround(mesh,ground.transform,door);
                if(clipped==mesh)throw new InvalidOperationException("The ground does not intersect the Circuit stairs");
                try
                {
                    collider.sharedMesh=null;
                    // Write through the Mesh API so a scene that already rendered
                    // this persistent subasset also refreshes its GPU index buffer.
                    mesh.Clear();
                    mesh.indexFormat=clipped.indexFormat;
                    mesh.vertices=clipped.vertices;
                    mesh.uv=clipped.uv;
                    mesh.normals=clipped.normals;
                    mesh.triangles=clipped.triangles;
                    mesh.bounds=clipped.bounds;
                    mesh.UploadMeshData(false);
                    collider.sharedMesh=mesh;
                    EditorUtility.SetDirty(mesh);
                    AssetDatabase.SaveAssetIfDirty(mesh);
                }
                finally{Object.DestroyImmediate(clipped);}
                Physics.SyncTransforms();
            }
            var area=RoaCircuitStairwell.Opening;
            foreach(float x in new[]{area.xMin+.01f,0,area.xMax-.01f})
                foreach(float z in new[]{area.yMin+.01f,1.5f,2f,3f,area.yMax-.01f})
                    if(Hit(x,z))throw new InvalidOperationException("Ground covers the Circuit stairs at "+x+", "+z);
            foreach(var at in new[]{new Vector2(0,area.yMin-.01f),new Vector2(0,area.yMax+.01f),
                new Vector2(area.xMin-.01f,2),new Vector2(area.xMax+.01f,2)})
                if(!Hit(at.x,at.y))throw new InvalidOperationException("Ground cut extends beyond the stairwell at "+at);
            Debug.Log("[CIRCUIT ENTRANCE] Stairwell clear; ground retained around all four edges.");
        }
    }
}
