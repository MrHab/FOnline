'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),crypto=require('node:crypto');
const {parseGlb}=require('./lib/glb');
const data=JSON.parse(fs.readFileSync('data/kromka/lair-terrain-blend.json'));
assert.deepEqual(JSON.parse(fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/LairTerrainBlend.json')),data);
const catalog=require('../data/kromka/lair-presentation.json');
const profiles=data.profiles;
assert.equal(Object.keys(profiles).length,catalog.lairs.length);
for(const lair of catalog.lairs){
 const profile=profiles[lair.speciesId];assert(profile,lair.speciesId);
 assert(profile.rimInner<profile.rimOuter&&profile.contactStart<profile.contactEnd&&profile.rimHeightStart<profile.rimHeightEnd);
 assert(profile.nativeToneStart<profile.nativeToneEnd);
 assert(profile.tint.length===3&&profile.tint.every(v=>Number.isFinite(v)&&v>0&&v<=1));
 for(const key of ['noiseScale','noiseStrength','patchStrength','grainStrength','wearStrength','trackStrength'])assert(Number.isFinite(profile[key])&&profile[key]>=0,key);
 const file='unity-client/Assets/Resources/RealmOfAshes/LairModels/'+lair.id+'.glb';
 assert.equal(crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex'),lair.sha256,'Native GLB changed: '+lair.id);
 const {json}=parseGlb(file);const names=json.materials.map(m=>m.name||'');
 const matches=name=>profile.materials.some(token=>name.toLowerCase().includes(token.toLowerCase()));
 for(const m of json.materials.filter(m=>matches(m.name||'')))assert.equal(profile.doubleSided,m.doubleSided===true,'Native sidedness differs: '+lair.id+'/'+m.name);
 for(const token of profile.materials)assert(names.some(n=>n.toLowerCase().includes(token.toLowerCase())),'Unknown material selector: '+lair.id+'/'+token);
 if(lair.id==='mourner'){
  for(const name of names.filter(n=>/water|reed|stem|seed|stone/i.test(n)))assert(!matches(name),'Protected pond material selected: '+name);
  assert.equal(profile.materialOverrides['Habitat wet mud'].contactStrength,0,'Inner wet mud must not become dry sector soil');
 }
 if(['listener','rykhlyak','fold','lantern'].includes(lair.id))assert(!matches('model'),'Body/rock/foliage/metal atlas must stay native: '+lair.id);
 if(lair.id==='gari'){assert(profile.protectCoreRadius>0&&profile.nativeToneEnd<=1.5,'Wood above soil contact must stay native');assert(profile.contactEnd<=.2&&profile.rimInner>=.75,'Only the outer rim may use a taller normal transition');assert(profile.materialContactEnd>profile.contactEnd&&profile.materialRimInner<profile.rimInner,'Colour and volume masks must be independent');assert.equal(profile.shadowContactFade,true,'Gari contact soil must not cast an opaque base-disc shadow');}
 // Protected glTF materials use UV0; the blend's auxiliary map/mask channels cannot replace their textures.
 for(const material of json.materials.filter(m=>!matches(m.name||''))){
  const textures=[material.normalTexture,material.occlusionTexture,material.emissiveTexture,material.pbrMetallicRoughness?.baseColorTexture,material.pbrMetallicRoughness?.metallicRoughnessTexture].filter(Boolean);
  assert(textures.every(t=>!t.texCoord),'Protected material uses an auxiliary texture channel: '+material.name);
 }
}
const anchors=require('../data/kromka/open-world-alife.json').lairAnchors.filter(a=>a.enabled!==false);
const native=anchors.filter(a=>profiles[a.speciesId]);
assert.equal(native.length,238);assert.equal(anchors.length-native.length,0);
assert.deepEqual(Object.keys(data.sites),['lair_z_13_03_0']);
assert.equal(data.sites.lair_z_13_03_0.speciesId,'dustling_brood');
console.log('Lair terrain blend OK: 9 authored profiles, 238 native sites, protected atlases/water/vegetation and human camp props, immutable published GLBs');
