#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const sharp = require('sharp');
const { NodeIO } = require('@gltf-transform/core');
const { ALL_EXTENSIONS } = require('@gltf-transform/extensions');
const { getBounds } = require('@gltf-transform/functions');
const { normalizeItemCatalog, publicItemCatalog } = require('../src/server/kromka-items');
const root = path.resolve(__dirname,'..');
const read = p=>JSON.parse(fs.readFileSync(path.join(root,p),'utf8'));
const hash = p=>crypto.createHash('sha256').update(fs.readFileSync(path.join(root,p))).digest('hex');
(async()=>{
  const source = read('data/artifact-presentation.json');
  const built = read('docs/art/artifacts/catalog.json');
  const types = read('data/artifacts.json').types;
  const items = publicItemCatalog(normalizeItemCatalog(read('data/kromka/items.json'))).items;
  const oldHashes = new Set(read('public/assets/models/items/kromka/manifest.json').files.map(r=>r.sha256));
  const io = new NodeIO().registerExtensions(ALL_EXTENSIONS);
  assert.deepEqual(source.artifacts.map(r=>r.id).sort(),types.map(t=>t.id).sort());
  const icons = new Set(), references = new Set();
  for(const row of source.artifacts){
    const type = types.find(t=>t.id===row.id);
    const actual = built.artifacts.find(t=>t.id===row.id);
    const item = items.find(t=>t.id===row.itemId);
    assert.equal(row.itemId,type.itemId);
    assert.equal(item.description,row.description, row.id+': description survives authoritative normalization');
    assert(row.description.length>60 && row.description.length<=240);
    assert.equal(actual.description,row.description,row.id+': stale authored description');
    assert(!oldHashes.has(row.modelSha256),row.id+': legacy model reused');
    assert.equal(hash(row.model),row.modelSha256,row.id+': rendered model mismatch');
    assert.equal(hash(row.reference),actual.referenceSha256);
    assert.equal(hash(row.icon),actual.iconSha256);
    assert(!icons.has(hash(row.icon)),row.id+': icon repeats another artifact');icons.add(hash(row.icon));
    assert(!references.has(hash(row.reference)),row.id+': reference repeats another artifact');references.add(hash(row.reference));
    const render = read(path.posix.join(path.posix.dirname(row.reference),'render.json'));
    assert(render.authoredTransformsUnchanged);
    assert.equal(render.modelSha256,row.modelSha256);
    assert.equal(hash(row.modelReference),actual.modelReferenceSha256);
    for(const view of [row.reference,row.modelReference,...row.views]){
      const info = await sharp(path.join(root,view)).metadata();assert(info.width>=512 && info.height>=512,row.id+': reference resolution');
    }
    const icon = await sharp(path.join(root,row.icon)).ensureAlpha().raw().toBuffer({resolveWithObject:true});
    assert.equal(icon.info.width,256);assert.equal(icon.info.height,256);
    let covered=0,transparent=0,edge=0;
    for(let i=3;i<icon.data.length;i+=4){const a=icon.data[i];covered+=a>16;transparent+=a===0;edge+=a>0&&a<255;}
    assert(covered>256*256*.04 && covered<256*256*.8,row.id+': empty or clipped icon');
    assert(transparent>256*256*.15 && edge>0,row.id+': transparent antialiased cutout required');
    const doc = await io.read(path.join(root,row.model));
    const identity = doc.getRoot().listNodes().find(n=>n.getName()==='item_'+row.itemId);
    assert(identity && identity.getExtras().realm_item_id===row.itemId,row.id+': model root identity');
    assert.equal(identity.getExtras().geometry_origin,'hyper3d-rodin-gen-2.5');
    assert.equal(identity.getExtras().legacy_geometry_imported,false);
    assert.equal(identity.getExtras().reference_sha256,hash(row.reference));
    assert.equal(identity.getExtras().rodin_generation_id,row.rodinGenerationId);
    assert.equal(identity.getExtras().source_sha256,hash(row.sourceModel));
    assert.equal(hash(row.rodinInput),row.rodinInputSha256);
    assert.equal(hash(row.sourceModel),row.sourceModelSha256);
    assert.equal(identity.getExtras().physical_size_user_authorized,true);
    // Compare actual Rodin mesh/texture bytes, not just metadata. Import changes only
    // an enclosing node for the explicitly authorized metre conversion and origin.
    const raw = await io.read(path.join(root,row.sourceModel));
    const digest = b=>crypto.createHash('sha256').update(b).digest('hex');
    const geometry = d=>d.getRoot().listMeshes().flatMap(m=>m.listPrimitives()).map(p=>({
      indices:digest(p.getIndices().getArray()),
      attributes:p.listSemantics().sort().map(s=>[s,digest(p.getAttribute(s).getArray())])
    }));
    assert.deepEqual(geometry(doc),geometry(raw),row.id+': source Rodin geometry changed');
    assert.deepEqual(doc.getRoot().listTextures().map(t=>digest(t.getImage())),raw.getRoot().listTextures().map(t=>digest(t.getImage())),row.id+': source Rodin textures changed');
    assert.equal(row.materialTintLinear.length,4);
    for(let i=0;i<doc.getRoot().listMaterials().length;i++){
      const material=doc.getRoot().listMaterials()[i],original=raw.getRoot().listMaterials()[i];
      assert.deepEqual(material.getBaseColorFactor(),original.getBaseColorFactor().map((v,c)=>v*row.materialTintLinear[c]));
      assert.equal(material.getMetallicFactor(),original.getMetallicFactor());
      assert.equal(material.getRoughnessFactor(),original.getRoughnessFactor());
    }
    const bounds=getBounds(doc.getRoot().getDefaultScene());
    const extent=Math.max(...bounds.max.map((v,i)=>v-bounds.min[i]));
    assert(Math.abs(extent-row.physicalSizeMeters)<1e-6 && extent>=.15 && extent<=.251,row.id+': incorrect physical dimensions');
    assert(doc.getRoot().listTextures().length>=3,row.id+': embedded PBR textures required');
    let triangles=0;for(const mesh of doc.getRoot().listMeshes())for(const primitive of mesh.listPrimitives())triangles+=(primitive.getIndices()?.getCount()||primitive.getAttribute('POSITION').getCount())/3;
    assert.equal(triangles,actual.triangles);assert(triangles>10 && triangles<20000);
  }
  console.log('Artifact presentation PASS: 13 Rodin models, exact source mesh/texture preservation, authorized 15–25 cm size, unique RGBA icons, reference provenance and server descriptions.');
})().catch(e=>{console.error(e);process.exitCode=1;});
