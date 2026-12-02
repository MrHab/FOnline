'use strict';

const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '..');
const layout = path.join(root, 'data/kromka/room-appearance-layouts/coreLabCircuit.json');

function apply() {
  const existing = JSON.parse(fs.readFileSync(layout, 'utf8'));
  const def = JSON.parse(fs.readFileSync(path.join(root, 'data/locations/coreLabCircuit.json'), 'utf8'));
  const env = name => 'Assets/Art/Kromka/CircuitEnvelope/' + name + '.prefab';
  const machine = name => 'Assets/Art/Kromka/CircuitLab/Kromka_Circuit' + name + '.prefab';
  const cut = name => ['camera-cutaway', 'camera-cutaway-renderer:' + name];
  const additions = [];
  function add(id, part, x, z, rotY = 0, flags = {}) {
    additions.push({id:'room_coreLabCircuit_' + id, prefab:env(part), x, z, rotY, ...flags});
  }
  for (const [i,mid] of [-31.25,-18.75,-6.25,6.25,18.75,31.25].entries()) {
    for (const [key,x,z,angle] of [['north',mid,37.5,0],['south',mid,-37.5,180],
      ['east',37.5,mid,90],['west',-37.5,mid,270]]) {
      add(key + '_' + i,'Perimeter',x,z,angle,{tags:cut('Perimeter')});
    }
  }
  for (const x of [-28.5,-9.5,9.5,28.5]) for (const z of [-28.5,-9.5,9.5,28.5]) {
    add('slab_'+x+'_'+z,'Deck',x,z,0,{role:'floor',blocksMovement:false,tags:['keep-visible-surface']});
    add('soffit_'+x+'_'+z,'Ceiling',x,z,0,{role:'ceiling',blocksMovement:false,tags:['sealed-ceiling']});
  }
  // Airlock, machinery aisles, cable galleries and archive interconnect at
  // their doorways. All positions and footprints share the multiplayer grid.
  for (const side of [-1,1]) {
    add('vestibule_tail_'+side,'VestibuleTail',side*6,-35.75,side*90,{tags:cut('VestibuleTail')});
    for (const z of [-30,-22]) add('vestibule_'+side+'_'+z,'Partition',side*6,z,side*90,{tags:cut('Partition')});
    for (const x of [10,18,26]) add('south_services_'+side+'_'+x,'Partition',side*x,-18,180,{tags:cut('Partition')});
    for (const z of [-11,-3,12,20,28]) add('gallery_'+side+'_'+z,'Partition',side*23,z,side*90,{tags:cut('Partition')});
    for (const x of [9,17]) add('relay_wall_'+side+'_'+x,'Partition',side*x,34,0,{tags:cut('Partition')});
    add('light_gallery_'+side,'LightGallery',side*18.5,20,side*90,{tags:cut('LightGallery')});
    for(const z of [-25,-6,16,29]) add('extract_'+side+'_'+z,'FanBank',side*34.5,z,side*90);
    add('bus_'+side,'Feed',side*7.2,19.5,0,{blocksMovement:false});
    add('elbow_'+side,'Feed',side*10.2,19.4,90,{blocksMovement:false});
    add('switch_label_'+side,side<0?'BoardA':'BoardB',side*10,22.28,0,{blocksMovement:false});
  }
  add('entry_portal','EntryBulkhead',0,-23.2,0,{tags:cut('EntryBulkhead')});
  add('exit_sill','ExitSill',0,-23.2,0,{role:'floor',blocksMovement:false,tags:['keep-visible-surface']});
  add('entry_plate','Entry',0,-24.06,0,{blocksMovement:false,y:1.65});
  add('operations','Operator',0,32.8,0,{tags:cut('Operator')});
  add('gantry','Crane',0,22.7,0,{tags:cut('Crane')});
  add('stand_grille','TestBed',0,19.5);
  additions.push({id:'room_coreLabCircuit_load_bank',prefab:machine('LoadBank'),x:0,z:19.5,y:0.15});
  add('vent_mark','Vent',-18,27.12,0,{blocksMovement:false,y:1.7});
  add('archive_mark','Archive',16,33.49,0,{blocksMovement:false});
  const replacements = existing.replacements.map(row=>{
    switch(row.id) {
      case 'node_a':case 'node_b':return {id:row.id,prefab:machine(row.id==='node_a'?'PanelA':'PanelB'),rotY:0};
      case 'inner_gate':case 'vent_shaft':return {id:row.id,prefab:env('Bulkhead'),rotY:0,tags:cut('Bulkhead')};
      case 'inner_wall_w':case 'inner_wall_e':return {id:row.id,prefab:env('Partition'),tags:cut('Partition')};
      case 'outer_shell_n':return {id:row.id,prefab:env('Partition'),x:28,z:9,rotY:0,tags:cut('Partition')};
      case 'outer_shell_e':case 'outer_shell_w':return {id:row.id,prefab:env('FanBank'),x:row.id.endsWith('_e')?26:-26,z:1,rotY:row.id.endsWith('_e')?270:90};
      default:return row;
    }
  });
  const current = new Set(additions.map(row=>row.id));
  const remove = [...new Set([...existing.remove,...def.objects.map(o=>o.id).filter(id=>id.startsWith('room_coreLabCircuit_'))])]
    .filter(id=>!current.has(id)).sort();
  const recipe={schema:existing.schema,id:existing.id,theme:'Подземная лаборатория «Цепь»: гермошлюз, распределительный зал, нагрузочный стенд и операторская',
    lore:existing.lore,remove,replacements,additions,cables:[],viewpoints:[{label:'entry',x:0,z:-26},{label:'stand',x:0,z:20},{label:'operator',x:0,z:28},{label:'west-archive',x:-18,z:-2}]};
  fs.writeFileSync(layout,JSON.stringify(recipe,null,2)+'\n');
}
if(require.main===module)apply();
module.exports={apply};
