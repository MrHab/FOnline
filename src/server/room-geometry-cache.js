'use strict';
const EMPTY_BOUNDS = Object.freeze({}), EMPTY_TRANSITIONS = Object.freeze([]);

// Only derived geometry is cached. Input scalars are checked on each lookup,
// including in-place authoring edits, without allocating a cache key per step.
class RoomGeometryCache {
  constructor() { this.playableRows = new WeakMap(); this.closedRows = new WeakMap(); this.staticRows = new WeakMap(); }
  playable(loc, dims, compute) {
    const raw = loc.playableBounds || EMPTY_BOUNDS, width = raw.width || loc.localWidthTiles || dims.w;
    const height = raw.height || loc.localHeightTiles || dims.h;
    let row = this.playableRows.get(loc);
    if (row && Object.is(row.width,width) && Object.is(row.height,height) && Object.is(row.minX,raw.minX)
      && Object.is(row.minZ,raw.minZ) && row.w===dims.w && row.h===dims.h) return row.value;
    const value = Object.freeze(compute(loc));
    row = { width,height,minX:raw.minX,minZ:raw.minZ,w:dims.w,h:dims.h,value };
    this.playableRows.set(loc,row); return value;
  }
  closed(room,loc,bounds,dims,radius,inset,tile,getEdges) {
    const transitions = Array.isArray(loc.transitions) ? loc.transitions : EMPTY_TRANSITIONS;
    let row = this.closedRows.get(room), same = row && row.loc===loc && row.id===loc.id
      && row.version===loc.version && row.bounds===bounds && row.w===dims.w && row.h===dims.h
      && row.inset===inset && row.tile===tile && row.transitions.length===transitions.length;
    if (same) for (let i=0;i<transitions.length;i++) {
      const current=transitions[i], old=row.transitions[i];
      if (current?.type!==old?.type || current?.to!==old?.to || current?.direction!==old?.direction) { same=false;break; }
    }
    if (!same) {
      const edges=getEdges(loc);
      row={loc,id:loc.id,version:loc.version,bounds,w:dims.w,h:dims.h,inset,tile,
        transitions:transitions.map(t=>({type:t?.type,to:t?.to,direction:t?.direction})),radii:new Map(),
        minX:((edges.has('west')?bounds.minX:Math.min(bounds.maxX,bounds.minX+inset))-dims.w/2)*tile,
        maxX:((edges.has('east')?bounds.maxX:Math.max(bounds.minX,bounds.maxX-inset))+1-dims.w/2)*tile,
        minZ:((edges.has('south')?bounds.minZ:Math.min(bounds.maxZ,bounds.minZ+inset))-dims.h/2)*tile,
        maxZ:((edges.has('north')?bounds.maxZ:Math.max(bounds.minZ,bounds.maxZ-inset))+1-dims.h/2)*tile};
      this.closedRows.set(room,row);
    }
    let value=row.radii.get(radius);
    if (!value) {
      value=Object.freeze({minX:row.minX+radius,maxX:row.maxX-radius-.001,
        minZ:row.minZ+radius,maxZ:row.maxZ-radius-.001});
      if(row.radii.size>=4)row.radii.delete(row.radii.keys().next().value);
      row.radii.set(radius,value);
    }
    return value;
  }
  staticKey(room,loc,ecology) {
    // Versions may be authored strings. Numeric coercion made them NaN, so
    // every warm lookup missed and different releases shared one blocker key.
    const id=loc?.id||'',version=loc?.version||0,seed=loc?.seed||0;
    const count=Array.isArray(loc?.objects)?loc.objects.length:0,environment=room?.environmentVersion||0;
    const active=ecology?1:0,placement=ecology?.placementRevision||0;
    let row=this.staticRows.get(room);
    if(row&&row.id===id&&row.version===version&&row.seed===seed&&row.count===count
      &&row.environment===environment&&row.active===active&&row.placement===placement)return row.key;
    // Only encode on a miss. JSON separates tuple fields even when a revision
    // contains ':', and strings keep nonfinite numeric metadata distinct.
    const key=JSON.stringify([String(id),String(version),String(seed),count,String(environment),active,String(placement)]);
    if(room&&typeof room==='object')this.staticRows.set(room,{id,version,seed,count,environment,active,placement,key});return key;
  }
}
module.exports={RoomGeometryCache};
