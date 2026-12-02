#!/usr/bin/env node
'use strict';
// Import only downloaded Rodin PBR outputs. No legacy model is opened by this pipeline.
const fs=require('node:fs');
const path=require('node:path');
const crypto=require('node:crypto');
const {NodeIO}=require('@gltf-transform/core');
const {ALL_EXTENSIONS}=require('@gltf-transform/extensions');
const {getBounds}=require('@gltf-transform/functions');
const root=path.resolve(__dirname,'..');
const read=p=>JSON.parse(fs.readFileSync(path.join(root,p),'utf8'));
const hash=p=>crypto.createHash('sha256').update(fs.readFileSync(path.join(root,p))).digest('hex');
function write(p,value){const dest=path.join(root,p);fs.mkdirSync(path.dirname(dest),{recursive:true});fs.writeFileSync(dest+'.codex.tmp',JSON.stringify(value,null,2)+'\n');fs.renameSync(dest+'.codex.tmp',dest);}
const sizes={spring:.24,vein:.23,node:.20,drop:.19,bloodkin:.18,shell:.22,warmer:.20,sieve:.22,thunderer:.25,husher:.21,anchor:.23,dew:.19,memory:.20};
// Rodin de-lighting produces pale albedo on several dark mineral concepts.
// Calibrate the PBR base-colour factor in linear space; retain every source texture.
const tints={spring:[.22,.25,.28,1],vein:[.38,.22,.22,1],node:[.22,.15,.29,1],
 drop:[.55,.80,.82,1],bloodkin:[.70,.58,.50,1],shell:[.70,.62,.45,1],
 warmer:[.65,.55,.45,1],sieve:[.60,.68,.33,1],thunderer:[.50,.53,.60,1],
 husher:[.045,.05,.06,1],anchor:[.40,.36,.30,1],dew:[.60,.70,.45,1],memory:[1,1,1,1]};
(async()=>{
 const presentation=read('data/artifact-presentation.json');
 const idsIndex=process.argv.indexOf('--ids');
 const selected=idsIndex<0?null:new Set((process.argv[idsIndex+1]||'').split(',').filter(Boolean));
 if(selected && (!selected.size || [...selected].some(id=>!presentation.artifacts.some(r=>r.id===id))))throw Error('Unknown or missing --ids selection');
 const rows=presentation.artifacts.filter(r=>!selected||selected.has(r.id));
 for(const row of rows){
  const source='source-assets/artifacts-rodin/raw/'+row.id+'.glb';
  if(!fs.existsSync(path.join(root,source)))throw Error(row.id+': download the Rodin PBR output before importing the complete set');
 }
 const io=new NodeIO().registerExtensions(ALL_EXTENSIONS);
 const files=selected?read(presentation.modelManifest).files.filter(f=>!selected.has(f.typeId)):[];
 for(const row of rows){
  const source='source-assets/artifacts-rodin/raw/'+row.id+'.glb';
  const job=read('source-assets/artifacts-rodin/'+row.id+'.json');
  const doc=await io.read(path.join(root,source)),scene=doc.getRoot().getDefaultScene()||doc.getRoot().listScenes()[0];
  if(!scene||!doc.getRoot().listMeshes().length)throw Error(row.id+': empty Rodin output');
  const rawBounds=getBounds(scene),extent=Math.max(...rawBounds.max.map((v,i)=>v-rawBounds.min[i]));
  for(const material of doc.getRoot().listMaterials()){
   const original=material.getBaseColorFactor();
   material.setBaseColorFactor(original.map((v,i)=>v*tints[row.id][i]));
  }
  const scale=sizes[row.id]/extent;
  const holder=doc.createNode('item_'+row.itemId).setScale([scale,scale,scale])
   .setTranslation([-(rawBounds.min[0]+rawBounds.max[0])*.5*scale,-rawBounds.min[1]*scale,-(rawBounds.min[2]+rawBounds.max[2])*.5*scale])
   .setExtras({realm_item_id:row.itemId,geometry_origin:'hyper3d-rodin-gen-2.5',legacy_geometry_imported:false,
    rodin_generation_id:job.generationId,reference_sha256:hash(row.reference),rodin_input_sha256:hash(job.reference),
    source_sha256:hash(source),physical_size_meters:sizes[row.id],physical_size_user_authorized:true});
  for(const node of [...scene.listChildren()]){scene.removeChild(node);holder.addChild(node);}
  scene.addChild(holder);
  const output='public/assets/models/items/artifacts-rodin/item_'+row.itemId+'.glb';
  fs.mkdirSync(path.dirname(path.join(root,output)),{recursive:true});await io.write(path.join(root,output),doc);
  let triangles=0;for(const mesh of doc.getRoot().listMeshes())for(const p of mesh.listPrimitives())triangles+=(p.getIndices()?.getCount()||p.getAttribute('POSITION').getCount())/3;
  const nativeBounds=getBounds(scene);
  Object.assign(row,{model:output,modelSha256:hash(output),referenceSha256:hash(row.reference),
   sourceModelGenerator:'tools/import-rodin-artifacts.js',blend:'source-assets/artifacts-rodin/blend/'+row.id+'.blend',
   sourceModel:source,sourceModelSha256:hash(source),rodinGenerationId:job.generationId,
   rodinResultUrl:'https://hyper3d.ai/workspace/rodin/'+job.generationId,rodinInput:job.reference,
   rodinInputSha256:hash(job.reference),physicalSizeMeters:sizes[row.id],materialTintLinear:tints[row.id]});
  files.push({id:row.itemId,typeId:row.id,file:output.replace(/^public/,''),sha256:row.modelSha256,
   bytes:fs.statSync(path.join(root,output)).size,triangles,reference:row.reference,referenceSha256:row.referenceSha256,
   geometryOrigin:'hyper3d-rodin-gen-2.5',legacyGeometryImported:false,generationId:job.generationId,
   sourceModel:source,sourceModelSha256:row.sourceModelSha256,sourceBlend:row.blend,
   generator:row.sourceModelGenerator,materials:doc.getRoot().listMaterials().length,
   nativeBounds,rawBounds,physicalSizeMeters:sizes[row.id],unitConversionScale:scale});
  console.log(row.id+': '+triangles+' triangles; '+Math.round(sizes[row.id]*100)+' cm; Rodin '+job.generationId);
 }
 files.sort((a,b)=>presentation.artifacts.findIndex(r=>r.id===a.typeId)-presentation.artifacts.findIndex(r=>r.id===b.typeId));
 const version='rodin-1-'+crypto.createHash('sha256').update(files.map(f=>f.sha256).join('')).digest('hex').slice(0,8);
 write('public/assets/models/items/artifacts-rodin/manifest.json',{schema:'realm.rodin-artifacts.v1',version,
  provider:'Hyper3D Rodin Gen-2.5',generator:'tools/import-rodin-artifacts.js',
  physicalSizePolicy:'User-authorized one-time proportional conversion to 15–25 cm; raw Rodin outputs preserved.',files});
 Object.assign(presentation,{version:3,modelCatalogVersion:version,modelManifest:'public/assets/models/items/artifacts-rodin/manifest.json',
  referenceMethod:'Original imagegen references, isolated hero inputs; 13 new Hyper3D Rodin Gen-2.5 PBR models. No legacy GLB inputs. User-authorized physical size 15–25 cm.'});
 write('data/artifact-presentation.json',presentation);
})().catch(e=>{console.error(e);process.exitCode=1;});
