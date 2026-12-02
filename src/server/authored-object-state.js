'use strict';
// Retired scenery retains its authored identity for reproducibility,
// but are neither scenery nor physical participants in the rebuilt city.
function isRetiredUrbanScenery(row){
 if(row?.urbanPlacement?.active!==false){
  if((row?.tags||[]).includes('urban-retired'))throw new Error('Active scenery carries a retired urban tag '+row.id);
  return false;
 }
 const kind=row.urbanPlacement.kind;
 const sourceTag={'retired-false-quay':'city-shore','retired-flooded-city-wall':'city-wall','procedural-road-marker':'city-street','retired-municipal-detail':'city-kit'}[kind];
 if(!sourceTag||!(row.tags||[]).includes('urban-retired')||!(row.tags||[]).includes(sourceTag)
   ||row.collision!=='none'||row.vision?.blocks!==false||row.entity||row.interactive||row.resource||row.resourceType)
  throw new Error('Invalid retired urban scenery contract '+row.id);
 if(kind==='procedural-road-marker'&&(row.model!=='roadTile'||row.nativeSupport!==true
   ||row.urbanPlacement.support!=='actual-road-surface'||row.urbanPlacement.skipImportedVisual!==true
   ||row.urbanPlacement.dynamicGeometry!==true||row.urbanPlacement.visualMode!=='procedural-conforming-road'))
  throw new Error('Invalid retired procedural road marker '+row.id);
 return true;
}
module.exports={isRetiredUrbanScenery};
