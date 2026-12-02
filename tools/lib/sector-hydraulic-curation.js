'use strict';
// Authored optional curation only. Actual source poses/absence are projected by
// the existing runtime placement producer; no terrain or native PASS is minted.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const SCHEMA='roa.authoredFiniteHydraulicCuration.v1',RULE='canonical-size-yaw-sourceY-plus-current-walking-ground-at-authored-XZ';
const literalSHA=s=>crypto.createHash('sha256').update(s).digest('hex');
function validate(document,profile,definition){
 if(document===undefined||document===null||document.enabled===false)return null;
 assert.equal(document.schema,SCHEMA);assert.equal(document.enabled,true);assert.equal(document.ownerZoneId,'z_10_02');assert.equal(document.projectionRule,RULE);assert.equal(document.nativeContactAccepted,false);assert.equal(document.worldAccepted,false);assert.equal(profile.zoneId,document.ownerZoneId);assert.equal(definition.id,profile.locationId);assert.equal(document.rows.length,32);assert.deepEqual(Object.keys(document.decisionLineage||{}).sort(),['additionalBushDecisionSHA256','original31DocumentSHA256'],'Exact curation decision lineage keys required');assert(Object.values(document.decisionLineage).every(v=>/^[a-f0-9]{64}$/.test(v)));
 const source=new Map();for(const row of definition.objects||[]){assert(!source.has(row.id));source.set(row.id,row);}const containers=new Set((definition.containers||[]).map(c=>c.visualObjectId)),seen=new Set(),counts={relocate:0,retire:0};
 for(const row of document.rows){assert.equal(row.zoneId,profile.zoneId);assert(row.id&&!seen.has(row.id));seen.add(row.id);const actual=source.get(row.id);assert(actual,'Curated canonical source ID missing '+row.id);assert.equal(literalSHA(row.canonicalObjectJSON),row.canonicalObjectSHA256);assert.deepEqual(JSON.parse(row.canonicalObjectJSON),actual,'Curated source identity/size/yaw/nonpose changed '+row.id);assert.equal(row.model,actual.model);if(row.id==='s35_sc0_3'){assert.equal(row.model,'dryBush');assert.equal(row.canonicalObjectSHA256,'49af79146b9f4120e1ff7b2759dcde68a5c7bb458a97c07c8f4e53e5839e7483');assert.equal(row.action,'retire','The exact unsupported scenery bush must retire');}assert(actual.role==='scenery'&&actual.collision==='none'&&!actual.resource&&!actual.resourceType&&!actual.entity&&!actual.interactive&&!actual.nativeSupport&&!containers.has(actual.id),'Protected/functional curation forbidden '+row.id);assert((actual.tags||[]).length&&(actual.tags||[]).every(t=>t==='scatter'||t==='zone-kit'));assert.deepEqual(Object.keys(row.placement).sort(),row.action==='relocate'?['id','x','z']:['id','remove']);assert.equal(row.placement.id,row.id);
  if(row.action==='relocate'){assert(['dryBush','perimeterDebris'].includes(row.model));assert(Number.isFinite(row.placement.x)&&Number.isFinite(row.placement.z));assert(Math.abs(row.placement.x)<profile.width/2&&Math.abs(row.placement.z)<profile.depth/2,'Curated pose leaves real owner');counts.relocate++;}
  else{assert.equal(row.action,'retire');assert(['perimeterDebris','asphaltSlab'].includes(row.model)||(row.id==='s35_sc0_3'&&row.model==='dryBush'&&row.canonicalObjectSHA256==='49af79146b9f4120e1ff7b2759dcde68a5c7bb458a97c07c8f4e53e5839e7483'),'Only the exact independently diagnosed nonresource dry bush may additionally retire');assert.equal(row.placement.remove,true);counts.retire++;}
 }
 assert.deepEqual(counts,{relocate:23,retire:9});return document.rows;
}
function applyBeforeNative(catalog,document,{definitionOf}){
 if(document===undefined||document===null||document.enabled===false)return{enabled:false,sourceOnly:true};
 assert.equal(catalog.profiles.length,197);const profile=catalog.profiles.find(p=>p.zoneId===document.ownerZoneId);assert(profile);const rows=validate(document,profile,definitionOf(profile)),prior=profile.placements||[],ids=new Set();for(const r of prior){assert(!ids.has(r.id));ids.add(r.id);}for(const row of rows){const old=prior.find(r=>r.id===row.id);if(old)assert.deepEqual(old,row.placement,'Conflicting earlier placement cannot be silently replaced '+row.id);}
 // All validation precedes the single assignment. Preserve every unrelated row.
 profile.placements=[...prior,...rows.filter(r=>!ids.has(r.id)).map(r=>structuredClone(r.placement))];return{enabled:true,ownerZoneId:profile.zoneId,relocated:23,retired:9,sourceOnly:true,nativeContactAccepted:false,worldAccepted:false};
}
function preserveAtFinalization(profile,generatedRows,document,{definitionOf}){
 if(!document?.enabled||profile.zoneId!==document.ownerZoneId)return generatedRows;
 const rows=validate(document,profile,definitionOf(profile)),ids=new Set(rows.map(r=>r.id));assert(Array.isArray(generatedRows));assert.equal(new Set(generatedRows.map(r=>r.id)).size,generatedRows.length);return[...generatedRows.filter(r=>!ids.has(r.id)),...rows.map(r=>structuredClone(r.placement))];
}
function assertFinalPlacements(profile,document,{definitionOf}){
 if(!document?.enabled||profile.zoneId!==document.ownerZoneId)return;
 for(const row of validate(document,profile,definitionOf(profile))){const actual=(profile.placements||[]).filter(r=>r.id===row.id);assert.equal(actual.length,1);assert.deepEqual(actual[0],row.placement,'Final ecological/access stage changed required authored curation '+row.id);}
}
module.exports={SCHEMA,RULE,validate,applyBeforeNative,preserveAtFinalization,assertFinalPlacements};
