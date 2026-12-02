"""Bake the vent's gravity-mapped colour atlas and matching tangent-space normals.

Tile indices and orientation follow ProjectVentWeather in RoaCircuitEntranceVentArt.
The metal and aggregate scans are from the project's CC0 Majadroid and Poly Haven
collections. All erosion, runoff, contact masks and height fields are baked offline.
"""
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


OUT = Path(__file__).resolve().parents[1]
THIRD_PARTY = OUT.parents[2] / 'ThirdParty'
MAJADROID = THIRD_PARTY / 'OpenGameArt/MajadroidApocalypticBuildings/Textures'
RUST = Image.open(MAJADROID / 'Rust006_1K_Color.jpg').convert('L')
CONCRETE = Image.open(THIRD_PARTY / 'PolyHaven/ConcreteWall009/concrete_wall_009_diff_2k.jpg').convert('L')
N = 512
NORMAL_N = 256
v, u = np.mgrid[0:N, 0:N] / (N - 1)
edge = np.minimum.reduce([u, v, 1-u, 1-v])
atlas = Image.new('RGB', (4*N, 4*N), (48, 46, 40))
normals = Image.new('RGB', (4*NORMAL_N, 4*NORMAL_N), (128, 128, 255))


def unit(a):
    return np.clip(a, 0, 1)


def coated(rgb, variation):
    return np.asarray(rgb) + variation[..., None]


def mix(first, second, coverage):
    return first + (second-first)*unit(coverage)[..., None]


def noise(rng, cols, rows=None):
    raw = rng.integers(0, 256, (rows or cols, cols), dtype=np.uint8)
    return np.asarray(Image.fromarray(raw).resize((N, N), Image.Resampling.BICUBIC))/255 - .5


def scan(image, x, y, width, height=None):
    crop = image.crop((x, y, x+width, y+(height or width))).resize((N, N), Image.Resampling.LANCZOS)
    data = np.asarray(crop, dtype=float)
    return np.clip((data-data.mean()) / max(data.std(), 1), -3, 3)


