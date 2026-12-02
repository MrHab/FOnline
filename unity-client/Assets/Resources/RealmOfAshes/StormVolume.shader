Shader "RealmOfAshes/Storm Volume"
{
    Properties
    {
        _DensityNoise("3D density", 3D) = "white" {}
        _FrontProfile("Moving front", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+9" "RenderType"="Transparent" }
        Pass
        {
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Front
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            TEXTURE3D(_DensityNoise); SAMPLER(sampler_DensityNoise);
            TEXTURE2D(_FrontProfile); SAMPLER(sampler_FrontProfile);
            float4 _FrontOrigin, _FrontAxes, _FrontSettings;
            struct Attributes { float4 positionOS:POSITION; };
            struct Varyings { float4 positionCS:SV_POSITION; float3 world:TEXCOORD0; };
            Varyings vert(Attributes v)
            {
                Varyings o; o.world = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.world); return o;
            }
            half4 frag(Varyings i):SV_Target
            {
                float3 direction = normalize(i.world - _WorldSpaceCameraPos);
                float3 origin = _WorldSpaceCameraPos;
                if (unity_OrthoParams.w > .5)
                {
                    direction = -GetViewForwardDir();
                    origin = i.world - direction * dot(i.world - _WorldSpaceCameraPos, direction);
                }
                float3 ro = TransformWorldToObject(origin);
                float3 rd = mul((float3x3)unity_WorldToObject, direction);
                rd = (step(0., rd) * 2. - 1.) * max(abs(rd), .000001);
                float3 t0 = (-.5 - ro) / rd, t1 = (.5 - ro) / rd;
                float3 lo = min(t0,t1), hi = max(t0,t1);
                float entry = max(0., max(lo.x,max(lo.y,lo.z)));
                float exit = min(hi.x,min(hi.y,hi.z));
                float2 screen = i.positionCS.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(screen);
                #if !UNITY_REVERSED_Z
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1., depth);
                #endif
                float3 scene = ComputeWorldSpacePosition(screen, depth, UNITY_MATRIX_I_VP);
                exit = min(exit, dot(scene - origin, direction));
                clip(exit - entry - .001);
                int steps = (int)_FrontSettings.z;
                float stride = (exit - entry) / steps;
                float jitter = frac(sin(dot(i.positionCS.xy,float2(12.9898,78.233))) * 43758.5453);
                float transmittance = 1.; float3 accumulated = 0.;
                [loop] for (int s=0;s<24;s++)
                {
                    if (s >= steps || transmittance < .025) break;
                    float3 p = origin + direction * (entry + (s + jitter) * stride);
                    float2 relative = p.xz - _FrontOrigin.xz;
                    float across = dot(relative, _FrontAxes.zw);
                    float u = across / (_FrontOrigin.w * 2.) + .5;
                    // Texel centres preserve the sampled world-space boundary at both ends.
                    float edge = SAMPLE_TEXTURE2D_LOD(_FrontProfile,sampler_FrontProfile,float2(lerp(.5/49.,48.5/49.,u),_FrontSettings.y),0).r;
                    float inside = (edge - dot(relative,_FrontAxes.xy)) * _FrontSettings.x;
                    float height = p.y - _FrontOrigin.y;
                    float3 advect = float3(_FrontAxes.x * _Time.y * 2., -_Time.y * .35, _FrontAxes.y * _Time.y * 2.);
                    float3 flow = (p - advect) * .0045;
                    float n = SAMPLE_TEXTURE3D_LOD(_DensityNoise,sampler_DensityNoise,flow,0).r;
                    float detail = SAMPLE_TEXTURE3D_LOD(_DensityNoise,sampler_DensityNoise,flow * 2.17 + n * .03,0).r;
                    float density = smoothstep(.19,.77,n * .7 + detail * .3);
                    float front = smoothstep(-16., 22., inside + (n-.5)*22.);
                    float back = 1. - smoothstep(62.,100.,inside);
                    float top = 1. - smoothstep(24. + n*14.,68.,height);
                    float ground = smoothstep(0.,3.,height);
                    float sides = 1. - smoothstep(_FrontOrigin.w - 22., _FrontOrigin.w,abs(across));
                    float alpha = 1. - exp(-density * front * back * top * ground * sides * _FrontSettings.w * stride * .095);
                    float glow = pow(saturate(detail * 1.6 - .65),3.) * exp(-height * .045);
                    float3 color = lerp(float3(.095,.105,.065),float3(.39,.43,.22), n);
                    color += float3(.2,.46,.075) * glow;
                    accumulated += transmittance * alpha * color;
                    transmittance *= 1. - alpha;
                }
                return half4(accumulated,1.-transmittance);
            }
            ENDHLSL
        }
    }
}
