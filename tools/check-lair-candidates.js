'use strict';
// Independent checks of actual delivered meshes and textures, not source strings.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),sharp=require('sharp');
const {parseGlb}=require('./lib/glb');
const species=process.argv.slice(2).length?process.argv.slice(2):['gari','listener','rykhlyak','dustling','fold','lantern'];
const sha=b=>crypto.createHash('sha256').update(b).digest('hex');
function accessor(g,index,width){const a=g.json.accessors[index],v=g.json.bufferViews[a.bufferView],size={5121:1,5123:2,5125:4,5126:4}[a.componentType];assert(size&&a.count>0);const result=[];for(let i=0;i<a.count;i++){const row=[];for(let k=0;k<width;k++){const at=(v.byteOffset||0)+(a.byteOffset||0)+i*(v.byteStride||width*size)+k*size;assert(at+size<=g.bin.length);row.push(a.componentType===5126?g.bin.readFloatLE(at):a.componentType===5125?g.bin.readUInt32LE(at):a.componentType===5123?g.bin.readUInt16LE(at):g.bin.readUInt8(at));}assert(row.every(Number.isFinite));result.push(row);}return result;}
async function check(id){
 const dir=path.join(__dirname,'../art/models/lairs',id),report=JSON.parse(fs.readFileSync(path.join(dir,'technical-report.json'))),file=path.join(dir,id+'-lair.glb'),g=parseGlb(file),j=g.json;
 assert.equal(sha(fs.readFileSync(file)),report.sha256);assert.equal(sha(fs.readFileSync(path.join(dir,'source/rodin-raw.glb'))),report.sourceSHA256);
 assert.equal(j.asset.version,'2.0');assert.equal((j.skins||[]).length,0);assert.equal((j.animations||[]).length,0);
 for(const n of j.nodes){assert.deepEqual(n.scale||[1,1,1],[1,1,1]);assert(!n.matrix);assert.deepEqual(n.translation||[0,0,0],[0,0,0]);assert.deepEqual(n.rotation||[0,0,0,1],[0,0,0,1]);}
 let tri=0;const min=[Infinity,Infinity,Infinity],max=[-Infinity,-Infinity,-Infinity],points=new Map(),adj=new Map(),edgeMats=new Map(),triangles=[];
 for(const mesh of j.meshes)for(const p of mesh.primitives){assert.equal(p.mode??4,4);const pos=accessor(g,p.attributes.POSITION,3),normals=accessor(g,p.attributes.NORMAL,3),uv=accessor(g,p.attributes.TEXCOORD_0,2),indices=accessor(g,p.indices,1).flat();assert.equal(normals.length,pos.length);assert.equal(uv.length,pos.length);assert(indices.every(i=>i<pos.length));assert.equal(indices.length%3,0);tri+=indices.length/3;
  const keys=pos.map((v,i)=>{assert(Math.abs(Math.hypot(...normals[i])-1)<.025);for(let k=0;k<3;k++){min[k]=Math.min(min[k],v[k]);max[k]=Math.max(max[k],v[k]);}const key=v.map(x=>Math.round(x*1e5)).join(',');points.set(key,v);if(!adj.has(key))adj.set(key,new Set());return key;});
  for(let i=0;i<indices.length;i+=3)for(let k=0;k<3;k++){const a=keys[indices[i+k]],b=keys[indices[i+(k+1)%3]];if(a===b)continue;adj.get(a).add(b);adj.get(b).add(a);const e=a<b?a+'|'+b:b+'|'+a;if(!edgeMats.has(e))edgeMats.set(e,new Set());edgeMats.get(e).add(p.material);}
  if(id==='gari'&&report.nativeEntrance)for(let i=0;i<indices.length;i+=3)triangles.push(indices.slice(i,i+3).map(k=>pos[k]));
  const m=j.materials[p.material];assert(m.pbrMetallicRoughness.baseColorTexture);assert(m.normalTexture);
 }
 assert(tri>30000&&tri<160000);assert.equal(tri,report.triangles);
 const expected=[report.dimensionsBlenderXYZ[0],report.dimensionsBlenderXYZ[2],report.dimensionsBlenderXYZ[1]];for(let k=0;k<3;k++)assert(Math.abs(max[k]-min[k]-expected[k])<.001);
 let multi=0;for(const set of edgeMats.values())if(set.size>1)multi++;
 if(report.ground.construction==='nativeFooting'){assert(min[1]<-.01,'Native connected earth substrate is seated below grade');assert.equal(j.meshes.length,1);}
 else assert(multi>0,'Habitat and earth actually share edges across materials');
 const pending=new Set(points.keys()),components=[];while(pending.size){const start=pending.values().next().value,stack=[start];pending.delete(start);let count=0;while(stack.length){const p=stack.pop();count++;for(const other of adj.get(p))if(pending.delete(other))stack.push(other);}components.push(count);}components.sort((a,b)=>b-a);assert(components[0]/points.size>.99,'Habitat is joined to the ground, not floating disconnected sculptures');
 const imageAudit=[];for(const im of j.images){assert(im.bufferView!==undefined,'Textures must be embedded');const v=j.bufferViews[im.bufferView],b=g.bin.subarray(v.byteOffset,v.byteOffset+v.byteLength),meta=await sharp(b).metadata();assert(meta.width>=512&&meta.height>=512);imageAudit.push({width:meta.width,height:meta.height});}
 for(const m of j.materials){const im=j.images[j.textures[m.pbrMetallicRoughness.baseColorTexture.index].source],v=j.bufferViews[im.bufferView];const stats=await sharp(g.bin.subarray(v.byteOffset,v.byteOffset+v.byteLength)).stats();assert(stats.channels.slice(0,3).some(c=>c.stdev>2&&c.max-c.min>25),'Albedo contains actual variation, not a blank white map');}
 assert.equal(report.nativeScale.join(','),'1,1,1');assert(report.ground.materialSeamEdges>0||report.ground.construction==='nativeFooting');
 if(id==='gari'&&report.nativeEntrance){
  // A segment through the native opening must hit neither a capped mouth nor
  // the enclosed pocket left by the raw reconstruction/earth boolean.
  let probes=0,hits=0;const sub=(a,b)=>a.map((v,i)=>v-b[i]),dot=(a,b)=>a.reduce((s,v,i)=>s+v*b[i],0),cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
  for(let xi=0;xi<9;xi++)for(let yi=0;yi<7;yi++){
   const origin=[-.16+xi*.04,.055+yi*.03,.70],direction=[0,0,-1];probes++;
   for(const [a,b,c] of triangles){const e1=sub(b,a),e2=sub(c,a),h=cross(direction,e2),det=dot(e1,h);if(Math.abs(det)<1e-9)continue;const s=sub(origin,a),u=dot(s,h)/det;if(u<0||u>1)continue;const q=cross(s,e1),v=dot(direction,q)/det;if(v<0||u+v>1)continue;const t=dot(e2,q)/det;if(t>1e-6&&t<1.12){hits++;break;}}
  }
  assert.equal(hits,0,'Actual Gari root passage is open');report.nativePassageVerification={probeRays:probes,blockedRays:hits,clearWidth:.32,clearHeight:.18,scale:'native reconstruction, not adult acceptance'};
 }
 const result={species:id,status:'pass',deliveredSHA256:report.sha256,sourceSHA256:report.sourceSHA256,triangles:tri,dimensionsGltfXYZ:max.map((v,i)=>+(v-min[i]).toFixed(4)),components:components.length,largestComponentFraction:components[0]/points.size,sharedMaterialEdges:multi,embeddedImages:imageAudit.length,nativeScalePreserved:true,...(report.nativePassageVerification?{nativePassage:report.nativePassageVerification}:{}),clearance:'not accepted for full-size creatures; authored scale decision and Unity integration remain separate'};
 fs.writeFileSync(path.join(dir,'verification.json'),JSON.stringify(result,null,2)+'\n');return result;
}
(async()=>{for(const id of species)console.log(JSON.stringify(await check(id)));})().catch(e=>{console.error(e);process.exitCode=1;});
