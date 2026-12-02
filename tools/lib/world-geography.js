'use strict';
// Generation-only geography. Runtime continues to consume the shared relief
// asset/catalog and existing foundation/hydroCut semantics.
const crypto=require('node:crypto');
const {sampleField,sourcePoint}=require('../../src/server/sector-surface');
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const clamp=(x,a,b)=>Math.max(a,Math.min(b,x));
const smooth=(a,b,x)=>{const t=clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);};
function canonicalPoint(x,y){let mapped=x;for(let i=0;i<32;i++)mapped=x+(mapped-sourcePoint(mapped,y).x);return{x:mapped,y};}
function edgesOfCoverage(profiles){const cells=new Set(profiles.map(p=>`${p.col},${p.row}`)),out=[];
 for(const p of profiles)for(const [dx,dy,a,b] of [[-1,0,[0,0],[0,20]],[1,0,[20,0],[20,20]],[0,-1,[0,0],[20,0]],[0,1,[0,20],[20,20]]])
  if(!cells.has(`${p.col+dx},${p.row+dy}`))out.push({a:{x:p.col*20+a[0],y:p.row*20+a[1]},b:{x:p.col*20+b[0],y:p.row*20+b[1]}});
 return out;
}
function distanceToSegment(q,a,b){const dx=b.x-a.x,dy=b.y-a.y,t=clamp(((q.x-a.x)*dx+(q.y-a.y)*dy)/(dx*dx+dy*dy||1),0,1);return Math.hypot(q.x-a.x-t*dx,q.y-a.y-t*dy);}
function distanceToBox(q,b){return Math.hypot(Math.max(b.minX-q.x,0,q.x-b.maxX),Math.max(b.minY-q.y,0,q.y-b.maxY));}
function triangleBoxIntersects(triangle,minX,minY,maxX,maxY){
 const corners=[{x:minX,y:minY},{x:maxX,y:minY},{x:maxX,y:maxY},{x:minX,y:maxY}],axes=[{x:1,y:0},{x:0,y:1}];
 for(let i=0;i<3;i++){const a=triangle[i],b=triangle[(i+1)%3];axes.push({x:a.y-b.y,y:b.x-a.x});}
 for(const axis of axes){const t=triangle.map(q=>q.x*axis.x+q.y*axis.y),b=corners.map(q=>q.x*axis.x+q.y*axis.y),epsilon=1e-10*Math.max(1,Math.hypot(axis.x,axis.y));if(Math.max(...t)<Math.min(...b)-epsilon||Math.max(...b)<Math.min(...t)-epsilon)return false;}return true;
}
function waterIndex(domain){const cells=new Map(),size=8,triangles=[];
 for(let i=0;i<domain.indices.length;i+=3){const t=domain.indices.slice(i,i+3).map(id=>domain.vertices[id]),id=triangles.length;triangles.push(t);
  for(let y=Math.floor(Math.min(...t.map(v=>v.y))/size);y<=Math.floor(Math.max(...t.map(v=>v.y))/size);y++)for(let x=Math.floor(Math.min(...t.map(v=>v.x))/size);x<=Math.floor(Math.max(...t.map(v=>v.x))/size);x++){const k=x+','+y;if(!cells.has(k))cells.set(k,[]);cells.get(k).push(id);}}
 return q=>{for(const id of cells.get(Math.floor(q.x/size)+','+Math.floor(q.y/size))||[]){const [a,b,c]=triangles[id],den=(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);if(Math.abs(den)<1e-14)continue;
   const u=((b.x-q.x)*(c.y-q.y)-(b.y-q.y)*(c.x-q.x))/den,v=((c.x-q.x)*(a.y-q.y)-(c.y-q.y)*(a.x-q.x))/den,w=1-u-v;
   if(u>=-1e-10&&v>=-1e-10&&w>=-1e-10)return{inside:true,height:u*a.h+v*b.h+w*c.h};}return{inside:false};};
}
function fieldMetrics(field,include=()=>true){const grades=[],residuals=[];let extrema=0;const nx=field.samplesX,ny=field.samplesY,sx=field.width/(nx-1),sy=field.depth/(ny-1),h=field.heights;
 for(let y=1;y<ny-1;y++)for(let x=1;x<nx-1;x++){if(!include(x*sx,y*sy))continue;const i=y*nx+x,gx=(h[i+1]-h[i-1])/(2*sx),gy=(h[i+nx]-h[i-nx])/(2*sy),ns=[];
  for(let dy=-1;dy<=1;dy++)for(let dx=-1;dx<=1;dx++)if(dx||dy)ns.push(h[i+dy*nx+dx]);
  grades.push(10*Math.hypot(gx,gy));residuals.push(Math.abs(h[i]-ns.reduce((s,v)=>s+v,0)/8)*160);if((ns.every(v=>h[i]>v)||ns.every(v=>h[i]<v))&&residuals.at(-1)>.5)extrema++;}
 grades.sort((a,b)=>a-b);residuals.sort((a,b)=>a-b);const q=(a,p)=>a[Math.floor((a.length-1)*p)];return{gradeP50:q(grades,.5),gradeP95:q(grades,.95),gradeMax:grades.at(-1),neighbourResidualP95Metres320:q(residuals,.95),extremaCandidates:extrema};
}
function drainage(field,{outlets=[]}={}){const nx=field.samplesX,ny=field.samplesY,h=field.heights,n=h.length,level=Array(n).fill(Infinity),parent=Array(n).fill(-1),heap=[];
 function push(v){heap.push(v);let i=heap.length-1;while(i){const p=(i-1)>>1;if(heap[p].h<v.h||heap[p].h===v.h&&heap[p].i<v.i)break;heap[i]=heap[p];i=p;}heap[i]=v;}
 function pop(){const first=heap[0],last=heap.pop();if(heap.length){let i=0;while(i*2+1<heap.length){let j=i*2+1;if(j+1<heap.length&&(heap[j+1].h<heap[j].h||heap[j+1].h===heap[j].h&&heap[j+1].i<heap[j].i))j++;if(heap[j].h>last.h||heap[j].h===last.h&&heap[j].i>last.i)break;heap[i]=heap[j];i=j;}heap[i]=last;}return first;}
 for(let y=0;y<ny;y++)for(let x=0;x<nx;x++)if(!x||!y||x===nx-1||y===ny-1){const i=y*nx+x;level[i]=h[i];push({i,h:h[i]});}
 for(const q of outlets){const x=clamp(Math.round(q.x/field.width*(nx-1)),0,nx-1),y=clamp(Math.round(q.y/field.depth*(ny-1)),0,ny-1),i=y*nx+x;level[i]=h[i];parent[i]=-1;push({i,h:h[i]});}
 while(heap.length){const q=pop();if(q.h!==level[q.i])continue;const x=q.i%nx,y=Math.floor(q.i/nx);for(const [dx,dy] of [[-1,0],[1,0],[0,-1],[0,1]]){const xx=x+dx,yy=y+dy;if(xx<0||yy<0||xx>=nx||yy>=ny)continue;const i=yy*nx+xx,next=Math.max(q.h,h[i]);if(next<level[i]){level[i]=next;parent[i]=q.i;push({i,h:next});}}}
 const seen=new Set(),basins=[];for(let i=0;i<n;i++)if(!seen.has(i)&&(level[i]-h[i])*160>1){const ids=[i];seen.add(i);for(let k=0;k<ids.length;k++){const j=ids[k],x=j%nx,y=Math.floor(j/nx);for(const [dx,dy] of [[-1,0],[1,0],[0,-1],[0,1]]){const xx=x+dx,yy=y+dy,k=yy*nx+xx;if(xx<0||yy<0||xx>=nx||yy>=ny||seen.has(k)||(level[k]-h[k])*160<=1)continue;seen.add(k);ids.push(k);}}
  let lowest=ids[0],maxDepth=0;for(const j of ids){if(h[j]<h[lowest])lowest=j;maxDepth=Math.max(maxDepth,(level[j]-h[j])*160);}basins.push({cells:ids.length,sourceCellIndices:ids,minimumSource:{x:(lowest%nx)*field.width/(nx-1),y:Math.floor(lowest/nx)*field.depth/(ny-1)},spillHeightWorld:level[lowest],maxDepthMetres320:maxDepth});}
 return{basins:basins.sort((a,b)=>b.maxDepthMetres320-a.maxDepthMetres320),parent,spill:level};
}
function axisSample(q,points){let best=null,station=0,total=0;for(let i=1;i<points.length;i++)total+=Math.hypot(points[i].x-points[i-1].x,points[i].y-points[i-1].y);
 for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],dx=b.x-a.x,dy=b.y-a.y,len=Math.hypot(dx,dy),t=clamp(((q.x-a.x)*dx+(q.y-a.y)*dy)/(len*len),0,1),distance=Math.hypot(q.x-a.x-t*dx,q.y-a.y-t*dy);if(!best||distance<best.distance)best={distance,height:a.h+(b.h-a.h)*t,station:station+t*len,total};station+=len;}return best;}
