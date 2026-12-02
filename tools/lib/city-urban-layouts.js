'use strict';
// Pure authored XY migration. Terrain seating and native activation are separate
// consumers; a successful migration does not accept either of those systems.
const crypto=require('node:crypto');
const clone=value=>structuredClone(value);
const stable=value=>Array.isArray(value)?value.map(stable):value&&typeof value==='object'?Object.fromEntries(Object.keys(value).sort().map(k=>[k,stable(value[k])])):value;
const digest=value=>crypto.createHash('sha256').update(JSON.stringify(stable(value))).digest('hex');
const point=row=>row.surfaceSourcePosition||row.position;
function retiredPolicy(row,usage){
 const sourceTag={'retired-false-quay':'city-shore','retired-flooded-city-wall':'city-wall','procedural-road-marker':'city-street','retired-municipal-detail':'city-kit'}[usage?.kind];
 if(usage?.active!==false)return false;
 if(usage.kind==='procedural-road-marker'&&(row.model!=='roadTile'||row.nativeSupport!==true||usage.support!=='actual-road-surface'||usage.skipImportedVisual!==true||usage.dynamicGeometry!==true||usage.visualMode!=='procedural-conforming-road'))fail('URBAN_RETIREMENT_TYPE',row.id);
 if(!sourceTag||!row.tags?.includes(sourceTag)||!usage.tags?.includes('urban-retired')||row.entity||row.interactive||row.resource||row.resourceType)fail('URBAN_RETIREMENT_TYPE',row.id);
 return true;
}
function placeRow(source,row){
 const o=clone(source);o.position=clone(row.to.position);o.surfaceSourcePosition=clone(row.to.position);o.rotation=clone(row.to.rotation);delete o.surfacePlacement;
 if(row.to.surfacePlacement!==undefined){const p=row.to.surfacePlacement;if(source.entity?.kind!=='npc'||!finite(p?.x)||!finite(p?.z)||Object.keys(p).sort().join(',')!=='x,z')fail('URBAN_SERVICE_STANDING_POINT',row.id);o.surfacePlacement=clone(p);}
 o.tags=(o.tags||[]).slice();o.tags.push(...(row.usage.tags||[]).filter(t=>!o.tags.includes(t)));o.urbanPlacement=clone(row.usage);
 if(retiredPolicy(source,row.usage)){o.collision='none';delete o.collisionParts;o.vision={...(o.vision||{}),blocks:false};}
 return o;
}
const pose=row=>({position:clone(point(row)),rotation:clone(row.rotation||{x:0,y:0,z:0}),model:row.model||null,prefab:row.prefab||null,nativePrefab:row.nativePrefab||null,scale:clone(row.scale||{x:1,y:1,z:1})});
function fail(code,message){const error=new Error(code+': '+message);error.code=code;throw error;}
function objectGuard(row){const v=clone(row);v.position=clone(point(row));delete v.surfaceSourcePosition;delete v.surfacePlacement;return digest(v);}
function graphGuard(zone){return digest({id:zone.id,col:zone.col,row:zone.row,city:zone.city,edges:zone.edges});}
const finite=value=>typeof value==='number'&&Number.isFinite(value);
const tile=v=>(v-1)/2+40;
const metre=v=>(v-40+.5)*2;
// World-point x/z remain precise. Their paired tile fields are integer cell
// indices read by Unity TileCoord, unlike continuous cityPlan tile positions.
const worldPointTile=v=>Math.max(0,Math.min(79,Math.floor(v/2+40)));
function assertRootWorldPointTiles(definition){
 for(const key of ['spawn','respawn','entry','entryFromWorld','entryFromWasteland','entryFromEast','entryFromNorth','entryFromSouth','entryFromWest','migrationArrival','exit']){const p=definition[key];if(p&&(Object.hasOwn(p,'tx')||Object.hasOwn(p,'tz'))&&(!Number.isInteger(p.tx)||!Number.isInteger(p.tz)))fail('URBAN_WORLD_POINT_TILE_INTEGER',key);}
 const p=definition.surfaceSource?.spawn;if(p&&(!Number.isInteger(p.tx)||!Number.isInteger(p.tz)))fail('URBAN_WORLD_POINT_TILE_INTEGER','surfaceSource.spawn');
}
const opposite={east:'west',west:'east',north:'south',south:'north'};
function terminal(zone,side,extent=80){const e=zone.edges[side];if(!e?.open)return null;return{x:side==='west'?-extent:side==='east'?extent:(e.along-.5)*160,z:side==='south'?-extent:side==='north'?extent:(e.along-.5)*160,to:e.to,side};}
function valueAt(object,parts){let p=object;for(const k of parts){if(p===undefined||p===null||!Object.hasOwn(p,k))fail('URBAN_REFERENCE_MISSING',parts.join('.'));p=p[k];}return p;}
function setAt(object,parts,value){let p=object;for(const k of parts.slice(0,-1)){if(!p||!Object.hasOwn(p,k))fail('URBAN_REFERENCE_MISSING',parts.join('.'));p=p[k];}p[parts.at(-1)]=clone(value);}
function metadataGuard(definition){const d=clone(definition);delete d.objects;delete d.sectorSurfaceVersion;delete d.cityUrbanLayout;delete d.revision;delete d.updatedAt;return digest(d);}
function assertKnownSpatialReferences(definition){
 const rootPoints=new Set(['spawn','respawn','entry','entryFromWorld','entryFromWasteland','entryFromEast','entryFromNorth','entryFromSouth','entryFromWest','migrationArrival','exit']);
 function walk(v,parts){if(!v||typeof v!=='object')return;if(parts[0]==='objects'&&parts[2]==='surfacePlacement')return;const path=parts.join('.');if((finite(v.x)&&finite(v.z))||(finite(v.tx)&&finite(v.tz))){const object=parts[0]==='objects',local=object&&(parts.length===3&&['position','surfaceSourcePosition','rotation','scale','footprint'].includes(parts[2])||parts[2]==='collisionParts'&&['center','size'].includes(parts.at(-1))||parts.length===4&&parts[2]==='placement'&&parts[3]==='cells');const known=parts.length===1&&rootPoints.has(path)||path==='surfaceSource.spawn'||/^unitySpawns\.\d+\.position$/.test(path)||/^cityPlan\.(plaza|board|dispatcher|medic)$/.test(path)||/^cityPlan\.bank\.(door|storage|auction)$/.test(path)||/^cityPlan\.market\.traders\.\d+$/.test(path)||/^cityPlan\.workshop\.(repair|benches\.\d+)$/.test(path)||/^cityPlan\.(homes|plots|gates)\.\d+$/.test(path);if(!local&&!known)fail('URBAN_UNBOUND_SPATIAL_REFERENCE',path);}
  if(parts[0]==='objects'&&parts[2]==='surfacePlacement')return;
  for(const[k,w]of Object.entries(v))if(w&&typeof w==='object')walk(w,parts.concat(k));
 }walk(definition,[]);
}
function rectOverlap(a,b,margin=0){return Math.abs(a.x-b.x)<a.halfX+b.halfX+margin-1e-7&&Math.abs(a.z-b.z)<a.halfZ+b.halfZ+margin-1e-7;}
function pointSegmentDistance(x,z,a,b){const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz||1)));return Math.hypot(x-a.x-t*dx,z-a.z-t*dz);}
function pointRectDistance(x,z,r){return Math.hypot(Math.max(0,Math.abs(x-r.x)-r.halfX),Math.max(0,Math.abs(z-r.z)-r.halfZ));}
function segmentRectDistance(a,b,r){
 let lo=0,hi=1;const dx=b.x-a.x,dz=b.z-a.z;
 for(const [p,q]of [[-dx,a.x-r.x+r.halfX],[dx,r.x+r.halfX-a.x],[-dz,a.z-r.z+r.halfZ],[dz,r.z+r.halfZ-a.z]]){if(Math.abs(p)<1e-12){if(q<0){lo=2;break;}}else{const t=q/p;if(p<0)lo=Math.max(lo,t);else hi=Math.min(hi,t);}}
 if(lo<=hi&&lo<=1&&hi>=0)return 0;
 return Math.min(pointRectDistance(a.x,a.z,r),pointRectDistance(b.x,b.z,r),...[-1,1].flatMap(x=>[-1,1].map(z=>pointSegmentDistance(r.x+x*r.halfX,r.z+z*r.halfZ,a,b))));
}
function projectedBounds(row){
 const b=row.nativeBounds,p=row.to.position,angle=row.to.rotation.y-row.from.rotation.y,c=Math.cos(angle),s=Math.sin(angle);
 if(b?.kind==='nonrendered-hazard')return null;
 if(row.usage?.kind==='procedural-road-marker'&&row.usage.dynamicGeometry===true&&row.usage.visualMode==='procedural-conforming-road'&&row.usage.skipImportedVisual===true)return null;
 if(!b||![b.centerX,b.centerZ,b.halfX,b.halfZ].every(finite)||!(b.halfX>0&&b.halfZ>0))fail('URBAN_NATIVE_BOUNDS_REQUIRED',row.id);
 return{x:p.x+b.centerX*c+b.centerZ*s,z:p.z-b.centerX*s+b.centerZ*c,halfX:Math.abs(c)*b.halfX+Math.abs(s)*b.halfZ,halfZ:Math.abs(s)*b.halfX+Math.abs(c)*b.halfZ};
}
function validateSpatialProposal(city){
 const holds=[],rows=new Map(city.objects.map(o=>[o.id,o])),parcels=city.parcels||[];
 if(parcels.length!==32||new Set(parcels.map(p=>p.id)).size!==32)fail('URBAN_PLOT_COUNT',city.id);
 const segments=(city.roadReservations||[]).flatMap(r=>r.points.slice(1).map((b,i)=>({a:r.points[i],b,halfWidth:r.halfWidth,id:r.id})));
 for(const p of parcels){if(![p.x,p.z,p.halfX,p.halfZ].every(finite)||p.halfX!==7||p.halfZ!==7)fail('URBAN_PLOT_ENVELOPE',p.id);if(Math.abs(p.x)+7>74||Math.abs(p.z)+7>74)fail('URBAN_PLOT_OUTSIDE',p.id);
  if(rectOverlap(p,city.bankEnvelope,2))fail('URBAN_PLOT_BANK_OVERLAP',p.id);
  if(rectOverlap(p,city.pedestrianHub,1))fail('URBAN_PLOT_HUB_OVERLAP',p.id);
  for(const s of segments)if(segmentRectDistance(s.a,s.b,p)<s.halfWidth-1e-6)fail('URBAN_PLOT_ROAD_OVERLAP',p.id+'/'+s.id);
  for(const h of city.hazardReservations||[])if(pointRectDistance(h.x,h.z,p)<h.radius-1e-6)fail('URBAN_PLOT_HAZARD_OVERLAP',p.id+'/'+h.id);
 }
 for(let i=0;i<parcels.length;i++)for(let j=0;j<i;j++)if(rectOverlap(parcels[i],parcels[j],2))fail('URBAN_PLOT_OVERLAP',parcels[i].id+'/'+parcels[j].id);
 const active=[];for(const row of rows.values()){
  if(typeof row.usage?.active!=='boolean')fail('URBAN_USAGE_REQUIRED',row.id);
  if(!row.usage.active)continue;
  const b=projectedBounds(row);if(!b)continue;
  if(Math.abs(b.x)+b.halfX>80.001||Math.abs(b.z)+b.halfZ>80.001)fail('URBAN_OBJECT_OUTSIDE',row.id);
  if(row.usage.ownerParcel){const p=parcels.find(p=>p.id===row.usage.ownerParcel);if(!p)fail('URBAN_OWNER_PARCEL',row.id);if(Math.abs(b.x-p.x)+b.halfX>7.05||Math.abs(b.z-p.z)+b.halfZ>7.05)fail('URBAN_PARCEL_ASSET_OUTSIDE',row.id);}
  if(row.usage.kind==='municipal-object'){
   for(const p of parcels)if(rectOverlap(b,p,.25))fail('URBAN_MUNICIPAL_PARCEL_OVERLAP',row.id+'/'+p.id);
   for(const s of segments)if(segmentRectDistance(s.a,s.b,b)<s.halfWidth-1e-6)fail('URBAN_MUNICIPAL_ROAD_OVERLAP',row.id+'/'+s.id);
  }
  active.push({row,b});
 }
 const municipal=active.filter(a=>a.row.usage.kind==='municipal-object');
 for(let i=0;i<municipal.length;i++)for(let j=0;j<i;j++){const a=municipal[i],b=municipal[j];if(rectOverlap(a.b,b.b,.25)&&a.row.usage.cluster!==b.row.usage.cluster)fail('URBAN_MUNICIPAL_OVERLAP',a.row.id+'/'+b.row.id);}
 if(city.objects.some(o=>!o.usage.active))holds.push('Native and server consumers must honour explicit urbanPlacement.active before this source candidate is generated or served.');
 holds.push('Macro terrain seating, native collision/path access, measured vehicle turning sweeps, wet exclusion and PC/mobile visual critique remain required.');
 return{schema:'roa.cityUrbanSpatialProposal.v1',status:'XY_ENVELOPES_ONLY',parcels:32,sourceObjects:rows.size,activeStaticObjects:active.length,retiredObjects:city.objects.filter(o=>!o.usage.active).length,dynamicGeometryObjects:city.objects.filter(o=>o.usage.dynamicGeometry===true).length,roadReservationHalfWidth:6,holds,nativeAccepted:false,terrainAccepted:false};
}
function assertGraph(city,graph){
 const zone=graph?.zones?.find(z=>z.id===city.zoneId);if(!zone||zone.city!==city.id||graphGuard(zone)!==city.source.graphSHA256)fail('URBAN_GRAPH_STALE',city.id);
 for(const [side,e]of Object.entries(zone.edges||{}).filter(([,e])=>e.open)){const neighbor=graph.zones.find(z=>z.id===e.to);if(!neighbor?.edges?.[opposite[side]]?.open||neighbor.edges[opposite[side]].to!==zone.id)fail('URBAN_GRAPH_RECIPROCITY',city.id+'/'+side);}
 return zone;
}
function applyUrbanLayout(definition,plan,{cityId=definition.id,graph}={}){
 if(plan?.schema!=='roa.cityUrbanLayouts.v1'||!Array.isArray(plan.cities))fail('URBAN_SCHEMA','city layout plan required');
 const city=plan.cities.find(c=>c.id===cityId);if(!city||definition.id!==cityId||definition.map?.width!==160||definition.map?.depth!==160)fail('URBAN_CITY_MISMATCH',cityId);
 assertKnownSpatialReferences(definition);
 const zone=assertGraph(city,graph),layoutSHA256=digest(city),already=definition.cityUrbanLayout?.layoutSHA256===layoutSHA256;
 if(metadataGuard(definition)!==(already?city.resultMetadataSHA256:city.source.metadataSHA256))fail('URBAN_METADATA_STALE',cityId);
 if(new Set(definition.objects.map(o=>o.id)).size!==definition.objects.length||definition.objects.length!==city.objects.length)fail('URBAN_SOURCE_OBJECT_SET',cityId);
 const byId=new Map(definition.objects.map(o=>[o.id,o]));
 for(const row of city.objects){const o=byId.get(row.id);if(!o)fail('URBAN_SOURCE_OBJECT_MISSING',row.id);if(already){if(objectGuard(o)!==row.resultGuard)fail('URBAN_APPLIED_OBJECT_CHANGED',row.id);}else if(objectGuard(o)!==row.sourceGuard)fail('URBAN_SOURCE_OBJECT_STALE',row.id);}
 for(const row of city.objects)if(row.usage.dynamicGeometry===true&&!(row.from.model==='roadTile'&&byId.get(row.id).tags?.includes('city-street')&&row.usage.kind==='procedural-road-marker'&&row.usage.skipImportedVisual===true))fail('URBAN_DYNAMIC_GEOMETRY_TYPE',row.id);
 const spatial=validateSpatialProposal(city);
 if(already)return{definition:clone(definition),report:{...spatial,cityId,layoutSHA256,changedObjects:[],changedReferences:[],idempotent:true}};
 const next=clone(definition),changes=[];
 for(const row of city.objects){const index=next.objects.findIndex(o=>o.id===row.id),before=pose(next.objects[index]),o=placeRow(next.objects[index],row);next.objects[index]=o;
  if(objectGuard(o)!==row.resultGuard)fail('URBAN_OBJECT_RESULT',row.id);
  if(digest(before)!==digest(pose(o)))changes.push({id:o.id,from:before.position,to:clone(o.position),rotationFrom:before.rotation,rotationTo:clone(o.rotation)});
 }
 const referenceChanges=[];for(const edit of city.referenceEdits){const old=valueAt(next,edit.path);if(digest(old)!==edit.fromGuard)fail('URBAN_REFERENCE_STALE',edit.path.join('.'));setAt(next,edit.path,edit.value);referenceChanges.push(edit.path.join('.'));}
 if(metadataGuard(next)!==city.resultMetadataSHA256)fail('URBAN_REFERENCE_RESULT',cityId);
 assertRootWorldPointTiles(next);
 // Global IDs, source order and economic/quest payloads are never recreated.
 if(digest(next.objects.map(o=>o.id))!==digest(definition.objects.map(o=>o.id)))fail('URBAN_ID_CHANGED',cityId);
 for(const o of next.objects){const old=byId.get(o.id),retired=retiredPolicy(old,o.urbanPlacement);for(const key of ['model','prefab','nativePrefab','scale','entity','interactive','footprint','collisionParts','collision','role','worldRevision'])if(!(retired&&(key==='collision'||key==='collisionParts'&&o.collisionParts===undefined))&&digest(o[key]??null)!==digest(old[key]??null))fail('URBAN_PROTECTED_METADATA_CHANGED',o.id+'/'+key);}
 const gates=next.cityPlan?.gates||[];for(const [side,e]of Object.entries(zone.edges).filter(([,e])=>e.open))if(gates.find(g=>g.dir===side)?.to!==e.to)fail('URBAN_GATE_TARGET',cityId+'/'+side);
 next.cityUrbanLayout={schema:'roa.cityUrbanApplied.v1',layoutId:city.layoutId,layoutSHA256,sourceObjectSHA256:city.source.objectsSHA256,terrainAccepted:false,nativeAccepted:false};
 return{definition:next,report:{...spatial,cityId,layoutSHA256,changedObjects:changes,changedReferences:referenceChanges,idempotent:false}};
}
module.exports={applyUrbanLayout,validateSpatialProposal,objectGuard,metadataGuard,graphGuard,projectedBounds,segmentRectDistance,pointRectDistance,rectOverlap,digest,pose,terminal,tile,metre,worldPointTile,assertRootWorldPointTiles,assertKnownSpatialReferences,placeRow};

