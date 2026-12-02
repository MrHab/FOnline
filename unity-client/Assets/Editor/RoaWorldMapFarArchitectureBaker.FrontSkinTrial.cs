#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapFarArchitectureBaker
    {
        internal sealed class FrontSkinResult : IDisposable
        {
            public Mesh Mesh; public int[] SourceVertexForOutput; public JObject Certificate;
            public void Dispose(){if(Mesh!=null)UnityEngine.Object.DestroyImmediate(Mesh);Mesh=null;}
        }
        // A distinct representation: first original front face only, not a closed-surface LOD certificate.
        internal static FrontSkinResult BakeFrontSkinTrial(Mesh mesh,Matrix4x4 frame)
        {
            using var source=new Source(mesh,frame);int[] selected=FrontSkinSelection(source);
            var output=new Mesh{name=mesh.name+"_FrontSkinTrial",indexFormat=IndexFormat.UInt16};
            try
            {
                output.SetVertexBufferParams(selected.Length,source.Attributes);
                for(int stream=0;stream<source.Strides.Length;stream++)
                {
                    int stride=source.Strides[stream];Need(output.GetVertexBufferStride(stream)==stride,"front skin packing changed");
                    var bytes=new byte[checked(selected.Length*stride)];
                    for(int i=0;i<selected.Length;i++)Buffer.BlockCopy(source.Streams[stream],selected[i]*stride,bytes,i*stride,stride);
                    output.SetVertexBufferData(bytes,0,0,bytes.Length,stream,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                }
                output.SetIndices(Enumerable.Range(0,selected.Length).ToArray(),MeshTopology.Triangles,0,false);
                var sub=output.GetSubMesh(0);sub.bounds=mesh.GetSubMesh(0).bounds;
                output.SetSubMesh(0,sub,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);output.bounds=mesh.bounds;
                var result=new FrontSkinResult{Mesh=output,SourceVertexForOutput=selected};
                result.Certificate=VerifyFrontSkinTrial(source,frame,result);return result;
            }
            catch{UnityEngine.Object.DestroyImmediate(output);throw;}
        }
        static int[] FrontSkinSelection(Source source)
        {
            Need(source.Points.Length==6144&&source.Faces.Length==1&&source.Faces[0].Length==8192
                &&source.Attributes.Length==2&&source.Attributes.Any(a=>a.attribute==VertexAttribute.Position&&a.format==VertexAttributeFormat.Float32&&a.dimension==3)
                &&source.Attributes.Any(a=>a.attribute==VertexAttribute.Normal&&a.format==VertexAttributeFormat.Float32&&a.dimension==3),
                "front skin bounded source layout changed");
            // ExactExtract assigns indices by first encounter, so compare logical source corners through a bijection.
            var pattern=RoaSolvedDryRoadRetaining.Faces;
            Need(pattern.SequenceEqual(new[]{0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0}),"original prism producer pattern changed");
            var selected=new int[3072];var allRecords=new bool[source.Points.Length];
            for(int prism=0;prism<1024;prism++)
            {
                var logical=Enumerable.Repeat(-1,6).ToArray();
                for(int corner=0;corner<24;corner++)
                {
                    var face=source.Faces[0][prism*8+corner/3];int actual=corner%3==0?face.A:corner%3==1?face.B:face.C;
                    int sourceCorner=pattern[corner];
                    if(logical[sourceCorner]<0)logical[sourceCorner]=actual;
                    Need(logical[sourceCorner]==actual,"near part no longer follows exact eight-face prism pattern");
                }
                Need(logical.Distinct().Count()==6,"prism logical corners alias source records");
                foreach(int record in logical){Need(!allRecords[record],"prisms share unexpected source records");allRecords[record]=true;}
                for(int corner=0;corner<3;corner++)selected[prism*3+corner]=logical[corner];
            }
            Need(allRecords.All(value=>value),"source records not wholly covered by validated prism groups");return selected;
        }
        internal static JObject VerifyFrontSkinTrial(Mesh mesh,Matrix4x4 frame,FrontSkinResult candidate)
        {using var source=new Source(mesh,frame);return VerifyFrontSkinTrial(source,frame,candidate);}
        static JObject VerifyFrontSkinTrial(Source source,Matrix4x4 frame,FrontSkinResult candidate)
        {
            int[] expected=FrontSkinSelection(source);var mesh=candidate?.Mesh;
            Need(mesh!=null&&mesh!=source.Mesh&&candidate.SourceVertexForOutput!=null&&candidate.SourceVertexForOutput.SequenceEqual(expected)
                &&mesh.vertexCount==3072&&mesh.subMeshCount==1&&mesh.indexFormat==IndexFormat.UInt16
                &&mesh.GetVertexAttributes().SequenceEqual(source.Attributes)&&mesh.vertexBufferCount==source.Streams.Length,
                "front skin candidate declaration/provenance changed");
            for(int i=0;i<3;i++)Need(BitConverter.SingleToInt32Bits(mesh.bounds.center[i])==BitConverter.SingleToInt32Bits(source.Mesh.bounds.center[i])
                &&BitConverter.SingleToInt32Bits(mesh.bounds.extents[i])==BitConverter.SingleToInt32Bits(source.Mesh.bounds.extents[i]),"front skin source bounds changed");
            long raw=0;using(var lease=MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data=lease[0];
                for(int stream=0;stream<source.Streams.Length;stream++)
                {
                    int stride=source.Strides[stream];var bytes=data.GetVertexData<byte>(stream);raw+=bytes.Length;
                    Need(mesh.GetVertexBufferStride(stream)==stride&&bytes.Length==expected.Length*stride,"front skin stream extent changed");
                    foreach(var attr in source.Attributes.Where(a=>a.stream==stream))Need(mesh.GetVertexAttributeOffset(attr.attribute)==source.Mesh.GetVertexAttributeOffset(attr.attribute),"front skin attribute offset changed");
                    for(int i=0;i<expected.Length;i++)for(int k=0;k<stride;k++)
                        Need(bytes[i*stride+k]==source.Streams[stream][expected[i]*stride+k],"front skin changed an original vertex/normal byte");
                }
                raw+=data.GetIndexData<byte>().Length;
            }
            var indices=mesh.GetIndices(0,true);Need(mesh.GetSubMesh(0).topology==MeshTopology.Triangles&&indices.SequenceEqual(Enumerable.Range(0,3072))
                &&raw==79872,"front skin original face order/extent changed");
            Need(source.Fingerprint==RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source.Mesh),"front skin changed source geometry");
            return new JObject{["schema"]="roa.retainedFirstFaceFrontSkin.v1",["sourceVertices"]=6144,["outputVertices"]=3072,["sourceTriangles"]=8192,["retainedTriangles"]=1024,
                ["droppedTriangles"]=7168,["sourceRawBytes"]=source.RawBytes,["outputRawBytes"]=raw,["validatedEightFacePrisms"]=1024,
                ["retainedFacesAndFullVertexRecordsExact"]=true,["authoredNormalsUnchanged"]=true,["retainedFaceOrderUnchanged"]=true,["sourceUnchanged"]=true,
                ["conservativeOriginalBoundsPreserved"]=true,["resizedOrRecalculatedNormals"]=false,["wholeClosedSurfaceCoverageCertified"]=false,
                ["bidirectionalWholeSourceDistanceCertified"]=false,["projectedWholeSourceErrorCertified"]=false,["materialPixelsOrLightingCertified"]=false,
                ["limitation"]="Only the first source face of each validated eight-face prism is retained. Back and side surfaces are deliberately absent. Actual ground-context multi-view A/B at 100% is required; no closed-solid LOD or whole-map/runtime budget acceptance."};
        }
    }
}
#endif