function repairEdges(field,indices,original=field.heights){const domain=new Set(indices),nx=field.samplesX,out=[];
 for(let i=0;i<field.heights.length;i++)for(const [j,distance]of[[i+1,field.width/(nx-1)],[i+nx,field.depth/(field.samplesY-1)]])if(j<field.heights.length&&(j!==i+1||i%nx<nx-1)&&(domain.has(i)||domain.has(j)))out.push({i,j,before:10*Math.abs(original[i]-original[j])/distance,after:10*Math.abs(field.heights[i]-field.heights[j])/distance,distance});return out;}
function boundRepairTransitions(field,original,heights,mobility,canonical,repairs,outlets,wetCeiling){const nx=field.samplesX,n=heights.length,reports=[];
 for(const r of repairs){if(!Number.isInteger(r.transitionCells)||r.transitionCells<1||!Number.isFinite(r.maximumNewTransitionGrade)||r.maximumNewTransitionGrade<=0||!Number.isFinite(r.maximumResidualHollowMetres320)||r.maximumResidualHollowMetres320<0)throw Error('Incomplete bounded transition plan '+r.id);const before=heights.slice(),domain=new Set(r.indices);for(let i=0;i<n;i++)if(axisSample(canonical[i],r.axis).distance<r.bankWidthMap)domain.add(i);
  for(let k=0;k<r.transitionCells;k++)for(const i of [...domain])for(const j of [i%nx?i-1:-1,i%nx<nx-1?i+1:-1,i-nx,i+nx])if(j>=0&&j<n)domain.add(j);
  const channelAnchors=new Set();for(const branch of r.tributaries||[])for(const i of domain){const a=axisSample(canonical[i],branch.axis);if(mobility[i]>0&&a.distance<=branch.halfWidthMap){heights[i]=Math.min(a.height+a.distance*r.sideRiseWorldPerMap,wetCeiling[i]);channelAnchors.add(i);}}
  const mutable=i=>domain.has(i)&&mobility[i]>0&&!channelAnchors.has(i),edges=repairEdges({...field,heights},domain,original).map(e=>({...e,limit:Math.max(Math.abs(original[e.i]-original[e.j]),r.maximumNewTransitionGrade*e.distance/10)}));
  // Fixed occupied floors and the outside of this one repair establish slope
  // cones. Both envelopes are feasible together; we never move a real pin or
  // silently trade an impossible grade for a deeper local bowl.
  const lower=heights.map((h,i)=>mutable(i)?-Infinity:h),upper=heights.map((h,i)=>mutable(i)?wetCeiling[i]:h);
  function relax(mode){for(let pass=0;pass<n;pass++){let changes=0;for(const e of edges)for(const [i,j]of[[e.i,e.j],[e.j,e.i]])if(mutable(j)){const v=mode==='lower'?lower[i]-e.limit:upper[i]+e.limit,a=mode==='lower'?lower:upper;if(mode==='lower'?v>a[j]:v<a[j]){a[j]=v;changes++;}}if(!changes)return;}
   throw Error('Repair transition envelope did not converge '+r.id);}
  relax('lower');relax('upper');for(const i of domain){if(lower[i]>upper[i]+1e-10)throw Error('Incompatible genuine floor transition '+r.id+'/'+i);if(mutable(i))heights[i]=clamp(heights[i],lower[i],upper[i]);}
  function project(raise){for(let pass=0;pass<n;pass++){let changes=0;for(const e of edges){const a=heights[e.i]>heights[e.j]?e.i:e.j,b=a===e.i?e.j:e.i;if(heights[a]-heights[b]<=e.limit+1e-12)continue;const i=raise?b:a,v=raise?heights[a]-e.limit:heights[b]+e.limit;if(!mutable(i)||v<lower[i]-1e-10||v>upper[i]+1e-10)throw Error('Repair cannot respect a real floor '+r.id+'/'+i+' '+JSON.stringify({raise,a,b,mutable:mutable(i),v,lo:lower[i],hi:upper[i],ha:heights[a],hb:heights[b],limit:e.limit}));heights[i]=v;changes++;}if(!changes)return;}
   throw Error('Repair slope projection did not converge '+r.id);}
  project(false);
  const flood=drainage({...field,heights},{outlets});let filled=0;for(const i of r.indices)if(mutable(i)){const h=Math.min(upper[i],flood.spill[i]-r.maximumResidualHollowMetres320/160);if(h>heights[i]+1e-10){heights[i]=h;filled++;}}
  project(true);
  const result=repairEdges({...field,heights:heights.map(Math.fround)},domain,original),violations=result.filter(e=>e.after>Math.max(e.before,r.maximumNewTransitionGrade)+2e-6);if(violations.length)throw Error('New transition cliff after Float32 serialization '+r.id+'/'+violations[0].i);
  reports.push({id:r.id,domainSourceCellIndices:[...domain].sort((a,b)=>a-b),edges:result.length,maximumNewTransitionGrade:r.maximumNewTransitionGrade,filledResidualCells:filled,newAbove80Percent:result.filter(e=>e.after>.8&&e.before<.8).length,newAbove100Percent:result.filter(e=>e.after>1&&e.before<1).length,maximumNewEdgeGrade:Math.max(...result.filter(e=>e.after>e.before+2e-6).map(e=>e.after),0),drainageControlCells:channelAnchors.size,maximumAdjustmentMetres320:Math.max(...[...domain].map(i=>Math.abs(heights[i]-before[i])*160)),fixedSourceMaximumDeltaWorld:Math.max(...[...domain].filter(i=>!mobility[i]).map(i=>Math.abs(heights[i]-before[i])),0)});
 }return reports;}