// Finite authored repair after the original city migration. Native asset size,
// terrain seating, all other city rows and the legacy migration guards remain.
function applyRelayNativeFittedBoundary(definition){
 if(definition?.id!=='relayStation')throw new Error('Fitted boundary requires relayStation source');
 const next=clone(definition),ids=['wall_26','wall_27','wall_east_lower_infill_0','wall_28','wall_29','wall_3','wall_30','wall_31','wall_east_lower_infill_1','wall_32','wall_33'];
 const oldIds=ids.filter(id=>!id.includes('infill')),newIds=ids.filter(id=>id.includes('infill')),byId=new Map(next.objects.map(o=>[o.id,o]));
 if(byId.size!==next.objects.length)throw new Error('Duplicate fitted boundary source object');
 const present=newIds.filter(id=>byId.has(id));if(present.length!==0&&present.length!==2)throw new Error('Partial fitted boundary infill source');
 for(const id of oldIds){const o=byId.get(id);if(!o||o.model!=='scrapWallSegment'||o.prefab!=='scrap_wall_segment'||o.scale?.x!==1||o.scale?.y!==1||o.scale?.z!==1||o.rotation?.x!==0||o.rotation?.z!==0||o.urbanPlacement?.active!==true||o.urbanPlacement?.kind!=='dry-boundary-wall'||o.urbanPlacement?.support!=='individual-terrain-contact'||o.collision!=='solid')throw new Error('Unknown fitted boundary native source '+id);}
 const template=clone(byId.get('wall_27'));
 for(const id of newIds)if(!byId.has(id)){const o=clone(template);o.id=id;next.objects.push(o);byId.set(id,o);}
 const southDX=(77.5-74.975)/2,northDX=.75;let low=southDX,high=7.2;
 for(let i=0;i<100;i++){const p=(low+high)/2,total=7*p+2*Math.sqrt(p*p-southDX*southDX)+2*Math.sqrt(p*p-northDX*northDX);if(total<64.975)low=p;else high=p;}
 const pitch=(low+high)/2,southDZ=Math.sqrt(pitch*pitch-southDX*southDX),northDZ=Math.sqrt(pitch*pitch-northDX*northDX),points=[{x:74.975,z:-75.775}];
 for(let i=0;i<2;i++)points.push({x:points.at(-1).x+southDX,z:points.at(-1).z+southDZ});
 for(let i=0;i<7;i++)points.push({x:77.5,z:points.at(-1).z+pitch});
 for(let i=0;i<2;i++)points.push({x:points.at(-1).x-northDX,z:points.at(-1).z+northDZ});
 for(let i=0;i<ids.length;i++){const o=byId.get(ids[i]),a=points[i],b=points[i+1];o.position={x:(a.x+b.x)/2,y:0,z:(a.z+b.z)/2};o.surfaceSourcePosition=clone(o.position);o.rotation={x:0,y:Math.atan2(b.z-a.z,a.x-b.x),z:0};delete o.surfacePlacement;o.collisionParts=[{center:{x:0,z:0},size:{x:6.2,z:.66}}];o.tags=[...(o.tags||[]).filter(t=>t!=='urban-native-fitted-boundary'),'urban-native-fitted-boundary'];}
 if(!Array.isArray(next.surfaceSource?.objectOrder))throw new Error('Missing fitted boundary canonical source order');
 for(const id of newIds)if(!next.surfaceSource.objectOrder.includes(id))next.surfaceSource.objectOrder.push(id);
 if(next.objects.filter(o=>o.tags?.includes('urban-native-fitted-boundary')).map(o=>o.id).sort().join('|')!==ids.slice().sort().join('|'))throw new Error('Fitted boundary tag escaped the eleven authored rows');
 return applyRelayNativeThreeWallPose(next);
}
module.exports.applyRelayNativeFittedBoundary=applyRelayNativeFittedBoundary;