def deposit(index, color, height):
    # Compute normals from the same pits and chips as the colour. Sample at the
    # normal atlas' own pitch before differentiating so distant mips stay stable.
    tile = Image.fromarray(np.uint8(np.clip(color, 0, 255)))
    atlas.paste(tile, (index%4*N, index//4*N))
    small = Image.fromarray(height.astype('float32')).resize((NORMAL_N, NORMAL_N), Image.Resampling.LANCZOS)
    dy, dx = np.gradient(np.asarray(small))
    inv_length = 1 / np.sqrt(1 + dx*dx + dy*dy)
    rgb = np.stack((-dx*inv_length, dy*inv_length, inv_length), axis=-1) * 127.5 + 127.5
    normals.paste(Image.fromarray(np.uint8(np.clip(rgb, 0, 255))), (index%4*NORMAL_N, index//4*NORMAL_N))


def abrasion(rng, strokes, long=False):
    # Paint scratches follow service access on the hatch and folding on the cap.
    mask = Image.new('L', (N, N))
    pen = ImageDraw.Draw(mask)
    for _ in range(strokes):
        x, y = rng.uniform(4, N-5, 2)
        length = rng.uniform(4, 21) if long else rng.uniform(1.2, 7)
        angle = rng.uniform(-2.8, 2.8)
        dx, dy = np.cos(angle)*length, np.sin(angle)*length
        pen.line([(x, y), (x+dx*.55, y+dy*.52), (x+dx, y+dy+1)],
                 fill=int(rng.integers(75, 225)), width=int(rng.choice([1, 1, 2])))
    return np.asarray(mask.filter(ImageFilter.GaussianBlur(.28)))/255


def enamel(index, seed, hatch=False):
    rng = np.random.default_rng(seed)
    iron = scan(RUST, seed%410, seed*7%460, 555)
    grain = noise(rng, 220)
    scale = noise(rng, 22)
    pits = unit((grain+.44*noise(rng, 83)-.34)*5)
    dry = unit((v-.84+scale*.04)*5)
    color = coated((68, 66, 51) if hatch else (69, 68, 53), iron*3.9 + grain*8 + scale*9 - dry*7)
    # Weather breaks paint at the exposed folded edges, contact points and lower skirt.
    edge_wear = np.exp(-np.maximum(0, edge-.009)*52)
    highwear = edge_wear*.76 + dry*.12
    if hatch:
        latch = np.exp(-((u-.91)/.09)**2 - ((v-.49)/.115)**2)
        hinges = np.exp(-((u-.035)/.085)**2) * (np.exp(-((v-.19)/.07)**2) + np.exp(-((v-.815)/.07)**2))
        highwear += latch*.45 + hinges*.47
    lift = unit((iron*.15+scale*.8+grain*.74+highwear-.59)*4)
    chips = unit((lift-.35)*1.7)
    color = mix(color, coated(np.array([109, 71, 43]), iron*6), lift)
    color = mix(color, coated(np.array([56, 41, 31]), grain*13), chips*.66)
    color = mix(color, coated(np.array([151, 132, 103]), grain*12), unit((grain+.28*iron-.31)*3)*edge_wear*.8)
    marks = abrasion(rng, 85 if hatch else 48, long=hatch)
    color = mix(color, coated(np.array([145, 121, 88]), grain*7), marks*(.4+highwear*.55))
    # Chalk sticks below the louvre sill. Runs thin out and break across rough paint.
    if not hatch:
        color *= (1 - .34*np.exp(-v*33))[..., None]
        for _ in range(58):
            x = rng.uniform(.015, .985)
            width = rng.uniform(.0015, .008)
            length = rng.uniform(.04, .37)
            trail = unit(1-np.abs(u-x-.0016*np.sin(27*v+x*110))/width) * unit(1-v/length)**.64
            color += (trail*(.44+.55*unit(grain*2+.6)))[..., None]*rng.choice([27., 54., -19.])
    deposit(index, color, .21*iron+grain*.54-pits*.43-chips*1.5-marks*.74)


def cap():
    rng = np.random.default_rng(8782)
    ore = scan(RUST, 6, 7, 1002)
    coarse = noise(rng, 14)
    fleck = noise(rng, 148)
    mid = noise(rng, 52)
    # XZ projection of the folded cap: shoulder 0.741 m, eaves 0.815 m.
    rim = np.exp(-np.abs(edge-.011)*62)
    fold = np.exp(-np.abs(edge-.052)*120)
    ridge = np.exp(-np.abs(np.abs(u-.5)-np.abs(v-.5))*145)
    wear_bias = np.maximum.reduce([rim*.91, fold*.64, ridge*.51])
    # Most of the sheet retains dark brown oxide. The brightest corrosion
    # grows in islands along formed seams instead of covering every face.
    crust = unit((ore*.17+coarse*.8+mid*.50+fleck*.32+wear_bias*.40-.18)*1.9)
    color = coated((77, 56, 45), 3.2*ore+4*coarse+3.8*fleck)
    color = mix(color, coated(np.array([115, 76, 49]), 3*ore+5*fleck), crust*.81)
    fracture = mid*.78 + fleck*.66 + ore*.09
    worn = unit((wear_bias+fracture-.68)*4)
    fresh = unit((wear_bias+fracture-.94)*4)
    color = mix(color, coated(np.array([148, 112, 77]), fleck*17), worn)
    color = mix(color, coated(np.array([179, 153, 118]), fleck*18), fresh*.88)
    scores = abrasion(rng, 290, long=True)
    color = mix(color, coated(np.array([151, 114, 81]), fleck*9), scores*(.31+wear_bias*.45))
    # The oxide absorbs more light than the exposed steel at the folded edge.
    color *= (.80 + .16*fresh)[..., None]
    deposit(13, color, crust*.58 + fleck*.18 - worn*.93 - scores*.46)


def louvres():
    rng = np.random.default_rng(4864)
    steel = scan(RUST, 46, 349, 896, 163)
    grain = noise(rng, 211, 61)
    mottling = noise(rng, 48, 9)
    dust = unit((mottling+steel*.15+grain*.33+.12)*1.25)
    plate = coated((72, 65, 54), steel*1.3+grain*2)
    plate = mix(plate, coated(np.array([88, 79, 64]), grain*2), dust*.28)
    # The 0.600 m core hides the blade between its 0.548 m root and the core face.
    # Bake the falloff over the exposed steel, from the throat out to the 0.684 m lip.
    exposed = unit((.548 + v*(.684-.548) - .600) / (.684-.600))
    shade = (.26 + .56*exposed*(2-exposed)) * (1 - .10*np.exp(-np.minimum(u, 1-u)*28))
    wear = np.exp(-np.maximum(0, 1-v-.012)*52)
    plate = mix(plate, coated(np.array([103, 94, 77]), grain*2), wear*.68)
    relief = steel*.28 + grain*.35 - dust*.48
    deposit(9, plate*shade[..., None], relief*.13)
    deposit(7, coated((30, 28, 25), steel*2+grain*3)*(.58+.42*v)[..., None], relief*.5)
    deposit(12, coated((72, 64, 51), steel*1.4+grain*2), relief*.16)
    deposit(8, coated((21, 20, 18), steel*1.2), relief*.15)
    deposit(4, coated((55, 50, 42), steel*4.2+grain*6), relief*.75)
    deposit(6, coated((88, 66, 47), steel*8+grain*10), relief)


def plinth():
    rng = np.random.default_rng(3602)
    aggregate = scan(CONCRETE, 45, 47, 1320)
    grit = noise(rng, 238)
    spall = unit((grit*.68+noise(rng, 56)*.8+aggregate*.17-.52)*3)
    soil = noise(rng, 17)
    cement = coated((102, 96, 83), aggregate*10 + grit*16 - spall*15 + soil*14)
    # Signed square distance to the actual 1.397 m steel flange on its 1.75 m plinth.
    dist = np.maximum(np.abs(u-.5), np.abs(v-.5))*1.75 - 1.397/2
    contact = .53*np.exp(-np.maximum(0, dist)/.050)
    deposit(1, cement*(1-contact)[..., None], aggregate*.48 + grit*.83 - spall*1.25)
    # The face projects independently. Ground damp and fractured upper corners
    # read from the gameplay camera without a second transparent decal.
    aggregate = scan(CONCRETE, 357, 840, 1210, 186)
    grain = noise(rng, 248, 51)
    upper = np.exp(-v*6)
    erosion = unit((noise(rng, 42, 12)*.75+grain*.55+upper*.54-.48)*3)
    damp = unit((v-.52+noise(rng, 22, 8)*.21)*2.1)
    face = coated((105, 97, 82), aggregate*11+grain*9+soil*4 - damp*20 - erosion*15)
    deposit(2, face, aggregate*.53 + grain*.45 - erosion*1.7)


for tile, seed in [(5, 109), (10, 923), (11, 517), (15, 368)]:
    enamel(tile, seed)
enamel(0, 715, hatch=True)
cap()
louvres()
plinth()
atlas.save(OUT/'VentSurfaces.jpg', quality=94, subsampling=0)
normals.save(OUT/'VentNormal.jpg', quality=94, subsampling=0)
