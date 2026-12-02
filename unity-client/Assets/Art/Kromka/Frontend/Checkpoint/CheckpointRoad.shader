Shader "Kromka/Frontend/Checkpoint Road"
{
    Properties
    {
        [NoScaleOffset] _Road("Asphalt", 2D) = "white" {}
        [NoScaleOffset] _Sky("Valley", 2D) = "gray" {}
        _Truck("Truck centre and forward", Vector) = (4.5,-5.7,-0.79,0.61)
        _Canopy("Guard canopy lamp", Vector) = (2.9,3.8,-15.1,1)
        _Gate("Gate lamp", Vector) = (-1.6,4.7,-18.45,1)
        _Annex("Annex lamp", Vector) = (-11.8,3.5,-12.1,1)
        _SearchlightSource("Searchlight origin and aperture", Vector) = (0,0,0,0)
        _SearchlightAxis("Searchlight direction and spread", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_Road); SAMPLER(sampler_Road);
            TEXTURE2D(_Sky); SAMPLER(sampler_Sky);
            CBUFFER_START(UnityPerMaterial)
                float4 _Truck, _Canopy, _Gate, _Annex;
                float4 _SearchlightSource, _SearchlightAxis;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 surface : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.surface = input.positionOS;
                return output;
            }

            float Hash(float2 p)
            {
                float3 n = frac(float3(p.x, p.y, p.x) * .1031);
                n += dot(n, n.yzx + 33.33);
                return frac((n.x + n.y) * n.z);
            }

            float Noise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1,0)), f.x),
                    lerp(Hash(cell + float2(0,1)), Hash(cell + 1), f.x), f.y);
            }

            float LampSpill(float2 ground, float4 lamp)
            {
                float2 offset = ground - lamp.xz - float2(0, 1.1);
                return lamp.w / (1 + dot(offset, offset) * .27);
            }

            float LampReflection(float3 surface, float3 eye, float4 lamp, float grain)
            {
                float eyeHeight = eye.y - surface.y;
                float fraction = eyeHeight / (eyeHeight + lamp.y - surface.y);
                float2 center = lerp(eye.xz, lamp.xz, fraction);
                float2 axis = normalize(lamp.xz - eye.xz);
                float2 delta = surface.xz - center;
                float2 ellipse = float2(dot(delta, float2(-axis.y, axis.x)) * (2.6 + grain), dot(delta, axis) * .47);
                float glow = saturate(1 - dot(ellipse, ellipse));
                return glow * glow * lamp.w * (.46 + grain * .54);
            }

            half SearchlightPool(float3 surface)
            {
                float3 offset = surface - _SearchlightSource.xyz;
                float along = dot(offset, _SearchlightAxis.xyz);
                float radius = max(.01, _SearchlightSource.w + along * _SearchlightAxis.w);
                float3 radial = offset - along * _SearchlightAxis.xyz;
                float fraction = dot(radial, radial) / (radius * radius);
                return (1 - smoothstep(.08, 1, fraction)) * smoothstep(.1, 2, along);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 ground = input.surface.xz;
                float3 eye = TransformWorldToObject(GetCameraPositionWS());
                float grain = Noise(ground * 12.5);
                float large = Noise(ground * .39 + 11.7);
                float small = Noise(ground * float2(2.4, .94) - 7);
                float2 roadUV = ground * .25;
                half3 road = SAMPLE_TEXTURE2D(_Road, sampler_Road, roadUV).rgb;
                half3 patch = SAMPLE_TEXTURE2D(_Road, sampler_Road, roadUV.yx * .81 + .31).rgb;
                road = lerp(road, patch, smoothstep(.17, .80, large) * .72);
                float puddles = smoothstep(.57, .695, large * .59 + small * .34 + grain * .07);
                float3 view = normalize(eye - input.surface);
                float3 ray = float3(-view.x, view.y, -view.z);
                float valleyDistance = (-70 - ground.y) / min(-.12, ray.z);
                float2 skyUV = float2(.5 - (ground.x + ray.x * valleyDistance) / 140,
                    (input.surface.y + ray.y * valleyDistance + 13) / 49);
                skyUV += float2(grain - .5, small - .5) * .018;
                half3 clouds = SAMPLE_TEXTURE2D(_Sky, sampler_Sky, saturate(skyUV)).rgb;
                float gateDistance = max(0, (-18.8 - ground.y) / min(-.12, ray.z));
                float gateX = ground.x + ray.x * gateDistance;
                float gateHeight = input.surface.y + ray.y * gateDistance;
                float arch = smoothstep(-10.7, -10.3, gateX) * (1 - smoothstep(-.9, -.6, gateX));
                float wall = (1 - smoothstep(4.3, 5.4, gateHeight)) * (1 - arch * (1 - smoothstep(3.55, 4.3, gateHeight)));
                clouds *= lerp(1, .32, wall * step(0, ground.y + 18.8));
                float grazing = 1 - saturate(view.y);
                float reflection = puddles * (.28 + grazing * grazing * .58);

                float spill = LampSpill(ground, _Canopy) + LampSpill(ground, _Gate) + LampSpill(ground, _Annex);
                float glints = LampReflection(input.surface, eye, _Canopy, grain) + LampReflection(input.surface, eye, _Gate, grain)
                    + LampReflection(input.surface, eye, _Annex, grain);
                half3 colour = road * (half3(.70, .79, .99) * (.79 + large * .35) + half3(.33, .13, .036) * spill);
                colour = lerp(colour * (1 - puddles * .36), clouds * 1.26, reflection);
                colour += half3(1, .44, .116) * glints * (.072 + reflection * .94);
                colour += half3(.86, .93, 1) * SearchlightPool(input.surface) * (.069 + road * .90 + puddles * .07);

                float2 delta = ground - _Truck.xy;
                float2 truck = float2(dot(delta, float2(-_Truck.w, _Truck.z)) / 1.53, dot(delta, _Truck.zw) / 3.9);
                float contact = 1 - smoothstep(.63, 1.23, dot(truck, truck));
                colour *= 1 - contact * .74;
                // Continue the line of sight to the same valley plane behind the gate.
                float eyeToValley = (-70 - eye.z) / min(-.12, -view.z);
                float3 horizon = eye - view * eyeToValley;
                float2 horizonUV = float2(.5 - horizon.x / 140, (horizon.y + 13) / 49);
                half3 fogColour = SAMPLE_TEXTURE2D(_Sky, sampler_Sky, saturate(horizonUV)).rgb;
                float fog = smoothstep(25, 55, distance(ground, eye.xz));
                return half4(lerp(colour, fogColour, fog), 1);
            }
            ENDHLSL
        }
    }
}
