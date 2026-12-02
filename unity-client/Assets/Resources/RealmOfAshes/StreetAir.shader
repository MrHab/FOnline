Shader "Kromka/Street Air"
{
    Properties { _BaseColor("Air",Color)=(1,.94,.8,.05) _ParticleMode("Particle mode",Float)=0 }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor; float _ParticleMode;
            CBUFFER_END
            struct A {float4 p:POSITION;float2 uv:TEXCOORD0;half4 color:COLOR;};
            struct V {float4 p:SV_POSITION;float2 uv:TEXCOORD0;half4 color:COLOR;};
            V Vert(A i){V o;o.p=TransformObjectToHClip(i.p.xyz);o.uv=i.uv;o.color=i.color;return o;}
            half4 Frag(V i):SV_Target
            {
                float across=saturate(1-abs(i.uv.x*2-1));
                float along=sin(saturate(i.uv.y)*3.141593);
                float radial=saturate(1-dot(i.uv*2-1,i.uv*2-1));
                float a=lerp(across*across*along*along,radial*radial,_ParticleMode);
                return half4(_BaseColor.rgb*i.color.rgb,_BaseColor.a*i.color.a*a);
            }
            ENDHLSL
        }
    }
}
