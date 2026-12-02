'use strict';
module.exports={
  crossesWater:(_id,ax,az,bx)=>ax>=10||bx>=10,
  isWaterAt:(_id,x)=>x>=10,
  steepUphill:(_id,ax,az,bx,bz)=>bz>az+1
};
