#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapFarArchitectureBaker
    {
        static int[] PackedRetainingSelection(Source source)
        {
            Need(source.Points.Length>0&&source.Points.Length<=6144&&source.Points.Length%6==0&&source.Faces.Length==1
                &&source.Faces[0].Length==source.Points.Length/6*8&&source.Streams.Length==1&&source.Strides[0]==24&&source.PositionStream==0&&source.PositionOffset==0
                &&source.Attributes.Length==2&&source.Attributes.Any(a=>a.attribute==VertexAttribute.Position&&a.format==VertexAttributeFormat.Float32&&a.dimension==3)
                &&source.Attributes.Any(a=>a.attribute==VertexAttribute.Normal&&a.format==VertexAttributeFormat.Float32&&a.dimension==3),"generic packed retaining source layout changed");
            var pattern=RoaSolvedDryRoadRetaining.Faces;
            Need(pattern.SequenceEqual(new[]{0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0}),"actual eight-face source producer pattern changed");
            int prisms=source.Points.Length/6;var selected=new int[prisms*3];var used=new bool[source.Points.Length];
            for(int prism=0;prism<prisms;prism++)
            {
                var logical=Enumerable.Repeat(-1,6).ToArray();
                for(int corner=0;corner<24;corner++)
                {
                    var face=source.Faces[0][prism*8+corner/3];int actual=corner%3==0?face.A:corner%3==1?face.B:face.C,role=pattern[corner];
                    if(logical[role]<0)logical[role]=actual;Need(logical[role]==actual,"generic retaining prism logical pattern changed");
                }
                Need(logical.Distinct().Count()==6,"generic retaining prism aliases source records");
                foreach(int index in logical){Need(!used[index],"different source prisms share records");used[index]=true;}
                for(int corner=0;corner<3;corner++)selected[prism*3+corner]=logical[corner];
            }
            Need(used.All(value=>value),"source records lack complete prism ownership");return selected;
        }
        internal static FrontSkinResult BakePackedNormalRetainingPart(Mesh mesh,Matrix4x4 frame)
        {
            Need(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null&&SystemInfo.SupportsVertexAttributeFormat(VertexAttributeFormat.Float32,3)
                &&SystemInfo.SupportsVertexAttributeFormat(VertexAttributeFormat.SNorm8,4),"actual device does not support packed part layout");
            using var source=new Source(mesh,frame);var selected=PackedRetainingSelection(source);var bytes=new byte[selected.Length*16];
            for(int i=0;i<selected.Length;i++)
            {
                Buffer.BlockCopy(source.Streams[0],selected[i]*24,bytes,i*16,12);var normal=UnitNormal(source,selected[i]);
                for(int axis=0;axis<3;axis++)bytes[i*16+12+axis]=unchecked((byte)PackNormal(normal[axis]));bytes[i*16+15]=0;
            }
            var output=new Mesh{name=mesh.name+"_PackedRetainingFront",indexFormat=IndexFormat.UInt16};
            try
            {
                output.SetVertexBufferParams(selected.Length,PackedFrontLayout);Need(output.vertexBufferCount==1&&output.GetVertexBufferStride(0)==16,"native generic packed layout changed");
                output.SetVertexBufferData(bytes,0,0,bytes.Length,0,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                output.SetIndices(Enumerable.Range(0,selected.Length).ToArray(),MeshTopology.Triangles,0,false);
                var sub=output.GetSubMesh(0);sub.bounds=mesh.GetSubMesh(0).bounds;output.SetSubMesh(0,sub,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);output.bounds=mesh.bounds;
                var result=new FrontSkinResult{Mesh=output,SourceVertexForOutput=selected};result.Certificate=VerifyPackedNormalRetainingPart(mesh,frame,result);return result;
            }
            catch{UnityEngine.Object.DestroyImmediate(output);throw;}
        }
        internal static JObject VerifyPackedNormalRetainingPart(Mesh original,Matrix4x4 frame,FrontSkinResult candidate)
        {
            using var source=new Source(original,frame);var selected=PackedRetainingSelection(source);var mesh=candidate?.Mesh;
            Need(mesh!=null&&mesh!=original&&candidate.SourceVertexForOutput!=null&&candidate.SourceVertexForOutput.SequenceEqual(selected)
                &&mesh.vertexCount==selected.Length&&mesh.subMeshCount==1&&mesh.vertexBufferCount==1&&mesh.GetVertexBufferStride(0)==16
                &&mesh.GetVertexAttributes().SequenceEqual(PackedFrontLayout)&&mesh.GetVertexAttributeOffset(VertexAttribute.Position)==0&&mesh.GetVertexAttributeOffset(VertexAttribute.Normal)==12
                &&mesh.indexFormat==IndexFormat.UInt16&&mesh.bindposes.Length==0&&mesh.blendShapeCount==0,"generic packed declaration/provenance changed");
            var sub=mesh.GetSubMesh(0);Need(sub.topology==MeshTopology.Triangles&&mesh.GetIndices(0,true).SequenceEqual(Enumerable.Range(0,selected.Length)),"generic packed retained indices changed");
            for(int axis=0;axis<3;axis++)
            {
                Need(BitConverter.SingleToInt32Bits(mesh.bounds.center[axis])==BitConverter.SingleToInt32Bits(original.bounds.center[axis])
                    &&BitConverter.SingleToInt32Bits(mesh.bounds.extents[axis])==BitConverter.SingleToInt32Bits(original.bounds.extents[axis]),"generic packed whole bounds changed");
                Need(BitConverter.SingleToInt32Bits(sub.bounds.center[axis])==BitConverter.SingleToInt32Bits(original.GetSubMesh(0).bounds.center[axis])
                    &&BitConverter.SingleToInt32Bits(sub.bounds.extents[axis])==BitConverter.SingleToInt32Bits(original.GetSubMesh(0).bounds.extents[axis]),"generic packed submesh bounds changed");
            }
            double angle=0,nativeAngle=0,decodeError=0;long raw;
            using(var lease=MeshUtility.AcquireReadOnlyMeshData(mesh))
            using(var positions=new NativeArray<Vector3>(selected.Length,Allocator.Temp))
            using(var normals=new NativeArray<Vector3>(selected.Length,Allocator.Temp))
            {
                var data=lease[0];var bytes=data.GetVertexData<byte>(0);Need(bytes.Length==selected.Length*16,"generic packed stream extent changed");
                raw=bytes.Length+data.GetIndexData<byte>().Length;Need(raw==selected.Length*18L,"generic packed raw extent changed");data.GetVertices(positions);data.GetNormals(normals);
                for(int i=0;i<selected.Length;i++)
                {
                    int vertex=selected[i];for(int k=0;k<12;k++)Need(bytes[i*16+k]==source.Streams[0][vertex*24+k],"generic packed source position byte changed");
                    var unit=UnitNormal(source,vertex);var decoded=new double[3];
                    for(int axis=0;axis<3;axis++)
                    {
                        Need(BitConverter.SingleToInt32Bits(positions[i][axis])==BitConverter.SingleToInt32Bits(source.Points[vertex][axis]),"generic native position readback differs");
                        sbyte encoded=unchecked((sbyte)bytes[i*16+12+axis]);Need(encoded==PackNormal(unit[axis]),"generic packed normal differs from deterministic source mapping");
                        decoded[axis]=encoded/127d;decodeError=Math.Max(decodeError,Math.Abs(normals[i][axis]-decoded[axis]));
                    }
                    Need(bytes[i*16+15]==0,"generic packed normal W changed");angle=Math.Max(angle,DirectionAngle(unit,decoded[0],decoded[1],decoded[2]));
                    nativeAngle=Math.Max(nativeAngle,DirectionAngle(unit,normals[i].x,normals[i].y,normals[i].z));
                }
            }
            Need(angle<=.4&&nativeAngle<=.4&&decodeError<=2e-7,"generic packed native normal direction/decode exceeded bound");
            Need(source.Fingerprint==RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(original),"generic packed source mutated");
            return new JObject{["schema"]="roa.packedNormalRetainingFrontPart.v1",["sourceGeometryFingerprint"]=source.Fingerprint,["validatedEightFacePrisms"]=selected.Length/3,
                ["sourceVertices"]=source.Points.Length,["vertices"]=selected.Length,["sourceTriangles"]=source.Faces[0].Length,["triangles"]=selected.Length/3,["strideBytes"]=16,["rawBytes"]=raw,["sourceRawBytes"]=source.RawBytes,
                ["firstSourceFaceSelectionVerified"]=true,["original12PositionBytesAndRetainedIndicesExact"]=true,["nativePositionReadbackBitExact"]=true,["nativePackedFormatAndDecodeVerified"]=true,
                ["maximumNormalDirectionAngleDegreesDouble"]=angle,["maximumNativeDecodedNormalDirectionAngleDegreesDouble"]=nativeAngle,["maximumNativeDecodeComponentError"]=decodeError,
                ["zeroNormalsAllowed"]=false,["wholeAndSubmeshBoundsPreserved"]=true,["sourceUnchanged"]=true,["sourceNormalAttributesExact"]=false,
                ["wholeClosedSourceOrProjectedErrorCertified"]=false,["visualAcceptance"]=false,["runtimeBudgetAccepted"]=false};
        }
    }
}
#endif
