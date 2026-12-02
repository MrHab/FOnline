using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;
using TMPro;

namespace RealmOfAshes.Game
{
    /// <summary>A shared UI mesh for the crowd's health bars.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class RoaNameplateBatchGraphic : MaskableGraphic
    {
        public Texture Texture;
        public override Texture mainTexture => Texture != null ? Texture : Texture2D.whiteTexture;
        private struct Draw
        {
            public UIVertex[] Vertices;
            public int[] Indices;
            public Vector2 Position;
            public float Alpha,Fraction,MinX,MinUv;
        }
        private readonly List<Draw> _draws = new List<Draw>(1024);
        private int _vertexCount,_triangleVertices;
        private RoaNameplateBatchGraphic _overflow;
        private Mesh _mesh;
        private struct MovingVertex { public Vector3 Position; public Color32 Color; }
        private struct FixedVertex { public Vector3 Normal; public Vector4 Tangent,Uv0,Uv1; }
        private MovingVertex[] _moving;
        private FixedVertex[] _fixed;
        private static readonly VertexAttributeDescriptor[] Layout={
            new VertexAttributeDescriptor(VertexAttribute.Position,VertexAttributeFormat.Float32,3,0),
            new VertexAttributeDescriptor(VertexAttribute.Color,VertexAttributeFormat.UNorm8,4,0),
            new VertexAttributeDescriptor(VertexAttribute.Normal,VertexAttributeFormat.Float32,3,1),
            new VertexAttributeDescriptor(VertexAttribute.Tangent,VertexAttributeFormat.Float32,4,1),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,4,1),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord1,VertexAttributeFormat.Float32,4,1)};
        private const MeshUpdateFlags UploadFlags=MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices;
        private ushort[] _indices;
        private int _gpuVertexCapacity,_gpuIndexCapacity;
        private int _lastVertexCount=-1;
        private readonly List<Draw> _previous=new List<Draw>(1024);
        public int TriangleVertices => _triangleVertices;
        public void Begin() { _draws.Clear(); _vertexCount=_triangleVertices=0; if(_overflow!=null)_overflow.Begin(); }
        public void Append(UIVertex[] template,int[] indices, Vector2 position, float alpha, float fraction, float minX, float minUv)
        {
            if(_vertexCount+template.Length>60000)
            {
                if(_overflow==null)
                {
                    var child=new GameObject("Additional plate mesh",typeof(RectTransform));var rect=(RectTransform)child.transform;
                    rect.SetParent(rectTransform.parent,false);rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.pivot=Vector2.zero;rect.offsetMin=rect.offsetMax=Vector2.zero;
                    _overflow=child.AddComponent<RoaNameplateBatchGraphic>();_overflow.Texture=Texture;_overflow.material=material;_overflow.raycastTarget=false;
                }
                _overflow.Append(template,indices,position,alpha,fraction,minX,minUv);return;
            }
            _draws.Add(new Draw{Vertices=template,Indices=indices,Position=position,Alpha=alpha,Fraction=fraction,MinX=minX,MinUv=minUv});
            _vertexCount+=template.Length;_triangleVertices+=indices.Length;
        }
        public void End() { SetVerticesDirty(); if(_overflow!=null)_overflow.End(); }
        protected override void UpdateGeometry()
        {
            using(GeometryMarker.Auto())UpdateBatchGeometry();
        }
        static readonly Unity.Profiling.ProfilerMarker GeometryMarker=new Unity.Profiling.ProfilerMarker("ROA.PlateGeometry");
        static readonly Unity.Profiling.ProfilerMarker UploadMarker=new Unity.Profiling.ProfilerMarker("ROA.PlateUpload");
        static readonly Unity.Profiling.ProfilerMarker BindMarker=new Unity.Profiling.ProfilerMarker("ROA.PlateBind");
        void UpdateBatchGeometry()
        {
            if(_mesh==null){_mesh=new Mesh{name="Shared actor UI mesh"};_mesh.MarkDynamic();}
            bool grewVertices=false;
            bool topology=_moving==null || _lastVertexCount!=_vertexCount || _previous.Count!=_draws.Count;
            bool uvChanged=topology;
            if(!topology)for(int i=0;i<_draws.Count;i++)
            {
                Draw a=_draws[i],b=_previous[i];
                if(a.Vertices!=b.Vertices || a.Indices!=b.Indices){topology=true;uvChanged=true;break;}
                if(a.Fraction!=b.Fraction)uvChanged=true;
            }
            if(topology)
            {
                if(_moving==null || _moving.Length<_vertexCount)
                {
                    int capacity=Mathf.NextPowerOfTwo(Mathf.Max(4,_vertexCount));
                    _moving=new MovingVertex[capacity];_fixed=new FixedVertex[capacity];
                }
                if(_indices==null || _indices.Length<_triangleVertices)_indices=new ushort[Mathf.NextPowerOfTwo(Mathf.Max(6,_triangleVertices))];
                // Keep native buffers when labels enter/leave the viewport or change order.
                // Only the active index range is drawn; spare vertices are never referenced.
                if(_gpuVertexCapacity<_vertexCount)
                {
                    _gpuVertexCapacity=Mathf.Min(60000,_moving.Length);
                    _mesh.SetVertexBufferParams(_gpuVertexCapacity,Layout);
                    grewVertices=true;
                }
                if(_gpuIndexCapacity<_triangleVertices)
                {
                    _gpuIndexCapacity=_indices.Length;
                    _mesh.SetIndexBufferParams(_gpuIndexCapacity,IndexFormat.UInt16);
                }
            }
            int at=0,triangle=0;
            foreach(Draw draw in _draws)
            {
                int offset=at;
                for(int v=0;v<draw.Vertices.Length;v++)
                {
                    ref readonly UIVertex vertex=ref draw.Vertices[v];
                    _moving[at].Position=new Vector3(draw.MinX+(vertex.position.x-draw.MinX)*draw.Fraction+draw.Position.x,
                        vertex.position.y+draw.Position.y,vertex.position.z);
                    Color32 color=vertex.color;color.a=(byte)Mathf.RoundToInt(color.a*draw.Alpha);_moving[at].Color=color;
                    if(uvChanged)
                    {
                        Vector4 uv=vertex.uv0;uv.x=draw.MinUv+(uv.x-draw.MinUv)*draw.Fraction;
                        _fixed[at].Uv0=uv;_fixed[at].Uv1=vertex.uv1;
                    }
                    if(topology){_fixed[at].Normal=vertex.normal;_fixed[at].Tangent=vertex.tangent;}
                    at++;
                }
                if(topology)foreach(int index in draw.Indices)_indices[triangle++]=checked((ushort)(offset+index));
            }
            if(_vertexCount>0)
            {
                int uploadCount=grewVertices?_gpuVertexCapacity:_vertexCount;
                using(UploadMarker.Auto())
                {
                    _mesh.SetVertexBufferData(_moving,0,0,uploadCount,0,UploadFlags);
                    if(uvChanged)_mesh.SetVertexBufferData(_fixed,0,0,uploadCount,1,UploadFlags);
                }
            }
            Rect rect=rectTransform.rect;
            var bounds=new Bounds(rect.center,new Vector3(rect.width+2048,rect.height+2048,2));
            bool boundsChanged=_mesh.bounds!=bounds;
            _mesh.bounds=bounds;
            if(topology||boundsChanged)
            {
                if(topology&&_triangleVertices>0)_mesh.SetIndexBufferData(_indices,0,0,_triangleVertices,UploadFlags);
                if(_mesh.subMeshCount!=1)_mesh.subMeshCount=1;
                _mesh.SetSubMesh(0,new SubMeshDescriptor(0,_triangleVertices,MeshTopology.Triangles)
                    {firstVertex=0,vertexCount=_vertexCount,bounds=bounds},UploadFlags);
            }
            using(BindMarker.Auto())canvasRenderer.SetMesh(_mesh);
            _previous.Clear();_previous.AddRange(_draws);
            _lastVertexCount=_vertexCount;
        }
        protected override void OnDestroy()
        {
            if(_mesh!=null){if(Application.isPlaying)Destroy(_mesh);else DestroyImmediate(_mesh);}
            base.OnDestroy();
        }
        protected override void OnPopulateMesh(VertexHelper helper)
        {
            helper.Clear();
            foreach(Draw draw in _draws)
            {
                int offset=helper.currentVertCount;
                for(int i=0;i<draw.Vertices.Length;i++)
                {
                    UIVertex vertex=draw.Vertices[i];
                    vertex.position.x=draw.MinX+(vertex.position.x-draw.MinX)*draw.Fraction+draw.Position.x;
                    vertex.position.y+=draw.Position.y;
                    vertex.uv0.x=draw.MinUv+(vertex.uv0.x-draw.MinUv)*draw.Fraction;
                    vertex.color.a=(byte)Mathf.RoundToInt(vertex.color.a*draw.Alpha);
                    helper.AddVert(vertex);
                }
                for(int i=0;i<draw.Indices.Length;i+=3)
                    helper.AddTriangle(offset+draw.Indices[i],offset+draw.Indices[i+1],offset+draw.Indices[i+2]);
            }
        }
    }

    public sealed class RoaNameplateGraphics
    {
        public sealed class Shape
        {
            public RoaNameplateBatchGraphic Batch;
            public UIVertex[] Vertices;
            public int[] Indices;
            public float MinX, MinUv;
            public bool HealthFill;
        }
        private readonly Dictionary<(Texture,Material,int),RoaNameplateBatchGraphic> _batches = new Dictionary<(Texture,Material,int),RoaNameplateBatchGraphic>();
        public int BatchCount => _batches.Count;
        private readonly RectTransform _background, _fills, _badges, _text;
        private static readonly MethodInfo Populate = typeof(Image).GetMethod("OnPopulateMesh", BindingFlags.Instance|BindingFlags.NonPublic,
            null,new[] { typeof(VertexHelper) },null);
        static RectTransform Layer(RectTransform parent, string name)
        {
            var go = new GameObject(name,typeof(RectTransform)); var rect=(RectTransform)go.transform;
            rect.SetParent(parent,false); rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.pivot=Vector2.zero;rect.offsetMin=rect.offsetMax=Vector2.zero;
            return rect;
        }
        public RoaNameplateGraphics(RectTransform parent)
        {
            _background=Layer(parent,"Shared level plates and health tracks");_fills=Layer(parent,"Shared health fills");
            _badges=Layer(parent,"Shared foreground level badges");
            _text=Layer(parent,"Shared actor glyphs");
            _background.SetAsFirstSibling();_fills.SetSiblingIndex(1);
        }
        RoaNameplateBatchGraphic Batch(Texture texture,Material material,int layer)
        {
            var key=(texture,material,layer);
            if(_batches.TryGetValue(key,out var batch))return batch;
            RectTransform rect=Layer(layer==3?_text:layer==2?_badges:layer==1?_fills:_background,"Batched plate geometry");
            batch=rect.gameObject.AddComponent<RoaNameplateBatchGraphic>();batch.Texture=texture;batch.material=material;batch.raycastTarget=false;
            _batches.Add(key,batch);return batch;
        }
        public Shape[] Capture(GameObject info, RectTransform plate, Image healthFill, Transform levelBadge = null,bool badgeOnly=false)
        {
            plate.ForceUpdateRectTransforms(); var shapes=new List<Shape>();
            foreach(Image image in info.GetComponentsInChildren<Image>(true))
            {
                if(levelBadge!=null && (image.transform==levelBadge || image.transform.IsChildOf(levelBadge))!=badgeOnly)continue;
                if(!image.enabled || !image.gameObject.activeSelf)continue;
                bool active = true;
                for(Transform up=image.transform.parent;up!=null && up!=info.transform;up=up.parent)
                    if(!up.gameObject.activeSelf){active=false;break;}
                if(!active)continue;
                bool fill=image==healthFill;
                RoaNameplateBatchGraphic batch=Batch(image.mainTexture,image.material,badgeOnly?2:fill?1:0);
                UIVertex[] vertices;int[] indices;
                using(var helper=new VertexHelper())
                {
                    Populate.Invoke(image,new object[]{helper});vertices=new UIVertex[helper.currentVertCount];
                    for(int i=0;i<vertices.Length;i++)helper.PopulateUIVertex(ref vertices[i],i);
                    var mesh=new Mesh();
                    try{helper.FillMesh(mesh);indices=mesh.triangles;}
                    finally{if(Application.isPlaying)Object.Destroy(mesh);else Object.DestroyImmediate(mesh);}
                }
                float minX=float.PositiveInfinity,minUv=float.PositiveInfinity;
                for(int i=0;i<vertices.Length;i++)
                {
                    UIVertex vertex=vertices[i];vertex.position=plate.InverseTransformPoint(image.transform.TransformPoint(vertex.position));vertices[i]=vertex;
                    minX=Mathf.Min(minX,vertex.position.x);minUv=Mathf.Min(minUv,vertex.uv0.x);
                }
                shapes.Add(new Shape{Batch=batch,Vertices=vertices,Indices=indices,MinX=minX,MinUv=minUv,HealthFill=fill});
                image.enabled=false;
            }
            return shapes.ToArray();
        }
        public Shape[] CaptureText(TextMeshProUGUI label,RectTransform plate)
        {
            if(label==null)return System.Array.Empty<Shape>();
            label.textWrappingMode=TextWrappingModes.NoWrap;label.overflowMode=TextOverflowModes.Overflow;
            label.rectTransform.ForceUpdateRectTransforms();
            // Disabled TMP labels do not receive layout callbacks after cloning/resizing.
            label.ComputeMarginSize();
            label.ForceMeshUpdate(true,true);
            var shapes=new List<Shape>(label.textInfo.materialCount);
            for(int part=0;part<label.textInfo.materialCount;part++)
            {
                TMP_MeshInfo mesh=label.textInfo.meshInfo[part];
                if(mesh.vertexCount==0 || mesh.material==null)continue;
                var vertices=new UIVertex[mesh.vertexCount];
                var indices=new int[mesh.vertexCount/4*6];
                Matrix4x4 local=plate.worldToLocalMatrix*label.transform.localToWorldMatrix;
                for(int i=0;i<vertices.Length;i++)
                {
                    var vertex=UIVertex.simpleVert;
                    vertex.position=local.MultiplyPoint3x4(mesh.vertices[i]);vertex.color=mesh.colors32[i];
                    vertex.uv0=mesh.uvs0[i];vertex.uv1=mesh.uvs2[i];
                    vertex.normal=mesh.normals[i];vertex.tangent=mesh.tangents[i];vertices[i]=vertex;
                }
                System.Array.Copy(mesh.triangles,indices,indices.Length);
                shapes.Add(new Shape{Batch=Batch(mesh.material.mainTexture,mesh.material,3),Vertices=vertices,Indices=indices});
            }
            label.enabled=false;
            return shapes.ToArray();
        }
        public void Begin() { foreach(var batch in _batches.Values)batch.Begin(); }
        public void Draw(Shape[] shapes,Vector2 position,float alpha,float health)
        { if(shapes==null)return;foreach(Shape shape in shapes)shape.Batch.Append(shape.Vertices,shape.Indices,position,alpha,shape.HealthFill?health:1f,shape.MinX,shape.MinUv); }
        public void End() { foreach(var batch in _batches.Values)batch.End(); }
    }
}
