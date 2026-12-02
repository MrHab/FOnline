#!/usr/bin/env node
'use strict';
const fs=require('node:fs'),path=require('node:path');
const P=require('./lib/lair-placement');
const {hash01}=require('../src/server/danger-ecology');
const file=path.resolve(__dirname,'../data/kromka/open-world-alife.json');
const source=fs.readFileSync(file,'utf8'),catalog=JSON.parse(source),changes=[],rows=[];
const grouped=new Map();for(const a of catalog.lairAnchors){if(!grouped.has(a.locationId))grouped.set(a.locationId,[]);grouped.get(a.locationId).push(a);}
for(const [zoneId,anchors] of grouped){
 const c=P.context(zoneId);if(!c)continue;
 const placed=[];
 for(const anchor of anchors){
  const before={...anchor},f=P.features(c,anchor);
  const species=P.eligible(c).filter(s=>s.id!=='mourner_flock'||c.water.length).sort((a,b)=>{
   // Stable diversity between suitable residents, independent of runtime saves.
   const rank=s=>-Math.log(Math.max(1e-6,hash01(anchor.id+':habitat:'+s.id)))/(s.habitat[c.zone.mode]||1);
   return rank(a)-rank(b);
  });
  const preferred=anchor===anchors[0]?P.rules.preferredSpeciesByLocation[zoneId]:null;
  if(preferred)species.sort((a,b)=>(a.id===preferred?-1:0)-(b.id===preferred?-1:0));
  let chosen=null;
  if(!process.argv.includes('--replan')&&(!preferred||anchor.speciesId===preferred)&&anchor.speciesId&&P.habitat(c,anchor,anchor.speciesId,f)&&!P.geometry(c,anchor,placed,anchor.speciesId))chosen={...anchor};
  const candidates=[{...anchor,d:0}];
  for(let tx=7;tx<=152;tx++)for(let tz=7;tz<=152;tz++){const x=tx*2-159,z=tz*2-159;candidates.push({id:anchor.id,tx,tz,x,z,d:Math.hypot(x-anchor.x,z-anchor.z)});}
  candidates.sort((a,b)=>a.d-b.d||a.tx-b.tx||a.tz-b.tz);
  // First keep a nearby suitable site; only then consider a longer relocation.
  for(const limit of preferred?[Infinity]:[42,Infinity]){
   if(chosen)break;
   for(const s of species){
    for(const p of candidates){
     if(p.d>limit)break;
     const f=P.features(c,p);if(!P.habitat(c,p,s.id,f))continue;
     const base=require('../src/server/lair-presentation').yaw(anchor)*180/Math.PI;
     for(const turn of [0,90,180,270]){const q={...p,yawDegrees:(base+turn)%360};if(!P.geometry(c,q,placed,s.id)){chosen={...q,speciesId:s.id};break;}}
     if(chosen)break;
    }
    if(chosen)break;
   }
  }
  if(!chosen){
   anchor.enabled=false;anchor.placementReason='Нет сухой пологой площадки вне дорог, мостов и точек входа для нативного основания логова.';
   rows.push({id:anchor.id,locationId:zoneId,title:c.zone.title,disabled:true,reason:anchor.placementReason,moved:0});
   changes.push(rows[rows.length-1]);console.log('DISABLED '+anchor.id);continue;
  }
  Object.assign(anchor,{speciesId:chosen.speciesId,tx:chosen.tx,tz:chosen.tz,x:chosen.x,z:chosen.z,...(chosen.yawDegrees!=null?{yawDegrees:chosen.yawDegrees}:{})});delete anchor.enabled;delete anchor.placementReason;
  placed.push(anchor);
  const after=P.features(c,anchor);
  const row={id:anchor.id,locationId:zoneId,title:c.zone.title,speciesId:anchor.speciesId,habitat:P.rules.species[anchor.speciesId].habitat,
   before:{x:before.x,z:before.z,speciesId:before.speciesId||null},after:{x:anchor.x,z:anchor.z},moved:P.distance(before,anchor),
   previousGeometry:P.geometry(c,before,[],before.speciesId||'dustling_brood'),metrics:after};
  rows.push(row);if(JSON.stringify(before)!==JSON.stringify(anchor))changes.push(row);
 }
 console.log(zoneId+': '+anchors.map(a=>a.speciesId+'@'+a.x+','+a.z).join('; '));
}
let output=source;
for(const row of changes){const a=catalog.lairAnchors.find(a=>a.id===row.id);
 const re=new RegExp('    \\{\\r?\\n      "id": "'+row.id+'",[\\s\\S]*?\\r?\\n    \\}');
 if(!re.test(output))throw new Error('Cannot replace '+a.id);
 output=output.replace(re,JSON.stringify(a,null,2).split('\n').map(l=>'    '+l).join('\n'));
}
// Replace whole anchor objects only; unrelated tables and formatting are preserved.
if(process.argv.includes('--write'))fs.writeFileSync(file,output);
const report={schema:'kromka.lairPlacementAudit.v1',status:'PASS',sectorAnchors:rows.length,changed:changes.length,moved:rows.filter(r=>r.moved>0).length,rows};
fs.mkdirSync(path.resolve(__dirname,'../.tmp'),{recursive:true});fs.writeFileSync(path.resolve(__dirname,'../.tmp/lair-habitat-authoring.json'),JSON.stringify(report,null,2)+'\n');
console.log(JSON.stringify({changed:changes.length,moved:report.moved,disabled:rows.filter(r=>r.disabled).map(r=>r.id),species:rows.filter(r=>!r.disabled).reduce((o,r)=>(o[r.speciesId]=(o[r.speciesId]||0)+1,o),{})}));
