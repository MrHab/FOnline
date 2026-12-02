Shader "Kromka/Frontend/Checkpoint Searchlight Haze"
{
    Properties
    {
        _HazeOrigin("Origin and aperture", Vector) = (0,0,0,.112)
        _HazeAxis("Direction and inverse length", Vector) = (0,0,1,.1)
        _HazeSide("Transverse direction and end radius", Vector) = (1,0,0,.84)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-15" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One One
            Cull Off
            ZWrite Off
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _HazeOrigin, _HazeAxis, _HazeSide;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 beam : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                float3 offset = input.positionOS - _HazeOrigin.xyz;
                output.beam = float2(dot(offset, _HazeSide.xyz), dot(offset, _HazeAxis.xyz) * _HazeAxis.w);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half along = saturate(input.beam.y);
                half across = input.beam.x / lerp(_HazeOrigin.w, _HazeSide.w, along);
                half density = saturate(1 - across * across);
                density *= density;
                half falloff = (.34 + .66 * smoothstep(0, .06, along)) * (1 - smoothstep(.72, 1, along));
                half strength = density * falloff * lerp(.28, .12, along);
                return half4(half3(.70, .79, .90) * strength, 0);
            }
            ENDHLSL
        }
    }
}