function conditionRelief(source,plan){
 if(plan.macroRelief?.enabled)return conditionMacroRelief(source,plan);
 if(source.schema!=='roa.worldReliefSource.v1'||source.fieldSHA256!==hash(source.field))throw Error('Immutable world relief source hash mismatch');
 if(plan.schema!=='roa.worldGeography.v1')throw Error('Unsupported world geography plan');
 const field={...source.field,heights:source.field.heights.map(Math.fround)},original=field.heights.slice(),nx=field.samplesX,ny=field.samplesY,n=original.length,sx=field.width/(nx-1),sy=field.depth/(ny-1),coverage=source.profiles,byCell=new Map(coverage.map(p=>[p.col+','+p.row,p])),boundary=edgesOfCoverage(coverage),waterAt=waterIndex(source.waterDomain);
 const beforeDrainage=drainage(field),repairs=(plan.basinRepairs||[]).filter(r=>r.type==='open-gravity-valley').map(r=>{const basin=beforeDrainage.basins.find(b=>Math.hypot(b.minimumSource.x-r.seedSource.x,b.minimumSource.y-r.seedSource.y)<3);if(!basin)throw Error('Authored false basin seed no longer matches immutable source '+r.id);return{...r,indices:new Set(basin.sourceCellIndices),before:{minimumSource:basin.minimumSource,maxDepthMetres320:basin.maxDepthMetres320,cells:basin.cells}};}),releasedDatumPins=[];
 const pinned=new Set(),pinRows=[];for(const pin of source.pins){const q=sourcePoint(pin.x,pin.y),u=q.x/sx,v=q.y/sy,x=clamp(Math.floor(u),0,nx-2),y=clamp(Math.floor(v),0,ny-2),fx=u-x,fy=v-y;
  // Only actual nonzero bilinear basis vertices support a reference point.
  // Pinning the three unused neighbours of an exact grid-node origin would
  // preserve unrelated pits, not the building/reference height.
  const ids=[[y*nx+x,(1-fx)*(1-fy)],[y*nx+x+1,fx*(1-fy)],[(y+1)*nx+x,(1-fx)*fy],[(y+1)*nx+x+1,fx*fy]].filter(([,w])=>w>0).map(([i])=>i),owner=coverage.find(p=>p.zoneId===pin.zoneId),release=pin.role==='stable-profile-origin'&&owner.locationId===owner.zoneId&&repairs.some(r=>ids.some(i=>r.indices.has(i))||axisSample(pin,r.axis).distance<=r.bankWidthMap);
  if(release){releasedDatumPins.push({...pin,indices:ids,reason:'authored false-basin/corridor repair; local datum is not an occupied floor'});continue;}for(const i of ids)pinned.add(i);pinRows.push({...pin,indices:ids});}
 const mobility=Array(n).fill(0),activity=Array(n).fill(0),wetCeiling=Array(n).fill(Infinity),valleyCeiling=Array(n).fill(Infinity),policies=Array(n),canonical=Array(n),protectedLegacy=[],targetHeights=original.slice();
 for(let y=0;y<ny;y++)for(let x=0;x<nx;x++){const i=y*nx+x,q=canonicalPoint(x*sx,y*sy),owner=byCell.get(Math.floor(q.x/20)+','+Math.floor(q.y/20));canonical[i]=q;if(!owner)continue;
  const policy=plan.regions[owner.region];if(!policy)throw Error('Missing landform policy '+owner.region);policies[i]=policy;
  let d=Infinity;for(const e of boundary)d=Math.min(d,distanceToSegment(q,e.a,e.b));let m=smooth(plan.boundary.originalCollarMap,plan.boundary.originalCollarMap+plan.boundary.fadeMap,d);
  for(const area of plan.preserveAreas){const distance=distanceToBox(q,area);if(!distance)protectedLegacy.push(i);m*=smooth(0,area.fadeMap,distance);}
  if(pinned.has(i))m=0;mobility[i]=m;for(const r of repairs){const a=axisSample(q,r.axis);if(m&&r.indices.has(i)){const valley=a.height+Math.min(a.distance,r.bankWidthMap)*r.sideRiseWorldPerMap;targetHeights[i]=Math.max(targetHeights[i],original[i]+m*(Math.max(original[i],valley)-original[i]));}if(m&&a.distance<r.bankWidthMap){const weight=1-smooth(r.halfWidthMap,r.bankWidthMap,a.distance),valley=a.height+a.distance*r.sideRiseWorldPerMap;targetHeights[i]=targetHeights[i]*(1-m*weight)+valley*m*weight;if(m===1&&a.distance<=r.halfWidthMap)valleyCeiling[i]=valley;}}
  const w=waterAt(q);if(w.inside&&m>0)wetCeiling[i]=w.height-(Math.abs(w.height-plan.reservoirLevelWorld)<1e-6?plan.reservoirMinimumDepthMetres320:plan.riverMinimumDepthMetres320)/160;
  if(x&&y&&x<nx-1&&y<ny-1){const ns=[original[i-1],original[i+1],original[i-nx],original[i+nx]],residual=Math.abs(original[i]-ns.reduce((a,b)=>a+b,0)/4)*160,grade=10*Math.hypot((original[i+1]-original[i-1])/(2*sx),(original[i+nx]-original[i-nx])/(2*sy));activity[i]=Math.max(smooth(policy.curvatureMetres320,policy.curvatureMetres320*3,residual),smooth(policy.softGrade,policy.softGrade*1.8,grade),Number(original[i]>wetCeiling[i]),Number(targetHeights[i]!==original[i]));}}
 // Spread each treatment through two neighbouring source cells. This produces
 // a gradual terrain transition, not per-sector random noise or square cuts.
 for(let pass=0;pass<2;pass++){const old=activity.slice();for(let y=1;y<ny-1;y++)for(let x=1;x<nx-1;x++){const i=y*nx+x;activity[i]=Math.max(old[i],old[i-1]*.6,old[i+1]*.6,old[i-nx]*.6,old[i+nx]*.6);}}
 let heights=targetHeights.slice();for(let pass=0;pass<plan.iterations;pass++){const next=heights.slice();for(let y=1;y<ny-1;y++)for(let x=1;x<nx-1;x++){const i=y*nx+x,m=mobility[i]*activity[i];if(!m)continue;const policy=policies[i],ns=[i-1,i+1,i-nx,i+nx];let sum=targetHeights[i]*plan.dataWeight,weight=plan.dataWeight;
    for(let j=0;j<4;j++){const other=heights[ns[j]],distance=j<2?sx:sy,limit=policy.softGrade*distance/10;sum+=other;weight++;if(Math.abs(heights[i]-other)>limit){sum+=(other+Math.sign(heights[i]-other)*limit)*plan.slopeWeight;weight+=plan.slopeWeight;}}
    next[i]=Math.min(valleyCeiling[i],targetHeights[i]+m*(sum/weight-targetHeights[i]));if(Number.isFinite(wetCeiling[i]))next[i]=Math.min(next[i],original[i]+mobility[i]*(Math.min(original[i],wetCeiling[i])-original[i]));}heights=next;}
 const transitionRepairs=boundRepairTransitions(field,original,heights,mobility,canonical,repairs,(plan.drainageSinks||[]).map(q=>sourcePoint(q.x,q.y)),wetCeiling);
 field.heights=heights.map(Math.fround);let changed=0,maxDelta=0,sumSq=0,legacyDelta=0,pinDelta=0,boundaryDelta=0;const affected=new Set(),zones=coverage.map(p=>({zoneId:p.zoneId,region:p.region,changedSamples:0,maxDeltaMetres:p.width===160?0:0,maxDeltaWorld:0})),zoneMap=new Map(zones.map(z=>[z.zoneId,z]));
 for(let i=0;i<n;i++){const delta=Math.abs(field.heights[i]-original[i]);if(pinned.has(i))pinDelta=Math.max(pinDelta,delta);if(protectedLegacy.includes(i))legacyDelta=Math.max(legacyDelta,delta);if(!mobility[i])boundaryDelta=Math.max(boundaryDelta,delta);if(!delta)continue;changed++;maxDelta=Math.max(maxDelta,delta);sumSq+=delta*delta;const q=canonical[i];for(const p of coverage){if(q.x>=p.col*20-2&&q.x<=p.col*20+22&&q.y>=p.row*20-2&&q.y<=p.row*20+22){const z=zoneMap.get(p.zoneId);z.changedSamples++;z.maxDeltaWorld=Math.max(z.maxDeltaWorld,delta);z.maxDeltaMetres=Math.max(z.maxDeltaMetres,delta*p.gain);affected.add(p.zoneId);}}}
 const flood=drainage(field,{outlets:(plan.drainageSinks||[]).map(q=>sourcePoint(q.x,q.y))}),catchments=flood.basins.map((b,index)=>{const q=canonicalPoint(b.minimumSource.x,b.minimumSource.y),w=waterAt(q),quarry=source.quarries.find(f=>Math.hypot(f.mapCenter.x-q.x,f.mapCenter.y-q.y)<5),intent=(plan.closedBasinIntents||[]).find(v=>distanceToBox(q,v.area)===0),kind=intent?intent.kind:w.inside?'authored-water-basin':quarry?'quarry-sump-candidate':b.cells<=2&&b.maxDepthMetres320<3?'small-natural-hollow':'closed-basin-review';return{id:'catchment_'+index,...b,minimumMap:q,kind,sourceIntent:intent?.source||null,zoneId:byCell.get(Math.floor(q.x/20)+','+Math.floor(q.y/20))?.zoneId||null};});
 const basinRepairReport=repairs.map(r=>({id:r.id,type:r.type,before:r.before,sourceCellIndices:[...r.indices].sort((a,b)=>a-b),axis:r.axis,afterMaximumClosedDepthMetres320:Math.max(...[...r.indices].map(i=>(flood.spill[i]-field.heights[i])*160)),releasedDatumPins:releasedDatumPins.filter(p=>p.indices.some(i=>r.indices.has(i))||axisSample(p,r.axis).distance<=r.bankWidthMap).map(p=>p.id)}));
 const probeSamples=[[0,0],[field.width,field.depth],[103.125,249.375],[200.675,216.625],[201.12345,239.87654],[319.3125,71.6875],[.125,field.depth-.375],[field.width-.125,.375]].map(([x,y])=>({x,y,height:sampleField(field,x,y),tolerance:2e-6}));
 const activePoint=(x,y)=>{const q=canonicalPoint(x,y);return byCell.has(Math.floor(q.x/20)+','+Math.floor(q.y/20));};
 return{schema:'roa.worldGeographyBuild.v1',sourceReliefSHA256:source.sourceAssetSHA256,sourceFieldSHA256:source.fieldSHA256,planSHA256:hash(plan),field,probeSamples,terrainUnits:coverage.map(p=>({id:'terrain_'+p.zoneId,zoneId:p.zoneId,region:p.region,...plan.regions[p.region],area:{type:'box',minX:p.col*20,minY:p.row*20,maxX:p.col*20+20,maxY:p.row*20+20}})),authoredFeatures:[...source.quarries.map(q=>({...q,landform:'terraced-quarry',roles:['rockFace','bench','spoil','loadingFloor','drainageDitch']})),...plan.basinRepairs||[],...plan.zeroHydraulics?[plan.zeroHydraulics]:[]],catchments,outlets:plan.outlets,constraints:{protected:pinRows,releasedDatumPins,water:[{id:'stvor_main_reservoir',levelWorld:plan.reservoirLevelWorld,noFill:true},...plan.outlets],preserveAreas:plan.preserveAreas},deltas:{sourceSamplesChanged:changed,maxHeightDeltaWorld:maxDelta,rmsHeightDeltaWorld:Math.sqrt(sumSq/n),affectedZoneIds:[...affected].sort(),zones,pinDeltaWorld:pinDelta,legacyDeltaWorld:legacyDelta,protectedBoundaryDeltaWorld:boundaryDelta,float32SourceNormalization:true},diagnostics:{before:fieldMetrics({...field,heights:original}),after:fieldMetrics(field),activeBefore:fieldMetrics({...field,heights:original},activePoint),activeAfter:fieldMetrics(field,activePoint),basinRepairs:basinRepairReport,transitionRepairs,declaredDrainageSinks:plan.drainageSinks||[],closedBasinReviewCount:catchments.filter(c=>c.kind==='closed-basin-review'&&c.zoneId).length,proofStatus:'source-conditioned-awaiting-native',sourceWarpPreserved:true,independentOfDerivedOutput:true}};
}
// The macrofield is authored in common map coordinates. Old profile origins,
// grid borders and city pads are coordinate frames, never terrain constraints.
function macroBase(q,macro){let h=macro.baseHeightWorld+macro.mapYRiseWorldPerMap*q.y;
 for(const r of macro.ridges){const a=(r.angleDegrees||0)*Math.PI/180,dx=q.x-r.x,dy=q.y-r.y,u=dx*Math.cos(a)+dy*Math.sin(a),v=-dx*Math.sin(a)+dy*Math.cos(a);h+=r.heightWorld*Math.exp(-.5*((u/r.lengthMap)**2+(v/r.widthMap)**2));}
 return h;
}
function blendAxis(h,q,r){const a=axisSample(q,r.points),w=1-smooth(r.innerWidthMap,r.outerWidthMap,a.distance);let weighted=0,weight=0;
 // Adjacent reaches can be near each other in plan. A hard nearest-segment
 // switch would turn their different stations into an artificial cliff.
 const sigma=r.stationBlendMap||Math.max(2,r.outerWidthMap*.2);
 for(let i=1;i<r.points.length;i++){const s=axisSample(q,[r.points[i-1],r.points[i]]),v=Math.exp(-(s.distance*s.distance-a.distance*a.distance)/(2*sigma*sigma));weighted+=v*s.height;weight+=v;}
 const target=weighted/weight+r.crossRiseWorldPerMap*a.distance;return h+w*(target-h);}
