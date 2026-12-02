'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const repository=path.resolve(__dirname,'..');
const roomIds=['oldDepot','clanDepotBypass','clanOreExchange','coreZone'];
const folder='Assets/Art/Kromka/RailRooms/';
const own=name=>folder+'Kromka_'+name+'.prefab';
const round=n=>Math.round(n*10000)/10000;
function anchors(definition) {
  const rows=(definition.objects||[]).filter(r=>!r.id.startsWith('room_')).map(r=>({id:r.id,...r.position}));
  for(const row of [...(definition.transitions||[]),...(definition.containers||[])])if(Number.isFinite(row.x)&&Number.isFinite(row.z))rows.push(row);
  if(definition.spawn)rows.push({id:'spawn',...definition.spawn});
  return rows;
}
function draft(definition,base) {
  assert(roomIds.includes(definition.id));assert.equal(definition.id,base.id);
  const r=structuredClone(base),id=r.id,prefix='room_'+id+'_transport_';
  // This final generator augments the base room recipe; repeat application replaces its own roots.
  r.additions=r.additions.filter(row=>!row.id.startsWith(prefix));
  r.remove=[...new Set([...r.remove,...definition.objects.filter(row=>row.id.startsWith(prefix)).map(row=>row.id)])].sort();
  r.viewpoints=r.viewpoints.filter(row=>!row.label.startsWith('transport_'));
  const add=(name,asset,x,z,extra={})=>r.additions.push({id:prefix+name,prefab:own(asset),x:round(x),z:round(z),...extra});
  const view=(label,x,z)=>r.viewpoints.push({label:'transport_'+label,x,z});
  const sourceRails=r.additions.filter(row=>/Kromka_(ServiceRail|RailCurve9)\.prefab$/.test(row.prefab));
  for(const rail of sourceRails) {
    assert.equal(rail.y,-.25,'Rail foundation is authored for the current native cross-section; reauthor rather than bury shifted rails.');
    add('bed_'+rail.id.replace('room_'+id+'_',''),rail.prefab.includes('RailCurve9')?'RailFoundationCurve9':'RailFoundation12',rail.x,rail.z,{y:0,rotY:rail.rotY||0,blocksMovement:false,tags:['rail-foundation','ballast','rail-room']});
  }
  for(const platform of r.additions.filter(row=>/Kromka_MetroPlatform\.prefab$/.test(row.prefab))) {
    const yaw=(platform.rotY||0)*Math.PI/180;
    add('boarding_toe_'+platform.id.replace('room_'+id+'_',''),'StationCantileverToe12',platform.x-.35*Math.cos(yaw),platform.z+.35*Math.sin(yaw),{rotY:platform.rotY||0,tags:['rail-foundation','boarding-support']});
  }
  if(id!=='coreZone') {
    const suffix='; специальное щебёночное железнодорожное основание и дренаж';
    r.theme=base.theme.endsWith(suffix)?base.theme:base.theme+suffix;
    const first=sourceRails[0];if(first)view('ballast',first.x,first.z);
    return r;
  }
  r.theme='Сердцевина: связный подземный транспортный узел, разрушенные тоннельные залы, четыре платформы и служебный обход лабораторий';
  const occupied=new Set(),allAnchors=anchors(definition),solidParts=[];
  function tile(x,z,yaw=0,asset='ConcourseFloor12') {
    const key=[round(x),round(z),round(yaw),asset].join('_');if(occupied.has(key))return;occupied.add(key);
    add('floor_'+key,asset,x,z,{rotY:yaw,blocksMovement:false,tags:['transport-floor','service-apron']});
  }
  // The cross joins the four safe arrival platforms; the ring supplies a second route around the anomaly belts.
  for(let at=-108;at<=108;at+=12)for(const offset of [-6,6]){tile(offset,at);tile(at,offset);}
  for(let x=-24;x<=24;x+=12)for(let z=-24;z<=24;z+=12)tile(x,z);
  for(let at=-96;at<=96;at+=12){tile(at,-96);tile(at,96);tile(-96,at);tile(96,at);}
  function link(name,a,b) {
    const length=Math.hypot(b.x-a.x,b.z-a.z),count=Math.ceil(length/12),yaw=Math.atan2(b.x-a.x,b.z-a.z)*180/Math.PI;
    for(let i=0;i<count;i++){const t=(i+.5)/count;tile(a.x+(b.x-a.x)*t,a.z+(b.z-a.z)*t,yaw,'ServiceWalk12');}
  }
  for(const [name,x,z] of [['Sprout',67,67],['Circuit',-67,67],['Alloy',-67,-67],['Spectrum',67,-67]])link(name,{x:Math.sign(x)*96,z:Math.sign(z)*96},{x,z});
  link('pump',{x:-96,z:36},{x:-84,z:36});link('relay',{x:96,z:36},{x:84,z:36});link('depot',{x:0,z:-96},{x:0,z:-84});
  function solid(name,asset,x,z,yaw=0,radius=1.1) {
    // Keep every pre-existing object and functional anchor clear, including actor and anomaly witnesses.
    if(allAnchors.some(a=>Math.hypot(a.x-x,a.z-z)<4+radius))return false;
    const part={name,asset,x:round(x),z:round(z),yaw,radius};solidParts.push(part);
    add(name,asset,x,z,{rotY:yaw,tags:['transport-structure','underground']});return true;
  }
  // Widely spaced pillars and wall fragments provide real cover while retaining lateral passages.
  for(const yaw of [0,90])for(const at of [-108,-84,-60,-36,36,60,84,108]) {
    const put=(x,z)=>yaw===0?{x,z}:{x:z,z:-x};
    for(const side of [-1,1]){const p=put(side*18,at);solid('gallery_pier_'+yaw+'_'+side+'_'+at,'ConcoursePier',p.x,p.z,yaw);}
    const p=put(0,at);add('gallery_rib_'+yaw+'_'+at,'ConcourseArch',p.x,p.z,{rotY:yaw,tags:['transport-vault','underground']});
    if(Math.abs(at)>=60)for(const side of [-1,1]){const w=put(side*18,at+5);solid('gallery_wall_'+yaw+'_'+side+'_'+at,'RuinedWall4',w.x,w.z,yaw,2.1);}
  }
  for(const [name,x,z,yaw] of [['uprava',0,141,0],['artels',-141,0,90],['contour',141,0,90],['league',0,-141,0]]) {
    const a=yaw*Math.PI/180,place=(dx,dz)=>({x:x+dx*Math.cos(a)+dz*Math.sin(a),z:z-dx*Math.sin(a)+dz*Math.cos(a)});
    for(const side of [-1,1])for(const at of [-12,0,12]){const p=place(side*8,at);tile(p.x,p.z,yaw,'StationApron12');}
    for(const at of [-12,0,12]) {
      for(const side of [-1,1]){const p=place(side*11.2,at);solid('station_pier_'+name+'_'+side+'_'+at,'ConcoursePier',p.x,p.z,yaw);}
      const p=place(0,at);add('station_rib_'+name+'_'+at,'StationArch',p.x,p.z,{rotY:yaw,tags:['transport-vault','underground']});
      if(at!==0)add('station_broken_roof_'+name+'_'+at,'StationBrokenRoof',p.x,p.z,{rotY:yaw,role:'roof',blocksMovement:false,tags:['roof-cutaway','underground']});
    }
    const p=place(8,x<0||z<0?18:-18);link(name+'-arrival',{x:p.x,z:p.z},{x:x===0?6:Math.sign(x)*108,z:z===0?-6:Math.sign(z)*108});
  }
  // Ring galleries have open corners and frequent side exits; no complete wall encloses combat areas.
  for(const side of [-1,1])for(const at of [-72,-48,-24,24,48,72])for(const axis of [0,1]) {
    const x=axis===0?at:side*102,z=axis===0?side*102:at;
    solid('ring_ruin_'+axis+'_'+side+'_'+at,'RuinedWall4',x,z,axis===0?90:0,2.1);
  }
  for(const side of [-1,1])for(const at of [-132,-108,-84,-60,60,84,108,132])for(const axis of [0,1]) {
    const x=axis===0?at:side*155,z=axis===0?side*155:at;
    solid('excavated_edge_'+axis+'_'+side+'_'+at,'ExcavatedHallWall12',x,z,axis===0?90:0,6.1);
  }
  for(const at of [-36,36])for(const side of [-1,1])solid('central_pier_'+side+'_'+at,'ConcoursePier',side*36,at);
  for(const at of [-60,60])add('gallery_broken_roof_'+at,'ConcourseBrokenRoof',0,at,{role:'roof',blocksMovement:false,tags:['roof-cutaway','underground']});
  // Side walls follow the floor circulation plan, opening at crossings and authored targets.
  const corridorParts=[],wallCenters=new Set();
  function rectangle(x,z,yaw,width,length) {
    const a=yaw*Math.PI/180,c=Math.cos(a),s=Math.sin(a);
    return {corners:[[-width/2,-length/2],[width/2,-length/2],[width/2,length/2],[-width/2,length/2]].map(([dx,dz])=>[x+dx*c+dz*s,z-dx*s+dz*c]),axes:[[c,-s],[s,c]]};
  }
  function overlaps(a,b) {
    return [...a.axes,...b.axes].every(axis=>{
      const aa=a.corners.map(p=>p[0]*axis[0]+p[1]*axis[1]),bb=b.corners.map(p=>p[0]*axis[0]+p[1]*axis[1]);
      return Math.max(...aa)>Math.min(...bb)+.001&&Math.max(...bb)>Math.min(...aa)+.001;
    });
  }
  const floorRects=r.additions.filter(row=>row.id.startsWith(prefix+'floor_')).map(row=>rectangle(row.x,row.z,row.rotY||0,row.prefab.endsWith('StationApron12.prefab')?4:row.prefab.endsWith('ServiceWalk12.prefab')?6:12,12));
  const protectedRails=sourceRails.filter(row=>!row.prefab.includes('RailCurve9')).map(row=>rectangle(row.x,row.z,row.rotY||0,3.4,12));
  function gallery(name,a,b,width,arch,roof) {
    const length=Math.hypot(b.x-a.x,b.z-a.z),yaw=Math.atan2(b.x-a.x,b.z-a.z)*180/Math.PI,angle=yaw*Math.PI/180;
    const place=(lateral,distance)=>({x:a.x+lateral*Math.cos(angle)+distance*Math.sin(angle),z:a.z-lateral*Math.sin(angle)+distance*Math.cos(angle)});
    let walls=0;
    for(let distance=2;distance<=length-2+.001;distance+=4)for(const side of [-1,1]) {
      // A full-width side bay every 24 m preserves routes into the combat field.
      if(Math.floor(distance/4)%6===5)continue;
      const p=place(side*(width*.5+.55),distance),key=[round(p.x),round(p.z),round(yaw%180)].join('_');if(wallCenters.has(key))continue;
      const shape=rectangle(p.x,p.z,yaw,.95,4);
      if(floorRects.some(rect=>overlaps(shape,rect))||protectedRails.some(rect=>overlaps(shape,rect)))continue;
      if(solid(name+'_wall_'+side+'_'+round(distance),'GallerySideWall4',p.x,p.z,yaw,2.1)){wallCenters.add(key);walls++;}
    }
    for(let distance=6;arch&&distance<length-3;distance+=12) {
      const p=place(0,distance);
      add(name+'_arch_'+round(distance),arch,p.x,p.z,{rotY:yaw,tags:['transport-vault','underground','ceiling-light']});
      if(Math.round(distance/12)%2===0)add(name+'_ceiling_'+round(distance),roof,p.x,p.z,{rotY:yaw,role:'roof',blocksMovement:false,tags:['roof-cutaway','underground','ceiling-light']});
    }
    corridorParts.push({name,a,b,width,walls,freeFloorWidth:width,wallThickness:.95});
  }
  gallery('north_south_gallery',{x:0,z:-114},{x:0,z:114},24,'GalleryArch26','GalleryCeilingFragment');
  gallery('east_west_gallery',{x:-114,z:0},{x:114,z:0},24,'GalleryArch26','GalleryCeilingFragment');
  gallery('central_hall_sides',{x:0,z:-30},{x:0,z:30},60,null,null);
  gallery('central_hall_ends',{x:-30,z:0},{x:30,z:0},60,null,null);
  gallery('north_ring',{x:-96,z:96},{x:96,z:96},12,'RingArch14','RingCeilingFragment');
  gallery('south_ring',{x:-96,z:-96},{x:96,z:-96},12,'RingArch14','RingCeilingFragment');
  gallery('west_ring',{x:-96,z:-96},{x:-96,z:96},12,'RingArch14','RingCeilingFragment');
  gallery('east_ring',{x:96,z:-96},{x:96,z:96},12,'RingArch14','RingCeilingFragment');
  // The 6 m laboratory walk sits in a wider excavated hall, clear of its native sentry positions.
  for(const [name,x,z] of [['sprout',67,67],['circuit',-67,67],['alloy',-67,-67],['spectrum',67,-67]])gallery('lab_'+name,{x:Math.sign(x)*96,z:Math.sign(z)*96},{x,z},12,'RingArch14','RingCeilingFragment');
  for(const [name,x,z,yaw] of [['uprava',0,141,0],['artels',-141,0,90],['contour',141,0,90],['league',0,-141,0]]) {
    const angle=yaw*Math.PI/180;
    gallery('station_hall_'+name,{x:x-18*Math.sin(angle),z:z-18*Math.cos(angle)},{x:x+18*Math.sin(angle),z:z+18*Math.cos(angle)},22.4,'StationGalleryArch24','StationCeilingFragment');
  }
  // Saved native ray witnesses identify the vault ribs, wall springing and tunnel
  // sides as body occluders. Opt in those exact renderers; floors, buried feet,
  // stone beds, furniture and the four canonical metro carriages stay opaque.
  const indices=(stem,n)=>Array.from({length:n},(_,i)=>stem+i);
  const oldVault=[...indices('VaultRib',12),...[0,3,6,9].map(i=>'ServiceLuminaire'+i)];
  const newVault=[...indices('ConnectedVaultRib',16),'WallToVaultSpring-1','WallToVaultSpring1','CeilingBlueServiceLight-1','CeilingBlueServiceLight1'];
  const cameraRenderers={
    GallerySideWall4:['RetainingWall','VaultSpringing'],
    ConcourseArch:oldVault,
    StationArch:oldVault,
    GalleryArch26:newVault,
    StationGalleryArch24:newVault,
    RingArch14:newVault,
    ServiceArch8:newVault,
    MetroTunnel:['TunnelSide-1','TunnelSide1','TunnelDepth','PortalRib-1','PortalRib1']
  };
  for(const row of r.additions) {
    const asset=row.prefab.match(/Kromka_([^/]+)\.prefab$/)?.[1],selected=cameraRenderers[asset];if(!selected)continue;
    if(asset!=='MetroTunnel'&&!row.id.startsWith(prefix))continue;
    row.tags=[...new Set([...(row.tags||[]),'camera-cutaway',...selected.map(name=>'camera-cutaway-renderer:'+name)])];
  }
  view('junction',0,36);view('gallery',6,90);view('station',6,141);view('lab_route',72,90);
  r.transportAcceptance={preservedSourceAnchors:allAnchors.length,solidParts:solidParts.map(p=>({id:prefix+p.name,x:p.x,z:p.z,rotationY:p.yaw,clearanceRadius:p.radius+4})),corridors:corridorParts,nativeRailCrossSection:{rootY:-.25,nativeOriginLift:.25,ballastBottom:-.25,ballastTop:-.03,sleeperBottom:-.07,sleeperTop:.09,railHeadBottom:.195,railHeadTop:.255,existingGroundTop:-.05},railFoundation:'Native ballast bottom -.25 embeds .005 into the owned foundation top -.245. The foundation toe -.54 embeds into the -.52 trench floor; sleepers retain their native bottom -.07. A noncolliding gravel skin exposes small stone 3 mm above the preserved native ballast top.'};
  return r;
}
function apply(options={}) {
  const root=options.root||repository;const result=[];
  for(const id of roomIds){const file=path.join(root,'data/kromka/room-appearance-layouts',id+'.json'),definition=JSON.parse(fs.readFileSync(path.join(root,'data/locations',id+'.json'))),recipe=draft(definition,JSON.parse(fs.readFileSync(file)));fs.writeFileSync(file,JSON.stringify(recipe,null,2)+'\n');result.push({id,additions:recipe.additions.length});}
  return result;
}
function surfaceProfile(definition,recipe) {
  const p={locationId:definition.id,theme:'Специальное основание существующих железнодорожных путей; неизменные авторские положения объектов',width:definition.map.width,depth:definition.map.depth,surfaceStyle:'dust',fixedAuthoredPoses:true,terrainSegments:definition.id==='coreZone'?512:128,features:[],foundations:[],routes:[]};
  for(const rail of recipe.additions.filter(row=>/Kromka_(ServiceRail|RailCurve9)\.prefab$/.test(row.prefab))) {
    const yaw=(rail.rotY||0)*Math.PI/180;
    if(!rail.prefab.includes('RailCurve9'))p.foundations.push({id:rail.id+'_trench',x:rail.x,z:rail.z,halfX:2.1,halfZ:6.4,height:-.47,blend:3,rotationY:yaw});
    else for(let i=0;i<30;i++) {
      const t=(i+.5)*Math.PI/60,dx=4.5-9*Math.cos(t),dz=4.5-9*Math.sin(t);
      p.foundations.push({id:rail.id+'_trench_'+i,x:rail.x+dx*Math.cos(yaw)+dz*Math.sin(yaw),z:rail.z-dx*Math.sin(yaw)+dz*Math.cos(yaw),halfX:2.1,halfZ:.7,height:-.47,blend:3,rotationY:yaw+Math.PI-t});
    }
  }
  // Existing boarding slabs stay at their authored pose. Their foundation starts outside all sleeper feet,
  // runs outward to the unchanged flat hall floor, and remains narrow only on the track-facing side.
  for(const platform of recipe.additions.filter(row=>/Kromka_MetroPlatform\.prefab$/.test(row.prefab))) {
    const yaw=(platform.rotY||0)*Math.PI/180;
    p.foundations.push({id:platform.id+'_boarding_bank',x:platform.x+Math.cos(yaw),z:platform.z-Math.sin(yaw),halfX:1.5,halfZ:6.4,height:0,blend:.12,rotationY:yaw});
  }
  p.foundations.push(...(recipe.terrainFoundations||[]));
  return p;
}
function applySurface(catalog,options={}) {
  const root=options.root||repository;
  const untouched=catalog.profiles.filter(p=>!roomIds.includes(p.locationId));
  catalog.profiles=[...untouched,...roomIds.map(id=>surfaceProfile(JSON.parse(fs.readFileSync(path.join(root,'data/locations',id+'.json'))),JSON.parse(fs.readFileSync(path.join(root,'data/kromka/room-appearance-layouts',id+'.json')))))];
  return catalog;
}
if(require.main===module)console.log(JSON.stringify(apply(),null,2));
module.exports={apply,applySurface,surfaceProfile,draft,roomIds,anchors};
