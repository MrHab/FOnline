'use strict';
const fs=require('node:fs'),{digest,shape}=require('./lib/world-road-network-plan'),planning=require('./plan-road-network-connections');
const folder='D:/FOnline-work-runtime/road-network-oct25',zones=JSON.parse(fs.readFileSync(folder+'/isolated-zones.json'));
const packets=fs.readFileSync(folder+'/connection-ground.jsonl','utf8').trim().split('\n').map(JSON.parse),candidate=planning.candidateRows();
const source=(zone,id)=>zones.find(p=>p.zoneId===zone).roads.find(r=>r.id===id);
const retire=[['z_08_08','tract_main_3',['gate_west','gate_south'],'Orphan corner clipping of the main tract; the functional collector is already continuous.'],['z_09_11','tesma_service_road_3',['gate_north','gate_west'],'Orphan corner clipping of the Tesma road; preserve the eastern ford and actual collector.']]
 .map(([zoneId,roadId,replacedBy,reason])=>({zoneId,roadId,sourceRoadSHA256:digest(shape(source(zoneId,roadId))),replacedBy,reason}));
const connect=[['z_15_02','network_zero_admin_west_link',candidate.find(c=>c.zoneId==='z_15_02'&&c.points[0].x===-130),['zero_admin_access_1','gate_west'],'vehicle','Dry service connection from the Zero administrative road to the operating west exit.'],['z_04_12','network_ore_trail_link',candidate.at(-1),['resource_south_trail','gate_south'],'pedestrian','Access to the existing ore resource trail; preserve its authored width.']]
 .map(([zoneId,id,geometry,owners,transport,purpose])=>{
  if(geometry.missing||geometry.blockers.length||geometry.maxGrade>(transport==='vehicle'?.15:.4))throw Error('Unfit native connection candidate');
  const fleet=transport==='vehicle'?planning.fleetSweep(zoneId,geometry.points):null;if(fleet&&!fleet.passed)throw Error('Vehicle hull collides');
  const points=geometry.points.map(v=>({x:Number(v.x.toFixed(6)),z:Number(v.z.toFixed(6))}));
  return {zoneId,transport,purpose,anchors:owners.map(roadId=>({roadId,sourceRoadSHA256:digest(shape(source(zoneId,roadId)))})),route:{id,type:'track',halfWidth:geometry.halfWidth,a:points[0],b:points.at(-1),points,blocked:false},nativeGroundSHA256:digest(packets.find(p=>p.zoneId===zoneId)),survey:{maxGrade:geometry.maxGrade,maxCrossfall:geometry.maxCrossfall,centerAndWidthSamples:geometry.samples,vehicleHullSweep:fleet}};
 });
const plan={schema:'roa.worldRoadNetworkPlan.v1',version:1,sourceCatalogHash:JSON.parse(fs.readFileSync('data/kromka/sector-surfaces.json')).sourceHash,policy:'Preserve existing soil, bridges, location IDs and functional dead ends. Join actual road strips; retire only orphan clipping and duplicate overview paint.',retiredOverviewRenderers:['RoadCores_SURFACE_MEP'],retire,connect};
fs.writeFileSync('data/kromka/world-road-network-plan.json',JSON.stringify(plan,null,2)+'\n');console.log(JSON.stringify({retire:retire.map(r=>r.zoneId+'/'+r.roadId),connect:connect.map(r=>r.zoneId+'/'+r.route.id)}));
