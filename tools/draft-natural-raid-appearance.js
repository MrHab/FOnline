'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..');
const folder=path.join(root,'data/kromka/room-appearance-layouts');
const own=name=>'Assets/Art/Kromka/RaidRoomInfrastructure/Kromka_'+name+'.prefab';
const targets={antHive:'AntCollapsedNest',geckoCanyon:'KarstBurrow',radscorpionNest:'SettlerBurrow',mutantCrater:'CraterBurrow'};
function apply(){
 const results=[];
 for(const [id,model]of Object.entries(targets)){
  const file=path.join(folder,id+'.json'),recipe=JSON.parse(fs.readFileSync(file));
  for(const replacement of recipe.replacements)if(/-(elder-den|main-nest)$/.test(replacement.id)){
   replacement.prefab=own(model);replacement.blocksMovement=false;
  }
  if(id==='mutantCrater'){
   recipe.placements=(recipe.placements||[]).filter(row=>row.id!=='mutant_crater_fire_01');
   recipe.placements.push({id:'mutant_crater_fire_01',x:8,z:6});
   for(const row of recipe.additions){
    if(row.id==='room_mutantCrater_medical_ruin')row.prefab=own('RuinedMedicalShell');
    if(row.id==='room_mutantCrater_sample_ruin')row.prefab=own('RuinedSampleShell');
   }
   // The sample room may have existed as an original replacement rather than an addition.
   for(const row of recipe.replacements)if(/sample/.test(row.id)&&/ServiceLabBay/.test(row.prefab))row.prefab=own('RuinedSampleShell');
  }
  if(id==='radscorpionNest'){
   const obsolete=recipe.additions.filter(row=>/broken_settler_wall|settler_floor/.test(row.id)).map(row=>row.id);
   recipe.remove=[...new Set([...recipe.remove,...obsolete])].sort();
   recipe.additions=recipe.additions.filter(row=>!obsolete.includes(row.id)&&!row.id.startsWith('room_radscorpionNest_basin_ruin_'));
   recipe.additions.push(
    {id:'room_radscorpionNest_basin_ruin_west',prefab:own('SettlerBrokenWestWall'),x:-23,z:9,tags:['ruin','settling-basin']},
    {id:'room_radscorpionNest_basin_ruin_south',prefab:own('SettlerBrokenCrossWall'),x:-16,z:-3,tags:['ruin','settling-basin']},
    {id:'room_radscorpionNest_basin_ruin_north',prefab:own('SettlerBrokenCrossWall'),x:-18,z:18,tags:['ruin','settling-basin']}
   );
  }
  fs.writeFileSync(file,JSON.stringify(recipe,null,2)+'\n');results.push({id,nests:recipe.replacements.filter(r=>/-(elder-den|main-nest)$/.test(r.id)).length});
 }
 return results;
}
function applySurface(catalog){
 for(const p of catalog.profiles.filter(p=>targets[p.locationId])){
  p.terrainSegments=256;
  p.features=p.features.filter(f=>!String(f.id||'').startsWith('raid_nest_'));
  const definition=JSON.parse(fs.readFileSync(path.join(root,'data/locations',p.locationId+'.json')));
  for(const row of definition.objects.filter(row=>/-(elder-den|main-nest)$/.test(row.id))){
   const at=row.roomSourcePosition||row.position;
   // The 1.8 m karst cut keeps steep lateral banks, with a longer axial
   // approach. At 5.1 m the saved triangular ground intersected the player's
   // lower capsule sphere and enclosed the centre despite legal BFS steps.
   const shapes={antHive:[4.6,3.6,-1.3,.20],geckoCanyon:[3.7,6,-1.8,.14],radscorpionNest:[4.8,3.6,-1.1,.25],mutantCrater:[5.2,4.4,-1.45,.18]};
   const [halfX,halfZ,height,flat]=shapes[p.locationId];
   p.features.push({id:'raid_nest_'+row.id,x:at.x,z:at.z,halfX,halfZ,height,flat});
  }
  if(p.locationId==='mutantCrater')for(const f of p.foundations){
   if(f.id==='room_mutantCrater_medical_ruin'){f.halfX=6.1;f.halfZ=5.7;}
   if(f.id==='room_mutantCrater_sample_ruin'){f.halfX=5.6;f.halfZ=5.2;}
  }
 }
 return catalog;
}
function selfcheck(){
 apply();const first=Object.keys(targets).map(id=>fs.readFileSync(path.join(folder,id+'.json'),'utf8'));
 apply();assert.deepEqual(Object.keys(targets).map(id=>fs.readFileSync(path.join(folder,id+'.json'),'utf8')),first);
 for(const id of Object.keys(targets)){
  const d=JSON.parse(fs.readFileSync(path.join(root,'data/locations',id+'.json'))),r=JSON.parse(first[Object.keys(targets).indexOf(id)]);
  const protectedIds=new Set(d.objects.filter(o=>o.entity||o.interactive||o.resourceType||o.role==='build_socket'||o.role==='siege_objective').map(o=>o.id));
  assert(r.remove.every(id=>!protectedIds.has(id)));
  assert.equal(r.replacements.filter(row=>/-(elder-den|main-nest)$/.test(row.id)).length,['geckoCanyon','radscorpionNest'].includes(id)?1:2);
 }
 return {status:'PASS',rooms:4,nests:8,idempotent:true,protectedIdsRetained:true};
}
module.exports={apply,applySurface,selfcheck};
if(require.main===module)console.log(JSON.stringify(process.argv.includes('--check')?selfcheck():apply()));
