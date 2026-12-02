Shader "Kromka/Frontend/Courtyard Distance"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            struct Attributes { float3 positionOS : POSITION; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; half3 sky : TEXCOORD0; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.sky = input.color.rgb;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                    output.sky = SRGBToLinear(output.sky);
                #endif
                return output;
            }
            half4 Frag(Varyings input) : SV_Target { return half4(input.sky, 1); }
            ENDHLSL
        }
    }
}
