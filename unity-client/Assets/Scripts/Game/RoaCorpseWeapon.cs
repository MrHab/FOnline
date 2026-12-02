using System;
using System.Collections.Generic;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.Game
{
    /// <summary>Cosmetic drop only. Inventory, loot and item IDs remain on the server.</summary>
    sealed class RoaCorpseWeapon : IDisposable
    {
        readonly List<Renderer> _originals=new List<Renderer>();
        readonly List<bool> _hidden=new List<bool>();
        readonly List<Mesh> _meshes=new List<Mesh>();
        readonly List<Collider> _colliders=new List<Collider>();
        readonly List<(Collider weapon,Collider body)> _blockedContacts=new List<(Collider,Collider)>();
        readonly GameObject _visual;
        Vector3 _position;Quaternion _rotation;
        Vector3 _restPosition;Quaternion _restRotation;
        public Rigidbody Body { get; }
        public Transform Visual=>_visual.transform;
        public IEnumerable<Collider> Colliders=>_colliders;
        public bool Ready=>_originals.Count>0;
        public int ReleasedBodyContacts { get; private set; }
        public void BeginRestWindow(){_restPosition=Body.position;_restRotation=Body.rotation;}
        public bool WithinRestWindow=>Vector3.Distance(_restPosition,Body.position)<.008f && Quaternion.Angle(_restRotation,Body.rotation)<2;

        public RoaCorpseWeapon(Transform source,GameObject proxy,Transform owner,PhysicsMaterial material)
        {
            _visual=new GameObject("Dropped weapon visual");
            _visual.transform.SetParent(owner,false);
            _position=source.position;_rotation=source.rotation;
            _visual.transform.SetPositionAndRotation(_position,_rotation);
            proxy.transform.SetPositionAndRotation(_position,_rotation);
            Body=proxy.AddComponent<Rigidbody>();Body.mass=1.2f;
            Body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
            Body.solverIterations=16;Body.solverVelocityIterations=8;Body.maxDepenetrationVelocity=1;
            Body.linearDamping=.15f;Body.angularDamping=.3f;
            foreach(Renderer renderer in source.GetComponentsInChildren<Renderer>())
            {
                if(!renderer.enabled || renderer.forceRenderingOff)continue;
                Mesh mesh=null;
                if(renderer is SkinnedMeshRenderer skin)
                {mesh=new Mesh();skin.BakeMesh(mesh);_meshes.Add(mesh);}
                else if(renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter))mesh=filter.sharedMesh;
                if(mesh==null)continue;
                var copy=new GameObject(renderer.name);copy.transform.SetParent(_visual.transform,false);
                copy.transform.SetPositionAndRotation(renderer.transform.position,renderer.transform.rotation);
                copy.transform.localScale=renderer.transform.lossyScale;
                copy.AddComponent<MeshFilter>().sharedMesh=mesh;
                var visible=copy.AddComponent<MeshRenderer>();visible.sharedMaterials=renderer.sharedMaterials;
                visible.shadowCastingMode=renderer.shadowCastingMode;visible.receiveShadows=renderer.receiveShadows;
                // Reproduce each authored component, including physical mods,
                // with its original size. A box is only a collision approximation.
                var shape=new GameObject("Weapon shape");shape.transform.SetParent(proxy.transform,false);
                shape.transform.localPosition=copy.transform.localPosition;
                shape.transform.localRotation=copy.transform.localRotation;
                shape.transform.localScale=copy.transform.localScale;
                var box=shape.AddComponent<BoxCollider>();box.center=mesh.bounds.center;
                Vector3 size=mesh.bounds.size;
                box.size=new Vector3(Mathf.Max(.015f,size.x),Mathf.Max(.015f,size.y),Mathf.Max(.015f,size.z));
                box.sharedMaterial=material;box.contactOffset=.003f;_colliders.Add(box);
                _originals.Add(renderer);_hidden.Add(renderer.forceRenderingOff);renderer.forceRenderingOff=true;
            }
        }
        public void DeferBodyContact(Collider weapon,Collider body)
        {
            Physics.IgnoreCollision(weapon,body,true);_blockedContacts.Add((weapon,body));
        }
        public void ReleaseClearContacts()
        {
            for(int i=_blockedContacts.Count-1;i>=0;i--)
            {
                var pair=_blockedContacts[i];
                if(Physics.ComputePenetration(pair.weapon,pair.weapon.transform.position,pair.weapon.transform.rotation,
                    pair.body,pair.body.transform.position,pair.body.transform.rotation,out _,out _))continue;
                Physics.IgnoreCollision(pair.weapon,pair.body,false);_blockedContacts.RemoveAt(i);ReleasedBodyContacts++;
            }
        }
        public void UpdatePose(bool physical)
        {
            if(physical && Body!=null){_position=Body.position;_rotation=Body.rotation;}
            _visual.transform.SetPositionAndRotation(_position,_rotation);
            for(int i=0;i<_originals.Count;i++)if(_originals[i]!=null)_originals[i].forceRenderingOff=true;
        }
        public void Dispose()
        {
            for(int i=0;i<_originals.Count;i++)if(_originals[i]!=null)_originals[i].forceRenderingOff=_hidden[i];
            foreach(Mesh mesh in _meshes)Object.Destroy(mesh);
            Object.Destroy(_visual);
        }
    }
}
