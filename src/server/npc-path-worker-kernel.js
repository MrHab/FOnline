'use strict';
const {findGridPath}=require('./enemy-pathing');
const {circleBlockerPenalty}=require('./location-collision');
const {segmentIntersectsRotatedBlocker}=require('./enemy-ai');
const {buildStaticCollisionSpatialIndex,queryStaticCollisionSpatialIndex}=require('./static-collision-spatial-index');
function preparePathRoom(snapshot){
  return {...snapshot,index:buildStaticCollisionSpatialIndex(snapshot.blockers,{cellSize:8}),
    open:new Uint8Array(snapshot.w*snapshot.h)};
}
function pathForSnapshot(terrain,room,request){
  const radius=.32,toWorld=(tx,tz)=>({x:(tx-room.w/2+.5)*2,z:(tz-room.h/2+.5)*2});
  const candidates=(minX,minZ,maxX,maxZ)=>queryStaticCollisionSpatialIndex(room.index,minX,minZ,maxX,maxZ);
  return findGridPath({gridWidth:room.w,gridHeight:room.h,cacheOpen:true,...request,toWorld,
    isOpen:(tx,tz)=>{
      if(tx<0||tz<0||tx>=room.w||tz>=room.h)return false;
      const key=tz*room.w+tx;if(!room.tiles[key])return false;
      if(room.open[key])return room.open[key]===1;
      const {x,z}=toWorld(tx,tz);
      const open=!terrain.isWaterAt(room.locationId,x,z,radius)
        &&!candidates(x-radius,z-radius,x+radius,z+radius).some(b=>circleBlockerPenalty(x,z,radius,b)>0.0001);
      room.open[key]=open?1:2;return open;
    },
    isStepOpen:(ax,az,bx,bz)=>{
      const a=toWorld(ax,az),b=toWorld(bx,bz),pad=radius*Math.SQRT2;
      return !candidates(Math.min(a.x,b.x)-pad,Math.min(a.z,b.z)-pad,Math.max(a.x,b.x)+pad,Math.max(a.z,b.z)+pad)
        .some(blocker=>segmentIntersectsRotatedBlocker(a.x,a.z,b.x,b.z,blocker,radius,{startPadding:0,endPadding:0}));
    }});
}
module.exports={preparePathRoom,pathForSnapshot};