// Finite pose continuation of three existing boundary modules; no model resizing.
function applyRelayNativeThreeWallPose(definition){
 if(definition?.id!=='relayStation')throw new Error('Three-wall pose requires relayStation source');
 const next=clone(definition),specs=[{"id":"wall_0","metadataSHA256":"090b3014769e2819c7e53b17fb122bc7194cf9e037ae9926d33571f99ebc10c9","previousPosition":{"x":-72,"y":0,"z":76},"previousRotation":{"x":0,"y":0,"z":0},"position":{"x":-71.7,"y":0,"z":76.9},"rotation":{"x":0,"y":0,"z":0}},{"id":"wall_7","metadataSHA256":"f8819c2676f2af1341948d3e338330e5e834296b4175c24d797aa6660deb3813","previousPosition":{"x":-76,"y":0,"z":-14.399999999999988},"previousRotation":{"x":0,"y":1.5707963267948966,"z":0},"position":{"x":-76.9,"y":0,"z":-14.699999999999989},"rotation":{"x":0,"y":1.5707963267948966,"z":0}},{"id":"wall_8","metadataSHA256":"0a8e0769bde3d455fe981efd975f06616db44a6745e17e7473fde393ec42da6d","previousPosition":{"x":-76,"y":0,"z":7.200000000000013},"previousRotation":{"x":0,"y":1.5707963267948966,"z":0},"position":{"x":-76,"y":0,"z":10.798993879162195},"rotation":{"x":0,"y":1.2707963267948965,"z":0}}];
 const byId=new Map(next.objects.map(o=>[o.id,o]));if(byId.size!==next.objects.length)throw new Error('Duplicate three-wall source object');
 for(const spec of specs){const o=byId.get(spec.id);if(!o)throw new Error('Missing three-wall source '+spec.id);const core=clone(o);for(const key of['position','surfaceSourcePosition','rotation'])delete core[key];
  if(digest(core)!==spec.metadataSHA256||digest(o.surfaceSourcePosition)!==digest(o.position)||![spec.previousPosition,spec.position].some(v=>digest(v)===digest(o.position))||![spec.previousRotation,spec.rotation].some(v=>digest(v)===digest(o.rotation)))throw new Error('Unknown three-wall native source '+spec.id);
  o.position=clone(spec.position);o.surfaceSourcePosition=clone(spec.position);o.rotation=clone(spec.rotation);
 }return next;
}
module.exports.applyRelayNativeThreeWallPose=applyRelayNativeThreeWallPose;
