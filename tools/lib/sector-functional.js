'use strict';
const assert=require('node:assert/strict');
const {groundHeight,isWaterAt}=require('../../src/server/sector-surface');
const {routeOnLand}=require('./sector-access');
const {attachObstacles,blockedAt}=require('./sector-obstacles');
const PLAYER_RADIUS=.48,PLAYER_SKIN=.075;
function runtimeActorReservations(p,objects,runtimeActorBodies) {
  const result=[];
  for(const row of objects.filter(r=>r.entity?.kind==='npc')) {
    const key=p.zoneId+'/'+row.id,body=runtimeActorBodies?.get(key);
    assert(body,'Missing validated runtime actor body '+key);
    assert.equal(body.zoneId,p.zoneId);assert.equal(body.id,row.id);assert.equal(body.model,row.model,'Runtime actor/source model changed '+key);
    assert.equal(body.classification,'runtime-actor-body');assert.equal(body.frame,'world-metres-unit-runtime-root');
    assert.equal(body.runtimeScaleApplied,1,'Native measurement already scaled '+key);assert.equal(body.visualBoundsMeasured,false);
    assert.equal(body.scaleProof,'actual-authoritative-city-snapshot','Missing actual authoritative actor scale proof '+key);
    assert(['traderNpc','wastelandSettler','caravanMerchant'].includes(body.authoritativeModelKey),'Unknown actual actor model '+key);
    assert(typeof body.sourceFile==='string'&&body.sourceFile&&/^[a-f0-9]{64}$/.test(body.sourceObjectsFingerprint),'Missing actor source provenance '+key);
    assert([body.radius,body.height,body.centerX,body.centerZ,body.centerY,body.runtimeScale].every(Number.isFinite)&&body.radius>0&&body.height>=body.radius*2&&body.runtimeScale>0,'Invalid native actor capsule '+key);
    assert(body.centerX===0&&body.centerZ===0,'Non-centred actor body requires authoritative runtime yaw proof '+key);
    const scaledRadius=body.radius*body.runtimeScale,minimumDistance=scaledRadius+PLAYER_RADIUS+PLAYER_SKIN;
    assert(minimumDistance<1.5,'Runtime actor has no safe interaction annulus '+key);
    result.push({kind:'runtime-actor-circle',id:'__runtime_actor__/'+row.id,objectId:row.id,modelRef:body.authoritativeModelKey,
      x:row.position.x+body.centerX*body.runtimeScale,z:row.position.z+body.centerZ*body.runtimeScale,
      nativeRadius:body.radius,runtimeScale:body.runtimeScale,playerSkin:PLAYER_SKIN,halfX:scaledRadius+PLAYER_SKIN,halfZ:scaledRadius+PLAYER_SKIN,round:true,
      minimumDistance,sourceFile:body.sourceFile,sourceObjectsFingerprint:body.sourceObjectsFingerprint,scaleProof:body.scaleProof});
  }
  return result;
}
function runtimeActorSegmentClear(blockers,a,b,radius=PLAYER_RADIUS) {
  const dx=b.x-a.x,dz=b.z-a.z,den=dx*dx+dz*dz;
  return blockers.every(body=>{const t=den?Math.max(0,Math.min(1,((body.x-a.x)*dx+(body.z-a.z)*dz)/den)):0;
    return Math.hypot(body.x-a.x-dx*t,body.z-a.z-dz*t)>=body.halfX+radius;});
}
function planFunctional(p,field,definition,{interactionPaths,runtimeActorBodies}={}) {
  if(p.legacyDam)return [];
  const moves=new Map((p.placements||[]).filter(v=>!v.remove).map(v=>[v.id,v]));
  const removed=new Set((p.placements||[]).filter(v=>v.remove).map(v=>v.id));
  const effective=(definition.objects||[]).filter(v=>!removed.has(v.id)).map(row=>{
    const source=row.surfaceSourcePosition||row.position,change=moves.get(row.id);
    const result={...row,position:change?{...source,x:change.x,z:change.z}:source};delete result.surfaceSourcePosition;return result;
  });
  // All route searches use the future saved placements, including relocated
  // obstacles; a source prop in the river cannot block an authored interaction.
  const actorReservations=runtimeActorReservations(p,effective,runtimeActorBodies);
  const actorById=new Map(actorReservations.map(body=>[body.objectId,body]));
  attachObstacles(p,{objects:effective},field,{includeScatter:true,prepared:true,additionalBlockers:actorReservations});
  const objectById=new Map(effective.map(row=>[row.id,row]));
  const rows=[...(definition.containers||[]).map(row=>({kind:'container',row})),
    ...(definition.transitions||[]).filter(row=>row.type==='location').map(row=>({kind:'transition',row})),
    ...(definition.anomalyFields||[]).map(row=>({kind:'anomaly',row})),
    ...['lairs','eventAnchors','spawnAreas'].flatMap(kind=>(definition.zone?.[kind]||[]).map(row=>({kind,row})))];
  const routeCache=new Map();
  // An editor diagnostic can replay the already solved paths in real physics.
  // The optional collector stays outside the authored surface catalogue.
  const pathCache=interactionPaths?new Map():null;
  const pointKey=point=>point.x.toFixed(3)+','+point.z.toFixed(3);
  const surfaceCache={actorWalk:true,runtimeActorSegmentClear:(a,b,radius)=>runtimeActorSegmentClear(actorReservations,a,b,radius)};
  const accessible=point=>{
    const key=pointKey(point);
    if(!routeCache.has(key)) {
      let route=!isWaterAt(p,point.x,point.z,.48,field)&&!blockedAt(p,point.x,point.z,.48)&&routeOnLand(p,field,p.hub,point,.48,.9,surfaceCache);
      // The shared search samples obstacle segments. Exact analytic circle
      // clearance closes the sub-sample grazing case for every other NPC too.
      if(route&&route.some((v,i)=>!runtimeActorSegmentClear(actorReservations,i?route[i-1]:v,v)))route=null;
      routeCache.set(key,!!route);
      if(pathCache&&route)pathCache.set(key,route);
    }
    return routeCache.get(key);
  };
  const record=(kind,id,approach,target,radius)=>{
    if(!interactionPaths)return;
    const points=pathCache.get(pointKey(approach));
    if(!points)throw new Error('Missing diagnostic approach route '+p.zoneId+' '+id);
    interactionPaths.push({zone:p.zoneId,locationId:p.locationId,kind,id,approach,target,radius,points});
  };
  const result=[];
  p.interactionApproaches=[];
  for(const row of effective.filter(r=>r.resourceType||r.resource||r.interactive||r.entity?.kind==='npc')) {
    const target=row.position;
    const radius=row.entity?.kind==='npc'?1.5:row.resourceType||row.resource?3.2:1.5;
    let approach=null;
    const actor=actorById.get(row.id),centre=actor?{x:actor.x,z:actor.z}:target;
    const distances=actor?[actor.minimumDistance+(radius-actor.minimumDistance)/2,1.2,1.4,actor.minimumDistance+Math.min(.02,(radius-actor.minimumDistance)/2),radius-1e-5]
      .filter(d=>d>actor.minimumDistance&&d<radius).sort((a,b)=>a-b):[0,.8,1.2,1.4,1.8,2.2,2.8,3.1].filter(d=>d<=radius);
    const hint=row.surfaceInteractionApproach;
    if(hint!==undefined) {
      assert(hint&&typeof hint==='object'&&!Array.isArray(hint)&&Object.keys(hint).sort().join(',')==='x,z'
        &&[hint.x,hint.z].every(Number.isFinite),'Invalid authored interaction approach '+p.zoneId+'/'+row.id);
      const point={x:Number(hint.x.toFixed(5)),z:Number(hint.z.toFixed(5))};
      assert(Math.abs(point.x)<=p.width/2-PLAYER_RADIUS&&Math.abs(point.z)<=p.depth/2-PLAYER_RADIUS
        &&Math.hypot(point.x-target.x,point.z-target.z)<=radius,'Authored interaction approach is outside owner/radius '+p.zoneId+'/'+row.id);
      if(actor)assert(Math.hypot(point.x-actor.x,point.z-actor.z)>=actor.minimumDistance,'Authored interaction approach intersects actor '+p.zoneId+'/'+row.id);
      assert(accessible(point),'Authored interaction approach is unreachable '+p.zoneId+'/'+row.id);
      approach=point;
    }
    for(const distance of (approach?[]:distances)) {
      for(let i=0;i<16&&!approach;i++) {
        const point={x:centre.x+distance*Math.cos(i*Math.PI/8),z:centre.z+distance*Math.sin(i*Math.PI/8)};
        if(actor&&(Math.hypot(point.x-target.x,point.z-target.z)>radius-1e-5
          ||Math.hypot(point.x-actor.x,point.z-actor.z)<actor.minimumDistance+1e-5))continue;
        if(accessible(point))approach=point;
      }
      if(approach)break;
    }
    if(!approach)throw new Error('Authored interaction is unreachable '+p.zoneId+' '+row.id);
    const rounded={x:Number(approach.x.toFixed(5)),z:Number(approach.z.toFixed(5))};
    if(actor)assert(Math.hypot(rounded.x-actor.x,rounded.z-actor.z)>=actor.minimumDistance&&Math.hypot(rounded.x-target.x,rounded.z-target.z)<=radius,'Rounded NPC approach violates native annulus '+p.zoneId+'/'+row.id);
    p.interactionApproaches.push({id:row.id,...rounded,target,radius,...(actor?{minimumDistance:actor.minimumDistance,bodyCentre:{x:actor.x,z:actor.z},bodyRadius:actor.nativeRadius*actor.runtimeScale,
      actorProof:{sourceFile:actor.sourceFile,sourceObjectsFingerprint:actor.sourceObjectsFingerprint,runtimeScale:actor.runtimeScale,authoritativeModelKey:actor.modelRef,scaleProof:actor.scaleProof}}:{})});
    record('interaction',row.id,approach,target,radius);
  }
  for(const {kind,row} of rows) {
    const visual=kind==='container'&&objectById.get(row.visualObjectId);
    const source=row.surfaceSourcePoint||{x:Number(row.x??((row.tx-p.width/4+.5)*2)),z:Number(row.z??((row.tz-p.depth/4+.5)*2))};
    const facility=kind==='transition'&&(definition.facilities||[]).find(f=>f.transitionId===row.id);
    const original=facility?.entrance||row.surfacePlacement||visual?.position||source;
    const radius=kind==='anomaly'?Math.max(.5,Number(row.radius||1)):kind==='container'?.6:1.8;
    let anchorApproach=null;
    const canReach=point=>{
      anchorApproach=null;
      if(isWaterAt(p,point.x,point.z,radius,field))return false;
      if(kind!=='container') {if(!accessible(point))return false;anchorApproach=point;return true;}
      return [0,1,2,3,4,5,6,7].some(i=>{
        const approach={x:point.x+1.8*Math.cos(i*Math.PI/4),z:point.z+1.8*Math.sin(i*Math.PI/4)};
        if(!accessible(approach))return false;anchorApproach=approach;return true;
      });
    };
    let point=canReach(original)?original:null;
    if(!point && facility)throw new Error('Authored facility entrance is inaccessible '+p.zoneId+' '+facility.id);
    if(!point && visual)throw new Error('Authored container visual is inaccessible '+p.zoneId+' '+row.id);
    if(!point)for(let ring=4;ring<p.width && !point;ring+=4) {
      const count=Math.max(16,Math.ceil(ring*Math.PI/2));
      for(let i=0;i<count;i++) {
        const candidate={x:source.x+ring*Math.cos(i*2*Math.PI/count),z:source.z+ring*Math.sin(i*2*Math.PI/count)};
        if(Math.abs(candidate.x)>p.width/2-10-radius || Math.abs(candidate.z)>p.depth/2-10-radius)continue;
        if(canReach(candidate)){point=candidate;break;}
      }
    }
    if(!point)throw new Error('No reachable functional anchor '+p.zoneId+' '+kind+' '+row.id);
    record(kind,row.id,anchorApproach,point,kind==='container'?2:.75);
    result.push({kind,id:row.id,source,x:Number(point.x.toFixed(5)),z:Number(point.z.toFixed(5)),y:Number((groundHeight(p,field,point.x,point.z,true)+.1).toFixed(5))});
  }
  return result;
}
module.exports={planFunctional,runtimeActorReservations,runtimeActorSegmentClear};
