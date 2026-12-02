'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { createHash } = require('node:crypto');
const { sceneDocuments, fieldReader, readPlacedObjectMarkers, readMarkerColliders } = require('../kromka-scene-markers');
const { segmentDistance } = require('../../src/server/sector-surface');
const { rectangle } = require('./sector-visual-clearance');
const { presentationRoads, points } = require('./road-cleanup-layout');
const { sampler } = require('./saved-road-ground');

const root = path.resolve(__dirname, '../..');
const unity = path.join(root, 'unity-client');
const assets = path.join(unity, 'Assets');
const digest = value => createHash('sha256').update(value).digest('hex');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const guidOf = ref => ref?.match(/guid: ([0-9a-f]{32})/)?.[1];
const idOf = ref => ref?.match(/fileID: (-?\d+)/)?.[1];
const referencedAssets = new Map();

function asset(guid) {
  assert(/^[a-f0-9]{32}$/.test(guid), 'Missing saved Unity asset GUID');
  if (!referencedAssets.has(guid)) {
    let found;
    try { found=execFileSync('rg',['-l','^guid: '+guid+'$',assets,'-g','*.meta'],{encoding:'utf8',windowsHide:true}).trim().split(/\r?\n/); }
    catch(error) {
      if (error.code!=='ENOENT') throw error;
      const marker=new RegExp('^guid: '+guid+'\\r?$','m');
      found=fs.readdirSync(assets,{recursive:true,withFileTypes:true}).filter(entry=>entry.isFile()&&entry.name.endsWith('.meta'))
        .map(entry=>path.join(entry.parentPath,entry.name)).filter(file=>marker.test(fs.readFileSync(file,'utf8')));
    }
    assert.equal(found.length, 1, 'Ambiguous saved Unity asset GUID ' + guid);
    referencedAssets.set(guid, found[0].slice(0, -5));
  }
  return referencedAssets.get(guid);
}
function document(file, classId, id) {
  const content = fs.readFileSync(file, 'utf8');
  const start = content.search(new RegExp('^--- !u!' + classId + ' &' + id + '\\r?$', 'm'));
  assert(start >= 0, 'Unknown saved asset entry ' + file + ' / ' + id);
  const next = content.indexOf('\n--- !u!', start + 1);
  return content.slice(start, next < 0 ? undefined : next);
}
async function packet(materialRef, quality) {
  const material = asset(guidOf(materialRef));
  const body = document(material, 21, idOf(materialRef));
  const base = body.match(/    - _BaseMap:\s+.*\r?\n\s+m_Scale: (.*)\r?\n\s+m_Offset: (.*)/);
  assert.equal(base?.[1], '{x: 1, y: 1}', 'Unrecognized road mask UV scale ' + material);
  assert.equal(base?.[2], '{x: 0, y: 0}', 'Unrecognized road mask UV offset ' + material);
  const ref = body.match(/    - _SurfaceMask:\s+m_Texture: (.*)/)?.[1];
  const texture = guidOf(ref) ? asset(guidOf(ref)) : material;
  if (path.extname(texture).toLowerCase()==='.png') {
    const raw=fs.readFileSync(texture);
    const {data:bytes,info:{width,height,channels}}=await require('sharp')(raw).flip().ensureAlpha().raw()
      .toBuffer({resolveWithObject:true});
    assert(width>1&&height>1&&channels===4,'Incomplete saved PNG road mask '+texture);
    return {quality,texture:path.relative(root,texture),textureSHA256:digest(raw),width,height,bytes};
  }
  const data = document(texture, 28, idOf(ref));
  const width = Number(data.match(/^  m_Width: (\d+)/m)?.[1]), height = Number(data.match(/^  m_Height: (\d+)/m)?.[1]);
  assert.match(data, /^  m_TextureFormat: 4\r?$/m, 'Expected saved RGBA32 road mask ' + texture);
  const bytes = Buffer.from(data.match(/^  _typelessdata: ([a-f0-9]+)/m)?.[1], 'hex');
  assert(width > 1 && height > 1 && bytes.length >= width * height * 4, 'Incomplete saved road mask ' + texture);
  return { quality, texture: path.relative(root, texture), textureSHA256: digest(data), width, height, bytes };
}
async function savedPaint(scene, location) {
  if (location === 'settlement') {
    const binding = scene.find(doc => doc.text.includes('guid: d92a7c686c7149f29050faae2eda2f16'));
    const props = fieldReader(binding.text);
    assert.equal(props('_uvMirrorX'), '0');
    assert.equal(props('_uvMirrorZ'), '0');
    return Promise.all(['desktop','mobile'].map(quality => packet(props('_' + quality), quality)));
  }
  const owner = scene.find(doc => /^  _groundRenderer: /m.test(doc.text));
  const id = idOf(fieldReader(owner.text)('_groundRenderer'));
  const ground = scene.find(doc => doc.classId === 23 && doc.fileId === id);
  return [await packet(ground.text.match(/^  m_Materials:\r?\n  - (.*)/m)?.[1], 'shared')];
}

