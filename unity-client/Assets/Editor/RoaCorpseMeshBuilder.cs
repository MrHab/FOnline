#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using RealmOfAshes.Game;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCorpseMeshBuilder
    {
        const string Folder="Assets/Resources/RealmOfAshes/CorpseMeshes";
        [MenuItem("Realm of Ashes/Authoring/Build readable corpse mesh references")]
        public static void Run()
        {
            int code=0;
            try
            {
                if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play Mode first");
                var catalog=Resources.Load<RoaApocalypseModels>(RoaApocalypseModels.ResourcePath);
                if(catalog==null)throw new InvalidOperationException("Missing licensed model catalog");
                Directory.CreateDirectory(Folder);
                var objects=new HashSet<GameObject>();var serialized=new SerializedObject(catalog);var iterator=serialized.GetIterator();
                while(iterator.Next(true))if(iterator.propertyType==SerializedPropertyType.ObjectReference && iterator.objectReferenceValue is GameObject prefab)objects.Add(prefab);
                var meshes=new Dictionary<string,Mesh>();
                foreach(var prefab in objects)foreach(var skin in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if(skin.sharedMesh!=null)
                    {
                        string key=RoaCorpseMeshes.Key(skin.sharedMesh);
                        if(meshes.TryGetValue(key,out Mesh existing) && existing!=skin.sharedMesh)
                            throw new InvalidOperationException("Ambiguous authored corpse mesh key: "+key);
                        meshes[key]=skin.sharedMesh;
                    }
                var entries=new List<RoaCorpseMeshes.Entry>();
                var keys=new List<string>(meshes.Keys);keys.Sort(StringComparer.Ordinal);
                foreach(string key in keys)
                {
                    Mesh original=meshes[key];
                    if(!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(original,out string guid,out long id))
                        throw new InvalidOperationException("Non-authored mesh "+original.name);
                    string name=guid+"_"+id;string asset=Folder+"/"+name+".asset";
                    using(var source=MeshUtility.AcquireReadOnlyMeshData(original))
                    {
                        var writable=Mesh.AllocateWritableMeshData(1);var from=source[0];var to=writable[0];
                        to.SetVertexBufferParams(from.vertexCount,original.GetVertexAttributes());
                        for(int stream=0;stream<from.vertexBufferCount;stream++)from.GetVertexData<byte>(stream).CopyTo(to.GetVertexData<byte>(stream));
                        var indices=from.GetIndexData<byte>();
                        to.SetIndexBufferParams(indices.Length/(original.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16?2:4),original.indexFormat);
                        indices.CopyTo(to.GetIndexData<byte>());to.subMeshCount=from.subMeshCount;
                        for(int sub=0;sub<from.subMeshCount;sub++)to.SetSubMesh(sub,from.GetSubMesh(sub));
                        var copy=new Mesh{name=original.name};Mesh.ApplyAndDisposeWritableMeshData(writable,copy);
                        copy.bindposes=original.bindposes;copy.bounds=original.bounds;
                        if(copy.boneWeights.Length!=copy.vertexCount)throw new InvalidOperationException("Missing source skin weights: "+original.name);
                        Mesh existing=AssetDatabase.LoadAssetAtPath<Mesh>(asset);
                        if(existing==null)AssetDatabase.CreateAsset(copy,asset);
                        else {EditorUtility.CopySerialized(copy,existing);UnityEngine.Object.DestroyImmediate(copy);EditorUtility.SetDirty(existing);}
                    }
                    entries.Add(new RoaCorpseMeshes.Entry{key=key,path="RealmOfAshes/CorpseMeshes/"+name});
                }
                File.WriteAllText(Folder+"/catalog.json",JsonUtility.ToJson(new RoaCorpseMeshes.Catalog{entries=entries.ToArray()},true)+"\n");
                AssetDatabase.SaveAssets();AssetDatabase.Refresh();Debug.Log("CORPSE_MESH_REFERENCES="+entries.Count);
            }
            catch(Exception error){Debug.LogException(error);code=1;}
            if(Application.isBatchMode)EditorApplication.Exit(code);
        }
    }
}
#endif
