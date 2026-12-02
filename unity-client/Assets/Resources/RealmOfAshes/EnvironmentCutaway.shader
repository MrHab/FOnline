Shader "Kromka/Environment Cutaway"
{
    Properties
    {
        _BaseMap ("Albedo", 2D) = "white" {}
        _BaseColor ("Tint and fade", Color) = (1,1,1,1)
        _TextureAlphaMode ("Texture alpha: ignore / cutout / blend", Float) = 0
        _Cutoff ("Original cutout threshold", Range(0,1)) = 0.5
        _Cull ("Cull", Float) = 2
        _Smoothness ("Weather compatibility", Range(0,1)) = 0.2
        _Metallic ("Weather compatibility", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Cutaway"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull [_Cull]
            AlphaToMask Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                float _TextureAlphaMode;
                float _Cutoff;
                float _Cull;
                half _Smoothness;
                half _Metallic;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float2 uv : TEXCOORD1; half fog : TEXCOORD2; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                half4 texel = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                // Coverage belongs to the original texture. Never compare the
                // 24% fade against a leaf/fence cutout threshold (usually 50%).
                if (_TextureAlphaMode > 0.5 && _TextureAlphaMode < 1.5) clip(texel.a - _Cutoff);
                half alpha = _BaseColor.a * (_TextureAlphaMode > 1.5 ? texel.a : 1.0h);
                half3 normal = normalize(input.normalWS);
                Light sun = GetMainLight();
                half3 lighting = SampleSH(normal) + sun.color * saturate(dot(normal, sun.direction)) * sun.distanceAttenuation;
                return half4(MixFog(texel.rgb * _BaseColor.rgb * lighting, input.fog), alpha);
            }
            ENDHLSL
        }
    }
}
