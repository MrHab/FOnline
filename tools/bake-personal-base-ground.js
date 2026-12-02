'use strict';

// Bakes the service yard in metres. Fine aggregate, normals and weather are
// supplied by the shared Kromka Ground material at runtime.
const path = require('node:path');
const sharp = require('sharp');
const fs = require('node:fs');

const folder = path.resolve(__dirname, '../unity-client/Assets/Art/Kromka/PreparedGround/personalBase');
const span = 76;
const size = 1024;
const definition = require('../data/locations/personalBase.json');
const verge = require('./data/personal-base-verge.json');
const origin = definition.objects.find(item => item.id === 'base_exit').position;
const clamp = t => Math.max(0, Math.min(1, t));
const mix = (a, b, t) => a + (b - a) * t;
function smooth(a, b, value) {
  const t = clamp((value - a) / (b - a));
  return t * t * (3 - 2 * t);
}
function hash(x, z) {
  let h = Math.imul(x, 1597334677) ^ Math.imul(z, 3812015801) ^ 113187;
  h = Math.imul(h ^ h >>> 16, 2246822519);
  return ((h ^ h >>> 13) >>> 0) / 4294967296;
}
function noise(x, z) {
  const i = Math.floor(x), j = Math.floor(z);
  return mix(mix(hash(i, j), hash(i + 1, j), smooth(0, 1, x - i)),
    mix(hash(i, j + 1), hash(i + 1, j + 1), smooth(0, 1, x - i)), smooth(0, 1, z - j));
}
function route(points) {
  let length = 0;
  return points.slice(1).map(([x, z], i) => {
    const [x0, z0] = points[i], dx = x - x0, dz = z - z0;
    const len = Math.hypot(dx, dz);
    const edge = { x: x0, z: z0, dx: dx / len, dz: dz / len, len, start: length };
    length += len;
    return edge;
  });
}
function nearest(edges, x, z) {
  let squared = Infinity, along = 0, side = 0;
  for (const e of edges) {
    const px = x - e.x, pz = z - e.z;
    const u = Math.max(0, Math.min(e.len, px * e.dx + pz * e.dz));
    const d = (px - u * e.dx) ** 2 + (pz - u * e.dz) ** 2;
    if (d < squared) {
      squared = d; along = e.start + u; side = Math.sign(px * e.dz - pz * e.dx);
    }
  }
  return { distance: Math.sqrt(squared), along, side };
}
function box(x, z, left, bottom, right, top) {
  return Math.max(left - x, x - right, bottom - z, z - top);
}

// A two-track delivery approach curves towards the lay-by beside the gate.
// Both foot branches stay in the space between the existing building plots.
const drive = route([[-.5,-39],[-.5,-28],[origin.x,origin.z-1],[.65,-22],[1.8,-20.25],
  [3.4,-19],[5.35,-18.48],[7,-18.65],[8.15,-19.15]]);
const workshop = route([[.1,-21.4],[-1.6,-20.1],[-2.72,-18.65],[-2.95,-16.6],
  [-3.55,-15.05],[-5.35,-13.55],[-7.65,-12.3],[-7.9,-10.9]]);
const walk = route([[.85,-20],[.52,-16.5],[.18,-11.5],[.25,-5],[-.22,1],[.1,7.7],[.65,12.4]]);
const contacts = [
  [-4.8,-23,.45,.8], [4.8,-23,.45,.8], [-4.4,-18.8,.50,1.09], [-6.6,-22.1,.43,.43],
  [-4.25,-20.9,.65,.55], [-23,-14,1.1,.8]
];
const edges = verge.groups.map(group => {
  const horizontal = group.side === 'north' || group.side === 'south';
  const sign = group.side === 'north' || group.side === 'east' ? 1 : -1;
  return { ...group, horizontal, sign };
});
const northWalk = route([[.65,12.4],[.72,15.2],[.31,18.7],[.53,22.1],[.85,24.0]]);
// Loose fines settle in the lee of the permanent concrete and service trench.
// Set by the fixed yard layout; the buildable furniture may occupy any plot.
const dustFans = [
  [-15.2,-17.8,7.9,2.3,-.24], [5.8,-22.5,5.1,1.8,.22],
  [-21.4,-12.1,4.0,1.85,-.40], [-11.7,-6.4,5.3,2.45,.34],
  [15.1,4.8,7.6,2.8,-.42], [4.2,20.2,4.8,2.0,.31]
];

