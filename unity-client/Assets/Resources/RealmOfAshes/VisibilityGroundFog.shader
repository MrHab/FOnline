Shader "Kromka/VisibilityGroundFog"
{
    Properties
    {
        _VisibilityMask ("Presentation visibility mask", 2D) = "black" {}
        _FogColor ("Unseen area", Color) = (0.01, 0.02, 0.025, 0.22)
        _BlockColor ("Visible obstacle", Color) = (0.478, 0.29, 0.18, 0.045)
        _MaskWorld ("World XZ origin and inverse span", Vector) = (0, 0, 1, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "ContinuousVisibility"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_VisibilityMask); SAMPLER(sampler_VisibilityMask);
            CBUFFER_START(UnityPerMaterial)
                float4 _MaskWorld;
                half4 _FogColor, _BlockColor;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 maskUV : TEXCOORD0; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(world);
                output.maskUV = (world.xz - _MaskWorld.xy) * _MaskWorld.zw;
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                half2 mask = SAMPLE_TEXTURE2D(_VisibilityMask, sampler_VisibilityMask, input.maskUV).rg;
                half fog = saturate(mask.r) * _FogColor.a;
                half obstacle = saturate(mask.g) * _BlockColor.a;
                half alpha = fog + obstacle;
                half3 color = (_FogColor.rgb * fog + _BlockColor.rgb * obstacle) / max(alpha, 0.0001h);
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
}
