'use strict';
const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { rawHeight, groundHeight, waterAt, bridgeAt, bridgeHeight, isWaterAt: geometryWaterAt, crossesWater: geometryCrossesWater } = require('../src/server/sector-surface');
const {crossWaterHeight}=require('./lib/sector-bridge-deck');
const groundLattice = require('../src/server/sector-ground-lattice');
const groundMesh = require('../src/server/sector-mesh-patches');
const { presentationRoads } = require('./lib/road-cleanup-layout');
const { verifiedRoadSupport } = require('./lib/sector-road-support');
const root=path.resolve(__dirname,'..');
const graph=require('../data/kromka/zone-graph.json');
const data=JSON.parse(fs.readFileSync(process.env.ROA_SURFACE_INPUT || path.join(root,'data/kromka/sector-surfaces.json'),'utf8'));
const isWaterAt=(p,x,z,r=0)=>geometryWaterAt(p,x,z,r,data.relief);
const crossesWater=(p,ax,az,bx,bz,r=0)=>geometryCrossesWater(p,ax,az,bx,bz,r,data.relief);
const profiles=new Map(data.profiles.map(p=>[p.zoneId,p]));
assert.equal(profiles.size,graph.zones.length);
if (data.groundLatticeZones?.length || data.profiles.some(profile => profile.hasGroundLattice))
  groundLattice.assertCatalog(data, { expectedZones: data.groundLatticeZones });

function missingNativeVertex() {
  throw new Error('Expected published ground lattice at the paired boundary');
}

function roadHeight(profile, x, z, native) {
  // The neighbouring profile owns any part of the track outside this sector.
  if (Math.abs(x) > profile.width / 2 || Math.abs(z) > profile.depth / 2) return null;
  if (!native) return groundHeight(profile, data.relief, x, z, true);
  const bridge = bridgeAt(profile, x, z);
  if (bridge && bridge.style !== 'railViaduct') return bridgeHeight(bridge, x, z);
  return groundMesh.sample(profile, x, z, missingNativeVertex)?.height;
}

function publishedShandorRoad(profile, road) {
  const project = path.join(root, 'unity-client');
  const source = 'data/kromka/shandor-east-foot-route.json';
  const recipe = 'Assets/Resources/RealmOfAshes/ShandorEastFootRoute.json';
  const receiptPath = 'Assets/Art/Kromka/DamFinish/z_10_13-road-receipt.json';
  const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
  const sha = file => createHash('sha256').update(fs.readFileSync(file)).digest('hex');
  const route = read(path.join(root, source));
  const receipt = read(path.join(project, receiptPath));
  assert.equal(receipt.schema, 'roa.shandorEastRoadBake.v1');
  assert.equal(receipt.status, 'SAVED_RELOADED');
  assert.equal(route.locationId, profile.locationId);
  assert.equal(route.roadId, road.id);
  assert.equal(receipt.locationId, route.locationId);
  assert.equal(receipt.roadId, route.roadId);
  assert.deepEqual(read(path.join(project, recipe)), route);
  assert.equal(sha(path.join(root, source)), receipt.routeSourceSHA256);
  assert.equal(sha(path.join(project, recipe)), receipt.runtimeRecipeSHA256);
  assert.equal(sha(path.join(project, receipt.physicalGroundAsset)), receipt.physicalGroundSHA256);
  assert.equal(sha(path.join(project, receipt.paint.shoreMaskAsset)), receipt.paint.shoreMaskSHA256);
  assert.equal(receipt.paint.savedNonRoadChannelsSHA256, receipt.paint.beforeNonRoadChannelsSHA256);
  assert.equal(receipt.overviewLods.length, 2);
  assert(receipt.overviewLods.every(lod => lod.triangles > 0));
  for (const [asset, expected] of Object.entries(receipt.assetSHA256)) {
    assert.equal(sha(path.join(project, asset)), expected, `Shandor road asset changed: ${asset}`);
  }
  assert.equal(route.presentationHalfWidths.length, route.points.length);
  assert(route.presentationHalfWidths.every(width => width >= route.bodyRadius && width <= road.halfWidth));
  assert.equal(route.presentationHalfWidths.at(-1), road.halfWidth);
  return route;
}

