'use strict';
const assert=require('node:assert/strict');
const clamp=x=>Math.max(0,Math.min(1,x)),smooth=(a,b,x)=>{const t=clamp((x-a)/(b-a));return t*t*(3-2*t);};
function hash01(x,z,salt=0){let n=(Math.imul(x|0,374761393)+Math.imul(z|0,668265263)+Math.imul(salt|0,1442695041))|0;n=Math.imul(n^(n>>>13),1274126177);return((n^(n>>>16))>>>0)/4294967296;}
function noise(x,z,span,salt){const ax=Math.floor(x/span),az=Math.floor(z/span),tx=smooth(0,1,x/span-ax),tz=smooth(0,1,z/span-az),lerp=(a,b,t)=>a+(b-a)*t;return lerp(lerp(hash01(ax,az,salt),hash01(ax+1,az,salt),tx),lerp(hash01(ax,az+1,salt),hash01(ax+1,az+1,salt),tx),tz);}
function validatePolicy(policy){assert.equal(policy.schema,'roa.ecologicalHabitatPolicy.v1');assert.equal(policy.coordinateSpace,'canonical-map-XY-common-metres320');for(const key of ['clusterMapCoarse','clusterMapFine','candidateSpacingMap','wetMarginDistance','wetMarginHeight','dryBankDistance','dryBankMaxHeight','maximumPlantSlopeDegrees','maximumRockSlopeDegrees','maximumSupportSpreadMetres'])assert(Number.isFinite(policy[key])&&policy[key]>0,'Invalid habitat policy '+key);assert(policy.dryBankDistance>policy.wetMarginDistance);assert(new Set(policy.regions.map(r=>r.id)).size===policy.regions.length);for(const r of policy.regions)for(const key of ['soil','woodland','rock'])assert(Number.isFinite(r[key])&&r[key]>=0&&r[key]<=1);return policy;}
function regionalTraits(policy,profile,mapX,mapY,profileAt){const regions=new Map(policy.regions.map(r=>[r.id,r])),ax=Math.floor(mapX/20-.5),ay=Math.floor(mapY/20-.5),fx=smooth(0,1,mapX/20-.5-ax),fy=smooth(0,1,mapY/20-.5-ay),out={soil:0,woodland:0,rock:0};let total=0;for(let i=0;i<2;i++)for(let j=0;j<2;j++){const p=profileAt?.(ax+i,ay+j);if(!p)continue;const r=regions.get(p.region);assert(r,'Unknown actual habitat region '+p.region);const w=(i?fx:1-fx)*(j?fy:1-fy);total+=w;for(const k of Object.keys(out))out[k]+=r[k]*w;}if(!total){const r=regions.get(profile.region);assert(r,'Unknown actual habitat region '+profile.region);return{soil:r.soil,woodland:r.woodland,rock:r.rock};}for(const k of Object.keys(out))out[k]/=total;return out;}
function classify(policy,{mapX,mapY,slope,wet,shoreDistance=Infinity,heightAboveWater=Infinity,concavity=0,maintained=false,traits}){
 assert([mapX,mapY,slope,concavity].every(Number.isFinite)&&slope>=0&&typeof wet==='boolean'&&traits,'Missing actual habitat samples');
 const cluster=.65*noise(mapX,mapY,policy.clusterMapCoarse,31)+.35*noise(mapX,mapY,policy.clusterMapFine,67),plants=[],result={community:'open-rock',allowedModels:plants,coverPlant:0,coverRock:0,cluster,moisturePotential:0};
 if(maintained){result.community='maintained';return result;}if(wet){result.community='wet-margin';return result;}
 const nearby=Number.isFinite(shoreDistance)&&Number.isFinite(heightAboveWater),bankMoisture=nearby?(1-smooth(4,40,shoreDistance))*(1-smooth(.5,5,heightAboveWater)):0,concave=clamp(concavity/2),moisture=Math.max(bankMoisture,concave*.6);result.moisturePotential=moisture;
 if(nearby&&shoreDistance<policy.wetMarginDistance&&heightAboveWater<policy.wetMarginHeight){result.community='wet-margin';return result;}
 const gentle=1-smooth(Math.tan(18*Math.PI/180),Math.tan(policy.maximumPlantSlopeDegrees*Math.PI/180),slope),patch=smooth(.28,.68,cluster),dry=1-smooth(.5,.85,moisture),soil=traits.soil*patch*gentle*dry;
 result.coverRock=traits.rock*(.04+.20*(1-patch))*(1-smooth(Math.tan(25*Math.PI/180),Math.tan(policy.maximumRockSlopeDegrees*Math.PI/180),slope));
 if(soil<.025)return result;
 result.community=nearby&&shoreDistance<=policy.dryBankDistance&&heightAboveWater>=policy.wetMarginHeight&&heightAboveWater<=policy.dryBankMaxHeight?'dry-bank-scrub':traits.woodland*patch>.32&&slope<Math.tan(24*Math.PI/180)?'dry-woodland-remnant':'dry-scrub';
 plants.push('dryBush');if(result.community==='dry-woodland-remnant')plants.push('deadTreeA','deadTreeB','deadTreeC');result.coverPlant=.32*soil;return result;
}
// Ecological bank distance and water height are one accepted contact pair.
// Wet-volume membership still comes from the actual water triangle at the point.
function shoreContact(profile,x,z,water){
 assert(Number.isFinite(x)&&Number.isFinite(z)&&water&&typeof water.distance==='number'&&water.distance>=0&&Number.isFinite(water.height),'Missing actual water contact');
 const shore=profile.physicalShore||[];assert(Array.isArray(shore),'Malformed accepted physical shoreline');if(!shore.length)return{shoreDistance:water.distance,waterHeight:water.height,acceptedPhysicalShore:false};
 let best=null;for(const e of shore){assert(e.a&&e.b&&[e.a.x,e.a.z,e.a.h,e.b.x,e.b.z,e.b.h].every(Number.isFinite),'Malformed accepted physical shoreline');const dx=e.b.x-e.a.x,dz=e.b.z-e.a.z,t=clamp(((x-e.a.x)*dx+(z-e.a.z)*dz)/Math.max(1e-12,dx*dx+dz*dz)),distance=Math.hypot(x-e.a.x-dx*t,z-e.a.z-dz*t);if(!best||distance<best.shoreDistance)best={shoreDistance:distance,waterHeight:e.a.h+(e.b.h-e.a.h)*t,acceptedPhysicalShore:true};}
 return best;
}
function sampleHabitat(policy,{profile,x,z,sampleSurface,profileAt,isMaintained,sourceHeightAtMap}){
 const s=sampleSurface(x,z);assert(s&&Number.isFinite(s.height)&&Number.isFinite(s.slope)&&typeof s.wet==='boolean','Actual support required for habitat');
 const scale=profile.gain/160,mapX=profile.mapMinX+(x/profile.width+.5)*profile.mapSpan,mapY=profile.mapMinY+(.5-z/profile.depth)*profile.mapSpan;
 assert(typeof sourceHeightAtMap==='function','Current canonical macrofield is required');const h=sourceHeightAtMap(mapX,mapY);assert(Number.isFinite(h));let concavity=0;for(const[dx,dy]of [[-1,0],[1,0],[0,-1],[0,1]]){const q=sourceHeightAtMap(mapX+dx,mapY+dy);assert(Number.isFinite(q));concavity+=(q-h)*160/4;}
 return classify(policy,{mapX,mapY,slope:s.slope,wet:s.wet,shoreDistance:s.shoreDistance/scale,heightAboveWater:(s.height-s.waterHeight)/scale,concavity,maintained:!!isMaintained?.(x,z),traits:regionalTraits(policy,profile,mapX,mapY,profileAt)});
}

