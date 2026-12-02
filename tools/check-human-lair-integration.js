'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const {parseGlb,readAccessor}=require('./lib/glb');
const contract=require('../art/models/lair-review/human-game-scale.json');
const catalog=require('../data/kromka/lair-presentation.json');
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const indices=(g,index)=>{
 const a=g.json.accessors[index],v=g.json.bufferViews[a.bufferView];
 const size={5121:1,5123:2,5125:4}[a.componentType];assert(size&&!a.sparse);
 return Array.from({length:a.count},(_,i)=>g.bin.readUIntLE((v.byteOffset||0)+(a.byteOffset||0)+i*(v.byteStride||size),size));
};
const floats=(g,index,width)=>{
 const a=g.json.accessors[index],v=g.json.bufferViews[a.bufferView];assert.equal(a.componentType,5126);
 return Array.from({length:a.count},(_,i)=>Array.from({length:width},(_,k)=>g.bin.readFloatLE((v.byteOffset||0)+(a.byteOffset||0)+i*(v.byteStride||width*4)+k*4)));
};
const rows=[];
for(const spec of contract.assets){
 const dir='art/models/lairs/'+spec.id,report=JSON.parse(fs.readFileSync(dir+'/game-scale/technical-report.json'));
 const source=dir+'/'+spec.id+'-lair.glb',file=dir+'/game-scale/'+spec.id+'-lair.glb';
 const old=JSON.parse(fs.readFileSync(dir+'/verification.json'));
 assert.equal(sha(source),old.deliveredSHA256);assert.equal(sha(source),report.sourceGLBSHA256);
 assert.equal(sha(dir+'/'+spec.id+'-lair.blend'),report.sourceBlendSHA256);
 assert.equal(sha(spec.creature),report.creatureSHA256);assert.equal(report.creatureScaleChanged,false);
 assert.equal(sha(file),report.sha256);assert.equal(report.factor,spec.factor);
 const published=catalog.lairs.find(l=>l.id===spec.id);assert(published);assert.equal(published.sha256,sha(file));
 assert.equal(sha('unity-client/Assets/Resources/'+published.resource+'.glb'),sha(file));
 const a=parseGlb(source),b=parseGlb(file);assert.equal(a.json.meshes.length,b.json.meshes.length);
 for(const node of b.json.nodes){assert.deepEqual(node.scale||[1,1,1],[1,1,1]);assert(!node.matrix);}
 for(const [i,original] of a.json.materials.entries())assert.deepEqual(b.json.materials[i],original,'Native prop material unchanged');
 for(const material of b.json.materials.slice(a.json.materials.length)){
  const copy={...material,name:a.json.materials[0].name};assert.deepEqual(copy,a.json.materials[0],'Soil shares the exact native PBR atlas');
 }
 assert.equal(a.json.images.length,b.json.images.length);
 for(let i=0;i<a.json.images.length;i++){
  const x=a.json.bufferViews[a.json.images[i].bufferView],y=b.json.bufferViews[b.json.images[i].bufferView];
  assert(a.bin.subarray(x.byteOffset,x.byteOffset+x.byteLength).equals(b.bin.subarray(y.byteOffset,y.byteOffset+y.byteLength)),'Embedded image unchanged');
 }
 let triangles=0,soilTriangles=0,maxError=0;
 for(let mi=0;mi<a.json.meshes.length;mi++){
  const ap=a.json.meshes[mi].primitives;assert.equal(ap.length,1);
  const before=indices(a,ap[0].indices),faces=[];
  for(const p of b.json.meshes[mi].primitives){
   for(const [key,width] of [['POSITION',3],['NORMAL',3],['TEXCOORD_0',2]]){
    const x=floats(a,ap[0].attributes[key],width),y=floats(b,p.attributes[key],width);assert.equal(x.length,y.length);
    for(let i=0;i<x.length;i++)for(let axis=0;axis<width;axis++){
     const error=Math.abs(x[i][axis]*(key==='POSITION'?spec.factor:1)-y[i][axis]);maxError=Math.max(maxError,error);assert(error<2e-5,key+' preserved');
    }
   }
   const ids=indices(b,p.indices);triangles+=ids.length/3;
   for(let i=0;i<ids.length;i+=3)faces.push(ids.slice(i,i+3).join(','));
   if(b.json.materials[p.material].name==='Human camp earth contact'){
    soilTriangles+=ids.length/3;const v=readAccessor(b,p.attributes.POSITION),n=readAccessor(b,p.attributes.NORMAL);
    for(let i=0;i<ids.length;i+=3){const f=ids.slice(i,i+3),high=Math.max(...f.map(k=>v[k][1])),up=f.reduce((s,k)=>s+n[k][1],0)/3;assert(high<=spec.earthContact.edgeHeight+1e-6||(high<=spec.earthContact.flatHeight+1e-6&&up>=.68-1e-6),'Raised props must not become soil');}
   }
  }
  const expected=[];for(let i=0;i<before.length;i+=3)expected.push(before.slice(i,i+3).join(','));
  assert.deepEqual(faces.sort(),expected.sort(),'No triangle added/removed/reversed by material partition');
 }
 assert(soilTriangles>100&&soilTriangles<triangles*.8);assert.equal(soilTriangles,report.earthContact.earthTriangles);
 const row={id:spec.id,status:'PASS',sha256:sha(file),factor:spec.factor,triangles,soilTriangles,maxError,sourcePreserved:true,pbrUnchanged:true,topologyUnchanged:true,propsProtected:true};
 rows.push(row);console.log('PASS human lair '+JSON.stringify(row));
}
fs.mkdirSync('art/models/lair-review/human-unity',{recursive:true});
fs.writeFileSync('art/models/lair-review/human-unity/assets.json',JSON.stringify({status:'PASS',scope:'Binary source/authoring/publication; Unity terrain and passage are checked separately',rows},null,2)+'\n');
