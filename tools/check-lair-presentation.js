'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),crypto=require('node:crypto'),sharp=require('sharp');
const presentation=require('../src/server/lair-presentation'),{parseGlb,readAccessor}=require('./lib/glb');
const {circleBlockerPenalty}=require('../src/server/location-collision');
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
(async()=>{
 const data=presentation.catalog;
 assert.deepEqual(JSON.parse(fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/LairPresentation.json')),data);
 for(const row of data.lairs){
  const file='unity-client/Assets/Resources/'+row.resource+'.glb';
  assert.equal(sha(file),row.sha256);assert.equal(sha(row.source),row.sha256);
  const g=parseGlb(file),min=[Infinity,Infinity,Infinity],max=[-Infinity,-Infinity,-Infinity];let triangles=0;
  assert(!(g.json.skins||[]).length&&!(g.json.animations||[]).length);
  for(const n of g.json.nodes)assert.deepEqual(n.scale||[1,1,1],[1,1,1]);
  // Imported node transforms are included by the pond assembly. The reviewed
  // metadata is not a substitute for the editor's world-space bounds test.
  for(const mesh of g.json.meshes)for(const p of mesh.primitives){triangles+=g.json.accessors[p.indices].count/3;for(const v of readAccessor(g,p.attributes.POSITION))for(let k=0;k<3;k++){min[k]=Math.min(min[k],v[k]);max[k]=Math.max(max[k],v[k]);}}
  assert(triangles>30000&&triangles<250000);
  if(row.id==='mourner'){
   const water=g.json.nodes.find(n=>n.name==='Pond_Water_Independent');assert(water);
   const box=row.collisionParts[0];
   for(const p of g.json.meshes[water.mesh].primitives)for(const v of readAccessor(g,p.attributes.POSITION))
    assert(Math.abs(-v[0]-box.x)<=box.halfX&&Math.abs(v[2]-box.z)<=box.halfZ,'Every water vertex must be inside the non-walkable pond');
  }
  const orientations=new Set();
  for(let i=0;orientations.size<4&&i<20;i++){
   const site={id:'presentation_rotation_'+i,x:31,z:-19};orientations.add(presentation.yaw(site.id));
   const blockers=presentation.blockers(site,row.speciesId);assert.equal(blockers.length,row.collisionParts.length);
   for(let step=0;step<=20;step++){
    const t=step/20,p=presentation.point(site,row.mouth.x*(1-t)+row.spawn.x*t,row.mouth.z*(1-t)+row.spawn.z*t);
    for(const blocker of blockers)assert.equal(circleBlockerPenalty(p.x,p.z,.3,blocker),0,row.id+': blocked emergence corridor');
   }
  }
  assert.equal(orientations.size,4);
  const room={},group={id:'g1',lairId:row.id,speciesId:row.speciesId};
  assert(presentation.emergenceReady(room,group,0,1000));
  assert(!presentation.emergenceReady(room,group,1,1000+row.emergenceIntervalMs-1));
  assert(presentation.emergenceReady(room,group,4,1000+4*row.emergenceIntervalMs));
  assert(!presentation.emergenceReady(room,{...group,id:'g2'},1,100000));
  const guard={x:5,z:0,ecologyExitX:0,ecologyExitZ:0,ecologyExitClearance:1.8,aiState:'idle'};
  assert(!presentation.idleExitStepAllowed(guard,1,0),'Idle guards must leave the outlet clear');
  assert(presentation.idleExitStepAllowed({...guard,x:.5},1,0),'A guard already inside can leave');
  assert(presentation.idleExitStepAllowed({...guard,ecologyPhase:'entering'},1,0));
  assert(presentation.idleExitStepAllowed({...guard,aiState:'chase'},1,0),'Combat pursuit is unrestricted');
  console.log('PASS '+row.id+': published GLB, four collision orientations, clear emergence, sequential respawn');
 }
 for(const row of data.creatures){assert.equal(sha('public/assets/models/wasteland/'+row.file),row.sha256);assert.equal(sha(row.source),row.sha256);const g=parseGlb(row.source);assert(g.json.skins.length>0);for(const name of ['walk','attack','death'])assert(g.json.animations.some(a=>a.name===name));}
 const icon='unity-client/Assets/Resources/RealmUi/Lairs/lantern.png';assert.equal(sha(icon),sha('art/concepts/creatures-v1/lantern-cow-map-icon.png'));
 const pixels=await sharp(icon).ensureAlpha().raw().toBuffer({resolveWithObject:true});
 let transparent=0,opaque=0;for(let i=3;i<pixels.data.length;i+=4){if(pixels.data[i]===0)transparent++;if(pixels.data[i]>240)opaque++;}
 assert(transparent>pixels.info.width*pixels.info.height*.15&&opaque>pixels.info.width*pixels.info.height*.15,'Icon must have genuine transparent margins and a visible portrait');
 console.log('PASS three published animated bodies and transparent cow icon');
})().catch(error=>{console.error(error);process.exitCode=1;});
