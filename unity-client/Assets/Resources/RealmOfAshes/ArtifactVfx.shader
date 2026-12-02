Shader "RealmOfAshes/ArtifactVfx"
{
    Properties
    {
        [HDR] _Tint("Tint", Color) = (1,1,1,1)
        _NoiseVolume("Periodic density", 3D) = "white" {}
        _Mode("Layer mode", Float) = 0
        _Opacity("Opacity", Float) = 1
        _FxTime("Effect time", Float) = 0
        _Seed("Seed", Float) = 0
        _GroundY("Contact floor", Float) = 0
        _VertexColor("Particle colors", Float) = 0
        _SrcBlend("Source blend", Float) = 5
        _DstBlend("Destination blend", Float) = 1
        _ZTest("Depth test", Float) = 4
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off Cull Off ZTest [_ZTest]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE3D(_NoiseVolume); SAMPLER(sampler_NoiseVolume);
            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float _Mode, _Opacity, _FxTime, _Seed, _VertexColor, _GroundY;
            CBUFFER_END
            struct A { float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 uv:TEXCOORD0; float4 color:COLOR; };
            struct V { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float3 world:TEXCOORD1; float3 normal:TEXCOORD2; float4 color:COLOR; float fog:TEXCOORD3; };
            V vert(A v)
            {
                V o; o.world=TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS=TransformWorldToHClip(o.world);
                o.normal=TransformObjectToWorldNormal(v.normalOS);
                o.uv=v.uv; o.color=lerp(float4(1,1,1,1),v.color,_VertexColor);
                o.fog=ComputeFogFactor(o.positionCS.z); return o;
            }
            float hash(float2 p) { p=frac(p*float2(123.34,456.21)); p+=dot(p,p+45.32); return frac(p.x*p.y); }
            float noise(float2 p)
            {
                float2 i=floor(p), f=frac(p); f=f*f*(3.-2.*f);
                return lerp(lerp(hash(i),hash(i+float2(1,0)),f.x),lerp(hash(i+float2(0,1)),hash(i+1.),f.x),f.y);
            }
            float fbm(float2 p) { return noise(p)*.55+noise(p*2.07+5.7)*.28+noise(p*4.11-3.2)*.13+noise(p*8.3)*.04; }
            half4 frag(V i):SV_Target
            {
                float2 p=i.uv*2.-1.; float r=length(p); float t=_FxTime;
                float2 flow=p*2.8+float2(_Seed,-t*.45);
                float n=fbm(flow+float2(fbm(p*2.+t*.17),fbm(p*2.-t*.21)));
                float a=0., hot=0.; float3 color=_Tint.rgb*i.color.rgb;
                if(_Mode>13.5) { // spectral radar sweep with a fading angular wake
                    float angle=atan2(p.y,p.x)/6.283185+.5;
                    float angularTrail=frac(angle-t*.56);
                    float trail=exp(-angularTrail*22.);
                    a=trail*smoothstep(.04,.25,r)*(1.-smoothstep(.88,1.,r))*(.25+n*.7);
                    hot=trail*.15;
                } else if(_Mode>12.5) { // the humanoid afterimage breaks into phase fragments
                    float phase=fbm(i.world.xz*6.+i.world.y*2.+_Seed);
                    float threshold=saturate(t/.85);
                    float remaining=phase-threshold;
                    a=smoothstep(0.,.065,remaining)*.22+exp(-abs(remaining)*65.)*.65;
                    a*=1.-smoothstep(.8,.95,t);
                    hot=exp(-abs(remaining)*65.)*1.5;
                } else if(_Mode>11.5) { // broken, feathered flow ribbons, without a rigid white spine
                    float across=abs(i.uv.y*2.-1.);
                    float wisps=fbm(float2(i.uv.x*13.-t*1.4,i.uv.y*3.+_Seed));
                    a=exp(-across*across*5.)*smoothstep(.22,.68,wisps)*sin(saturate(i.uv.x)*3.141593);
                    color*=.65+wisps*.8;
                } else if(_Mode>9.5) { // solid, rotating fractured debris
                    float lit=.45+saturate(dot(normalize(i.normal),normalize(float3(-.5,1.,-.3))))*.8;
                    color*=lit*(.7+noise(i.world.xz*13.+i.world.y)*.5); a=1.;
                } else if(_Mode>8.5) { // eight-step density integration inside a spherical smoke impostor
                    float depth=sqrt(saturate(1.-dot(p,p)));
                    float transmittance=1.; float3 radiance=0.;
                    float3 drift=float3(_Seed*.19,-t*.065,_Seed*.071+t*.025);
                    [unroll] for(int stepIndex=0;stepIndex<8;stepIndex++) {
                        float zz=lerp(-depth,depth,(stepIndex+.5)/8.);
                        float3 samplePoint=float3(p,zz);
                        float3 q=samplePoint*.48+drift+i.world*.027;
                        float density=SAMPLE_TEXTURE3D_LOD(_NoiseVolume,sampler_NoiseVolume,q,0).r;
                        float fine=SAMPLE_TEXTURE3D_LOD(_NoiseVolume,sampler_NoiseVolume,q*2.07+3.1,0).r;
                        float rawDensity=density;
                        density=smoothstep(.33,.64,density*.55+fine*.45)*saturate(1.-dot(samplePoint,samplePoint));
                        float sun=SAMPLE_TEXTURE3D_LOD(_NoiseVolume,sampler_NoiseVolume,q+float3(-.08,.1,-.06),0).r;
                        float light=saturate(.45+(rawDensity-sun)*4.);
                        float stepAlpha=1.-exp(-density*depth*.80);
                        radiance+=transmittance*stepAlpha*color*(.35+light*.9);
                        transmittance*=1.-stepAlpha;
                    }
                    a=(1.-transmittance)*smoothstep(1.,.55,r)*smoothstep(0.,.4,i.world.y-_GroundY);
                    color=radiance/max(1.-transmittance,.001);
                } else if(_Mode<.5) { // soft HDR core with an optically broad halo
                    a=exp(-dot(p,p)*7.)*.85+exp(-dot(p,p)*24.)*.4;
                    a*=1.-smoothstep(.7,1.,r); hot=exp(-r*r*40.)*.7;
                } else if(_Mode<1.5) { // shaded, curling smoke / toxic aerosol
                    float density=smoothstep(.18,.78,n+(1.-r)*.42);
                    a=density*smoothstep(1.02,.35,r)*.68;
                    float lit=saturate(.5+(fbm(flow+float2(-.14,.18))-n)*4.);
                    color*=.45+lit*.85;
                    a*=smoothstep(0.,.45,i.world.y-_GroundY);
                } else if(_Mode<2.5) { // turbulent fire with a white-hot foot and torn top
                    float2 q=float2(p.x*(1.+i.uv.y*.9),p.y);
                    float curl=fbm(q*2.+float2(_Seed,-t*1.5));
                    float flame=fbm(q*float2(3.8,5.2)+float2(curl*.8+_Seed,-t*3.3));
                    float silhouette=saturate(1.-length(q));
                    float heat=saturate(flame*.8+silhouette*.65-i.uv.y*.42);
                    a=smoothstep(.13,.53,flame+silhouette*.55)*smoothstep(1.,.32,length(q));
                    float3 blackbody=lerp(float3(.18,.008,.001),float3(2.5,.95,.08),smoothstep(.1,.45,heat));
                    blackbody=lerp(blackbody,float3(3.2,2.0,.7),smoothstep(.5,.8,heat));
                    color=blackbody*_Tint.rgb*i.color.rgb; hot=0.;
                } else if(_Mode<3.5) { // broken pressure wave / scanning wavefront
                    float ring=exp(-pow((r-.77+(n-.5)*.075)*26.,2.));
                    float broken=smoothstep(.19,.70,fbm(p*9.+float2(t*.45,_Seed)));
                    a=ring*(.18+broken*.75)+exp(-pow((r-.69)*14.,2.))*.055;
                    a*=1.-smoothstep(.95,1.,r); hot=ring*.3;
                } else if(_Mode<4.5) { // curved refractive-looking energy shell, hex microstructure
                    float fres=pow(1.-saturate(abs(dot(normalize(i.normal),normalize(GetWorldSpaceViewDir(i.world))))),2.4);
                    float2 uv=i.uv*float2(26.,13.), cellId=floor(uv), cellUV=frac(uv);
                    float nearest=9., nextNearest=9.;
                    [unroll] for(int yy=-1;yy<=1;yy++) [unroll] for(int xx=-1;xx<=1;xx++) {
                        float2 offset=float2(xx,yy);
                        float2 cellVector=offset+float2(hash(cellId+offset),hash(cellId+offset+17.))*.75+.125-cellUV;
                        float distanceSquared=dot(cellVector,cellVector);
                        if(distanceSquared<nearest) { nextNearest=nearest; nearest=distanceSquared; }
                        else nextNearest=min(nextNearest,distanceSquared);
                    }
                    float edge=1.-smoothstep(.018,.065,sqrt(nextNearest)-sqrt(nearest));
                    float scan=pow(saturate(sin(i.world.y*6.-t*3.)),18.);
                    float assembly=smoothstep(i.uv.y*.3,i.uv.y*.3+.12,t);
                    a=(.018+fres*.48+edge*.045+scan*.07)*assembly;
                    hot=fres*.9+scan*.3; color*=.7+n*.6;
                } else if(_Mode<5.5) { // branching ground fracture with burned edges
                    float angle=atan2(p.y,p.x), sector=sin(angle*9.+n*2.2+r*2.);
                    float crack=pow(saturate(1.-abs(sector)),32.);
                    float breakup=smoothstep(.12,.35,r)*(1.-smoothstep(.65,.99,r));
                    a=crack*breakup*(.3+n)+exp(-pow((r-.7+n*.06)*24.,2.))*.2;
                    hot=crack*.5;
                } else if(_Mode<6.5) { // textured lightning filament: hot core plus soft corona
                    float across=abs(i.uv.y*2.-1.);
                    float core=exp(-across*across*45.);
                    float corona=exp(-across*across*4.)*(.55+.45*noise(float2(i.uv.x*30.,t*20.+_Seed)));
                    a=core+corona*.35; hot=core*1.5;
                } else if(_Mode<7.5) { // turbulent portal rim and spiral energy wisps
                    float angle=atan2(p.y,p.x);
                    float curl=fbm(float2(angle*2.+t,r*5.-t*1.7)+_Seed);
                    float rim=exp(-pow((r-.70+(curl-.5)*.10)*18.,2.));
                    float spiral=pow(saturate(sin(angle*5.-r*12.+t*4.+n*3.)),9.);
                    a=rim*(.45+curl)+spiral*smoothstep(.12,.5,r)*(1.-smoothstep(.55,.92,r))*.3;
                    hot=rim*.6;
                } else { // luminous droplets, embers and suspended dust
                    a=exp(-dot(p*float2(1.5,.75),p*float2(1.5,.75))*9.);
                    hot=pow(a,4.)*.8;
                }
                a=saturate(a*_Opacity*_Tint.a*i.color.a);
                clip(a-.002);
                color+=min(color,float3(1,1,1))*hot;
                return half4(MixFog(color,i.fog),a);
            }
            ENDHLSL
        }
    }
}
