using System;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed class RoaWeaponModificationModels : ScriptableObject
    {
        [Serializable]
        public sealed class Part
        {
            public string id;
            public GameObject prefab;
            public string nodePath;
        }
        public Part[] parts;
        private static RoaWeaponModificationModels _instance;
        public static Part Find(string id)
        {
            if (_instance == null) _instance = Resources.Load<RoaWeaponModificationModels>("RealmOfAshes/WeaponModificationModels");
            if (_instance?.parts == null) return null;
            foreach (Part part in _instance.parts) if (part.id == id) return part;
            return null;
        }
    }
}
