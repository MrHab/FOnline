Shader "Kromka/CivicBrickFinish"
{
    Properties { _BaseColor("Brick",Color)=(0.38,0.19,0.105,1) _Mortar("Mortar",Color)=(0.22,0.19,0.15,1)
        _AuthoredFrame("Authored frame: world origin, inverse scale",Vector)=(0,0,0,1)
        _FacadeRange("Facade floor, eaves, contact strength",Vector)=(0,3,0,0) }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "StreetWeathering.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor,_Mortar;
                float4 _AuthoredFrame,_FacadeRange;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float3 normalOS:NORMAL; };
            struct V { float4 positionCS:SV_POSITION; float3 positionWS:TEXCOORD0; half3 normalWS:TEXCOORD1; half fog:TEXCOORD2; };
            V Vert(A i){V o;o.positionWS=TransformObjectToWorld(i.positionOS.xyz);o.positionCS=TransformWorldToHClip(o.positionWS);o.normalWS=TransformObjectToWorldNormal(i.normalOS);o.fog=ComputeFogFactor(o.positionCS.z);return o;}
            half4 Frag(V i):SV_Target
            {
                float3 n=normalize(i.normalWS);bool front=abs(n.z)>abs(n.x);
                float3 authoredPosition=(i.positionWS-_AuthoredFrame.xyz)*_AuthoredFrame.w;
                float2 p=float2(front?authoredPosition.x:authoredPosition.z,authoredPosition.y);
                float row=floor(p.y/.22);float2 grid=float2(p.x/.52+frac(row*.5),p.y/.22);
                float2 uv=frac(grid);float2 dist=min(uv,1-uv)*float2(.52,.22);
                float joint=min(dist.x,dist.y);float aa=max(fwidth(joint),.0005);
                float face=smoothstep(.004-aa,.009+aa,joint);
                float random=frac(sin(dot(floor(grid),float2(127.1,311.7)))*43758.5453);
                float grain=(sin(p.x*27.1)*sin(p.y*21.7)+sin(p.x*93.1)*sin(p.y*87.7))*.018;
                float3 brickTint=_BaseColor.rgb*(.86+.28*random+grain);
                brickTint*=float3(1+(random-.5)*.06,1,1-(random-.5)*.05);
                float3 base=lerp(_Mortar.rgb,brickTint,face);
                float2 slope=float2((uv.x<.5?1:-1)*(1-smoothstep(.005,.020,dist.x)),(uv.y<.5?1:-1)*(1-smoothstep(.005,.020,dist.y)))*.22;
                float3 along=front?float3(1,0,0):float3(0,0,1);
                n=normalize(n-along*slope.x-float3(0,1,0)*slope.y);
                float baseContact=1-smoothstep(.015,.34,authoredPosition.y-_FacadeRange.x);
                float eaveContact=(1-smoothstep(.025,.24,_FacadeRange.y-authoredPosition.y))*step(authoredPosition.y,_FacadeRange.y);
                float contact=saturate(_FacadeRange.z)*(1-abs(i.normalWS.y))*saturate(baseContact*.2+eaveContact*.25);
                base*=1-contact;
                half weatherRough;
                base=RoaFacadeWeathering(base,authoredPosition,i.normalWS,_FacadeRange,weatherRough)*RoaCloudShade(i.positionWS);
                InputData input=(InputData)0;input.positionWS=i.positionWS;input.normalWS=n;input.viewDirectionWS=GetWorldSpaceNormalizeViewDir(i.positionWS);
                input.shadowCoord=TransformWorldToShadowCoord(i.positionWS);input.bakedGI=SampleSH(n);input.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(i.positionCS);input.shadowMask=half4(1,1,1,1);
                SurfaceData surface=(SurfaceData)0;surface.albedo=base;surface.alpha=1;surface.smoothness=max(.03,.15+.035*random-weatherRough);surface.occlusion=lerp(.94,1,face)-contact*.3;surface.normalTS=half3(0,0,1);
                half4 color=UniversalFragmentPBR(input,surface);color.rgb=MixFog(color.rgb,i.fog);return color;
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
