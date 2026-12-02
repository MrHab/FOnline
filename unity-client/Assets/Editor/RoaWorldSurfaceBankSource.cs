#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Select the complete authored bank, including its small signs and approach.
    // Other locations continue to use the ordinary overview landmark selector.
    internal sealed class RoaWorldSurfaceBankSource : IDisposable
    {
        readonly Dictionary<MeshRenderer,Mesh> _meshes=new Dictionary<MeshRenderer,Mesh>();
        readonly Dictionary<Object,string> _borrowed=new Dictionary<Object,string>();
        readonly Dictionary<Object,bool> _dirty=new Dictionary<Object,bool>();
        readonly HashSet<MeshRenderer> _copied=new HashSet<MeshRenderer>();
        readonly List<MeshRenderer> _copies=new List<MeshRenderer>();
        readonly List<Mesh> _glyphs=new List<Mesh>();
        readonly List<GameObject> _frames=new List<GameObject>();
        readonly Dictionary<Transform,Transform> _parents=new Dictionary<Transform,Transform>();
        Transform _output;
        public static JObject LastProof {get;private set;}
        public IEnumerable<MeshRenderer> Copies=>_copies;
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Saved bank overview: "+reason);}
        void Borrow(Object value)
        {
            Need(value!=null,"missing borrowed source");
            if(!_borrowed.ContainsKey(value)){_borrowed.Add(value,Snapshot(value));_dirty.Add(value,EditorUtility.IsDirty(value));}
        }
        static string Snapshot(Object value)=>value is Mesh mesh?RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh):EditorJsonUtility.ToJson(value);
        void VerifyBorrowed()
        {
            foreach(var pair in _borrowed)
            {
                bool exists=pair.Key!=null,expectedDirty=_dirty[pair.Key],actualDirty=exists&&EditorUtility.IsDirty(pair.Key);
                // Preserve the original short-circuit predicate before collecting failure-only diagnostics.
                string actual=exists&&actualDirty==expectedDirty?Snapshot(pair.Key):null;
                if(exists&&actualDirty==expectedDirty&&actual==pair.Value)continue;
                bool snapshotAfterFailure=exists&&actual==null;if(snapshotAfterFailure)actual=Snapshot(pair.Key);
                string Hash(string value){if(value==null)return null;using var h=System.Security.Cryptography.SHA256.Create();return Convert.ToBase64String(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));}
                var changedKeys=new JArray();bool truncated=false;string diffError=null;
                try
                {
                    var before=JObject.Parse(pair.Value);var after=actual!=null?JObject.Parse(actual):new JObject();
                    foreach(string key in before.Properties().Select(v=>v.Name).Concat(after.Properties().Select(v=>v.Name)).Distinct(StringComparer.Ordinal).OrderBy(v=>v,StringComparer.Ordinal))
                        if(!JToken.DeepEquals(before[key],after[key])){if(changedKeys.Count<64)changedKeys.Add(key);else truncated=true;}
                }
                catch(Exception error){diffError=error.GetType().Name;}
                var component=exists?pair.Key as Component:null;
                var detail=new JObject{["type"]=pair.Key.GetType().FullName,["name"]=exists?pair.Key.name:null,
                    ["nativeId"]=exists?pair.Key.GetEntityId().ToString():null,["exists"]=exists,
                    ["path"]=component!=null?component.gameObject.scene.path:exists?AssetDatabase.GetAssetPath(pair.Key):null,
                    ["dirtyBefore"]=expectedDirty,["dirtyAfter"]=exists?new JValue(actualDirty):JValue.CreateNull(),
                    ["snapshotBeforeSHA256Base64"]=Hash(pair.Value),["snapshotAfterSHA256Base64"]=Hash(actual),
                    ["snapshotBeforeCharacters"]=pair.Value.Length,["snapshotAfterCharacters"]=actual!=null?new JValue(actual.Length):JValue.CreateNull(),
                    ["snapshotAfterCapturedAfterPredicateFailure"]=snapshotAfterFailure,["changedJsonKeys"]=changedKeys,["changedJsonKeysTruncated"]=truncated,["snapshotDiffUnavailable"]=diffError};
                Need(false,"borrowed source changed during bank copy: "+detail.ToString(Newtonsoft.Json.Formatting.None));
            }
        }
        public static RoaWorldSurfaceBankSource Preflight(RoaSectorSurface.Profile profile,Scene local)
        {
            if(profile.locationId!="sluiceCity")return null;
            Need(profile.zoneId=="z_08_13","unexpected bank sector");
            LastProof=null;
            var result=new RoaWorldSurfaceBankSource();
            try
            {
                var placed=local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)).ToArray();
                foreach(string id in new[]{"stvor_bank_entrance","stvor_bank_approach"})
                {
                    var roots=placed.Where(p=>p.StableObjectId==id).ToArray();Need(roots.Length==1,"authored root absent/duplicate: "+id);
                    var sources=roots[0].GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
                    Need(sources.Length>0,"authored root has no enabled renderers: "+id);
                    foreach(var renderer in sources)
                    {
                        Need(!result._meshes.ContainsKey(renderer)&&!renderer.forceRenderingOff&&!renderer.HasPropertyBlock()&&renderer.additionalVertexStreams==null
                            &&!renderer.isPartOfStaticBatch&&renderer.probeAnchor==null,"unsupported bank renderer state: "+renderer.name);
                        var lod=renderer.GetComponentInParent<LODGroup>();Need(lod==null||lod.GetLODs().Length==0,"bank LOD selection requires a separate policy");
                        var materials=renderer.sharedMaterials;Need(materials.Length>0&&materials.All(m=>m!=null&&EditorUtility.IsPersistent(m)
                            &&!EditorUtility.IsDirty(m)&&m.shader!=null),"saved clean materials required: "+renderer.name);
                        result.Borrow(renderer);foreach(var material in materials)result.Borrow(material);
                        int depth=0;for(var node=renderer.transform;node!=null;node=node.parent){Need(depth++<64,"bounded bank ancestor chain required");result.Borrow(node);}
                        var filter=renderer.GetComponent<MeshFilter>();Mesh mesh=filter!=null?filter.sharedMesh:null;
                        if(mesh!=null)
                        {
                            Need(EditorUtility.IsPersistent(mesh)&&!EditorUtility.IsDirty(mesh),"saved clean bank mesh required: "+renderer.name);
                            result.Borrow(mesh);
                        }
                        else
                        {
                            var text=renderer.GetComponent<TextMesh>();Need(text!=null,"bank renderer has no saved mesh or supported TextMesh: "+renderer.name);
                            result.Borrow(text);result.Borrow(text.font);if(text.font.material!=null)result.Borrow(text.font.material);
                            mesh=BuildStaticLettering(text,renderer);result._glyphs.Add(mesh);
                        }
                        result._meshes.Add(renderer,mesh);
                    }
                }
                result.VerifyBorrowed();
                LastProof=new JObject{["requiredEnabledRenderers"]=result._meshes.Count,["pureGlyphCandidates"]=result._glyphs.Count,
                    ["allGlyphsPreflightedBeforeSectorContainerMutation"]=true,["copiedEnabledRenderers"]=0,
                    ["boundsFitApplied"]=false,["fullBankPixelsAccepted"]=false};
                return result;
            }
            catch(Exception error){try{result.Dispose();}catch(Exception cleanup){throw new AggregateException(error,cleanup);}throw;}
        }
        public bool Contains(MeshRenderer source)=>_meshes.ContainsKey(source);
        public Mesh MeshFor(MeshRenderer source)=>_meshes[source];
        Transform ParentFor(Transform source,Transform output,int depth=0)
        {
            if(source==null)return output;
            Need(depth<64,"bounded bank ancestor chain required");
            if(_parents.TryGetValue(source,out var prior))return prior;
            Transform parent=ParentFor(source.parent,output,depth+1);var copy=new GameObject("BankFrame_"+source.name);
            _frames.Add(copy);copy.transform.SetParent(parent,false);copy.transform.localPosition=source.localPosition;
            copy.transform.localRotation=source.localRotation;copy.transform.localScale=source.localScale;
            _parents.Add(source,copy.transform);return copy.transform;
        }
        public void PlaceAndRecord(MeshRenderer source,GameObject child,Transform output)
        {
            Need(_meshes.ContainsKey(source)&&_copied.Add(source),"unknown or duplicate required source");
            Need(_output==null||_output==output,"one bank output root required");_output=output;
            child.transform.SetParent(ParentFor(source.transform.parent,output),false);
            child.transform.localPosition=source.transform.localPosition;child.transform.localRotation=source.transform.localRotation;
            child.transform.localScale=source.transform.localScale;
            var renderer=child.GetComponent<MeshRenderer>();Need(renderer!=null&&child.GetComponent<MeshFilter>().sharedMesh==_meshes[source]
                &&renderer.sharedMaterials.SequenceEqual(source.sharedMaterials),"bank mesh/material copy differs");
            renderer.sortingLayerID=source.sortingLayerID;renderer.sortingOrder=source.sortingOrder;_copies.Add(renderer);
        }
        public void Complete()
        {
            Need(_copied.Count==_meshes.Count&&_meshes.Keys.All(_copied.Contains),"an enabled authored bank renderer was omitted");
            VerifyBorrowed();LastProof["copiedEnabledRenderers"]=_copied.Count;LastProof["completeSourceClosureCopiedBeforeMerge"]=true;
        }
        // Called only after successful merge; the sector generation scope now owns the glyphs.
        public void TransferGeneratedMeshes(Action<Mesh> takeOwnership)
        {
            if(takeOwnership==null)throw new ArgumentNullException(nameof(takeOwnership));
            foreach(var glyph in _glyphs)takeOwnership(glyph);
            _glyphs.Clear();
        }
        public void Dispose()
        {
            var failures=new List<Exception>();
            foreach(var frame in _frames.AsEnumerable().Reverse())try{if(frame!=null)Object.DestroyImmediate(frame);}catch(Exception error){failures.Add(error);}
            // The ordinary baker owns saved subassets. Only unsaved transient
            // candidates belong to this preflight and may be destroyed here.
            foreach(var glyph in _glyphs)try{if(glyph!=null&&!EditorUtility.IsPersistent(glyph))Object.DestroyImmediate(glyph);}catch(Exception error){failures.Add(error);}
            _frames.Clear();_glyphs.Clear();_parents.Clear();_copies.Clear();_meshes.Clear();_borrowed.Clear();_dirty.Clear();_copied.Clear();
            if(failures.Count>0)throw new AggregateException("Bank preflight owned cleanup failed",failures);
        }
        static float FloatField(SerializedObject source,string name)
        {
            var field=source.FindProperty(name);Need(field!=null&&field.propertyType==SerializedPropertyType.Float,"native float font field unavailable: "+name);
            float value=field.floatValue;Need(!float.IsNaN(value)&&!float.IsInfinity(value),"nonfinite native font metric");return value;
        }
        // Geometry proven against native TextMesh at 1920x1080 and 1280x720.
        // The renderer bounds are a validation oracle, never a scale target.
        internal static Mesh BuildStaticLettering(TextMesh text,MeshRenderer renderer)
        {
            Need(text!=null&&text.font!=null&&text.text=="\u0411\u0410\u041d\u041a"&&!text.font.dynamic&&text.fontSize==0
                &&text.fontStyle==FontStyle.Normal&&text.anchor==TextAnchor.MiddleCenter&&text.alignment==TextAlignment.Center
                &&text.offsetZ==0&&text.lineSpacing==1&&text.characterSize>0,"only the saved static bank caption/layout is supported");
            Need(AssetDatabase.GetAssetPath(text.font)=="Assets/Art/Kromka/StvorSigns/SignFont.ttf"&&!EditorUtility.IsDirty(text.font),"saved bank font identity/state changed");
            Need(renderer.sharedMaterials.Length==1&&renderer.sharedMaterial!=null&&renderer.sharedMaterial.shader!=null
                &&renderer.sharedMaterial.shader.name=="Realm of Ashes/Siege One Sided Text"&&text.font.material!=null
                &&renderer.sharedMaterial.mainTexture==text.font.material.mainTexture,"saved bank lettering shader/atlas differs");
            using var serialized=new SerializedObject(text.font);
            float rawSize=FloatField(serialized,"m_FontSize"),rawLine=FloatField(serialized,"m_LineSpacing"),rawAscent=FloatField(serialized,"m_Ascent"),pixelScale=FloatField(serialized,"m_PixelScale");
            Need(rawSize==64&&text.font.fontSize==64&&pixelScale==.1f,"saved imported font size/native pixel scale differs");
            float designAscent=1069f/1000f,designLine=1362f/1000f;
            bool normalized=rawAscent==designAscent&&rawLine==designLine,pixels=rawAscent==designAscent*rawSize&&rawLine==designLine*rawSize;
            Need(normalized!=pixels,"native float metrics do not match the supported source font");
            float ascent=normalized?rawAscent*rawSize:rawAscent,line=normalized?rawLine*rawSize:rawLine;
            float scale=text.characterSize*pixelScale,baseline=line*.5f-ascent,advance=0;
            var infos=new List<CharacterInfo>();foreach(char letter in text.text)
            {
                Need(text.font.GetCharacterInfo(letter,out CharacterInfo info,0,FontStyle.Normal),"saved static glyph absent");infos.Add(info);
                advance+=JObject.Parse(JsonUtility.ToJson(info)).Value<float>("width");
            }
            var logical=new Vector3(advance*scale,line*scale,0);
            Need((logical-renderer.localBounds.size).sqrMagnitude<1e-12f&&renderer.localBounds.center.sqrMagnitude<1e-12f,"native TextMesh logical bounds differ; no bounds fitting");
            var vertices=new List<Vector3>();var uv=new List<Vector2>();var colors=new List<Color32>();var indices=new List<int>();float pen=-advance*.5f;
            foreach(var info in infos)
            {
                var backing=JObject.Parse(JsonUtility.ToJson(info));var rect=(JObject)backing["vert"];
                float x=rect.Value<float>("x"),y=rect.Value<float>("y"),w=rect.Value<float>("width"),h=rect.Value<float>("height");Need(w>0&&h<0,"saved glyph rectangle orientation changed");int at=vertices.Count;
                vertices.Add(new Vector3((pen+x)*scale,(baseline+y+h)*scale,0));vertices.Add(new Vector3((pen+x+w)*scale,(baseline+y+h)*scale,0));
                vertices.Add(new Vector3((pen+x)*scale,(baseline+y)*scale,0));vertices.Add(new Vector3((pen+x+w)*scale,(baseline+y)*scale,0));
                uv.Add(info.uvBottomLeft);uv.Add(info.uvBottomRight);uv.Add(info.uvTopLeft);uv.Add(info.uvTopRight);
                indices.AddRange(new[]{at,at+2,at+1,at+1,at+2,at+3});for(int i=0;i<4;i++)colors.Add(text.color);pen+=backing.Value<float>("width");
            }
            var mesh=new Mesh{name="SavedBank_StaticFloatLettering"};
            try{mesh.SetVertices(vertices);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.SetNormals(Enumerable.Repeat(Vector3.back,vertices.Count).ToList());mesh.RecalculateBounds();return mesh;}
            catch{Object.DestroyImmediate(mesh);throw;}
        }
    }
}
#endif
