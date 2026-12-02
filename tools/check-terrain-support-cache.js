'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const file=path.resolve(__dirname,'../src/server/sector-terrain.js');
const requireHere=require('node:module').createRequire(file);
const mesh=requireHere('./sector-mesh-patches');
let produced=0;
const moduleBox={exports:{}};
const context=vm.createContext({module:moduleBox,exports:moduleBox.exports,require:id=>id==='./sector-mesh-patches'
  ? {...mesh,triangles(...args){produced++;return mesh.triangles(...args);}}:requireHere(id)});
vm.runInContext(fs.readFileSync(file,'utf8')+'\nmodule.exports.probe={cellTriangles,meshVertex,meshSupport};',context,{filename:file});
const terrain=moduleBox.exports,probe=terrain.probe;
terrain.prepareSavedGroundSupport();
const catalog=requireHere('../../data/kromka/sector-surfaces.json');
const excavation=requireHere('./stvor-dam-excavation');
const geometry=requireHere('./sector-surface');
// Independent original barycentric sampler: check native triangle fans,
// shared edges and both sides of those edges, rather than cached identities.
// The saved city plane deliberately supersedes its original regular cells.
// Read the actual Unity source independently, then brute-scan all native faces:
// no production position index, bins or accelerated provider are reused here.
let savedCityMesh;
function savedCityReference(x,z){
  if(!savedCityMesh){const recipe=require('../data/kromka/stvor-street-support-source.json');savedCityMesh=require('./lib/unity-authored-mesh').readMesh(recipe.meshReference);}
  const {vertices,indices}=savedCityMesh;let found=null,contained=false;
  for(let i=0;i<indices.length;i+=3){
    const [ax,ay,az]=vertices[indices[i]],[bx,by,bz]=vertices[indices[i+1]],[cx,cy,cz]=vertices[indices[i+2]];
    const area=(bz-cz)*(ax-cx)-(bx-cx)*(az-cz);if(Math.abs(area)<1e-7)continue;
    const u=((bz-cz)*(x-cx)-(bx-cx)*(z-cz))/area,v=(-(az-cz)*(x-cx)+(ax-cx)*(z-cz))/area;
    if(u< -2e-5||v< -2e-5||u+v>1.00002)continue;
    const inside=u>=-1e-10&&v>=-1e-10&&u+v<=1+1e-10;if(contained&&!inside)continue;
    const height=Math.fround(u*ay+v*by+(1-u-v)*cy),slope=Math.hypot(((by-ay)*(cz-az)-(cy-ay)*(bz-az))/area,((bx-ax)*(cy-ay)-(cx-ax)*(by-ay))/area);
    if(inside&&!contained){contained=true;found={height,slope};continue;}
    if(!found||height>found.height)found={height,slope};
  }
  return found;
}
function referenceSupport(profile,x,z) {
  if(profile.locationId==='sluiceCity')return savedCityReference(x,z);
  const n=profile.terrainSegments===256?256:128;
  const nominalX=Math.floor((x+profile.width/2)/(profile.width/n));
  const iz=Math.floor((z+profile.depth/2)/(profile.depth/n));
  if(iz<0||iz>=n)return null;
  let support=null;
  for(let offset=-1;offset<=1;offset++) {
    const ix=nominalX+offset;if(ix<0||ix>=n)continue;
    for(const [a,b,c] of probe.cellTriangles(profile,ix,iz)) {
      const area=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
      if(Math.abs(area)<1e-8)continue;
      const u=((b.x-x)*(c.z-z)-(b.z-z)*(c.x-x))/area;
      const v=((c.x-x)*(a.z-z)-(c.z-z)*(a.x-x))/area,w=1-u-v;
      if(u< -1e-6||v< -1e-6||w< -1e-6)continue;
      const gradientX=((b.h-a.h)*(c.z-a.z)-(c.h-a.h)*(b.z-a.z))/area;
      const gradientZ=((b.x-a.x)*(c.h-a.h)-(c.x-a.x)*(b.h-a.h))/area;
      const found={height:a.h*u+b.h*v+c.h*w,slope:Math.hypot(gradientX,gradientZ)};
      if(!support||found.slope>support.slope)support=found;
    }
  }
  if(support&&excavation.active(profile))support.height=excavation.apply(profile,x,z,support.height,geometry.waterAt(profile,x,z));
  return support;
}
let checked=0,samples=0;
for(const profile of catalog.profiles){
  const n=profile.terrainSegments===256?256:128;
  const cells=[[0,0],[n/2,n/2],[n-2,n-2],...(profile.surfacePatches||[]).slice(0,2).map(p=>[p.ix,p.iz])];
  for(const [ix,iz] of cells){
    const actual=probe.cellTriangles(profile,ix,iz);
    const expected=mesh.triangles(profile,ix,iz,(x,z)=>probe.meshVertex(profile,x,z));
    assert.deepEqual(actual,expected,profile.locationId+' cached terrain changed geometry');
    const before=produced;
    for(let i=0;i<20;i++)assert.strictEqual(probe.cellTriangles(profile,ix,iz),actual);
    assert.equal(produced,before,'Repeated terrain sample regenerated triangle fans');checked++;
    for(const [a,b,c] of actual.slice(0,8)) {
      for(const [x,z] of [[a.x,a.z],[(a.x+b.x)/2,(a.z+b.z)/2],
        [(a.x+b.x+c.x)/3,(a.z+b.z+c.z)/3],
        [(a.x+b.x)/2+1e-7,(a.z+b.z)/2-1e-7],
        [(a.x+b.x)/2-1e-7,(a.z+b.z)/2+1e-7]]) {
        const expectedSupport=referenceSupport(profile,x,z),found=probe.meshSupport(profile,x,z);
        assert.equal(found?.height,expectedSupport?.height,profile.locationId+' support height changed');
        assert.equal(found?.slope,expectedSupport?.slope,profile.locationId+' support slope changed');samples++;
      }
    }
  }
}
const fixture=structuredClone(catalog.profiles.find(p=>p.locationId==='z_06_10'));
const first=probe.cellTriangles(fixture,0,0),before=produced;
for(let i=0;i<256;i++)probe.cellTriangles(fixture,i%128,1+Math.floor(i/128));
const reloaded=probe.cellTriangles(fixture,0,0);
assert.notStrictEqual(reloaded,first,'Visited-cell cache grew without eviction');
assert.deepEqual(reloaded,first,'Eviction changed terrain support');
assert.equal(produced,before+257);
fixture.surfacePatches=(fixture.surfacePatches||[]).slice();
const refreshed=probe.cellTriangles(fixture,0,0);
assert.notStrictEqual(refreshed,reloaded,'A new authored patch document reused an old cell');
assert.deepEqual(refreshed,reloaded);
// Exercise the production walking path repeatedly, not just direct cache calls.
const p=terrain.find('z_06_10'),x=p.width*.1,z=p.depth*.1;
const answer=terrain.steepUphill(p.locationId,x,z,x+.1,z+.02),warm=produced;
for(let i=0;i<100;i++)assert.equal(terrain.steepUphill(p.locationId,x,z,x+.1,z+.02),answer);
assert.equal(produced,warm,'Repeated authoritative slope checks rebuilt terrain cells');
console.log(`Terrain support cache OK: ${checked} cells and ${samples} exact support samples across all ${catalog.profiles.length} profiles; repeated walking, bounded eviction and document invalidation.`);
