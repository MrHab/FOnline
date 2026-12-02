'use strict';
const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..'),folder=path.join(root,'data/kromka/room-appearance-layouts');
const own=n=>'Assets/Art/Kromka/SiteInfrastructure/Kromka_'+n+'.prefab';
const functional=o=>o.entity||o.interactive||o.resourceType||['build_socket','siege_objective','anomaly'].includes(o.role)||(o.tags||[]).some(t=>['quest','npc','container','clan-storage','command-core','module-socket','clan-module-socket','siege-relay'].includes(t));
const specifications=[
  ['clanHydroNode2','ГЭС-2: турбины, напорный ввод и служебный зал','HydroTurbine'],
  ['clanFilterT6','Т-6: отстойники, последовательные фильтры и чистый резервуар','FilterBasin'],
  ['clanOreExchange','Рудный перевал: приёмный бункер, конвейер и грузовая ветка','OreConveyor'],
  ['clanFactoryCycle','Обратный цикл: реакционные колонны и замкнутый возврат реагента','ReactionColumn'],
  ['clanDepotBypass','Обводное: ремонтные пути, вагоны и мастерские','ServiceMetroCar'],
  ['clanChalkSluice','Меловой шлюз: тканевые фильтры, сырьё и водяной выпуск','ChalkFilterRack'],
  ['clanRelayEast','В-9: расщеплённая антенна, грозовые датчики и питание','RailSignal'],
  ['clanFortZero','Форт 14: командный бастион и закрытые военные склады','GuardLookout']
];
for(const [id,theme,machine] of specifications) {
  const d=JSON.parse(fs.readFileSync(path.join(root,'data/locations',id+'.json')));
  const recipe={schema:'roa.roomAppearance.v1',id,theme,lore:'docs/KROMKA_GAME_BIBLE_AND_PATCH_PLAN.md §§5.9–5.14,18; clan ownership, siege objectives, storage and fixed module anchors retain their IDs.',remove:d.objects.filter(o=>(o.id.startsWith(id+'-')||o.id.startsWith('room_'+id+'_'))&&!functional(o)).map(o=>o.id),replacements:[],additions:[],cables:[],viewpoints:[{label:'process',x:-24,z:0},{label:'command',x:0,z:8},{label:'arrival',x:0,z:-22}]};
  const replace=(objectId,prefab,extra={})=>recipe.replacements.push({id:objectId,prefab,...extra});
  const add=(objectId,prefab,x,z,extra={})=>recipe.additions.push({id:'room_'+id+'_'+objectId,prefab,x,z,...extra});
  const line=(name,radius,points)=>recipe.cables.push({id:name,radius,points:points.map(([x,y,z])=>({x,y,z}))});
  const tiles=(name,minX,maxX,minZ,maxZ)=>{for(let x=minX;x<=maxX;x+=5)for(let z=minZ;z<=maxZ;z+=2.5)add(name+'_'+x+'_'+z,'SM_Bld_Bunker_Floor_Stone_x2_01',x,z,{y:-.24,blocksMovement:false,tags:['service-apron']});};
  replace('command','SM_Bld_Industrial_Small_01');replace('storage','SM_Prop_Crate_Large_01');replace('workshop','SM_Prop_Workbench_01');
  replace('landmark',own(machine),{y:0});
  for(const row of d.objects.filter(o=>o.role==='build_socket'))replace(row.id,own('ModuleSocketMarker'),{blocksMovement:false});
  for(const row of d.objects.filter(o=>o.role==='siege_objective'))replace(row.id,own('RailSignal'),{y:0});
  for(const relay of ['outer_relay_a','outer_relay_b','outer_relay_c'])replace(relay,own('RailSignal'));
  for(const tower of ['tower_a','tower_b'])replace(tower,own('GuardLookout'));
  for(const [edge,x,z,yaw] of [['e',34,0,90],['w',-34,0,90],['n',0,34,0],['s',0,-34,0]]) {
    replace('perimeter_'+edge,own('ServiceGateFrame'),{x,z,rotY:yaw});
    for(const side of [-1,1])for(let i=0;i<6;i++) {
      if(id==='clanHydroNode2'&&edge==='n'&&side===-1&&i===5)continue;
      add('wall_'+edge+'_'+side+'_'+i,'SM_Bld_Bunker_Wall_Concrete_x2_01',edge==='e'||edge==='w'?x:side*(9+i*4.5),edge==='e'||edge==='w'?side*(9+i*4.5):z,{rotY:yaw});
    }
  }
  add('maintenance_house','SM_Bld_Industrial_Small_01',id==='clanDepotBypass'?30:26,id==='clanDepotBypass'?-30:-20,id==='clanDepotBypass'?{rotY:180}:{});
  add('utility_power','SM_Prop_Generator_01',id==='clanDepotBypass'?14:26,id==='clanDepotBypass'?-20:-12);
  add('service_crates','SM_Prop_Crate_Large_01',30,-18);
  tiles('arrival_walk',0,0,-28,-5.5);
  tiles('service_crosswalk',-25,25,-23,-23);
  tiles('east_service_walk',21,21,-20.5,24.5);
  tiles('west_service_walk',-15,-15,-20.5,24.5);
  line('power_channel',.055,[[id==='clanDepotBypass'?14:26,.055,id==='clanDepotBypass'?-20:-12],[21,.055,id==='clanDepotBypass'?-20:-12],[21,.055,22],[-15,.055,22],[-15,.055,7],[-3.65,.055,7]]);
  if(id==='clanHydroNode2') {
    replace('landmark',own('HydroTurbine'),{x:-26,z:18});
    for(let i=0;i<3;i++)add('west_turbine_'+i,own('HydroTurbine'),-26,-9+i*9);
    add('pressure_house','SM_Bld_Industrial_Small_01',26,0);
    add('tailwater_tank','SM_Bld_WaterTank_01',26,11);
    for(let i=0;i<3;i++)add('pressure_valve_'+i,'SM_Prop_Pipes_Valves_01',-20,-9+i*9,{rotY:90});
    for(const z of [-18,-6,6,18,30])add('water_tract_'+z,own('ServiceWaterFlume'),-31,z);
    add('water_portal',own('WaterCulvert'),-31,34);
    add('boundary_water_tract',own('ServiceWaterFlume4'),-31,38);
    line('penstock_header',.36,[[-18,.85,-15],[-18,.85,23]]);
    for(const z of [-9,0,9,18]){
      line('penstock_'+z,.3,[[-18,.85,z],[-20,.85,z],[-22,.85,z],[-22,.85,z+2.5],[-26,.85,z+2.5]]);
      line('tailrace_'+z,.28,[[-26,.5,z-2.4],[-31,.5,z-2.4]]);
    }
    line('headwater_feed',.36,[[26,.9,15.24],[26,3.3,21],[26,3.3,25],[-18,3.3,25],[-18,.85,23]]);
    for(const x of [-12,0,12])add('headwater_support_'+x,own('PipeSupport3'),x,25,{y:.1});
  } else if(id==='clanFilterT6') {
    replace('landmark',own('FilterBasin'),{x:26,z:22});
    for(let i=0;i<3;i++)add('west_settling_'+i,own('FilterBasin'),-27,-10+i*10);
    add('clean_reservoir','SM_Bld_WaterTank_01',26,10);
    add('pump_control','SM_Bld_Industrial_Small_01',26,0);
    for(let i=0;i<3;i++)add('filter_valve_'+i,'SM_Prop_Pipes_Valves_01',-21,-10+i*10,{rotY:90});
    add('raw_water_well',own('FilterBasin'),-28,-30);
    line('raw_water_inlet',.24,[[-28.8,.2,-30],[-28.8,.2,-28],[-32,.5,-26],[-32,.5,-8.8],[-31.7,.4,-8.8]]);
    for(const z of [-10,0,10])line('filter_outlet_'+z,.22,[[-22.67,.4,z+1.2],[-21,.4,z+1.2],[-21,1.0,z],[-18,1.0,z]]);
    line('clean_collection',.22,[[-18,1,-10],[-18,1,16],[-18,3.1,16],[-18,3.1,18],[26,3.1,18],[26,.8,14.24]]);
    line('final_polishing',.2,[[30.24,.8,10],[32,.8,10],[32,.8,23.2],[30.33,.4,23.2]]);
    for(const z of [-10,0])line('settler_transfer_'+z,.22,[[-31.7,.4,z+1.2],[-32,.4,z+1.2],[-32,.4,z+11.2],[-31.7,.4,z+11.2]]);
    for(const x of [-12,0,12])add('clean_pipe_support_'+x,own('PipeSupport3'),x,18);
  } else if(id==='clanOreExchange') {
    replace('landmark',own('OreConveyor'),{x:27,z:15,rotY:180,y:0});
    add('receiving_stock','SM_Env_Rock_02',23,27);
    recipe.viewpoints[0]={label:'process',x:27,z:15};
    for(let i=0;i<3;i++)add('freight_track_'+i,own('ServiceRail'),27,-12+i*12,{y:-.25,blocksMovement:false});
    add('ore_rolling_stock',own('FreightOreCar'),27,0);
    for(let i=0;i<3;i++)add('stockpile_'+i,'SM_Env_Rock_02',-23+i*4,-20);
  } else if(id==='clanFactoryCycle') {
    replace('landmark',own('ReactionColumn'),{x:26,z:21});
    for(let i=0;i<3;i++)add('reaction_west_'+i,own('ReactionColumn'),-26,-10+i*10);
    add('separation_tank','SM_Bld_WaterTank_01',26,10);add('process_control','SM_Bld_Industrial_Small_01',26,0);
    for(let i=0;i<3;i++)add('recirculation_valve_'+i,'SM_Prop_Pipes_Valves_01',-21,-10+i*10,{rotY:90});
    line('feed_header',.2,[[-18,1.1,-13],[-18,1.1,16],[-18,3.1,16],[-18,3.1,18],[26,3.1,18],[26,.8,14.24]]);
    for(const z of [-10,0,10])line('reactor_feed_'+z,.2,[[-18,1.1,z],[-21,1.1,z],[-23,1.1,z],[-23,1.1,z+2.04],[-26,1.1,z+2.04]]);
    line('closed_return',.18,[[30.24,.8,10],[32,.8,10],[32,.8,23.04],[26,1.1,23.04],[22,1.1,23.04],[22,3.1,23.04],[22,3.1,27],[-31,3.1,27],[-31,1.1,25],[-31,1.1,-13],[-18,1.1,-13]]);
    for(const z of [-10,0,10])line('reaction_return_'+z,.18,[[-26,1.1,z-1.25],[-31,1.1,z-1.25]]);
    for(const x of [-12,0,12])add('feed_pipe_support_'+x,own('PipeSupport3'),x,18);
    for(const x of [-21,-4,13])add('return_pipe_support_'+x,own('PipeSupport3'),x,27);
  } else if(id==='clanDepotBypass') {
    replace('landmark',own('DepotTurntable'),{x:0,z:-27,rotY:90,y:0});
    for(const x of [-27,27])for(let i=0;i<3;i++)add('repair_track_'+x+'_'+i,own('ServiceRail'),x,-12+i*12,{y:-.25,blocksMovement:false});
    for(const x of [-27,27]){add('car_'+x,own('ServiceMetroCar'),x,0);add('roof_'+x,own('ServiceMetroCarRoof'),x,0,{y:3.32,role:'roof',blocksMovement:false,tags:['roof-cutaway','depot']});}
    for(let i=0;i<3;i++)add('repair_bench_'+i,'SM_Prop_Workbench_01',-24+i*3,-20);
    for(const x of [-12,12])add('turntable_link_'+x,own('ServiceRail'),x,-27,{y:-.25,rotY:90,blocksMovement:false});
    add('west_turnout',own('RailCurve9'),-22.5,-22.5,{y:-.25,blocksMovement:false});
    add('east_turnout',own('RailCurve9'),22.5,-22.5,{y:-.25,rotY:-90,blocksMovement:false});
    for(const x of [-27,27])add('buffer_stop_'+x,'SM_Prop_Shipping_Container_Damaged_01',x,28,{rotY:90});
  } else if(id==='clanChalkSluice') {
    replace('landmark',own('KarstSluice'),{x:-27,z:24});
    for(let i=0;i<3;i++)add('cloth_filter_'+i,own('ChalkFilterRack'),-27,-10+i*10);
    add('spring_buffer',own('FilterBasin'),26,10);add('dry_store','SM_Bld_Industrial_Small_01',26,0);
    for(let i=0;i<3;i++)add('chalk_stock_'+i,own('TextileBale'),-24+i*2.2,-20);
    line('spring_to_filters',.2,[[-27,.4,22.5],[-31,.4,22.5],[-31,.4,-11]]);
    for(const z of [-10,0,10])line('filter_feed_'+z,.18,[[-31,.4,z],[-29.6,.4,z],[-29.6,2.9,z]]);
    line('filtered_collector',.18,[[-27,.28,-10],[-22,.28,-10],[-22,.28,18],[26,.28,18],[26,.4,12.5]]);
    for(const z of [0,10])line('cloth_drain_'+z,.16,[[-27,.28,z],[-22,.28,z]]);
    add('outlet_flume',own('ServiceWaterFlume'),31,21);
    line('clear_discharge',.22,[[30.33,.4,11.2],[31,.4,11.2],[31,.42,15]]);
  } else if(id==='clanRelayEast') {
    replace('landmark',own('SplitDish'),{x:-26,z:7,y:0});
    add('relay_room','SM_Bld_Industrial_Small_01',26,0);
    for(let i=0;i<3;i++)add('surge_sensor_'+i,own('AtmosphereSensor'),-28+i*3,-15);
    add('antenna_cabinet','SM_Prop_Generator_01',-26,0);
    tiles('instrument_apron',-30,-20,-17.5,-12.5);
    line('aerial_to_control',.065,[[-26,.08,7],[-26,.08,0],[-20,.08,0],[-20,.08,25],[26,.08,25],[26,.08,2.12]]);
    for(let i=0;i<3;i++)line('sensor_channel_'+i,.045,[[-28+i*3,.5,-15],[-28+i*3,.08,-11],[-26,.08,-11],[-26,.08,0]]);
  } else {
    replace('landmark',own('CommandBastion'),{x:0,z:8,y:0});
    for(const x of [-27,27])for(const z of [-7,12])add('bastion_'+x+'_'+z,own('GuardLookout'),x,z);
    add('military_store','SM_Prop_Shipping_Container_01',-26,-20);add('munitions_store','SM_Prop_Shipping_Container_02',26,0);
    for(let i=0;i<3;i++)add('rear_store_'+i,'SM_Prop_Crate_Large_01',-7+i*3,26);
    for(const x of [-6.5,6.5])add('armoured_entry_'+x,'SM_Bld_Bunker_Wall_Concrete_x2_01',x,-29,{rotY:90});
    tiles('protected_store_route',-25,25,23,23);
  }
  fs.writeFileSync(path.join(folder,id+'.json'),JSON.stringify(recipe,null,2)+'\n');
}
require('./draft-rail-room-appearance').apply();
console.log('Eight authored clan enterprises; fixed gameplay roots and public clan rooms retained.');
