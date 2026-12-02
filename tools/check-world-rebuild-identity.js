'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const {createHash}=require('node:crypto');
const {REPLACEMENTS}=require('../src/server/retired-materials-migration');
const {syncAppearance}=require('./sync-named-npc-appearance');
const zoneGraph=require('../data/kromka/zone-graph.json');
const root=path.resolve(__dirname,'..'),manifestPath=path.join(root,'data/kromka/world-rebuild-identities.json');
const flags=['id','name','kind','map','safe','pvpMode','privateInstance','respawnAllowed','enemyCap','spawnCount','factionAccess','clanBaseId','macroRegion','containers','anomalies'];
const protectedRow=o=>o.entity||o.interactive||o.resourceType||['quest','anomaly','build_socket','siege_objective'].includes(o.role)||(o.tags||[]).some(t=>['quest','quest-required','npc','container','resource','fixed-placement','clan-storage','command-core','module-socket','siege-relay','base-fixed'].includes(t));
const payload=o=>Object.fromEntries(['id','model','role','tags','entity','interactive','resourceType','tier','hp','maxHp','stock','maxStock','respawnMs'].filter(k=>o[k]!==undefined).map(k=>[k,o[k]]));
const sourcePosition=o=>o.surfaceSourcePosition||o.roomSourcePosition||o.position;
// The accepted baseline predates the Core redesign. These exact gameplay IDs
// belonged to its retired inner outposts, faction platforms and market. Their
// absence is intentional; every other baseline ID remains protected below.
const retiredCore={
 containers:new Set(['outpostPump_cache','outpostRelay_cache','outpostDepot_cache']),
 objects:new Set([
  ...['uprava','artels','contour','league'].flatMap(faction=>
   Array.from({length:4},(_,index)=>`platform_${faction}_guard_${index+1}`)),
  'market_stairs','outpostDepot_flag','outpostPump_flag','outpostRelay_flag',
  'platform_artels_car','platform_contour_car','platform_league_car','platform_uprava_car'
 ]),
 transitions:new Set(['metro_uprava','metro_free_artels','metro_contour','metro_tract_league','enter_coreMarket'])
};
const retiredSeen={containers:new Set(),objects:new Set(),transitions:new Set()};
// These exact free-loot definitions were removed by the reward warehouse
// migration. Keep the original baseline and protect all other gameplay rows.
const retiredRewardContainers=new Set([
 'tutorialCaravanYard/yard_supply',
 'balanceBunker/balance_archive_locker','balanceBunker/balance_service_box',
 'vectorLab/vector_archive_safe','vectorLab/vector_cargo_crate',
 'z_10_10/post17_ammo_box','z_10_10/post17_cargo_crate','z_10_10/post17_kitchen_crate'
]);
const retiredRewardSeen=new Set();
const renamedRewardContainers=new Map([
 ['coreZone/center_cache_a',{previous:'Сейф установки',current:'Тайник установки'}],
 ['coreZone/center_cache_b',{previous:'Сейф установки',current:'Тайник установки'}]
]);
const renamedRewardSeen=new Set();
// Positions and added runtime tags from the published urban plans. All other
// properties and every gameplay ID still use the original identity baseline.
const cityLayouts=new Map([
 ['settlement','806938a689f34effcb6c95ebc9b80b888300c3558932b062b62b5bc93f4df3c3'],
 ['caravanCamp','debb4901a0bc3b2c9fd1a872bedfb8b3445dad36f503c5e1e5a16c345cbed315'],
 ['scrapTown','72cb76e7e7cd5efe65bf2190fa4d51ee97f12e5551e1f3a113b957913834d9a5'],
 ['relayStation','02d88e53b52f46ff0806c5b5244491dc580fc2c3f8a080de17bc930c4a74438e'],
 ['sluiceCity','9939a03610a30d717217fbb8c946d65b989e02b4c2d7910991be3ec603ea7f30'],
 ['secondHaven','89cd506818535ec84e2288686c582ab8d18314d50c396833578d0edcda994208']
]);
const cutawayTags=new Map([
 ['coreLabCircuit/vent_shaft',['camera-cutaway','camera-cutaway-renderer:Bulkhead']],
 ['coreZone/coreLabCircuit_door',['camera-cutaway','cutaway-oriented-bounds',
  'camera-cutaway-renderer:Headwall','camera-cutaway-renderer:Switchgear','camera-cutaway-renderer:Stairwell']]
]);
const labDoors=new Set(['coreLabCircuit/exit_to_core','coreZone/enter_coreLabCircuit']);
const removedDamTrees=new Set(['s02_w1','s31_sc2_0','s56_w1']);
const closedDamSides=new Map([['z_10_13','south'],['z_10_14','north']]);
const npcQuestChanges=new Map([
 ['relayStation/repairman',['relayCalibration']],
 ['settlement/irena_versta_belova',['klimSupplies','klimTerminal']]
]);
const nativeStvorNpcs=new Set(['auctioneer','medic','repairman','marina_velskaya']);