function roadContainsWater(profile, points, widths) {
  return points.some((b, i) => {
    if (!i) return false;
    const a = points[i - 1];
    const steps = Math.max(1, Math.ceil(Math.hypot(b.x - a.x, b.z - a.z) / 0.1));
    for (let step = 0; step <= steps; step++) {
      const t = step / steps;
      const radius = widths[i - 1] + (widths[i] - widths[i - 1]) * t;
      if (isWaterAt(profile, a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t, radius)) return true;
    }
    return false;
  });
}

function publishedCityRoad(profile, road) {
  const layoutPath = process.env.ROA_SURFACE_ROAD_LAYOUT || path.join(root, 'data/kromka/road-presentation-layouts.json');
  const layout = JSON.parse(fs.readFileSync(layoutPath, 'utf8'));
  const city = layout.profiles.find(row => row.locationId === profile.locationId);
  if (!city?.routes.some(route => route.roadId === road.id)) return null;
  return presentationRoads(profile, layout, data.sourceHash).find(route => route.id === road.id);
}

function followsCorridor(points, corridor) {
  const tolerance = 1e-7;
  if (points.length === corridor.points.length && points.every((point, index) =>
    Math.hypot(point.x - corridor.points[index].x, point.z - corridor.points[index].z) <= tolerance)) return true;
  for (let i = 1; i < points.length; i++) {
    const start = points[i - 1], end = points[i];
    const length = Math.hypot(end.x - start.x, end.z - start.z);
    if (length <= tolerance) continue;

    // The paint and earthwork can sample the same line at different intervals.
    // Cover the whole painted segment so matching vertices cannot hide a shortcut.
    const dx = (end.x - start.x) / length, dz = (end.z - start.z) / length;
    const spans = [];
    for (let j = 1; j < corridor.points.length; j++) {
      const a = corridor.points[j - 1], b = corridor.points[j];
      if (Math.abs((a.x - start.x) * dz - (a.z - start.z) * dx) > tolerance
        || Math.abs((b.x - start.x) * dz - (b.z - start.z) * dx) > tolerance) continue;
      const from = (a.x - start.x) * dx + (a.z - start.z) * dz;
      const to = (b.x - start.x) * dx + (b.z - start.z) * dz;
      const low = Math.min(from, to), high = Math.max(from, to);
      if (high >= -tolerance && low <= length + tolerance) spans.push([low, high]);
    }

    let covered = 0;
    for (const [low, high] of spans.sort((a, b) => a[0] - b[0])) {
      if (low > covered + tolerance) break;
      covered = Math.max(covered, high);
      if (covered >= length - tolerance) break;
    }
    if (covered < length - tolerance) return false;
  }
  return true;
}

