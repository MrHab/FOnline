Shader "Realm of Ashes/Kromka Global Water"
{
    Properties
    {
        _NormalMap ("MEP Water Normal", 2D) = "bump" {}
        _ShallowColor ("Shallow Color", Color) = (0.08, 0.42, 0.46, 0.88)
        _DeepColor ("Deep Color", Color) = (0.018, 0.12, 0.16, 0.92)
        _FoamColor ("Mineral Edge Color", Color) = (0.30, 0.58, 0.57, 1)
        _Opacity ("Opacity", Range(0.35, 1)) = 0.88
        _NormalScale ("Normal Strength", Range(0, 2)) = 0.55
        _NormalTiling ("Strategic Ripple Tiling", Range(0.05, 2)) = 0.48
        _FlowSpeed ("Flow Speed", Range(0, 0.12)) = 0.016
        _Smoothness ("Smoothness", Range(0, 1)) = 0.84
        _FresnelPower ("Fresnel Power", Range(1, 8)) = 4.2
        _MineralVeil ("Mineral Veil", Range(0, 0.5)) = 0.10
        _ToxicPulse ("Toxic Pulse", Range(0, 1)) = 0
        _ShoreBothSides ("Both River Banks", Range(0, 1)) = 0
        _LocalRiverFlow ("Follow Local River", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
            "Queue"="Geometry+10"
            "RenderPipeline"="UniversalPipeline"
        }
        Pass
        {
            Name "ForwardWater"
            Tags { "LightMode"="UniversalForward" }
            Blend One Zero
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _FoamColor;
                float _Opacity;
                float _NormalScale;
                float _NormalTiling;
                float _FlowSpeed;
                float _Smoothness;
                float _FresnelPower;
                float _MineralVeil;
                float _ToxicPulse;
                float _ShoreBothSides;
                float _LocalRiverFlow;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float3 flowUv : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                half fogFactor : TEXCOORD2;
                float3 flowUv : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs positions = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionHCS = positions.positionCS;
                output.positionWS = positions.positionWS;
                output.uv = input.uv;
                output.flowUv = input.flowUv;
                output.fogFactor = ComputeFogFactor(positions.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 riverUv = input.flowUv.xy * _NormalTiling;
                float2 worldUv = lerp(input.positionWS.xz * _NormalTiling,
                    riverUv, _LocalRiverFlow);
                float riverSpeed = _FlowSpeed * lerp(1.0, 1.8,
                    smoothstep(-72.0, -42.0, input.positionWS.z));
                float2 flow = _Time.y * lerp(float2(_FlowSpeed,
                    _FlowSpeed * 0.63), float2(0.0, -riverSpeed), _LocalRiverFlow);
                half3 rippleA = UnpackNormalScale(SAMPLE_TEXTURE2D(
                    _NormalMap, sampler_NormalMap, worldUv + flow), _NormalScale);
                float2 crossUv = float2(-worldUv.y, worldUv.x) * 0.73
                    + float2(0.37, 0.61) - flow * 0.71;
                half3 rippleB = UnpackNormalScale(SAMPLE_TEXTURE2D(
                    _NormalMap, sampler_NormalMap, crossUv), _NormalScale * 0.62);
                half3 normalWS = normalize(half3(
                    rippleA.x + rippleB.x * 0.55,
                    1.75,
                    rippleA.y + rippleB.y * 0.55));

                half3 viewDirection = SafeNormalize(GetWorldSpaceViewDir(input.positionWS));
                half fresnel = pow(1.0 - saturate(dot(normalWS, viewDirection)),
                    _FresnelPower);
                half rippleTone = saturate(0.48 + rippleA.x * 0.18 + rippleB.y * 0.14);
                half3 water = lerp(_DeepColor.rgb, _ShallowColor.rgb,
                    rippleTone * 0.52 + fresnel * 0.24);
                half broadRiffle = sin((input.positionWS.x + input.positionWS.z) * 0.73
                    + _Time.y * _FlowSpeed * 5.0) * 0.5 + 0.5;
                broadRiffle *= sin((input.positionWS.x - input.positionWS.z) * 0.41
                    - _Time.y * _FlowSpeed * 3.0) * 0.5 + 0.5;
                water *= lerp(0.89, 1.08, broadRiffle);

                Light mainLight = GetMainLight();
                half3 reflected = reflect(-mainLight.direction, normalWS);
                half specular = pow(saturate(dot(reflected, viewDirection)),
                    lerp(22.0, 96.0, _Smoothness));
                half bankDistance = lerp(saturate(input.uv.x),
                    saturate(min(input.uv.x, 1.0 - input.uv.x) * 2.0),
                    _ShoreBothSides);
                half shoreMeters = max(0.0,
                    input.flowUv.z - abs(input.flowUv.x));
                half localShore = 1.0 - smoothstep(0.0, 2.4, shoreMeters);
                // Global source strips and clipped sector copies have different UV layouts.
                // Only local river meshes provide a physical bank distance; strategic water
                // uses continuous world ripples instead of treating an atlas UV as a shoreline.
                half shore = localShore * _LocalRiverFlow;
                half mineral = saturate(abs(rippleA.x - rippleB.y) * 0.65
                    + fresnel * 0.22 + shore * lerp(0.72, 1.5, _ShoreBothSides)) * _MineralVeil;
                half toxicPulse = (sin(_Time.y * 0.42
                    + input.positionWS.x * 0.29 + input.positionWS.z * 0.23)
                    * 0.5 + 0.5) * _ToxicPulse;
                water = lerp(water, _FoamColor.rgb, mineral + toxicPulse * 0.10);
                half brokenFoam = saturate(0.48 + rippleA.x * 0.58
                    + sin(input.flowUv.y * 0.8 - _Time.y * 0.46) * 0.22);
                water = lerp(water, _FoamColor.rgb,
                    _LocalRiverFlow * localShore * localShore
                    * brokenFoam * 0.23);
                water += mainLight.color * specular * (0.10 + _Smoothness * 0.34);
                // Use the same fog value on coarse source triangles and fine sector copies of this plane.
                water = MixFog(water, ComputeFogFactor(TransformWorldToHClip(input.positionWS).z));
                half shorePresence = lerp(smoothstep(0.0, 0.46, bankDistance),
                    smoothstep(0.0, 2.4, shoreMeters), _LocalRiverFlow);
                half alpha = saturate(_Opacity + fresnel * 0.08
                    + toxicPulse * 0.035) * lerp(lerp(0.48, 0.72, _ShoreBothSides),
                    1.0, shorePresence);
                // The overview carries its own river bed; overlapping transparent triangles must not tint it twice.
                return half4(water, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
