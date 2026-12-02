'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const {digest,canonicalObject,canonical}=require('./sector-authored-road-bypass');
const {objectPoseSourceFingerprint}=require('./sector-ecological-context');
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
function readBound(reference){assert(reference&&path.isAbsolute(reference.file)&&/^[a-f0-9]{64}$/.test(reference.SHA256),'Explicit external planning input file/hash required');assert.equal(sha(reference.file),reference.SHA256,'External planning input changed');return JSON.parse(fs.readFileSync(reference.file,'utf8'));}
function authoredRetirements(component,profiles,definitionOf){
 const proofs=[];
 for(const expected of component.optionalRemovals||[]){const p=profiles.find(p=>p.zoneId===expected.zoneId);assert(p);const source=definitionOf(p),decision=source.surfaceSource?.authoredObjectRetirements?.find(r=>r.id===expected.id),archive=(source.surfaceSource?.removedObjects||[]).filter(r=>r.id===expected.id);
  assert(decision&&decision.schema==='roa.authoredOptionalPropRetirement.v1'&&decision.reason==='reviewed-road-formation-source-authoring','Missing actual authored retirement '+expected.id);
  assert.equal(decision.reviewSHA256,expected.reviewSHA256,'Source retirement review changed');assert.equal(archive.length,1);assert.equal(decision.canonicalObjectJSON,canonical(canonicalObject(archive[0])),'Archived canonical literal changed');assert.equal(digest(canonicalObject(archive[0])),decision.canonicalObjectSHA256);assert(!source.objects.some(r=>r.id===expected.id),'Source consumer resurrected retired prop '+expected.id);
  proofs.push({zoneId:p.zoneId,id:expected.id,reviewSHA256:decision.reviewSHA256,canonicalObjectSHA256:decision.canonicalObjectSHA256,actualAuthoredSourceRetired:true,actualSourceDefinitionAbsent:true,archivedCanonicalSourcePreserved:true,sourceDefinitionSHA256:digest(source),actualSavedNativeAbsenceAccepted:false});
 }
 return proofs;
}
function loadRoadPlanningInputs(file,{repoRoot,profiles,definitionOf,document}){
 assert(file&&path.isAbsolute(file),'Enable dry approaches only with an explicit external ROA_ROAD_PLANNING_INPUTS_JSON configuration');const config=JSON.parse(fs.readFileSync(file,'utf8'));assert.equal(config.schema,'roa.roadPlanningExternalInputs.v1');const packet=readBound(config.runtimeActors);assert.equal(packet.schema,'roa.currentSourcePlanningRuntimeActors.v1');assert.equal(packet.actors.length,40);assert.equal(packet.oldAbsoluteWorldYUsed,false);assert.equal(packet.oldBroadManifestRetagged,false);
 for(const binding of packet.constructorBindings){const normalized=binding.file.replace(/\\/g,'/'),marker='/FOnline/',index=normalized.lastIndexOf(marker);assert(index>=0);const relative=normalized.slice(index+marker.length);assert(!relative.includes('..'));assert.equal(sha(path.join(repoRoot,relative)),binding.currentSHA256,'Actual runtime body constructor changed '+relative);}
 const actors=[];for(const actor of packet.actors){const p=profiles.find(p=>p.zoneId===actor.zoneId);assert(p);const definition=definitionOf(p),row=definition.objects.find(r=>r.id===actor.objectId),position=row?.surfaceSourcePosition||row?.position;assert(row?.entity?.kind==='npc'&&position&&row.model===actor.model);assert.equal(digest(row),actor.actualSourceObjectSHA256,'Planning actor current canonical row changed');assert.equal(objectPoseSourceFingerprint(definition),actor.sourceObjectsFingerprint,'Planning actor source pose set changed');assert.equal(position.x,actor.x);assert.equal(position.z,actor.z);assert(actor.nativeRadius>0&&actor.runtimeScale>0&&actor.playerSkin===.075);assert(Math.abs(actor.halfX-(actor.nativeRadius*actor.runtimeScale+.075))<1e-10&&actor.halfX===actor.halfZ);actors.push({...actor});}
 const approvedOptionalRemovalProofs=document.components.flatMap(c=>authoredRetirements(c,profiles,definitionOf));return{runtimeActors:actors,approvedOptionalRemovalProofs,planningInputReceipt:{schema:config.schema,configurationSHA256:sha(file),runtimePacketSHA256:config.runtimeActors.SHA256,constructorCurrent:true,actualSourceRetiredCount:approvedOptionalRemovalProofs.length,nativeAccepted:false}};
}
module.exports={loadRoadPlanningInputs,authoredRetirements};