const seen=new Set(),defects=[],reviewedRoadSupports=[];
let edges=0,nativeEdges=0,nativeRoads=0,maxRaw=0,maxFinal=0,waterDifferences=0,clearanceCutSamples=0;
for(const zone of graph.zones) {
  const p=profiles.get(zone.id);
  assert.equal(p.locationId,zone.city||zone.id);
  assert.equal(p.mapMinX,zone.col*20);
  assert.equal(p.mapMinY,zone.row*20);
  assert.equal(p.width,p.depth);
  for(const i of p.waterIndices)assert(i>=0&&i<p.waterVertices.length);
  for(const [side,edge] of Object.entries(zone.edges)) {
    if(!edge.open)continue;
    const pair=[p.zoneId,edge.to].sort().join('|');
    if(seen.has(pair))continue;
    seen.add(pair);edges++;
    const q=profiles.get(edge.to);
    // Both sides use the same published triangle meshes as server movement
    // when they have verified native lattices. Unbaked approaches keep the
    // analytic audit until there is exact native data on both sides.
    const native=groundLattice.active(p)&&groundLattice.active(q);
    if(native)nativeEdges++;
    let worst=0,wet=0,missing=0;
    for(let i=0;i<=320;i++) {
      // Both sectors share this grid edge. Derive each point directly from
      // the sample index so water lookup sees the same exact grid boundary.
      const along=p.width*i/320-p.width/2,pairedAlong=q.width*i/320-q.width/2;
      const x=side==='west'?-p.width/2:side==='east'?p.width/2:along;
      const z=side==='north'?p.depth/2:side==='south'?-p.depth/2:along;
      const qx=side==='west'?q.width/2:side==='east'?-q.width/2:pairedAlong;
      const qz=side==='north'?-q.depth/2:side==='south'?q.depth/2:pairedAlong;
      const rawA=p.datum+rawHeight(p,data.relief,x,z)/p.gain,rawB=q.datum+rawHeight(q,data.relief,qx,qz)/q.gain;
      maxRaw=Math.max(maxRaw,Math.abs(rawA-rawB));
      const heightA=native?groundMesh.sample(p,x,z,missingNativeVertex)?.height:groundHeight(p,data.relief,x,z);
      const heightB=native?groundMesh.sample(q,qx,qz,missingNativeVertex)?.height:groundHeight(q,data.relief,qx,qz);
      if(Number.isFinite(heightA)&&Number.isFinite(heightB)) {
        const a=p.datum+heightA/p.gain,b=q.datum+heightB/q.gain;
        worst=Math.max(worst,Math.abs(a-b));
      } else missing++;
      if(isWaterAt(p,x,z)!==isWaterAt(q,qx,qz))wet++;
    }
    maxFinal=Math.max(maxFinal,worst);waterDifferences+=wet;
    if(worst>0.001||wet||missing)defects.push({kind:'seam',pair,worldHeightDelta:worst,wetSamples:wet,missingSamples:missing,native});
  }
  for(const bridge of p.bridges) {
    const points=bridge.points?.length?bridge.points:[bridge.a,bridge.b];
    if(!p.legacyDam&&bridge.style!=='railViaduct'){
      let minimumClearance=Infinity;
      for(let j=1;j<points.length;j++){
        const a=points[j-1],b=points[j],length=Math.hypot(b.x-a.x,b.z-a.z);
        if(length<1e-6)continue;
        const nx=-(b.z-a.z)/length,nz=(b.x-a.x)/length,count=Math.ceil(length/.25);
        for(let k=0;k<=count;k++){
          const t=k/count,x=a.x+(b.x-a.x)*t,z=a.z+(b.z-a.z)*t;
          const level=crossWaterHeight(p,x,z,nx,nz,bridge.halfWidth);
          if(!Number.isFinite(level))continue;
          minimumClearance=Math.min(minimumClearance,bridgeHeight(bridge,x,z)-level);
        }
      }
      if(minimumClearance<.02)defects.push({kind:'submergedBridgeDeck',zone:p.zoneId,id:bridge.id,minimumClearance});
    }
    if(points.some((point,i)=>i&&crossesWater(p,points[i-1].x,points[i-1].z,point.x,point.z,.48)))defects.push({kind:'blockedBridge',zone:p.zoneId,id:bridge.id});
    const ends=[bridge.a,bridge.b].filter(e=>Math.abs(e.x)<p.width/2-1e-4&&Math.abs(e.z)<p.depth/2-1e-4);
    const gap=Math.max(0,...ends.map(e=>{
      const other=p.bridges.filter(b=>b!==bridge&&bridgeAt({bridges:[b]},e.x,e.z));
      return Math.min(Math.abs(groundHeight(p,data.relief,e.x,e.z)-bridgeHeight(bridge,e.x,e.z)),...other.map(b=>Math.abs(bridgeHeight(b,e.x,e.z)-bridgeHeight(bridge,e.x,e.z))));
    }));
    if(gap>.3)defects.push({kind:'bridgeApproach',zone:p.zoneId,id:bridge.id,gap});
  }
  for(const road of p.roads.filter(r=>r.type!=='pipeline')) {
    if(road.blocked){defects.push({kind:'unbuiltRoad',zone:p.zoneId,id:road.id});continue;}
    const sourcePoints=road.points?.length?road.points:[road.a,road.b];
    const shandor=p.locationId==='z_10_13'&&road.id==='gate_east'?publishedShandorRoad(p,road):null;
    const city=p.locationId==='secondHaven'&&road.id==='gate_east'?publishedCityRoad(p,road):null;
    const points=shandor?.points||city?.points||sourcePoints;
    if(road.engineeredStation) {
      const corridor=p.corridors.find(c=>c.id===p.zoneId+'_'+road.id);
      const parent=p.corridors.find(c=>c.id===road.earthworkId);
      try {
        const support=verifiedRoadSupport(data,p,road);
        if(support)reviewedRoadSupports.push({zone:p.zoneId,id:road.id,...support});
        else if(!(corridor&&followsCorridor(sourcePoints,corridor))&&!(parent&&followsCorridor(sourcePoints,parent)))
          defects.push({kind:'roadEarthworkMismatch',zone:p.zoneId,id:road.id});
      } catch(error) {
        defects.push({kind:'roadEarthworkMismatch',zone:p.zoneId,id:road.id,detail:error.message});
      }
    }
    const wet=shandor?roadContainsWater(p,points,shandor.presentationHalfWidths)
      :points.some((point,i)=>i&&crossesWater(p,points[i-1].x,points[i-1].z,point.x,point.z,.48));
    if(wet)defects.push({kind:'blockedRoad',zone:p.zoneId,id:road.id});
    if(road.type==='track') {
      const native=groundLattice.active(p);
      if(native)nativeRoads++;
      let worst=0,missing=0;
      assert(Number.isFinite(road.halfWidth)&&road.halfWidth>0,`${p.zoneId}/${road.id} has no track width`);
      const lateral=Math.min(1.25,Math.max(0,road.halfWidth-.48));
      const offsets=new Set([-lateral,0,lateral]);
      for(let j=1;j<points.length;j++) {
        const a=points[j-1],b=points[j],length=Math.hypot(b.x-a.x,b.z-a.z),steps=Math.max(1,Math.ceil(length/.5));
        if(length<1e-5)continue;
        const sx=-(b.z-a.z)/length,sz=(b.x-a.x)/length;
        for(const offset of offsets) {
          let previous=roadHeight(p,a.x+sx*offset,a.z+sz*offset,native);
          if(previous===undefined)missing++;
          for(let k=1;k<=steps;k++) {
            const next=roadHeight(p,a.x+(b.x-a.x)*k/steps+sx*offset,a.z+(b.z-a.z)*k/steps+sz*offset,native);
            if(next===undefined)missing++;
            if(Number.isFinite(previous)&&Number.isFinite(next))worst=Math.max(worst,Math.abs(next-previous)/(length/steps));
            previous=next;
          }
        }
      }
      const limit=p.corridors?.some(c=>c.id===p.zoneId+'_'+road.id)?.55:.9;
      if(worst>limit+.02||missing)defects.push({kind:'roadGrade',zone:p.zoneId,id:road.id,grade:worst,limit,native,missingSamples:missing});
    }
  }
  for(const cut of p.foundations.filter(f=>f.cutOnly)) {
    const before={...p,foundations:p.foundations.filter(f=>f!==cut)};
    for(let z=Math.max(-p.depth/2,cut.z-cut.halfZ-cut.blend);z<=Math.min(p.depth/2,cut.z+cut.halfZ+cut.blend);z++)
      for(let x=Math.max(-p.width/2,cut.x-cut.halfX-cut.blend);x<=Math.min(p.width/2,cut.x+cut.halfX+cut.blend);x++) {
        const original=groundHeight(before,data.relief,x,z),actual=groundHeight(p,data.relief,x,z),water=waterAt(p,x,z);
        assert(actual<=original+1e-7,p.zoneId+'/'+cut.id+' clearance cut raises the ground');
        if(water.inside&&original<water.height-.05)
          assert(Math.abs(actual-original)<1e-7,p.zoneId+'/'+cut.id+' clearance cut alters the open river bed');
        clearanceCutSamples++;
      }
  }
}
const opposite={north:'south',south:'north',east:'west',west:'east'};
for(const binding of data.gateBindings.filter(row=>row.requiresCrossing)) {
  // The planner can flag a crossing before the final road and bank work.
  // Check both published approaches at the same width as the walking route.
  const approaches=[[profiles.get(binding.a),binding.side],[profiles.get(binding.b),opposite[binding.side]]];
  if(approaches.some(([profile,side])=>{
    const gate=profile.gates.find(row=>row.side===side&&row.along===binding.along);
    if(!gate)return true;
    return crossesWater(profile,gate.entry.x,gate.entry.z,gate.gate.x,gate.gate.z,.48)
      ||crossesWater(profile,gate.gate.x,gate.gate.z,gate.boundary.x,gate.boundary.z,.48);
  }))defects.push({kind:'wetTransition',...binding});
}
const report={schema:'roa.sectorSurfaceAudit.v1',profiles:profiles.size,edges,nativeEdges,nativeRoads,maxRaw,maxFinal,waterDifferences,clearanceCutSamples,reviewedRoadSupports,defects};
const output=process.env.ROA_SURFACE_AUDIT;
if(output)fs.writeFileSync(output,JSON.stringify(report,null,2)+'\n');
console.log(JSON.stringify({...report,defects:undefined,defectCounts: Object.fromEntries([...new Set(defects.map(d=>d.kind))].map(kind=>[kind,defects.filter(d=>d.kind===kind).length]))}));
assert.equal(defects.length,0,'Sector surface geometry needs correction. See ROA_SURFACE_AUDIT report.');
