'use strict';
// Height and grade on the Float32 vertices exported from saved Unity colliders.
function sampler(packet){
 const vertices=packet.vertices,indices=packet.indices,buckets=new Map(),step=10;
 for(let i=0;i<indices.length;i+=3){const tri=indices.slice(i,i+3).map(id=>vertices[id]);
  for(let x=Math.floor(Math.min(...tri.map(v=>v[0]))/step);x<=Math.floor(Math.max(...tri.map(v=>v[0]))/step);x++)for(let z=Math.floor(Math.min(...tri.map(v=>v[2]))/step);z<=Math.floor(Math.max(...tri.map(v=>v[2]))/step);z++){
   const key=x+','+z;if(!buckets.has(key))buckets.set(key,[]);buckets.get(key).push(i);
  }
 }
 function support(x,z){let found=null;for(const index of buckets.get(Math.floor(x/step)+','+Math.floor(z/step))||[]){
  const a=vertices[indices[index]],b=vertices[indices[index+1]],c=vertices[indices[index+2]],den=(b[2]-c[2])*(a[0]-c[0])+(c[0]-b[0])*(a[2]-c[2]);if(Math.abs(den)<1e-10)continue;
  const u=((b[2]-c[2])*(x-c[0])+(c[0]-b[0])*(z-c[2]))/den,v=((c[2]-a[2])*(x-c[0])+(a[0]-c[0])*(z-c[2]))/den,w=1-u-v;
  if(u< -1e-8||v< -1e-8||w< -1e-8)continue;const h=u*a[1]+v*b[1]+w*c[1];if(found===null||h>found)found=h;
 }return found;}
 return {height:support};
}
module.exports={sampler};
