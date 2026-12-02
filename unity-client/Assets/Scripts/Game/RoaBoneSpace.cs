using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Preserves procedural and weapon axes when clips run on native bones.</summary>
    public static class RoaBoneSpace
    {
        private struct Axes
        {
            public Quaternion Offset, ParentInverse;
            public Vector3 NativePosition, ScaleRatio;
            public Vector3 CharacterRestPosition;
            public Quaternion CharacterRestRotation;
        }
        private static readonly Dictionary<Transform, Axes> Offsets = new Dictionary<Transform, Axes>();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => Offsets.Clear();
        public static void Register(Transform bone, Transform source, Quaternion sourceToNative,Transform frame)
        {
            Vector3 a=source.lossyScale,b=bone.lossyScale;
            Offsets[bone] = new Axes { Offset=sourceToNative,
                ParentInverse=Quaternion.Inverse(bone.parent.rotation)*source.parent.rotation,
                NativePosition=bone.localPosition,
                CharacterRestPosition=frame.InverseTransformPoint(bone.position),
                CharacterRestRotation=Quaternion.Inverse(frame.rotation)*bone.rotation,
                ScaleRatio=new Vector3(a.x/b.x,a.y/b.y,a.z/b.z) };
        }
        public static bool TryRestPose(Transform bone,out Vector3 position,out Quaternion rotation)
        {
            if(bone!=null && Offsets.TryGetValue(bone,out Axes axes))
            { position=axes.CharacterRestPosition;rotation=axes.CharacterRestRotation;return true; }
            position=Vector3.zero;rotation=Quaternion.identity;return false;
        }
        public static void Remove(Transform bone) { if (!ReferenceEquals(bone, null)) Offsets.Remove(bone); }
        public static Quaternion LocalDelta(Transform bone, Quaternion delta) => Offsets.TryGetValue(bone, out Axes axes)
            ? Quaternion.Inverse(axes.Offset) * delta * axes.Offset : delta;
        public static Quaternion LocalRotation(Transform bone, Quaternion source) => Offsets.TryGetValue(bone,out Axes axes)
            ? axes.ParentInverse*source*axes.Offset : source;
        public static Vector3 LocalPosition(Transform bone,Vector3 source) => Offsets.TryGetValue(bone,out Axes axes)
            ? axes.NativePosition : source; // Grip translations must not replace authored native limb lengths.
        public static Quaternion NativeRotation(Transform bone,Quaternion source) => Offsets.TryGetValue(bone,out Axes axes) ? source*axes.Offset : source;
        public static void AddLocal(Transform bone, Quaternion delta)
        {
            if (bone != null) bone.localRotation *= LocalDelta(bone, delta);
        }
        public static Matrix4x4 LegacyWorld(Transform bone) => Offsets.TryGetValue(bone, out Axes axes)
            ? Matrix4x4.TRS(bone.position,bone.rotation*Quaternion.Inverse(axes.Offset),Vector3.Scale(bone.lossyScale,axes.ScaleRatio)) : bone.localToWorldMatrix;
        public static Transform Find(Transform root, string key)
        {
            if (root == null) return null;
            if (root.name == key || RoaApocalypseCharacterSkin.RetargetKey(root, true) == key) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = Find(root.GetChild(i), key);
                if (found != null) return found;
            }
            return null;
        }
    }
}
