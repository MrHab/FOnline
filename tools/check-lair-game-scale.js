'use strict';
// Compare actual exported geometry to the approved sculpture, not source text.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict'),sharp=require('sharp');
const {parseGlb}=require('./lib/glb');
const root=path.resolve(__dirname,'..'),contract=require('../art/models/lair-review/game-scale.json');
const names=Object.fromEntries(require('../art/models/lair-review/asset-contract.json').rework.map(s=>[s.id,s.name]));
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
function values(g,index,width){
 const a=g.json.accessors[index],v=g.json.bufferViews[a.bufferView],size={5121:1,5123:2,5125:4,5126:4}[a.componentType];assert(size&&!a.sparse);
 const data=[];for(let i=0;i<a.count;i++)for(let k=0;k<width;k++){
  const offset=(v.byteOffset||0)+(a.byteOffset||0)+i*(v.byteStride||width*size)+k*size;
  const n=a.componentType===5126?g.bin.readFloatLE(offset):a.componentType===5125?g.bin.readUInt32LE(offset):a.componentType===5123?g.bin.readUInt16LE(offset):g.bin.readUInt8(offset);
  assert(Number.isFinite(n));data.push(n);
 }return data;
}
async function main(){
 const rows=[],pieces=[];
 for(const [i,s] of contract.assets.entries()){
  const dir=path.join(root,'art/models/lairs',s.id),out=path.join(dir,'game-scale');
  const r=JSON.parse(fs.readFileSync(path.join(out,'technical-report.json'))),old=JSON.parse(fs.readFileSync(path.join(dir,'verification.json')));
  const source=path.join(dir,s.id+'-lair.glb'),file=path.join(out,s.id+'-lair.glb'),a=parseGlb(source),b=parseGlb(file);
  assert.equal(sha(source),old.deliveredSHA256,'Reviewed native model remains immutable');
  assert.equal(sha(source),r.sourceGLBSHA256);assert.equal(sha(file),r.sha256);
  assert.equal(sha(path.join(dir,s.id+'-lair.blend')),r.sourceBlendSHA256);
  assert.equal(sha(path.join(root,s.creature)),r.creatureSHA256);
  assert.equal(r.factor,s.factor);assert.equal(r.creatureScaleChanged,false);
  assert.equal(b.json.meshes.length,a.json.meshes.length);
  assert.equal((b.json.animations||[]).length,0);assert.equal((b.json.skins||[]).length,0);
  for(const n of b.json.nodes){assert.deepEqual(n.scale||[1,1,1],[1,1,1]);assert(!n.matrix);assert.deepEqual(n.translation||[0,0,0],[0,0,0]);assert.deepEqual(n.rotation||[0,0,0,1],[0,0,0,1]);if(n.mesh!==undefined){assert.equal(n.extras.authored_enlargement_factor,s.factor);assert.equal(n.extras.native_scale_preserved,false);assert.equal(n.extras.native_source_preserved,true);}}
  const min=[Infinity,Infinity,Infinity],max=[-Infinity,-Infinity,-Infinity];let count=0,error=0,triangles=0;
  for(let mi=0;mi<a.json.meshes.length;mi++){
   const ap=a.json.meshes[mi].primitives,bp=b.json.meshes[mi].primitives;assert.equal(ap.length,bp.length);
   for(let pi=0;pi<ap.length;pi++){
    const aa=ap[pi],bb=bp[pi];assert.equal(aa.material,bb.material);
    const x=values(a,aa.attributes.POSITION,3),y=values(b,bb.attributes.POSITION,3);assert.equal(x.length,y.length);count+=y.length/3;
    for(let at=0;at<x.length;at++){const e=Math.abs(y[at]-x[at]*s.factor);error=Math.max(error,e);assert(e<2e-5,`${s.id}: uniform shape mismatch ${e}`);const k=at%3;min[k]=Math.min(min[k],y[at]);max[k]=Math.max(max[k],y[at]);}
    for(const [attr,width] of [['NORMAL',3],['TEXCOORD_0',2]]){
     const v=values(a,aa.attributes[attr],width),w=values(b,bb.attributes[attr],width);assert.equal(v.length,w.length);for(let k=0;k<v.length;k++)assert(Math.abs(v[k]-w[k])<2e-5,`${s.id}: ${attr} changed`);
    }
    const xidx=values(a,aa.indices,1),yidx=values(b,bb.indices,1);assert.deepEqual(yidx,xidx,'No topology changes while resizing');triangles+=yidx.length/3;
   }
  }
  const xyz=max.map((v,k)=>v-min[k]),expected=[r.dimensionsBlenderXYZ[0],r.dimensionsBlenderXYZ[2],r.dimensionsBlenderXYZ[1]];
  xyz.forEach((v,k)=>assert(Math.abs(v-expected[k])<2e-5));
  assert(min[1]<0&&max[1]>0,'Ground plane stays at zero, not centre of model');
  assert.equal(b.json.images.length,a.json.images.length);
  assert.deepEqual(b.json.materials,a.json.materials);assert.deepEqual(b.json.textures,a.json.textures);
  for(const [imageIndex,image] of b.json.images.entries()){assert(image.bufferView!==undefined);const v=b.json.bufferViews[image.bufferView],sourceView=a.json.bufferViews[a.json.images[imageIndex].bufferView],bytes=b.bin.subarray(v.byteOffset,v.byteOffset+v.byteLength);assert(bytes.equals(a.bin.subarray(sourceView.byteOffset,sourceView.byteOffset+sourceView.byteLength)),'PBR images must remain byte-exact');const meta=await sharp(bytes).metadata();assert(meta.width>=512&&meta.height>=512);}
  const result={species:s.id,status:'pass',sha256:r.sha256,sourceSHA256:r.sourceGLBSHA256,creatureSHA256:r.creatureSHA256,factor:s.factor,dimensionsGltfXYZ:xyz,verticesChecked:count,triangles,maximumUniformScaleErrorMetres:error,topologyUnchanged:true,uvUnchanged:true,normalsUnchanged:true,pbrImagesUnchanged:true,nodeScale:[1,1,1],sourcePreserved:true,creatureUnchanged:true,clearance:'Adult comparison only; no collision or emergence acceptance.'};
  fs.writeFileSync(path.join(out,'verification.json'),JSON.stringify(result,null,2)+'\n');rows.push(result);
  const d=r.dimensionsBlenderXYZ.map(n=>n.toFixed(2)).join(' × '),c=r.nativeCreatureDimensionsBlenderXYZ.map(n=>n.toFixed(2)).join(' × ');
  fs.writeFileSync(path.join(out,'README.md'),'# '+s.id+' — игровой размер логова\n\n![Логово рядом со взрослой особью](scale-three-quarter.png)\n\nУвеличение **×'+s.factor+'** разрешено пользователем; размер запечён в геометрию.\nГабариты XYZ Blender: **'+d+' м**. Существо рядом: **'+c+' м**, исходный размер сохранён.\n\n- ['+s.id+'-lair.glb]('+s.id+'-lair.glb) — увеличенная модель; узлы имеют масштаб 1.\n- ['+s.id+'-lair.blend]('+s.id+'-lair.blend) — редактируемая сборка без студии и сравнительного существа.\n- [Вид спереди](scale-front.png), [вид сверху](scale-top.png).\n- [Измерения](technical-report.json), [проверка готовой сетки](verification.json).\n\nИсходная принятая скульптура и Rodin-исходник не изменены. Рендеры сделаны в Blender, не в игре.\nСущество стоит рядом для сравнения: это не проверка пути выхода из логова.\n**В Unity не подключено:** нужны посадка на рельеф, коллизии, LOD и точки появления охраны.\nДля Фонарника сохраняется ранее отмеченное ограничение топологии исходника.\n\nПересборка: `blender --background --threads 6 --python tools/blender/size_lair_candidates.py -- --root D:/FOnline --species '+s.id+'`.\nПроверка: `node tools/check-lair-game-scale.js`. API-кредиты не расходуются.\n');
  const installedProof=path.join(root,'art/models/lair-review/unity-integration/acceptance.json');
  if(fs.existsSync(installedProof)&&JSON.parse(fs.readFileSync(installedProof)).lairs.some(p=>p.id===s.id&&p.sha256===r.sha256&&p.status==='PASS')){
   const readme=path.join(out,'README.md');fs.writeFileSync(readme,fs.readFileSync(readme,'utf8').replace('**В Unity не подключено:** нужны посадка на рельеф, коллизии, LOD и точки появления охраны.','**Подключено в Unity:** [приёмка и кадры](../../../lair-review/unity-integration/README.md). Используются общие авторские боксы и точки выхода.'));
  }
  const label=Buffer.from('<svg width="640" height="44"><rect width="640" height="44" fill="#222"/><text x="12" y="28" font-family="Arial" font-size="18" fill="#eee">'+names[s.id]+' ×'+s.factor+' | '+d+' м</text></svg>');
  pieces.push({input:await sharp({create:{width:640,height:524,channels:3,background:'#222'}}).composite([{input:await sharp(path.join(out,'scale-three-quarter.png')).resize(640,480).png().toBuffer(),top:0,left:0},{input:label,top:480,left:0}]).png().toBuffer(),left:i%2*640,top:Math.floor(i/2)*524});
  console.log(JSON.stringify(result));
 }
 fs.writeFileSync(path.join(root,'art/models/lair-review/game-scale-verification.json'),JSON.stringify({schema:'kromka.lair-game-scale-verification.v1',status:'pass',assets:rows},null,2)+'\n');
 await sharp({create:{width:1280,height:1572,channels:3,background:'#222'}}).composite(pieces).png().toFile(path.join(root,'art/models/lair-review/game-scale-contact.png'));
}
main().catch(e=>{console.error(e);process.exitCode=1;});
