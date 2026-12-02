'use strict';
// Source-owned zero-volume municipal paving. Ground, water and ID checks stay
// active; a visual surface is not a solid obstacle for a person or road.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const PRODUCERS={
 'unity-client/Assets/Editor/RoaCityAppearanceBaker.cs':'ca7646c6ee43a4148d10953224e5e29d8bc1897bfc93d42bc35d90d3134761b1',
 'unity-client/Assets/Scripts/World/RoaUrbanGroundPresentation.cs':'0d0a5ddd314bb1722d41313162a932f3aab12005876e6caf8904e41c1350fffe'
};
function producerProof(root,register=()=>{}){const bindings=[];for(const[relative,SHA256]of Object.entries(PRODUCERS)){const file=path.resolve(root,relative),bytes=fs.readFileSync(file);assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'),SHA256,'Unknown municipal paving producer');register(file,SHA256);bindings.push({file:relative,SHA256});}return{schema:'roa.exactMunicipalPavingProducer.v1',bindings,allSourceCollidersRemoved:true,sourceHasZeroVolume:true,streetRuntimeConformsToActualGround:true};}
function classify(row,n,proof){
 if(proof?.schema!=='roa.exactMunicipalPavingProducer.v1'||proof.allSourceCollidersRemoved!==true||proof.sourceHasZeroVolume!==true)return null;
 if(!row||row.model!=='roadTile'||row.nativeSupport!==true||row.nativePrefab||row.collision!=='none'||row.vision?.blocks!==false||row.entity||row.interactive||row.resource||row.resourceType)return null;
 const u=row.urbanPlacement,tags=row.tags||[],r=row.rotation||{x:0,y:0,z:0},s=row.scale||{x:1,y:1,z:1},at=row.surfaceSourcePosition||row.position,f=row.footprint;
 if(u?.active!==true||r.x!==0||r.z!==0||!Number.isFinite(r.y)||s.x!==1||s.y!==1||s.z!==1||!Number.isFinite(at?.x)||!Number.isFinite(at?.z)||!f||![f.x,f.z].every(v=>Number.isFinite(v)&&v>0&&v<=64))return null;
 const street=tags.includes('city-street')&&u.kind==='procedural-road-marker'&&u.support==='actual-road-surface'&&u.dynamicGeometry===true&&u.skipImportedVisual===true&&u.visualMode==='procedural-conforming-road';
 const bank=row.id==='bank_ground'&&tags.includes('bank')&&u.kind==='bank-assembly'&&u.support==='local-bank-footing';
 const plot=/^plot_\d+_ground$/.test(row.id)&&tags.includes('city-plot')&&u.kind==='parcel-ground'&&u.support==='local-parcel-footing'&&u.ownerParcel===row.id.slice(0,-7);
 if(!street&&!bank&&!plot)return null;
 if(!n||!['centerX','centerZ','halfX','halfZ','minY','maxY'].every(k=>Number.isFinite(n[k]))||n.minY!==.015||n.maxY!==.015)return null;
 const co=Math.abs(Math.cos(r.y)),si=Math.abs(Math.sin(r.y)),hx=(co*f.x+si*f.z)/2,hz=(si*f.x+co*f.z)/2;
 if(Math.abs(n.centerX)>6e-6||Math.abs(n.centerZ)>6e-6||Math.abs(n.halfX-hx)>1e-5||Math.abs(n.halfZ-hz)>1e-5)return null;
 return{schema:'roa.exactNonvolumeMunicipalPaving.v1',objectId:row.id,objectSourceSHA256:digest(row),nativeBoundsSHA256:digest(n),expectedAt:{x:at.x,z:at.z},sourceProducerBindings:proof.bindings,sourcePlaneHeight:.015,colliderCount:0,physicalVolume:0,nativeRuntimeContactAccepted:false};
}
function matches(c,row,at){const proof=c.nonvolumeMunicipalPaving?.get(row.id),n=c.nativeBounds?.get(row.id);return !!proof&&proof.schema==='roa.exactNonvolumeMunicipalPaving.v1'&&proof.physicalVolume===0&&proof.colliderCount===0&&proof.objectSourceSHA256===digest(row)&&proof.nativeBoundsSHA256===digest(n)&&at?.x===proof.expectedAt.x&&at?.z===proof.expectedAt.z;}
module.exports={producerProof,classify,matches,PRODUCERS};