// A context owns this immutable shoreline for its complete ecology pass.
// The tree only rejects boxes farther than the current exact segment result.
// Equal distances retain the original source edge order.
function createShoreContact(profile){
 const source=profile.physicalShore||[];assert(Array.isArray(source),'Malformed accepted physical shoreline');
 const rows=source.map((edge,id)=>{assert(edge.a&&edge.b&&[edge.a.x,edge.a.z,edge.a.h,edge.b.x,edge.b.z,edge.b.h].every(Number.isFinite),'Malformed accepted physical shoreline');const a={...edge.a},b={...edge.b};return{id,a,b,minX:Math.min(a.x,b.x),maxX:Math.max(a.x,b.x),minZ:Math.min(a.z,b.z),maxZ:Math.max(a.z,b.z)};});
 function tree(items){if(!items.length)return null;const node={minX:Math.min(...items.map(e=>e.minX)),maxX:Math.max(...items.map(e=>e.maxX)),minZ:Math.min(...items.map(e=>e.minZ)),maxZ:Math.max(...items.map(e=>e.maxZ))};if(items.length<=8){node.rows=items;return node;}const axis=node.maxX-node.minX>=node.maxZ-node.minZ?'X':'Z';items.sort((a,b)=>(a['min'+axis]+a['max'+axis])-(b['min'+axis]+b['max'+axis])||a.id-b.id);const mid=Math.floor(items.length/2);node.left=tree(items.slice(0,mid));node.right=tree(items.slice(mid));return node;}
 const root=tree(rows);
 return(x,z,water)=>{
  assert(Number.isFinite(x)&&Number.isFinite(z)&&water&&typeof water.distance==='number'&&water.distance>=0&&Number.isFinite(water.height),'Missing actual water contact');
  if(!root)return{shoreDistance:water.distance,waterHeight:water.height,acceptedPhysicalShore:false};let best=null,bestId=Infinity;
  const lower=node=>Math.hypot(Math.max(node.minX-x,0,x-node.maxX),Math.max(node.minZ-z,0,z-node.maxZ));
  function visit(node,bound){if(best&&bound>best.shoreDistance+1e-10*Math.max(1,Math.abs(x),Math.abs(z),bound))return;
   if(node.rows){for(const e of node.rows){const dx=e.b.x-e.a.x,dz=e.b.z-e.a.z,t=clamp(((x-e.a.x)*dx+(z-e.a.z)*dz)/Math.max(1e-12,dx*dx+dz*dz)),distance=Math.hypot(x-e.a.x-dx*t,z-e.a.z-dz*t);if(!best||distance<best.shoreDistance||(distance===best.shoreDistance&&e.id<bestId)){bestId=e.id;best={shoreDistance:distance,waterHeight:e.a.h+(e.b.h-e.a.h)*t,acceptedPhysicalShore:true};}}return;}
   const a=lower(node.left),b=lower(node.right);if(a<=b){visit(node.left,a);visit(node.right,b);}else{visit(node.right,b);visit(node.left,a);}
  }visit(root,lower(root));return best;
 };
}
module.exports={validatePolicy,hash01,noise,regionalTraits,classify,sampleHabitat,shoreContact,createShoreContact};
