"""Bake the doorway's compact surface atlas from the project's licensed scan sources."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageOps
import numpy as np

out = Path(__file__).resolve().parents[1]
assets = out.parents[2]
sources = assets / "ThirdParty"
wall_path = sources / "PolyHaven/ConcreteWall009/concrete_wall_009_diff_2k.jpg"
deck_path = sources / "OpenGameArt/MajadroidApocalypticBuildings/Textures/Concrete031_1K_Color.jpg"
rust_path = sources / "OpenGameArt/MajadroidApocalypticBuildings/Textures/Rust006_1K_Color.jpg"
n = 512
rng = np.random.default_rng(641309)
yy, xx = np.mgrid[0:n, 0:n] / (n - 1)


def mono(path):
    im = Image.open(path).convert("L").resize((n,n), Image.Resampling.LANCZOS)
    a = np.asarray(im).astype(float)
    return np.clip((a - np.mean(a)) / max(1, np.std(a)), -3, 3)


def noise(samples):
    raw = rng.integers(0, 255, (samples, samples), dtype=np.uint8)
    return np.asarray(Image.fromarray(raw).resize((n,n),Image.Resampling.BICUBIC)) / 255 - .5


concrete, deck, rust = map(mono, (wall_path,deck_path,rust_path))
scale, chips, dirt = noise(7), noise(64), noise(28)
fine = rng.normal(0,.6,(n,n))
moist = np.clip((yy - .84 - scale*.08) * 6, 0, 1)
vertical = noise(35)
vertical = np.asarray(Image.fromarray(np.uint8((vertical+.5)*255)).resize((512,93)).resize((512,1600),Image.Resampling.BICUBIC))[230:742,:] / 255 -.5


def surface(color, grain):
    return np.clip(np.array(color) + grain[:,:,None], 0,255)


def mix(a,b,t):
    f=np.clip(t,0,1)[:,:,None]
    return a*(1-f)+b*f


def wall(warm=False,inner=False):
    stain=scale*18 + vertical*13 - moist*14
    exposed=surface((153,145,125) if not inner else (156,163,152), concrete*12+stain)
    paint=surface((89,96,77) if not inner else (100,110,99),concrete*7+stain*.85)
    # Flaking limewash along the irregular edge and water-damaged foot.
    edge=.62+vertical*.015
    flakes=concrete*.18 + chips + dirt*.55 + moist*.35
    coverage=np.clip((yy-edge)*n,0,1)*(1-np.clip((flakes-.72)*8,0,1))
    c=mix(exposed,paint,coverage)
    if warm:
        light=np.exp(-((xx-.63)/.27)**2-((yy-.34)/.115)**2)
        c+=light[:,:,None]*np.array([52,25,3])
    return c


def metal(base, patina):
    raw=rust*5.5+vertical*9+dirt*8+fine
    m=surface(base,raw)
    wear=np.clip((rust*.27+chips*.65+scale*.36-.52)*2,0,1)*patina
    return mix(m,surface((109,74,47),rust*8+concrete*3),wear)


def plate():
    w,h=1000,226
    alpha=Image.new("L",(w,h)); d=ImageDraw.Draw(alpha)
    # Original block-letter enamel sign. Use polygons so its bake needs no fonts.
    def rect(x,y,a,b): d.rectangle((x,y,a,b),fill=255)
    x,y=116,43; high=134; st=26
    rect(x,y,x+st,y+high);rect(x+100,y,x+100+st,y+high);rect(x,y+high-st,x+139,y+high);rect(x+116,y+high-st,x+139,y+high+22)
    x=318
    rect(x,y,x+st,y+high);rect(x,y,x+116,y+st);rect(x,y+55,x+99,y+78);rect(x,y+high-st,x+116,y+high)
    x=495
    rect(x,y,x+st,y+high);rect(x+96,y,x+122,y+high);rect(x,y,x+122,y+st)
    x=688
    rect(x,y,x+st,y+high);d.rounded_rectangle((x+9,y+53,x+139,y+high),radius=29,fill=255)
    d.rounded_rectangle((x+st,y+78,x+111,y+high-st),radius=9,fill=0)
    d.rounded_rectangle((9,8,w-10,h-9),radius=6,outline=113,width=3)
    mask=np.asarray(alpha.resize((n,n),Image.Resampling.LANCZOS))/255
    worn=np.clip((concrete*.13+chips*.75-.56)*2.8,0,.88)
    ink=surface((231,222,188),concrete*3.2+scale*5)
    return mix(metal((49,66,51),.42),ink,mask*(1-worn))


panels=[wall(), surface((149,140,120),concrete*13+scale*16+vertical*8),
        surface((122,117,101),deck*13+dirt*11),surface((94,88,70),deck*12+concrete*6),
        metal((61,64,58),.74),metal((85,89,73),.8),metal((100,74,53),.85),
        surface((43,44,40),fine+vertical*5+concrete*1.4),metal((32,35,32),.25),
        metal((165,163,143),.35),plate(),wall(inner=True),
        metal((58,55,48),.82),metal((136,118,80),.45),wall(warm=True),
        surface((35,41,38),concrete*3+dirt*5)]
atlas=Image.new("RGB",(n*4,n*4))
bump=Image.new("RGB",atlas.size)
for i,panel in enumerate(panels):
    tile=np.uint8(np.clip(panel,0,255))
    atlas.paste(Image.fromarray(tile),((i%4)*n,(i//4)*n))
    height=(concrete if i in (0,1,11,14) else deck if i in (2,3) else rust)*(.135 if i in (0,1,2,3,11,14) else .035)
    gy,gx=np.gradient(height); nz=1/np.sqrt(1+gx*gx+gy*gy)
    normal=np.stack((-gx*nz,gy*nz,nz),axis=-1)*127.5+127.5
    bump.paste(Image.fromarray(np.uint8(np.clip(normal,0,255))),((i%4)*n,(i//4)*n))
atlas.save(out/"EntranceSurfaces.jpg",quality=91,subsampling=0)
bump.save(out/"EntranceNormal.jpg",quality=91,subsampling=0)
