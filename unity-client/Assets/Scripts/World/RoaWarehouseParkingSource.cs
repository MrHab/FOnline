using System;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Canonical meshes survive scene reloads and repeated local grading.</summary>
    public sealed class RoaWarehouseParkingSource : MonoBehaviour
    {
        public MeshFilter[] Targets = Array.Empty<MeshFilter>();
        public Mesh[] OriginalMeshes = Array.Empty<Mesh>();
    }
}
