using UnityEngine;

namespace RealmOfAshes.Game
{
    // All active creature meshes retain their authored renderer frame.
    public static class RoaCorpseBindFrames
    {
        public static Matrix4x4 WorldFrame(SkinnedMeshRenderer skin)
        {
            return skin.transform.localToWorldMatrix;
        }

        public static void BakeLocal(SkinnedMeshRenderer skin,Mesh target)
        {
            skin.BakeMesh(target,false);
        }
    }
}