async function bake() {
  const color = Buffer.alloc(size * size * 3);
  const mask = Buffer.alloc(size * size);
  for (let y = 0; y < size; y++) {
    const z = (.5 - (y + .5) / size) * span;
    for (let i = 0; i < size; i++) {
      const x = ((i + .5) / size - .5) * span;
      const broad = noise(x * .12 + 7, z * .12);
      const worn = noise(x * 1.31, z * 1.31 + 4);
      const grit = hash(i, y);
      const warp = .52 * (noise(x * .83, z * .71) - .5) + .18 * (worn - .5);
      const truck = nearest(drive, x, z), foot = nearest(workshop, x, z), aisle = nearest(walk, x, z);
      const road = (1 - smooth(1.15, 2.38, truck.distance + warp)) * (.74 + .26 * broad);
      const track = Math.exp(-((truck.distance - .84 - .065 * Math.sin(truck.along * .72)) ** 2) / .048)
        * road * smooth(.09, .58, noise(truck.along * .57, truck.side * 9));
      const tread = track * smooth(.26, .70, worn) * Math.max(0, Math.cos(truck.along * 21 + truck.distance * 9));
      const pathWear = Math.max((1 - smooth(.38, 1.26, foot.distance + warp)) * .93,
        (1 - smooth(.35, 1.13, aisle.distance + warp)) * (.68 + .19 * broad));
      const edgeDust = noise(x * .45 + 8, z * .25) * .38 + broad * .62;
      const fines = (worn - .5) * 10 + (grit - .5) * 10;
      let rgb = [108 + edgeDust * 33 + fines, 104 + edgeDust * 23 + fines, 93 + edgeDust * 17 + fines];
      function coat(pigment, weight) {
        rgb = rgb.map((c, k) => mix(c, pigment[k], clamp(weight)));
      }
      // The approved bed-and-lamp corner includes its visible approach.
      // Feather changes outside that piece of ground, including the JPEG blocks.
      const surrounding = smooth(.83, 5.0, box(x, z, -2, -3, 14, 12));
      const driftTone = noise(.19*x + .11*z - 7, .14*z - .05*x) - .5;
      const mineral = .67*broad + .33*noise(.36*x + 11, .23*z - 6);
      const yardTone = (mineral - .5)*19 + 8*driftTone + fines*.59;
      coat([143 + yardTone, 110 + yardTone, 87 + yardTone*.89], surrounding);
      const reach = Math.max(Math.abs(x), Math.abs(z));
      // Exposed gravel stays in loose drifts on the shoulders, leaving clear,
      // calm ground through the centre and on the building pads.
      const shelf = smooth(10.7, 24, reach + driftTone*5);
      const gravel = shelf*smooth(.39, .76, noise(x*.28 + 4, z*.39 - 2));
      coat([123 + fines, 104 + fines, 90 + fines], gravel*surrounding*.42);
      if (gravel > .01) {
        const cx = Math.floor(x*2.45), cz = Math.floor(z*2.45);
        const dx = x*2.45 - cx - .24 - .48*hash(cx,cz+15);
        const dz = z*2.45 - cz - .24 - .48*hash(cx+3,cz+19);
        const radius = .15 + .17*hash(cx+19,cz);
        const shape = Math.abs(dx+.34*dz) + 1.32*Math.abs(dz);
        const chip = 1-smooth(radius*.28,radius,shape);
        const pigment = hash(cx-3,cz+41)*19;
        coat([123+pigment,106+pigment,95+pigment], gravel*chip*surrounding);
      }

      // The sheltered eastern yard holds fine ochre dust. Foot traffic fans
      // out from the main aisle and packs it smooth. All features describe the
      // yard itself: its movable furniture leaves no permanent marks.
      const yardX = x - 6, yardZ = z - 4;
      const extent = Math.hypot((yardX + .16 * yardZ) / 13.8, yardZ / 13);
      if (extent < 1.62) {
        const drift = noise(.28 * x + .16 * z + 13, .19 * z - .09 * x);
        const dust = 1 - smooth(.64, 1.42, extent + (drift - .5) * .33);
        const cross = z - 2.4 - .34 * x + .035 * (x - 5) ** 2;
        const packed = (1 - smooth(.45, 3.05, Math.abs(cross + .9 * (drift - .5))))
          * (1 - smooth(4.5, 9, Math.abs(x - 4)));
        const mottling = (broad - .5) * 11 + (drift - .5) * 12;
        const silt = (worn - .5) * 3 + (grit - .5) * 2;
        const tone = mottling + silt + packed * 4;
        coat([146 + tone, 113 + tone, 89 + tone * .89], dust);

        // Small loose chips survive in sparse pockets off the swept ground.
        const cx = Math.floor(x * 2), cz = Math.floor(z * 2);
        const pocket = smooth(.50, .80, noise(.74 * x + 23, .62 * z - 18));
        if (pocket > 0 && hash(cx + 37, cz) < .52) {
          const dx = x * 2 - cx - .22 - .56 * hash(cx, cz - 7);
          const dz = z * 2 - cz - .23 - .55 * hash(cx + 9, cz);
          const radius = .11 + .16 * hash(cx - 2, cz + 19);
          const shape = Math.abs(dx + .31 * dz) + 1.28 * Math.abs(dz);
          const chip = 1 - smooth(radius * .4, radius, shape);
          const face = hash(cx - 17, cz) * 17;
          coat([141 + face, 124 + face, 106 + face], chip * pocket * dust * (1 - .94 * packed));
        }
      }

      // Aggregate delivered at the entrance and lighter, smoother foot traffic.
      coat([155 + fines, 143 + fines, 119 + fines], road * .89);
      coat([157 + fines, 146 + fines, 125 + fines], pathWear * (.69 + .2 * worn));
      coat([93 + fines, 87 + fines, 77 + fines], track * .49 + tread * .15);
      const driveShoulder = Math.exp(-((truck.distance + warp - 1.65) ** 2) / .06);
      coat([163, 153, 135], driveShoulder * worn * .55);
      if (surrounding > 0) {
        const laneDist = z > 12.4 ? nearest(northWalk,x,z).distance : aisle.distance;
        const lane = (1-smooth(.43,1.65,laneDist+warp))*(1-smooth(19,23.6,z))*
          smooth(-22.6,-18.6,z);
        coat([165+yardTone*.5,129+yardTone*.53,94+yardTone*.6],lane*surrounding*.80);
        coat([155+fines,122+fines,94+fines],(foot.distance < 1.5 ? pathWear : 0)*surrounding*.65);
        coat([151+fines*.67,119+fines*.67,94+fines*.67],road*surrounding*.79);
        coat([108+fines,86+fines,69+fines],(track*.46+tread*.24)*surrounding);
        coat([162,135,106],driveShoulder*worn*.42*surrounding);
      }

      // Old poured service slab, with joints and a worn line at the workbench.
      const apron = box(x, z, -11.6, -22.15, -3.40, -15.55);
      const slab = 1 - smooth(-.08, .19, apron + warp * .38);
      if (slab > 0) {
        const u = x + 11.58, v = z + 22.13;
        const slabTone = hash(Math.floor(u / 2.78), Math.floor(v / 3.29)) * 13;
        coat([136 + slabTone + fines, 139 + slabTone + fines, 133 + slabTone + fines], slab);
        const seam = Math.min(Math.abs(u - 2.78 * Math.round(u / 2.78)), Math.abs(v - 3.29 * Math.round(v / 3.29)));
        coat([66, 66, 60], (1 - smooth(.023, .12, seam + warp * .16)) * slab * .71);
        const stripe = Math.min(Math.abs(x + 3.70), Math.abs(z + 15.88));
        coat([192, 157, 85], (1 - smooth(.055, .12, stripe)) * slab * smooth(.22, .55, worn) * .81);
        const spill = Math.hypot((x + 4.6) / .96, (z + 18.9) / 1.43);
        coat([67, 68, 62], (1 - smooth(.38, 1.09, spill + warp)) * .47 * slab);
        const blown = smooth(-1.05,.05,apron+warp*.55)*smooth(.1,.71,worn);
        coat([147+yardTone,119+yardTone,95+yardTone],blown*slab*.58);
      }

      // The unloading pocket merges with the delivery track. Compacted grit
      // covers most of the old concrete; only a few warm, weathered patches
      // show through. The crate's 1 x 1.5 m footprint rests on two runners.
      let apronGravel = 0;
      const lx = x - 7.8, lz = z + 21.1;
      if (Math.abs(lx) < 3.7 && Math.abs(lz) < 3.25) {
        const pocket = Math.hypot((lx + .26 * lz + .11) / 2.05, (lz - .24) / 1.72);
        const deposits = smooth(.18, .83, noise(x * 1.08, z * .76 + .33));
        const shoulder = 1 - smooth(.42, 1.48, pocket + warp * .53);
        apronGravel = shoulder * (.22 + .23 * deposits);
        coat([141 + fines, 131 + fines, 112 + fines], shoulder * (.26 + .20 * deposits));
        const remnant = 1 - smooth(.16, .85, Math.hypot(lx / 1.55, (lz + .12) / 1.12) + warp);
        coat([127 + fines, 122 + fines, 109 + fines], remnant * (1 - deposits) * .52);
        const runner = box(Math.abs(lx), lz, .24, -.62, .39, .62);
        coat([76, 71, 60], (1 - smooth(-.02, .16, runner + warp * .11)) * .54);
      }
      for (const [cx, cz, hx, hz] of contacts) {
        const d = box(x, z, cx - hx, cz - hz, cx + hx, cz + hz);
        if (d < .56) coat([72, 69, 61], (1 - smooth(-.1, .54, d + warp * .3)) * .59);
      }
      // A fan of laminated shale and grit extends farther into the yard than
      // the rocky ledge. These flat deposits can safely underlie future builds.
      if (reach > 16.2) for (const group of edges) {
        const axis = group.horizontal ? x : z;
        const across = group.sign*(group.horizontal ? z : x);
        const u = axis-group.at;
        if (across < 16.2 || Math.abs(u)>group.length*.95) continue;
        const alongGroup = u/group.length;
        const sweep=.27+.72*(alongGroup+.37)**2+.49*(1+Math.sin(group.at*.62+alongGroup*5.7));
        const inside = 28.36+sweep-across;
        const tail = (group.kind === 'ledge' ? 4.45 : 3.32)*group.weight;
        const radius = Math.hypot((u-.31*inside)/(group.length*.60),
          inside/(inside>0 ? tail : tail*.76));
        const feather = 1-smooth(.38,1.45,radius+(broad-.5)*.42+warp*.38);
        if (feather<=0) continue;
        const gritBand = .36+.64*smooth(.25,.72,worn);
        const base = group.kind === 'grass' ? [146,117,81] : [118,105,102];
        coat([base[0]+fines,base[1]+fines,base[2]+fines],feather*gritBand*.71);
        const cx=Math.floor(x*2.18),cz=Math.floor(z*2.18);
        const px=x*2.18-cx-.16-.68*hash(cx,cz-29);
        const pz=z*2.18-cz-.16-.68*hash(cx+41,cz);
        const chip = Math.abs(px+.31*pz)+Math.abs(pz)*1.36;
        const chipSize=.10+.35*hash(cx-19,cz+5);
        const edge=1-smooth(chipSize*.61,chipSize,chip);
        const rock=hash(cx-23,cz);
        coat([120+rock*34,103+rock*29,95+rock*24],feather*edge);
        const contact = 1-smooth(.15,.94,Math.hypot(u/(group.length*.46),inside/(group.kind==='ledge' ? 1.10 : .76))+warp*.31);
        coat([93+fines*.60,78+fines*.59,67+fines*.58],contact*(group.kind==='ledge' ? .54 : .34));
      }

      if (surrounding>.001) {
        let fan=0;
        for (const [ax,az,rx,rz,slope] of dustFans) {
          const along=x-ax, across=z-az-slope*along;
          if (Math.abs(along)>rx*1.58 || Math.abs(across)>rz*1.58) continue;
          const rim=Math.hypot(along/rx,across/rz)+(broad-.5)*.46+warp*.38;
          fan=Math.max(fan,1-smooth(.40,1.34,rim));
        }
        const drift = noise(.28*x+.11*z+28,.19*z-.14*x-2);
        const shadow = smooth(.30,.69,drift)*(.45+.55*worn);
        coat([116+fines*.81,98+fines*.82,90+fines*.78],fan*surrounding*shadow*.77);
        // Low-contrast windrow streaks braid through gravel fans. Their irregular
        // widths/interruptions survive downsampling without looking like ruts.
        const streak = 1-smooth(.027,.15,Math.abs(Math.sin(.96*z+.35*x+drift*3.4)));
        coat([164+fines*.46,136+fines*.53,110+fines*.54],fan*surrounding*streak*.17);
        // Iron-rich dirt and oil dust wash out below the fixed service slab and
        // power mount. The longer strokes follow tracks, not future furnishings.
        const drain=Math.hypot((x+6.8+(z+18.05)*.67)/3.7,(z+18.05)/1.14);
        const bleed=(1-smooth(.27,1.55,drain+warp*.79))*smooth(.23,.75,worn);
        coat([81+fines*.65,75+fines*.69,65+fines*.67],bleed*surrounding*.46);
        const discharge=Math.hypot((x+23.35)/2.1,(z+13.75-(x+23.35)*.48)/1.44);
        coat([102+fines,89+fines,77+fines],(1-smooth(.68,1.47,discharge+warp*.73))*surrounding*.63);
      }

      // Continuous packed-earth spine. The shoulders pulse gently at walking
      // scale and tail into the far yard; only this narrow aisle passes beside
      // the bedding vignette and leaves the soil under the cots untouched.
      if (Math.abs(x)<3.8 && z>-24.6 && z<27.4) {
        const lane=z>12.4 ? nearest(northWalk,x,z) : aisle;
        const bend=.25*(noise(z*.38,42)-.5)+.36*(noise(z*.13,-7)-.5);
        const drift=.48*(broad-.5)+.21*(worn-.5);
        const d=lane.distance+drift+bend*lane.side;
        const extent=smooth(-23.9,-20.0,z)*(1-smooth(23.5,27.0,z));
        const protect=1-smooth(1.75,2.65,x);
        const strength=extent*protect;
        const compact=(1-smooth(.31,1.47,d))*(.80+.10*broad+.10*noise(z*.43,x*.79-3));
        const shoulder=(1-smooth(.95,2.53,d))*(.63+.33*noise(.94*x,z*.37+8));
        coat([146+fines*.68,115+fines*.76,89+fines*.74],strength*shoulder*.72);
        const fleck = 1.6*(grit-.5)+2.6*(worn-.5)+4.1*(broad-.5);
        coat([169+fleck,136+fleck,103+fleck],strength*compact*.91);
        const pocket = smooth(.41,.78,noise(z*.81,41))*(1-smooth(.10,.46,Math.abs(d-1.24)));
        coat([125+fines,106+fines,92+fines],strength*pocket*.46);
      }
      let p = (y * size + i) * 3;
      for (const channel of rgb) color[p++] = Math.round(channel);
      mask[y * size + i] = Math.round(255 * clamp(Math.max(apronGravel, (road * .90 + pathWear * .47) * (1 - slab)) + track * .10));
    }
  }
  fs.mkdirSync(folder, { recursive: true });
  await sharp(color, { raw: { width: size, height: size, channels: 3 } })
    .jpeg({ quality: 91, chromaSubsampling: '4:4:4' }).toFile(path.join(folder, 'YardAlbedo.jpg'));
  const red = await sharp(mask, { raw: { width: size, height: size, channels: 1 } })
    .resize(256, 256).greyscale().raw().toBuffer();
  const rgb = Buffer.alloc(red.length * 3);
  red.forEach((v, i) => { rgb[i * 3] = v; });
  await sharp(rgb, { raw: { width: 256, height: 256, channels: 3 } })
    .png().toFile(path.join(folder, 'YardRoutes.png'));

  // Keep the scan's aggregate registered to its existing normal and roughness
  // maps. Remove most of the metre-scale colour blotches offline; the yard map
  // above supplies wear at that scale without extra shader samples.
  const scan = path.resolve(folder, '../../../../Resources/RealmOfAshes/Ground/dirty_concrete_albedo.jpg');
  const tile = sharp(scan).resize(512, 512);
  const [sharpGrain, broadGrain] = await Promise.all([tile.clone().raw().toBuffer(), tile.clone().blur(9).raw().toBuffer()]);
  const mean = [133, 129, 118];
  for (let i = 0; i < sharpGrain.length; i++) {
    const k = i % 3;
    const c = mean[k] + (sharpGrain[i] - broadGrain[i]) * .36 + (broadGrain[i] - mean[k]) * .09;
    sharpGrain[i] = Math.round(Math.max(0, Math.min(255, c)));
  }
  await sharp(sharpGrain, { raw: { width: 512, height: 512, channels: 3 } })
    .jpeg({ quality: 90 }).toFile(path.join(folder, 'YardAggregate.jpg'));
}

bake().catch(error => { console.error(error); process.exitCode = 1; });