function pixels(mask, profile, rect, visit) {
  const dx = profile.width / (mask.width - 1), dz = profile.depth / (mask.height - 1);
  const x = value => Math.round((value + profile.width / 2) / dx);
  const z = value => Math.round((value + profile.depth / 2) / dz);
  for (let iz = Math.max(0, z(rect.minZ)); iz <= Math.min(mask.height - 1, z(rect.maxZ)); iz++) {
    for (let ix = Math.max(0, x(rect.minX)); ix <= Math.min(mask.width - 1, x(rect.maxX)); ix++) {
      const key = iz * mask.width + ix, red = mask.bytes[key * 4];
      if (red) visit(key, red, (ix - .5) * dx - profile.width / 2, (iz - .5) * dz - profile.depth / 2, dx, dz);
    }
  }
}
function clip(poly, axis, line, greater) {
  if (!poly.length) return poly;
  const inside = point => greater ? point[axis] >= line : point[axis] <= line;
  const result = [];
  let a = poly.at(-1), before = inside(a);
  for (const b of poly) {
    const after = inside(b);
    if (before !== after) {
      const t = (line - a[axis]) / (b[axis] - a[axis]);
      result.push(a.map((value, i) => value + t * (b[i] - value)));
    }
    if (after) result.push(b);
    a = b; before = after;
  }
  return result;
}
function area(poly) {
  let sum = 0;
  for (let i = 0; i < poly.length; i++) {
    const a=poly[i], b=poly[(i+1)%poly.length];
    sum += a[0]*b[2]-b[0]*a[2];
  }
  return Math.abs(sum) / 2;
}
function hull(points) {
  const xy=points.map(v=>[v[0],0,v[2]]).sort((a,b)=>a[0]-b[0]||a[2]-b[2]);
  const unique=xy.filter((v,i)=>!i||v[0]!==xy[i-1][0]||v[2]!==xy[i-1][2]);
  const cross=(a,b,c)=>(b[0]-a[0])*(c[2]-a[2])-(b[2]-a[2])*(c[0]-a[0]);
  function half(list) {
    const chain=[];
    for (const point of list) {
      while (chain.length>1&&cross(chain.at(-2),chain.at(-1),point)<=0) chain.pop();
      chain.push(point);
    }
    return chain.slice(0,-1);
  }
  return half(unique).concat(half(unique.slice().reverse()));
}
function maskedPolygon(poly,profile,mask,visit) {
  if (poly.length<3) return;
  const xs=poly.map(v=>v[0]),zs=poly.map(v=>v[2]);
  const rect={minX:Math.min(...xs),maxX:Math.max(...xs),minZ:Math.min(...zs),maxZ:Math.max(...zs)};
  pixels(mask,profile,rect,(key,red,x,z,dx,dz)=>{
    const clipped=clip(clip(clip(clip(poly,0,x,true),0,x+dx,false),2,z,true),2,z+dz,false);
    if (area(clipped)>1e-10) visit(key,red,clipped);
  });
}
function footprintContact(pose, profile, mask, ground) {
  const pixelsHit = new Map();
  const groundCore = new Set();
  for (const renderer of pose.renderers) {
    assert.equal(renderer.indices.length % 3, 0, 'Native render indices are incomplete');
    for (let index = 0; index < renderer.indices.length; index += 3) {
      const triangle = renderer.indices.slice(index, index + 3).map(id => renderer.vertices[id]);
      maskedPolygon(triangle,profile,mask,(key,red,polygon)=>{
        pixelsHit.set(key, red);
        if (red>=128) {
          const center=[0,1,2].map(axis=>polygon.reduce((sum,v)=>sum+v[axis],0)/polygon.length);
          const soil=ground.height(center[0],center[2]);
          assert(Number.isFinite(soil),'Projected road footprint lacks saved ground '+pose.id);
          if (Math.abs(center[1]-soil)<=.35) groundCore.add(key);
        }
      });
    }
  }
  const colliderHit=new Map();
  for (const shape of pose.colliders) {
    assert.equal(shape.kind,'box','Native painted footprint requires exact recorded collider shape '+pose.id);
    maskedPolygon(hull(shape.corners),profile,mask,(key,red)=>colliderHit.set(key,red));
  }
  return { pixels:pixelsHit.size,peakRed:Math.max(0,...pixelsHit.values()),groundCorePixels:groundCore.size,
    colliderPixels:colliderHit.size,colliderPeakRed:Math.max(0,...colliderHit.values()) };
}
function supportGap(pose,ground) {
  const supports=pose.colliders.filter(shape=>shape.kind==='box').flatMap(shape=>{
    const corners=[0,1,4,5].map(i=>shape.corners[i]);
    const middle=(a,b)=>a.map((v,i)=>(v+b[i])/2);
    return [...corners,middle(corners[0],corners[1]),middle(corners[0],corners[2]),middle(corners[1],corners[3]),
      middle(corners[2],corners[3]),middle(corners[0],corners[3])];
  });
  if (!supports.length) for (const renderer of pose.renderers) {
    const floor=Math.min(...renderer.vertices.map(v=>v[1]));
    supports.push(...renderer.vertices.filter(v=>v[1]<=floor+.05));
  }
  const gaps=supports.map(([x,y,z])=>{
    const soil=ground.height(x,z);
    assert(Number.isFinite(soil),'Native prop lacks saved bearing '+pose.id);
    return y-soil;
  });
  return {samples:gaps.length,maximumAir:gaps.length?Math.max(...gaps):null,maximumEmbed:gaps.length?-Math.min(...gaps):null};
}
function colliderRadius(shape) {
  if (shape.kind === 'box') return Math.max(...shape.corners.map(v => Math.hypot(v[0]-shape.center[0],v[2]-shape.center[2])));
  const radius = shape.radius * Math.max(...shape.scale);
  if (shape.kind === 'sphere') return radius;
  assert.equal(shape.kind, 'capsule', 'Unknown saved moving obstruction');
  const axis = shape.direction, extension = Math.max(0,shape.height*shape.scale[axis]/2-radius);
  return radius + extension * Math.hypot(shape.axes[axis][0],shape.axes[axis][2]);
}
function heightBand(shape, groundOffset) {
  if (shape.kind==='box') {
    const levels=shape.corners.map(v=>v[1]+groundOffset);
    return [Math.min(...levels),Math.max(...levels)];
  }
  const radius=shape.radius*Math.max(...shape.scale);
  const extension=shape.kind==='capsule'
    ? Math.max(0,shape.height*shape.scale[shape.direction]/2-radius)*Math.abs(shape.axes[shape.direction][1]) : 0;
  return [shape.center[1]+groundOffset-radius-extension,shape.center[1]+groundOffset+radius+extension];
}
function railHeightSegment(a,b,bottom,top) {
  // Match the native movement probe's 1.8 m standing body.
  const minimum=bottom-1.8,maximum=top;
  if (Math.max(a.h,b.h)<minimum||Math.min(a.h,b.h)>maximum) return null;
  const delta=b.h-a.h;
  if (Math.abs(delta)<1e-10) return [a,b];
  const ends=[(minimum-a.h)/delta,(maximum-a.h)/delta].sort((x,y)=>x-y);
  return [Math.max(0,ends[0]),Math.min(1,ends[1])].map(t=>({x:a.x+(b.x-a.x)*t,z:a.z+(b.z-a.z)*t}));
}
function capsuleClearance(colliders, roads, rails, groundOffset) {
  let minimum = Infinity;
  for (const shape of colliders) {
    const radius = colliderRadius(shape);
    for (const route of roads) for (let i=1;i<route.length;i++)
      minimum = Math.min(minimum,segmentDistance(shape.center[0],shape.center[2],route[i-1],route[i]).distance-radius-.48);
    const [bottom,top]=heightBand(shape,groundOffset);
    for (const route of rails) for (let i=1;i<route.length;i++) {
      const segment=railHeightSegment(route[i-1],route[i],bottom,top);
      if (segment) minimum=Math.min(minimum,segmentDistance(shape.center[0],shape.center[2],...segment).distance-radius-.48);
    }
  }
  return Number.isFinite(minimum) ? minimum : null;
}

