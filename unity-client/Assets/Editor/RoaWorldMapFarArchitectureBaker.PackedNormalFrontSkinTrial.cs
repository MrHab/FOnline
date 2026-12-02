#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapFarArchitectureBaker
    {
        static readonly VertexAttributeDescriptor[] PackedFrontLayout={
            new VertexAttributeDescriptor(VertexAttribute.Position,VertexAttributeFormat.Float32,3,0),
            new VertexAttributeDescriptor(VertexAttribute.Normal,VertexAttributeFormat.SNorm8,4,0)};
        static sbyte PackNormal(double value)=>(sbyte)Math.Max(-127,Math.Min(127,(int)Math.Round(Math.Max(-1,Math.Min(1,value))*127,MidpointRounding.ToEven)));
        static double[] UnitNormal(Source source,int vertex)
        {
            double x=source.AttributeFloat(vertex,VertexAttribute.Normal,0),y=source.AttributeFloat(vertex,VertexAttribute.Normal,1),z=source.AttributeFloat(vertex,VertexAttribute.Normal,2);
            double length=Math.Sqrt(x*x+y*y+z*z);Need(length>0&&!double.IsInfinity(length)&&!double.IsNaN(length),"packed normal source is zero/nonfinite");
            return new[]{x/length,y/length,z/length};
        }
        static double DirectionAngle(double[] original,double x,double y,double z)
        {
            double length=Math.Sqrt(x*x+y*y+z*z);Need(length>0&&!double.IsNaN(length)&&!double.IsInfinity(length),"decoded packed normal is zero/nonfinite");
            return Math.Acos(Math.Max(-1,Math.Min(1,(original[0]*x+original[1]*y+original[2]*z)/length)))*180/Math.PI;
        }
        internal static FrontSkinResult BakePackedNormalFrontSkinTrial(Mesh original,Matrix4x4 frame,FrontSkinResult acceptedFront)
        {
            Need(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null&&SystemInfo.SupportsVertexAttributeFormat(VertexAttributeFormat.Float32,3)
                &&SystemInfo.SupportsVertexAttributeFormat(VertexAttributeFormat.SNorm8,4),"actual device does not support requested packed vertex formats");
            VerifyFrontSkinTrial(original,frame,acceptedFront);
            using var source=new Source(original,frame);var selected=FrontSkinSelection(source);
            Need(source.Streams.Length==1&&source.Strides[0]==24&&source.PositionStream==0&&source.PositionOffset==0,
                "packed trial only supports current exact24B position/normal source");
            var bytes=new byte[3072*16];
            for(int i=0;i<selected.Length;i++)
            {
                Buffer.BlockCopy(source.Streams[0],selected[i]*24,bytes,i*16,12);var normal=UnitNormal(source,selected[i]);
                for(int axis=0;axis<3;axis++)bytes[i*16+12+axis]=unchecked((byte)PackNormal(normal[axis]));bytes[i*16+15]=0;
            }
            var mesh=new Mesh{name="PackedNormalFrontSkin_c_000044",indexFormat=IndexFormat.UInt16};
            try
            {
                mesh.SetVertexBufferParams(3072,PackedFrontLayout);Need(mesh.vertexBufferCount==1&&mesh.GetVertexBufferStride(0)==16,"native packed layout normalized unexpectedly");
                mesh.SetVertexBufferData(bytes,0,0,bytes.Length,0,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                mesh.SetIndices(Enumerable.Range(0,3072).ToArray(),MeshTopology.Triangles,0,false);
                var sub=mesh.GetSubMesh(0);sub.bounds=original.GetSubMesh(0).bounds;mesh.SetSubMesh(0,sub,MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);mesh.bounds=original.bounds;
                var result=new FrontSkinResult{Mesh=mesh,SourceVertexForOutput=selected};
                result.Certificate=VerifyPackedNormalFrontSkinTrial(original,frame,acceptedFront,result);return result;
            }
            catch{UnityEngine.Object.DestroyImmediate(mesh);throw;}
        }
        internal static JObject VerifyPackedNormalFrontSkinTrial(Mesh original,Matrix4x4 frame,FrontSkinResult acceptedFront,FrontSkinResult candidate)
        {
            VerifyFrontSkinTrial(original,frame,acceptedFront);using var source=new Source(original,frame);var selected=FrontSkinSelection(source);
            var mesh=candidate?.Mesh;Need(mesh!=null&&mesh!=original&&mesh!=acceptedFront.Mesh&&candidate.SourceVertexForOutput.SequenceEqual(selected)
                &&mesh.vertexCount==3072&&mesh.subMeshCount==1&&mesh.vertexBufferCount==1&&mesh.GetVertexBufferStride(0)==16
                &&mesh.GetVertexAttributes().SequenceEqual(PackedFrontLayout)&&mesh.GetVertexAttributeOffset(VertexAttribute.Position)==0
                &&mesh.GetVertexAttributeOffset(VertexAttribute.Normal)==12&&mesh.indexFormat==IndexFormat.UInt16,
                "packed candidate native layout/provenance changed");
            Need(mesh.bindposes.Length==0&&mesh.blendShapeCount==0&&mesh.GetSubMesh(0).topology==MeshTopology.Triangles
                &&mesh.GetIndices(0,true).SequenceEqual(acceptedFront.Mesh.GetIndices(0,true)),"packed frontskin indices/semantics changed");
            for(int axis=0;axis<3;axis++)Need(BitConverter.SingleToInt32Bits(mesh.bounds.center[axis])==BitConverter.SingleToInt32Bits(original.bounds.center[axis])
                &&BitConverter.SingleToInt32Bits(mesh.bounds.extents[axis])==BitConverter.SingleToInt32Bits(original.bounds.extents[axis]),"packed frontskin source bounds changed");
            double maximumAngle=0,maximumNativeAngle=0,maximumDecodeError=0;int zeroNormals=0;long raw;
            using(var lease=MeshUtility.AcquireReadOnlyMeshData(mesh))
            using(var nativeNormals=new NativeArray<Vector3>(3072,Allocator.Temp))
            using(var nativePositions=new NativeArray<Vector3>(3072,Allocator.Temp))
            {
                var data=lease[0];var bytes=data.GetVertexData<byte>(0);Need(bytes.Length==49152,"packed vertex byte extent changed");
                data.GetNormals(nativeNormals);data.GetVertices(nativePositions);
                raw=bytes.Length+data.GetIndexData<byte>().Length;Need(raw==55296,"packed raw extent changed");
                for(int i=0;i<3072;i++)
                {
                    int vertex=selected[i];for(int k=0;k<12;k++)Need(bytes[i*16+k]==source.Streams[0][vertex*24+k],"packed position byte changed");
                    for(int axis=0;axis<3;axis++)Need(BitConverter.SingleToInt32Bits(nativePositions[i][axis])==BitConverter.SingleToInt32Bits(source.Points[vertex][axis]),"native position readback changed");
                    var unit=UnitNormal(source,vertex);var decoded=new double[3];
                    for(int axis=0;axis<3;axis++)
                    {
                        sbyte encoded=unchecked((sbyte)bytes[i*16+12+axis]);Need(encoded==PackNormal(unit[axis]),"packed normal byte differs from deterministic normalized source");
                        decoded[axis]=encoded/127d;maximumDecodeError=Math.Max(maximumDecodeError,Math.Abs(nativeNormals[i][axis]-decoded[axis]));
                    }
                    Need(bytes[i*16+15]==0,"packed normal padding changed");
                    if(decoded.All(v=>v==0))zeroNormals++;
                    maximumAngle=Math.Max(maximumAngle,DirectionAngle(unit,decoded[0],decoded[1],decoded[2]));
                    maximumNativeAngle=Math.Max(maximumNativeAngle,DirectionAngle(unit,nativeNormals[i].x,nativeNormals[i].y,nativeNormals[i].z));
                }
            }
            Need(zeroNormals==0&&maximumAngle<=.4&&maximumNativeAngle<=.4&&maximumDecodeError<=2e-7,"native SNORM8 decode/angle guard failed");
            Need(source.Fingerprint==RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(original),"packed trial changed original source");
            return new JObject{["schema"]="roa.packedNormalExactPositionFrontSkin.v1",["vertices"]=3072,["triangles"]=1024,["strideBytes"]=16,["rawBytes"]=raw,
                ["positionFormat"]="Float32x3",["normalFormat"]="SNorm8x4",["normalPaddingW"]=0,["original12PositionBytesAndIndicesExact"]=true,
                ["nativePositionsReadbackBitExact"]=true,["nativeFormatStrideAndNormalDecodeVerified"]=true,["normalEncoding"]="robust double unit normalization; round-to-even *127; clamp[-127,127]",
                ["maximumNormalDirectionAngleDegreesDouble"]=maximumAngle,["maximumNativeDecodedNormalDirectionAngleDegreesDouble"]=maximumNativeAngle,
                ["maximumNativeDecodeComponentError"]=maximumDecodeError,["zeroDecodedNormals"]=zeroNormals,["sourceUnchanged"]=true,
                ["originalBoundsAndNativeTrsRequired"]=true,["positionQuantizationOrGeometryCollapse"]=false,["sourceNormalMagnitudePreservedExactly"]=false,
                ["wholeClosedSourceOrProjectedErrorCertified"]=false,["visualAcceptance"]=false,["runtimeBudgetAccepted"]=false};
        }
    }
}
#endif
