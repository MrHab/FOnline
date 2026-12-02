#!/usr/bin/env node
'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const {withoutPlotFences,plotFenceId}=require('../src/server/city-open-plots');
const {withoutBuiltPlotFences}=require('../src/server/city-builder');
const {createZoneRuntime}=require('../src/server/zone-runtime');
const {effectiveStations}=require('../src/server/municipal-workshops');
const {boardBounds,segmentHits}=require('./open-building-plots');
const root=path.resolve(__dirname,'..');
const options={};for(let i=2;i<process.argv.length;i++){
  const key=process.argv[i];assert(['--receipt','--report'].includes(key),'Unknown option '+key);
  assert(process.argv[i+1]&&!process.argv[i+1].startsWith('--'),'Missing value for '+key);options[key]=path.resolve(process.argv[++i]);
}
const receipt=options['--receipt']?JSON.parse(fs.readFileSync(options['--receipt'])):null;
const cities=['settlement','caravanCamp','scrapTown','relayStation','sluiceCity','secondHaven'];
const graph=JSON.parse(fs.readFileSync(root+'/data/kromka/zone-graph.json'));
const runtime=createZoneRuntime({graph,zonesDir:root+'/data/zones',normalize:row=>row});
let removed=0,boards=0,municipalMasters=0;
for(const cityId of cities){
  const actual=JSON.parse(fs.readFileSync(root+'/data/locations/'+cityId+'.json'));
  assert.equal(actual.cityPlan.plots.length,32);const plotIds=new Set(actual.cityPlan.plots.map(p=>p.id));assert.equal(plotIds.size,32,'Duplicate plot ID in '+cityId);
  assert(!actual.objects.some(plotFenceId));assert.equal(actual.objects.filter(o=>o.interactive?.kind==='plotBoard').length,32);
  const boardPlotIds=new Set();
  for(const now of actual.objects.filter(o=>o.interactive?.kind==='plotBoard')){
    const plotId=now.interactive.plotId;assert(plotIds.has(plotId),'Unknown board plot '+now.id);assert(!boardPlotIds.has(plotId),'Duplicate plot board '+plotId);boardPlotIds.add(plotId);
    const floors=actual.objects.filter(o=>o.id===plotId+'_ground');assert.equal(floors.length,1,'Missing or duplicate plot floor '+plotId);const floor=floors[0],b=boardBounds(now);
    const hx=floor.footprint.x/2,hz=floor.footprint.z/2,p={minX:floor.position.x-hx,maxX:floor.position.x+hx,minZ:floor.position.z-hz,maxZ:floor.position.z+hz};
    assert(b.minX>=p.minX+.3&&b.maxX<=p.maxX-.3&&b.minZ>=p.minZ+.3&&b.maxZ<=p.maxZ-.3,'Board outside plot '+now.id);boards++;
  }
  assert.equal(boardPlotIds.size,32);
  // A legacy authored save cannot resurrect parcel fences in either occupancy state.
  const injected=actual.cityPlan.plots.flatMap(p=>['edge-10','fence','post0'].map(part=>({id:p.id+'_'+part,collision:'solid'})));
  const legacy={...actual,objects:[...actual.objects,...injected]};
  const vacant=runtime.cityDefinition(cityId,{...legacy,cityPlan:{...legacy.cityPlan,publicStations:[]}},[]);
  assert(!vacant.objects.some(plotFenceId));
  const built=runtime.cityDefinition(cityId,legacy,[{plotId:'plot_0',station:'ammo_bench',buildingTier:5}]);
  assert(!built.objects.some(plotFenceId));assert(built.objects.some(o=>o.id==='master_plot_0'));
  const municipal=runtime.cityDefinition(cityId,legacy,[]);
  for(const station of effectiveStations(actual,[])){
    assert(municipal.objects.some(o=>o.id==='master_'+station.plotId),'Missing municipal master '+cityId+'/'+station.plotId);municipalMasters++;
  }
  if(receipt){
    const city=receipt.cities.find(c=>c.cityId===cityId);assert(city,'Missing city receipt '+cityId);
    const before=JSON.parse(fs.readFileSync(path.join(path.dirname(options['--receipt']),cityId+'.before.json'))),deleted=new Set(city.removedIds);
    assert.equal(deleted.size,128);removed+=deleted.size;assert.deepEqual(actual.cityPlan,before.cityPlan);
    for(const old of before.objects)if(!deleted.has(old.id)&&old.interactive?.kind!=='plotBoard')assert.deepEqual(actual.objects.find(o=>o.id===old.id),old);
    for(const change of city.boards){const old=before.objects.find(o=>o.id===change.id),now=actual.objects.find(o=>o.id===change.id);
      assert.equal(now.position.x,change.to.x);assert.equal(now.position.z,change.to.z);
      assert.deepEqual(now.interactive,old.interactive);assert.deepEqual(now.scale,old.scale);assert.deepEqual(now.collisionParts,old.collisionParts);
    }
  }
}
const sentinel=[{id:'city_fence'},{id:'plot_0_ground'},{id:'plot_0_board',interactive:{kind:'plotBoard',plotId:'plot_0'}},{id:'plot_0_edge-10'},{id:'plot_0_fence'}, {id:'plot_0_post1'}];
assert.deepEqual(withoutPlotFences(sentinel).map(o=>o.id),['city_fence','plot_0_ground','plot_0_board']);
assert.deepEqual(withoutBuiltPlotFences(sentinel,[]),withoutPlotFences(sentinel));
assert(segmentHits({minX:-1,maxX:1,minZ:-1,maxZ:1},{x:-5,z:0},{x:5,z:0},0));
assert(!segmentHits({minX:-1,maxX:1,minZ:-1,maxZ:1},{x:-5,z:3},{x:5,z:3},.5));
const result={status:'PASS_AUTHORED_AND_RUNTIME_BEHAVIOUR',cities:cities.length,plots:boards,municipalMasters,legacyVacantAndOccupiedRuntimeChecked:true,footprintsInsideCurrentPlots:true,historyCompared:!!receipt,...(receipt?{removed,unrelatedRowsAndPlotPlansUnchanged:true,nativeScaleAndCollisionPartsUnchanged:true}:{})};
if(options['--report'])fs.writeFileSync(options['--report'],JSON.stringify(result,null,2)+'\n');console.log(JSON.stringify(result));
