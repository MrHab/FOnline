Shader "Kromka/Frontend/Checkpoint Concrete"
{
    Properties
    {
        [NoScaleOffset] _BaseMap("Concrete", 2D) = "white" {}
        _Canopy("Canopy lamp", Vector) = (2.9,3.73,-14.94,1)
        _Gate("Gate lamp", Vector) = (-1.66,4.66,-18.23,1)
        _Annex("Annex lamp", Vector) = (-11.82,3.57,-11.85,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _Canopy, _Gate, _Annex;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 surface : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float2 uv : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.surface = input.positionOS;
                output.normal = input.normalOS;
                output.uv = input.uv;
                return output;
            }

            half Wash(float3 surface, half3 normal, float4 lamp, float3 axis)
            {
                float3 offset = surface - lamp.xyz;
                float square = max(dot(offset, offset), .08);
                float3 ray = offset * rsqrt(square);
                half cone = smoothstep(.47, .86, dot(axis, ray));
                half incidence = saturate(dot(normal, -ray));
                return cone * incidence * lamp.w / (1 + square * .19);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 p = input.surface;
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                half skyExposure = .46 + .15 * saturate(input.normal.z) + .13 * saturate(input.normal.y);
                half alongGround = smoothstep(-.1, 1.1, p.y);
                half cool = skyExposure * lerp(.69, 1, alongGround);
                half warm = Wash(p, input.normal, _Canopy, float3(-.12,-.59,-.80))
                    + Wash(p, input.normal, _Gate, float3(.13,-.80,-.59))
                    + Wash(p, input.normal, _Annex, float3(-.64,-.70,-.33));
                half3 light = half3(.77, .91, 1.08) * cool + half3(1,.51,.19) * warm;
                return half4(albedo * light, 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
