'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
global.ProgressEvent||=class ProgressEvent{};global.self||=global;global.createImageBitmap||=async()=>({width:1,height:1,close(){}});
const root=path.resolve(__dirname,'..'),config=require('../data/kromka/creature-animations.json'),mutants=require('../data/mutants.json');
const sha=b=>crypto.createHash('sha256').update(b).digest('hex');
async function main(){
 assert.deepEqual(JSON.parse(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/CreatureAnimations.json'))),config,'Unity animation contract is stale');
 for(const species of mutants.types)if(!config.nonCombatSpecies.includes(species.id))assert.deepEqual(Object.keys(config.species[species.id]).sort(),species.attacks.map(a=>a.id).sort(),'Uncovered server attack: '+species.id);
 const THREE=await import('three'),{GLTFLoader}=await import('three/examples/jsm/loaders/GLTFLoader.js');
 const models=Object.keys(config.species).map(id=>({id,species:id,dir:'art/models/creatures-v1/'+id,runtime:true}));
 models.push({id:'rat',species:'rat',file:'public/assets/models/wasteland/npc_rat.glb'});
 for(const id of ['fold-reference','lantern-cow','burned-bare'])models.push({id,dir:'art/models/'+id});
 const selection=process.argv.find(a=>a.startsWith('--models='))?.slice(9).split(',');
 assert(!selection||selection.length&&selection.every(id=>models.some(m=>m.id===id)),'Unknown model selection');
 const previous=selection?JSON.parse(fs.readFileSync(path.join(root,'art/models/creatures-v1/combat-animation-audit.json'))):null;
 const rows=[];
 for(const model of models){
  const published=model.runtime?require('../data/kromka/lair-presentation.json').creatures.find(row=>row.species===model.species):null;
  if(published){model.dir=path.dirname(published.report);model.file='public/assets/models/wasteland/'+published.file;}
  const report=model.dir?JSON.parse(fs.readFileSync(path.join(root,model.dir,'technical-report.json'))):null;
  const species=model.species||report.species;
  const file=path.join(root,model.file||(model.runtime?'public/assets/models/wasteland/'+report.file:model.dir+'/'+report.file));
  const bytes=fs.readFileSync(file);if(report)assert.equal(sha(bytes),report.sha256,model.id+': stale report');
  if(selection&&!selection.includes(model.id)){
   const prior=previous.models.find(m=>m.id===model.id);assert(prior&&prior.sha256===sha(bytes),'Unselected asset changed: '+model.id);rows.push(prior);continue;
  }
  const gltf=await new Promise((ok,fail)=>new GLTFLoader().parse(bytes.buffer.slice(bytes.byteOffset,bytes.byteOffset+bytes.length),'',ok,fail));
  const meshes=[];gltf.scene.traverse(o=>{if(o.isSkinnedMesh)meshes.push(o);});assert(meshes.length>0,model.id+': no skin');
  if(model.id==='lantern-cow')for(const mesh of meshes){
   const p=mesh.geometry.attributes.position,indices=mesh.geometry.attributes.skinIndex,weights=mesh.geometry.attributes.skinWeight;
   const height=Math.max(...Array.from({length:p.count},(_,i)=>p.getY(i)));
   for(let i=0;i<p.count;i++)if(p.getY(i)<height*.09){
    const bones=Array.from({length:4},(_,k)=>weights.array[i*4+k]>.01?mesh.skeleton.bones[indices.array[i*4+k]].name:'').filter(Boolean);
    assert(bones.length&&bones.every(n=>n.includes('Foot')),model.id+': hoof vertex follows torso/tail and stretches during a kick');
   }
  }
  const mixer=new THREE.AnimationMixer(gltf.scene),clips=new Map(gltf.animations.map(c=>[c.name,c]));
  const definitions=config.species[species]||{};
  for(const name of ['idle','walk','run','attack','hurt','death',...Object.values(definitions).map(a=>a.clip),...(config.supportClips[species]||[])])assert(clips.has(name),model.id+': missing '+name);
  const evidence=[];
  for(const [attack,cue] of Object.entries(definitions)){
   const clip=clips.get(cue.clip);assert(cue.impact01>.1&&cue.impact01<.95);assert(clip.duration>.3);
   assert(clip.tracks.every(t=>Array.from(t.values).every(Number.isFinite)),model.id+': non-finite curves');
   const action=mixer.clipAction(clip);action.setLoop(THREE.LoopOnce,1);action.clampWhenFinished=true;action.reset().play();
   const motion=new Map();
   for(let i=0;i<=20;i++){
    mixer.setTime(clip.duration*i/20);gltf.scene.updateMatrixWorld(true);
    for(const mesh of meshes)for(const bone of mesh.skeleton.bones){
     if(!motion.has(bone.name))motion.set(bone.name,{first:bone.quaternion.clone(),angle:0,scale:new THREE.Box3(),positions:new THREE.Box3()});
     const row=motion.get(bone.name);row.angle=Math.max(row.angle,row.first.angleTo(bone.quaternion));row.scale.expandByPoint(bone.scale);row.positions.expandByPoint(bone.getWorldPosition(new THREE.Vector3()));
    }
   }
   const angle=(...names)=>Math.max(0,...names.map(n=>motion.get(THREE.PropertyBinding.sanitizeNodeName(n))?.angle||0));
   const travel=(name)=>motion.get(THREE.PropertyBinding.sanitizeNodeName(name))?.positions.getSize(new THREE.Vector3()).length()||0;
   const check=(ok,why)=>assert(ok,model.id+'/'+attack+': '+why);
   const relative=(names,t)=>{
    action.reset().play();mixer.setTime(clip.duration*t);gltf.scene.updateMatrixWorld(true);
    const bone=names.map(n=>gltf.scene.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(n))).find(Boolean);
    const body=['Body','body','pelvis'].map(n=>gltf.scene.getObjectByName(n)).find(Boolean);
    assert(bone&&body);return bone.getWorldPosition(new THREE.Vector3()).sub(body.getWorldPosition(new THREE.Vector3()));
   };
   if(attack==='ragged_lunge')check(angle('spine_02')>.15&&angle('upperarm_r')>.25,'missing body/arm lunge');
   if(attack==='fold_slam')check(angle('arm_l_upper','FrontUpper.L')>.25&&angle('arm_r_upper','FrontUpper.R')>.25,'both forelimbs must slam');
   if(attack==='fold_slam')for(const side of ['L','R']){
    const up=relative(['FrontFoot.'+side,'arm_'+side.toLowerCase()+'_foot'],.30).y,down=relative(['FrontFoot.'+side,'arm_'+side.toLowerCase()+'_foot'],cue.impact01).y;
    check(up-down>.07,'slam must lift before striking down: '+side+' '+up+' -> '+down);
   }
   if(attack==='tissue_grab')check(angle('arm_r_upper','FrontUpper.R')>.25,'grabbing forelimb does not reach');
   if(['flank_bite','spillway_bite'].includes(attack))check(angle('Jaw')>.15,'jaw does not open and close');
   if(attack==='echo_pounce')check(angle('Hearing.L')>.12&&travel('FrontFoot.L')>.03,'pinnae or forelimb does not prepare/pounce');
   if(attack==='bone_charge')check(angle('Head')>.1,'head does not lower');
   if(attack==='shallow_burrow')check(travel('FrontFoot.L')>.02&&travel('FrontFoot.R')>.02,'forehooves do not dig');
   if(attack==='borrowed_voice')for(const side of ['L','R'])check(motion.get(THREE.PropertyBinding.sanitizeNodeName('Throat.'+side)).scale.getSize(new THREE.Vector3()).length()>.2,'vocal sac does not inflate');
   if(attack==='panic_kick')check(angle('leg1_l_upper','RearUpper.L')>.25&&angle('leg1_r_upper','RearUpper.R')>.25,'both rear legs must kick');
   if(attack==='panic_kick')for(const side of ['L','R'])check(relative(['RearFoot.'+side,'leg1_'+side.toLowerCase()+'_foot'],cue.impact01).z-relative(['RearFoot.'+side,'leg1_'+side.toLowerCase()+'_foot'],0).z<-.03,'defensive rear kick goes forward instead of backward');
   if(attack==='abrasive_cloud')check(angle('ShellFront')>.12&&angle('ShellRear')>.1,'shell vents do not open');
   if(attack==='filter_burrow')check(angle('Mandible.L')>.15&&angle('Mandible.R')>.15,'mandibles do not bite');
   evidence.push({attack,clip:cue.clip,impact01:cue.impact01,duration:+clip.duration.toFixed(3),movingJoints:[...motion.values()].filter(m=>m.angle>.01).length});
   action.stop();
  }
  rows.push({id:model.id,species,file:path.relative(root,file).replaceAll('\\','/'),sha256:sha(bytes),clips:[...clips.keys()].sort(),attacks:evidence});
  gltf.scene.traverse(o=>o.geometry?.dispose());
 }
 const output={schema:'kromka.creature-animation-audit.v1',status:'PASS',scope:'Shipped models, noncombat rat and three newer art candidates; actual skinned clips and species-specific joint motion',models:rows};
 fs.writeFileSync(path.join(root,'art/models/creatures-v1/combat-animation-audit.json'),JSON.stringify(output,null,2)+'\n');
 console.log('PASS creature combat animation contract: '+rows.length+' models, '+rows.reduce((n,r)=>n+r.attacks.length,0)+' attack routes');
}
main().catch(e=>{console.error(e.stack);process.exitCode=1;});