function publishedLoot(identity, loot) {
 // The authored territory generator rebalanced these two rewards.
 if(identity==='coreZone/middle_cache_3')return [{id:'ore',qty:22},{id:'weaponParts',qty:2}];
 if(identity==='coreZone/center_cache_a')return [{id:'stabilizerCatalyst',qty:1},{id:'electronics',qty:5},{id:'weaponParts',qty:3}];
 if(!Array.isArray(loot)||!loot.some(row=>REPLACEMENTS[row.id]))return loot;
 const merged=new Map();
 for(const {id,qty,...fields} of loot) {
  const replacement=REPLACEMENTS[id]||{id,qty:1};
  const material={...fields,id:replacement.id};
  const key=JSON.stringify(material);
  const total=(merged.get(key)?.qty||0)+qty*replacement.qty;
  merged.set(key,{...material,qty:total});
 }
 return [...merged.values()];
}

function publishedEntity(locationId, id, entity) {
 const [row]=syncAppearance({objects:[{id,entity}]}).definition.objects;
 const current=row.entity;
 if(current&&nativeStvorNpcs.has(id)&&locationId==='sluiceCity')current.scenePlaced=true;
 const quests=npcQuestChanges.get(`${locationId}/${id}`);
 if(current&&quests)current.quests=quests;
 return current;
}

function checkPublishedCityLayout(source, rows) {
 if(!cityLayouts.has(source.id))return new Set();
 const approved=new Set(), projection=[];
 for(const {payload} of source.objects) {
  const row=rows.get(payload.id);
  if(row?.urbanPlacement?.active!==true)continue;
  approved.add(row.id);
  const {x,z}=sourcePosition(row);
  projection.push([row.id,x,z,row.tags]);
  same(`${source.id}/${row.id}/urban-tags`,row.tags,[...new Set([...(payload.tags||[]),...(row.urbanPlacement.tags||[])])]);
 }
 same(`${source.id}/published-urban-layout`,createHash('sha256').update(JSON.stringify(projection)).digest('hex'),cityLayouts.get(source.id));
 return approved;
}

