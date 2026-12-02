'use strict';
// Authoring/audit only. Sample the same indexed ground triangles used by Unity.
const fs = require('node:fs');
const path = require('node:path');
const surface = require('../../src/server/sector-surface');
const mesh = require('../../src/server/sector-mesh-patches');
const terrain = require('../../src/server/sector-terrain');
const {createLocationCollision, circleBlockerPenalty} = require('../../src/server/location-collision');
const presentation = require('../../src/server/lair-presentation');
const surfaces = require('../../data/kromka/sector-surfaces.json');
const rules = require('../../data/kromka/lair-placement.json');
const graph = require('../../data/kromka/zone-graph.json');
const ecology = require('../../data/kromka/danger-ecology.json');
const tiers = require('../../data/kromka/tiers.json').enemies.species;
const authored = require('../../data/kromka/open-world-alife.json');
const engineering = require('../../data/kromka/sector-engineering.json');
const root = path.resolve(__dirname,'../..');
const collision = createLocationCollision();
const {parseGlb,readAccessor}=require('./glb');
const radii=new Map(presentation.catalog.lairs.map(m=>{
 const g=parseGlb(path.join(root,'unity-client/Assets/Resources',m.resource+'.glb'));let radius=0;
 for(const mesh of g.json.meshes)for(const primitive of mesh.primitives)for(const v of readAccessor(g,primitive.attributes.POSITION))radius=Math.max(radius,Math.hypot(v[0],v[2]));
 return [m.speciesId,Math.ceil(radius)];
}));
const distance = (p,q)=>Math.hypot(p.x-q.x,p.z-q.z);
const lineDistance = (p,points)=>Math.min(...points.slice(1).map((b,i)=>surface.segmentDistance(p.x,p.z,points[i],b).distance));
function nearest(p,rows) { return rows.length ? Math.min(...rows.map(q=>distance(p,q))) : Infinity; }
function standingDeadwood(o) {
 const r=o.rotation||{},s=o.scale||{},tags=o.tags||[];
 // This authored resource resolves to the rooted SM_Env_Tree_Dead_01 prefab.
 // Fallen wood, crates and arbitrary wood tags do not provide tree cover.
 return o.model==='deadwood'&&(o.prefab||o.model)==='deadwood'&&!o.nativePrefab
  &&o.role==='scenery'&&o.resourceType==='wood'&&['resource','wood','zone-kit'].every(t=>tags.includes(t))
  &&(r.x??0)===0&&(r.z??0)===0&&Number.isFinite(r.y)&&Number.isFinite(s.x)&&s.x>0&&s.x===s.y&&s.x===s.z
  &&Number.isFinite(o.position?.x)&&Number.isFinite(o.position?.y)&&Number.isFinite(o.position?.z);
}
function context(zoneId) {
 const profile=surfaces.profiles.find(p=>p.locationId===zoneId);
 if(!profile)return null;
 const location=JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored',zoneId+'.json')));
 const vertices=new Map(),supportCache=new Map();
 const n=profile.terrainSegments===256?256:128;
 function vertex(ix,iz){
  const key=ix+iz*(n+1);if(vertices.has(key))return vertices.get(key);
  const z=(iz/n-.5)*profile.depth;let x=(ix/n-.5)*profile.width;
  if(ix>0&&ix<n){let closest=profile.width/n/2;for(const e of Math.abs(Math.abs(z)-profile.depth/2)<.0001?profile.waterEdges||[]:profile.visibleShore||[]){
   if(Math.abs(e.b.z-e.a.z)<1e-6||z<Math.min(e.a.z,e.b.z)-.0001||z>Math.max(e.a.z,e.b.z)+.0001)continue;
   const bank=e.a.x+(e.b.x-e.a.x)*(z-e.a.z)/(e.b.z-e.a.z),delta=Math.abs(bank-x);if(delta<closest){closest=delta;x=bank;}
  }}
  // Match the current exposed-ground vertices used by sector-terrain and Unity.
  const result={x,z,h:surface.outdoorGroundHeight(profile,surfaces.relief,x,z)};
  vertices.set(key,result);return result;
 }
 function support(x,z){const key=x+':'+z;if(!supportCache.has(key))supportCache.set(key,mesh.sample(profile,x,z,vertex));return supportCache.get(key);}
 const props=location.objects||[],points=rows=>rows.map(r=>r.position);
 const trees=points(props.filter(o=>standingDeadwood(o)||/tree|root|stump/i.test(o.model+' '+o.nativePrefab)));
 const rocks=points(props.filter(o=>/rock|boulder|rubble/i.test(o.model+' '+o.nativePrefab)));
 const structures=points(props.filter(o=>['structure','building'].includes(o.role)||/shack|ruin|medical|container|workshop|warehouse/i.test(o.model+' '+o.nativePrefab)));
 const water=[];
 // Actual wet samples, not the projection of a river through a high dry hill.
 for(let x=-152;x<=152;x+=8)for(let z=-152;z<=152;z+=8)if(terrain.isWaterAt(zoneId,x,z))water.push({x,z,h:surface.waterAt(profile,x,z).height});
 const roads=(profile.roads||[]).map(r=>({points:r.points?.length>1?r.points:[r.a,r.b],halfWidth:r.halfWidth||0}));
 const arrivals=[...(profile.gates||[]).map(g=>g.entry),...Object.entries(location).filter(([k,v])=>/^entry|^spawn$|^migrationArrival$/.test(k)&&v&&Number.isFinite(v.x)&&Number.isFinite(v.z)).map(([,v])=>v)];
 const blockers=props.flatMap(o=>collision.locationObjectBlockers(o));
 const visuals=props.filter(o=>o.position&&o.footprint&&(o.role==='structure'||o.role==='building'));
 return {zoneId,profile,location,support,trees,rocks,structures,water,roads,arrivals,blockers,visuals,
  hunting:authored.huntingGrounds.filter(s=>s.locationId===zoneId),zone:graph.zones.find(z=>z.id===zoneId)};
}
function features(c,p){
 const ground=c.support(p.x,p.z);if(!ground)return null;
 const wet=c.water.length?c.water.reduce((a,b)=>distance(p,a)<distance(p,b)?a:b):null;
 return {height:ground.height,road:Math.min(...c.roads.map(r=>lineDistance(p,r.points)-r.halfWidth)),tree:nearest(p,c.trees),rock:nearest(p,c.rocks),structure:nearest(p,c.structures),water:wet?distance(p,wet):Infinity,waterHeight:wet?Math.abs(ground.height-wet.h):Infinity};
}
function habitat(c,p,species,f=features(c,p)){
 if(!f)return false;const r=rules.species[species];if(!r)return false;
 for(const key of ['road','tree','rock','structure','water','waterHeight']){
  if(r[key+'Minimum']!=null&&f[key]<r[key+'Minimum'])return false;
  if(r[key+'Maximum']!=null&&f[key]>r[key+'Maximum'])return false;
 }
 return true;
}
function eligible(c){return ecology.species.filter(s=>s.kind!=='traveller'&&s.habitat[c.zone.mode]>0&&s.members.some(m=>tiers[m.type]?.tiers?.includes(c.zone.difficulty)));}
function footprint(species){return radii.get(species)||7;}
function geometry(c,p,others=[],species='dustling_brood'){
 const radius=footprint(species),ground=c.support(p.x,p.z);if(!ground)return 'outside';
 if(Math.abs(p.x)+radius+3>c.profile.width/2||Math.abs(p.z)+radius+3>c.profile.depth/2)return 'border';
 if(others.some(o=>distance(p,o)<rules.minimumSeparation))return 'neighbor';
 if(c.arrivals.some(a=>distance(p,a)<rules.arrivalClearance))return 'arrival';
 if(c.roads.some(r=>lineDistance(p,r.points)<r.halfWidth+radius+3))return 'road';
 if((c.profile.railInfrastructure||[]).some(r=>r.points?.length>1&&lineDistance(p,r.points)<radius+(r.halfWidth||3)+4))return 'rail';
 if((engineering.bridgeGroundCuts||[]).some(b=>b.zone===c.zoneId&&Math.abs(p.x-b.x)<b.halfX+radius+3&&Math.abs(p.z-b.z)<b.halfZ+radius+3))return 'bridge';
 if(c.hunting.some(s=>distance(p,s)<s.radius+radius+8))return 'huntingGround';
 if(c.blockers.some(b=>circleBlockerPenalty(p.x,p.z,radius+1,b)!==0))return 'obstacle';
 if(c.visuals.some(o=>Math.abs(p.x-o.position.x)<o.footprint.x/2+radius&&Math.abs(p.z-o.position.z)<o.footprint.z/2+radius))return 'structure';
 if(terrain.isWaterAt(c.zoneId,p.x,p.z,radius+1))return 'water';
 // Dense area samples, not just the old four checks 2m from the centre.
 for(let dx=-radius;dx<=radius;dx+=2)for(let dz=-radius;dz<=radius;dz+=2){
  if(dx*dx+dz*dz>radius*radius)continue;
  const s=c.support(p.x+dx,p.z+dz);if(!s||Math.abs(s.height-ground.height)>rules.maximumGroundDelta||s.slope>rules.maximumFootprintSlope)return 'slope';
 }
 const m=presentation.definition(species);
 if(m){const points=[m.spawn,m.guard];for(let i=0;i<=10;i++)points.push({x:m.spawn.x+(m.guard.x-m.spawn.x)*i/10,z:m.spawn.z+(m.guard.z-m.spawn.z)*i/10});
  for(const local of points){const q=presentation.point(p,local.x,local.z),s=c.support(q.x,q.z);
   if(!s||s.slope>.5||terrain.isWaterAt(c.zoneId,q.x,q.z,.6)||c.blockers.some(b=>circleBlockerPenalty(q.x,q.z,1,b)!==0))return 'exit';
  }
 }
 return '';
}
module.exports={rules,context,features,habitat,eligible,geometry,footprint,distance};
