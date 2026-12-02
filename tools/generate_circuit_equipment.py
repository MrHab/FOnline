"""Bake the three authored electrical test hall props for the underground Circuit.

Run with Python 3, Pillow and NumPy. Engine units are metres, +Y up, instrument
fronts face -Z. All output is native Unity mesh/prefab data and two shared maps.
"""
import io
import math
from pathlib import Path
import random
import re
import runpy
import uuid

import numpy as np
from PIL import Image, ImageDraw

TOOLS = Path(__file__).resolve().parent
ART = TOOLS.parent / "unity-client/Assets/Art/Kromka"
OUT = ART / "CircuitLab"
CISTERN = ART / "WaterCistern"
LIB = runpy.run_path(str(TOOLS / "bake-shelter-yard-furniture.py"))
Model = LIB["Model"]
FINISH = LIB["FINISH"]
# Reuse the established four-by-four tile coordinates in the native mesh writer.
(OLIVE, LIGHT, DARK, IRON, EDGE, RUST, CERAMIC, COPPER,
 GAUGE_A, GAUGE_V, CHART, PLATE, LOUVER, RUBBER, STRIPE, BRASS) = LIB["PALETTE"]
TILES = [
    (77,83,62),(134,134,112),(51,60,51),(64,63,57),
    (110,105,88),(112,76,53),(187,179,153),(148,92,57),
    (201,190,157),(192,183,155),(196,178,145),(73,78,69),
    (65,70,57),(49,45,43),(150,126,77),(148,129,82)
]
HEADER = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n"


def guid(name):
    return uuid.uuid5(uuid.NAMESPACE_URL, "realm-of-ashes/art/circuit-lab/" + name).hex


def write(path, data):
    if isinstance(data, str):
        data = data.encode()
    if not path.exists() or path.read_bytes() != data:
        path.write_bytes(data)


def metadata(name, template, replacements=(), directory=OUT):
    text = re.sub(r"(?m)^guid: \w+", "guid: " + guid(name), template.read_text())
    for old, new in replacements:
        text = text.replace(old, new)
    target = OUT.with_suffix(".meta") if name == "CircuitLab" else directory/(name+".meta")
    write(target, text)


def instrument_art(tile, i):
    d = ImageDraw.Draw(tile)
    ink=(52,48,40)
    if i in (8,9):
        # Scale fan and needle sit behind a rim modelled in relief.
        cx,cy=128,164
        for tick in range(31):
            angle=math.radians(212+tick*3.9)
            major=tick%5==0
            def point(radius):
                return (cx+radius*math.cos(angle),cy+radius*math.sin(angle))
            d.line([point(74 if major else 82),point(91)],fill=ink,width=3 if major else 2)
            if major:
                d.text(point(59),str(tick*(10 if i==9 else 1)),anchor="mm",font_size=14,fill=ink)
        d.arc((cx-94,cy-94,cx+94,cy+94),212,329,fill=ink,width=2)
        angle=math.radians(250 if i==8 else 283)
        d.line([(cx,cy),(cx+85*math.cos(angle),cy+85*math.sin(angle))],(121,52,39),3)
        d.ellipse((cx-5,cy-5,cx+5,cy+5),fill=ink)
        d.text((128,186),"A" if i==8 else "V",anchor="mm",font_size=26,fill=ink)
        if i==8:
            # Small glass lens in the otherwise unused corner outside the gauge paper.
            for radius in range(17,0,-1):
                t=1-radius/17
                d.ellipse((28-radius,28-radius,28+radius,28+radius),
                          fill=(int(27+t*76),int(48+t*85),int(51+t*99)))
            d.ellipse((20,18,26,22),fill=(192,211,207))
    elif i==10:
        for n in range(0,256,8):
            tone=(159,116,99) if n%40==0 else (183,149,127)
            d.line((n,0,n,255),tone); d.line((0,n,255,n),tone)
        points=[]
        for x in range(256):
            beat=x%64
            pulse=55*math.exp(-((beat-29)/3.8)**2)-20*math.exp(-((beat-35)/3.2)**2)
            points.append((x,135+8*math.sin(x*.11)+3*math.sin(x*.7)-pulse))
        d.line(points, (71,64,58),3)
        d.text((18,32),"R-03    10 mm / s",font_size=16,fill=ink)
    elif i==11:
        d.rounded_rectangle((14,32,242,224),radius=7,outline=(169,159,129),width=4)
        for x in (27,229):
            for y in (46,211):
                d.ellipse((x-4,y-4,x+4,y+4),fill=(154,148,127))
        d.text((128,103),"NK / 03",anchor="mm",font_size=44,fill=(207,198,166))
        d.line((39,131,217,131),fill=(173,163,134),width=2)
        d.text((128,165),"600 V   50 Hz",anchor="mm",font_size=25,fill=(199,191,166))
    elif i==12:
        for y in range(16,250,17):
            d.rounded_rectangle((20,y,236,y+8),radius=3,fill=(40,44,38))
            d.line((24,y+9,232,y+9),fill=(99,99,77),width=2)
    elif i==14:
        for x in range(-256,520,66):
            d.polygon([(x,0),(x+30,0),(x-102,256),(x-132,256)],fill=(58,57,49))


