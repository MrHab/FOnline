Shader "Kromka/StvorSoftGlazing"
{
    Properties
    {
        _BaseColor("Glass shade", Color) = (.17,.25,.27,1)
        _SkyTint("Muted sky reflection", Color) = (.50,.58,.60,1)
        _Metallic("Metallic", Range(0,1)) = .12
        _Smoothness("Smoothness", Range(0,1)) = .66
        _ReflectionStrength("Reflection strength", Range(0,1)) = .82
        [HideInInspector] _BaseMap("Base map", 2D) = "white" {}
        [HideInInspector] _Cull("Cull", Float) = 2
        [HideInInspector] _Cutoff("Cutoff", Float) = .5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor, _SkyTint;
                half _Metallic, _Smoothness, _ReflectionStrength, _Cull, _Cutoff;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 paneUV:TEXCOORD1; };
            struct V
            {
                float4 positionCS:SV_POSITION;
                float3 positionWS:TEXCOORD0;
                half3 normalWS:TEXCOORD1;
                float2 paneUV:TEXCOORD2;
                half fogFactor:TEXCOORD3;
            };
            V Vert(A i)
            {
                V o;
                o.positionWS=TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS=TransformWorldToHClip(o.positionWS);
                o.normalWS=TransformObjectToWorldNormal(i.normalOS);
                o.paneUV=i.paneUV;
                o.fogFactor=ComputeFogFactor(o.positionCS.z);
                return o;
            }
            // A single broad, stationary reflection. No repeated stripes or camera-dependent UV.
            float Band(float x,float low,float high,float softness)
            { return smoothstep(low-softness,low+softness,x)*(1-smoothstep(high-softness,high+softness,x)); }
            half4 Frag(V i):SV_Target
            {
                float2 uv=saturate(i.paneUV);
                float diagonal=uv.x-.62*uv.y;
                float aa=max(fwidth(diagonal),.018);
                float bands=.60*Band(diagonal,-.32,.25,.15+aa);
                float sky=.10+.12*smoothstep(.05,.95,uv.y)+bands;
                // Low spatial frequency variation keeps the glazing calm at small projected sizes.
                sky += .018*sin(uv.x*5.2+uv.y*2.7)*sin(uv.y*4.1);
                float3 n=normalize(i.normalWS);
                float3 view=GetWorldSpaceNormalizeViewDir(i.positionWS);
                float fresnel=pow(1-saturate(dot(n,view)),4);
                float reflection=saturate(sky*_ReflectionStrength+fresnel*.10);
                float edge=min(min(uv.x,1-uv.x),min(uv.y,1-uv.y));
                float seating=lerp(.88,1,smoothstep(0,.055,edge));
                half3 tint=lerp(_BaseColor.rgb,_SkyTint.rgb,reflection)*seating;
                InputData input=(InputData)0;
                input.positionWS=i.positionWS;input.normalWS=n;input.viewDirectionWS=view;
                input.shadowCoord=TransformWorldToShadowCoord(i.positionWS);
                input.bakedGI=SampleSH(n);input.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(i.positionCS);
                input.shadowMask=half4(1,1,1,1);
                SurfaceData surface=(SurfaceData)0;
                surface.albedo=tint;surface.alpha=_BaseColor.a;surface.metallic=_Metallic;
                surface.smoothness=_Smoothness;surface.occlusion=seating;surface.normalTS=half3(0,0,1);
                // Reflected open sky remains visible on glass beneath a shaded eave.
                // The bounded, non-HDR contribution lifts the broad bands, not the entire pane.
                surface.emission=_SkyTint.rgb*reflection*.24*seating;
                half4 color=UniversalFragmentPBR(input,surface);
                color.rgb=MixFog(color.rgb,i.fogFactor);
                return color;
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
