#!/usr/bin/env node
'use strict';
// Project the SAVED native downstream batter, never the bounds of the whole dam.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const ROOT=path.resolve(__dirname,'..'),ZONES=['z_09_13','z_10_13'];
const surface=require('../src/server/sector-surface');
const sha=b=>crypto.createHash('sha256').update(b).digest('hex');
function mesh(text,name){
  const block=text.split(/^--- /m).find(b=>b.match(/^  m_Name: (.+)$/m)?.[1]===name);assert(block,'Missing saved native mesh '+name);
  const count=+block.match(/m_VertexCount: (\d+)/)[1],bytes=Buffer.from(block.match(/_typelessdata: ([a-f0-9]+)/)[1],'hex');
  const stride=bytes.length/count,indexBytes=Buffer.from(block.match(/m_IndexBuffer: ([a-f0-9]+)/)[1],'hex'),indexSize=+block.match(/m_IndexFormat: (\d+)/)[1]===1?4:2;
  assert(block.includes('offset: 0\n      format: 0\n      dimension: 3'),'Native position layout changed');assert(Number.isInteger(stride)&&stride>=12);
  const vertices=Array.from({length:count},(_,i)=>({x:bytes.readFloatLE(i*stride),y:bytes.readFloatLE(i*stride+4),z:bytes.readFloatLE(i*stride+8)}));
  const triangles=[];for(let i=0;i<indexBytes.length;i+=indexSize*3){const v=[0,1,2].map(k=>vertices[indexSize===4?indexBytes.readUInt32LE(i+k*indexSize):indexBytes.readUInt16LE(i+k*indexSize)]);assert(v.every(Boolean));triangles.push(v);}return triangles;
}
const side=(a,b,p)=>(b.x-a.x)*(p.z-a.z)-(b.z-a.z)*(p.x-a.x);
const area=poly=>poly.reduce((v,p,i)=>{const q=poly[(i+1)%poly.length];return v+p.x*q.z-q.x*p.z},0)/2;
function half(poly,a,b,orientation,keepInside){
  const out=[];for(let i=0;i<poly.length;i++){
    const p=poly[i],q=poly[(i+1)%poly.length],sp=side(a,b,p)*orientation,sq=side(a,b,q)*orientation;
    const pin=keepInside?sp>=0:sp<=0,qin=keepInside?sq>=0:sq<=0;
    if(pin)out.push(p);if(pin!==qin){const t=sp/(sp-sq);out.push({x:p.x+(q.x-p.x)*t,z:p.z+(q.z-p.z)*t});}
  }return out;
}
function subtract(poly,cut){
  const orientation=area(cut)>=0?1:-1,out=[];let rest=poly;
  for(let i=0;i<cut.length&&rest.length>=3;i++){
    const a=cut[i],b=cut[(i+1)%cut.length],outside=half(rest,a,b,orientation,false);
    if(outside.length>=3&&Math.abs(area(outside))>1e-7)out.push(outside);
    rest=half(rest,a,b,orientation,true);
  }return out;
}
function build(root=ROOT){
  const planFile='data/kromka/stvor-hydrology.json',planBytes=fs.readFileSync(path.join(root,planFile));
  const catalogFile='data/kromka/sector-surfaces.json',catalogBytes=fs.readFileSync(path.join(root,catalogFile)),catalog=JSON.parse(catalogBytes);
  const plan=JSON.parse(planBytes).dam;
  const document={schema:'roa.stvorDamBody.v1',inputs:{plan:{file:planFile,sha256:sha(planBytes)},catalog:{file:catalogFile,sha256:sha(catalogBytes)},nativeAssets:{}},zones:{}};
  for(const zone of ZONES){
    const file='unity-client/Assets/Art/Kromka/DamRealism/'+zone+'.asset',bytes=fs.readFileSync(path.join(root,file)),text=bytes.toString('utf8');
    document.inputs.nativeAssets[zone]={file,sha256:sha(bytes)};
    const body=mesh(text,'StvorDamConcreteBody_'+zone),deck=mesh(text,'StvorDamCrestWalkSurface_'+zone).map(v=>v.map(p=>({x:p.x,z:p.z})));
    const rows=[];
    body.forEach((v,index)=>{
      const [a,b,c]=v,ab={x:b.x-a.x,y:b.y-a.y,z:b.z-a.z},ac={x:c.x-a.x,y:c.y-a.y,z:c.z-a.z};
      const ny=ab.z*ac.x-ab.x*ac.z,nz=ab.x*ac.y-ab.y*ac.x;
      // The saved batter faces north (+local Z) and upwards. Vertical upstream
      // faces, ends and zero-area projections are deliberately not blockers.
      if(ny<=1e-6||nz<=1e-6)return;
      let parts=[v.map(p=>({x:p.x,z:p.z}))];
      for(const cut of deck)parts=parts.flatMap(poly=>subtract(poly,cut));
      parts.filter(poly=>Math.abs(area(poly))>1e-6).forEach((polygon,part)=>rows.push({id:'stvor_dam_toe_'+zone+'_'+index+'_'+part,sourceTriangle:index,polygon}));
    });
    // A two-dimensional blocker must not obstruct a supported road above the
    // sloping face. Only a road slice whose actual full lane and clearance are
    // at the crest level can be subtracted; low roads are never exempted.
    const profile=catalog.profiles.find(p=>p.zoneId===zone),cap=(plan.crestWorld-profile.datum)*profile.gain+.03*profile.gain/160;
    const bounds=poly=>({minX:Math.min(...poly.map(p=>p.x)),maxX:Math.max(...poly.map(p=>p.x)),minZ:Math.min(...poly.map(p=>p.z)),maxZ:Math.max(...poly.map(p=>p.z))});
    const overlaps=(a,b)=>a.minX<=b.maxX&&a.maxX>=b.minX&&a.minZ<=b.maxZ&&a.maxZ>=b.minZ;
    let fragments=rows;
    for(const road of profile.roads.filter(r=>r.type!=='pipeline'&&r.halfWidth>0)){
      const line=road.points?.length>1?road.points:[road.a,road.b];
      for(let k=1;k<line.length;k++){
        const a=line[k-1],b=line[k],dx=b.x-a.x,dz=b.z-a.z,len=Math.hypot(dx,dz);if(len<1e-8)continue;
        const count=Math.max(1,Math.ceil(len/.5)),halfWidth=road.halfWidth+.8,side={x:-dz/len*halfWidth,z:dx/len*halfWidth};
        for(let j=0;j<count;j++){
          // End caps also preserve the capsule clearance at route junctions.
          const start={x:a.x+dx*j/count-dx/len*.8,z:a.z+dz*j/count-dz/len*.8},end={x:a.x+dx*(j+1)/count+dx/len*.8,z:a.z+dz*(j+1)/count+dz/len*.8};
          const cut=[{x:start.x+side.x,z:start.z+side.z},{x:end.x+side.x,z:end.z+side.z},{x:end.x-side.x,z:end.z-side.z},{x:start.x-side.x,z:start.z-side.z}],box=bounds(cut);
          if(!fragments.some(row=>overlaps(box,bounds(row.polygon))))continue;
          // Clearance belongs to an actor standing on the lane, rather than to
          // the lower shoulder beneath the outside of its capsule. Validate
          // the actual lane; its 0.8-metre lateral/end cap carries that height.
          const laneStart={x:a.x+dx*j/count,z:a.z+dz*j/count},laneEnd={x:a.x+dx*(j+1)/count,z:a.z+dz*(j+1)/count},sx=-dz/len*road.halfWidth,sz=dx/len*road.halfWidth;
          const supports=[{x:laneStart.x+sx,z:laneStart.z+sz},{x:laneStart.x-sx,z:laneStart.z-sz},{x:laneEnd.x+sx,z:laneEnd.z+sz},{x:laneEnd.x-sx,z:laneEnd.z-sz},{x:(laneStart.x+laneEnd.x)/2,z:(laneStart.z+laneEnd.z)/2}];
          if(!supports.every(q=>surface.groundHeight(profile,catalog.relief,q.x,q.z,true)>=cap-.252))continue;
          fragments=fragments.flatMap(row=>overlaps(box,bounds(row.polygon))?subtract(row.polygon,cut).map((polygon,index)=>({...row,id:row.id+'_r'+k+'_'+j+'_'+index,polygon})):row);
        }
      }
    }
    document.zones[zone]=fragments;
  }
  assert(document.zones.z_10_13.length>0,'Saved native dam has no projected downstream batter');return document;
}
if(require.main===module){const document=build();fs.writeFileSync(path.join(ROOT,'data/kromka/stvor-dam-body.json'),JSON.stringify(document,null,2)+'\n');console.log(JSON.stringify({status:'PASS',zones:Object.fromEntries(Object.entries(document.zones).map(([id,rows])=>[id,rows.length]))}));}
module.exports={build,mesh,area};
