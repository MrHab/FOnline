'use strict';
const fs=require('node:fs'),path=require('node:path');
const {groundHeight,isWaterAt,waterAt}=require('../src/server/sector-surface');
const root=path.resolve(__dirname,'..');
const input=process.env.ROA_SURFACE_STAGE_INPUT;
if(!input)throw new Error('Provide the validated sector engineering stage in ROA_SURFACE_STAGE_INPUT.');
const stage=JSON.parse(fs.readFileSync(input,'utf8'));
const graph=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/zone-graph.json')));
const folder=path.join(root,'data/kromka/facility-layouts');fs.mkdirSync(folder,{recursive:true});
const own=n=>'Assets/Art/Kromka/SiteInfrastructure/Kromka_'+n+'.prefab';
const specifications=[
 ['clanHydroNode2',54,44,'HydroTurbine'],['clanFilterT6',48,42,'FilterBasin'],
 ['antHive',36,30,'CableTunnelPortal'],['clanOreExchange',56,40,'OreConveyor'],
 ['clanFactoryCycle',52,44,'ReactionColumn'],['oldDepot',56,36,'CommandBastion'],
 ['clanDepotBypass',64,52,'DepotTurntable'],['geckoCanyon',50,42,'CeramicFace'],
 ['clanChalkSluice',46,40,'KarstSluice'],['mutantCrater',48,42,'ServiceMedicalBay'],
 ['vectorLab',50,44,'DecontaminationGallery'],['clanRelayEast',42,36,'SplitDish'],
 ['radscorpionNest',44,36,'NestRubbleRing'],['balanceBunker',32,28,'CableTunnelPortal'],
 ['cascadeRegenerator',64,56,'ReactionColumn'],['clanFortZero',44,48,'CommandBastion'],
 ['wasteland',40,48,'GuardLookout'],['coreZone',52,36,'ServiceRegistrarBay']
];
const report=[];
for(const [id,width,depth,machine] of specifications) {
 const zone=graph.zones.find(z=>(z.places||[]).some(p=>p.locationId===id));
 if(!zone)throw new Error('Missing global facility identity '+id);
 const p=stage.profiles.find(p=>p.zoneId===zone.id),file=path.join(root,'data/zones/authored',zone.id+'.json');
 const definition=JSON.parse(fs.readFileSync(file,'utf8'));
 const transition=definition.transitions.find(t=>t.type==='location'&&t.to===id);
 if(!transition)throw new Error('Missing preserved exterior transition '+id);
 const entry=transition;
 if(!entry)throw new Error('Missing contract checkpoint navigation '+id);
 const source=entry.surfaceSourcePoint||{x:entry.x??(entry.tx-p.width/4+.5)*2,z:entry.z??(entry.tz-p.depth/4+.5)*2};
 const halfX=width/2,halfZ=depth/2;
 const previous=(definition.facilities||[]).find(f=>f.id===id);
 const candidates=[];
 if(!previous)for(let x=-p.width/2+halfX+12;x<=p.width/2-halfX-12;x+=4)
 for(let z=-p.depth/2+halfZ+12;z<=p.depth/2-halfZ-12;z+=4) {
   let valid=true,min=Infinity,max=-Infinity;
   for(let dx=-halfX;dx<=halfX+.01&&valid;dx+=Math.min(4,halfX))for(let dz=-halfZ;dz<=halfZ+.01;dz+=Math.min(4,halfZ)) {
     if(isWaterAt(p,x+dx,z+dz,2,stage.relief)){valid=false;break;}
     const h=groundHeight(p,stage.relief,x+dx,z+dz);min=Math.min(min,h);max=Math.max(max,h);
   }
   if(!valid)continue;
   if((definition.sites||[]).some(s=>Math.abs(x-s.x)<halfX+s.halfX+8&&Math.abs(z-s.z)<halfZ+s.halfZ+8))continue;
   if(p.roads.filter(r=>r.type!=='track'&&r.type!=='pipeline').some(r=>(r.points||[r.a,r.b]).some(v=>Math.abs(v.x-x)<halfX+3&&Math.abs(v.z-z)<halfZ+3)))continue;
   const entrance={x,z:z-halfZ+4};
   const water=waterAt(p,x,z),waterCost=id==='clanHydroNode2'?Math.max(0,water.distance-35)*2:0;
   candidates.push({x,z,entrance,cost:Math.hypot(entrance.x-source.x,entrance.z-source.z)+(max-min)*2+waterCost});
 }
 candidates.sort((a,b)=>a.cost-b.cost||a.x-b.x||a.z-b.z);
 if(!previous&&!candidates.length)throw new Error('No dry native exterior footprint '+id);
 const chosen=previous?{x:previous.x,z:previous.z,entrance:previous.entrance}:candidates[0];
 // The native tunnel portal has solid jambs and a rear wall. Keep its
 // physical doorway fixed; approach and interaction belong in front of it.
 if(id==='antHive'||id==='balanceBunker') {
   chosen.doorway=previous?.doorway||{...chosen.entrance};
   chosen.entrance={x:chosen.doorway.x,z:chosen.doorway.z-3};
 }
 const facility={id,transitionId:transition?.id??null,x:chosen.x,z:chosen.z,halfX,halfZ,rotationY:0,entrance:chosen.entrance,...(chosen.doorway?{doorway:chosen.doorway}:{}),roomRule:transition?'preserve-existing-room':'preserve-contract-gate',sourceEntrance:source};
 definition.facilities=(definition.facilities||[]).filter(f=>f.id!==id).concat(facility).sort((a,b)=>a.id.localeCompare(b.id));
 fs.writeFileSync(file,JSON.stringify(definition,null,2)+'\n');
 const recipe={schema:'roa.facilityExterior.v1',id,zone:zone.id,width,depth,center:{x:chosen.x,z:chosen.z},entrance:chosen.entrance,...(chosen.doorway?{doorway:chosen.doorway}:{}),lore:'docs/KROMKA_GAME_BIBLE_AND_PATCH_PLAN.md; original location identity, clan/raid/private/faction room rules retained.',additions:[],cables:[],pipes:[],earthworks:[]};
 const add=(name,prefab,x,z,extra={})=>recipe.additions.push({id:'facility_'+id+'_'+name,prefab,x,z,...extra});
 const line=(name,radius,points)=>recipe.cables.push({id:name,radius,points:points.map(([x,y,z])=>({x,y,z}))});
 const primitiveNatural=['antHive','geckoCanyon','mutantCrater','radscorpionNest','wasteland'].includes(id);
 const localEntrance=-halfZ+4;
 const pad=(name,x,z,hx,hz,height=0,mode='existing')=>recipe.earthworks.push({id:name,x,z,halfX:hx,halfZ:hz,height,heightMode:mode,blend:4,shape:'rectangle'});
 const bowl=(name,x,z,hx,hz,depth)=>recipe.earthworks.push({id:name,x,z,halfX:hx,halfZ:hz,height:depth,blend:8,shape:'ellipse'});
 const pipe=(name,radius,points,followGround=false)=>recipe.pipes.push({id:name,radius,followGround,points:points.map(([x,y,z,waterLevel])=>({x,y,z,...(waterLevel?{waterLevel:true}:{})}))});
 const bay=(name,asset,x,z)=>{add(name,own(asset),x,z);add(name+'_roof',own('ServiceBayRoof'),x,z,{y:2.9,role:'roof',blocksMovement:false,tags:['roof-cutaway']});};
 const naturalMouth=primitiveNatural&&id!=='antHive'&&id!=='wasteland';
 add('physical_door',own(id==='antHive'||id==='balanceBunker'?'CableTunnelPortal':naturalMouth?'ExcavatedNestEntrance':'ServiceGateFrame'),0,localEntrance,{tags:['facility-door','room-entry',...(naturalMouth?['natural-rim']:[]),...(id==='balanceBunker'?['bunker-entry']:[])],...(naturalMouth?{blocksMovement:false,y:-.55}:{})});
 const mouth=(name,x,z)=>{
   recipe.terrainSegments=256;
   recipe.earthworks.push({id:'850_'+name+'_rim',x,z,halfX:6.1,halfZ:6.1,height:0,heightMode:'existing',blend:6,shape:'ellipse',afterRoads:true});
   recipe.earthworks.push({id:'950_'+name+'_hole',x,z,halfX:4.5,halfZ:4.5,height:-.55,heightMode:'existing',heightAnchor:{x:x+5.8,z},blend:id==='geckoCanyon'?2:.8,shape:'ellipse',afterRoads:true});
 };
 const portalBackfill=(name,x,z,yaw=0)=>{
   const angle=yaw*Math.PI/180;
   recipe.earthworks.push({id:'850_'+name+'_earth_cover',x:x+Math.sin(angle)*4,z:z+Math.cos(angle)*4,halfX:4.4,halfZ:3.6,height:3.35,heightMode:'existing',heightAnchor:{x,z,ignoreAfterRoads:true},blend:6,shape:'ellipse',afterRoads:true});
   recipe.earthworks.push({id:'960_'+name+'_threshold',x:x-Math.sin(angle),z:z-Math.cos(angle),halfX:3.2,halfZ:1.4,height:0,heightMode:'existing',heightAnchor:{x,z,ignoreAfterRoads:true},blend:name==='door'?3:1,shape:'rectangle',afterRoads:true});
 };
 if(primitiveNatural) {
   recipe.foundationMode='natural';pad('900_entry',0,localEntrance,3,2);
   if(naturalMouth)mouth('entry',0,localEntrance);
   if(id==='antHive') {
     recipe.terrainSegments=256;
     bowl('010_den',0,3,7,7,-1.2);
     portalBackfill('door',0,localEntrance);
     for(const x of [-11,11]){const yaw=x<0?-20:20;add('vent_'+x,own('CableTunnelPortal'),x,7,{rotY:yaw});pad('800_vent_'+x,x,7,3,2);portalBackfill('vent_'+x,x,7,yaw);}
     for(let i=0;i<5;i++)add('buried_cable_debris_'+i,'SM_Prop_Crate_Large_01',-12+i*.9,3+i*.35,{rotY:i*23});
   } else if(id==='geckoCanyon') {
     bowl('010_ravine',0,5,10,13,-2.2);
     for(const x of [-15,15]){add('stratified_wall_'+x,own('CeramicOutcrop'),x,-2,{rotY:x<0?-90:90,role:'landmark',y:-.12});add('stratified_rear_'+x,own('CeramicOutcrop'),x,9,{rotY:x<0?-90:90,role:'landmark',y:-.12});add('fallen_strata_'+x,own('CeramicFallenOutcrop'),x*.85,16,{rotY:x<0?-105:105,y:-.12});pad('800_strata_'+x,x,3,4.8,17);}
   } else if(id==='mutantCrater') {
     bowl('010_crater',0,4,14,12,-2.5);bay('purpose','ServiceMedicalBay',-10,5);pad('800_medical',-10,5,3.2,3.2);
     add('medical_freight','SM_Prop_Shipping_Container_Damaged_01',12,-3);pad('800_freight',12,-3,3.2,3.2);
     for(let i=0;i<4;i++)add('broken_rim_'+i,'SM_Prop_Barrier_Concrete_Broken_02',-14+i*8,halfZ-5,{rotY:12-i*9});
   } else if(id==='radscorpionNest') {
     bowl('010_dry_settling',0,4,13,10,-1.8);
     add('dry_culvert',own('WaterCulvert'),-11,6);pad('800_culvert',-11,6,2,2);
     for(let i=0;i<4;i++)add('collapsed_basin_'+i,'SM_Prop_Barrier_Concrete_Broken_02',-14+i*9,halfZ-6,{rotY:8-i*5});
     add('nest',own('ExcavatedNestEntrance'),4,7,{blocksMovement:false,y:-.55,tags:['natural-rim']});mouth('nest',4,7);
   } else {
     bowl('010_burnt_wash',0,7,8,10,-1.4);
     for(const x of [-11,11]){add('watch_'+x,own('GuardLookout'),x,-halfZ+9);pad('800_watch_'+x,x,-halfZ+9,2,2);}
     add('burnt_shelter','SM_Bld_Junk_Shelter_04',-11,11);pad('800_shelter',-11,11,3,3);
     for(let i=0;i<3;i++)add('collapsed_checkpoint_'+i,'SM_Prop_Barrier_Concrete_Broken_02',8+i*3,17,{rotY:23*i});
   }
   for(let i=0;i<6;i++)add('eroded_edge_'+i,'SM_Env_Rock_02',i%2===0?-halfX+3:halfX-3,-halfZ+9+Math.floor(i/2)*7,{rotY:i*37});
 }
 if(!primitiveNatural) {
   for(const x of [-halfX+2,halfX-2])for(let z=localEntrance+4;z<halfZ-2;z+=4.5)add('wall_'+x+'_'+z,'SM_Bld_Bunker_Wall_Concrete_x2_01',x,z,{rotY:90});
   for(let x=-halfX+4;x<halfX-2;x+=4.5)add('rear_wall_'+x,'SM_Bld_Bunker_Wall_Concrete_x2_01',x,halfZ-2);
   add('service_house','SM_Bld_Industrial_Small_01',halfX-7,-2);
   add('power','SM_Prop_Generator_01',halfX-7,-7);
   add('freight_store','SM_Prop_Crate_Large_01',halfX-5,7);
   for(let z=localEntrance+2;z<=halfZ-5;z+=2.5)add('service_walk_'+z,'SM_Bld_Bunker_Floor_Stone_x2_01',0,z,{y:-.24,blocksMovement:false});
   line('power_feed',.06,[[halfX-7,.06,-7],[halfX-10,.06,-7],[halfX-10,.06,halfZ-5],[-halfX+9,.06,halfZ-5],[-halfX+9,.06,5]]);
 }
 const mx=-halfX+9,mz=5;
 if(!primitiveNatural) {
   if(id==='clanFortZero')add('purpose',own(machine),0,localEntrance+3.4,{role:'landmark'});
   else if(id!=='balanceBunker')add('purpose',own(machine),mx,mz,{role:'landmark'});
   if(id==='balanceBunker'){bay('archive','ServiceRegistrarBay',mx,7);}
 }
 if(id==='clanHydroNode2'||id==='clanFilterT6'||id==='cascadeRegenerator') {
   add('reservoir','SM_Bld_WaterTank_01',halfX-8,halfZ-8);
   const port=id==='clanFilterT6'?[mx+4.465,.4,mz+1.2]:[mx,id==='cascadeRegenerator'?1.1:.85,mz+(id==='cascadeRegenerator'?2.09:2.42)];
   pipe('process_feed',.22,[port,[port[0],port[1],halfZ-5],[halfX-8,port[1],halfZ-5],[halfX-8,.8,halfZ-8+4.24]]);
   if(id==='clanHydroNode2') {
     const candidates=[];
     const machineFloor=p.datum+groundHeight(p,stage.relief,chosen.x+mx,chosen.z+mz)/p.gain;
     for(const river of stage.profiles.filter(q=>Math.abs(q.mapMinX-p.mapMinX)<=60&&Math.abs(q.mapMinY-p.mapMinY)<=80)) {
     const riverFile=path.join(root,river.locationId===river.zoneId?'data/zones/authored':'data/locations',river.locationId+'.json');
     const riverDefinition=JSON.parse(fs.readFileSync(riverFile,'utf8'));
     const processIndices=(riverDefinition.sites||[]).reduce((n,site)=>{
       const file=path.join(root,'data/kromka/site-layouts',site.id+'.json');
       return n+(fs.existsSync(file)?(JSON.parse(fs.readFileSync(file,'utf8')).water||[]).length*192:0);
     },0);
     const naturalIndices=river.naturalWaterIndexCount??river.waterIndices.length-processIndices;
     for(let i=0;i<naturalIndices;i+=3) {
       const vertices=river.waterIndices.slice(i,i+3).map(n=>river.waterVertices[n]);
       const x=vertices.reduce((n,v)=>n+v.x,0)/3,z=vertices.reduce((n,v)=>n+v.z,0)/3;
       if(!isWaterAt(river,x,z,.5,stage.relief))continue;
       const worldHeight=river.datum+vertices.reduce((n,v)=>n+v.h,0)/3/river.gain;
       if(worldHeight<machineFloor+4/p.gain)continue;
       const mapX=river.mapMinX+10+x/river.width*20,mapY=river.mapMinY+10-z/river.depth*20;
       const localX=(mapX-p.mapMinX-10)/20*p.width,localZ=(p.mapMinY+10-mapY)/20*p.depth;
       candidates.push({zone:river.zoneId,x,z,mapX,mapY,worldHeight,d:Math.hypot(localX-chosen.x-mx,localZ-chosen.z-mz)});
     }
     }
     candidates.sort((a,b)=>a.d-b.d||a.x-b.x||a.z-b.z);
     if(!candidates.length)throw new Error('Hydroelectric exterior lacks a real river intake');
     const wet=candidates[0],endX=chosen.x+mx,endZ=chosen.z+mz+2.42;
     const endpointWorld=p.datum+(groundHeight(p,stage.relief,endX,endZ)-.6)/p.gain;
     recipe.externalPipes=[{id:'river_penstock',radius:.32,hydraulic:true,points:[{mapX:wet.mapX,mapY:wet.mapY,y:-.4,worldHeight:wet.worldHeight-.4/p.gain,waterLevel:true},{mapX:p.mapMinX+10+endX/p.width*20,mapY:p.mapMinY+10-endZ/p.depth*20,y:-.6,worldHeight:endpointWorld}]}];
     pipe('penstock_riser',.32,[[mx,-.6,mz+2.42],[mx,.85,mz+2.42]]);
     recipe.riverIntake={zone:wet.zone,x:wet.x,z:wet.z};
     recipe.hydraulicHeadMetres=(wet.worldHeight-machineFloor)*p.gain;
   }
 }
 if(id==='clanFactoryCycle') {
   add('return_reservoir','SM_Bld_WaterTank_01',halfX-8,halfZ-8);
   pipe('closed_process_supply',.2,[[mx,1.1,mz+2.04],[mx,1.1,halfZ-5],[halfX-8,1.1,halfZ-5],[halfX-8,.8,halfZ-8+4.24]]);
   pipe('closed_process_return',.2,[[mx-1.25,2.3,mz],[mx-3,2.3,mz],[mx-3,2.3,halfZ-7],[halfX-8,2.3,halfZ-7],[halfX-8,2.3,halfZ-8+4.24]]);
 }
 if(id==='clanDepotBypass') {
   add('turntable_feed',own('ServiceRail'),mx,mz-13.1,{y:-.25,blocksMovement:false});
 } else if(id==='clanOreExchange') {
   for(const z of [-halfZ+8,-halfZ+20,-halfZ+32])add('freight_track_'+z,own('ServiceRail'),mx+7,z,{y:-.25,blocksMovement:false});
   add('ore_loading_car',own('FreightOreCar'),mx+7,10);
   add('ore_transfer_chute',own('OreTransferChute'),mx+3.7725,mz+9.225,{blocksMovement:false});
 } else if(id==='oldDepot') {
   for(const z of [-halfZ+8,-halfZ+20])add('freight_track_'+z,own('ServiceRail'),mx+8,z,{y:-.25,blocksMovement:false});
   add('arsenal_freight',own('FreightMilitaryCar'),mx+8,3);
   add('branch_buffer',own('RailBufferStop'),mx+8,10,{rotY:180});
   add('guard_at_gate',own('CommandBastion'),0,localEntrance+3.4);
 }
 if(id==='vectorLab'){
   add('sealed_entry_roof',own('DecontaminationRoof'),mx,mz,{y:2.85,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
   bay('isolated_lab','ServiceLabBay',mx,-halfZ+8);
   add('lab_link',own('ServiceCorridor'),mx,-8.7);
   add('lab_link_roof',own('ServiceCorridorRoof'),mx,-8.7,{y:2.8,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
 }
 if(id==='clanRelayEast')add('relay_power','SM_Prop_Generator_01',mx,mz-7);
 if(id==='coreZone') {
   add('security_bastion',own('CommandBastion'),0,localEntrance+3.4);
   add('entry_radio_landmark','SM_Bld_RadioTower_01',-13,-3);
   for(const side of [-1,1]) {
     add('entry_lookout_'+(side<0?'west':'east'),own('GuardLookout'),side*8,localEntrance+3,{rotY:side<0?35:-35});
     add('entry_floodlight_'+(side<0?'west':'east'),'SM_Prop_Floodlights_01',side*5,localEntrance-2,{rotY:180});
     add('entry_warning_'+(side<0?'west':'east'),'SM_Prop_Sign_Danger_01',side*11,localEntrance-2,{rotY:180});
   }
 }
 if(id==='clanChalkSluice')pipe('spring_outlet',.22,[[mx,.45,mz+5],[mx,.45,halfZ-6],[halfX-8,.45,halfZ-6],[halfX-8,.4,halfZ-8]]);
 if(['clanFortZero','oldDepot','coreZone'].includes(id)) {
   recipe.cables=recipe.cables.filter(c=>c.id!=='power_feed');
   line('checkpoint_power',.06,[[halfX-7,.06,-7],[halfX-7,.06,localEntrance+7],[4.8,.06,localEntrance+7],[4.8,.06,localEntrance+3.4]]);
 }
 if(id==='clanFortZero')recipe.worldAccessRoute={routeId:'zero_admin_access'};
 fs.writeFileSync(path.join(folder,id+'.json'),JSON.stringify(recipe,null,2)+'\n');
 report.push({id,zone:zone.id,width,depth,sourceEntrance:source,entrance:chosen.entrance,move:Number(Math.hypot(chosen.entrance.x-source.x,chosen.entrance.z-source.z).toFixed(2))});
}
console.log(JSON.stringify(report,null,2));
