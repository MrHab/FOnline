'use strict';

// Shared runtime evaluator. Generation finds the dry join once; movement and
// rendering evaluate the same bounded correction without searching the relief.
function smooth(a, b, value) {
  const t = Math.max(0, Math.min(1, (value - a) / (b - a)));
  return t * t * (3 - 2 * t);
}
function smoothMaximum(a, b, epsilon) {
  const d = b - a;
  if (d <= -epsilon) return a;
  if (d >= epsilon) return b;
  return a + (d + epsilon) * (d + epsilon) / (4 * epsilon);
}
function naturalBankHeight(profile, t, distance, waterHeight, rawHeight, inside = false) {
  if (inside || !profile || profile.mode !== 'natural') return rawHeight;
  const run = profile.runA + (profile.runB - profile.runA) * t;
  if (distance >= run) return rawHeight;
  const join = profile.joinStartA + (profile.joinStartB - profile.joinStartA) * t;
  const dry = profile.dryStartA + (profile.dryStartB - profile.dryStartA) * t;
  const toe = waterHeight + profile.toeOffset;
  if (distance <= 0) return toe;
  const raised = smoothMaximum(rawHeight, waterHeight + profile.dryOffset, profile.smoothMaximum);
  const bank = toe + (raised - toe) * smooth(0, dry, distance);
  return rawHeight + (bank - rawHeight) * (1 - smooth(join, run, distance));
}

// Blend corrections from nearby source edges, rather than switching their
// different sloping water heights at a dry-side Voronoi boundary. The common
// minimum-distance factor cancels from the weighted mean and avoids overflow.
// A rejection only: surviving distances and tie order use the original math.
// The guard is padded for every finite clamped projection's rounding; extreme
// or nonfinite bounds fall through to the unchanged calculation.
function outsideSegmentReach(x,z,a,b,reach,axis='z'){
 const az=a[axis],bz=b[axis],minX=Math.min(a.x,b.x),maxX=Math.max(a.x,b.x),minZ=Math.min(az,bz),maxZ=Math.max(az,bz);
 if(!(x<minX-reach||x>maxX+reach||z<minZ-reach||z>maxZ+reach))return false;
 const pad=64*Number.EPSILON*(1+Math.abs(x)+Math.abs(z)+Math.abs(a.x)+Math.abs(b.x)+Math.abs(az)+Math.abs(bz)+Math.abs(reach));
 if(!Number.isFinite(pad))return false;
 return x<minX-reach-pad||x>maxX+reach+pad||z<minZ-reach-pad||z>maxZ+reach+pad;
}
function blendNaturalBanks(edges, x, z, rawHeight, axis = 'z') {
  let minimum=Infinity,weight=0,correction=0;
  for (const edge of edges) {
    const p=edge.bankProfile;
    if(!p||!(p.blendReach>0))continue;
    if(outsideSegmentReach(x,z,edge.a,edge.b,p.blendReach,axis))continue;
    const dx=edge.b.x-edge.a.x,dz=edge.b[axis]-edge.a[axis];
    const t=Math.max(0,Math.min(1,((x-edge.a.x)*dx+(z-edge.a[axis])*dz)/(dx*dx+dz*dz||1)));
    const d=Math.hypot(x-edge.a.x-dx*t,z-edge.a[axis]-dz*t);
    if(d>=p.blendReach)continue;
    const h=naturalBankHeight(p,t,d,edge.a.h+(edge.b.h-edge.a.h)*t,rawHeight);
    if(d===0)return h;
    if(d<minimum){const scale=(d/minimum)**4;weight*=scale;correction*=scale;minimum=d;}
    const w=(1-smooth(0,p.blendReach,d))**2*(minimum/d)**4;
    weight+=w;correction+=w*(h-rawHeight);
  }
  if(weight<=0)return null;
  const mean=rawHeight+correction/weight;
  let lift=0;
  for(const edge of edges) {
    const p=edge.bankProfile;
    if(!p||p.mode!=='natural'||!(p.blendReach>0))continue;
    if(p.runA>=0&&p.runB>=0&&outsideSegmentReach(x,z,edge.a,edge.b,Math.max(p.runA,p.runB),axis))continue;
    const dx=edge.b.x-edge.a.x,dz=edge.b[axis]-edge.a[axis];
    const t=Math.max(0,Math.min(1,((x-edge.a.x)*dx+(z-edge.a[axis])*dz)/(dx*dx+dz*dz||1)));
    const d=Math.hypot(x-edge.a.x-dx*t,z-edge.a[axis]-dz*t);
    const run=p.runA+(p.runB-p.runA)*t;
    if(d>=run)continue;
    const join=p.joinStartA+(p.joinStartB-p.joinStartA)*t,dry=p.dryStartA+(p.dryStartB-p.dryStartA)*t;
    const level=edge.a.h+(edge.b.h-edge.a.h)*t+p.toeOffset+(p.dryOffset-p.toeOffset)*smooth(0,dry,d);
    const influence=(1-smooth(join,run,d))*(minimum/d)**4;
    lift=Math.max(lift,influence*Math.max(0,level-mean));
  }
  return mean+lift;
}

module.exports = { naturalBankHeight, blendNaturalBanks };
