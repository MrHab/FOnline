'use strict';
const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..');
const profiles=[];
function profile(locationId,theme,features) {
  const definition=JSON.parse(fs.readFileSync(path.join(root,'data/locations',locationId+'.json'),'utf8'));
  const p={locationId,theme,width:definition.map.width,depth:definition.map.depth,features:features.map(([x,z,halfX,halfZ,height,flat=0])=>({x,z,halfX,halfZ,height,flat})),foundations:[]};
  const file=path.join(root,'data/kromka/room-appearance-layouts',locationId+'.json');
  const additions=fs.existsSync(file)?JSON.parse(fs.readFileSync(file)).additions:[];
  for(const row of additions) {
    if(!/Service(Medical|Lab|Supply|Registrar)Bay|Ruined(Medical|Sample)Shell|CableTunnelPortal|SM_Bld_Junk_Shelter|Shipping_Container|Ceramic.*Outcrop|ScorchedPylon/.test(row.prefab))continue;
    let height=0;for(const f of p.features){const q=Math.hypot((row.x-f.x)/f.halfX,(row.z-f.z)/f.halfZ),t=Math.max(0,Math.min(1,(q-f.flat)/(1-f.flat)));height+=f.height*(1-t*t*(3-2*t));}
    const tunnel=row.prefab.includes('CableTunnel'),outcrop=row.prefab.includes('Outcrop'),pylon=row.prefab.includes('ScorchedPylon');
    p.foundations.push({id:row.id,x:row.x,z:row.z,halfX:tunnel?2.8:outcrop?(row.prefab.includes('Fallen')?3.6:5.6):pylon?1.6:3.2,halfZ:tunnel?1.05:outcrop?2.7:pylon?1.5:3.2,blend:tunnel?.3:outcrop?2.5:3,height,rotationY:(row.rotY||0)*Math.PI/180});
  }
  for(const row of additions.filter(r=>r.prefab.includes('CableTunnelPortal'))) {
    const angle=(row.rotY||0)*Math.PI/180;
    p.features.push({x:row.x+Math.sin(angle)*3.6,z:row.z+Math.cos(angle)*3.6,halfX:6,halfZ:5,height:4.4,flat:.12});
  }
  p.surfaceStyle=locationId==='geckoCanyon'||locationId==='randomDryBasin'?'chalk':locationId==='wasteland'?'burnt':locationId==='randomAshGrove'?'woodland':locationId==='radscorpionNest'?'settling':locationId==='antHive'?'nest':locationId==='mutantCrater'?'crater':'dust';
  p.routes=locationId==='randomRuinedRoad'?[{id:'broken_tract',type:'road',halfWidth:3.2,points:[{x:0,z:-p.depth/2},{x:0,z:p.depth/2}]}]:locationId==='randomEncounter'?[{id:'meeting_approach',type:'track',halfWidth:1.5,points:[{x:0,z:-p.depth/2},{x:0,z:17}]}]:locationId==='randomAshGrove'?[{id:'dacha_approach',type:'track',halfWidth:1.1,points:[{x:0,z:-p.depth/2},{x:0,z:15},{x:-18,z:15},{x:-18,z:25}]}]:[];
  profiles.push(p);
}
profile('antHive','Обрушенные земляные гнёзда над кабельными тоннелями',[[ -17,4,12,18,3,.12],[17,11,11,17,2.7,.1],[0,9,12,19,-1.3,.28]]);
profile('geckoCanyon','Низкое русло между двумя эродированными склонами',[[-26,3,12,35,7,.25],[26,3,12,35,7,.25],[0,6,13,29,-1.8,.3]]);
profile('mutantCrater','Медицинский лагерь в чаше старой воронки',[[0,8,29,29,-2.8,.38],[-28,12,10,25,2,.12],[28,10,10,25,2,.12]]);
profile('radscorpionNest','Руины отстойника в сухой осадочной чаше',[[-10,7,19,23,-2.2,.28],[23,11,13,24,3.3,.12],[-27,8,9,27,2,.1]]);
profile('wasteland','Выгоревший узел над подземным очагом',[[-25,7,13,27,4,.12],[25,8,13,27,3.4,.12],[0,9,15,26,-2.2,.2],[-3,5,1.4,10,-.85,.1],[4,21,1.6,8,-.85,.1]]);
profile('randomAshGrove','Пологие зольные гряды с сухими проходами',[[-24,7,14,27,3.1,.1],[24,-3,13,25,2.4,.1],[0,7,14,24,-.7,0]]);
profile('randomDryBasin','Высохшая низина с осадочными берегами',[[0,5,30,28,-2.6,.32],[-27,14,12,21,1.5,.1],[27,6,12,25,1.9,.1]]);
profile('randomRuinedRoad','Разрушенный тракт по приподнятой дорожной насыпи',[[-25,4,13,27,-1.5,.15],[25,4,13,27,-1.9,.15]]);
profile('randomEncounter','Низкие неровности открытой пустоши',[[-24,10,13,23,2.1,0],[24,-5,14,24,2.5,.1]]);
const catalog={schema:'roa.roomSurfaces.v1',profiles};
require('./draft-natural-raid-appearance').applySurface(catalog);
require('./draft-rail-room-appearance').applySurface(catalog);
const text=JSON.stringify(catalog,null,2)+'\n';
for(const file of ['data/kromka/room-surfaces.json','unity-client/Assets/Resources/RealmOfAshes/RoomSurfaces.json'])fs.writeFileSync(path.join(root,file),text);
console.log(JSON.stringify(profiles.map(p=>({id:p.locationId,features:p.features.length}))));
