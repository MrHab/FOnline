#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // A sector's geometry is built in memory before the persistent destination is touched.
    // Own all generated objects, including those allocated before their Save call.
    internal sealed class RoaWorldSurfacePendingAssets : IDisposable
    {
        readonly string _path;
        readonly List<Object> _owned=new List<Object>();
        readonly HashSet<Object> _ownedSet=new HashSet<Object>();
        readonly List<Object> _saved=new List<Object>();
        bool _published;
        public RoaWorldSurfacePendingAssets(string path)
        {
            if(string.IsNullOrEmpty(path)||!path.StartsWith("Assets/",StringComparison.Ordinal)||!path.EndsWith(".asset",StringComparison.Ordinal))
                throw new ArgumentException("A generated project asset destination is required",nameof(path));
            _path=path;
        }
        public void Own(Object value)
        {
            if(value==null)throw new ArgumentNullException(nameof(value));
            if(EditorUtility.IsPersistent(value))throw new InvalidOperationException("Cannot take ownership of a saved source: "+value.name);
            if(_ownedSet.Add(value))_owned.Add(value);
        }
        public void Save(Object value)
        {
            Own(value);
            if(!_saved.Contains(value))_saved.Add(value);
        }
        public Mesh Publish(string containerName)
        {
            if(_published)throw new InvalidOperationException("Sector assets already published");
            if(_saved.Any(o=>o==null||EditorUtility.IsPersistent(o)))throw new InvalidOperationException("Generated candidate changed before publication");
            var old=AssetDatabase.LoadAllAssetsAtPath(_path);
            var main=AssetDatabase.LoadAssetAtPath<Mesh>(_path);
            if(old.Length>0&&(main==null||old.Any(o=>o==null||EditorUtility.IsDirty(o))))
                throw new InvalidOperationException("Refusing to replace a dirty or unsupported saved sector: "+_path);
            if(old.Length==0&&(File.Exists(_path)||File.Exists(_path+".meta")))
                throw new InvalidOperationException("Unimported destination requires explicit recovery: "+_path);
            bool created=false;
            try
            {
                if(main==null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    main=new Mesh{name=containerName};
                    AssetDatabase.CreateAsset(main,_path);created=true;
                }
                foreach(var value in _saved)
                {
                    AssetDatabase.AddObjectToAsset(value,main);
                    if(!EditorUtility.IsPersistent(value)||AssetDatabase.GetAssetPath(value)!=_path)
                        throw new InvalidOperationException("Native attachment did not persist generated object: "+value.name);
                }
            }
            catch
            {
                // Prior subassets are still live. Undo only additions owned by this generation.
                foreach(var value in _saved)
                    if(value!=null&&AssetDatabase.GetAssetPath(value)==_path)Object.DestroyImmediate(value,true);
                if(created||(old.Length==0&&main!=null&&AssetDatabase.GetAssetPath(main)==_path))AssetDatabase.DeleteAsset(_path);
                else if(old.Length==0&&main!=null&&!EditorUtility.IsPersistent(main))Object.DestroyImmediate(main);
                throw;
            }
            // Geometry creation, validation, bank cleanup and new-object attachment all succeeded.
            // A forced process termination during this final native publication still needs the
            // caller's durable backup/recovery protocol; this class is not a crash journal.
            _published=true;
            foreach(var value in old)if(value!=main)Object.DestroyImmediate(value,true);
            return main;
        }
        public void Dispose()
        {
            foreach(var value in _owned.AsEnumerable().Reverse())
                if(value!=null&&!EditorUtility.IsPersistent(value))Object.DestroyImmediate(value);
            _owned.Clear();_ownedSet.Clear();_saved.Clear();
        }
    }
}
#endif
