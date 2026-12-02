"use strict";
// Deterministic importer and pure geometry reader. No terrain sampling or model resize.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const SHA=/^[a-f0-9]{64}$/,finite=Number.isFinite;
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const xyz=v=>v&&['x','y','z'].every(k=>finite(v[k]));
const extrema=v=>Object.fromEntries(['x','y','z'].map(k=>[k,{min:Math.min(...v.map(p=>p[k])),max:Math.max(...v.map(p=>p[k]))}]));
function canonicalShape(row){
 assert(row.completeGeometryExported&&row.mappedImportedPrefabIdentityVerified&&row.canonicalImportedChildHierarchyVerified);
 assert.equal(row.sourceProducerKind,'mappedImported');assert.equal(row.model,'deadwood');assert.equal(row.prefab,'deadwood');assert.equal(row.actualMarkerArchetypeId,'deadwood');assert.equal(row.contactAccepted,false);
 const r=row.sourceTRS.rotation,s=row.sourceTRS.scale;assert(xyz(r)&&r.x===0&&r.z===0&&xyz(s)&&s.x>0&&s.x===s.y&&s.x===s.z);assert(xyz(row.actualRootEulerRadians)&&Math.abs(row.actualRootEulerRadians.y-r.y)<1e-5);
 assert.equal(row.allEnabledNativeParts.length,1,'Only the measured single static imported mesh is admitted');const part=row.allEnabledNativeParts[0];assert(part.actualVertexOffsets.length===part.vertices&&part.vertices>0&&part.actualTriangleIndices.length>0);assert(part.actualVertexOffsets.every(xyz));
 const c=Math.cos(r.y),q=Math.sin(r.y),unrotated=part.actualVertexOffsets.map(v=>({x:c*v.x-q*v.z,y:v.y,z:q*v.x+c*v.z})),b=extrema(unrotated),cx=(b.x.min+b.x.max)/2,cz=(b.z.min+b.z.max)/2;
 const vertices=unrotated.map(v=>({x:v.x-cx,y:v.y-b.y.min,z:v.z-cz}));
 return{vertices,halfX:(b.x.max-b.x.min)/2,halfZ:(b.z.max-b.z.min)/2,height:b.y.max-b.y.min,rootCentre:{x:cx/row.sourceTRS.scale.x,z:cz/row.sourceTRS.scale.z},part};
}
function buildCatalog(packet,{bindings,measurementSHA256,requestSHA256,statusSHA256}){
 assert.equal(packet.schema,'roa.urbanActualNativeBearingGeometry.v1');assert.equal(packet.actualNativeGeometry,true);assert.equal(packet.sourcePoseOnly,true);assert.equal(packet.contactAccepted,false);assert.equal(packet.motionAccepted,false);assert.equal(packet.savedSceneAccepted,false);assert.equal(packet.projectWrites,false);
 for(const h of [measurementSHA256,requestSHA256,statusSHA256])assert(SHA.test(h));assert.equal(packet.requestSHA256,requestSHA256);
 assert(Array.isArray(bindings)&&bindings.length>0);const seen=new Set();for(const r of bindings){assert(r&&typeof r.file==='string'&&!/^(?:[a-z]:|\/)/i.test(r.file)&&!r.file.split(/[\\/]/).includes('..')&&SHA.test(r.SHA256)&&!seen.has(r.file));seen.add(r.file);}
 const owners=packet.owners;assert.equal(owners.length,1);assert.equal(owners[0].zoneId,'z_10_00');assert.equal(owners[0].savedSceneChanged,false);const rows=owners[0].objects;assert.deepEqual(rows.map(r=>r.id).sort(),['s00_sc2_0','s00_w1']);
 const a=canonicalShape(rows[0]),b=canonicalShape(rows[1]);assert.equal(a.vertices.length,b.vertices.length);assert.equal(a.part.meshAsset,b.part.meshAsset);assert.equal(a.part.positionsSHA256,b.part.positionsSHA256);assert.deepEqual(a.part.actualTriangleIndices,b.part.actualTriangleIndices);assert.equal(rows[0].mappedImportedPrefabAsset,rows[1].mappedImportedPrefabAsset);
 let residual=0;for(let i=0;i<a.vertices.length;i++)for(const k of ['x','y','z'])residual=Math.max(residual,Math.abs(a.vertices[i][k]-b.vertices[i][k]));
 const reserve=.001;assert(Math.abs(a.rootCentre.x-b.rootCentre.x)<reserve&&Math.abs(a.rootCentre.z-b.rootCentre.z)<reserve);const sourceScaledRendererCentreXZ={x:(a.rootCentre.x+b.rootCentre.x)/2,z:(a.rootCentre.z+b.rootCentre.z)/2};assert(residual<reserve,'Two actual source poses do not have the same preserved native-world mesh');
 const band=.08,base=a.vertices.filter(v=>v.y<=band),unique=[...new Map(base.map(v=>[JSON.stringify(v),v])).values()];assert.equal(unique.length,1,'This standing-tree contract needs the measured single root tip; broad/fallen bases remain strict');
 const nextHeight=Math.min(...a.vertices.filter(v=>v.y>band).map(v=>v.y));assert(nextHeight>band+reserve);
 return{schema:'roa.nativeStandingResourceSupport.v1',coordinateFrame:'native-world-sized mesh, canonical yaw zero, renderer-box-centred XZ, lowest vertex Y zero',productionSources:bindings.slice().sort((a,b)=>a.file.localeCompare(b.file)),measurement:{schema:packet.schema,SHA256:measurementSHA256,requestSHA256,statusSHA256,sourcePoseOnly:true,contactAccepted:false},templates:[{model:'deadwood',prefab:'deadwood',mappedImportedPrefabAsset:rows[0].mappedImportedPrefabAsset,meshAsset:a.part.meshAsset,positionsSHA256:a.part.positionsSHA256,requireUprightUniformPositiveSourceScale:true,nativeWorldDimensionsPreserved:true,rendererHalfX:a.halfX,rendererHalfZ:a.halfZ,nativeHeight:a.height,sourceScaledRendererCentreXZ,sourceScaledRendererCentreWitnessResidual:Math.max(Math.abs(a.rootCentre.x-b.rootCentre.x),Math.abs(a.rootCentre.z-b.rootCentre.z)),vertices:a.vertices,triangles:a.part.actualTriangleIndices,baseBandMetres:band,basePoint:unique[0],nextVertexHeight:nextHeight,coordinateReserveMetres:reserve,observedTwoPoseShapeResidual:residual,witnesses:rows.map(r=>({zoneId:owners[0].zoneId,id:r.id,sourceTRS:r.sourceTRS,actualRootEulerRadians:r.actualRootEulerRadians,actualRootScale:r.actualRootScale,actualNativeVertices:r.actualNativeVertices}))}]};
}
function resolveBase(row,n,catalog){
 if(catalog?.schema!=='roa.nativeStandingResourceSupport.v1'||!n)return null;
 const t=catalog.templates?.find(t=>t.model===row.model&&t.prefab===(row.prefab||row.model));if(!t||row.nativePrefab)return null;
 const r=row.rotation||{x:0,y:0,z:0},s=row.scale||{x:1,y:1,z:1};if(!xyz(r)||r.x!==0||r.z!==0||!xyz(s)||s.x<=0||s.x!==s.y||s.x!==s.z)return null;
 if(!['centerX','centerZ','halfX','halfZ','minY','maxY'].every(k=>finite(n[k])))return null;
 const c=Math.cos(r.y),q=Math.sin(r.y),eps=t.coordinateReserveMetres;
 if(!(finite(eps)&&eps>0&&eps<=.001)||Math.abs(Math.abs(c)*t.rendererHalfX+Math.abs(q)*t.rendererHalfZ-n.halfX)>eps||Math.abs(Math.abs(q)*t.rendererHalfX+Math.abs(c)*t.rendererHalfZ-n.halfZ)>eps||Math.abs(t.nativeHeight-(n.maxY-n.minY))>eps)return null;
 assert(xyz(t.basePoint)&&t.basePoint.y===0&&t.baseBandMetres===.08&&t.nextVertexHeight>t.baseBandMetres+eps);
 return{schema:'roa.verifiedStandingNativeRootPoint.v1',model:row.model,prefab:row.prefab||row.model,offset:{x:n.centerX+c*t.basePoint.x+q*t.basePoint.z,y:n.minY,z:n.centerZ-q*t.basePoint.x+c*t.basePoint.z},coordinateReserveMetres:eps,templateSHA256:digest(t),nativeBoundsSHA256:digest(n),poseSHA256:digest({model:row.model,prefab:row.prefab||row.model,nativePrefab:row.nativePrefab,rotation:row.rotation,scale:row.scale}),nativeWorldDimensionsPreserved:true,contactAccepted:false};
}
// Source-derived correction of old renderer envelopes after the existing
// recovered-mapped producer removes inherited root scale. This is not a new
// Unity measurement. Centre XZ and the lower Y datum are preserved by that
// exact producer; unsupported poses/shapes remain unchanged and fail closed.
function rebuildPreservedStandingBounds(beforeCatalog,definitions,support,{sourceLawSHA256,sourceYawExporterSHA256}={}){
 const law='32b2735b03ec4df583e3e2b31efa98a521309d4f345763cc795d746fbbc17a73';
 const exporter='3c35a698491ad0652fff8e514961ff1e813d37275f8329f43c1e63c66b1e3591';assert.equal(sourceYawExporterSHA256,exporter);assert(support.productionSources.some(r=>r.file==='unity-client/Assets/Editor/KromkaWorldSceneExporter.cs'&&r.SHA256===exporter));assert.equal(sourceLawSHA256,law);assert(support.productionSources.some(r=>r.file==='unity-client/Assets/Scripts/Game/RoaApocalypseVisuals.cs'&&r.SHA256===law));
 assert.equal(beforeCatalog.schema,'roa.sectorVisualBounds.v1');assert.equal(beforeCatalog.sourceHash,digest({schema:beforeCatalog.schema,profiles:beforeCatalog.profiles}));
 assert.equal(support.schema,'roa.nativeStandingResourceSupport.v1');assert(Array.isArray(definitions));
 const by=new Map();for(const d of definitions){assert(typeof d.locationId==='string'&&!by.has(d.locationId)&&Array.isArray(d.definition?.objects));const rows=new Map();for(const row of d.definition.objects){assert(row.id&&!rows.has(row.id));rows.set(row.id,row);}by.set(d.locationId,rows);}
 const t=support.templates.find(t=>t.model==='deadwood'&&t.prefab==='deadwood');assert(t&&t.nativeWorldDimensionsPreserved===true&&t.coordinateReserveMetres===.001);const eps=t.coordinateReserveMetres;
 assert(t.sourceScaledRendererCentreXZ&&finite(t.sourceScaledRendererCentreXZ.x)&&finite(t.sourceScaledRendererCentreXZ.z));
 const shapeAt=yaw=>{const c=Math.abs(Math.cos(yaw)),q=Math.abs(Math.sin(yaw));return{halfX:c*t.rendererHalfX+q*t.rendererHalfZ,halfZ:q*t.rendererHalfX+c*t.rendererHalfZ,height:t.nativeHeight};};
 const sourceRound3=yaw=>{const scaled=Math.fround(yaw)*1000,low=Math.floor(scaled),fraction=scaled-low;return(fraction===.5?(low%2===0?low:low+1):Math.round(scaled))/1000;};
 const historicalYaw=(n,sourceYaw,scale)=>{
  const found=[];for(let quadrant=0;quadrant<4;quadrant++){
   const C=(quadrant===0||quadrant===3?1:-1)*t.rendererHalfX,D=(quadrant<2?1:-1)*t.rendererHalfZ,R=Math.hypot(C,D),target=n.halfX/scale;
   if(Math.abs(target)>R)continue;const phase=Math.atan2(D,C),alpha=Math.acos(target/R);
   for(const sign of[-1,1])for(const turn of[-1,0,1]){const yaw=phase+sign*alpha+turn*2*Math.PI;
    if(yaw<quadrant*Math.PI/2||yaw>(quadrant+1)*Math.PI/2||yaw<sourceYaw-.0005||yaw>sourceYaw+.0005||sourceRound3(yaw)!==sourceYaw)continue;
    const e=shapeAt(yaw),error=Math.max(Math.abs(n.halfX-e.halfX*scale),Math.abs(n.halfZ-e.halfZ*scale),Math.abs((n.maxY-n.minY)-e.height*scale));
    if(error<=eps&&!found.some(q=>Math.abs(q.yaw-yaw)<1e-8))found.push({yaw,error});
   }
  }if(found.length===1)return found[0];const axes=[];for(let k=0;k<=4;k++){const yaw=k*Math.PI/2;if(yaw<sourceYaw-.0005||yaw>sourceYaw+.0005||sourceRound3(yaw)!==sourceYaw)continue;const e=shapeAt(yaw);if(Number((e.halfX*scale).toFixed(5))!==n.halfX||Number((e.halfZ*scale).toFixed(5))!==n.halfZ)continue;const error=Math.max(Math.abs(n.halfX-e.halfX*scale),Math.abs(n.halfZ-e.halfZ*scale),Math.abs((n.maxY-n.minY)-e.height*scale));if(error<=eps)axes.push({yaw,error,sourceDerivedAxisQuantized:true,measuredAxisClaimed:false});}return axes.length===1?axes[0]:null;
 };
 const catalog=structuredClone(beforeCatalog),changed=[],unchanged=[],rejected=[],round=n=>Number(n.toFixed(5));
 for(const p of catalog.profiles){const rows=by.get(p.locationId);assert(rows,'Missing current canonical owner '+p.locationId);
  for(const n of p.objects){const row=rows.get(n.id);if(!row||row.model!=='deadwood')continue;
   const r=row.rotation||{x:0,y:0,z:0},s=row.scale||{x:1,y:1,z:1};
   if((row.prefab||row.model)!=='deadwood'||row.nativePrefab||!xyz(r)||r.x!==0||r.z!==0||!xyz(s)||s.x<=0||s.x!==s.y||s.x!==s.z){rejected.push({locationId:p.locationId,id:n.id,reason:'unsupported-native-pose-or-prefab'});continue;}
   if(!['centerX','centerZ','halfX','halfZ','minY','maxY'].every(k=>finite(n[k]))){rejected.push({locationId:p.locationId,id:n.id,reason:'missing-native-renderer-envelope'});continue;}
   const expected=shapeAt(r.y);
   const error=scale=>Math.max(Math.abs(n.halfX-expected.halfX*scale),Math.abs(n.halfZ-expected.halfZ*scale),Math.abs((n.maxY-n.minY)-expected.height*scale));
   const currentError=error(1),inheritedRootScaleError=error(s.x);
   if(currentError<=eps){unchanged.push({locationId:p.locationId,id:n.id,currentError});continue;}
   const recovered=inheritedRootScaleError>eps?historicalYaw(n,r.y,s.x):null;if(inheritedRootScaleError>eps&&!recovered){rejected.push({locationId:p.locationId,id:n.id,reason:'native-canopy-does-not-match-current-or-uniquely-exported-uniform-inherited-shape',currentError,inheritedRootScaleError,sourceScale:s.x});continue;}
   const oldYaw=recovered?.yaw??r.y,co=Math.cos(oldYaw),so=Math.sin(oldYaw),centre=t.sourceScaledRendererCentreXZ,oldCentre={x:s.x*(co*centre.x+so*centre.z),z:s.x*(-so*centre.x+co*centre.z)};if(Math.max(Math.abs(n.centerX-oldCentre.x),Math.abs(n.centerZ-oldCentre.z))>eps){rejected.push({locationId:p.locationId,id:n.id,reason:'legacy-renderer-alignment-does-not-match-measured-two-pose-law'});continue;}
   const old=structuredClone(n);const cc=Math.cos(r.y),ss=Math.sin(r.y);n.centerX=round(s.x*(cc*centre.x+ss*centre.z));n.centerZ=round(s.x*(-ss*centre.x+cc*centre.z));n.halfX=round(expected.halfX);n.halfZ=round(expected.halfZ);n.maxY=round(n.minY+expected.height);
   assert.equal(n.minY,old.minY);
   assert(resolveBase(row,n,support),'Derived renderer envelope must satisfy the unchanged strict root resolver');
   changed.push({locationId:p.locationId,id:n.id,before:old,after:structuredClone(n),sourceScale:s.x,sourceRowSHA256:digest(row),inheritedRootScaleError,currentError,historicalYawRecovery:recovered,currentCanonicalYaw:r.y,centreCorrection:{x:n.centerX-old.centerX,z:n.centerZ-old.centerZ},sourceDerived:true,newUnityMeasurement:false});
  }
 }
 delete catalog.sourceHash;catalog.sourceHash=digest(catalog);
 return{catalog,report:{schema:'roa.sourceDerivedPreservedStandingNativeBounds.v1',status:'SOURCE_DERIVED_CURRENT_CANOPY_BOUNDS',sourceLawSHA256:law,sourceYawExporterSHA256:exporter,templateSHA256:digest(t),changed,unchanged,rejected,sourceHeightQueries:0,nativeInvocations:0,currentNativeContactAccepted:false,savedSceneAccepted:false,worldAccepted:false}};
}
module.exports={buildCatalog,resolveBase,rebuildPreservedStandingBounds};
if(require.main===module){
 const fs=require('node:fs'),path=require('node:path'),[packetFile,optionsFile,output]=process.argv.slice(2);assert(output&&!fs.existsSync(output));const packet=JSON.parse(fs.readFileSync(packetFile,'utf8')),options=JSON.parse(fs.readFileSync(optionsFile,'utf8'));assert.equal(crypto.createHash('sha256').update(fs.readFileSync(packetFile)).digest('hex'),options.measurementSHA256);fs.writeFileSync(output,JSON.stringify(buildCatalog(packet,options))+'\n',{flag:'wx'});
}
