Shader "Kromka/StvorExteriorPanels"
{
    Properties
    {
        _BaseColor("Surface",Color)=(.36,.36,.345,1)
        _BaseMap("Existing grain",2D)="white"{}
        [Normal]_BumpMap("Existing concrete normal",2D)="bump"{}
        _BumpScale("Concrete normal strength",Range(0,1))=.22
        _RoofMode("Standing seam mode",Float)=0
        _FloorMode("Bank floor mode",Float)=0
        _AtlasMode("Preserve native building atlas",Float)=0
        _AtlasCutout("Preserve native atlas cutouts",Float)=0
        _WorldGrain("Metric facade grain",Float)=0
        _FacadeRange("Facade floor, eaves, contact strength, course height",Vector)=(0,3,0,1.25)
        _FloorFrontFade("Floor front fade: start, end, multiplier",Vector)=(-5,-2.5,.76,0)
        _TextureStrength("Grain strength",Range(0,1))=.75
        _AuthoredFrame("Authored frame: world origin, inverse scale",Vector)=(0,0,0,1)
        _PanelOrigin("Panel origin",Vector)=(0,0,0,0)
        _PanelSize("Panel span",Vector)=(1.25,1.25,0,0)
        _BoundsMin("Authored lower bounds",Vector)=(0,0,0,0)
        _BoundsMax("Authored upper bounds",Vector)=(1,1,1,0)
        _Metallic("Metallic",Range(0,1))=0
        _Smoothness("Smoothness",Range(0,1))=.19
        [HideInInspector]_Cull("Cull",Float)=2
        [HideInInspector]_Cutoff("Cutoff",Float)=.5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #pragma shader_feature_local _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "StreetWeathering.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float4 _BaseMap_ST, _PanelOrigin, _PanelSize, _BoundsMin, _BoundsMax, _FloorFrontFade, _AuthoredFrame, _FacadeRange;
                half _RoofMode, _FloorMode, _AtlasMode, _AtlasCutout, _WorldGrain, _TextureStrength, _BumpScale, _Metallic, _Smoothness, _Cull, _Cutoff;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float3 normalOS:NORMAL; float4 tangentOS:TANGENT; float2 uv:TEXCOORD0; };
            struct V { float4 positionCS:SV_POSITION; float3 positionWS:TEXCOORD0; half3 normalWS:TEXCOORD1; float2 uv:TEXCOORD2; half fog:TEXCOORD3; float4 tangentWS:TEXCOORD4; };
            V Vert(A i)
            {
                V o;o.positionWS=TransformObjectToWorld(i.positionOS.xyz);o.positionCS=TransformWorldToHClip(o.positionWS);
                o.normalWS=TransformObjectToWorldNormal(i.normalOS);
                o.tangentWS=float4(TransformObjectToWorldDir(i.tangentOS.xyz,false),i.tangentOS.w*GetOddNegativeScale());
                o.uv=TRANSFORM_TEX(i.uv,_BaseMap);o.fog=ComputeFogFactor(o.positionCS.z);return o;
            }
            half4 Frag(V i):SV_Target
            {
                float3 n=normalize(i.normalWS),an=abs(n);
                float3 authoredPosition=(i.positionWS-_AuthoredFrame.xyz)*_AuthoredFrame.w;
                bool horizontal=an.y>=max(an.x,an.z),side=an.x>an.z;
                float3 u=horizontal||!side?float3(1,0,0):float3(0,0,1);
                float3 v=horizontal?float3(0,0,1):float3(0,1,0);
                float2 p=float2(dot(authoredPosition,u),dot(authoredPosition,v));
                float2 origin=float2(dot(_PanelOrigin.xyz,u),dot(_PanelOrigin.xyz,v));
                float2 span=max(_PanelSize.xy,float2(.1,.1));
                if(!horizontal && _RoofMode<.5){span.x=side?_PanelSize.y:_PanelSize.x;span.y=max(.1,_FacadeRange.w);}
                float2 grid=(p-origin)/span,cell=floor(grid),uv=frac(grid);
                float2 dist=min(uv,1-uv)*span;
                float2 aa=max(fwidth(p),float2(.0005,.0005));
                float2 direction=step(.5,uv)*2-1;
                float2 bmin=float2(dot(_BoundsMin.xyz,u),dot(_BoundsMin.xyz,v));
                float2 bmax=float2(dot(_BoundsMax.xyz,u),dot(_BoundsMax.xyz,v));
                float2 edgeDist=max(0,min(p-bmin,bmax-p));
                float edge=min(edgeDist.x,edgeDist.y);
                float variation=1, joint=0, bevel=0, grain=1;
                float3 tint=_BaseColor.rgb;
                if(_AtlasMode>.5)
                {
                    // Preserve the imported atlas (including timber, painted panels and fittings).
                    // This material is assigned only to opaque building shells, never glass or vegetation.
                    half4 atlas=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv);
                    if(_AtlasCutout>.5)clip(atlas.a*_BaseColor.a-_Cutoff);
                    tint*=atlas.rgb;
                    variation=1+.018*sin(p.x*13.7)*sin(p.y*11.3);
                    tint*=variation;
                }
                else if(_RoofMode>.5)
                {
                    // The procedural field follows the existing 0.9 m metal ribs; it adds no second seam grid.
                    variation=1+.045*sin(cell.x*2.17)+.014*sin(p.y*.58+cell.x*.4);
                    joint=1-smoothstep(.008-aa.x,.036+aa.x,dist.x);
                    bevel=1-smoothstep(.025,.11+aa.x,dist.x);
                    n=normalize(n+u*direction.x*bevel*.045);
                    tint*=variation*(1-joint*.065);
                    // Restrained worn paint at actual eaves, not noise across every panel.
                    float wear=(1-smoothstep(.01,.085+max(aa.x,aa.y),edge))*.045;
                    tint=lerp(tint,half3(.34,.31,.24),wear);
                }
                else
                {
                    float2 lines=1-smoothstep(float2(.002,.002)-aa,float2(.009,.009)+aa,dist);
                    joint=max(lines.x,lines.y);
                    float slabTone=frac(sin(dot(cell,float2(127.1,311.7)))*43758.5453)*2-1;
                    variation=1+lerp(.035*sin(cell.x*2.17+cell.y*1.31),.05*slabTone,_FloorMode);
                    float2 grainUV=lerp(i.uv,p*.75,_WorldGrain);
                    float3 tex=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,grainUV).rgb;
                    // Retain the authored concrete grain in linear light. Neutralize its colour cast,
                    // but keep pores and weathering instead of reducing the photograph to a flat tint.
                    grain=lerp(1,dot(tex,half3(.2126,.7152,.0722))/.5,_TextureStrength);
                    float2 lip=1-smoothstep(float2(.006,.006),float2(.033,.033)+aa,dist);
                    n=normalize(n+(u*direction.x*lip.x+v*direction.y*lip.y)*.095);
                    float2 outer=1-smoothstep(float2(.005,.005),float2(.045,.045)+aa,edgeDist);
                    float2 outward=step((bmin+bmax)*.5,p)*2-1;
                    n=normalize(n+(u*outward.x*outer.x+v*outward.y*outer.y)*.11);
                    float3 tangent=i.tangentWS.xyz;
                    float handedness=i.tangentWS.w;
                    tangent-=n*dot(tangent,n);
                    if(dot(tangent,tangent)<.001)
                    {
                        tangent=u-n*dot(u,n);
                        if(dot(tangent,tangent)<.001)tangent=v-n*dot(v,n);
                        handedness=dot(cross(n,tangent),v)<0?-1:1;
                    }
                    tangent=normalize(tangent);
                    float3 bitangent=cross(n,tangent)*handedness;
                    half3 normalTS=UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,grainUV),_BumpScale);
                    n=normalize(tangent*normalTS.x+bitangent*normalTS.y+n*normalTS.z);
                    tint*=grain*variation*(1-joint*.19);
                    tint*=1+.018*(1-smoothstep(.006,.05,edge));
                    // The existing front-to-vault axis receives a modest, continuous material falloff.
                    // Actual bank illumination and its shadow/probe setup remain independent.
                    if(_FloorMode>.5)tint*=lerp(_FloorFrontFade.z,1,
                        smoothstep(_FloorFrontFade.x,_FloorFrontFade.y,authoredPosition.z));
                }
                // Short contact falloffs follow this building's measured plinth and eaves.
                // No scene-wide filter, added light, texture fetch, or change to the accepted bank floor.
                float baseContact=1-smoothstep(.015,.36,authoredPosition.y-_FacadeRange.x);
                float eaveContact=(1-smoothstep(.025,.24,_FacadeRange.y-authoredPosition.y))*step(authoredPosition.y,_FacadeRange.y);
                float contact=saturate(_FacadeRange.z)*(1-an.y)*saturate(baseContact*.22+eaveContact*.20);
                tint*=1-contact;
                half weatherRough;
                tint=RoaFacadeWeathering(tint,authoredPosition,i.normalWS,_FacadeRange,weatherRough);
                tint*=RoaCloudShade(i.positionWS);
                InputData input=(InputData)0;input.positionWS=i.positionWS;input.normalWS=n;input.viewDirectionWS=GetWorldSpaceNormalizeViewDir(i.positionWS);
                input.shadowCoord=TransformWorldToShadowCoord(i.positionWS);input.bakedGI=SampleSH(n);
                input.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(i.positionCS);input.shadowMask=half4(1,1,1,1);
                SurfaceData surface=(SurfaceData)0;surface.albedo=tint;surface.alpha=_BaseColor.a;
                surface.metallic=_Metallic;surface.smoothness=saturate(_Smoothness+(variation-1)*.25-weatherRough);
                surface.occlusion=1-joint*.065-contact*.4;surface.normalTS=half3(0,0,1);
                half4 color=UniversalFragmentPBR(input,surface);color.rgb=MixFog(color.rgb,i.fog);return color;
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
