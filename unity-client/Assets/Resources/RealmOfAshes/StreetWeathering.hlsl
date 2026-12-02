#ifndef ROA_STREET_WEATHERING
#define ROA_STREET_WEATHERING
// Runtime atmosphere is zero outside Stvor. Static wear follows authored facade
// coordinates, so local scenes and their scaled overview use the same pattern.
float4 _RoaStreetAtmosphere; // cloud amount, wind phase, unused, active
float _RoaStreetAuditBaseline;
half RoaCloudShade(float3 world)
{
    UNITY_BRANCH if (_RoaStreetAtmosphere.x <= 0) return 1;
    float2 p=world.xz*.036+float2(_RoaStreetAtmosphere.y*.012,_RoaStreetAtmosphere.y*.007);
    float field=sin(p.x+sin(p.y*.77))*sin(p.y*.83+p.x*.29);
    return 1-smoothstep(-.15,.65,field)*_RoaStreetAtmosphere.x*.12;
}
half3 RoaFacadeWeathering(half3 color,float3 p,float3 n,float4 facade,out half rough)
{
    float strength=saturate(facade.z)*(1-saturate(_RoaStreetAuditBaseline))*(1-abs(n.y));
    rough=0;
    UNITY_BRANCH if (strength <= 0) return color;
    float wallU=abs(n.x)>abs(n.z)?p.z:p.x;
    float broad=.5+.5*sin(wallU*1.73+sin(wallU*.47)*2.1);
    float streak=pow(saturate(.5+.5*sin(wallU*10.7+sin(wallU*2.31))),6);
    float base=saturate(1-(p.y-facade.x)/(.26+broad*.19));
    float below=facade.y-p.y;
    float runoff=step(0,below)*exp2(-max(0,below)*(3.3+broad*2))*streak;
    float dirt=(base*.18+runoff*.16)*strength;
    color=lerp(color,color*half3(.66,.61,.54),dirt);
    // Small roughness changes give concrete pores and dusty paint different highlights.
    rough=(base*.09+runoff*.04)*strength;
    return color;
}
#endif
