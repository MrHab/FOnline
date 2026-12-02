'use strict';
const catalog=require('../../data/kromka/sector-surfaces.json');
const geometry=require('./sector-surface');
const legacy=require('./dam-road-river');
const {utilityBlockers}=require('./sector-utilities');
const shoreMesh=require('./sector-mesh-patches');
const groundLattice=require('./sector-ground-lattice');
const stvorParking=require('./stvor-warehouse-parking');
const stvorStreetGround=require('./stvor-street-ground');
const stvorExcavation=require('./stvor-dam-excavation');
if(catalog.groundLatticeZones?.length||catalog.profiles.some(p=>p.hasGroundLattice||
  p.groundLattice&&Object.keys(p.groundLattice).length))
  groundLattice.assertCatalog(catalog,{expectedZones:catalog.groundLatticeZones});
const profiles=new Map(catalog.profiles.map(p=>[p.locationId,p]));
const tileMasks=new Map();
const meshVertices=new WeakMap();
const meshCells=new WeakMap();
const supportCells=new WeakMap();
const MESH_CELL_CACHE_LIMIT=256;
const find=id=>profiles.get(String(id||'')) || null;
const prepareSavedGroundSupport=()=>stvorStreetGround.prepare(find('sluiceCity'));

// The walking ground is a triangle mesh, not the smooth height function. Match
// BuildGround's b-c diagonal and shoreline-pinned X vertices for server foot
// movement. Vertices are cached only as they are visited by players.
function snapGridX(profile,original,z,segments) {
  if(Math.abs(original)>=profile.width/2-0.0001)return original;
  const boundary=Math.abs(Math.abs(z)-profile.depth/2)<0.0001;
  const edges=boundary?profile.waterEdges:profile.visibleShore;
  let value=original,closest=profile.width/segments/2;
  for(const edge of edges||[]) {
    if(Math.abs(edge.b.z-edge.a.z)<0.000001
      || z<Math.min(edge.a.z,edge.b.z)-0.0001
      || z>Math.max(edge.a.z,edge.b.z)+0.0001)continue;
    const bank=edge.a.x+(edge.b.x-edge.a.x)*(z-edge.a.z)/(edge.b.z-edge.a.z);
    const distance=Math.abs(bank-original);
    if(distance<closest){closest=distance;value=bank;}
  }
  return value;
}
function meshVertex(profile,ix,iz) {
  let cache=meshVertices.get(profile);
  if(!cache){cache=new Map();meshVertices.set(profile,cache);}
  const segments=profile.terrainSegments===256?256:128,key=ix+iz*(segments+1);
  if(cache.has(key))return cache.get(key);
  const z=(iz/segments-0.5)*profile.depth;
  let x=(ix/segments-0.5)*profile.width;
  if(ix>0&&ix<segments)x=snapGridX(profile,x,z,segments);
  const outdoor=geometry.outdoorGroundHeight(profile,catalog.relief,x,z);
  // GridVertex and the patch producer use this same exposed-ground datum.
  // The former render-only skin offset no longer exists in the Unity mesh;
  // applying it here makes every refined exterior edge falsely nonplanar.
  const vertex={x,z,h:outdoor};
  cache.set(key,vertex);
  return vertex;
}
function supportTriangles(triangles) {
  let prepared=supportCells.get(triangles);
  if(prepared)return prepared;
  prepared=[];
  for(const [a,b,c] of triangles) {
    const area=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
    if(Math.abs(area)<1e-8)continue;
    const gradientX=((b.h-a.h)*(c.z-a.z)-(c.h-a.h)*(b.z-a.z))/area;
    const gradientZ=((b.x-a.x)*(c.h-a.h)-(c.x-a.x)*(b.h-a.h))/area;
    prepared.push({a,b,c,area,slope:Math.hypot(gradientX,gradientZ)});
  }
  // The weak key follows the bounded cell cache, including eviction and new
  // authored patch documents. Never retain a second unbounded mesh catalogue.
  supportCells.set(triangles,prepared);
  return prepared;
}
function cellTriangles(profile,ix,iz) {
  let cache=meshCells.get(profile);
  if(!cache||cache.patches!==profile.surfacePatches||cache.lattice!==profile.groundLattice) {
    // Profiles are immutable for a server epoch, like meshVertices. Keep the
    // callback identity stable so refined seam fans can reuse their own cache.
    cache={patches:profile.surfacePatches,lattice:profile.groundLattice,
      vertex:(cx,cz)=>meshVertex(profile,cx,cz),cells:new Map()};
    meshCells.set(profile,cache);
  }
  const key=ix+iz*((profile.terrainSegments===256?256:128)+1);
  let triangles=cache.cells.get(key);
  if(!triangles) {
    triangles=shoreMesh.triangles(profile,ix,iz,cache.vertex);
    if(cache.cells.size>=MESH_CELL_CACHE_LIMIT)cache.cells.delete(cache.cells.keys().next().value);
    cache.cells.set(key,triangles);
  }
  return triangles;
}
function meshSupport(profile,x,z) {
  // Saved Engineered ground already contains the driveway and street grade.
  // Return before the generic/parking pipeline to avoid applying parking twice.
  const saved=stvorStreetGround.support(profile,x,z);
  if(saved!==null)return saved;
  const segments=profile.terrainSegments===256?256:128;
  const stepX=profile.width/segments,stepZ=profile.depth/segments;
  const nominalX=Math.floor((x+profile.width/2)/stepX);
  const iz=Math.floor((z+profile.depth/2)/stepZ);
  if(iz<0||iz>=segments)return null;
  let height=0,slope=-Infinity;
  for(let offset=-1;offset<=1;offset++) {
    const ix=nominalX+offset;
    if(ix<0||ix>=segments)continue;
    for(const triangle of supportTriangles(cellTriangles(profile,ix,iz))) {
      const {a,b,c,area}=triangle;
      // Keep the original barycentric arithmetic and edge tolerance. Invariant
      // plane geometry is calculated once, not for every walking sample.
      const u=((b.x-x)*(c.z-z)-(b.z-z)*(c.x-x))/area;
      const v=((c.x-x)*(a.z-z)-(c.z-z)*(a.x-x))/area;
      const w=1-u-v;
      if(u< -1e-6||v< -1e-6||w< -1e-6||triangle.slope<=slope)continue;
      height=a.h*u+b.h*v+c.h*w;slope=triangle.slope;
    }
  }
  const support=slope===-Infinity?null:{height,slope};
  if (support && profile.locationId === 'sluiceCity')
    support.height = stvorParking.apply(profile.locationId, x, z, support.height);
  if (support && stvorExcavation.active(profile))
    support.height = stvorExcavation.apply(profile,x,z,support.height,geometry.waterAt(profile,x,z));
  return support;
}
function steepUphill(id,ax,az,bx,bz,radius=0.48,trace=null) {
  const profile=find(id);
  if(!profile||profile.legacyDam)return false;
  const distance=Math.hypot(bx-ax,bz-az);
  if(distance<1e-6)return false;
  const bore=geometry.tunnelPathSupport(profile,catalog.relief,ax,az,bx,bz,radius);
  if(bore){
    // Only a continuously sampled short passage can use the underground floor.
    // A side cut through the mountain, a gap, or a viaduct falls through to the
    // ordinary outdoor triangle test. Water and static collision remain active.
    const limit=Math.tan(50*Math.PI/180);
    for(let i=1;i<bore.samples.length;i++){
      const a=bore.samples[i-1],b=bore.samples[i],run=Math.hypot(b.x-a.x,b.z-a.z);
      if(b.height-a.height>run*limit+.252)return true;
    }return false;
  }
  // Look far enough ahead that a client cannot climb one continuous steep
  // face by sending arbitrarily small movement packets.
  const probeDistance=Math.max(distance,0.45);
  const steps=Math.max(1,Math.ceil(probeDistance/0.2)),run=probeDistance/steps;
  const ux=(bx-ax)/distance,uz=(bz-az)/distance;
  const slopeLimit=Math.tan(50*Math.PI/180);
  // CharacterController can step over a short raised facet even when that
  // facet's own normal exceeds slopeLimit. Its 1.8 m body has a 0.252 m step.
  const stepHeight=1.8*0.14;
  let previous=null,steepClimb=0;
  for(let i=0;i<=steps;i++) {
    const x=ax+ux*run*i,z=az+uz*run*i;
    // Bridges and railway service decks have their own support mesh. This
    // ground check resumes once the actor is back on ordinary terrain.
    // The deck supports the actor's feet at the centre even when the capsule
    // brushes a rail. Water and side collisions still use the full radius.
    const supported=geometry.bridgeAt(profile,x,z);
    const support=supported?null:meshSupport(profile,x,z);
    if(support!==null&&previous!==null) {
      const rise=support.height-previous.height;
      // CharacterController rejects uphill contact with a steep supporting
      // triangle even when motion runs obliquely across its contour.
      const steep=rise>run*slopeLimit+0.001;
      steepClimb=steep?Math.max(0,steepClimb+rise):0;
      if(steepClimb>stepHeight+0.001){
        if(trace)trace({reason:'steepClimb',x,z,previous,support,rise,run,steepClimb});
        return true;
      }
    }else steepClimb=0;
    previous=support;
  }
  return false;
}
function isWaterAt(id,x,z,radius=0) {
  const p=find(id);if(!p)return false;
  return p.legacyDam?legacy.isWaterAt(x,z,radius):geometry.isWaterAt(p,x,z,radius,catalog.relief);
}
function crossesWater(id,ax,az,bx,bz,radius=0) {
  const p=find(id);if(!p)return false;
  return p.legacyDam?legacy.crossesWater(ax,az,bx,bz,radius):geometry.crossesWater(p,ax,az,bx,bz,radius,catalog.relief);
}
function paintWaterTiles(map,id,tileSize=2,waterType=3) {
  const p=find(id);if(!p)return new Set();
  const depth=map.length,width=map[0]?.length||0,key=id+':'+width+':'+depth+':'+tileSize;
  let mask=tileMasks.get(key);
  if(!mask) {
    mask=new Set();
    for(let tz=0;tz<depth;tz++)for(let tx=0;tx<width;tx++)
      if(isWaterAt(id,(tx-width/2+.5)*tileSize,(tz-depth/2+.5)*tileSize))mask.add(tz*width+tx);
    tileMasks.set(key,mask);
  }
  for(const index of mask)map[Math.floor(index/width)][index%width]=waterType;
  return mask;
}
const staticBlockers=id=>utilityBlockers(find(id),catalog.relief).concat(require("./stvor-dam-railings").blockers(find(id)?.zoneId),require("./stvor-dam-body").blockers(find(id)?.zoneId));
module.exports={find,isWaterAt,crossesWater,paintWaterTiles,staticBlockers,steepUphill,prepareSavedGroundSupport,version:catalog.sourceHash};

