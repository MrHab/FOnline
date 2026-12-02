'use strict';
// Exact piecewise-affine support over the conservative native renderer AABB.
// No point-only or continuous-field fallback proves this capability.
const finite=Number.isFinite;
function signedArea(p){let v=0;const origin=p[0];for(let i=1;i+1<p.length;i++)v+=(p[i].x-origin.x)*(p[i+1].z-origin.z)-(p[i+1].x-origin.x)*(p[i].z-origin.z);return v/2;}
function clip(poly,side){const out=[];if(!poly.length)return out;for(let i=0;i<poly.length;i++){const a=poly[i],b=poly[(i+1)%poly.length],da=side(a),db=side(b);if(da>=0)out.push(a);if((da<0&&db>0)||(da>0&&db<0)){const t=da/(da-db);out.push({x:a.x+(b.x-a.x)*t,z:a.z+(b.z-a.z)*t,h:a.h+(b.h-a.h)*t});}}return out;}
function clipBox(triangle,b){
 const a=triangle[0],c=triangle[1],d=triangle[2];
 // A strictly disjoint triangle cannot produce a clipped area. Triangle shape
 // and finite-coordinate validation still happen in the caller before this.
 if((a.x<b.minX&&c.x<b.minX&&d.x<b.minX)||(a.x>b.maxX&&c.x>b.maxX&&d.x>b.maxX)||(a.z<b.minZ&&c.z<b.minZ&&d.z<b.minZ)||(a.z>b.maxZ&&c.z>b.maxZ&&d.z>b.maxZ))return[];
 let p=clip(triangle,v=>v.x-b.minX);
 if(p.length)p=clip(p,v=>b.maxX-v.x);
 if(p.length)p=clip(p,v=>v.z-b.minZ);
 if(p.length)p=clip(p,v=>b.maxZ-v.z);
 return p;
}
function polygonIntersection(a,b){let p=a;const sign=signedArea(b)>=0?1:-1;for(let i=0;i<b.length&&p.length;i++){const c=b[i],d=b[(i+1)%b.length];p=clip(p,v=>sign*((d.x-c.x)*(v.z-c.z)-(d.z-c.z)*(v.x-c.x)));}return p;}
function polygonOverlap(a,b){const p=polygonIntersection(a,b);return p.length>=3?Math.abs(signedArea(p)):0;}
function continuousNativeSupport(triangles,box,{completeIndexedFootprint=false}={}){
 if(!box||![box.minX,box.maxX,box.minZ,box.maxZ].every(finite)||!(box.minX<box.maxX&&box.minZ<box.maxZ))return{complete:false,reason:'invalid-footprint'};
 if(!Array.isArray(triangles))return{complete:false,reason:'missing-indexed-triangles'};
 const expectedArea=(box.maxX-box.minX)*(box.maxZ-box.minZ),parts=[];let coveredArea=0,minHeight=Infinity,maxHeight=-Infinity,maxSlope=0;
 for(const t of triangles){if(!Array.isArray(t)||t.length!==3||t.some(v=>!v||![v.x,v.z,v.h].every(finite)))return{complete:false,reason:'invalid-native-triangle'};const clipped=clipBox(t,box);if(clipped.length<3)continue;const area=Math.abs(signedArea(clipped));if(!area)continue;
  const[a,b,c]=t,den=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);if(!den)return{complete:false,reason:'degenerate-native-triangle'};
  const gx=((b.h-a.h)*(c.z-a.z)-(c.h-a.h)*(b.z-a.z))/den,gz=((b.x-a.x)*(c.h-a.h)-(c.x-a.x)*(b.h-a.h))/den;
  maxSlope=Math.max(maxSlope,Math.hypot(gx,gz));for(const v of clipped){minHeight=Math.min(minHeight,v.h);maxHeight=Math.max(maxHeight,v.h);}coveredArea+=area;parts.push({points:clipped,minX:Math.min(...clipped.map(v=>v.x)),maxX:Math.max(...clipped.map(v=>v.x)),minZ:Math.min(...clipped.map(v=>v.z)),maxZ:Math.max(...clipped.map(v=>v.z))});
 }
 const areaTolerance=Math.max(expectedArea*1e-10,Number.EPSILON*Math.max(1,expectedArea)*Math.max(1,parts.length)*64);
 const evaluatedNegative=()=>completeIndexedFootprint===true&&parts.length>0&&triangles.every(([a,b,c])=>{const den=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);return finite(den)&&den!==0;})&&[expectedArea,coveredArea,minHeight,maxHeight,maxSlope,areaTolerance].every(finite)?{knownInvalidIndexedFootprint:true,negativeEvaluationCapability:'fully-evaluated-indexed-native-footprint-v1'}:{};
 // Native height-field triangles must form a single-cover tessellation. Reject
 // overlapping interiors before comparing area, so overlap cannot cancel gaps.
 const sorted=[...parts].sort((a,b)=>a.minX-b.minX);for(let i=0;i<sorted.length;i++)for(let j=i+1;j<sorted.length&&sorted[j].minX<sorted[i].maxX;j++){const a=sorted[i],b=sorted[j];if(a.maxZ<=b.minZ||b.maxZ<=a.minZ)continue;if(polygonOverlap(a.points,b.points)>areaTolerance)return{complete:false,reason:'overlapping-native-support',expectedArea,coveredArea,areaTolerance,...evaluatedNegative()};}
 if(!parts.length||Math.abs(coveredArea-expectedArea)>areaTolerance)return{complete:false,reason:'uncovered-native-footprint',expectedArea,coveredArea,areaTolerance,...evaluatedNegative()};
 return{complete:true,capability:'indexed-native-triangle-footprint-v1',minHeight,maxHeight,maxSlope,expectedArea,coveredArea,areaTolerance,triangles:parts.length};
}
function createWaterTriangleIndex(profile){
 const vertices=profile.waterVertices,indices=profile.waterIndices;if(!Array.isArray(vertices)||!Array.isArray(indices)||indices.length%3)throw Error('Malformed source water geometry');
 if(indices.length&&!vertices.length)throw Error('Empty indexed source water geometry');
 for(const v of vertices)if(!v||![v.x,v.z,v.h].every(finite))throw Error('Nonfinite source water vertex');
 const cells=new Map(),size=16*(Number.isFinite(profile.gain)&&profile.gain>0?profile.gain/160:1),rows=[];
 for(let i=0;i<indices.length;i+=3){const ids=indices.slice(i,i+3);if(ids.some(k=>!Number.isInteger(k)||k<0||k>=vertices.length))throw Error('Invalid source water index');const triangle=ids.map(k=>vertices[k]);if(!signedArea(triangle))throw Error('Degenerate source water triangle');const row={id:i/3,triangle,minX:Math.min(...triangle.map(v=>v.x)),maxX:Math.max(...triangle.map(v=>v.x)),minZ:Math.min(...triangle.map(v=>v.z)),maxZ:Math.max(...triangle.map(v=>v.z))};rows.push(row);for(let x=Math.floor(row.minX/size);x<=Math.floor(row.maxX/size);x++)for(let z=Math.floor(row.minZ/size);z<=Math.floor(row.maxZ/size);z++){const key=x+','+z;if(!cells.has(key))cells.set(key,[]);cells.get(key).push(row);}}
 return box=>{const seen=new Set(),out=[];for(let x=Math.floor(box.minX/size);x<=Math.floor(box.maxX/size);x++)for(let z=Math.floor(box.minZ/size);z<=Math.floor(box.maxZ/size);z++)for(const row of cells.get(x+','+z)||[])if(!seen.has(row.id)){seen.add(row.id);if(row.maxX>=box.minX&&row.minX<=box.maxX&&row.maxZ>=box.minZ&&row.minZ<=box.maxZ)out.push(row.triangle);}return out;};
}
function continuousNativeWaterContact(triangles,waterTriangles,box,clearance){
 if(!Array.isArray(triangles)||!triangles.length||!Array.isArray(waterTriangles)||!finite(clearance)||clearance<0)return{complete:false,reason:'missing-native-water-geometry'};
 let wet=false,maximumDepth=-Infinity,intersections=0;
 for(const water of waterTriangles){if(!Array.isArray(water)||water.length!==3||water.some(v=>!v||![v.x,v.z,v.h].every(finite)))return{complete:false,reason:'invalid-source-water-triangle'};const[a,b,c]=water,den=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);if(!den)return{complete:false,reason:'degenerate-source-water-triangle'};
 const gx=((b.h-a.h)*(c.z-a.z)-(c.h-a.h)*(b.z-a.z))/den,gz=((b.x-a.x)*(c.h-a.h)-(c.x-a.x)*(b.h-a.h))/den;
 for(const ground of triangles){if(!Array.isArray(ground)||ground.length!==3||ground.some(v=>!v||![v.x,v.z,v.h].every(finite)))return{complete:false,reason:'invalid-native-triangle'};const clipped=clipBox(ground,box),intersection=polygonIntersection(clipped,water);if(intersection.length<3||!Math.abs(signedArea(intersection)))continue;intersections++;for(const v of intersection){const waterH=a.h+gx*(v.x-a.x)+gz*(v.z-a.z),depth=waterH-v.h;maximumDepth=Math.max(maximumDepth,depth);if(depth+clearance>0)wet=true;}}
 }
 return{complete:true,wet,maximumDepth,intersections,capability:'indexed-native-source-water-intersection-v1'};
}
module.exports={continuousNativeSupport,createWaterTriangleIndex,continuousNativeWaterContact};
