'use strict';
// A new camp's forecourt may require a different facing, never a new site ID.
const fs=require('node:fs'),assert=require('node:assert/strict'),P=require('./lib/lair-placement');
const presentation=require('../src/server/lair-presentation');
const file='data/kromka/open-world-alife.json',source=fs.readFileSync(file,'utf8'),data=JSON.parse(source),changes=[];
let output=source,checked=0;
for(const location of new Set(data.lairAnchors.filter(a=>['burned_drifters','raider_band'].includes(a.speciesId)).map(a=>a.locationId))){
 const c=P.context(location);assert(c);
 const all=data.lairAnchors.filter(a=>a.locationId===location&&a.enabled!==false);
 for(const anchor of all.filter(a=>['burned_drifters','raider_band'].includes(a.speciesId))){
  checked++;const others=all.filter(a=>a!==anchor),before={...anchor};
  let reason=P.geometry(c,anchor,others,anchor.speciesId);
  if(reason){
   assert.equal(reason,'exit','New human camp cannot be installed safely: '+anchor.id+' '+reason);
   const base=presentation.yaw(anchor)*180/Math.PI;
   const replacement=[90,180,270].map(turn=>({...anchor,yawDegrees:(base+turn)%360})).find(a=>!P.geometry(c,a,others,a.speciesId));
   assert(replacement,'No safe forecourt orientation: '+anchor.id);
   anchor.yawDegrees=replacement.yawDegrees;
   const old=JSON.stringify(before,null,2).split('\n').map(l=>'    '+l).join('\n');
   assert(output.includes(old));output=output.replace(old,JSON.stringify(anchor,null,2).split('\n').map(l=>'    '+l).join('\n'));
   changes.push({id:anchor.id,locationId:location,beforeYaw:base,yawDegrees:anchor.yawDegrees,x:anchor.x,z:anchor.z,reason:'New camp exit kept inside dry, passable terrain'});
  }
  assert(P.habitat(c,anchor,anchor.speciesId),'Habitat preserved');
 }
}
if(process.argv.includes('--write'))fs.writeFileSync(file,output);
fs.mkdirSync('art/models/lair-review/human-unity',{recursive:true});
fs.writeFileSync('art/models/lair-review/human-unity/placement.json',JSON.stringify({status:'PASS',checked,positionsAndIdentitiesUnchanged:true,changes},null,2)+'\n');
console.log(JSON.stringify({checked,changes}));
