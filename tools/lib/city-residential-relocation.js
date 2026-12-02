'use strict';
// Residential placement is planned against measured native bounds and saved ground.
// This module has no I/O and never changes plot identity or ownership metadata.
const crypto = require('node:crypto');
const { withoutPlotFences, edgeBoardOffset } = require('../../src/server/city-open-plots');
const cities = ['settlement', 'caravanCamp', 'scrapTown', 'relayStation', 'sluiceCity', 'secondHaven'];
const digest = x => crypto.createHash('sha256').update(JSON.stringify(x)).digest('hex');
const planDigest = p => digest(Object.fromEntries(Object.entries(p).filter(([key])=>key!=='acceptedNativePlotGuard')));
const copy = x => structuredClone(x);
const overlap = (a, b, margin = 0) => a.minX < b.maxX + margin - 1e-6 && a.maxX > b.minX - margin + 1e-6 && a.minZ < b.maxZ + margin - 1e-6 && a.maxZ > b.minZ - margin + 1e-6;
const rectangle = (x, z, width, depth) => ({ minX:x-width/2, maxX:x+width/2, minZ:z-depth/2, maxZ:z+depth/2 });
function measured(row) { return { minX:row.min.x, maxX:row.max.x, minZ:row.min.z, maxZ:row.max.z }; }
function translate(bounds, dx, dz) { return { minX:bounds.minX+dx,maxX:bounds.maxX+dx,minZ:bounds.minZ+dz,maxZ:bounds.maxZ+dz }; }
function segmentDistance(x,z,a,b) { const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz||1)));return Math.hypot(x-a.x-t*dx,z-a.z-t*dz); }
function roadSegments(profile) { return (profile?.roads||[]).filter(r=>!r.blocked&&r.type!=='pipeline').flatMap(r=>{ const points=r.points?.length?r.points:[r.a,r.b]; return points.slice(1).map((b,i)=>({a:points[i],b,halfWidth:r.halfWidth||3})); }); }
function roadDistance(bounds, segment) {
  // Conservative continuous segment-versus-inflated-box clipping, not just endpoint sampling.
  const {a,b}=segment,dx=b.x-a.x,dz=b.z-a.z,pad=segment.halfWidth+1; let lo=0,hi=1;
  for(const [p,q] of [[-dx,a.x-bounds.minX+pad],[dx,bounds.maxX+pad-a.x],[-dz,a.z-bounds.minZ+pad],[dz,bounds.maxZ+pad-a.z]]){
    if(Math.abs(p)<1e-10){if(q<0)return false;}else {const t=q/p;if(p<0)lo=Math.max(lo,t);else hi=Math.min(hi,t);}
  } return lo<=hi&&lo<=1&&hi>=0;
}
function protect(row) { return !!(row.entity || row.interactive || row.resource || row.resourceType || row.tags?.includes('service')); }
function plotRects(definition) { return definition.objects.filter(o=>/^plot_\d+_ground$/.test(o.id)).map(o=>({id:o.id,...rectangle(o.position.x,o.position.z,o.footprint?.x||14,o.footprint?.z||14)})); }
function openAuthoredPlots(definition){
  const next=copy(definition);next.objects=withoutPlotFences(next.objects);const template=next.objects.find(o=>o.interactive?.kind==='plotBoard');
  if(!template)throw Error('Missing native plot-board reference');
  for(const plot of next.cityPlan.plots){plot.open=true;
    for(const row of next.objects.filter(o=>o.id.startsWith(plot.id+'_')))row.tags=(row.tags||[]).map(t=>t==='plot-built'?'plot-free':t);
    const id=plot.id+'_board';if(next.objects.some(o=>o.id===id))continue;
    const floor=next.objects.find(o=>o.id===plot.id+'_ground'),row=copy(template);
    row.id=id;row.rotation={x:0,y:0,z:0};
    // Exported footprints are world-aligned. The native template can face
    // across the street, whereas these new boards use zero yaw.
    const yaw=Number(template.rotation?.y||0);
    if(Math.abs(Math.sin(yaw))>0.999999)row.footprint={x:template.footprint.z,z:template.footprint.x};
    else if(Math.abs(Math.cos(yaw))<0.999999)throw Error('Plot board requires a measured native footprint at this yaw');
    const offset=edgeBoardOffset((floor.footprint?.x||14)/2,(floor.footprint?.z||14)/2,row.footprint.x,row.footprint.z,{dx:0,dz:-1});
    row.position={x:floor.position.x+offset.x,y:floor.position.y,z:floor.position.z+offset.z};row.surfaceSourcePosition={x:row.position.x,y:0,z:row.position.z};
    row.tags=[...floor.tags.filter(t=>t!=='plot-built'),'plot-board'];row.interactive={kind:'plotBoard',plotId:plot.id};
    row.urbanPlacement={active:true,kind:'parcel-object',ownerParcel:plot.id,cluster:plot.id,support:'local-parcel-footing',tags:floor.tags.filter(t=>t.startsWith('urban-'))};
    next.objects.push(row);if(next.surfaceSource?.objectOrder&&!next.surfaceSource.objectOrder.includes(id))next.surfaceSource.objectOrder.push(id);
  }return next;
}
function normalizeMunicipalRetirement(definition){
  const next=copy(definition);
  for(const row of next.objects)if(row.urbanPlacement?.active===false&&row.urbanPlacement?.reason==='stvor-civic-replacement'){
    if(protect(row))throw Error('Cannot normalize retired gameplay actor '+row.id);
    row.urbanPlacement={...row.urbanPlacement,kind:'retired-municipal-detail',tags:['urban-retired']};row.collision='none';row.vision={...(row.vision||{}),blocks:false};
  }return next;
}
function terrainSampler(evidence) {
  const map=new Map(evidence.terrainGrid.map(v=>[v[0]+','+v[1],v]));
  return (x,z)=>{const step=evidence.terrainGridStep||2,x0=Math.floor(x/step)*step,z0=Math.floor(z/step)*step;
    const q=[[x0,z0],[x0+step,z0],[x0,z0+step],[x0+step,z0+step]].map(([a,b])=>map.get(a+','+b));
    if(q.some(v=>!v))return null;const u=(x-x0)/step,v=(z-z0)/step;
    return {height:(q[0][2]*(1-u)+q[1][2]*u)*(1-v)+(q[2][2]*(1-u)+q[3][2]*u)*v,wet:q.some(v=>v[3])};
  };
}
function proposal(definition,evidence,profile) {
  if(!cities.includes(definition.id)||evidence.id!==definition.id)throw Error('Unknown residential city');
  const native=new Map(evidence.objects.map(o=>[o.id,o])), plots=plotRects(definition), rows=new Map(definition.objects.map(o=>[o.id,o]));
  if(plots.length!==32)throw Error('Expected 32 preserved plots: '+definition.id);
  const homes=definition.objects.filter(o=>/^home_\d+$/.test(o.id));
  for(const row of homes){const n=native.get(row.id);if(!n||Math.hypot(n.position.x-row.position.x,n.position.z-row.position.z)>.02)throw Error('Native inventory pose is stale for '+definition.id+'/'+row.id+'; apply the reviewed blueprint or refresh the native inventory');}
  const retire=definition.objects.filter(o=>!protect(o)&&!o.id.startsWith('plot_')&&!/^home_\d+$/.test(o.id)&&o.urbanPlacement?.active!==false&&native.get(o.id)?.visible&&
    (o.urbanPlacement?.ownerParcel||o.tags?.includes('city-home')||o.tags?.includes('city-market')||o.tags?.includes('municipal-detail'))&&plots.some(p=>overlap(measured(native.get(o.id)),p))).map(o=>({id:o.id,sourceGuard:digest(o),reason:'clear-authored-building-parcel'}));
  const relocating=new Set([...homes.map(o=>o.id),...retire.map(o=>o.id)]);
  const obstacles=evidence.objects.filter(o=>o.visible&&rows.has(o.id)&&!relocating.has(o.id)&&!o.id.startsWith('plot_')&&(o.model!=='roadTile'||o.id==='bank_ground')&&o.model!=='ground'&&rows.get(o.id)?.urbanPlacement?.active!==false&&!rows.get(o.id)?.tags?.includes('urban-retired')).map(measured);
  if(definition.id==='sluiceCity')obstacles.push(rectangle(-25,40,12.5,7.5),rectangle(-20.25,28.75,7.5,7.5),rectangle(38,45,27,14),rectangle(-5,32,6,6));
  const roads=roadSegments(profile), terrain=terrainSampler(evidence), selected=[], candidateLists=[], originalCenter={x:homes.reduce((n,o)=>n+o.position.x,0)/homes.length,z:homes.reduce((n,o)=>n+o.position.z,0)/homes.length};
  // Larger houses first. Deterministic scoring keeps neighbours grouped around
  // existing streets, favours gentler land, and reserves a 1m plot setback.
  const ordered=homes.slice().sort((a,b)=>{const aa=native.get(a.id),bb=native.get(b.id);if(!aa?.visible||!bb?.visible)throw Error('Unmeasured native house');return (bb.max.x-bb.min.x)*(bb.max.z-bb.min.z)-(aa.max.x-aa.min.x)*(aa.max.z-aa.min.z)||a.id.localeCompare(b.id);});
  for(const row of ordered){ const n=native.get(row.id), old=measured(n), candidates=[];
    for(let z=-66;z<=66;z+=1)for(let x=-66;x<=66;x+=1){const bounds=translate(old,x-row.position.x,z-row.position.z);
      if(Math.max(Math.abs(bounds.minX),Math.abs(bounds.maxX),Math.abs(bounds.minZ),Math.abs(bounds.maxZ))>71)continue;
      if(plots.some(p=>overlap(bounds,p,1))||obstacles.some(p=>overlap(bounds,p,.65))||roads.some(r=>roadDistance(bounds,r)))continue;
      const samples=[];for(const xx of [bounds.minX,x,bounds.maxX])for(const zz of [bounds.minZ,z,bounds.maxZ])samples.push(terrain(xx,zz));
      if(samples.some(p=>!p||p.wet))continue;
      const minimum=Math.min(...samples.map(p=>p.height)),maximum=Math.max(...samples.map(p=>p.height)),range=maximum-minimum;
      const maximumRelief=row.nativePrefab?.includes('Trailer_') ? .85 : 1.25;
      if(range>maximumRelief)continue;
      const street=roads.length?Math.min(...roads.map(r=>segmentDistance(x,z,r.a,r.b)-r.halfWidth)):10;
      const score=range*5+Math.hypot(x-originalCenter.x,z-originalCenter.z)*.025+Math.abs(street-6)*.08;
      candidates.push({id:row.id,sourceGuard:digest(row),nativePrefab:row.nativePrefab,nativeScale:copy(row.scale||{x:1,y:1,z:1}),from:copy(row.position),to:{x,y:maximum-(n.min.y-n.position.y)+.015,z},rotation:copy(row.rotation),bounds,score,ground:{minimum,maximum,range,maximumRelief},nativeBottomOffset:n.min.y-n.position.y});
    }
    if(!candidates.length)throw Error('No safe native residential site on unchanged terrain for '+definition.id+'/'+row.id);
    candidateLists.push(candidates);
  }
  // Compare whole neighbourhoods rather than accepting four isolated greedy sites.
  const anchors=[...new Map(candidateLists.flat().map(c=>[c.to.x+','+c.to.z,c.to])).values()];let neighbourhood=null;
  for(const anchor of anchors){const group=[];let total=0;
    for(const candidates of candidateLists){let choice=null,rank=Infinity;for(const c of candidates){if(group.some(p=>overlap(c.bounds,p.bounds,1.5)))continue;
      const score=c.score+Math.hypot(c.to.x-anchor.x,c.to.z-anchor.z)*.8;
      if(score<rank){choice=c;rank=score;}}
      if(!choice){total=Infinity;break;}group.push(choice);total+=rank;
    }
    if(Number.isFinite(total)&&(!neighbourhood||total<neighbourhood.total))neighbourhood={total,group};
  }
  if(!neighbourhood)throw Error('No residential neighbourhood fits outside all preserved plots: '+definition.id);
  if(definition.id==='settlement'){
    const candidates=id=>candidateLists.find(list=>list[0].id===id);
    const pairs=(left,right)=>{const result=[];for(const a of candidates(left))for(const b of candidates(right)){
      const distance=Math.hypot(a.to.x-b.to.x,a.to.z-b.to.z);if(distance>25||overlap(a.bounds,b.bounds,1.5))continue;
      result.push({group:[a,b],score:a.score+b.score+distance*.35});
    }return result.sort((a,b)=>a.score-b.score).slice(0,250);};
    let grouped=null;for(const houses of pairs('home_0','home_2'))for(const camp of pairs('home_1','home_3')){
      if(houses.group.some(a=>camp.group.some(b=>overlap(a.bounds,b.bounds,1.5))))continue;
      const score=houses.score+camp.score;if(!grouped||score<grouped.total)grouped={total:score,group:[...houses.group,...camp.group]};
    }
    if(!grouped)throw Error('Klyuchi needs a separately reviewed second residential pocket');
    neighbourhood=grouped;
  }
  selected.push(...neighbourhood.group);
  const plan={id:definition.id,plotGuard:digest(definition.objects.filter(o=>o.id.startsWith('plot_'))),openedPlotGuard:digest(openAuthoredPlots(definition).objects.filter(o=>o.id.startsWith('plot_'))),moves:selected.sort((a,b)=>a.id.localeCompare(b.id)),retire,
    district:'Housing grouped on existing dry gentle land with individual native foundations; public roads and all player parcels reserved.',nativeAcceptance:false};
  validate(definition,plan);return plan;
}
function validate(definition,plan) {
  if(definition.id!==plan.id)throw Error('Residential location mismatch');
  if(![plan.plotGuard,plan.openedPlotGuard,plan.acceptedNativePlotGuard].includes(digest(definition.objects.filter(o=>o.id.startsWith('plot_')))))throw Error('Plot identity/metadata changed: '+plan.id);
  const plots=plotRects(definition);
  for(const move of plan.moves){if(plots.some(p=>overlap(move.bounds,p,1)))throw Error('House crosses preserved plot: '+move.id);if(move.ground.range>move.ground.maximumRelief)throw Error('Unaccepted residential ground relief');}
  for(let i=0;i<plan.moves.length;i++)for(let j=0;j<i;j++)if(overlap(plan.moves[i].bounds,plan.moves[j].bounds,1.5))throw Error('Residential houses overlap');
  return true;
}
function apply(definition,plan) {
  validate(definition,plan);const next=copy(definition), changed=new Set();
  for(const move of plan.moves){const row=next.objects.find(o=>o.id===move.id);if(!row)throw Error('Missing house '+move.id);
    const already=row.residentialRelocation?.planSHA256===planDigest(plan);
    if(digest(row)!==move.sourceGuard&&!already)throw Error('Residential source changed: '+move.id);
    if(digest(row.rotation)!==digest(move.rotation)||row.nativePrefab!==move.nativePrefab)throw Error('Native house asset/rotation changed');
    if(!already)row.position=copy(move.to);row.surfaceSourcePosition={x:move.to.x,y:0,z:move.to.z};
    row.tags=(row.tags||[]).filter(t=>t!=='urban-parcel');if(!row.tags.includes('urban-residential'))row.tags.push('urban-residential');
    row.urbanPlacement={active:true,kind:'municipal-object',cluster:'residential-'+definition.id,support:'individual-native-foundation',tags:['urban-residential']};
    row.residentialRelocation={schema:'roa.cityResidentialApplied.v1',planSHA256:planDigest(plan),nativeAcceptance:false};changed.add(row.id);
    const index=Number(move.id.slice(5));if(next.cityPlan?.homes?.[index])next.cityPlan.homes[index]={tx:(move.to.x+79)/2,tz:(move.to.z+79)/2};
  }
  for(const item of plan.retire){const row=next.objects.find(o=>o.id===item.id);if(!row||protect(row))throw Error('Cannot retire protected city object');
    if(digest(row)!==item.sourceGuard&&row.urbanPlacement?.reason!==item.reason)throw Error('Decoration source changed: '+item.id);
    row.collision='none';delete row.collisionParts;row.vision={...(row.vision||{}),blocks:false};row.urbanPlacement={active:false,kind:'retired-municipal-detail',reason:item.reason,tags:['urban-retired']};
    if(!row.tags.includes('urban-retired'))row.tags.push('urban-retired');changed.add(row.id);
  }
  if(digest(definition.objects.map(o=>o.id))!==digest(next.objects.map(o=>o.id)))throw Error('City object identity changed');
  for(const row of next.objects){const old=definition.objects.find(o=>o.id===row.id);if(!changed.has(row.id)&&digest(old)!==digest(row))throw Error('Unrelated city object changed');}
  return normalizeMunicipalRetirement(openAuthoredPlots(next));
}
module.exports={cities,digest,planDigest,overlap,rectangle,measured,translate,plotRects,terrainSampler,proposal,validate,apply,openAuthoredPlots,normalizeMunicipalRetirement};
