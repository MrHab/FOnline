'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {cityDefinition}=require('./lib/zone-walk');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/stvor-city-dressing';
const read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\uFEFF/,''));
const before=read(work+'/before-semantic/data/locations/sluiceCity.json'),city=read(root+'/data/locations/sluiceCity.json');
const plan=read(root+'/data/kromka/stvor-city-dressing.json'),infra=read(root+'/data/kromka/stvor-infrastructure-layout.json');
const saved=read(work+'/saved.json'),repair=read(work+'/semantic-infrastructure.json');
const previous=new Map(before.objects.map(r=>[r.id,r])),current=new Map(city.objects.map(r=>[r.id,r]));
const removed=['stvor_dress_household_washer','stvor_dress_household_sink','stvor_dress_clinic_supply_table','stvor_dress_clinic_medical_box_a','stvor_dress_clinic_medical_box_b','stvor_dress_clinic_chair','stvor_dress_clinic_notice','stvor_dress_shift_rota','city_detail_fuel_valve'];
const changed=new Set(['stvor_infra_powerhouse','stvor_infra_transformer','stvor_infra_electrical_service',...infra.artifacts.filter(a=>a.kind==='lamp').map(a=>a.id)]);
for(const [id,row]of previous){if(removed.includes(id)){assert.ok(!current.has(id),id+' survived removal');continue;}
 assert.ok(current.has(id),'unrelated object removed: '+id);
 if(!id.startsWith('stvor_dress_')&&!changed.has(id))assert.deepEqual(current.get(id),row,'unrelated authored object changed: '+id);
}
const top=c=>Object.fromEntries(Object.entries(c).filter(([k])=>k!=='objects'));
assert.deepEqual(top(city),top(before),'city connections/services/contracts changed');
assert.equal(city.objects.filter(r=>/^plot_\d+_ground$/.test(r.id)).length,32);
for(const id of ['stvor_dress_water_staff_cooler','stvor_dress_clinic_water']){
 const item=saved.items.find(i=>i.id===id),spec=plan.groups.flatMap(g=>g.items).find(i=>i.id===id);
 assert.equal(item.support.walkFloorOnly,true);assert.equal(spec.supportSurface,'walk-floor');
 assert.ok(item.support.maximumBearingGap<=.003);assert.ok(item.support.actualBearingPointCount>=3);
 assert.equal(item.support.supportId,id.includes('clinic')?'stvor_clinic':'stvor_townhall');
}
assert.equal(repair.status,'PASS_SAVED_REOPENED');assert.ok(repair.transformerFloorError<=.003);assert.equal(repair.transformerInsideRoom,true);assert.equal(repair.terrainUnchanged,true);
assert.equal(repair.lamps.length,25);assert.ok(repair.lamps.every(l=>l.targetDot>.999&&l.polePositionUnchanged));
for(const a of infra.artifacts.filter(a=>a.kind==='lamp'))assert.ok(Math.abs(current.get(a.id).rotation.y-a.yaw*Math.PI/180)<.001);
const constructed=new Map(cityDefinition('sluiceCity').objects.map(r=>[r.id,r]));
for(const id of changed){for(const field of ['position','rotation','collision','collisionParts'])assert.deepEqual(constructed.get(id)[field],current.get(id)[field],id+': constructor changed '+field);}
const appearance=read(root+'/data/kromka/city-appearance-layouts/sluiceCity.json');assert.ok(!appearance.additions.some(r=>r.id==='city_detail_fuel_valve'));
console.log('Stvor functional placement PASS: exact retirement set; indoor supported coolers and transformer; 27 authored lamp bearings; 32 plots and unrelated city contracts preserved; authoritative constructor parity.');
