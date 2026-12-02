using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>The authored rigid socket does not change when its weapon moves.</summary>
    public sealed class RoaAuthoredSocketPose
    {
        Transform _root,_socket;
        Matrix4x4 _inverse,_local;
        bool _fixed;
        public Matrix4x4 Inverse(Transform root,Transform socket)
        {
            Prepare(root,socket);
            return _fixed?_inverse:RigidInverse(root.worldToLocalMatrix*socket.localToWorldMatrix);
        }
        public Matrix4x4 Local(Transform root,Transform socket)
        {
            Prepare(root,socket);
            return _fixed?_local:root.worldToLocalMatrix*socket.localToWorldMatrix;
        }
        void Prepare(Transform root,Transform socket)
        {
            if(root!=_root||socket!=_socket)
            {
                _root=root;_socket=socket;_fixed=socket.IsChildOf(root);
                for(Transform up=socket;_fixed&&up!=null;up=up.parent)
                {
                    if(up.GetComponent<Animation>()!=null||up.GetComponent<Animator>()!=null)_fixed=false;
                    if(up==root)break;
                }
                if(_fixed){_local=root.worldToLocalMatrix*socket.localToWorldMatrix;_inverse=RigidInverse(_local);}
            }
        }
        static Matrix4x4 RigidInverse(Matrix4x4 local)
        {
            return Matrix4x4.TRS(local.GetColumn(3),local.rotation,Vector3.one).inverse;
        }
    }
}
