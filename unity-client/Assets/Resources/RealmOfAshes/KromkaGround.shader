// Земля локальной сцены Кромки (RoaLocalTerrain). Три слоя:
//  - набор грунта зоны (бесшовная PBR-текстура Poly Haven по пресету грунта);
//  - гравий троп по маске, смешанный с грунтом по высоте;
//  - запечённая карта зоны (_BaseMap): крупные пятна, тропы, вода и гарь по карте сервера.
// Три случайных поворота набора смешиваются по общей треугольной решётке,
// чтобы повтор плитки не был виден. Влажность (_Wetness) приходит
// от погоды (RoaWorldLighting): впадины темнеют и блестят раньше бугров.
// После дождя (погода сервера через RoaWorldLighting): грязь (_Mud) проступает на тропах
// и в низинах, лужи (_Puddles) стоят там же и растут с уровнем воды, по воде в дождь
// (_Rain) расходятся круги. Вода с карты сервера — тёмная мутная гладь с рябью.
// Следы (RoaGroundPrints, глобальная карта _KromkaPrintMap вокруг камеры): отпечаток
// опускает грунт, стенки лепит наклон нормали, в мокрую погоду следы набирают воду.
// Освещение — полный PBR URP (UniversalFragmentPBR): солнце с тенями, допсвета (луна,
// контровой, молния), отражения проб и туман.
Shader "Realm of Ashes/Kromka Ground"
{
    Properties
    {
        [HideInInspector] _Cull ("Cull mode", Float) = 2
        [MainTexture] _BaseMap ("Zone map (baked)", 2D) = "white" {}
        [MainColor] _BaseColor ("Tint (hour of day)", Color) = (1, 1, 1, 1)
        _SurfaceMask ("Surface mask: R path, G scorch, B water", 2D) = "black" {}
        [HideInInspector] _ServicePath ("Circuit service path, alpha coverage", 2D) = "black" {}
        [HideInInspector][Normal] _ServicePathNormal ("Circuit service path relief", 2D) = "bump" {}
        [HideInInspector] _ServicePathRect ("World XZ origin and inverse size", Vector) = (0,0,0,0)
        _RiverBankMask ("River bank: R wet silt, G gravel deposit, B shore sand", 2D) = "black" {}
        _ShoreSandEnabled ("Reservoir shore sand", Float) = 0
        _ShoreSandAlbedo ("Shore sand albedo", 2D) = "grey" {}
        _ShoreSandTiling ("Shore sand tile, m", Float) = 3.2
        _ShoreSandTint ("Shore sand tint", Color) = (1, 1, 1, 1)
        _ShoreSandSaturation ("Shore sand saturation", Range(0, 1.5)) = 0.86
        [HideInInspector] _ShoreOverviewAlbedo ("Prepared shore overview", 2D) = "white" {}
        [HideInInspector] _ShoreOverviewReady ("Prepared shore overview exists", Float) = 0
        _MacroMean ("Zone map mean colour", Color) = (0.62, 0.5, 0.34, 1)
        _MacroStrength ("Zone map variation", Range(0, 1)) = 0.55
        _GrainMacroContrast ("Texture broad colour contrast", Range(0, 1)) = 1
        _FineGrainStrength ("Fine grain colour contrast", Range(0, 1)) = 1

        _GroundAlbedo ("Ground albedo", 2D) = "grey" {}
        [Normal] _GroundNormal ("Ground normal", 2D) = "bump" {}
        _GroundMask ("Ground mask: R height, G roughness, B occlusion", 2D) = "grey" {}
        _GroundTiling ("Ground tile, m", Float) = 3.2
        _GroundTint ("Ground tint", Color) = (1, 1, 1, 1)
        _GroundSaturation ("Ground saturation", Range(0, 1.5)) = 1

        _PathAlbedo ("Path albedo", 2D) = "grey" {}
        [Normal] _PathNormal ("Path normal", 2D) = "bump" {}
        _PathMask ("Path mask", 2D) = "grey" {}
        _PathTiling ("Path tile, m", Float) = 2.6
        _PathTint ("Path tint", Color) = (1, 1, 1, 1)
        _PathSaturation ("Path saturation", Range(0, 1.5)) = 1
        _PathGroundColour ("Path takes ground colour", Range(0, 1)) = 0.5

        _MudAlbedo ("Mud albedo", 2D) = "grey" {}
        [Normal] _MudNormal ("Mud normal", 2D) = "bump" {}
        _MudMask ("Mud mask", 2D) = "grey" {}
        _MudTiling ("Mud tile, m", Float) = 3
        _MudTint ("Mud tint", Color) = (1, 1, 1, 1)
        _MudSaturation ("Mud saturation", Range(0, 1.5)) = 1
        _MudGroundColour ("Mud takes ground colour", Range(0, 1)) = 0.45
        _WaterColour ("Water colour", Color) = (0.07, 0.085, 0.075, 1)
        _GroundPrints ("Ground keeps prints", Range(0, 1)) = 0.5
        _PathPrints ("Path keeps prints", Range(0, 1)) = 0.3
        _MudPrints ("Mud keeps prints", Range(0, 1)) = 1

        _Metallic ("Surface metallic", Range(0, 1)) = 0
        _NormalStrength ("Normal strength", Range(0, 2)) = 1
        _DrySmoothness ("Dry smoothness", Range(0, 1)) = 0.3
        _Wetness ("Wetness", Range(0, 1)) = 0
        _Mud ("Mud", Range(0, 1)) = 0
        _Puddles ("Puddles", Range(0, 1)) = 0
        _Rain ("Rain", Range(0, 1)) = 0
        [HideInInspector] _LairAlbedo ("Native lair albedo", 2D) = "white" {}
        [HideInInspector] [Normal] _LairNormal ("Native lair normal", 2D) = "bump" {}
        [HideInInspector] _LairRoughnessMap ("Native lair roughness", 2D) = "white" {}
        [HideInInspector] _LairTint ("Native lair tint", Color) = (1,1,1,1)
        [HideInInspector] _LairToneTint ("Soil tone", Color) = (1,1,1,1)
        [HideInInspector] _LairToneHeights ("Tone fade heights", Vector) = (1000,1001,0,0)
        [HideInInspector] _LairTrailOffset ("Trail offset", Float) = 1.9
        [HideInInspector] _LairTrailEnd ("Trail end", Float) = 3.8
        [HideInInspector] _LairWearStrength ("Worn approach", Float) = 1
        [HideInInspector] _LairTrackStrength ("Tracks", Float) = 1
        [HideInInspector] _LairTrackStyle ("Track type", Float) = 0
        [HideInInspector] _LairTrailDirection ("Trail direction", Float) = 1
        [HideInInspector] _LairNormalScale ("Native normal scale", Float) = 1
        [HideInInspector] _LairRoughness ("Native roughness", Float) = 1
        [HideInInspector] _LairSaturation ("Native saturation", Float) = 1
        [HideInInspector] _LairPatchStrength ("Soil patch strength", Float) = 0
        [HideInInspector] _LairGrainStrength ("Shared soil grain", Float) = 0
        [HideInInspector] _LairMouth ("Local mouth: x,z,width,trail length", Vector) = (0,4.5,1.2,2.2)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        LOD 300

        Pass
        {
            Cull [_Cull]
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            // Phone omits the extra footprint slope reads and reduces rain layers.
            #pragma multi_compile_local _ _KROMKA_GROUND_LITE
            #pragma multi_compile_local _ _KROMKA_LAIR_BLEND _KROMKA_SERVICE_PATH
            #pragma shader_feature_local _ _KROMKA_SHORE_SAND

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "StreetWeathering.hlsl"

            TEXTURE2D(_BaseMap);      SAMPLER(sampler_BaseMap);
            TEXTURE2D(_SurfaceMask);  SAMPLER(sampler_SurfaceMask);
        #if defined(_KROMKA_SERVICE_PATH)
            TEXTURE2D(_ServicePath); SAMPLER(sampler_ServicePath);
            TEXTURE2D(_ServicePathNormal);
        #endif
            TEXTURE2D(_RiverBankMask); SAMPLER(sampler_RiverBankMask);
            // Reservoir sediment and the Circuit service path belong to
            // different surfaces. Keep the service variant within WebGL's
            // sampler budget even when both keywords are compiled together.
        #if defined(_KROMKA_SHORE_SAND) && !defined(_KROMKA_LAIR_BLEND) && !defined(_KROMKA_SERVICE_PATH)
            #define ROA_GROUND_SHORE_SAND
            TEXTURE2D(_ShoreSandAlbedo); SAMPLER(sampler_ShoreSandAlbedo);
        #endif
            TEXTURE2D(_GroundAlbedo); SAMPLER(sampler_GroundAlbedo);
            TEXTURE2D(_GroundNormal); SAMPLER(sampler_GroundNormal);
            TEXTURE2D(_GroundMask);   SAMPLER(sampler_GroundMask);
            TEXTURE2D(_PathAlbedo);   SAMPLER(sampler_PathAlbedo);
            TEXTURE2D(_PathNormal);   SAMPLER(sampler_PathNormal);
            TEXTURE2D(_PathMask);     SAMPLER(sampler_PathMask);
            TEXTURE2D(_MudAlbedo);    SAMPLER(sampler_MudAlbedo);
            TEXTURE2D(_MudNormal);    SAMPLER(sampler_MudNormal);
            TEXTURE2D(_MudMask);      SAMPLER(sampler_MudMask);

        #if defined(_KROMKA_LAIR_BLEND)
            TEXTURE2D(_LairAlbedo);
            TEXTURE2D(_LairNormal);
            TEXTURE2D(_LairRoughnessMap);
        #endif

            // Карта следов (RoaGroundPrints) — глобальная: xy окна — центр, z — 1/сторона в
            // метрах, w — 1/тексели; сила 0 — следов нет (вне мира, пробы).
            TEXTURE2D(_KromkaPrintMap); SAMPLER(sampler_KromkaPrintMap);
            float4 _KromkaPrintWindow;
            half _KromkaPrintStrength;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _ServicePathRect;
                half4 _BaseColor;
                half4 _MacroMean;
                half _MacroStrength;
                half _GrainMacroContrast;
                half _FineGrainStrength;
                float _GroundTiling;
                half4 _GroundTint;
                half _GroundSaturation;
                half _ShoreSandEnabled;
                float _ShoreSandTiling;
                half4 _ShoreSandTint;
                half _ShoreSandSaturation;
                float _PathTiling;
                half4 _PathTint;
                half _PathSaturation;
                half _PathGroundColour;
                float _MudTiling;
                half4 _MudTint;
                half _MudSaturation;
                half _MudGroundColour;
                half4 _WaterColour;
                half _GroundPrints;
                half _PathPrints;
                half _MudPrints;
                half _NormalStrength;
                half _DrySmoothness;
                half _Metallic;
                half _Wetness;
                half _Mud;
                half _Puddles;
                half _Rain;
                half4 _LairTint;
                half4 _LairToneTint;
                float4 _LairToneHeights;
                half _LairWearStrength;
                float _LairTrailOffset;
                float _LairTrailEnd;
                half _LairTrackStrength;
                half _LairTrackStyle;
                half _LairTrailDirection;
                half _LairNormalScale;
                half _LairRoughness;
                half _LairSaturation;
                half _LairPatchStrength;
                half _LairGrainStrength;
                float4 _LairMouth;
                float4x4 _LairWorldToLocal;
            CBUFFER_END

        #if defined(_KROMKA_GROUND_LITE)
            #define RIPPLE_LAYERS 1
        #else
            #define RIPPLE_LAYERS 2
        #endif

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            #if defined(_KROMKA_LAIR_BLEND)
                float2 groundUv : TEXCOORD1;
                float4 tangentOS : TANGENT;
                float3 lairWeight : TEXCOORD2;
                float3 soilNormalWS : TEXCOORD3;
            #endif
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
                half fogFactor : TEXCOORD3;
            #if defined(_KROMKA_LAIR_BLEND)
                float4 nativeUvWeight : TEXCOORD6;
                half4 nativeTangentWS : TEXCOORD7;
                half3 soilNormalWS : TEXCOORD8;
            #endif
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half3 vertexLight : TEXCOORD4;
            #endif
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                float4 shadowCoord : TEXCOORD5;
            #endif
            };

            struct Layer
            {
                half3 albedo;
                half2 normalXY;
                half height;
                half roughness;
                half occlusion;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normal = GetVertexNormalInputs(input.normalOS);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = normal.normalWS;
            #if defined(_KROMKA_LAIR_BLEND)
                output.uv = TRANSFORM_TEX(input.groundUv, _BaseMap);
                output.nativeUvWeight = float4(input.uv, input.lairWeight.xy);
                output.soilNormalWS = input.soilNormalWS;
                output.nativeTangentWS = half4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w * GetOddNegativeScale());
            #else
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            #endif
                output.fogFactor = ComputeFogFactor(position.positionCS.z);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                output.vertexLight = VertexLighting(position.positionWS, normal.normalWS);
            #endif
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                output.shadowCoord = GetShadowCoord(position);
            #endif
                return output;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(cell);
                float b = Hash21(cell + float2(1, 0));
                float c = Hash21(cell + float2(0, 1));
                float d = Hash21(cell + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // Filter unresolved grain by its actual screen footprint. Near views
            // retain full detail; aerial views retain the authored macro colour.
            float DetailFiltering(float2 gradientX, float2 gradientY)
            {
                float footprint = max(length(gradientX), length(gradientY));
                return smoothstep(0.012, 0.06, footprint);
            }

            Layer ReadLayer(TEXTURE2D_PARAM(albedoMap, albedoSampler), TEXTURE2D_PARAM(normalMap, normalSampler),
                            TEXTURE2D_PARAM(maskMap, maskSampler), float2 uv, float viewFilter, float2 gradientX, float2 gradientY)
            {
                Layer layer;
                float filtering = DetailFiltering(gradientX, gradientY) * viewFilter;
                float mipBias = filtering * 3.25;
                float mipScale = exp2(mipBias);
                gradientX *= mipScale; gradientY *= mipScale;
                layer.albedo = SAMPLE_TEXTURE2D_GRAD(albedoMap, albedoSampler, uv, gradientX, gradientY).rgb;
                UNITY_BRANCH
                half grainContrast = lerp(_GrainMacroContrast, 1.0, filtering);
                if(grainContrast < .999 || _FineGrainStrength < .999)
                {
                    // Large colour patches belong to the authored zone macro map.
                    // Retain the source's fine grain without stamping equally bright
                    // tufts across every square metre of the sector.
                    half3 broad = SAMPLE_TEXTURE2D_LOD(albedoMap, albedoSampler, uv, 6).rgb;
                    half3 mean = SAMPLE_TEXTURE2D_LOD(albedoMap, albedoSampler, float2(.5,.5), 12).rgb;
                    layer.albedo = max((layer.albedo-broad)*_FineGrainStrength + lerp(mean,broad,grainContrast), 0);
                }
                half3 normal = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(normalMap, normalSampler, uv, gradientX, gradientY));
                layer.normalXY = normal.xy * lerp(1.0, 0.15, filtering);
                half3 mask = SAMPLE_TEXTURE2D_GRAD(maskMap, maskSampler, uv, gradientX, gradientY).rgb;
                layer.height = mask.r;
                layer.roughness = mask.g;
                layer.occlusion = mask.b;
                return layer;
            }

            // Independent texture patches share barycentric weights at their edges.
            // A scalar noise phase creates contour bands, even with correct mip gradients.
            // Reference: https://unity.com/blog/engine-platform/procedural-stochastic-texturing-in-unity
            float2 PhaseUv(float2 uv, float2 cell, out float c, out float s)
            {
                float angle = Hash21(cell + 17.3) * 6.2831853;
                sincos(angle, s, c);
                return float2(c * uv.x - s * uv.y, s * uv.x + c * uv.y)
                    + float2(Hash21(cell + 3.7), Hash21(cell + 91.1)) * 23.0;
            }

            Layer SamplePlane(TEXTURE2D_PARAM(albedoMap, albedoSampler), TEXTURE2D_PARAM(normalMap, normalSampler),
                              TEXTURE2D_PARAM(maskMap, maskSampler), float2 plane, float tiling, float variation, float viewFilter)
            {
                float2 uv = plane / max(0.25, tiling);
                float2 grid = float2(uv.x - uv.y * 0.577350269, uv.y * 1.154700538);
                float2 cell = floor(grid), f = frac(grid);
                float2 p0, p1, p2;
                float3 weights;
                if(f.x + f.y <= 1.0)
                {
                    p0 = cell; p1 = cell + float2(1,0); p2 = cell + float2(0,1);
                    weights = float3(1.0-f.x-f.y, f.x, f.y);
                }
                else
                {
                    p0 = cell + float2(1,1); p1 = cell + float2(0,1); p2 = cell + float2(1,0);
                    weights = float3(f.x+f.y-1.0, 1.0-f.x, 1.0-f.y);
                }
                weights *= weights;
                weights /= dot(weights, float3(1,1,1));
                float ca, sa, cb, sb, cc, sc;
                float2 uvA = PhaseUv(uv, p0, ca, sa);
                float2 uvB = PhaseUv(uv, p1, cb, sb);
                float2 uvC = PhaseUv(uv, p2, cc, sc);
                // Derive the footprint before applying discontinuous random offsets.
                float2 dx = ddx(uv), dy = ddy(uv);
                float2 gradientXA = float2(ca * dx.x - sa * dx.y, sa * dx.x + ca * dx.y);
                float2 gradientYA = float2(ca * dy.x - sa * dy.y, sa * dy.x + ca * dy.y);
                float2 gradientXB = float2(cb * dx.x - sb * dx.y, sb * dx.x + cb * dx.y);
                float2 gradientYB = float2(cb * dy.x - sb * dy.y, sb * dy.x + cb * dy.y);
                float2 gradientXC = float2(cc * dx.x - sc * dx.y, sc * dx.x + cc * dx.y);
                float2 gradientYC = float2(cc * dy.x - sc * dy.y, sc * dy.x + cc * dy.y);
                Layer a = ReadLayer(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                    TEXTURE2D_ARGS(maskMap, maskSampler), uvA, viewFilter, gradientXA, gradientYA);
                a.normalXY = half2(ca * a.normalXY.x + sa * a.normalXY.y, -sa * a.normalXY.x + ca * a.normalXY.y);
                Layer b = ReadLayer(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                    TEXTURE2D_ARGS(maskMap, maskSampler), uvB, viewFilter, gradientXB, gradientYB);
                b.normalXY = half2(cb * b.normalXY.x + sb * b.normalXY.y, -sb * b.normalXY.x + cb * b.normalXY.y);
                Layer c = ReadLayer(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                    TEXTURE2D_ARGS(maskMap, maskSampler), uvC, viewFilter, gradientXC, gradientYC);
                c.normalXY = half2(cc * c.normalXY.x + sc * c.normalXY.y, -sc * c.normalXY.x + cc * c.normalXY.y);
                Layer mixed;
                mixed.albedo = a.albedo*weights.x + b.albedo*weights.y + c.albedo*weights.z;
                mixed.normalXY = a.normalXY*weights.x + b.normalXY*weights.y + c.normalXY*weights.z;
                mixed.height = a.height*weights.x + b.height*weights.y + c.height*weights.z;
                mixed.roughness = a.roughness*weights.x + b.roughness*weights.y + c.roughness*weights.z;
                mixed.occlusion = a.occlusion*weights.x + b.occlusion*weights.y + c.occlusion*weights.z;
                // Blending independent patches reduces variance at their shared edges.
                // Restore that variance around the actual texture mean so the lattice
                // cannot become a network of pale, flattened seams.
                half varianceScale = rsqrt(dot(weights, weights));
                half3 mean = SAMPLE_TEXTURE2D_LOD(albedoMap, albedoSampler, float2(.5,.5), 12).rgb;
                mixed.albedo = max(mean + (mixed.albedo-mean)*varianceScale, 0);
                mixed.normalXY *= varianceScale;
                return mixed;
            }

            void GroundFrame(half3 normalGeo, out half3 tangent, out half3 bitangent)
            {
                // The old projected X/Z vectors became parallel on steep faces.
                half3 reference = abs(normalGeo.z) < 0.95 ? half3(0, 0, 1) : half3(0, 1, 0);
                tangent = normalize(cross(normalGeo, reference));
                bitangent = normalize(cross(tangent, normalGeo));
            }

            half2 PlaneNormal(half2 detail, half3 axisU, half3 axisV, half3 normalGeo,
                              half3 tangent, half3 bitangent)
            {
                half3 perturbation = axisU * detail.x + axisV * detail.y;
                perturbation -= normalGeo * dot(perturbation, normalGeo);
                return half2(dot(perturbation, tangent), dot(perturbation, bitangent));
            }

            // World-axis projection follows the surface normal. Flat ground reads
            // only XZ; embankments blend the vertical planes without stretched UVs.
            // Projection reference: Unity Shader Graph Triplanar Node documentation.
            Layer SampleSet(TEXTURE2D_PARAM(albedoMap, albedoSampler), TEXTURE2D_PARAM(normalMap, normalSampler),
                            TEXTURE2D_PARAM(maskMap, maskSampler), float3 positionWS, half3 normalGeo,
                            float tiling, float variation)
            {
                half3 tangent, bitangent;
                GroundFrame(normalGeo, tangent, bitangent);
                // Keep the nearby game view detailed even on a narrow phone screen.
                float viewFilter = smoothstep(65.0, 180.0, distance(positionWS, _WorldSpaceCameraPos));
                half3 weights = abs(normalGeo);
                weights *= weights; weights *= weights;
                weights /= max(dot(weights, half3(1, 1, 1)), 0.0001);
                Layer result = (Layer)0;
                UNITY_BRANCH
                if(weights.y > 0.001)
                {
                    Layer plane = SamplePlane(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                              TEXTURE2D_ARGS(maskMap, maskSampler), positionWS.xz, tiling, variation, viewFilter);
                    result.albedo += plane.albedo * weights.y;
                    result.normalXY += PlaneNormal(plane.normalXY, half3(1,0,0), half3(0,0,1), normalGeo, tangent, bitangent) * weights.y;
                    result.height += plane.height * weights.y;
                    result.roughness += plane.roughness * weights.y;
                    result.occlusion += plane.occlusion * weights.y;
                }
                UNITY_BRANCH
                if(weights.x > 0.001)
                {
                    Layer plane = SamplePlane(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                              TEXTURE2D_ARGS(maskMap, maskSampler), positionWS.zy, tiling, variation, viewFilter);
                    result.albedo += plane.albedo * weights.x;
                    result.normalXY += PlaneNormal(plane.normalXY, half3(0,0,1), half3(0,1,0), normalGeo, tangent, bitangent) * weights.x;
                    result.height += plane.height * weights.x;
                    result.roughness += plane.roughness * weights.x;
                    result.occlusion += plane.occlusion * weights.x;
                }
                UNITY_BRANCH
                if(weights.z > 0.001)
                {
                    Layer plane = SamplePlane(TEXTURE2D_ARGS(albedoMap, albedoSampler), TEXTURE2D_ARGS(normalMap, normalSampler),
                                              TEXTURE2D_ARGS(maskMap, maskSampler), positionWS.xy, tiling, variation, viewFilter);
                    result.albedo += plane.albedo * weights.z;
                    result.normalXY += PlaneNormal(plane.normalXY, half3(1,0,0), half3(0,1,0), normalGeo, tangent, bitangent) * weights.z;
                    result.height += plane.height * weights.z;
                    result.roughness += plane.roughness * weights.z;
                    result.occlusion += plane.occlusion * weights.z;
                }
                return result;
            }

            // Круги от капель: клетки по 55 см, в каждой своя капля со своим сдвигом во времени.
            // В морось капает в немногих клетках, в ливень — почти во всех. xy — наклон
            // нормали, z — гребни: серое небо в ряби почти не меняется, гребни подсвечиваем.
            half3 RainRipples(float2 worldXZ, float time, half rain)
            {
                float3 total = float3(0, 0, 0);
                UNITY_UNROLL
                for (int layer = 0; layer < RIPPLE_LAYERS; layer++)
                {
                    float2 p = worldXZ / 0.55 + float2(layer * 0.37, layer * 0.71);
                    float2 cell = floor(p);
                    float2 f = frac(p);
                    float seed = Hash21(cell + layer * 17.13);
                    float active = step(seed, rain * 0.9 + 0.05);
                    float2 centre = 0.3 + 0.4 * float2(Hash21(cell + 3.17), Hash21(cell + 7.73));
                    float age = frac(time * 1.1 + seed * 7.0);
                    float2 delta = f - centre;
                    float d = length(delta);
                    float ring = d - age * 0.45;
                    float envelope = saturate(1.0 - abs(ring) / 0.07) * (1.0 - age) * active;
                    float wave = sin(ring * 70.0);
                    total.xy += delta / max(d, 0.001) * wave * envelope;
                    total.z += max(wave, 0.0) * envelope;
                }
                half strength = saturate(rain * 3.0);
                return half3(total.xy * 0.45 * strength, total.z * strength);
            }

            half3 Saturate(half3 colour, half saturation)
            {
                half luma = dot(colour, half3(0.2126, 0.7152, 0.0722));
                return max(lerp(half3(luma, luma, luma), colour, saturation), 0);
            }

            half4 Frag(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float2 worldXZ = input.positionWS.xz;
                half3 normalGeo = normalize(input.normalWS);
            #if defined(_KROMKA_LAIR_BLEND)
                // Flip native backfaces, never the upward terrain normal at the contact.
                normalGeo = normalize(lerp(normalize(input.soilNormalWS), normalGeo * IS_FRONT_VFACE(facing,1.0,-1.0), saturate(input.nativeUvWeight.w)));
            #endif
                float variation = ValueNoise(worldXZ * 0.071) * 0.7 + ValueNoise(worldXZ * 0.193 + 11.3) * 0.3;

                half3 macro = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                half3 surface = SAMPLE_TEXTURE2D(_SurfaceMask, sampler_SurfaceMask, input.uv).rgb;
                half3 riverBank = SAMPLE_TEXTURE2D(_RiverBankMask, sampler_RiverBankMask, input.uv).rgb;

                Layer ground = SampleSet(TEXTURE2D_ARGS(_GroundAlbedo, sampler_GroundAlbedo),
                                         TEXTURE2D_ARGS(_GroundNormal, sampler_GroundNormal),
                                         TEXTURE2D_ARGS(_GroundMask, sampler_GroundMask),
                                         input.positionWS, normalGeo, _GroundTiling, variation);
                ground.albedo = Saturate(ground.albedo * _GroundTint.rgb, _GroundSaturation);

                // Средний цвет набора зоны (самый мелкий mip): им подкрашены колея и грязь.
                half3 groundMean = Saturate(SAMPLE_TEXTURE2D_LOD(_GroundAlbedo, sampler_GroundAlbedo, float2(0.5, 0.5), 12).rgb
                    * _GroundTint.rgb, _GroundSaturation);

                Layer layer = ground;
                UNITY_BRANCH
                if (surface.r > 0.004 || riverBank.g > 0.004)
                {
                    Layer path = SampleSet(TEXTURE2D_ARGS(_PathAlbedo, sampler_PathAlbedo),
                                           TEXTURE2D_ARGS(_PathNormal, sampler_PathNormal),
                                           TEXTURE2D_ARGS(_PathMask, sampler_PathMask),
                                           input.positionWS, normalGeo, _PathTiling, 1.0 - variation);
                    // Колея из того же грунта: гравий троп подкрашен средним цветом набора зоны.
                    half3 pathMean = SAMPLE_TEXTURE2D_LOD(_PathAlbedo, sampler_PathAlbedo, float2(0.5, 0.5), 12).rgb * _PathTint.rgb;
                    path.albedo = Saturate(path.albedo * _PathTint.rgb, _PathSaturation)
                        * lerp(half3(1, 1, 1), groundMean / max(pathMean, half3(0.05, 0.05, 0.05)), _PathGroundColour);
                    // По высоте: на краю тропы камни колеи выступают над грунтом, а не тают.
                    half w = saturate((surface.r - 0.5) * 3.0 + (path.height - ground.height) * 1.2 + 0.5);
                    // Exposed sediment is lighter and coarser than the wet lip.
                    half3 sediment = path.albedo * 1.15;
                    path.albedo = lerp(path.albedo, sediment, riverBank.g);
                    w = max(w, riverBank.g);
                    layer.albedo = lerp(ground.albedo, path.albedo, w);
                    layer.normalXY = lerp(ground.normalXY, path.normalXY, w);
                    layer.height = lerp(ground.height, path.height, w);
                    layer.roughness = lerp(ground.roughness, path.roughness, w);
                    layer.occlusion = lerp(ground.occlusion, path.occlusion, w);
                }

                // A separate fine sediment layer leaves the existing road gravel
                // and wet silt intact. Its world-distance mask fades into soil.
            #if defined(ROA_GROUND_SHORE_SAND)
                half sandWeight = saturate(riverBank.b * _ShoreSandEnabled) * (1.0 - saturate(surface.r));
                UNITY_BRANCH
                if (sandWeight > 0.004)
                {
                    half3 sand = SAMPLE_TEXTURE2D(_ShoreSandAlbedo, sampler_ShoreSandAlbedo,
                        input.positionWS.xz / max(_ShoreSandTiling, 0.5)).rgb;
                    sand = Saturate(sand * _ShoreSandTint.rgb, _ShoreSandSaturation);
                    layer.albedo = lerp(layer.albedo, sand, sandWeight);
                    layer.normalXY *= 1.0 - sandWeight * 0.65;
                    layer.roughness = lerp(layer.roughness, 0.9, sandWeight);
                }
            #endif

                // Крупные пятна запечённой карты: отношение к её среднему цвету, чтобы
                // собственный цвет набора остался, а гарь и светлые пятна проступили.
                half3 macroRatio = macro / max(_MacroMean.rgb, half3(0.05, 0.05, 0.05));
                half3 albedo = layer.albedo * clamp(lerp(half3(1, 1, 1), macroRatio, _MacroStrength), 0.35, 1.7);

            #if defined(_KROMKA_SERVICE_PATH)
                // Lay the registered soil scan into the surface before rain, tracks, shadows and fog.
                float2 trailUV = (worldXZ - _ServicePathRect.xy) * _ServicePathRect.zw;
                float2 trailDx = ddx(trailUV), trailDy = ddy(trailUV);
                UNITY_BRANCH
                if (all(trailUV >= 0.0) && all(trailUV <= 1.0))
                {
                    half4 trail = SAMPLE_TEXTURE2D_GRAD(_ServicePath, sampler_ServicePath, trailUV, trailDx, trailDy);
                    albedo = lerp(albedo, trail.rgb, trail.a);
                    half2 relief = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_ServicePathNormal, sampler_ServicePath, trailUV, trailDx, trailDy)).xy;
                    layer.normalXY = lerp(layer.normalXY, layer.normalXY * 0.28 + relief * 0.88, trail.a);
                    layer.roughness = lerp(layer.roughness, 0.92, trail.a);
                    layer.occlusion = lerp(layer.occlusion, 0.94, trail.a);
                    surface.r = max(surface.r, 0.8 * trail.a);
                }
            #endif

                // Гарь: сажа в углублениях.
                half scorch = surface.g;
                albedo *= lerp(half3(1, 1, 1), half3(0.42, 0.38, 0.35) * (0.7 + 0.6 * layer.height), scorch * 0.85);
                layer.roughness = lerp(layer.roughness, 1.0, scorch * 0.5);

                // Низины — крупный шум по миру: в них сначала грязь, потом лужи.
                half basin = 0;
                UNITY_BRANCH
                if (_Mud > 0.01 || riverBank.r > 0.004 || _Puddles > 0.01)
                    basin = ValueNoise(worldXZ * 0.085 + 3.7) * 0.65 + ValueNoise(worldXZ * 0.21 - 5.1) * 0.35;

                // Грязь после дождя: проступает на тропах и в низинах, бугры гравия остаются сверху.
                half mudWeight = 0;
                UNITY_BRANCH
                if (_Mud > 0.01 || riverBank.r > 0.004)
                {
                    Layer mud = SampleSet(TEXTURE2D_ARGS(_MudAlbedo, sampler_MudAlbedo), TEXTURE2D_ARGS(_MudNormal, sampler_MudNormal),
                                          TEXTURE2D_ARGS(_MudMask, sampler_MudMask), input.positionWS, normalGeo, _MudTiling, 1.0 - variation);
                    // Тропы раскисают целиком, открытый грунт — только в самых низких местах.
                    half affinity = surface.r * 0.6 + (1.0 - basin) * 0.55;
                    mudWeight = saturate((_Mud * affinity - layer.height * 0.35 - 0.2) * 3.5);
                    mudWeight = max(mudWeight, riverBank.r);
                    half3 mudMean = SAMPLE_TEXTURE2D_LOD(_MudAlbedo, sampler_MudAlbedo, float2(0.5, 0.5), 12).rgb * _MudTint.rgb;
                    half3 mudAlbedo = Saturate(mud.albedo * _MudTint.rgb, _MudSaturation)
                        * lerp(half3(1, 1, 1), groundMean / max(mudMean, half3(0.05, 0.05, 0.05)), _MudGroundColour);
                    mudAlbedo *= lerp(1.0, 0.84, riverBank.r);
                    albedo = lerp(albedo, mudAlbedo, mudWeight);
                    layer.normalXY = lerp(layer.normalXY, mud.normalXY, mudWeight);
                    layer.height = lerp(layer.height, mud.height * 0.6, mudWeight);
                    layer.roughness = lerp(layer.roughness, mud.roughness * 0.75, mudWeight);
                    layer.occlusion = lerp(layer.occlusion, mud.occlusion, mudWeight);
                }

                // Следы: глубину отпечатка на момент шага пишет RoaGroundPrints; здесь — только
                // местная поправка (тропа держит след хуже грунта, свежая грязь лучше, в воде
                // следов нет). Отпечаток опускает грунт — вода и темнота сначала в нём, стенки
                // лепит наклон нормали по соседним текселям карты (на телефоне без него).
                half printDepth = 0;
                half2 printSlope = half2(0, 0);
                UNITY_BRANCH
                if (_KromkaPrintStrength > 0.001)
                {
                    float2 printUV = (worldXZ - _KromkaPrintWindow.xy) * _KromkaPrintWindow.z + 0.5;
                    float2 edge = abs(printUV - 0.5);
                    half inWindow = saturate((0.5 - max(edge.x, edge.y)) * 30.0);
                    // Под грязью твёрдость тропы уже не важна: след держит сама грязь.
                    half keep = lerp(1.0, _PathPrints / max(_GroundPrints, 0.05), surface.r);
                    keep = min(lerp(keep, max(keep, _MudPrints / max(_GroundPrints, 0.05)), mudWeight), 1.5);
                    half scale = inWindow * keep * (1.0 - surface.b) * _KromkaPrintStrength;
                    half p0 = SAMPLE_TEXTURE2D_LOD(_KromkaPrintMap, sampler_KromkaPrintMap, printUV, 0).r;
                    printDepth = saturate(p0 * scale);
                #if !defined(_KROMKA_GROUND_LITE)
                    float texel = _KromkaPrintWindow.w;
                    half px = SAMPLE_TEXTURE2D_LOD(_KromkaPrintMap, sampler_KromkaPrintMap, printUV + float2(texel, 0), 0).r;
                    half pz = SAMPLE_TEXTURE2D_LOD(_KromkaPrintMap, sampler_KromkaPrintMap, printUV + float2(0, texel), 0).r;
                    // Полная глубина отпечатка — 3,5 см; наклон стенки — разница глубин на тексель.
                    half metresPerTexel = _KromkaPrintWindow.w / _KromkaPrintWindow.z;
                    printSlope = half2(px - p0, pz - p0) * (0.035 / metresPerTexel) * scale;
                #endif
                    // Подошва уплотняет и приглаживает грунт: внутри следа темнее и ровнее.
                    albedo *= 1.0 - printDepth * (0.2 + 0.1 * _Wetness);
                    layer.normalXY *= 1.0 - printDepth * 0.7;
                    layer.height = saturate(layer.height - printDepth * 0.55);
                    layer.roughness = lerp(layer.roughness, layer.roughness * 0.75, printDepth * 0.5);
                }

                half2 normalXY = layer.normalXY * _NormalStrength;
                half smoothness = (1.0 - layer.roughness) * _DrySmoothness;

                // Мокрая земля: вода сначала во впадинах — они темнеют и блестят раньше бугров,
                // плёнка сглаживает рельеф.
                half wet = saturate(max(_Wetness, riverBank.r * 0.88) * (1.35 - layer.height * 0.7));
                albedo *= 1.0 - wet * (0.4 - 0.12 * layer.height);
                smoothness = lerp(smoothness, lerp(0.74, 0.46, layer.height), sqrt(wet));
                normalXY *= 1.0 - wet * 0.45;
                normalXY += printSlope;

                // Лужи: вода стоит в низинах и в колеях троп, сначала во впадинах текстуры; у
                // края — мелко (видно дно), к середине — тёмная гладь, отражающая небо.
                half puddle = 0;
                UNITY_BRANCH
                if (_Puddles > 0.01)
                {
                    // Пятна около двух метров (мелкий шум) с тягой к низинам и колеям троп.
                    half field = ValueNoise(worldXZ * 0.45 + 9.1) * 0.55 + ValueNoise(worldXZ * 1.1 - 2.3) * 0.2 + basin * 0.25;
                    half floorHeight = field * 0.75 + layer.height * 0.25 - surface.r * 0.15;
                    half level = _Puddles * 0.4;
                    // Кромка воды чёткая, вокруг — полоса набухшего тёмного грунта.
                    half soaked = saturate((level + 0.035 - floorHeight) / 0.035);
                    albedo *= 1.0 - soaked * 0.22;
                    smoothness = lerp(smoothness, max(smoothness, 0.8), soaked);
                    puddle = saturate((level - floorHeight) / 0.012);
                    half depth = saturate((level - floorHeight) / 0.05);
                    // Глубокие следы (в грязи) набирают воду раньше луж.
                    half printFill = saturate((printDepth - 0.3) * 2.5) * saturate(_Puddles * 3.0);
                    puddle = max(puddle, printFill);
                    depth = max(depth, printFill * 0.3);
                    half3 murky = albedo * 0.3 + _WaterColour.rgb * 0.5;
                    albedo = lerp(albedo, lerp(albedo * 0.72, murky, depth), puddle);
                    smoothness = lerp(smoothness, 0.965, puddle);
                    normalXY *= 1.0 - puddle * (0.65 + 0.35 * depth);
                }

                // Вода с карты сервера: тёмная мутная гладь, у берега — мокрое дно.
                half water = surface.b;
                half waterSurface = max(water, puddle);
                half rippleCrest = 0;
                UNITY_BRANCH
                if (waterSurface > 0.004)
                {
                    // Рябь — две бегущие выборки нормалей грунта с крупного mip (без производных),
                    // сильно смягчённые; в дождь поверх — круги от капель.
                    float t = _Time.y;
                    half2 waves = (UnpackNormal(SAMPLE_TEXTURE2D_LOD(_GroundNormal, sampler_GroundNormal,
                                        worldXZ * 0.11 + float2(t * 0.021, t * 0.013), 3)).xy
                                 + UnpackNormal(SAMPLE_TEXTURE2D_LOD(_GroundNormal, sampler_GroundNormal,
                                        worldXZ * 0.17 - float2(t * 0.017, -t * 0.025), 3)).xy) * 0.07;
                    half3 ripples = _Rain > 0.01 ? RainRipples(worldXZ, t, _Rain) : half3(0, 0, 0);
                    normalXY = lerp(normalXY, waves * water + ripples.xy, waterSurface);
                    rippleCrest = ripples.z * waterSurface;
                }
                half3 deepWater = lerp(_WaterColour.rgb, macro * 0.4, 0.25);
                albedo = lerp(albedo, lerp(albedo * 0.55, deepWater, saturate(water * 1.6 - 0.3)), water);
                smoothness = lerp(smoothness, 0.955, water);

                albedo *= _BaseColor.rgb;

                // Касательные — оси мира: X вдоль u, Z вдоль v (развёртка наборов идёт по XZ).
                half3 tangent, bitangent;
                GroundFrame(normalGeo, tangent, bitangent);
                half normalZ = sqrt(saturate(1.0 - dot(normalXY, normalXY)));
                half3 normalWS = normalize(tangent * normalXY.x + bitangent * normalXY.y + normalGeo * normalZ);

            #if defined(_KROMKA_LAIR_BLEND)
                // Both materials use the same world-space soil, macro map, weather
                // and light. Native UVs/details survive above the contact band.
                float3 lairLocal = mul(_LairWorldToLocal, float4(input.positionWS,1)).xyz;
                float patch = ValueNoise(lairLocal.xz*.43+12.7)*.65 + ValueNoise(lairLocal.xz*1.19-7.3)*.35;
                half nativeWeight = saturate(input.nativeUvWeight.z);
                nativeWeight = saturate(nativeWeight + (patch-.5)*_LairPatchStrength*4*nativeWeight*(1-nativeWeight));
                half3 nativeAlbedo = SAMPLE_TEXTURE2D(_LairAlbedo, sampler_GroundAlbedo, input.nativeUvWeight.xy).rgb * _LairTint.rgb;
                half toneWeight = 1-smoothstep(_LairToneHeights.x,_LairToneHeights.y,lairLocal.y);
                half3 originalAlbedo = nativeAlbedo;
                nativeAlbedo = Saturate(nativeAlbedo * _LairToneTint.rgb, _LairSaturation);
                half3 soilGrain = clamp(ground.albedo / max(groundMean,half3(.06,.06,.06)),.65,1.4);
                nativeAlbedo *= lerp(half3(1,1,1),soilGrain,_LairGrainStrength);
                nativeAlbedo = lerp(originalAlbedo,nativeAlbedo,toneWeight);
                half3 nativeNormal = UnpackNormalScale(SAMPLE_TEXTURE2D(_LairNormal, sampler_GroundAlbedo, input.nativeUvWeight.xy), _LairNormalScale);
                half3 nativeTangent = normalize(input.nativeTangentWS.xyz);
                half3 nativeBitangent = cross(normalGeo, nativeTangent) * input.nativeTangentWS.w;
                half3 nativeWorldNormal = normalize(nativeTangent * nativeNormal.x + nativeBitangent * nativeNormal.y + normalGeo * nativeNormal.z);
                half nativeRoughness = SAMPLE_TEXTURE2D(_LairRoughnessMap, sampler_GroundAlbedo, input.nativeUvWeight.xy).g * _LairRoughness;
                albedo = lerp(albedo, nativeAlbedo * _BaseColor.rgb * (1.0 - wet * 0.28), nativeWeight);
                nativeWorldNormal = normalize(nativeWorldNormal + (tangent*layer.normalXY.x + bitangent*layer.normalXY.y)*_LairGrainStrength*toneWeight*.35);
                // Colour may cross a wider soil band without flattening the raised sculpture.
                half normalWeight = saturate(input.nativeUvWeight.w);
                normalWeight = saturate(normalWeight + (patch-.5)*_LairPatchStrength*4*normalWeight*(1-normalWeight));
                normalWS = normalize(lerp(normalWS, nativeWorldNormal, normalWeight));
                smoothness = lerp(smoothness, 1.0 - nativeRoughness, nativeWeight);
                layer.occlusion = lerp(layer.occlusion, 1.0, nativeWeight);
                // A narrow, irregular worn approach stays inside this lair footprint.
                float2 approach = (lairLocal.xz - float2(_LairMouth.x,_LairMouth.y+_LairTrailDirection*_LairTrailOffset)) / float2(_LairMouth.z*1.25,_LairMouth.w);
                half worn = (1-smoothstep(.22,1.0,dot(approach,approach)+(.5-patch)*.3)) * (1-smoothstep(.4,1.3,lairLocal.y));
                float forward = (lairLocal.z-_LairMouth.y)*_LairTrailDirection;
                float trackRow = floor(forward*1.55);
                float stride = frac(forward*1.55)-.5;
                float lane = abs(lairLocal.x-_LairMouth.x)-(.42 + sin(trackRow*1.7)*.08);
                float scratch = length(float2(lane/.12,stride/.29));
                half tracks = (1-smoothstep(.35,1.0,scratch))*smoothstep(.25,.8,forward)*(1-smoothstep(max(.3,_LairTrailEnd-.7),_LairTrailEnd,forward));
                if(_LairTrackStyle > .5 && _LairTrackStyle < 1.5)
                    tracks *= .8 + .2*sin(lane*70); // Small paw/claw scuffs.
                else if(_LairTrackStyle > 1.5 && _LairTrackStyle < 2.5)
                    tracks = (1-smoothstep(.04,.15,abs(lane)))*(.55+.45*sin(forward*8))*worn; // Scraped earth.
                else if(_LairTrackStyle > 2.5 && _LairTrackStyle < 3.5)
                    tracks = (1-smoothstep(.12,.36,abs(lane)))*(.6+.4*patch)*worn; // Irregular drag trail.
                else if(_LairTrackStyle > 3.5)
                    tracks *= smoothstep(.012,.045,abs(lane)); // Cloven hoof centre.
                tracks *= (1-smoothstep(.35,1,lairLocal.y))*_LairTrackStrength;
                worn *= _LairWearStrength;
                albedo *= 1-worn*.15-tracks*.18;
                normalWS=normalize(normalWS + (tangent*sin(stride*10)+bitangent*lane)*tracks*.055);
                smoothness = lerp(smoothness,.035,worn*.65);
            #endif

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                inputData.shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #else
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #endif
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                inputData.vertexLighting = input.vertexLight;
            #endif
                inputData.bakedGI = SampleSH(normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo * RoaCloudShade(input.positionWS);
                surfaceData.metallic = saturate(_Metallic);
                surfaceData.specular = half3(0, 0, 0);
                surfaceData.smoothness = smoothness;
                surfaceData.normalTS = half3(normalXY, normalZ);
                surfaceData.occlusion = lerp(1.0, layer.occlusion, 0.8);
                surfaceData.alpha = 1;

                // Небо в воде. Камера смотрит почти сверху, Френель воды там 2–4 %, и лужа
                // читалась бы тёмным пятном; добавляем отражение неба из пробы, как при
                // пологом взгляде (приём многих игр). Круги от капель рябят это отражение.
                UNITY_BRANCH
                if (waterSurface > 0.004)
                {
                    half3 reflectDir = reflect(-inputData.viewDirectionWS, normalWS);
                    half grazing = 1.0 - saturate(dot(normalWS, inputData.viewDirectionWS));
                    half3 sky = GlossyEnvironmentReflection(reflectDir, input.positionWS, 0.04, 1.0, inputData.normalizedScreenSpaceUV);
                    surfaceData.emission = sky * (waterSurface * (0.16 + 0.34 * grazing * grazing * grazing) + rippleCrest * 0.3);
                }

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = 1;
                return color;
            }
            ENDHLSL
        }

        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma shader_feature_local _KROMKA_LAIR_BLEND
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            struct ShadowAttributes { float4 positionOS:POSITION; float3 normalOS:NORMAL; float3 lairWeight:TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct ShadowVaryings { float4 positionCS:SV_POSITION; half coverage:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            ShadowVaryings ShadowVert(ShadowAttributes input)
            {
                ShadowVaryings output=(ShadowVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 world=TransformObjectToWorld(input.positionOS.xyz);
                float3 normal=TransformObjectToWorldNormal(input.normalOS);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 direction=normalize(_LightPosition-world);
            #else
                float3 direction=_LightDirection;
            #endif
                output.positionCS=TransformWorldToHClip(ApplyShadowBias(world,normal,direction));
            #if UNITY_REVERSED_Z
                output.positionCS.z=min(output.positionCS.z,UNITY_NEAR_CLIP_VALUE);
            #else
                output.positionCS.z=max(output.positionCS.z,UNITY_NEAR_CLIP_VALUE);
            #endif
                output.coverage=input.lairWeight.z;
                return output;
            }
            half4 ShadowFrag(ShadowVaryings input):SV_Target
            {
            #if defined(_KROMKA_LAIR_BLEND)
                // Earth already merged into terrain must not cast an opaque base-disc shadow.
                // Native raised roots and the inner mound retain their shadows.
                clip(input.coverage-.5);
            #endif
                return 0;
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Lit"
}
