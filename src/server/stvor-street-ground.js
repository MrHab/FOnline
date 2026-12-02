'use strict';
// Candidate target: src/server/stvor-street-ground.js. Exact saved client ground
// support for movement only. Bridges/tunnels/water retain their existing owners.
const crypto=require('node:crypto');
const invariant=(value,message)=>{if(!value)throw new Error('Stvor saved ground: '+message);};
const sha=bytes=>crypto.createHash('sha256').update(bytes).digest('hex');
const stable=value=>JSON.stringify(value,function(key,row){return row&&typeof row==='object'&&!Array.isArray(row)?Object.fromEntries(Object.keys(row).sort().map(k=>[k,row[k]])):row;});
const profileHash=profile=>sha(stable(profile));
function createPositionIndex(document,profile){
 invariant(document?.schema==='roa.savedStvorGroundSupport.v1','unsupported geometry schema');
 invariant(profile?.locationId==='sluiceCity'&&profile.zoneId==='z_08_13'&&!profile.legacyDam,'foreign profile');
 invariant(document.ownerLocationId===profile.locationId&&document.ownerZoneId===profile.zoneId&&document.selectedProfileSHA256===profileHash(profile),'changed selected profile');
 invariant(document.vertexCount===192699&&document.indexCount===409899&&document.indexCount%3===0,'unexpected saved native source cardinality');
 invariant(JSON.stringify(document.source?.frameBits)==='[1065353216,0,0,0,0,1065353216,0,0,0,0,1065353216,0,0,0,0,1065353216]','world/local frame is not the proven identity');
 function decode(text,expected,length){const bytes=Buffer.from(text,'base64');invariant(bytes.toString('base64')===text&&bytes.length===length&&sha(bytes)===expected,'corrupt/noncanonical finite geometry bytes');return bytes;}
 const positionBytes=decode(document.positionsFloat32LEBase64,document.positionBytesSHA256,document.vertexCount*12),indexBytes=decode(document.indicesUInt32LEBase64,document.indexBytesSHA256,document.indexCount*4);
 const vertices=new Float32Array(document.vertexCount*3),indices=new Uint32Array(document.indexCount);
 let minX=Infinity,minZ=Infinity,maxX=-Infinity,maxZ=-Infinity;
 for(let i=0;i<vertices.length;i++){vertices[i]=positionBytes.readFloatLE(i*4);invariant(Number.isFinite(vertices[i]),'nonfinite position');if(i%3===0){minX=Math.min(minX,vertices[i]);maxX=Math.max(maxX,vertices[i]);}if(i%3===2){minZ=Math.min(minZ,vertices[i]);maxZ=Math.max(maxZ,vertices[i]);}}
 for(let i=0;i<indices.length;i++){indices[i]=indexBytes.readUInt32LE(i*4);invariant(indices[i]<document.vertexCount,'index outside saved vertex buffer');}
 invariant(minX===-profile.width/2&&maxX===profile.width/2&&minZ===-profile.depth/2&&maxZ===profile.depth/2,'saved ground does not cover the complete city bounds');
 const side=32,bins=Array.from({length:side*side},()=>[]),keyX=x=>Math.min(31,Math.max(0,Math.floor((x-minX)/(maxX-minX)*side))),keyZ=z=>Math.min(31,Math.max(0,Math.floor((z-minZ)/(maxZ-minZ)*side)));
 for(let i=0;i<indices.length;i+=3){const a=indices[i]*3,b=indices[i+1]*3,c=indices[i+2]*3;for(let z=keyZ(Math.min(vertices[a+2],vertices[b+2],vertices[c+2]));z<=keyZ(Math.max(vertices[a+2],vertices[b+2],vertices[c+2]));z++)for(let x=keyX(Math.min(vertices[a],vertices[b],vertices[c]));x<=keyX(Math.max(vertices[a],vertices[b],vertices[c]));x++)bins[z*side+x].push(i);}
 return function query(x,z){
  if(!Number.isFinite(x)||!Number.isFinite(z)||x<minX-1e-5||x>maxX+1e-5||z<minZ-1e-5||z>maxZ+1e-5)return null;
  let found=null,contained=false;
  for(const i of bins[keyZ(z)*side+keyX(x)]){
   const a=indices[i]*3,b=indices[i+1]*3,c=indices[i+2]*3,ax=vertices[a],ay=vertices[a+1],az=vertices[a+2],bx=vertices[b],by=vertices[b+1],bz=vertices[b+2],cx=vertices[c],cy=vertices[c+1],cz=vertices[c+2];
   const area=(bz-cz)*(ax-cx)-(bx-cx)*(az-cz);if(Math.abs(area)<1e-7)continue;
   const u=((bz-cz)*(x-cx)-(bx-cx)*(z-cz))/area,w=(-(az-cz)*(x-cx)+(ax-cx)*(z-cz))/area;
   if(u< -2e-5||w< -2e-5||u+w>1.00002)continue;
   const inside=u>=-1e-10&&w>=-1e-10&&u+w<=1+1e-10;if(contained&&!inside)continue;
   const height=Math.fround(u*ay+w*by+(1-u-w)*cy),gx=((by-ay)*(cz-az)-(cy-ay)*(bz-az))/area,gz=((bx-ax)*(cy-ay)-(cx-ax)*(by-ay))/area;
   if(inside&&!contained){contained=true;found={height,slope:Math.hypot(gx,gz)};continue;}
   if(!found||height>found.height)found={height,slope:Math.hypot(gx,gz)};
  }
  invariant(found,'hole in published saved city ground; refusing analytic fallback');return found;
 };
}
function requirePublishedAuthority(document){
 const authority=document?.authority;
 const wholeBank=authority?.kind==='ACTUAL_CURRENT_BASE_PARKING_AND_ALL11_STREET_NATIVE_CHAIN';
 const physical=authority?.kind==='ACTUAL_CURRENT_SAVED_LOCAL_GROUND_CHAIN_ONLY';
 invariant(wholeBank||physical,'unpublished native current-source chain');
 const keys=wholeBank?['actualBankReportSHA256','fullNativeGroundFingerprint']:['nativeGroundChainReportSHA256','originalBankReportSHA256','fullNativeGroundFingerprint'];
 for(const key of keys)invariant(typeof authority[key]==='string'&&/^[0-9a-f]{64}$/.test(authority[key]),'missing native provenance '+key);
 if(physical)for(const key of ['bankVisualAccepted','globalMapOrWorldAccepted','serverIntegrated','runtimePerformanceAccepted'])invariant(authority[key]===false,'physical ground authority cannot accept '+key);
 invariant(authority.fullNativeGroundFingerprint===document.source.fullNativeGroundFingerprint&&authority.selectedProfileSHA256===document.selectedProfileSHA256,'native authority belongs to another geometry/profile');
}
function validateAuthoredInputs(document,{layout,parking,definition}){
 const expected=document.authoredInputs;
 invariant(expected&&expected.infrastructureLayoutSHA256===profileHash(layout)&&expected.parkingPlanSHA256===profileHash(parking)&&expected.locationDefinitionSHA256===profileHash(definition),'authored layout/parking/location changed; regenerate saved-ground support');
}
let cachedProfile=null,cachedQuery=null,cachedPreparation=null;
function prepare(profile){
 invariant(profile?.locationId==='sluiceCity'&&profile.zoneId==='z_08_13'&&!profile.legacyDam,'immutable selected city profile is required before readiness');
 if(cachedQuery){invariant(cachedProfile===profile,'selected profile identity changed after preparation');return cachedPreparation;}
 // Parse, validate and index once per server/worker epoch, before its readiness
 // signal and startup GC. A player entering the city never builds this index.
 const document=require('../../data/kromka/stvor-street-ground.json');requirePublishedAuthority(document);
 validateAuthoredInputs(document,{layout:require('../../data/kromka/stvor-infrastructure-layout.json'),parking:require('../../data/kromka/stvor-warehouse-parking.json'),definition:require('../../data/locations/sluiceCity.json')});
 const query=createPositionIndex(document,profile);
 cachedPreparation=Object.freeze({schema:'roa.savedStvorGroundPreparation.v1',ownerLocationId:profile.locationId,ownerZoneId:profile.zoneId,vertexCount:document.vertexCount,indexCount:document.indexCount,fullNativeGroundFingerprint:document.source.fullNativeGroundFingerprint});
 cachedProfile=profile;cachedQuery=query;return cachedPreparation;
}
function support(profile,x,z){
 if(profile?.locationId!=='sluiceCity')return null;
 invariant(cachedQuery&&cachedProfile===profile,'support queried before startup preparation or with a replaced profile');
 return cachedQuery(x,z);
}
module.exports={prepare,support,createPositionIndex,requirePublishedAuthority,validateAuthoredInputs,profileHash};
