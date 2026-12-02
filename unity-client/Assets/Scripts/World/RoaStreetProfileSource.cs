using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Immutable input meshes for repeatable local street bench grading.</summary>
    public sealed class RoaStreetProfileSource : MonoBehaviour
    {
#if UNITY_EDITOR
        public MeshFilter[] Targets=Array.Empty<MeshFilter>();
        public Mesh[] Originals=Array.Empty<Mesh>();
        public Transform[] Anchors=Array.Empty<Transform>();
        public Vector3[] OriginalPositions=Array.Empty<Vector3>();
#endif
    }
}
