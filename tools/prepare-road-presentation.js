'use strict';

// External draft only. This tool never changes authored definitions or their
// native source version, and it cannot approve or install a presentation.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const layout=require('./lib/road-cleanup-layout');
const navigation=require('../src/server/road-presentation-navigation');
const root=path.resolve(__dirname,'..');
const distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
const pointKey=p=>p.x.toFixed(6)+','+p.z.toFixed(6);
const pair=(a,b)=>[a,b].sort().join('\0');

function prepareProfile(profile,definition,edits){
 assert(definition.zone?.nav,'Missing loc.zone.nav '+definition.id);
 const original=definition.zone.nav,nav=structuredClone(original),byId=new Map(nav.nodes.map(n=>[n.id,n]));
 const removed=new Set(),deletedPairs=new Set(),actions=[],pendingConnectors=[];
 const changed=new Map(edits.map(edit=>[edit.roadId,edit]));
 for(const[id]of changed){
  for(const node of nav.nodes)if(node.id.startsWith('surface_'+id+'_')||node.id.startsWith('network_'+id+'_'))removed.add(node.id);
  if(id.startsWith('gate_'))for(const p of [['hub',id],['hub',id+'_turn'],[id+'_turn',id]])deletedPairs.add(pair(...p));
  else if(id.startsWith('site_')){const place='place_'+id.slice(5);for(const p of [[place,place+'_turn'],['hub',place+'_turn'],['hub',place]])deletedPairs.add(pair(...p));}
 }
 nav.nodes=nav.nodes.filter(n=>!removed.has(n.id));nav.links=nav.links.filter(l=>!l.some(id=>removed.has(id))&&!deletedPairs.has(pair(...l)));
 const links=new Set(nav.links.map(l=>pair(...l))),coordinates=new Map();
 for(const node of nav.nodes)if(Number.isFinite(node.x)&&Number.isFinite(node.z)&&!coordinates.has(pointKey(node)))coordinates.set(pointKey(node),node.id);
 const step=definition.grid?.step||2;
 function node(q,id){const key=pointKey(q);if(coordinates.has(key))return coordinates.get(key);assert(!byId.has(id),'Duplicate new navigation ID '+id);const n={id,x:q.x,z:q.z,tx:(q.x+profile.width/2)/step,tz:(q.z+profile.depth/2)/step};nav.nodes.push(n);byId.set(id,n);coordinates.set(key,id);return id;}
 function edge(a,b){if(a===b)return;const key=pair(a,b);if(!links.has(key)){nav.links.push([a,b]);links.add(key);}}
 function chain(ps,id){const ids=ps.map((q,i)=>node(q,'presentation_'+id+'_'+i));for(let i=1;i<ids.length;i++)edge(ids[i-1],ids[i]);return ids;}
 function nearest(q,ps){let best;for(let i=1;i<ps.length;i++){const hit=layout.project(q,ps[i-1],ps[i]);if(!best||hit.distance<best.distance)best={...hit,index:i};}return best;}
 for(const edit of edits){
  const old=profile.roads.find(r=>r.id===edit.roadId);assert(old);
  if(!edit.roadId.startsWith('gate_')&&!edit.roadId.startsWith('site_')){
   actions.push({roadId:edit.roadId,status:'retain-no-existing-semantic-route-chain',reason:'This authored arterial has no directly owned semantic chain; existing unrelated services remain unchanged.'});continue;
  }
  const ps=edit.points.map(q=>({...q})),oldPoints=layout.points(old);assert(distance(ps[0],oldPoints[0])<1e-6&&distance(ps.at(-1),oldPoints.at(-1))<1e-6);
  const start=nav.nodes.find(n=>n.id==='hub');assert(start&&distance(start,ps[0])<.01,'Route does not start at unchanged semantic hub '+edit.roadId);
  let endId=edit.roadId;
  if(edit.roadId.startsWith('site_')){
   endId='place_'+edit.roadId.slice(5);const connector=old.motorArrival?.walkingConnector?.points;
   assert(connector?.length>1,'Site route requires its retained authored walking connector');
   const ordered=distance(connector[0],ps.at(-1))<distance(connector.at(-1),ps.at(-1))?connector:connector.slice().reverse();
   assert(distance(ordered[0],ps.at(-1))<.01,'Site connector detached from retained arrival');ps.push(...ordered.slice(1));
  }
  const end=byId.get(endId);assert(end&&distance(end,ps.at(-1))<.01,'Route changed semantic destination '+endId);
  // Keep other service destinations and their old authored access. Generated
  // turn anchors with service links join the new strip through explicit draft
  // connectors, which require actual native acceptance before activation.
  const turn=byId.get(edit.roadId.startsWith('gate_')?edit.roadId+'_turn':endId+'_turn'),joins=[];
  if(turn&&nav.links.some(l=>l.includes(turn.id))){
   let hit=nearest(turn,ps),accessPoints=[{x:turn.x,z:turn.z},hit.point],sourceGeometry=null;
   // A long shortcut to the newly shared strip would create a fresh footpath
   // across ungraded soil. A service anchor already on its original gate tail
   // instead keeps that exact existing access to the unchanged destination.
   if(hit.distance>8&&edit.roadId.startsWith('gate_')){const sourceHit=nearest(turn,oldPoints);if(sourceHit.distance<.01){const retained=oldPoints.slice(sourceHit.index).filter((q,i)=>i>0||distance(q,turn)>.00001);accessPoints=[{x:turn.x,z:turn.z},...retained.map(q=>({...q}))];hit={point:ps.at(-1),index:ps.length-1,distance:0};sourceGeometry={kind:'literal-baseline-gate-tail',roadId:old.id,sourceRoadSHA256:layout.digest(old),sourceTailFirstIndex:sourceHit.index,sourceTailSHA256:layout.digest(oldPoints.slice(sourceHit.index))};}}
   const length=accessPoints.slice(1).reduce((sum,q,i)=>sum+distance(accessPoints[i],q),0);
   if(length>.01)pendingConnectors.push({roadId:edit.roadId,anchorId:turn.id,kind:'navigation-only-existing-service-foot-access',from:{x:turn.x,z:turn.z},to:hit.point,points:accessPoints,lengthMetres:length,halfWidth:.48,parentRoadHalfWidth:old.halfWidth,body:{radius:.48,height:1.8,source:'RoaPlayerController.AuthoritativeCollisionRadius + RoaGameBootstrap.PlayerHeight'},sourceGeometry,nativeAccepted:false});joins.push({turn,hit,accessPoints});
  }
  for(const j of joins.slice().sort((a,b)=>b.hit.index-a.hit.index))if(!ps.some(q=>distance(q,j.hit.point)<.000001))ps.splice(j.hit.index,0,j.hit.point);
  const ids=chain(ps,edit.roadId);edge(start.id,ids[0]);edge(ids.at(-1),end.id);
  for(const j of joins){const accessIds=chain(j.accessPoints,'access_'+edit.roadId);edge(j.turn.id,accessIds[0]);edge(accessIds.at(-1),node(j.hit.point,'presentation_join_'+edit.roadId));}
  actions.push({roadId:edit.roadId,status:'replace-derived-route-chain',from:start.id,to:endId,controls:ps.length});
 }
 // Every untouched semantic node, including all gates and service targets,
 // retains its exact authored position and metadata.
 const retained=original.nodes.filter(n=>!removed.has(n.id));for(const n of retained)assert.deepEqual(byId.get(n.id),n);
 const ids=new Set(nav.nodes.map(n=>n.id));assert.equal(ids.size,nav.nodes.length);assert(nav.links.every(l=>l.every(id=>ids.has(id))));
 return{nav,actions,pendingConnectors,removedGeneratedNodes:removed.size,removedDerivedLinks:original.links.length-nav.links.filter(l=>original.links.some(o=>pair(...o)===pair(...l))).length,semanticNodesRetained:retained.length};
}