function isRetiredCore(source,kind,id) {
 if(source.id!=='coreZone'||!retiredCore[kind].has(id))return false;
 retiredSeen[kind].add(id);
 return true;
}
const write=process.argv.find(a=>a.startsWith('--write-baseline='));
if(write) {
 const ref=write.slice('--write-baseline='.length);assert(ref,'Specify an immutable accepted baseline ref.');
 const files=cp.execFileSync('git',['ls-tree','-r','--name-only',ref,'data/locations','data/zones/authored'],{cwd:root,encoding:'utf8'}).trim().split('\n').filter(f=>f.endsWith('.json'));
 const definitions=[];
 for(const file of files) {
   if(!fs.existsSync(path.join(root,file)))continue; // fully deleted locations are not restored by baseline generation
   const d=JSON.parse(cp.execFileSync('git',['show',ref+':'+file],{cwd:root,encoding:'utf8',maxBuffer:20e6}));
   definitions.push({file,id:d.id,flags:Object.fromEntries(flags.filter(k=>d[k]!==undefined).map(k=>[k,d[k]])),objects:(d.objects||[]).filter(protectedRow).map(o=>({payload:payload(o),position:sourcePosition(o)})),spawns:d.unitySpawns||[],transitions:(d.transitions||[]).map(t=>Object.fromEntries(['id','type','to','entryKey','radius'].filter(k=>t[k]!==undefined).map(k=>[k,t[k]])))});
 }
 fs.writeFileSync(manifestPath,JSON.stringify({schema:'roa.worldRebuildIdentities.v1',sourceRef:ref,definitions},null,2)+'\n');
}
const manifest=JSON.parse(fs.readFileSync(manifestPath));let count=0,objects=0,anchors=0;const failures=[];
function same(label,actual,expected) {try{assert.deepEqual(actual,expected);}catch{failures.push(label);}}
function samePosition(label,current,original) {if(!original)return;for(const k of ['x','z'])if(Math.abs(Number(current?.[k]??0)-Number(original[k]??0))>.002)failures.push(label+'/'+k);}
for(const source of manifest.definitions) {
 const file=path.join(root,source.file);if(!fs.existsSync(file)){failures.push(source.id+'/missing-definition');continue;}
 const current=JSON.parse(fs.readFileSync(file));same(source.id+'/id',current.id,source.id);
 // Integrated sites retain their room alias and gameplay IDs in the parent
 // sector; the dedicated zone-site checks verify the coordinate migration.
 if(current.runtimeMode==='zone-site')continue;
 count++;
 for(const [key,value] of Object.entries(source.flags)) {
   if(key==='containers')for(const container of value){
    const label=source.id+'/container/'+container.id;
    const identity=source.id+'/'+container.id;
    const actual=(current.containers||[]).find(c=>c.id===container.id);
    if(isRetiredCore(source,'containers',container.id)){same(label+'/retired',actual,undefined);continue;}
    if(retiredRewardContainers.has(identity)){
     retiredRewardSeen.add(identity);same(label+'/retired-free-loot',actual,undefined);continue;
    }
    for(const [k,v] of Object.entries(container))if(!['x','y','z','tx','tz','rotationY'].includes(k)){
     const rename=k==='name'&&renamedRewardContainers.get(identity);
     if(rename){renamedRewardSeen.add(identity);same(label+'/baseline-name',v,rename.previous);same(label+'/'+k,actual?.[k],rename.current);}
     else same(label+'/'+k,actual?.[k],k==='loot'?publishedLoot(identity,v):v);
    }
   }
   else same(source.id+'/'+key,current[key],value);
 }
 const rows=new Map((current.objects||[]).map(o=>[o.id,o]));
 const urbanRows=checkPublishedCityLayout(source,rows);
 for(const original of source.objects) {
   const id=original.payload.id, identity=source.id+'/'+id;
   const row=rows.get(id);
   if(isRetiredCore(source,'objects',id)){same(identity+'/retired',row,undefined);continue;}
   if(source.id==='z_10_13'&&removedDamTrees.has(id)) {
    same(identity+'/removed-dam-tree',row,undefined);
    same(identity+'/retained-source-model',current.surfaceSource?.removedObjects?.find(o=>o.id===id)?.model,original.payload.model);
    continue;
   }
   if(!row){failures.push(identity+'/missing');continue;}
   objects++;
   for(const [key,value] of Object.entries(original.payload)) {
    if(key==='tags'&&urbanRows.has(id))continue;
    let expected=value;
    if(key==='entity')expected=publishedEntity(source.id,id,value);
    if(key==='tags'&&cutawayTags.has(identity))expected=[...value,...cutawayTags.get(identity)];
    if(identity==='tutorialCaravanYard/yard_repair_bench') {
     if(key==='model')expected='craftStationTools';
     if(key==='interactive')expected={...value,station:'tool_bench'};
    }
    same(identity+'/'+key,row[key],expected);
   }
   if(!urbanRows.has(id))samePosition(identity+'/source',sourcePosition(row),original.position);
   if(row.nativePrefab)for(const k of ['x','y','z'])if(Math.abs(Number(row.scale?.[k]??1)-1)>.0001)failures.push(identity+'/native-scale');
 }
 for(const old of source.spawns) {
   const currentAnchor=(current.unitySpawns||[]).find(s=>s.id===old.id);if(!currentAnchor){failures.push(source.id+'/'+old.id+'/missing-spawn');continue;}
   anchors++;for(const k of ['kind','targetLocationId','radius'])same(source.id+'/'+old.id+'/'+k,currentAnchor[k],old[k]);
 }
 for(const old of source.transitions) {
   const row=(current.transitions||[]).find(t=>t.id===old.id);
   const identity=source.id+'/'+old.id, closedSide=closedDamSides.get(source.id);
   if(isRetiredCore(source,'transitions',old.id)){same(source.id+'/'+old.id+'/retired',row,undefined);continue;}
   if(closedSide&&old.id==='gate_'+closedSide) {
    same(identity+'/closed-transition',row,undefined);
    same(identity+'/closed-graph-edge',zoneGraph.zones.find(zone=>zone.id===source.id)?.edges?.[closedSide]?.open,false);
    continue;
   }
   if(!row && old.type==='location' && (current.sites||[]).some(s=>s.id===old.to)) {
     const alias=JSON.parse(fs.readFileSync(path.join(root,'data/locations',old.to+'.json')));
     same(source.id+'/'+old.id+'/integrated-alias',alias.runtimeMode,'zone-site');same(source.id+'/'+old.id+'/integrated-parent',alias.site?.zone,source.id);continue;
   }
   if(!row){failures.push(source.id+'/'+old.id+'/missing-transition');continue;}
   for(const [k,v] of Object.entries(old))same(identity+'/'+k,row[k],k==='radius'&&labDoors.has(identity)?1.5:v);
 }
}
for(const [kind,ids] of Object.entries(retiredCore))for(const id of ids)
 if(!retiredSeen[kind].has(id))failures.push('coreZone/'+kind+'/'+id+'/retired-id-not-in-baseline');
for(const id of retiredRewardContainers)if(!retiredRewardSeen.has(id))failures.push(id+'/retired-id-not-in-baseline');
for(const id of renamedRewardContainers.keys())if(!renamedRewardSeen.has(id))failures.push(id+'/renamed-id-not-in-baseline');
assert.equal(failures.length,0,'Authored gameplay identity changed:\n'+failures.slice(0,70).join('\n')+(failures.length>70?'\n... total '+failures.length:''));
console.log(JSON.stringify({status:'PASS',definitions:count,protectedObjects:objects,spawnAnchors:anchors,baseline:manifest.sourceRef}));
