Shader "Kromka/StvorVaultSteel"
{
    Properties {
        _BaseColor("Steel paint",Color)=(.235,.31,.32,1)
        _Metallic("Metallic",Range(0,1))=.38
        _Smoothness("Smoothness",Range(0,1))=.32
        _VaultCenterY("Vault centre height",Float)=1.95
        _FinishMode("Painted part",Float)=0
    }
    SubShader {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Metallic,_Smoothness,_VaultCenterY,_FinishMode;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float3 normalOS:NORMAL; };
            struct V { float4 positionCS:SV_POSITION; float3 positionWS:TEXCOORD0; half3 normalWS:TEXCOORD1; };
            V Vert(A i) { V o; o.positionWS=TransformObjectToWorld(i.positionOS.xyz); o.positionCS=TransformWorldToHClip(o.positionWS); o.normalWS=TransformObjectToWorldNormal(i.normalOS); return o; }
            float Hash(float2 p) { return frac(sin(dot(p,float2(127.1,311.7)))*43758.5453); }
            float Noise(float2 p) { float2 g=floor(p),f=frac(p); f=f*f*(3-2*f); return lerp(lerp(Hash(g),Hash(g+float2(1,0)),f.x),lerp(Hash(g+float2(0,1)),Hash(g+1),f.x),f.y); }
            half4 Frag(V i):SV_Target {
                float3 n=normalize(i.normalWS);
                float2 p=i.positionWS.xy-float2(0,_VaultCenterY);
                // Broad paint ageing stays quiet at the gameplay camera; wear is confined to fasteners.
                float mottling=Noise(p*3.1)*.7+Noise(p*8.7)*.3;
                float angle=atan2(p.y,p.x),sector=round(angle/(3.14159265/6));
                float2 bolt=float2(cos(sector*3.14159265/6),sin(sector*3.14159265/6));
                float nearBolt=1-smoothstep(.035,.12,length(p-bolt));
                float nearKeeper=1-smoothstep(.06,.25,length(float2(abs(p.x)-1.94,p.y)));
                float wear=max(nearBolt,nearKeeper)*( .35+.65*Noise(p*18));
                float edgeDistance=1;
                if(_FinishMode>.5 && _FinishMode<1.5)edgeDistance=abs(length(p)-1.14);
                if(_FinishMode>1.5)edgeDistance=min(abs(abs(p.x)-2.2),abs(abs(p.y)-.18));
                float edgeWear=(1-smoothstep(.006,.045,edgeDistance))*(.25+.75*Noise(p*31));
                wear=max(wear,edgeWear);
                float3 base=_BaseColor.rgb*(.88+.24*mottling);
                base=lerp(base,base*1.20+float3(.012,.011,.009),wear*.5);
                InputData input=(InputData)0; input.positionWS=i.positionWS; input.normalWS=n;
                input.viewDirectionWS=GetWorldSpaceNormalizeViewDir(i.positionWS);
                input.shadowCoord=TransformWorldToShadowCoord(i.positionWS); input.bakedGI=SampleSH(n);
                input.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(i.positionCS); input.shadowMask=half4(1,1,1,1);
                SurfaceData surface=(SurfaceData)0; surface.albedo=base; surface.alpha=1;
                surface.metallic=saturate(_Metallic+wear*.10); surface.smoothness=saturate(_Smoothness+(mottling-.5)*.20+wear*.035);
                surface.occlusion=1; surface.normalTS=half3(0,0,1);
                return UniversalFragmentPBR(input,surface);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
