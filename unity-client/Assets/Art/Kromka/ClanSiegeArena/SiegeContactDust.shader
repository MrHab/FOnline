Shader "Realm of Ashes/Siege Contact Dust"
{
    Properties
    {
        _BaseMap ("Dry soil grain", 2D) = "white" {}
        _BaseColor ("Contact dust tint", Color) = (0.86,0.78,0.65,0.92)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "ContactDust"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
            CBUFFER_END
            struct Attributes { float4 positionOS:POSITION; float2 uv:TEXCOORD0; half4 color:COLOR; };
            struct Varyings
            {
                float4 positionCS:SV_POSITION;
                float2 uv:TEXCOORD0;
                float3 positionWS:TEXCOORD1;
                half4 color:COLOR;
                half fogFactor:TEXCOORD2;
            };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS=TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS=TransformWorldToHClip(output.positionWS);
                output.uv=TRANSFORM_TEX(input.uv,_BaseMap);
                output.color=input.color;
                output.fogFactor=ComputeFogFactor(output.positionCS.z);
                return output;
            }
            half4 Frag(Varyings input):SV_Target
            {
                half3 grain=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,input.uv).rgb;
                half luminance=dot(grain,half3(.299h,.587h,.114h));
                // Static texture + zero-alpha mesh boundary; no animated/global-map dust flow.
                half alpha=saturate(input.color.a*_BaseColor.a*lerp(.72h,1.12h,luminance));
                Light sun=GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half3 illumination=SampleSH(half3(0,1,0)) + sun.color
                    * saturate(sun.direction.y)*sun.distanceAttenuation*sun.shadowAttenuation;
                half3 color=grain*_BaseColor.rgb*illumination;
                return half4(MixFog(color,input.fogFactor),alpha);
            }
            ENDHLSL
        }
    }
}
