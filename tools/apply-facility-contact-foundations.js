'use strict';
const fs=require('node:fs');
const path=require('node:path');
const crypto=require('node:crypto');
const {groundHeight}=require('../src/server/sector-surface');
const root=path.resolve(__dirname,'..');
const [input,output]=process.argv.slice(2);
if(!input||!output)throw new Error('Pass validated engineering stage and output stage.');
const catalog=JSON.parse(fs.readFileSync(input,'utf8'));
const changed=[];
const round=n=>Number(n.toFixed(5));
for(const profile of catalog.profiles) {
  if(profile.legacyDam)continue;
  for(const facility of profile.facilities||[]) {
    const file=path.join(root,'data/kromka/facility-layouts',facility.id+'.json');
    if(!fs.existsSync(file))continue;
    const recipe=JSON.parse(fs.readFileSync(file,'utf8'));
    if(recipe.terrainSegments){if(![128,256].includes(recipe.terrainSegments))throw new Error('Unsupported native terrain detail '+facility.id);profile.terrainSegments=Math.max(profile.terrainSegments||128,recipe.terrainSegments);}
    const cuts=(recipe.earthworks||[]).filter(c=>c.afterRoads);
    if(!cuts.length)continue;
    const prefix='site_'+facility.id+'_100_';
    const ids=new Set(cuts.map(c=>prefix+c.id));
    profile.foundations=profile.foundations.filter(f=>!ids.has(f.id));
    const angle=facility.rotationY||0;
    const world=point=>({x:facility.x+point.x*Math.cos(angle)+point.z*Math.sin(angle),z:facility.z-point.x*Math.sin(angle)+point.z*Math.cos(angle)});
    for(const cut of cuts) {
      const point=world(cut),anchor=world(cut.heightAnchor||cut);
      const support=cut.heightAnchor?.ignoreAfterRoads?{...profile,foundations:profile.foundations.filter(f=>!f.afterRoads)}:profile;
      const height=round(groundHeight(support,catalog.relief,anchor.x,anchor.z)+cut.height);
      const points=cut.shape==='rectangle'?[[ -cut.halfX,-cut.halfZ ],[cut.halfX,-cut.halfZ],[cut.halfX,cut.halfZ],[-cut.halfX,cut.halfZ]].map(([x,z])=>world({x:cut.x+x,z:cut.z+z})):undefined;
      profile.foundations.push({id:prefix+cut.id,x:round(point.x),z:round(point.z),halfX:cut.halfX,halfZ:cut.halfZ,height,blend:cut.blend,shape:points?'polygon':cut.shape,...(points?{points}:{}),afterRoads:true});
    }
    changed.push({zone:profile.zoneId,facility:facility.id,foundations:cuts.length});
  }
}
delete catalog.sourceHash;
catalog.sourceHash=crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
fs.writeFileSync(output,JSON.stringify(catalog)+'\n');
console.log(JSON.stringify({changed}));
