'use strict';
const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..'),folder=path.join(root,'data/kromka/room-appearance-layouts');
const own=n=>'Assets/Art/Kromka/SiteInfrastructure/Kromka_'+n+'.prefab';
const functional=o=>o.entity||o.interactive||o.resourceType||['build_socket','siege_objective','anomaly','quest'].includes(o.role)||(o.tags||[]).some(t=>['quest','quest-required','npc','container','resource','base-fixed','fixed-placement'].includes(t));
const specs=[
 ['antHive','Колония Пыльников: земляные гнёзда и оборванные кабельные тоннели','natural'],
 ['geckoCanyon','Овраг Слухачей: карстовый разрез, склоны и низкий проход','natural'],
 ['mutantCrater','Воронка Складней: разрушенный медицинский блок в чаше','natural'],
 ['radscorpionNest','Гнездовье Рыхляков: сухая чаша разрушенных отстойников','natural'],
 ['wasteland','Глухой обвод: выгоревший приграничный коридор','natural'],
 ['randomAshGrove','Полоса №8: лесополоса с заброшенными дачами','natural'],
 ['randomDryBasin','Меловая чаша: высохшая карстовая низина','natural'],
 ['randomRuinedRoad','Разбитый тракт: дорожная встреча на старой насыпи','natural'],
 ['randomEncounter','Событие пути: открытый коридор с региональным окружением','natural'],
 ['oldDepot','Арсенал №6: рейдовый склад на заброшенной военной ветке','arsenal'],
 ['vectorLab','Вектор: герметичные галереи и приборный узел Искажений','story'],
 ['balanceBunker','Баланс: административный архив и убежище Комитета','story'],
 ['cascadeRegenerator','Р-12: регенерационная установка и контуры чёрной воды','story'],
 ['coreLabSprout','Внешняя биологическая лаборатория: приборные боксы и образцы','lab'],
 ['coreLabCircuit','Внешняя энергетическая лаборатория: распределители и испытательные стенды','lab'],
 ['coreLabAlloy','Внешняя материаловедческая лаборатория: образцы, испытательные рамы и узлы','lab'],
 ['coreLabSpectrum','Внешняя аномальная лаборатория: изолированные приборы и поле измерений','lab'],
 ['coreLabCenterService','Объект Ноль: служебный уровень, охрана и склады','lab'],
 ['coreLabCenterResearch','Объект Ноль: исследовательские крылья и грузовые стволы','lab'],
 ['coreLabCenterReactor','Объект Ноль: установка, защитные узлы и служебные подходы','lab'],
 ['tutorialCaravanYard','Сборный двор №12: караван, учебные посты и ремонтный двор','tutorial'],
 ['personalBase','Личное убежище: служебная зона и свободные строительные ячейки','personal'],
 ['coreZone','Сердцевина: четыре платформы, лаборатории и опорные посты','core']
];
for(const [id,theme,type] of specs) {
 const d=JSON.parse(fs.readFileSync(path.join(root,'data/locations',id+'.json')));
 const recipe={schema:'roa.roomAppearance.v1',id,theme,lore:'docs/KROMKA_GAME_BIBLE_AND_PATCH_PLAN.md §§6,14.8,16.5,18,23.3; original room, actor, boss, quest and transition rules retained.',remove:d.objects.filter(o=>(o.id.startsWith(id+'-')||o.id.startsWith('room_'+id+'_'))&&!functional(o)).map(o=>o.id),replacements:[],additions:[],cables:[],viewpoints:[]};
 const has=objectId=>d.objects.some(o=>o.id===objectId);
 const replace=(objectId,prefab,extra={})=>{if(has(objectId))recipe.replacements.push({id:objectId,prefab,...extra});};
 const add=(name,prefab,x,z,extra={})=>recipe.additions.push({id:'room_'+id+'_'+name,prefab,x,z,...extra});
 const line=(name,radius,points)=>recipe.cables.push({id:name,radius,points:points.map(([x,y,z])=>({x,y,z}))});
 const view=(label,x,z)=>recipe.viewpoints.push({label,x,z});
 const tiles=(name,minX,maxX,minZ,maxZ)=>{for(let x=minX;x<=maxX;x+=5)for(let z=minZ;z<=maxZ;z+=2.5)add(name+'_'+x+'_'+z,'SM_Bld_Bunker_Floor_Stone_x2_01',x,z,{y:-.24,blocksMovement:false,tags:['service-apron']});};
 const bay=(name,asset,x,z)=>{add(name,own(asset),x,z);add(name+'_roof',own('ServiceBayRoof'),x,z,{y:2.9,role:'roof',blocksMovement:false,tags:['roof-cutaway']});tiles(name+'_floor',x,x,z-1.25,z+1.25);};
 function perimeter(hx,hz,northDoor=true) {
   for(const s of [-1,1])for(let z=-hz+2;z<hz;z+=4.5)add('outer_side_'+s+'_'+z,'SM_Bld_Bunker_Wall_Concrete_x2_01',s*hx,z,{rotY:90});
   for(let x=-hx+2;x<hx;x+=4.5)if(!northDoor||Math.abs(x)>5)add('outer_rear_'+x,'SM_Bld_Bunker_Wall_Concrete_x2_01',x,hz);
 }
 if(type==='natural') {
   for(const row of d.objects.filter(o=>o.id.endsWith('-elder-den')||o.id.endsWith('-main-nest'))) {recipe.remove=recipe.remove.filter(n=>n!==row.id);replace(row.id,own('NestRubbleRing'),{blocksMovement:false});}
   for(const row of d.objects.filter(o=>o.id.includes('-cover-'))) {
     recipe.remove=recipe.remove.filter(n=>n!==row.id);
     const p=row.roomSourcePosition||row.position;
     const onApproach=['randomEncounter','randomRuinedRoad','randomAshGrove'].includes(id)&&Math.abs(p.x)<5;
     replace(row.id,'SM_Env_Rock_02',onApproach?{x:8,z:p.z,y:-.2}:{y:-.2});
   }
   if(id==='antHive') {
     recipe.remove.push('ant_deadwood_01');
     for(const x of [-18,18])add('cable_portal_'+x,own('CableTunnelPortal'),x,17);
     for(let i=0;i<5;i++)add('cable_debris_'+i,'SM_Prop_Crate_Large_01',-27+i*2.7,-5+i%2*3);
     view('tunnels',18,17);view('nests',0,9);
   } else if(id==='geckoCanyon'||id==='randomDryBasin') {
     for(const s of [-1,1])for(let i=0;i<3;i++)add('exposed_karst_'+s+'_'+i,own(i===1?'CeramicFallenOutcrop':'CeramicOutcrop'),s*(24+i%2*2),-20+i*18,{rotY:s*90+(i-1)*8,y:-.18});
     if(id==='geckoCanyon')add('eroded_cable_portal',own('CableTunnelPortal'),-23,24,{rotY:35});
     view('ravine',0,8);view('bank',24,4);
   } else if(id==='mutantCrater') {
     bay('medical_ruin','ServiceMedicalBay',-20,8);bay('sample_ruin','ServiceLabBay',21,15);
     for(const roof of recipe.additions.filter(r=>r.id.endsWith('_ruin_roof')))roof.prefab=own('ServiceRuinedRoof');
     for(let i=0;i<4;i++)add('fallen_concrete_'+i,'SM_Prop_Barrier_Concrete_Broken_02',-25+i*3.5,20,{rotY:15+i*20,y:-.15});
     for(let i=0;i<5;i++)add('medical_debris_'+i,'SM_Prop_Crate_Large_01',-18+i*1.6,15+(i%2)*2,{rotY:i*23});
     add('medical_freight','SM_Prop_Shipping_Container_Damaged_01',20,-9);view('medical',-20,8);view('crater',0,9);
   } else if(id==='radscorpionNest') {
     for(let i=0;i<6;i++)add('broken_settler_wall_'+i,'SM_Prop_Barrier_Concrete_Broken_02',-24+i*7.3,17,{rotY:i%2?12:-8,y:-.16});
     for(let i=0;i<5;i++)add('settler_floor_'+i,'SM_Bld_Bunker_Floor_Stone_x2_01',-16+i*5,15,{y:-.25,blocksMovement:false});
     for(const x of [-25,23])add('old_filter_'+x,own('ChalkFilterRack'),x,-9);add('dry_culvert',own('WaterCulvert'),-21,22);view('settling_ruins',-18,12);
   } else if(id==='randomAshGrove') {
     for(const s of [-1,1])for(let i=0;i<4;i++)add('shelterbelt_'+s+'_'+i,i%2===0?'SM_Env_Tree_Dead_01':'SM_Env_Tree_Large_01',s*(27+i%2*2),-25+i*12,{rotY:i*31});
     add('abandoned_dacha','SM_Bld_Junk_Shelter_01',-18,25);add('dacha_store','SM_Prop_Shipping_Container_Damaged_01',18,26);
     for(let i=0;i<4;i++)add('dacha_path_'+i,'SM_Bld_Bunker_Floor_Stone_x2_01',-18,15+i*2.5,{y:-.24,blocksMovement:false});
     view('dachas',-18,25);
   } else if(id==='randomRuinedRoad') {
     replace('road_car_01','SM_Veh_Car_Medium_01');
     add('road_crew_shelter','SM_Bld_Junk_Shelter_04',-26,15);add('road_repair_skip','SM_Prop_Skip_Large_01',25,-10);
     for(const x of [-5.5,5.5])add('old_culvert_'+x,own('WaterCulvert'),x,7,{rotY:90,y:-1.65});
     recipe.remove.push('road_asphalt_01');view('road',0,5);
   } else {
     if(id==='wasteland') {
       for(const [i,x,z] of [[0,-8,3],[1,9,14],[2,-7,24]])add('melted_support_'+i,own('ScorchedPylon'),x,z,{rotY:i*37});
       for(let i=0;i<5;i++)add('heat_debris_'+i,'SM_Prop_Barrier_Concrete_Broken_02',-13+i*6,28,{rotY:i*21,y:-.15});
       view('corridor',0,12);
     } else {
       add('abandoned_service','SM_Bld_Junk_Shelter_01',-12,15);add('discarded_freight','SM_Prop_Shipping_Container_Damaged_01',14,16);
       add('meeting_supply','SM_Prop_Crate_Large_01',-8,9);add('meeting_sign',own('RailSignal'),-8,5);view('corridor',0,12);
     }
   }
 } else if(type==='story'||type==='lab') {
   const central=id.startsWith('coreLabCenter');perimeter(central?32:30,34);
   for(const door of ['inner_gate','vent_shaft','east_shaft','emergency_lift'])replace(door,own('ServiceGateFrame'),{blocksMovement:true});
   for(const wall of ['east_shell','west_shell','inner_wall_e','inner_wall_w','outer_shell_e','outer_shell_w','outer_shell_n','shell_e','shell_w','shell_n','wing_divider'])replace(wall,'SM_Bld_Bunker_Wall_Concrete_x2_01');
   for(const post of ['entry_left','entry_right','watch_a','watch_b','node_a','node_b','shield_node_ne','shield_node_nw','shield_node_se','shield_node_sw'])replace(post,own('RailSignal'));
   for(const bench of ['service','bench_a','bench_b','bench_e','bench_w'])replace(bench,'SM_Prop_Workbench_01');
   for(const record of ['records','store_a','store_b'])replace(record,'SM_Prop_Crate_Large_01');
   tiles('main_walk',0,0,-31,29);tiles('work_cross',-20,20,-23,-23);
   if(id==='balanceBunker') {
     add('ledger_hall',own('ArchiveHall'),0,-18,{y:-.18});add('ledger_hall_roof',own('ArchiveHallRoof'),0,-18,{y:3.32,role:'roof',blocksMovement:false,tags:['roof-cutaway']});view('census_hall',0,-18);
     replace('landmark',own('ServiceRegistrarBay'),{x:23,z:12});bay('archive_west','ServiceRegistrarBay',-24,10);
     add('archive_east_roof',own('ServiceBayRoof'),23,12,{y:2.9,role:'roof',blocksMovement:false,tags:['roof-cutaway']});tiles('archive_east_floor',23,23,10.75,13.25);
     for(let i=0;i<4;i++)add('sealed_records_'+i,'SM_Prop_Crate_Large_01',-26+i*2.4,22);
     replace('story-balance-census-core','SM_Prop_Workbench_01');replace('story-balance-selection-protocol','SM_Prop_Crate_Large_01');replace('story-balance-emergency-exit',own('RailSignal'));view('archive',-24,10);
   } else if(id==='cascadeRegenerator'||id==='coreLabCenterReactor') {
     replace(id==='cascadeRegenerator'?'landmark':'reactor_core',own('ReactionColumn'));
     for(const x of [-25,25]){add('black_reservoir_'+x,own('BlackWaterRing'),x,12);line('recirculation_'+x,.2,[[x,.8,16.24],[x,3.3,16.24],[x,3.3,27],[0,3.3,27],[0,3.3,14.04]]);for(let z=18;z<=24;z+=6)add('pipe_support_'+x+'_'+z,own('PipeSupport3'),x,z);}
     for(const x of [-12,0,12])add('rear_support_'+x,own('PipeSupport3'),x,27);
     for(const o of d.objects.filter(o=>o.entity?.kind==='questObject'))replace(o.id,o.model==='storageLeanTo'?'SM_Prop_Crate_Large_01':o.model==='workshopBench'?'SM_Prop_Workbench_01':own('RailSignal'));
     view('regenerator',0,12);view('return_loop',25,12);
   } else if(id==='vectorLab'||id==='coreLabSpectrum') {
     replace('landmark',own('SplitDish'),{x:23,z:14});bay('sealed_instrument_bay','ServiceLabBay',-23,10);add('sanitary_entry',own('DecontaminationGallery'),-23,-12);add('sanitary_roof',own('DecontaminationRoof'),-23,-12,{y:2.85,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
     add('buried_field',own('DistortionFieldRing'),23,14);line('field_lab_link',.05,[[-23,.05,12],[-23,.05,29],[23,.05,29],[23,.05,19.4]]);
     for(const z of [2,8]){add('sealed_link_'+z,own('ServiceCorridor'),-23,z);add('sealed_link_roof_'+z,own('ServiceCorridorRoof'),-23,z,{y:2.8,role:'roof',blocksMovement:false,tags:['roof-cutaway']});}view('instrument_field',23,14);view('sanitary',-23,-12);
   } else if(id==='coreLabSprout') {
     replace('landmark',own('ServiceLabBay'));bay('biological_bay','ServiceLabBay',-24,-6);bay('quarantine_bay','ServiceMedicalBay',24,-6);add('sealed_reservoir','SM_Bld_WaterTank_01',24,19);view('samples',-24,-6);
   } else if(id==='coreLabCircuit') {
     replace('landmark',own('AtmosphereSensor'));for(const x of [-24,24])for(let z=-12;z<=12;z+=8){add('power_node_'+x+'_'+z,'SM_Prop_Generator_01',x,z);line('power_branch_'+x+'_'+z,.065,[[Math.sign(x)*29,.065,z],[x,.065,z-.65],[x,.65,z-.65]]);}bay('switchboard','ServiceLabBay',-22,24);line('energy_bus',.065,[[-29,.065,-12],[-29,.065,29],[29,.065,29],[29,.065,-12]]);line('switchboard_feed',.065,[[-29,.065,24],[-22,.065,24],[-22,.065,25.45],[-22,.6,25.45]]);view('switchboard',-22,24);
   } else if(id==='coreLabAlloy') {
     replace('landmark',own('ServiceLabBay'));for(const x of [-24,24]){bay('sample_station_'+x,'ServiceLabBay',x,-10);add('material_skip_'+x,'SM_Prop_Skip_Large_01',x,21);}view('specimens',24,-10);
   } else if(id==='coreLabCenterService') {
     replace('checkpoint',own('ServiceGateFrame'));bay('service_stock_west','ServiceSupplyBay',-25,16);bay('service_stock_east','ServiceSupplyBay',25,16);add('repair_power','SM_Prop_Generator_01',-26,-18);view('service_level',-25,16);
   } else {bay('west_research','ServiceLabBay',-25,-10);bay('east_research','ServiceLabBay',25,-10);view('research',25,-10);if(id==='coreLabCenterResearch'){recipe.additions=recipe.additions.filter(r=>!r.id.startsWith('room_'+id+'_main_walk_0_')||r.z<4||r.z>12);tiles('divider_approach',0,6,3,3);tiles('divider_side',6,6,3,13);tiles('divider_departure',0,6,13,13);}}
 } else if(type==='arsenal') {
   perimeter(34,34);replace('depot_armory_01','SM_Prop_Workbench_01');replace('depot_electronics_01','SM_Prop_Workbench_01');replace('depot_barrels_01','SM_Prop_Crate_Large_01');replace('depot_scrap_01','SM_Prop_Skip_Large_01');
   bay('weapon_store','ServiceSupplyBay',-18,10);bay('repair_store','ServiceSupplyBay',24,10);
   for(let z=-18;z<=18;z+=12)add('military_track_'+z,own('ServiceRail'),-26,z,{y:-.25,blocksMovement:false});add('military_freight',own('FreightMilitaryCar'),-26,-10);add('branch_buffer',own('RailBufferStop'),-26,23,{rotY:180});add('armoured_checkpoint',own('ServiceGateFrame'),0,24);
   add('bunker_back','SM_Prop_Shipping_Container_Damaged_01',24,24);tiles('arsenal_walk',0,0,-24,29);view('armory',-24,10);view('military_branch',-26,-10);
   require('./draft-old-depot-storage').apply(recipe);
 } else if(type==='market') {
   perimeter(34,34,false);replace('stairs_up',own('ServiceStairEntry'));replace('stall_east',own('ServiceSupplyBay'));replace('stall_west',own('ServiceSupplyBay'));replace('workbench','SM_Prop_Workbench_01');replace('crates_east','SM_Prop_Crate_Large_01');replace('crates_west','SM_Prop_Crate_Large_01');
   for(const x of [-12,12])add('trading_roof_'+x,own('ServiceBayRoof'),x,8,{y:2.9,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
   for(let i=0;i<4;i++)add('freight_inventory_'+i,'SM_Prop_Crate_Large_01',-26+i*2.6,23);add('broker_power','SM_Prop_Generator_01',26,24);tiles('market_walk',0,0,-29,21);view('market',0,8);
 } else if(type==='personal') {
   replace('base_service_shelter',own('ServiceSupplyBay'),{splitShell:true,blocksMovement:false,visualOffset:{z:-5}});replace('base_terminal',own('RailSignal'));replace('base_exit',own('ServiceGateFrame'));
   recipe.markerOnly=d.objects.filter(o=>o.tags?.includes('personal-build-socket')).map(o=>o.id).sort();
   // Only edge services are permanent: the build grid remains empty for player construction.
   add('shelter_shell',own('ServiceSupplyBay'),-8,-19,{model:'wastelandShack',role:'structure',blocksMovement:true,tags:['base-fixed','shelter']});
   add('shelter_roof',own('ServiceBayRoof'),-8,-19,{y:2.9,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
   add('service_power','SM_Prop_Generator_01',-23,-14);
   add('departure_store','SM_Prop_Crate_Large_01',7.8,-21.1);
   add('gate_shoulder','SM_Prop_Barrier_Concrete_01',6.6,-23,{rotY:90});
   add('gate_road_sign','SM_Prop_Sign_Stop_01',5.1,-20.7,{rotY:207});
   add('bay_workbench','SM_Prop_Workbench_01',-4.4,-18.8,{rotY:90});
   add('bay_battery_stand','SM_Prop_CarBattery_Table',-6.6,-22.1);
   add('bay_spare_tires','SM_Prop_Tire_Pile_02',-4.25,-20.9,{rotY:-11});
   line('service_feed',.05,[[-23,.05,-14],[-23,.05,-24],[-8,.05,-24],[-8,.05,-21.3]]);
   tiles('terminal_approach',-8,-8,-16,-11);
   view('services',-8,-19);
 } else if(type==='tutorial') {
   replace('yard_repair_bench','SM_Prop_Workbench_01');replace('yard_gate_left','SM_Bld_Bunker_Wall_Concrete_x2_01');replace('yard_gate_right','SM_Bld_Bunker_Wall_Concrete_x2_01');
   bay('medical_training','ServiceMedicalBay',14,12);bay('service_training','ServiceSupplyBay',-23,6);add('mechanic_shelter','SM_Bld_Junk_Shelter_04',26,18);
   add('caravan_crates','SM_Prop_Crate_Large_01',20,24);add('caravan_power','SM_Prop_Generator_01',25,25);tiles('tutorial_walk',0,0,-25,25);view('caravan',12,23);view('training',14,12);
 } else if(type==='core') {
   for(const name of ['uprava','artels','contour','league'])replace('platform_'+name+'_car',own('ServiceMetroCar'),{rotY:name==='artels'||name==='contour'?90:0});
   for(const o of d.objects.filter(o=>!o.entity && !functional(o))) {
     if(o.id.endsWith('_car'))replace(o.id,own('ServiceMetroCar'),{rotY:o.position.x?90:0});
     else if(o.id.endsWith('_hall')||o.id.endsWith('_door')||['center_lift','market_stairs'].includes(o.id))replace(o.id,own('ServiceGateFrame'),{rotY:o.position.x&&Math.abs(o.position.x)>130?90:0});
     else if(o.id.endsWith('_shell'))replace(o.id,own('ServiceLabBay'));
     else if(o.id.includes('_wall_')||o.id.includes('_barrier_'))replace(o.id,'SM_Bld_Bunker_Wall_Concrete_x2_01');
     else if(o.id.endsWith('_stack'))replace(o.id,'SM_Prop_Crate_Large_01');
     else if(o.id.endsWith('_vent'))replace(o.id,o.id==='coreLabCircuit_vent'?'Assets/Art/Kromka/CircuitEntrance/CircuitVent.prefab':own('VentilationShaft'));
     else if(o.id.endsWith('_post')||o.id.endsWith('_flag'))replace(o.id,own('RailSignal'));
     else if(o.id.endsWith('_tent'))replace(o.id,'SM_Bld_Junk_Shelter_04');
     else if(o.id==='center_antenna')replace(o.id,own('SplitDish'));
     else if(o.id==='center_core')replace(o.id,own('ServiceGateFrame'));
   }
   replace('center_lift',own('ServiceLiftPortal'));replace('market_stairs',own('ServiceStairEntry'),{rotY:180});
   for(const [name,x,z,yaw] of [['uprava',0,141,0],['artels',-141,0,90],['contour',141,0,90],['league',0,-141,0]]){
     const angle=yaw*Math.PI/180,place=(dx,dz)=>({x:x+dx*Math.cos(angle)+dz*Math.sin(angle),z:z-dx*Math.sin(angle)+dz*Math.cos(angle)});
     for(const offset of [-12,0,12]){const at=place(0,offset);add('platform_track_'+name+'_'+offset,own('ServiceRail'),at.x,at.z,{y:-.25,rotY:yaw,blocksMovement:false});}
     for(const offset of [-6,6]){const at=place(2.6,offset);add('boarding_platform_'+name+'_'+offset,own('MetroPlatform'),at.x,at.z,{y:-.18,rotY:yaw,blocksMovement:false});}
     const stop=place(0,-16);add('platform_buffer_'+name,own('RailBufferStop'),stop.x,stop.z,{rotY:yaw});
     const tunnel=place(0,16);add('platform_tunnel_'+name,own('MetroTunnel'),tunnel.x,tunnel.z,{rotY:yaw});add('platform_tunnel_roof_'+name,own('MetroTunnelRoof'),tunnel.x,tunnel.z,{y:4,rotY:yaw,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
     add('platform_roof_'+name,own('ServiceMetroCarRoof'),x,z,{y:3.32,rotY:yaw,role:'roof',blocksMovement:false,tags:['roof-cutaway']});
   }
   for(const [name,x,z] of [['Sprout',72,72],['Circuit',-72,72],['Alloy',-72,-72],['Spectrum',72,-72]]){
     const yaw=Math.atan2(Math.sign(x),Math.sign(z))*180/Math.PI;
     const circuit=name==='Circuit';
     const kit='Assets/Art/Kromka/CircuitEntrance/';
     const roofTags=circuit?['roof-cutaway','cutaway-oriented-bounds']:['roof-cutaway'];
     replace('coreLab'+name+'_shell',circuit?kit+'CircuitServiceShell.prefab':own('ServiceLabBay'),
       circuit?{rotY:yaw,tags:['cutaway-oriented-bounds']}:{rotY:yaw});
     if(name==='Circuit')replace('coreLabCircuit_door','Assets/Art/Kromka/CircuitEntrance/CircuitEntrance.prefab',{rotY:yaw,
       tags:['camera-cutaway','cutaway-oriented-bounds','camera-cutaway-renderer:Headwall','camera-cutaway-renderer:Switchgear','camera-cutaway-renderer:Stairwell']});
     else replace('coreLab'+name+'_door',own('ServiceAirlock'),{rotY:yaw,visualOffset:{z:2.25}});
     add('lab_roof_'+name,circuit?kit+'CircuitServiceRoof.prefab':own('ServiceBayRoof'),x,z,{y:2.9,rotY:yaw,role:'roof',blocksMovement:false,tags:roofTags});
     const door=d.objects.find(o=>o.id==='coreLab'+name+'_door').position;
     if(name==='Circuit'){
       const gate=d.transitions.find(t=>t.to==='coreLabCircuit');
       add('circuit_entry_sill','Assets/Art/Kromka/CircuitEnvelope/ExteriorSill.prefab',gate.x,gate.z,
         {rotY:gate.activationBounds.yawDegrees,role:'floor',blocksMovement:false,tags:['keep-visible-surface']});
     }
     add('airlock_roof_'+name,circuit?kit+'CircuitThroatRoof.prefab':own('ServiceAirlockRoof'),door.x+Math.sin(yaw*Math.PI/180)*2.25,door.z+Math.cos(yaw*Math.PI/180)*2.25,{y:2.85,rotY:yaw,role:'roof',blocksMovement:false,tags:roofTags});
     const vent=d.objects.find(o=>o.id==='coreLab'+name+'_vent').position;
     const ductHeight=circuit?-.55:3.15;
     line('ventilation_duct_'+name,.17,[[x,ductHeight,z],[vent.x,ductHeight,vent.z]]);
   }
   replace('outpostPump_landmark','SM_Bld_WaterTank_01');add('pump_unit',own('ServiceWaterPump'),-85,41);
   line('pump_tank_feed',.14,[[-83.8,.65,41],[-82.24,.65,41]]);
   line('pump_suction',.14,[[-92,.05,32],[-87,.05,32],[-87,.65,41],[-86.2,.65,41]]);
   line('pump_return',.12,[[-82.24,1.15,41],[-82.8,1.15,41],[-82.8,2.9,41],[-85,2.9,41],[-85,2.9,43],[-86.2,.65,43],[-86.2,.65,41]]);
   add('pump_return_support',own('PipeSupport3'),-85,43);
   view('core',0,0);view('platform',0,138);view('lab',72,72);view('pump',-84,36);
 }
 fs.writeFileSync(path.join(folder,id+'.json'),JSON.stringify(recipe,null,2)+'\n');
}
require('./draft-bunker-room-appearance').apply();
require('./draft-natural-raid-appearance').apply();
require('./draft-rail-room-appearance').apply();
require('./draft-lab-camera-cutaways').apply();
require('./draft-circuit-envelope').apply();
console.log('24 remaining authored room appearance recipes: natural rooms, story complexes, underground levels, tutorial and private construction.');
