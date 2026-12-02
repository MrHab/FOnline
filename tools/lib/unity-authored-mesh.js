'use strict';
const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'../..'),paths=new Map(),files=new Map();let indexed=false;
function index() {
  if(indexed)return;indexed=true;
  const visited=new Set();
  const walk=folder=>{if(!fs.existsSync(folder))return;const resolved=fs.realpathSync(folder);if(visited.has(resolved))return;visited.add(resolved);for(const entry of fs.readdirSync(folder,{withFileTypes:true})) {
    const file=path.join(folder,entry.name);
    if(entry.isDirectory()||(entry.isSymbolicLink()&&fs.statSync(file).isDirectory()))walk(file);
    else if(entry.name.endsWith('.asset.meta')) {
      const guid=fs.readFileSync(file,'utf8').match(/^guid: ([a-f0-9]+)$/m)?.[1];if(guid)paths.set(guid,file.slice(0,-5));
    }
  }};
  walk(path.join(root,'unity-client/Assets/Art/Kromka'));
  walk(path.join(root,'unity-client/Assets/Resources/RealmOfAshes'));
}
function readMesh(reference, { allowEmpty = false } = {}) {
  index();const guid=reference?.match(/guid: ([a-f0-9]+)/)?.[1],id=reference?.match(/fileID: (-?\d+)/)?.[1];
  const file=paths.get(guid);if(!file)throw new Error('Unknown authored mesh asset '+reference);
  if(!files.has(file))files.set(file,new Map(fs.readFileSync(file,'utf8').split(/^--- !u!/m).slice(1).filter(t=>t.startsWith('43 &')).map(t=>[t.match(/^43 &(-?\d+)/)[1],t])));
  const text=files.get(file).get(id);if(!text)throw new Error('Missing mesh '+id+' in '+file);
  const count=Number(text.match(/m_VertexCount: (\d+)/)?.[1]);
  if(allowEmpty&&count===0&&/^  m_IndexBuffer:[ \t]*\r?$/m.test(text))
    return {vertices:[],indices:[],isReadable:/^  m_IsReadable: 1\r?$/m.test(text)};
  const channels=[...text.matchAll(/- stream: (\d+)\r?\n\s+offset: (\d+)\r?\n\s+format: (\d+)\r?\n\s+dimension: (\d+)/g)].map(m=>({stream:+m[1],offset:+m[2],format:+m[3],dimension:+m[4]}));
  const position=channels[0];if(!count || !position || position.stream!==0 || position.format!==0 || position.dimension!==3)throw new Error('Unsupported authored positions '+file);
  const sizes=[4,2,1,1,2,2,1,1,2,2,4,4];
  const stride=Math.ceil(Math.max(...channels.filter(c=>c.stream===0 && c.dimension).map(c=>c.offset+sizes[c.format]*c.dimension))/4)*4;
  const bytes=Buffer.from(text.match(/_typelessdata: ([a-f0-9]+)/)?.[1]||'','hex');
  if(bytes.length<count*stride)throw new Error('Short mesh vertex buffer '+file);
  const vertices=Array.from({length:count},(_,i)=>[0,1,2].map(axis=>bytes.readFloatLE(i*stride+position.offset+axis*4)));
  const indexBytes=Buffer.from(text.match(/m_IndexBuffer: ([a-f0-9]+)/)?.[1]||'','hex'),wide=text.includes('m_IndexFormat: 1'),size=wide?4:2;
  const indices=Array.from({length:indexBytes.length/size},(_,i)=>wide?indexBytes.readUInt32LE(i*size):indexBytes.readUInt16LE(i*size));
  if(indices.length%3 || indices.some(i=>i>=vertices.length) || vertices.some(v=>v.some(n=>!Number.isFinite(n))))throw new Error('Invalid authored mesh '+file);
  return {vertices,indices,isReadable:/^  m_IsReadable: 1\r?$/m.test(text)};
}
module.exports={readMesh};
