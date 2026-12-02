'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
function verifyRoomAppearance(definition,recipe) {
  assert.equal(definition.id,recipe.id);
  assert.equal(definition.roomAppearanceTheme,recipe.theme,'Saved room must use the authored lore composition: '+recipe.id);
  const rows=new Map((definition.objects||[]).map(r=>[r.id,r]));
  assert.equal(rows.size,definition.objects.length,'Duplicate saved room object IDs');
  for(const id of recipe.markerOnly||[]) {
    const anchor=rows.get(id);
    assert(anchor?.unityAuthored && !anchor.nativePrefab, 'Expected an empty authored room marker '+id);
    assert.equal(anchor.collision,'none','Technical marker obstructs movement '+id);
  }
  let count=0;
  const prefabName=name=>path.posix.basename(name.replaceAll('\\','/')).replace(/\.prefab$/,'');
  for(const expected of [...recipe.replacements,...recipe.additions]) {
    const saved=rows.get(expected.id);assert(saved,'Missing saved lore object '+recipe.id+'/'+expected.id);
    assert(saved.unityAuthored,'Missing actual scene export '+expected.id);
    assert.equal(prefabName(saved.nativePrefab||''),prefabName(expected.prefab),'Wrong native model '+expected.id);
    assert.deepEqual(saved.scale,{x:1,y:1,z:1},'Native model resized '+expected.id);
    for(const axis of ['x','z'])if(expected[axis]!==undefined)
      assert(Math.abs(saved.position[axis]-expected[axis])<.001,'Saved native placement differs from recipe '+expected.id+'/'+axis);
    if(expected.blocksMovement===false)assert.equal(saved.collision,'none','Pass-through prop blocks the client '+expected.id);
    count++;
  }
  if(definition.id==='coreZone') {
    const expectedVisualIds=new Set([...recipe.replacements,...recipe.additions].map(row=>row.id));
    const requiredVisualIds=[
      'center_core','center_lift','center_antenna',
      ...['Sprout','Circuit','Alloy','Spectrum'].flatMap(lab=>[
        `coreLab${lab}_shell`,`coreLab${lab}_door`,
        `room_coreZone_lab_roof_${lab}`
      ])
    ];
    for(const id of requiredVisualIds)
      assert(expectedVisualIds.has(id)&&rows.has(id),`Core room must keep the authored ${id} model`);
    const retired=/(?:platform_|boarding_platform_|transport_|outpost|market_stairs)/i;
    assert(!(definition.objects||[]).some(row=>retired.test(row.id)),
      'Retired Core platforms, transport, outposts and market must not remain as room objects');
    assert(![...expectedVisualIds].some(id=>retired.test(id)),
      'The Core appearance recipe must not rebuild retired architecture');
    const destinations=new Set((definition.transitions||[]).map(row=>row.to));
    for(const locationId of ['z_09_07','coreLabSprout','coreLabCircuit','coreLabAlloy',
      'coreLabSpectrum','coreLabCenterService'])
      assert(destinations.has(locationId),`Core transition to ${locationId} is missing`);
    assert.equal(definition.pvpMode,'pvpBlack','Core must remain a shared black PvP zone');
    assert((definition.anomalyFields||[]).length>=20,'Core anomaly fields must remain populated');
    assert((definition.objects||[]).filter(row=>row.id.startsWith('core-center-')).length>=6,
      'The central anomaly cluster must remain authored');
    assert.equal((definition.worldZones||[]).length,0,'Core must not contain capturable inner outposts');
  }
  return count;
}
if(require.main===module) {
  const root=path.resolve(__dirname,'..');let rooms=0,objects=0;
  for(const file of fs.readdirSync(path.join(root,'data/kromka/room-appearance-layouts')).filter(f=>f.endsWith('.json'))) {
    const recipe=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/room-appearance-layouts',file)));
    objects+=verifyRoomAppearance(JSON.parse(fs.readFileSync(path.join(root,'data/locations',file))),recipe);rooms++;
  }
  console.log('Saved room lore composition PASS:',rooms,'rooms,',objects,'native models at authored sizes and placements.');
}
module.exports={verifyRoomAppearance};