async function inspectRoadOwner(job) {
  const { zoneId, locationId, objects } = job;
  const scenePath = path.join(assets,'Scenes/Kromka/Locations',locationId+'.unity');
  const rawScene = fs.readFileSync(scenePath);
  const sceneSHA256 = digest(rawScene);
  const wanted = new Set(objects.map(row=>row.id));
  const colliders = readMarkerColliders(scenePath,{assetRoot:assets,poseIds:wanted,externalMesh:({owner})=>!wanted.has(owner)});
  const markers = readPlacedObjectMarkers(scenePath);
  const profile = read(path.join(assets,'Resources/RealmOfAshes/RuntimeSectors',locationId+'.json'));
  assert.equal(profile.zoneId,zoneId,'Wrong runtime road owner');
  const layout = read(path.join(root,'data/kromka/road-presentation-layouts.json'));
  assert.equal(layout.sourceCatalogHash,job.sourceHash,'Saved road presentation epoch differs');
  const routes=presentationRoads(profile,layout,job.sourceHash).filter(row=>!row.blocked&&row.type!=='pipeline');
  const nativeRail=profile.railInfrastructure||[];
  for (const source of routes.filter(row=>row.type==='railway')) {
    const id=zoneId+'_'+source.id;
    assert(nativeRail.some(row=>{
      const sourceId=row.id.replace(/^z_\d{2}_\d{2}_/,'');
      return sourceId===source.id||sourceId.startsWith(source.id+'__');
    }),'Missing native height for rail route '+id);
  }
  const rails=nativeRail.map(row=>{
    assert(row.points.length>1&&row.points.every(point=>[point.x,point.h,point.z].every(Number.isFinite)),'Invalid saved rail height '+row.id);
    return row.points.map(({x,h,z})=>({x,h,z}));
  });
  const visibleRoads=routes.filter(row=>row.type!=='railway');
  const routeSHA256=digest(JSON.stringify({roads:visibleRoads.map(row=>({id:row.id,type:row.type,halfWidth:row.halfWidth,points:points(row)})),rails}));
  const roads=visibleRoads.map(points);
  const masks = await savedPaint(sceneDocuments(scenePath),locationId);
  const published = job.native;
  let ground,groundSHA256;
  if (published) {
    assert.equal(published.sceneSHA256,sceneSHA256,'Native road receipt scene changed '+locationId);
    const marker=[...markers.values()].find(row=>row.role==='terrain');
    const meshes=(colliders.get(marker?.id)||[]).filter(shape=>shape.kind==='surface-mesh'
      &&Math.abs(shape.corners[0][0]+profile.width/2)<.01&&Math.abs(shape.corners[7][0]-profile.width/2)<.01
      &&Math.abs(shape.corners[0][2]+profile.depth/2)<.01&&Math.abs(shape.corners[7][2]-profile.depth/2)<.01);
    assert.equal(meshes.length,1,'Missing unique saved ground mesh '+locationId);
    groundSHA256=digest(JSON.stringify([meshes[0].vertices,meshes[0].indices]));
    if (published.observations) {
      assert.equal(published.groundSHA256,groundSHA256,'Reviewed ground triangles changed '+locationId);
      assert.equal(published.routeSHA256,routeSHA256,'Reviewed road controls changed '+locationId);
    }
    ground=sampler(meshes[0]);
  }
  const cases = objects.map(source=>{
    const id=source.id, shape=colliders.get(id)||[];
    assert(markers.has(id),'Published road marker absent '+id);
    assert(!markers.get(id).blocksMovement||shape.length>0,'Movement blocker missing native collision '+id);
    const saved=colliders.worldPoses.get(id);
    const authored=[source.position.x,source.position.y,source.position.z];
    assert(saved?.active&&saved.position.every((v,i)=>Math.abs(v-authored[i])<=.005),'Saved road pose differs from definition '+id);
    const gap=capsuleClearance(shape,roads,rails,saved.groundOffset);
    const [x,,z]=saved.position;
    const bounds=rectangle(source,{x,z},source.envelope);
    const paint=masks.map(mask=>{
      let peak=0;
      pixels(mask,profile,bounds,(_key,red)=>{peak=Math.max(peak,red);});
      return {quality:mask.quality,texture:mask.texture,textureSHA256:mask.textureSHA256,peakRed:peak};
    });
    const pose=published?.objects?.find(row=>row.id===id);
    const observation=published?.observations?.find(row=>row.id===id);
    let exact,support;
    if (pose) {
      assert(pose.active&&pose.position.every((v,i)=>Math.abs(v-saved.position[i])<=.00005),'Native road pose changed '+id);
      exact=masks.map(mask=>({quality:mask.quality,...footprintContact(pose,profile,mask,ground)}));
      if (exact.some(mask=>mask.peakRed||mask.colliderPeakRed)) support=supportGap(pose,ground);
      // These are projected active triangles. A possible alpha-only edge
      // stays in the measured report for visual review.
    }
    if (observation) {
      assert.deepEqual(observation.savedPosition,saved.position,'Reviewed saved posture changed '+id);
      assert.deepEqual(observation.paint.map(({quality,textureSHA256,peakRed})=>({quality,textureSHA256,peakRed})),
        paint.map(({quality,textureSHA256,peakRed})=>({quality,textureSHA256,peakRed})),'Reviewed saved road mask changed '+id);
      assert.equal(observation.gap===null?null:observation.gap.toFixed(6),gap===null?null:gap.toFixed(6),'Reviewed native collider drift '+id);
      exact=observation.exact;
      support=observation.support;
    }
    return {id,gap,paint,exact,support,savedPosition:saved.position};
  });
  assert.equal(digest(fs.readFileSync(scenePath)),sceneSHA256,'Saved scene changed while reading road geometry '+locationId);
  return {zoneId,locationId,sceneSHA256,groundSHA256,routeSHA256,cases};
}

function roadObservation(row,sceneSHA256,groundSHA256,routeSHA256) {
  const number=value=>value===null?null:Number(value.toFixed(6));
  return digest(JSON.stringify({sceneSHA256,groundSHA256,routeSHA256,position:row.savedPosition.map(number),gap:number(row.gap),
    paint:row.paint.map(({quality,textureSHA256,peakRed})=>({quality,textureSHA256,peakRed})),exact:row.exact,
    support:{samples:row.support.samples,maximumAir:number(row.support.maximumAir),maximumEmbed:number(row.support.maximumEmbed)}}));
}

module.exports = { inspectRoadOwner, digest, savedPaint, pixels, roadObservation };
