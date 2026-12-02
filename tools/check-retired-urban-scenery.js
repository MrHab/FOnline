'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { isRetiredUrbanScenery } = require('../src/server/authored-object-state');
const { placeRow } = require('./lib/city-urban-layouts');
const valid = { id:'retired_fixture', model:'cargoStack', tags:['city-kit','urban-retired'], collision:'none', vision:{blocks:false}, urbanPlacement:{active:false,kind:'retired-municipal-detail'} };
assert.equal(isRetiredUrbanScenery(valid), true);
assert.equal(isRetiredUrbanScenery({id:'active_fixture',tags:['city-kit']}), false);
for (const patch of [{entity:{kind:'npc'}},{interactive:{kind:'storage'}},{resource:true},{resourceType:'wood'},{collision:'solid'},{vision:{blocks:true}},{tags:['urban-retired']},{urbanPlacement:{active:false,kind:'unknown'}}])
  assert.throws(() => isRetiredUrbanScenery({...structuredClone(valid),...patch}));
assert.throws(() => isRetiredUrbanScenery({...structuredClone(valid),urbanPlacement:{active:true}}));
const source={...structuredClone(valid),collision:'box',collisionParts:[{center:{x:0,z:0},size:{x:4,z:1}}]};
const before=structuredClone(source);
const usage={active:false,kind:'retired-municipal-detail',tags:['urban-retired']};
const next=placeRow(source,{to:{position:{x:1,y:0,z:2},rotation:{x:0,y:0,z:0}},usage});
assert.equal(next.collisionParts,undefined,'retiring scenery must also remove obsolete server blockers');
assert.equal(isRetiredUrbanScenery(next),true);
assert.deepEqual(source,before,'retirement must not mutate its source');
const active=placeRow(source,{to:{position:{x:1,y:0,z:2},rotation:{x:0,y:0,z:0}},usage:{active:true}});
assert.deepEqual(active.collisionParts,source.collisionParts,'active building collision remains protected');
let count=0;
for (const id of ['settlement','caravanCamp','scrapTown','relayStation','sluiceCity','secondHaven']) {
  const definition=JSON.parse(fs.readFileSync(path.join(__dirname,'../data/locations',id+'.json')));
  for (const row of definition.objects) if(row.urbanPlacement?.active===false) { assert.equal(isRetiredUrbanScenery(row),true,id+'/'+row.id);assert.equal(row.collisionParts,undefined,id+'/'+row.id+' retired collision parts');count++; }
}
console.log('Retired urban scenery OK: protected gameplay objects refused; '+count+' authored inactive rows accepted.');