def make_maps():
    size=256
    atlas=Image.new("RGB",(1024,1024))
    gloss=Image.new("RGBA",atlas.size)
    rng=np.random.default_rng(73239)
    rng_draw=random.Random(171)
    for i,color in enumerate(TILES):
        coarse=Image.fromarray(rng.integers(20,230,(14,14),dtype=np.uint8)).resize(
            (size,size), Image.Resampling.BICUBIC)
        bands=Image.fromarray(rng.integers(10,245,(3,54),dtype=np.uint8)).resize(
            (size,size),Image.Resampling.BICUBIC)
        noise=(np.asarray(coarse).astype(float)-127)*.13+(np.asarray(bands).astype(float)-127)*.06
        noise+=rng.normal(0,3,(size,size))
        texture=np.array(color)[None,None,:]+noise[:,:,None]
        tile=Image.fromarray(np.clip(texture,0,255).astype(np.uint8))
        d=ImageDraw.Draw(tile)
        if i in (0,1,2,3,4,5,7,13,14,15):
            for j in range(85):
                x=rng_draw.randrange(10,246)
                y=rng_draw.choice([rng_draw.randrange(9,21),rng_draw.randrange(235,247),
                    rng_draw.randrange(10,245)])
                width=rng_draw.randrange(2,8)
                d.line((x,y,x+width,y+rng_draw.randrange(-1,3)),fill=(95,77,56),width=1)
        instrument_art(tile,i)
        pos=((i%4)*size,(i//4)*size)
        atlas.paste(tile,pos)
        metallic=[22,19,23,103,158,45,0,148,2,2,0,58,26,1,12,153][i]
        smooth=[79,77,69,79,114,54,168,122,116,116,41,85,73,48,63,124][i]
        gloss.paste((metallic,0,0,smooth),(*pos,pos[0]+size,pos[1]+size))
    source=ART/"Frontend/CourtyardPaving.png.meta"
    for name,img in [("CircuitEquipmentAlbedo.png",atlas),("CircuitEquipmentSurface.png",gloss)]:
        buf=io.BytesIO(); img.save(buf,format="PNG",optimize=True)
        write(OUT/name,buf.getvalue())
        settings=[("maxTextureSize: 2048","maxTextureSize: 1024")]
        if img.mode=="RGBA":
            settings.append(("sRGBTexture: 1","sRGBTexture: 0"))
        metadata(name,source,settings)


def quad(m,x,y,z,w,h,tile):
    m.face([(x-w/2,y-h/2,z),(x-w/2,y+h/2,z),(x+w/2,y+h/2,z),(x+w/2,y-h/2,z)],
           (0,0,-1),tile,[(0,1),(0,0),(1,0),(1,1)])


def disc(m,x,y,z,r,depth,tile,sides=12):
    m.tube((x,y,z),(x,y,z-depth),r,tile,sides)


def silhouette(m, x, z, profile, tile, sides=14):
    """Turn the full shed/coil profile in one run, omitting hidden internal caps."""
    for (y,r),(yn,rn) in zip(profile,profile[1:]):
        m.tube((x,y,z),(x,yn,z),r,tile,sides,r2=rn,cap=False)
    y,r=profile[-1]
    m.post(x,z,y-.003,y,r,tile,sides)


def load_bank():
    m=Model()
    m.board(0,0,0,8.4,.19,3.0,IRON,.038)
    for z in (-1.26,1.26):
        m.board(0,.18,z,8.17,.24,.24,RUST,.025)
        m.board(0,.40,z,8.22,.055,.34,EDGE)
    # Front and rear longitudinal steel channels with exposed lower flange.
    for z in (-1.13,.99):
        m.board(0,2.10,z,8.12,.22,.14,RUST)
        for y in (2.08,2.30):
            m.board(0,y,z,8.19,.045,.32,IRON)
    for x in (-3.83,3.83):
        for z in (-1.15,1.15):
            m.board(x,.39,z,.20,1.73,.17,RUST,.016)
            m.board(x,.45,z,.31,.12,.31,EDGE)
        m.board(x,2.12,0,.24,.19,2.48,RUST)
    for x in (-1.25,1.25):
        m.board(x,.40,-1.13,.135,1.72,.14,IRON,.009)
        m.board(x-.055,.40,-1.13,.065,1.72,.22,RUST,.006)
    for x in (-3.83,-1.25,1.25,3.83):
        for y in (.46,1.96):
            m.board(x,y,-1.18,.28,.19,.075,EDGE)
            for dx in (-.084,.084):
                disc(m,x+dx,y+.09,-1.22,.033,.02,IRON,6)
    # Three independent bobbins have shadow gaps between the wound copper bands.
    for x in (-2.50,0,2.50):
        z=-.12
        m.board(x,.39,z,1.90,.18,1.89,IRON,.035)
        m.post(x,z,.56,.67,.91,DARK,16)
        m.post(x,z,.67,2.16,.66,IRON,16)
        profile=[(.675,.67)]
        for i in range(10):
            y=.68+i*.132
            profile += [(y,.72),(y+.019,.816),(y+.085,.816),(y+.116,.72)]
        profile += [(2.03,.69)]
        silhouette(m,x,z,profile,COPPER,16)
        m.post(x,z,2.035,2.16,.91,IRON,16)
        for dx in (-.82,.82):
            m.post(x+dx,z-.43,.53,2.19,.048,BRASS,8)
            m.post(x+dx,z-.43,2.16,2.22,.078,IRON,6)
        m.board(x,2.17,z,1.87,.17,1.53,RUST,.018)
        quad(m,x,.285,-1.384,1.20,.19,LOUVER)
    m.board(0,2.34,.10,7.80,.14,1.55,DARK,.036)
    # Parallel copper bus runs stand on ivory flared porcelain heads at the rear.
    for z in (.43,.85):
        for x in (-3.42,0,3.42):
            m.post(x,z,2.47,2.72,.12,CERAMIC)
        m.board(0,2.71,z,7.06,.09,.14,COPPER)
    for x in (-2.89,-.55,.55,2.89):
        z=-.35
        m.post(x,z,2.47,2.58,.29,IRON,12)
        profile=[(2.57,.171)]
        for k in range(4):
            y=2.59+k*.152
            profile += [(y,.166),(y+.03,.264),(y+.062,.27),(y+.122,.157)]
        profile += [(3.21,.131)]
        silhouette(m,x,z,profile,CERAMIC,14)
        m.post(x,z,3.2,3.32,.144,BRASS,12)
        m.tube((x,3.32,z),(x,3.57,z),.069,COPPER,10)
    # Spark gap is a genuine open break between two busbar segments.
    for s in (-1,1):
        m.board(s*1.64,3.49,-.35,2.75,.095,.15,COPPER,.009)
        m.tube((s*.31,3.54,-.35),(s*.22,3.54,-.35),.091,BRASS,10)
    # Local warning lamp and porcelain feed-throughs on the front fascia.
    m.board(0,2.111,-1.235,.64,.24,.086,IRON)
    disc(m,0,2.245,-1.28,.098,.04,BRASS)
    return m


def gauge(m,x,y,z,r,tile):
    m.board(x,y-r*1.03,z+.012,r*2.14,r*2.1,.043,DARK)
    disc(m,x,y,z,r,.046,IRON,16)
    disc(m,x,y,z-.046,r*.90,.012,EDGE,16)
    # Circular bezel masks the square paper outside the trimmed face polygon.
    p=[]; uv=[]
    for i in range(20):
        a=2*math.pi*i/20
        c,s=math.cos(a),math.sin(a)
        p.append((x+r*.79*c,y+r*.79*s,z-.059))
        uv.append((.5+.499*c,.5-.499*s))
    m.face(p,(0,0,-1),tile,uv)


def panel(second):
    m=Model()
    m.board(0,0,.035,4.50,.15,.97,IRON,.018)
    m.board(0,.15,.035,4.45,2.24,.90,DARK,.025)
    m.board(0,2.39,.020,4.50,.11,.96,OLIVE,.016)
    for j,x in enumerate((-1.46,0,1.46)):
        door=LIGHT if second and j==1 else OLIVE
        m.board(x,.18,-.395,1.422,2.175,.085,door,.011)
        for h in (.43,1.71):
            m.board(x-.64,h,-.457,.047,.18,.032,IRON)
            m.post(x-.64,-.473,h+.02,h+.16,.031,EDGE,8)
        m.board(x+.57,1.01,-.46,.053,.19,.035,DARK)
        m.board(x+.57,1.065,-.488,.049,.11,.042,EDGE)
        quad(m,x,.51,-.439,1.04,.32,LOUVER)
        if second and j==1:
            m.board(x,1.45,-.454,.85,.63,.052,IRON)
            quad(m,x,1.765,-.483,.75,.50,CHART)
            m.tube((x-.36,1.52,-.49),(x+.36,1.52,-.49),.027,CERAMIC,8)
            m.tube((x-.36,2.012,-.49),(x+.36,2.012,-.49),.027,CERAMIC,8)
        elif (second and j==2) or (not second and j==1):
            for dx in (-.27,.27):
                gauge(m,x+dx,1.88,-.441,.211,GAUGE_A if dx<0 else GAUGE_V)
        else:
            gauge(m,x,1.83,-.441,.298,GAUGE_V if j==0 else GAUGE_A)
        quad(m,x,2.22,-.439,.49,.145,PLATE)
        for k,dx in enumerate((-.32,0,.32)):
            disc(m,x+dx,1.25,-.441,.076,.028,EDGE)
            if j!=1:
                disc(m,x+dx,1.25,-.47,.047,.025,BRASS if (k+j)%3==0 else RUBBER)
            else:
                # Keep unlit coloured glass visible when the live overlay is hidden.
                disc(m,x+dx,1.25,-.47,.047,.010,DARK)
        for dx in (-.21,.21):
            disc(m,x+dx,.92,-.44,.081,.049,RUBBER)
            m.board(x+dx,.867,-.503,.032,.107,.030,BRASS)
    return m


def make_mesh(name, m):
    raw=b"".join(m.vertices)
    v=np.frombuffer(raw,"<f4").reshape(-1,8)
    idx=np.asarray(m.indices,dtype="<u2")
    lo,hi=v[:,:3].min(axis=0),v[:,:3].max(axis=0)
    assert len(v)<65536 and len(idx)%3==0 and idx.max()<len(v)
    tri=v[idx.reshape(-1,3)]
    cross=np.cross(tri[:,1,:3]-tri[:,0,:3],tri[:,2,:3]-tri[:,0,:3])
    assert np.all(np.sum(cross*tri[:,0,3:6],axis=1)>0)
    assert np.all(np.isfinite(v)) and np.all((v[:,6:]>=0)&(v[:,6:]<=1))
    text=(CISTERN/"CisternUnitCube.asset").read_text()
    text=text.replace("CisternUnitCube",name).replace("m_IsReadable: 1","m_IsReadable: 0")
    text=text.replace("m_KeepVertices: 1","m_KeepVertices: 0").replace("m_KeepIndices: 1","m_KeepIndices: 0")
    # Native channel slots follow UnityEngine.Rendering.VertexAttribute.
    # URP Lit samples the albedo/metallic atlas through TEXCOORD0 (slot 4).
    text=FINISH["set_channels"](text,{0:(0,0,3),1:(12,0,3),4:(24,0,2)})
    for key,value in [("indexCount",len(idx)),("vertexCount",len(v)),("m_VertexCount",len(v)),
                      ("m_IndexBuffer",idx.tobytes().hex()),("m_DataSize",len(raw)),("_typelessdata",raw.hex())]:
        text=FINISH["replace_field"](text,key,value)
    # A single authored LOD. In Unity 6 some native mesh templates explicitly
    # repeat its index count, and some leave it zero for the full submesh.
    text=re.sub(r"m_IndexCount: [1-9]\d*",f"m_IndexCount: {len(idx)}",text)
    for key,vec in [("m_Center",(lo+hi)/2),("m_Extent",(hi-lo)/2)]:
        text=re.sub(key+r": \{[^}]+\}",key+": "+vector(vec),text)
    write(OUT/(name+".asset"),text)
    metadata(name+".asset",CISTERN/"CisternUnitCube.asset.meta")
    print(f"{name}: {len(idx)//3} triangles; {lo.round(3)} to {hi.round(3)}")


def vector(values):
    return "{"+", ".join(f"{axis}: {v:.8g}" for axis,v in zip("xyz",values))+"}"


def material(name,lamp=False):
    source=CISTERN/"PaintedWaterSteel.mat"
    text=source.read_text().replace("m_Name: PaintedWaterSteel","m_Name: "+name)
    text=re.sub(r"(_BaseColor|_Color): \{[^}]+\}",r"\1: {r: 1, g: 1, b: 1, a: 1}",text)
    if lamp:
        text=text.replace("m_ValidKeywords: []","m_ValidKeywords:\n  - _EMISSION")
        text=text.replace("m_LightmapFlags: 4","m_LightmapFlags: 2")
        text=text.replace("_EmissionColor: {r: 0, g: 0, b: 0, a: 1}",
                          "_EmissionColor: {r: 0.9, g: 0.26, b: 0.055, a: 1}")
        text=text.replace("_BaseColor: {r: 1, g: 1, b: 1, a: 1}",
                          "_BaseColor: {r: 0.48, g: 0.11, b: 0.02, a: 1}")
    else:
        text=text.replace("m_ValidKeywords: []","m_ValidKeywords:\n  - _METALLICSPECGLOSSMAP")
        text=re.sub(r"_Smoothness: [\d.]+","_Smoothness: 0.9",text)
        for field,texture in [("_BaseMap","CircuitEquipmentAlbedo.png"),
                              ("_MainTex","CircuitEquipmentAlbedo.png"),
                              ("_MetallicGlossMap","CircuitEquipmentSurface.png")]:
            text=text.replace(field+":\n        m_Texture: {fileID: 0}",
                              field+":\n        m_Texture: {fileID: 2800000, guid: "+guid(texture)+", type: 3}")
    write(OUT/(name+".mat"),text)
    metadata(name+".mat",source.with_suffix(".mat.meta"))


def prefab(name, parts, directory=OUT, housing=None):
    source=ART.parents[1]/"Resources/Kromka/SmallWaterCistern.prefab"
    documents=re.split(r"(?m)^--- !u!",source.read_text())[1:]
    def template(class_id):
        return next(d[d.index("\n")+1:] for d in documents if d.startswith(str(class_id)+" &"))
    go,tr,mf,mr=[template(k) for k in (1,4,33,23)]
    nodes=[(name,(0,0,0),None,None),*parts]
    chunks=[HEADER]
    for i,(label,position,mesh,mat) in enumerate(nodes):
        ident=1000+i*10
        components=[ident+1]+([ident+2,ident+3] if mesh else [])
        if i==0 and housing:
            components.append(ident+4)
        obj=re.sub(r"(?s)  m_Component:\n.*?(?=  m_Layer:)",
                   "  m_Component:\n"+"".join("  - component: {fileID: "+str(n)+"}\n" for n in components),go)
        obj=re.sub(r"m_Name: [^\n]+","m_Name: "+label,obj)
        chunks.append(f"--- !u!1 &{ident}\n"+obj)
        transform=re.sub(r"m_GameObject: \{fileID: \d+\}",f"m_GameObject: {{fileID: {ident}}}",tr)
        transform=re.sub(r"m_Father: \{fileID: \d+\}","m_Father: {fileID: "+str(1001 if i else 0)+"}",transform)
        transform=re.sub(r"m_LocalPosition: \{[^}]+\}","m_LocalPosition: "+vector(position),transform)
        if i==0:
            transform=transform.replace("  m_Children: []","  m_Children:\n"+"\n".join(
                "  - {fileID: "+str(1001+n*10)+"}" for n in range(1,len(nodes))))
        chunks.append(f"--- !u!4 &{ident+1}\n"+transform)
        if i==0 and housing:
            size,center=housing
            chunks.append(f"""--- !u!65 &{ident+4}
BoxCollider:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: {ident}}}
  m_Material: {{fileID: 0}}
  m_IncludeLayers:
    serializedVersion: 2
    m_Bits: 0
  m_ExcludeLayers:
    serializedVersion: 2
    m_Bits: 0
  m_LayerOverridePriority: 0
  m_IsTrigger: 0
  m_ProvidesContacts: 0
  m_Enabled: 1
  serializedVersion: 3
  m_Size: {vector(size)}
  m_Center: {vector(center)}
""")
        if mesh:
            for k,template_text,asset,file_id in [(33,mf,mesh,ident+2),(23,mr,mat,ident+3)]:
                component=re.sub(r"m_GameObject: \{fileID: \d+\}",f"m_GameObject: {{fileID: {ident}}}",template_text)
                component=re.sub(r"guid: [0-9a-f]{32}","guid: "+guid(asset),component)
                if mat=="CircuitPilotGlass.mat":
                    component=component.replace("m_CastShadows: 1","m_CastShadows: 0")
                chunks.append(f"--- !u!{k} &{file_id}\n"+component)
    write(directory/(name+".prefab"),"".join(chunks))
    metadata(name+".prefab",source.with_suffix(".prefab.meta"),directory=directory)


def guard_housing(m, rings, tile):
    """Fold a steel housing through several octagonal pressings."""
    loops=[]
    for y,w,d,z,c in rings:
        a,b=w/2,d/2
        loops.append(np.asarray([(x,y,z+zz) for x,zz in [
            (-a+c,-b),(a-c,-b),(a,-b+c),(a,b-c),(a-c,b),(-a+c,b),(-a,b-c),(-a,-b+c)]]))
    for lower,upper in zip(loops,loops[1:]):
        for i in range(8):
            k=(i+1)%8
            v=(lower[i]+lower[k])/2-lower.mean(axis=0)
            m.face([lower[i],lower[k],upper[k],upper[i]],v,tile)
    m.face(loops[0],(0,-1,0),tile)
    m.face(loops[-1],(0,1,0),tile)


def lab_guard():
    body=Model();head=Model()
    # Individual rollers under polygonal wrap-around tracks. The steel
    # mudguards hide the upper track run, leaving the working edge visible.
    for sign in (-1,1):
        x=sign*.415
        loop=[(-.48,.012),(.47,.012),(.60,.12),(.60,.27),(.48,.365),(-.48,.365),(-.615,.252),(-.615,.13)]
        outer=[(x+sign*.11,y,z) for z,y in loop]
        inner=[(x-sign*.11,y,z) for z,y in loop]
        body.face(outer,(sign,0,0),RUBBER)
        body.face(inner,(-sign,0,0),RUBBER)
        for i in range(8):
            k=(i+1)%8
            p=(np.array(outer[i])+outer[k])/2-(x,.19,0)
            p[0]=0
            body.face([outer[i],outer[k],inner[k],inner[i]],p,RUBBER)
        for z in (-.42,-.14,.14,.42):
            body.tube((x+sign*.109,.177,z),(x+sign*.122,.177,z),.135,IRON,12)
            body.tube((x+sign*.122,.177,z),(x+sign*.13,.177,z),.071,EDGE,10)
        for z in np.linspace(-.46,.46,8):
            body.board(x,0,z,.237,.029,.055,IRON,.004)
        body.board(x,.322,-.003,.27,.079,1.30,OLIVE,.012)
    guard_housing(body,[(.26,.72,1.16,0,.08),(.38,.94,1.17,0,.11),(.49,.95,1.16,0,.10)],DARK)
    guard_housing(body,[(.48,.855,1.04,-.025,.075),(.53,.94,1.03,-.025,.11),
                         (.885,.89,.94,-.055,.12),(.988,.73,.77,-.073,.105)],OLIVE)
    body.post(0,-.065,.984,1.04,.31,IRON,12)
    body.post(0,-.065,1.04,1.088,.254,EDGE,12)
    # Raised, inclined cooling louvers on the forward face and bolted service plates.
    for i in range(6):
        y=.55+i*.054; z=.475-(y-.53)*.125
        body.board(0,y,z,.54,.038,.068,EDGE,.005)
    for sign in (-1,1):
        for z in (-.30,.145):
            for y in (.575,.80):
                x=.463-(y-.53)*.07
                body.tube((sign*x,y,z),(sign*(x+.018),y,z),.022,RUST,6)
        for k in range(5):
            a=(sign*(.34+.055*math.sin(math.pi*k/5)),.65-.053*k,-.461-.02*k)
            b=(sign*(.34+.055*math.sin(math.pi*(k+1)/5)),.65-.053*(k+1),-.461-.02*(k+1))
            body.tube(a,b,.029,RUBBER,8)
    # The optical assembly uses its own local swivel origin at the slewing bearing.
    head.post(0,0,0,.077,.18,RUST,12)
    head.board(0,.058,-.02,.27,.134,.254,IRON,.012)
    guard_housing(head,[(.166,.34,.49,.015,.047),(.213,.452,.584,.033,.045),
                        (.358,.44,.573,.035,.05),(.404,.35,.50,.006,.063)],OLIVE)
    head.tube((0,.278,.308),(0,.278,.348),.118,IRON,14)
    head.tube((0,.278,.348),(0,.278,.363),.099,EDGE,14)
    p=[]; uv=[]
    for i in range(16):
        a=2*math.pi*i/16; c,s=math.cos(a),math.sin(a)
        p.append((c*.078,.278+.078*s,.3633))
        # Map the lens into the small unoccupied corner of the ammeter tile.
        uv.append(((28-10+16*c)/236,(28-10-16*s)/236))
    head.face(p,(0,0,1),GAUGE_A,uv)
    name="Kromka_CircuitLabGuard"
    make_mesh(name+"_Chassis",body)
    make_mesh(name+"_Optics",head)
    prefab(name,[("Chassis",(0,0,0),name+"_Chassis.asset","CircuitEquipmentFinish.mat"),
                 ("OpticalHead",(0,1.088,-.065),name+"_Optics.asset","CircuitEquipmentFinish.mat")],
           ART.parents[1]/"Resources/Kromka")


def main():
    OUT.mkdir(parents=True,exist_ok=True)
    metadata("CircuitLab",CISTERN.with_suffix(".meta"))
    make_maps()
    material("CircuitEquipmentFinish")
    material("CircuitPilotGlass",True)
    for name,selector in [("Kromka_CircuitLoadBank",None),("Kromka_CircuitPanelA",False),("Kromka_CircuitPanelB",True)]:
        bank=selector is None
        body=load_bank() if bank else panel(selector)
        make_mesh(name+"_Body",body)
        parts=[("Body",(0,0,0),name+"_Body.asset","CircuitEquipmentFinish.mat")]
        lamp=Model()
        if bank:
            lamp_name="CircuitHazardLamp"
            position=(0,2.245,-1.32)
            disc(lamp,0,0,0,.068,.041,BRASS,12)
        else:
            lamp_name="CircuitNodeLampB" if selector else "CircuitNodeLampA"
            position=(0,1.25,-.484)
            for x in (-.32,0,.32):
                disc(lamp,x,0,0,.047,.026,BRASS,10)
        make_mesh(lamp_name,lamp)
        parts.append((lamp_name,position,lamp_name+".asset","CircuitPilotGlass.mat"))
        if bank:
            parts.extend([(n,(x,3.54,-.35),None,None) for n,x in [("ArcA",-.22),("ArcB",.22)]])
        # Include the sheet-metal plinth and body, below the live bus and electrodes.
        housing=((8.40,2.48,3.00),(0,1.24,0)) if bank else ((4.50,2.50,.97),(0,1.25,.035))
        prefab(name,parts,housing=housing)
    lab_guard()


if __name__=="__main__":
    main()
