Shader "Kromka/Shelter Furniture Finish"
{
    Properties
    {
        _BaseMap("Surface finish and lamp mask", 2D) = "white" {}
        _BaseColor("Placement tint", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
            CBUFFER_END
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            struct Attributes
            {
                float4 positionOS : POSITION;
                half3 normalOS : NORMAL;
                float2 finishUV : TEXCOORD1;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half4 indirectAndFog : TEXCOORD3;
            };
            Varyings Vert(Attributes v)
            {
                Varyings o;
                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.indirectAndFog = half4(SampleSH(o.normalWS), ComputeFogFactor(p.positionCS.z));
                o.uv = v.finishUV;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                half4 surface = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half diffuse = saturate(dot(normalize(i.normalWS), sun.direction)) * sun.shadowAttenuation;
                // Matte paint and canvas retain a dark side in the bright outdoor probe.
                half3 sky = clamp(i.indirectAndFog.rgb * 0.60h, 0.08h, 0.54h);
                half3 radiance = min(sky + sun.color * (0.67h * diffuse), 1.18h);
                half3 color = surface.rgb * lerp(radiance, half3(1,1,1), surface.a) * _BaseColor.rgb;
                return half4(MixFog(color, i.indirectAndFog.a), 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
