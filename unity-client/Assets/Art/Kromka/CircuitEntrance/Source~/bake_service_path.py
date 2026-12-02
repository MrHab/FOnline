"""Bake the Circuit entrance footpath in world XZ using the bundled CC0 Poly Haven scans.

Source credits and licences: source-assets/ground-textures/sources.json.
Run with Python, Pillow and NumPy. An optional --preview FILE writes the imprint
over neutral earth for inspection. The PNG origin corresponds to the north-west
corner of the world rectangle used by RoaLocalTerrain.
"""
import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


ASSETS = Path(__file__).resolve().parents[4]
GROUND = ASSETS / "Resources/RealmOfAshes/Ground"
X_MIN, Z_MIN, X_MAX, Z_MAX = -68, 64, -60, 80
PPM = 128
W, H = (X_MAX-X_MIN)*PPM, (Z_MAX-Z_MIN)*PPM
# Apron east corner, passage outside the railing, vent south-facing service hatch.
ROUTE = [(-65.48, 66.70), (-64.40, 67.48), (-64.00, 68.31), (-62.99, 69.43),
         (-62.69, 71.17), (-63.39, 73.29), (-64.00, 75.38), (-65.00, 77.38),
         (-65.00, 78.13)]
rng = np.random.default_rng(3847831)
x, z = np.meshgrid(X_MIN+(np.arange(W, dtype='f')+.5)/PPM,
                   Z_MAX-(np.arange(H, dtype='f')+.5)/PPM)


def field(width, height):
    seed = rng.integers(0, 256, (height, width), dtype=np.uint8)
    return np.asarray(Image.fromarray(seed).resize((W, H), Image.Resampling.BICUBIC), dtype='f') / 127.5 - 1


def unit(a):
    return np.clip(a, 0, 1)


def smooth(a):
    a = unit(a)
    return a*a*(3-2*a)


def ground_scan(name, metres, angle, offset, base, contrast):
    """Rotate each scan independently. Keep its stone colour and local contrast."""
    scan = np.asarray(Image.open(GROUND / (name+'_albedo.jpg')).convert('RGB'), dtype='f')
    mean = np.mean(scan, axis=(0, 1))
    sine, cosine = np.sin(angle), np.cos(angle)
    tile_h, tile_w = scan.shape[:2]
    result = np.empty((H, W, 3), dtype='f')
    for row in range(0, H, 64):
        xx, zz = x[row:row+64], z[row:row+64]
        px = np.mod((cosine*xx-sine*zz)/metres + offset, 1)*tile_w
        py = np.mod((sine*xx+cosine*zz)/metres - offset, 1)*tile_h
        ix, iy = px.astype('i')%tile_w, py.astype('i')%tile_h
        ax, ay = (px%1)[..., None], (py%1)[..., None]
        top = scan[iy, ix]*(1-ax) + scan[iy, (ix+1)%tile_w]*ax
        bottom = scan[(iy+1)%tile_h, ix]*(1-ax) + scan[(iy+1)%tile_h, (ix+1)%tile_w]*ax
        result[row:row+64] = base + ((top + (bottom-top)*ay) - mean)*contrast
    return result


def route_distance():
    distance = np.full_like(x, 1e3)
    for (ax, az), (bx, bz) in zip(ROUTE, ROUTE[1:]):
        dx, dz = bx-ax, bz-az
        along = unit(((x-ax)*dx + (z-az)*dz) / (dx*dx + dz*dz))
        distance = np.minimum(distance, np.hypot(x-ax-along*dx, z-az-along*dz))
    return distance


def blend(first, second, weight):
    return first + (second-first)*weight[..., None]


def draw_gravel(image, height, dist, width, alpha):
    draw = ImageDraw.Draw(image)
    relief = ImageDraw.Draw(height)
    # Pockets of spoil collect just outside the compacted strip.
    sites = np.argwhere((abs(dist-width)<.24) & (alpha>.48) & (z<77.85))
    for row, col in sites[rng.choice(len(sites), 52, replace=False)]:
        for _ in range(rng.integers(3, 12)):
            cx, cy = int(col+rng.normal(0,13)), int(row+rng.normal(0,10))
            if alpha[cy,cx]<.35:
                continue
            radius = rng.uniform(1.7,7)
            spread = rng.uniform(.55,.9)
            angle = rng.uniform(0,np.pi)
            dx,dy = np.cos(angle),np.sin(angle)
            corners = []
            for a in np.linspace(0,2*np.pi,6,endpoint=False):
                r = radius*rng.uniform(.72,1.23)
                u,v = r*np.cos(a),spread*r*np.sin(a)
                corners.append((round(cx+u*dx-v*dy),round(cy+u*dy+v*dx)))
            base = np.array([128,117,99])+rng.uniform(-18,24)
            draw.polygon([(px+1,py+1) for px,py in corners], fill=(73,63,53))
            draw.polygon(corners, fill=tuple(map(int,base)))
            draw.polygon([corners[0],corners[1],corners[2],(cx,cy)],
                         fill=tuple(map(int,base+12)))
            relief.polygon(corners, fill=116)
            relief.polygon([(round(.55*px+.45*cx), round(.55*py+.45*cy))
                            for px, py in corners], fill=255)