function macroHeight(q,source,plan){const m=plan.macroRelief;let h=macroBase(q,m);for(const c of m.urbanForms){const dx=q.x-c.x,dy=q.y-c.y,d=Math.hypot(dx/c.radiusXMap,dy/c.radiusYMap),w=1-smooth(.35,1,d);let target=c.heightWorld+c.gradientXWorldPerMap*dx+c.gradientYWorldPerMap*dy;
 if(c.ridgeAxisMap){const len=Math.hypot(c.ridgeAxisMap.x,c.ridgeAxisMap.y),across=(-c.ridgeAxisMap.y*dx+c.ridgeAxisMap.x*dy)/len;target-=c.ridgeSideFallWorldPerMap*(Math.sqrt(across*across+.25)-.5);}
 if(c.westOpenRimRiseWorld)target+=c.westOpenRimRiseWorld*((Math.max(0,dx)/c.radiusXMap)**2+(dy/c.radiusYMap)**2);
 h+=w*(target-h);}for(const r of m.valleys)h=blendAxis(h,q,r);return h;}
function conditionMacroRelief(source,plan){
 if(source.schema!=='roa.worldReliefSource.v1'||source.fieldSHA256!==hash(source.field))throw Error('Immutable world relief source hash mismatch');
 const m=plan.macroRelief;if(plan.schema!=='roa.worldGeography.v1'||m.schema!=='roa.coherentMacroRelief.v1'||!m.ridges.length||m.urbanForms.length!==6)throw Error('Incomplete coherent macrorelief plan');
 if(!Number.isFinite(m.waterValley.stationHeightSoftnessWorld)||m.waterValley.stationHeightSoftnessWorld<=0)throw Error('Water valley requires a finite continuous upper-level station envelope');
 for(const r of m.valleys)if(r.hydraulicRole==='gravity-tributary'&&(!['channelInnerWidthMap','channelOuterWidthMap','channelStationBlendMap'].every(k=>Number.isFinite(r[k])&&r[k]>0)||r.channelOuterWidthMap<=r.channelInnerWidthMap||r.points.some((q,i)=>i&&q.h>r.points[i-1].h)))throw Error('Gravity tributary requires its explicit downhill channel geometry '+r.id);
 if(m.originalDetailMetres320<0||m.originalDetailMetres320>2)throw Error('Old source may supply at most two metres of local detail');
 const f={...source.field,heights:[]},nx=f.samplesX,ny=f.samplesY,sx=f.width/(nx-1),sy=f.depth/(ny-1),original=source.field.heights.map(Math.fround),wet=waterIndex(source.waterDomain),canonical=original.map((_,i)=>canonicalPoint(i%nx*sx,Math.floor(i/nx)*sy));
 // Detail is the residual of a neighbourhood average, clipped before use.
 const detail=original.map((h,i)=>{const x=i%nx,y=Math.floor(i/nx);let sum=0,n=0;for(let yy=Math.max(0,y-2);yy<=Math.min(ny-1,y+2);yy++)for(let xx=Math.max(0,x-2);xx<=Math.min(nx-1,x+2);xx++){sum+=original[yy*nx+xx];n++;}return clamp(h-sum/n,-m.originalDetailMetres320/160,m.originalDetailMetres320/160);});
 // A shared water mesh is authoritative. Its nearest point defines a smooth
 // valley-side target; neither disconnected lake patches nor sector pads do.
 const vertices=source.waterDomain.vertices,bank=m.waterValley;
 const protectedIndices=[],waterCeilings=Array(original.length).fill(Infinity),classifications=[];
 for(let i=0;i<original.length;i++){const q=canonical[i];let h=macroHeight(q,source,plan)+detail[i],nearest=null;
  for(const v of vertices){const d=(q.x-v.x)**2+(q.y-v.y)**2;if(!nearest||d<nearest.d2)nearest={d2:d,h:v.h};}
  const stations=[];let highest=-Infinity;for(const v of vertices){const d=(q.x-v.x)**2+(q.y-v.y)**2-nearest.d2;if(d>bank.stationBlendMap*bank.stationBlendMap*24)continue;const w=Math.exp(-d/(2*bank.stationBlendMap*bank.stationBlendMap));stations.push({w,h:v.h});highest=Math.max(highest,v.h);}
  // Across a curved descending reach, a plain mean of upstream/downstream
  // levels can put the dry upstream bank below its own water. A continuous
  // upper-level envelope keeps that bank connected to the higher valley side;
  // the actual wet cell ceilings still carve the full descending channel.
  let waterSum=0,waterWeight=0;for(const v of stations){waterSum+=v.w*Math.exp((v.h-highest)/bank.stationHeightSoftnessWorld);waterWeight+=v.w;}nearest.h=highest+bank.stationHeightSoftnessWorld*Math.log(waterSum/waterWeight);
  const distance=Math.sqrt(nearest.d2),inside=wet(q),depth=(Math.abs((inside.height??nearest.h)-plan.reservoirLevelWorld)<1e-6?plan.reservoirMinimumDepthMetres320:plan.riverMinimumDepthMetres320)/160;
  const outerWidth=bank.outerWidthMap+(bank.downstreamOuterWidthMap-bank.outerWidthMap)*(1-smooth(70,100,q.y)),target=nearest.h-depth+distance*bank.crossRiseWorldPerMap,w=1-smooth(bank.innerWidthMap,outerWidth,distance);
  // The valley is a landform, not a lowering-only channel stamp. A regional
  // lowland below the river must rise towards its real bank as well as a high
  // shoulder descending towards it. Otherwise the narrow prepared bank would
  // become an invented levee with a dry submerged plain behind it.
  h+=w*(target-h);
  // Authored gravity tributaries retain a continuous low flow path through
  // the valley-side landform. Only their narrow channel is cut here; their
  // broad earlier regional blend must not recreate a submerged riverbank.
  for(const r of m.valleys)if(r.hydraulicRole==='gravity-tributary')h=blendAxis(h,q,{...r,innerWidthMap:r.channelInnerWidthMap,outerWidthMap:r.channelOuterWidthMap,stationBlendMap:r.channelStationBlendMap});
  if(inside.inside){waterCeilings[i]=inside.height-depth;h=Math.min(h,waterCeilings[i]);}
  // Genuine retained authored footprint: C1 halo, not a cell-edge pin ring.
  for(const a of m.retainedFeatures){const d=a.sourceSupportBox?distanceToBox({x:i%nx*sx,y:Math.floor(i/nx)*sy},a.sourceSupportBox):distanceToBox(q,a),w=1-smooth(0,a.fadeMap,d);if(w===1)protectedIndices.push(i);h+=w*(original[i]-h);}
  // Authored impact depression belongs to the landscape, unlike accidental
  // single-node pits. Its datum follows the regional bedrock, not old bake Y.
  for(const c of m.craters){const r=Math.hypot((q.x-c.x)/c.radiusXMap,(q.y-c.y)/c.radiusYMap);if(r<1)h-=c.depthMetres320/160*(1-r*r)**2;}
  if(inside.inside)h=Math.min(h,waterCeilings[i]);f.heights.push(h);
 }
 // Conservative interpolation support: each real water triangle is bounded
 // in source space, including the non-linear X warp. All four corners of
 // every covered bilinear cell stay below its lowest water vertex. This is
 // stronger than testing only the few source nodes inside a narrow river.
 const interpolationCeiling=Array(original.length).fill(Infinity),water=source.waterDomain;let rejectedDryBoundingCells=0,coveredWaterCells=0;
 for(let k=0;k<water.indices.length;k+=3){const tri=water.indices.slice(k,k+3).map(i=>water.vertices[i]),xs=tri.map(v=>v.x),ys=tri.map(v=>v.y),minX=Math.min(...xs),maxX=Math.max(...xs),minY=Math.min(...ys),maxY=Math.max(...ys),dx=Math.max(200-maxX,0,minX-220),dy=Math.max(200-maxY,0,minY-220),minDistance=Math.hypot(dx,dy),maxDistance=Math.max(...[[minX,minY],[minX,maxY],[maxX,minY],[maxX,maxY]].map(([x,y])=>Math.hypot(Math.max(200-x,0,x-220),Math.max(200-y,0,y-220)))),shiftMax=4.2*(1-smooth(0,10,minDistance)),shiftMin=4.2*(1-smooth(0,10,maxDistance)),depth=(tri.every(v=>Math.abs(v.h-plan.reservoirLevelWorld)<1e-6)?plan.reservoirMinimumDepthMetres320:plan.riverMinimumDepthMetres320)/160,ceiling=Math.min(...tri.map(v=>v.h))-depth;
  for(let y=clamp(Math.floor(minY/sy),0,ny-2);y<=clamp(Math.floor(maxY/sy),0,ny-2);y++)for(let x=clamp(Math.floor((minX-shiftMax)/sx),0,nx-2);x<=clamp(Math.floor((maxX-shiftMin)/sx),0,nx-2);x++){
   // Long diagonal/fan triangles do not wet their entire bounding rectangle.
   // Keep all four corners of every intersected cell, and conservatively keep
   // the full bound only inside the existing non-affine legacy warp.
   if(shiftMax===0&&!triangleBoxIntersects(tri,x*sx,y*sy,(x+1)*sx,(y+1)*sy)){rejectedDryBoundingCells++;continue;}coveredWaterCells++;
   for(const i of[y*nx+x,y*nx+x+1,(y+1)*nx+x,(y+1)*nx+x+1])interpolationCeiling[i]=Math.min(interpolationCeiling[i],ceiling);
  }
 }
 // A lowering-only valley envelope spreads those true bed constraints into
 // broad continuous banks. It never raises or fills any water point.
 const protectedSet=new Set(protectedIndices),upper=interpolationCeiling.slice();let bankPasses=0;
 for(;bankPasses<nx+ny;bankPasses++){let changes=0;for(const direction of [1,-1])for(let k=0;k<original.length;k++){const i=direction===1?k:original.length-1-k;if(!Number.isFinite(upper[i]))continue;const x=i%nx;for(const j of [x?i-1:-1,x<nx-1?i+1:-1,i-nx,i+nx])if(j>=0&&j<original.length){const distance=Math.hypot(canonical[i].x-canonical[j].x,canonical[i].y-canonical[j].y),candidate=upper[i]+bank.maximumBankGrade*distance/10;if(candidate<upper[j]-1e-12){upper[j]=candidate;changes++;}}}if(!changes)break;}
 if(bankPasses===nx+ny)throw Error('Water valley envelope failed to converge');
 let supportedWaterNodes=0,waterBankLowered=0;for(let i=0;i<original.length;i++){if(Number.isFinite(interpolationCeiling[i]))supportedWaterNodes++;if(f.heights[i]>upper[i]){if(protectedSet.has(i))throw Error('Actual water interpolation support conflicts with retained native footprint '+i);f.heights[i]=upper[i];waterBankLowered++;}}
 // Small numerical/detail hollows can fill to their own spill. Declared dry
 // impact basins and the real pumped lowland retain their physical meaning.
 const sinks=(plan.drainageSinks||[]).map(q=>sourcePoint(q.x,q.y)),firstDrain=drainage(f,{outlets:sinks}),filled=[];
 for(const b of firstDrain.basins){const q=canonicalPoint(b.minimumSource.x,b.minimumSource.y),intent=(plan.closedBasinIntents||[]).find(v=>distanceToBox(q,v.area)===0),kept=b.sourceCellIndices.some(i=>protectedIndices.includes(i));
  if(intent||kept||b.maxDepthMetres320>m.maximumMicroHollowFillMetres320)continue;
  for(const i of b.sourceCellIndices){const next=Math.min(firstDrain.spill[i],waterCeilings[i]);if(next>f.heights[i]){f.heights[i]=next;filled.push(i);}}
 }
 f.heights=f.heights.map(Math.fround);
 const byCell=new Map(source.profiles.map(p=>[p.col+','+p.row,p])),flood=drainage(f,{outlets:sinks}),zones=source.profiles.map(p=>({zoneId:p.zoneId,region:p.region,changedSamples:0,maxDeltaMetres:0,maxDeltaWorld:0})),zoneMap=new Map(zones.map(z=>[z.zoneId,z]));let changed=0,maxDelta=0,sum=0,backgroundChanged=0,legacyDelta=0;
 for(let i=0;i<f.heights.length;i++){const d=Math.abs(f.heights[i]-original[i]);if(protectedIndices.includes(i))legacyDelta=Math.max(legacyDelta,d);if(!d)continue;changed++;maxDelta=Math.max(maxDelta,d);sum+=d*d;const q=canonical[i];if(!byCell.has(Math.floor(q.x/20)+','+Math.floor(q.y/20)))backgroundChanged++;
  for(const p of source.profiles)if(q.x>=p.col*20-2&&q.x<=p.col*20+22&&q.y>=p.row*20-2&&q.y<=p.row*20+22){const z=zoneMap.get(p.zoneId);z.changedSamples++;z.maxDeltaWorld=Math.max(z.maxDeltaWorld,d);z.maxDeltaMetres=Math.max(z.maxDeltaMetres,d*p.gain);}}
 const catchments=flood.basins.map((b,index)=>{const q=canonicalPoint(b.minimumSource.x,b.minimumSource.y),w=wet(q),intent=(plan.closedBasinIntents||[]).find(v=>distanceToBox(q,v.area)===0);return{id:'catchment_'+index,...b,minimumMap:q,kind:intent?.kind||(w.inside?'authored-water-basin':b.maxDepthMetres320<=m.maximumMicroHollowFillMetres320?'small-natural-hollow':'closed-basin-review'),sourceIntent:intent?.source||null,zoneId:byCell.get(Math.floor(q.x/20)+','+Math.floor(q.y/20))?.zoneId||null};});
 const edgeRows=repairEdges(f,new Set(original.map((_,i)=>i)),original),allGrades=edgeRows.map(e=>e.after).sort((a,b)=>a-b),steep=edgeRows.filter(e=>e.after>m.reviewGrade).map(e=>({i:e.i,j:e.j,grade:e.after,mapA:canonical[e.i],mapB:canonical[e.j],retained:protectedIndices.includes(e.i)||protectedIndices.includes(e.j),wetContact:Number.isFinite(waterCeilings[e.i])||Number.isFinite(waterCeilings[e.j])}));
 for(const p of source.pins)classifications.push({...p,classification:'coordinate-reference-only',reason:p.role==='stable-profile-origin'?'Profile datum does not fix geology':'Native functional support is resolved from full footprints after field generation; old reference sample is not an absolute footing'});
 const probeSamples=[[0,0],[f.width,f.depth],[103.125,249.375],[200.675,216.625],[201.12345,239.87654],[319.3125,71.6875],[.125,f.depth-.375],[f.width-.125,.375],[280,69.875],[290.25,70.375]].map(([x,y])=>({x,y,height:sampleField(f,x,y),tolerance:2e-6}));
 const physicalField={...f,heights:f.heights.map((_,i)=>{const x=i%nx*sx,y=Math.floor(i/nx)*sy,s=sourcePoint(x,y);return sampleField(f,s.x,s.y);})},physicalEdges=repairEdges(physicalField,new Set(original.map((_,i)=>i))),physicalReview=physicalEdges.filter(e=>e.after>m.reviewGrade).map(e=>{const a={x:e.i%nx*sx,y:Math.floor(e.i/nx)*sy},b={x:e.j%nx*sx,y:Math.floor(e.j/nx)*sy};return{i:e.i,j:e.j,grade:e.after,mapA:a,mapB:b,region:byCell.get(Math.floor(a.x/20)+','+Math.floor(a.y/20))?.region||'uncovered-background',wetContact:wet(a).inside||wet(b).inside};});
 const urbanMetrics=m.urbanForms.map(c=>{const h=[];for(let y=-8;y<=8;y+=2)for(let x=-8;x<=8;x+=2){const q=sourcePoint(c.x+x,c.y+y);h.push(sampleField(f,q.x,q.y));}return{locationId:c.locationId,zoneId:c.zoneId,landform:c.landform,heightRangeMetres160:(Math.max(...h)-Math.min(...h))*80,minimumWorld:Math.min(...h),maximumWorld:Math.max(...h),nativeSupportStatus:plan.urbanIntegration.supportStatus};});
 const physicalDiagnostics={canonicalWarpedMetrics:fieldMetrics(physicalField),canonicalWarpedEdges:{count:physicalEdges.length,maximum:Math.max(...physicalEdges.map(e=>e.after)),aboveReviewGrade:physicalReview},urbanMetrics,waterBilinearSupport:{sourceNodes:supportedWaterNodes,loweredBankNodes:waterBankLowered,bankPasses,maximumBankGrade:bank.maximumBankGrade,rejectedDryBoundingCells,coveredWaterCells,method:'conservative-warped-triangle-cell-envelope; lowering-only-C0-shared-field'}};
 return{schema:'roa.worldGeographyBuild.v1',sourceReliefSHA256:source.sourceAssetSHA256,sourceFieldSHA256:source.fieldSHA256,planSHA256:hash(plan),field:f,probeSamples,terrainUnits:source.profiles.map(p=>({id:'terrain_'+p.zoneId,zoneId:p.zoneId,region:p.region,...plan.regions[p.region],area:{type:'box',minX:p.col*20,minY:p.row*20,maxX:p.col*20+20,maxY:p.row*20+20}})),authoredFeatures:[...source.quarries.map(q=>({...q,landform:'terraced-quarry',roles:['rockFace','bench','spoil','loadingFloor','drainageDitch']})),...m.valleys,...m.craters,...plan.zeroHydraulics?[plan.zeroHydraulics]:[]],urbanForms:m.urbanForms,catchments,outlets:plan.outlets,constraints:{protected:[],releasedDatumPins:classifications.filter(p=>p.role==='stable-profile-origin'),referenceClassification:classifications,water:[{id:'stvor_main_reservoir',levelWorld:plan.reservoirLevelWorld,noFill:true},...plan.outlets],preserveAreas:m.retainedFeatures},deltas:{sourceSamplesChanged:changed,uncoveredSourceSamplesChanged:backgroundChanged,maxHeightDeltaWorld:maxDelta,rmsHeightDeltaWorld:Math.sqrt(sum/original.length),affectedZoneIds:zones.filter(z=>z.changedSamples).map(z=>z.zoneId).sort(),zones,pinDeltaWorld:null,legacyDeltaWorld:legacyDelta,protectedBoundaryDeltaWorld:null,float32SourceNormalization:true},diagnostics:{before:fieldMetrics({...f,heights:original}),after:fieldMetrics(f),...physicalDiagnostics,allSourceEdges:{count:edgeRows.length,p95:allGrades[Math.floor(allGrades.length*.95)],maximum:allGrades.at(-1),aboveReviewGrade:steep},microHollowFill:{sourceCellIndices:filled,maximumMetres320:m.maximumMicroHollowFillMetres320},closedBasinReviewCount:catchments.filter(c=>c.kind==='closed-basin-review').length,declaredDrainageSinks:plan.drainageSinks||[],sourceWarpPreserved:true,independentOfDerivedOutput:true,oldHeightPinsReleased:true,cityPlatformsAreNotConstraints:true,proofStatus:'authored-macrogeometry-awaiting-functional-support-native-and-independent-review'}};
}
module.exports={hash,canonicalPoint,edgesOfCoverage,waterIndex,fieldMetrics,drainage,conditionRelief,axisSample,repairEdges,triangleBoxIntersects,macroBase,macroHeight,conditionMacroRelief};
