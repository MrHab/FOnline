'use strict';
const catalog=require('../../data/kromka/lair-presentation.json');
const bySpecies=new Map(catalog.lairs.map(row=>[row.speciesId,row]));
const definition=species=>bySpecies.get(species)||null;
function yaw(site){if(site&&typeof site==='object'&&Number.isFinite(site.yawDegrees))return site.yawDegrees*Math.PI/180;const id=typeof site==='object'?site.id:site;let hash=2166136261;for(const c of String(id||''))hash=Math.imul(hash^c.charCodeAt(0),16777619)>>>0;return hash%4*Math.PI/2;}
function point(site,x,z){const a=yaw(site);return{x:site.x+x*Math.cos(a)+z*Math.sin(a),z:site.z-x*Math.sin(a)+z*Math.cos(a)};}
function blockers(site,species){return(definition(species)?.collisionParts||[]).map((p,i)=>({id:'lair_model_'+site.id+'_'+i,...point(site,p.x,p.z),halfX:p.halfX,halfZ:p.halfZ,rotationY:-yaw(site)}));}
function emergenceReady(room,group,index,now){
 const model=definition(group.speciesId);if(!model)return true;
 room.lairEmergence ||= new Map();const id=group.lairId||group.id;
 if(room.lairEmergence.get(id)?.groupId!==group.id)room.lairEmergence.set(id,{groupId:group.id,startedAt:now});
 return now>=room.lairEmergence.get(id).startedAt+index*model.emergenceIntervalMs;
}
function idleExitStepAllowed(enemy,x,z){
 if(!(enemy?.ecologyExitClearance>0)||enemy.ecologyPhase==='entering'||!['idle','wander','patrol','return'].includes(enemy.aiState))return true;
 const before=Math.hypot(enemy.x-enemy.ecologyExitX,enemy.z-enemy.ecologyExitZ),after=Math.hypot(x-enemy.ecologyExitX,z-enemy.ecologyExitZ);
 return after>=enemy.ecologyExitClearance||(before<enemy.ecologyExitClearance&&after>before+.001);
}
module.exports={catalog,definition,yaw,point,blockers,emergenceReady,idleExitStepAllowed};
