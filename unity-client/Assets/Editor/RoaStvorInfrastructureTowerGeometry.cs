#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Standalone authored guard tower without a signal mast or resized imported assets.</summary>
    public static class RoaStvorInfrastructureTowerGeometry
    {
        sealed class Parts
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>();
            readonly List<int> triangles = new List<int>();
            public void Box(Vector3 center, Vector3 size, Quaternion rotation)
            {
                var corners = new Vector3[8];
                for (int i = 0; i < 8; i++) corners[i] = center + rotation * new Vector3(
                    (i & 1) == 0 ? -size.x / 2 : size.x / 2,
                    (i & 2) == 0 ? -size.y / 2 : size.y / 2,
                    (i & 4) == 0 ? -size.z / 2 : size.z / 2);
                foreach (var face in new[] { new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },
                    new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 } })
                {
                    int start = vertices.Count;
                    for (int i = 0; i < 4; i++) { vertices.Add(corners[face[i]]); uv.Add(new Vector2(i == 1 || i == 2 ? 1 : 0, i >= 2 ? 1 : 0)); }
                    triangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                }
            }
            public void Box(Vector3 center, Vector3 size) => Box(center, size, Quaternion.identity);
            public void Beam(Vector3 a, Vector3 b, float width) => Box((a + b) / 2, new Vector3(width, (b - a).magnitude, width), Quaternion.FromToRotation(Vector3.up, b - a));
            public void Finish(GameObject parent, string name, Material material, Action<UnityEngine.Object> save)
            {
                var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
                save(mesh);
                var part = new GameObject(name); part.transform.SetParent(parent.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = part.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
            }
        }
        public static void Build(GameObject tower, Material concrete, Material metal, Material lightMetal, Func<float,float,float> ground, Action<UnityEngine.Object> save)
        {
            var frame = new Parts(); var deck = new Parts(); var footings = new Parts(); var roof = new Parts(); var windshield = new Parts();
            const float floor = 4.2f, rail = 5.35f;
            int foot = 0;
            foreach (float x in new[] { -1.03f, 1.03f }) foreach (float z in new[] { -1.03f, 1.03f })
            {
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                foreach(float dx in new[]{-.23f,0,.23f}) foreach(float dz in new[]{-.23f,0,.23f})
                {
                    var world=tower.transform.TransformPoint(new Vector3(x+dx,0,z+dz));
                    float h=ground(world.x,world.z)-tower.transform.position.y;
                    low=Mathf.Min(low,h); high=Mathf.Max(high,h);
                }
                float seat=high+.08f, bottom=low-.18f;
                if(seat>floor-1.5f)throw new InvalidOperationException("Tower feet exceed safe deck clearance");
                var center=new Vector3(x,(seat+bottom)/2,z);var size=new Vector3(.46f,seat-bottom,.46f);
                footings.Box(center,size);
                var support=new GameObject("TowerFoot_"+foot++);support.transform.SetParent(tower.transform,false);
                var foundation=support.AddComponent<BoxCollider>();foundation.center=center;foundation.size=size;
                var leg=support.AddComponent<BoxCollider>();leg.center=new Vector3(x,(seat+floor-.13f)/2,z);leg.size=new Vector3(.13f,floor-.13f-seat,.13f);
                frame.Box(new Vector3(x,seat+.025f,z),new Vector3(.28f,.05f,.28f));
                frame.Beam(new Vector3(x,seat,z),new Vector3(x,floor-.13f,z),.13f);
                frame.Beam(new Vector3(x,floor,z),new Vector3(x,6.5f,z),.075f);
            }
            // The removed signal mast leaves a complete usable deck.
            deck.Box(new Vector3(0,floor,0),new Vector3(2.6f,.14f,2.6f));
            foreach(float sign in new[]{-1f,1f})
            {
                frame.Beam(new Vector3(-1.14f,floor-.17f,sign*1.14f),new Vector3(1.14f,floor-.17f,sign*1.14f),.17f);
                frame.Beam(new Vector3(sign*1.14f,floor-.17f,-1.14f),new Vector3(sign*1.14f,floor-.17f,1.14f),.17f);
                // Three braced faces; the inward +X ladder face stays clear.
                frame.Beam(new Vector3(-1.03f,.6f,sign*1.03f),new Vector3(1.03f,floor-.3f,sign*1.03f),.065f);
                frame.Beam(new Vector3(1.03f,.6f,sign*1.03f),new Vector3(-1.03f,floor-.3f,sign*1.03f),.065f);
                foreach(float y in new[]{floor+.53f,rail})frame.Beam(new Vector3(-1.27f,y,sign*1.27f),new Vector3(1.27f,y,sign*1.27f),.055f);
            }
            frame.Beam(new Vector3(-1.03f,.6f,-1.03f),new Vector3(-1.03f,floor-.3f,1.03f),.065f);
            frame.Beam(new Vector3(-1.03f,.6f,1.03f),new Vector3(-1.03f,floor-.3f,-1.03f),.065f);
            foreach(float y in new[]{floor+.53f,rail})
            {
                frame.Beam(new Vector3(-1.27f,y,-1.27f),new Vector3(-1.27f,y,1.27f),.055f);
                frame.Beam(new Vector3(1.27f,y,-1.27f),new Vector3(1.27f,y,-.45f),.055f);
                frame.Beam(new Vector3(1.27f,y,.45f),new Vector3(1.27f,y,1.27f),.055f);
            }
            var ladderWorld=tower.transform.TransformPoint(new Vector3(1.48f,0,0));
            float ladderBottom=ground(ladderWorld.x,ladderWorld.z)-tower.transform.position.y+.12f;
            var ladder=new Parts();
            foreach(float z in new[]{-.34f,.34f})ladder.Beam(new Vector3(1.48f,ladderBottom,z),new Vector3(1.48f,floor+.85f,z),.06f);
            for(float y=ladderBottom+.18f;y<floor;y+=.28f)ladder.Beam(new Vector3(1.48f,y,-.34f),new Vector3(1.48f,y,.34f),.045f);
            ladder.Finish(tower,"InwardAccessLadder",lightMetal,save);
            // Lowest roof underside remains 2.1 m above the deck top.
            roof.Box(new Vector3(0,6.52f,0),new Vector3(3f,.1f,3f),Quaternion.Euler(-3,0,0));
            for(float z=-1.4f;z<=1.4f;z+=.2f)roof.Box(new Vector3(0,6.582f-z*.0524f,z),new Vector3(2.98f,.022f,.025f));
            windshield.Box(new Vector3(-1.245f,floor+.42f,0),new Vector3(.045f,.7f,2.5f));
            footings.Finish(tower,"FourGroundedFoundations",concrete,save);
            frame.Finish(tower,"IndependentGuardTowerFrame",metal,save);
            deck.Finish(tower,"CompleteGuardDeck",lightMetal,save);
            roof.Finish(tower,"GuardCanopy",metal,save);
            windshield.Finish(tower,"GuardWindshield",lightMetal,save);
        }
    }
}
#endif
