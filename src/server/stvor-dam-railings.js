'use strict';
// Generated from the saved native dam perimeter by RoaDamSafetyBaker.
const document=require('../../data/kromka/stvor-dam-railings.json');
if(document.schema!=='roa.stvorDamRailings.v1'||Object.keys(document.zones).sort().join('|')!=='z_09_13|z_10_13')throw Error('Invalid dam safety catalogue');
const rows=new Map();
for(const [zone,segments] of Object.entries(document.zones)){
 if(!Array.isArray(segments))throw Error('Missing dam safety segments '+zone);
 rows.set(zone,segments.map((r,i)=>{
  if(Object.keys(r).sort().join('|')!=='ax|az|bx|bz'||Object.values(r).some(v=>!Number.isFinite(v)||Math.abs(v)>160.001))throw Error('Invalid dam railing '+zone+'/'+i);
  const dx=r.bx-r.ax,dz=r.bz-r.az,length=Math.hypot(dx,dz);if(length<.15)throw Error('Degenerate dam railing');
  const postExtent=.06*(Math.abs(dx)+Math.abs(dz))/length;
  return {id:'dam_safety_'+zone+'_'+i,objectId:'stvor_dam_exterior_safety',modelRef:'authored-dam-safety-rail',x:(r.ax+r.bx)/2,z:(r.az+r.bz)/2,halfX:length/2+postExtent,halfZ:postExtent,rotationY:Math.atan2(dz,dx)};
 }));
}
module.exports={blockers:zone=>rows.get(zone)||[]};

