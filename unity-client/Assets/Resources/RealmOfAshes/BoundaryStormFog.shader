Shader "Realm of Ashes/Boundary Storm Fog"
{
    Properties { _UnitsPerMetre("Units per metre",Float)=1 _Density("Density",Range(0,1))=.72 }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float _UnitsPerMetre; float _Density;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float2 uv:TEXCOORD0; float2 band:TEXCOORD1; half4 color:COLOR; };
            struct V { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float2 band:TEXCOORD1; half4 color:COLOR; };
            V Vert(A i) { V o; i.positionOS.y+=sin(i.uv.x*.73+i.uv.y*.41+_Time.y*.35)*_UnitsPerMetre*.7; o.positionCS=TransformObjectToHClip(i.positionOS.xyz);o.uv=i.uv;o.band=i.band;o.color=i.color;return o; }
            half4 Frag(V i):SV_Target
            {
                float2 p=i.uv+float2(_Time.y*.022,-_Time.y*.014);
                float n=saturate(.5+sin(p.x*1.9+cos(p.y*1.7))*.23+cos(p.y*2.3+sin(p.x*.7))*.2+sin(p.x*4.7+p.y*3.1)*.07);
                float edge=smoothstep(0,.18,i.band.x)*(1-smoothstep(.74,1,i.band.x));
                float along=smoothstep(0,1,i.band.y);
                float alpha=_Density*edge*along*i.color.a*smoothstep(.16,.72,n);
                half3 color=lerp(half3(.10,.135,.15),half3(.32,.38,.39),n);
                return half4(color,alpha);
            }
            ENDHLSL
        }
    }
}
