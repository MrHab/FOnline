'use strict';

// Keep the arsenal's authored military warehouse in repeatable room generation.
function apply(recipe) {
  const prefixes=['warehouse_','repair_workbench','repair_power','repair_spares'];
  const covered=['room_oldDepot_weapon_store_roof','room_oldDepot_weapon_store_floor_-18_8.75','room_oldDepot_weapon_store_floor_-18_11.25'];
  recipe.additions=recipe.additions.filter(o=>!covered.includes(o.id)&&!prefixes.some(p=>o.id.startsWith('room_oldDepot_'+p)));
  recipe.remove=[...new Set([...recipe.remove,...covered])];
  const add=(id,prefab,x,z,extra={})=>recipe.additions.push({id:'room_oldDepot_'+id,prefab,x,z,...extra});
  for(const z of [6.5,11.5,16.5])add('warehouse_west_'+z,'SM_Bld_Bunker_Wall_Concrete_x2_01',-22.95,z,{rotY:90});
  for(const z of [11.5,16.5])add('warehouse_east_'+z,'SM_Bld_Bunker_Wall_Concrete_x2_01',-10.65,z,{rotY:90});
  for(const x of [-10.6,-15.6])add('warehouse_rear_'+x,'SM_Bld_Bunker_Wall_Concrete_x2_01',x,21.5);
  add('warehouse_rear_short','SM_Bld_Bunker_Wall_Concrete_x1_01',-20.6,21.5);
  for(const x of [-19.9,-13.7])for(const z of [8.6,13.8,19])add('warehouse_roof_'+x+'_'+z,'Assets/Art/Kromka/SiteInfrastructure/Kromka_ServiceBayRoof.prefab',x,z,{y:3.105,role:'roof',blocksMovement:false,tags:['roof-cutaway','military-storage']});
  // Authored native pivots: five metre floor x[-5,0], small floor x[-2.5,0].
  for(const z of [6,8.5,11,13.5,16,18.5,21])for(const x of [-18,-13,-10.5])add('warehouse_floor_'+x+'_'+z,x===-10.5?'SM_Bld_Bunker_Floor_Stone_01':'SM_Bld_Bunker_Floor_Stone_x2_01',x,z,{y:-.24,blocksMovement:false,tags:['service-apron','military-storage']});
  for(const x of [-21,-17.5])for(const z of [16.5,19.4])add('warehouse_sealed_crate_'+x+'_'+z,'SM_Prop_Crate_Large_01',x,z,{tags:['sealed-military-storage']});
  for(const x of [-21,-17.5])add('warehouse_loading_crate_'+x,'SM_Prop_Crate_Large_01',x,3.2,{tags:['freight-handling']});
  add('repair_workbench','SM_Prop_Workbench_01',24,9,{tags:['repair-workshop']});
  add('repair_power','SM_Prop_Generator_01',30,11,{tags:['repair-workshop']});
  add('repair_spares','SM_Prop_Crate_Large_01',27.5,6.5,{tags:['repair-workshop']});
  if(!recipe.viewpoints.some(v=>v.label==='repair'))recipe.viewpoints.push({label:'repair',x:24,z:9});
  recipe.terrainFoundations=[{id:'military_warehouse_apron',x:-16.75,z:14.5,halfX:6.4,halfZ:9,height:0,blend:.6,rotationY:0}];
  for(const row of recipe.additions)if(row.id.startsWith('room_oldDepot_warehouse_')&&row.prefab.includes('SM_Bld_Bunker_'))
    row.material='Assets/Art/Kromka/RailRooms/RailRoom_AgedTunnelConcrete.mat';
  return recipe;
}
module.exports={apply};
