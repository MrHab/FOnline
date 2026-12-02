'use strict';
// Only the exact saved downstream batter outside the native crest footprint.
const document=require('../../data/kromka/stvor-dam-body.json');
if(document.schema!=='roa.stvorDamBody.v1'||Object.keys(document.zones).sort().join('|')!=='z_09_13|z_10_13')throw Error('Invalid Stvor dam body projection');
const rows=new Map();
for(const [zone,parts]of Object.entries(document.zones)){
  if(!Array.isArray(parts))throw Error('Missing Stvor dam body polygons');
  rows.set(zone,parts.map(part=>{
    if(!part.id||!Number.isInteger(part.sourceTriangle)||!Array.isArray(part.polygon)||part.polygon.length<3)throw Error('Invalid native dam body polygon');
    const polygon=part.polygon.map(p=>{if(!Number.isFinite(p.x)||!Number.isFinite(p.z)||Math.abs(p.x)>160.001||Math.abs(p.z)>160.001)throw Error('Dam body outside owner sector');return{x:p.x,z:p.z}});
    const minX=Math.min(...polygon.map(p=>p.x)),maxX=Math.max(...polygon.map(p=>p.x)),minZ=Math.min(...polygon.map(p=>p.z)),maxZ=Math.max(...polygon.map(p=>p.z));
    return{id:part.id,objectId:'stvor_dam_native_body',modelRef:'authored-dam-downstream-batter',x:(minX+maxX)/2,z:(minZ+maxZ)/2,halfX:(maxX-minX)/2,halfZ:(maxZ-minZ)/2,polygon};
  }));
}
module.exports={blockers:zone=>rows.get(zone)||[]};
