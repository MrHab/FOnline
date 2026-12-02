Shader "Kromka/Frontend/Checkpoint Tower Wash"
{
    Properties
    {
        _Lamp("Lamp origin", Vector) = (0,0,0,1)
        _Aim("Lamp direction", Vector) = (0,-1,0,0)
        _SearchlightLens("Searchlight lens and radius", Vector) = (0,0,0,.139)
        _SearchlightNormal("Searchlight lens normal", Vector) = (0,0,1,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-10" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One One
            Offset -1, -1
            ZWrite Off
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Lamp, _Aim, _SearchlightLens, _SearchlightNormal;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 surface : TEXCOORD0; half3 normal : TEXCOORD1; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.surface = input.positionOS;
                output.normal = input.normalOS;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 offset = input.surface - _Lamp.xyz;
                float square = max(dot(offset, offset), .14);
                float3 ray = offset * rsqrt(square);
                half3 normal = normalize(input.normal);
                half cone = smoothstep(.44, .84, dot(ray, _Aim.xyz));
                half face = saturate(dot(normal, -ray));
                half light = face * cone * _Lamp.w / (1 + square * .19);

                float2 diffuser = offset.xz / float2(.216, .236);
                half lampGlass = (1 - smoothstep(.66, 1, dot(diffuser, diffuser)))
                    * (1 - smoothstep(.021, .073, abs(offset.y))) * smoothstep(.18, .56, -normal.y);

                float3 glass = input.surface - _SearchlightLens.xyz;
                float depth = dot(glass, _SearchlightNormal.xyz);
                float3 radial = (glass - depth * _SearchlightNormal.xyz) / _SearchlightLens.w;
                half searchGlass = (1 - smoothstep(.73, 1, dot(radial, radial)))
                    * (1 - smoothstep(.009, .032, abs(depth))) * smoothstep(.63, .90, dot(normal, _SearchlightNormal.xyz));

                half3 warmSpill = half3(.52, .22, .052) * light;
                half3 lampFilament = half3(1, .71, .31) * (lampGlass * .94);
                half3 searchFilament = half3(.89, .93, 1) * (searchGlass * .68);
                return half4(warmSpill + lampFilament + searchFilament, 0);
            }
            ENDHLSL
        }
    }
}