function prepare({work='D:/FOnline-work-runtime/world-road-cleanup',draftFile=path.join(work,'road-presentation-layouts.draft.json')}={}){
 assert(path.isAbsolute(work)&&path.relative(root,work).startsWith('..'),'Output must be external');
 const catalog=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-surfaces.json'),'utf8')),sidecar=JSON.parse(fs.readFileSync(draftFile,'utf8'));
 const profiles=[];
 for(const row of sidecar.profiles){const p=catalog.profiles.find(p=>p.zoneId===row.zoneId);layout.presentationRoads(p,sidecar,catalog.sourceHash,{allowDraft:true});const definition=JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored',row.locationId+'.json'),'utf8'));const result=prepareProfile(p,definition,row.routes);profiles.push({zoneId:row.zoneId,locationId:row.locationId,baseRuntimeProfileSHA256:row.baseRuntimeProfileSHA256,baseZoneNavSHA256:layout.digest(definition.zone.nav),navSHA256:layout.digest(result.nav),...result});}
 const result={schema:'roa.roadPresentationNavigation.v1',sourceCatalogHash:catalog.sourceHash,roadPresentationSHA:sidecar.roadPresentationSHA,profiles,approval:{state:'draft',nativeAccepted:false}};result.navigationPresentationSHA=navigation.digest(navigation.payload(result));navigation.createRegistry(sidecar,result,{allowDraft:true});fs.writeFileSync(path.join(work,'road-presentation-navigation.draft.json'),JSON.stringify(result,null,2)+'\n');return result;
}
function checkAcceptance(sidecar,nav,scoped,runtime,grounded){
 const errors=[],need=(ok,why)=>{if(!ok)errors.push(why);};
 try{navigation.createRegistry(sidecar,nav,{allowDraft:true});}catch(error){errors.push(error.message);}
 const routes=sidecar.profiles.reduce((n,p)=>n+p.routes.length,0),connectors=nav.profiles.reduce((n,p)=>n+p.pendingConnectors.length,0);
 need(scoped?.schema==='roa.scopedRoadNativeEligibility.v1','scoped native schema');
 need(scoped?.roadPresentationSHA===sidecar.roadPresentationSHA&&scoped?.navigationPresentationSHA===nav.navigationPresentationSHA,'native layout/navigation bindings');
 need(scoped?.sourceCatalogHash===sidecar.sourceCatalogHash,'native baseline binding');
 need(scoped?.status==='ELIGIBLE_FOR_RUNTIME'&&scoped?.newFootprint?.status==='PASS'&&scoped?.pairedBoundaries?.status==='PASS','new footprint or paired boundary proof');
 need(scoped?.coverage?.profiles===sidecar.profiles.length&&scoped?.coverage?.routes===routes&&scoped?.coverage?.navigationConnectors===connectors,'complete scoped native coverage');
 need(scoped?.retainedDesignLimitations?.vehicleEngineeringAcceptanceClaimed===false,'legacy vehicle limits must remain explicit');
 function sameIds(actual,expected,label){need(Array.isArray(actual)&&new Set(actual.map(r=>r.roadId||r.bridgeId)).size===actual.length,label+' duplicate/missing rows');need(layout.digest((actual||[]).map(r=>r.roadId||r.bridgeId).sort())===layout.digest(expected.slice().sort()),label+' exact inventory');}
 function walks(row,label){need(row?.status==='PASS',label+' physical walking');need(row?.walks?.length===6&&row.walks.every(w=>w.complete===true&&Number.isFinite(w.maximumFeetFloorError)&&w.maximumFeetFloorError<.3),label+' six actual capsule walks');if(row?.walks){need(new Set(row.walks.map(w=>String(w.offset)+'/'+String(w.reverse))).size===6,label+' distinct lane/direction walks');}}
 for(const p of sidecar.profiles){const n=nav.profiles.find(n=>n.zoneId===p.zoneId),s=scoped?.profiles?.find(s=>s.zoneId===p.zoneId),r=runtime.find(r=>r.locationId===p.locationId),ids=p.routes.map(r=>r.roadId),access=n.pendingConnectors.map(c=>'navigation_connector:'+c.roadId+':'+c.anchorId);
  sameIds(s?.routes,ids,p.zoneId+' native routes');sameIds(s?.connectors,access,p.zoneId+' native connectors');need([...(s?.routes||[]),...(s?.connectors||[])].every(r=>r.status==='PASS'&&r.blockers?.length===0),p.zoneId+' scoped blockers');
  need(r?.schema==='roa.actualRuntimeRoadCapsuleWalk.v1'&&r?.preparedRuntimeLoaded===true&&r?.status==='PASS',p.zoneId+' actual prepared runtime');need(r?.layoutRevision===sidecar.roadPresentationSHA&&r?.navigationRevision===nav.navigationPresentationSHA,p.zoneId+' runtime bindings');need(r?.playerHeight===1.8&&r?.playerRadius===.48,p.zoneId+' authoritative body');
  sameIds(r?.routes,ids,p.zoneId+' runtime routes');sameIds(r?.connectors,access,p.zoneId+' runtime connectors');for(const row of [...(r?.routes||[]),...(r?.connectors||[])]){need(row.functionalFirstEndpointUnchanged===true&&row.functionalLastEndpointUnchanged===true,p.zoneId+'/'+row.roadId+' endpoints');walks(row,p.zoneId+'/'+row.roadId);}
 }
 for(const locationId of [...new Set((sidecar.groundedBridges||[]).map(b=>b.locationId))]){const expected=sidecar.groundedBridges.filter(b=>b.locationId===locationId).map(b=>b.bridgeId),r=grounded.find(r=>r.locationId===locationId);need(r?.schema==='roa.actualGroundedRoadCapsuleWalk.v1'&&r?.sourceProfileIdsAndPhysicsRetained===true&&r?.layoutRevision===sidecar.roadPresentationSHA&&r?.status==='PASS',locationId+' grounded runtime binding');sameIds(r?.bridges,expected,locationId+' grounded inventory');for(const b of r?.bridges||[])walks(b,locationId+'/'+b.bridgeId);}
 return{schema:'roa.roadPresentationScopedAcceptance.v1',passed:errors.length===0,errors,sourceCatalogHash:sidecar.sourceCatalogHash,roadPresentationSHA:sidecar.roadPresentationSHA,navigationPresentationSHA:nav.navigationPresentationSHA,coverage:{profiles:sidecar.profiles.length,routes,navigationConnectors:connectors,groundedBridgeOwners:new Set((sidecar.groundedBridges||[]).map(b=>b.locationId)).size},scope:'logical pedestrian road presentation with strict new-footprint and actual capsule walking/boundary checks',legacyVehicleEngineeringAccepted:false,retainedDesignLimitations:scoped?.retainedDesignLimitations||null};
}
function check({work='D:/FOnline-work-runtime/world-road-cleanup',scopedNativeFile=path.join(work,'scoped-native-eligibility.json'),runtimeDirectory=path.join(work,'runtime-after')}={}){
 assert(path.isAbsolute(work)&&path.relative(root,work).startsWith('..'),'Acceptance outputs must remain external; canonical publication is separate');
 const crypto=require('node:crypto'),sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex'),files=[];
 function read(file){assert(fs.existsSync(file),'Missing actual proof '+file);files.push({file,SHA256:sha(file)});return JSON.parse(fs.readFileSync(file,'utf8'));}
 const sidecar=read(path.join(work,'road-presentation-layouts.draft.json')),nav=read(path.join(work,'road-presentation-navigation.draft.json')),scoped=read(scopedNativeFile),runtime=sidecar.profiles.map(p=>read(path.join(runtimeDirectory,p.locationId+'.road-movement.json'))),grounded=[...new Set((sidecar.groundedBridges||[]).map(b=>b.locationId))].map(id=>read(path.join(runtimeDirectory,id+'.grounded-road-movement.json')));
 const nativeFile=path.join(work,'candidate-native-movement.json'),boundaryFile=path.join(work,'candidate-boundary-native.json');assert.equal(sha(nativeFile),scoped.nativeReportSHA256,'Scoped native report changed');assert.equal(sha(boundaryFile),scoped.boundaryReportSHA256,'Scoped boundary report changed');files.push({file:nativeFile,SHA256:sha(nativeFile)},{file:boundaryFile,SHA256:sha(boundaryFile)});
 const native=JSON.parse(fs.readFileSync(nativeFile,'utf8'));assert.equal(native.schema,'roa.actualNativeRoadCandidateEligibility.v1');assert.equal(native.layoutRevision,sidecar.roadPresentationSHA);assert.equal(native.navigationRevision,nav.navigationPresentationSHA);assert.equal(native.thresholds.maximumLongGrade,.25,'Longitudinal limit changed');assert.equal(native.thresholds.maximumCrossfall,.18,'Crossfall limit changed');assert.equal(native.thresholds.playerHeight,1.8);assert.equal(native.thresholds.playerRadius,.48);
 for(const p of sidecar.profiles)assert.equal(sha(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors',p.locationId+'.json')),p.baseRuntimeProfileSHA256,'Literal native resource changed '+p.locationId);
 for(const b of sidecar.groundedBridges||[]){assert.equal(sha(b.actualProofFile),b.actualProofFileSHA256,'Grounded bridge native proof changed');files.push({file:b.actualProofFile,SHA256:b.actualProofFileSHA256});assert.equal(sha(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors',b.locationId+'.json')),b.baseRuntimeProfileSHA256,'Grounded native resource changed');}
 for(const report of [scoped,...runtime,...grounded])for(const[file,expected]of Object.entries(report.dependencies||{})){
  let actualFile=file==='actualLayoutSHA256'?path.join(work,'road-presentation-layouts.draft.json'):file==='actualNavigationSHA256'?path.join(work,'road-presentation-navigation.draft.json'):path.join(root,file);
  // Measurements retain the exact diagnostic program that produced them.
  // Editor-only probe updates do not replace historical source bindings; all
  // shipped gameplay/data dependencies below still require their current bytes.
  if(file==='unity-client/Assets/Editor/RoaRoadCleanupMovementProbe.cs'&&sha(actualFile)!==expected){
   assert(/^[a-f0-9]{64}$/.test(expected),'Invalid historical diagnostic source digest');
   actualFile=path.join(work,'proof-sources','RoaRoadCleanupMovementProbe-'+expected+'.cs');
   files.push({file:actualFile,SHA256:expected,role:'literal historical diagnostic source; not current gameplay code'});
  }
  assert.equal(sha(actualFile),expected,'Actual proof source changed '+file);
 }
 const result={...checkAcceptance(sidecar,nav,scoped,runtime,grounded),proofFiles:files};fs.writeFileSync(path.join(work,'presentation-acceptance-check.json'),JSON.stringify(result,null,2)+'\n');return result;
}
function approve(options={}){
 const result=check(options);assert(result.passed,'Scoped presentation acceptance failed: '+result.errors.join('; '));const work=options.work||'D:/FOnline-work-runtime/world-road-cleanup',read=file=>JSON.parse(fs.readFileSync(path.join(work,file),'utf8'));
 const sidecar=read('road-presentation-layouts.draft.json'),nav=read('road-presentation-navigation.draft.json'),approval={state:'approved',nativeAccepted:true,scope:result.scope,legacyVehicleEngineeringAccepted:false,evidenceSHA256:layout.digest(result)};sidecar.approval=structuredClone(approval);nav.approval=structuredClone(approval);navigation.createRegistry(sidecar,nav);assert.equal(layout.digest(layout.presentationPayload(sidecar)),sidecar.roadPresentationSHA);fs.writeFileSync(path.join(work,'road-presentation-layouts.approved.json'),JSON.stringify(sidecar,null,2)+'\n');fs.writeFileSync(path.join(work,'road-presentation-navigation.approved.json'),JSON.stringify(nav,null,2)+'\n');return result;
}
if(require.main===module){assert(!process.argv.includes('--write'),'No canonical publication in this tool');const value=(name,fallback)=>{const i=process.argv.indexOf(name);return i<0?fallback:process.argv[i+1];},options={work:value('--work','D:/FOnline-work-runtime/world-road-cleanup')};if(process.argv.includes('--runtime'))options.runtimeDirectory=value('--runtime');if(process.argv.includes('--native'))options.scopedNativeFile=value('--native');const result=process.argv.includes('--approve')?approve(options):process.argv.includes('--check')?check(options):prepare(options);console.log(JSON.stringify(result.summary||{passed:result.passed,profiles:result.profiles?.length,roadPresentationSHA:result.roadPresentationSHA,navigationPresentationSHA:result.navigationPresentationSHA,errors:result.errors,nativeAccepted:false}));if(result.passed===false)process.exitCode=1;}
module.exports={prepare,prepareProfile,checkAcceptance,check,approve};
