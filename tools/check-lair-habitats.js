'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),P=require('./lib/lair-placement');
const catalog=require('../data/kromka/open-world-alife.json');
const rows=[],disabled=[];
for(const id of new Set(catalog.lairAnchors.map(a=>a.locationId))){
 const c=P.context(id);if(!c)continue;
 const anchors=catalog.lairAnchors.filter(a=>a.locationId===id&&a.enabled!==false);
 for(const a of catalog.lairAnchors.filter(a=>a.locationId===id&&a.enabled===false)){
  assert(a.placementReason?.length>30);disabled.push(a.id);
 }
 for(const a of anchors){
  assert(a.speciesId,a.id+' needs an authored resident');
  assert(P.eligible(c).some(s=>s.id===a.speciesId),a.id+' tier/mode mismatch');
  assert.equal(P.geometry(c,a,anchors.filter(b=>a!==b),a.speciesId),'',a.id+' geometry');
  assert(P.habitat(c,a,a.speciesId),a.id+' habitat');
  const f=P.features(c,a);rows.push({id:a.id,locationId:id,title:c.zone.title,speciesId:a.speciesId,x:a.x,z:a.z,yawDegrees:a.yawDegrees,habitat:P.rules.species[a.speciesId].habitat,metrics:f});
 }
}
const room=require('../src/server/room-surface'),presentation=require('../src/server/lair-presentation');
for(const a of catalog.lairAnchors.filter(a=>!a.locationId.startsWith('z_'))){
 const p=room.find(a.locationId),r=P.footprint(a.speciesId),h=room.height(p,a.x,a.z);let delta=0;
 for(let dx=-r;dx<=r;dx++)for(let dz=-r;dz<=r;dz++)if(dx*dx+dz*dz<=r*r)delta=Math.max(delta,Math.abs(room.height(p,a.x+dx,a.z+dz)-h));
 assert(delta<=P.rules.maximumGroundDelta,a.id+' room ground delta '+delta);
 const definition=require('../data/locations/'+a.locationId+'.json');
 assert(!definition.objects.some(o=>o.id===a.locationId+'-main-nest'),'obsolete nest overlaps '+a.id);
 rows.push({id:a.id,locationId:a.locationId,speciesId:a.speciesId,x:a.x,z:a.z,maximumGroundDelta:delta});
}
assert.equal(catalog.lairAnchors.length,239,'stable authored identities');
assert.equal(rows.length+disabled.length,239);
assert.equal(new Set(rows.map(r=>r.speciesId)).size,9,'all nine lair themes remain in suitable habitats');
const report={schema:'kromka.lairPlacementAudit.v1',status:'PASS',checked:239,active:rows.length,disabled,rows};
fs.mkdirSync('art/models/lair-review/placement',{recursive:true});fs.writeFileSync('art/models/lair-review/placement/audit.json',JSON.stringify(report,null,2)+'\n');
console.log('PASS '+rows.length+' enabled lairs: native footprint, indexed ground, habitat, tiers, road/bridge/rail/arrival separation, exit and stable IDs; '+disabled.length+' disabled');