def draw_stems(image, shoulder, alpha):
    draw = ImageDraw.Draw(image)
    sites = np.argwhere((shoulder>.54) & (alpha>.26) & (alpha<.78) & (z<77.45) & (z>68.31))
    for row, col in sites[rng.choice(len(sites), 45, replace=False)]:
        # A tuft has a bundled root, a prevailing direction and broken fine tips.
        heading = rng.uniform(-np.pi, np.pi)
        for _ in range(rng.integers(3, 10)):
            direction = heading+rng.normal(0,.81)
            length = rng.uniform(3.5, 23)
            dx, dy = np.cos(direction)*length, np.sin(direction)*length
            foot = (col+rng.normal(0,1), row+rng.normal(0,1))
            middle = (foot[0]+dx*.56-dy*.1, foot[1]+dy*.48+dx*.09)
            tip = (foot[0]+dx, foot[1]+dy)
            tone = rng.uniform(-13, 10)
            draw.line([foot, middle, tip], fill=tuple(int(c+tone) for c in (151,131,94)), width=2)
            if length>14:
                draw.line([foot, middle], fill=tuple(int(c+tone) for c in (102,83,60)), width=2)


def save_texture(image, name):
    path = GROUND.parent / name
    # Editor importers can observe this directory as the bake runs.
    temporary = path.with_suffix('.baking~')
    image.save(temporary, format='PNG', compress_level=7)
    temporary.replace(path)


def bake(preview):
    dist = route_distance()
    broad, mid, breakup = field(9, 20), field(41, 77), field(146, 292)
    # Opposite shoulders erode independently. The compacted centre continues
    # under each landing, with occasional islands where the parent terrain shows.
    width = .56 + .21*broad + .13*mid
    width += .19*np.exp(-((z-77.6)/1.2)**2) + .14*np.exp(-((z-68.7)/.9)**2)
    shoulder = smooth((dist-width+.22)/.57)
    boundary = width + .52 + .24*field(15, 28) + .10*breakup
    alpha = smooth((boundary-dist)/(.60 + .24*broad))
    alpha *= .95 - .13*shoulder - .18*smooth(mid*.9+breakup*.65+.13)*shoulder
    alpha *= smooth(np.minimum.reduce([x-X_MIN, X_MAX-x, z-Z_MIN, Z_MAX-z])/.42)

    soil = ground_scan('dirt', 2.78, .41, .17, (91,77,63), .74)
    sand = ground_scan('gravelly_sand', 2.14, -.63, .13, (96,80,64), .81)
    rock = ground_scan('rocky_trail', 3.41, -.32, .53, (98,85,70), .89)
    grit = ground_scan('red_laterite_soil_stones', 2.65, 1.12, .89, (94,79,64), .81)
    earth = blend(soil, sand, .29 + .28*smooth(broad+.5))
    pockets = smooth(mid*.65 + broad*.46 + breakup*.18 + .36)
    earth = blend(earth, grit, .09 + .45*pockets)
    stone_cover = unit(.10 + .27*shoulder + pockets*.54 + mid*.15)
    earth = blend(earth, rock, stone_cover)
    earth += (broad*4 + mid*2.4)[..., None]
    colour = Image.fromarray(np.uint8(np.clip(earth, 0, 255)))
    gravel_height = Image.new('L', (W,H))
    draw_gravel(colour, gravel_height, dist, width, alpha)
    draw_stems(colour, shoulder, alpha)
    rgba = np.asarray(colour).copy()
    alpha_byte = np.uint8(255*alpha)
    rgba[alpha_byte==0] = (91, 78, 64)
    save_texture(Image.fromarray(np.dstack((rgba, alpha_byte))), 'CircuitServicePath.png')

    # Near-flat compacted soil, with a few millimetres of relief on loose stone.
    luma = Image.fromarray(np.uint8(np.clip(earth.mean(axis=2), 0, 255)))
    fine = np.asarray(luma.filter(ImageFilter.GaussianBlur(.8)), dtype='f')
    coarse = np.asarray(luma.filter(ImageFilter.GaussianBlur(3)), dtype='f')
    loose = np.asarray(gravel_height.filter(ImageFilter.GaussianBlur(1.25)), dtype='f')
    height = (.00027*(fine-coarse)*(.30+.70*stone_cover) + .000042*loose)
    row_slope, x_slope = np.gradient(height, 1/PPM, 1/PPM)
    # Image rows run south. The material's bitangent on level ground points north.
    normal = np.dstack((-x_slope, row_slope, np.ones_like(height)))
    normal /= np.linalg.norm(normal, axis=-1)[...,None]
    normal[alpha_byte==0] = (0, 0, 1)
    save_texture(Image.fromarray(np.uint8(np.rint(127.5*(1+normal)))), 'CircuitServicePathNormal.png')
    if preview:
        background = np.uint8(np.clip(ground_scan('burned_ground_01', 3.25, .19, .28,
                                     (93,85,72), .32), 0, 255))
        composite = Image.fromarray(background)
        composite.paste(colour, mask=Image.fromarray(alpha_byte))
        composite.resize((W//2,H//2), Image.Resampling.LANCZOS).save(preview)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--preview', type=Path)
    bake(parser.parse_args().preview)
