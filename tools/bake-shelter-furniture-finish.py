"""Bake the field cot and cage lamp finishes in place. Requires Python 3 and Pillow."""
from pathlib import Path
import math
import re
import struct
from PIL import Image

ROOT = Path(__file__).resolve().parents[1] / "unity-client/Assets/Resources/RealmOfAshes"
ART = ROOT / "PersonalBase"
HEADER = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n"
GUIDS = {
    "shader": "c3f03f1e25574d3d902a24f7d5fece56", "texture": "77ba6d85b2a04ee88bb256b99b80493c",
    "finish": "0eb9b815b9374947b5406c53f37116d4", "contact": "b1b0c1c23075483e9684b9dd0c2ac1b1",
    "bed_fold": "367b21e8351543e8bd1a263aea601bd8", "lamp_cage": "e2be174a1f754619932ce19287c20050",
}
TILES = {"canvas": (0, 0, 128, 256), "binding": (128, 0, 64, 64), "roll": (192, 0, 64, 64),
         "strap": (128, 64, 64, 64), "patch": (192, 64, 64, 64), "iron": (128, 128, 64, 64),
         "ironEdge": (192, 128, 64, 64), "paint": (128, 192, 64, 64), "glass": (192, 192, 64, 64)}
COLORS = {"canvas": (119, 119, 72), "binding": (75, 74, 49), "roll": (143, 128, 92),
          "strap": (74, 62, 47), "patch": (139, 125, 88), "iron": (67, 62, 60),
          "ironEdge": (84, 77, 70), "paint": (91, 88, 54), "glass": (250, 169, 66)}
COT_SWATCHES = [((.17981,.28894),"canvas"), ((.35168,.33582),"binding"), ((.41418,.32019),"roll"),
                ((.07043,.75769),"strap"), ((.83606,.58582),"patch")]
LAMP_SWATCHES = [((.496094,.339844),"glass"), ((.074219,.144531),"glass"),
                 ((.410156,.253906),"glass"), ((.113281,.699219),"paint"), ((.121094,.167969),"paint"),
                 ((.035156,.285156),"ironEdge"), ((.78125,.40625),"ironEdge")]


def write(path, content):
    if not path.exists() or path.read_bytes() != content.encode("utf-8"):
        path.write_text(content, encoding="utf-8", newline="\n")


def metadata(template, target, guid, substitutions=()):
    text = re.sub(r"(?m)^guid: \w+", "guid: " + guid, template.read_text())
    for old, new in substitutions:
        text = text.replace(old, new)
    write(target, text)


def finish_atlas():
    image = Image.new("RGBA", (256, 256))
    for name, (left, top, width, height) in TILES.items():
        for j in range(height):
            for i in range(width):
                u, v = (i+.5)/width, (j+.5)/height
                ripple = math.sin(21*u + 13*v) * math.sin(12*v - 2*u)
                grain = math.sin(37*i + 1.34*j) * math.sin(3.74*i + 29*j)
                color = COLORS[name]
                alpha = 0
                if name == "glass":
                    core = math.sin(math.pi*v)**.75
                    shine = .5 + .5*math.cos(3*math.pi*(u-.32))
                    color = (251+4*core, 143+83*core+7*shine, 50+98*core+10*shine)
                    light = 1
                    alpha = round(228 + 22*core)
                elif name in ("canvas", "roll", "binding", "strap", "patch"):
                    weave = (math.sin(2.65*i) + math.sin(2.21*j))*.012
                    light = 1 + weave + .021*grain + .039*ripple
                    if name == "canvas":
                        # Soft diagonal creases pull from the bound edges of the stretched canvas.
                        for origin, slope, side in [(.18,.24,0),(.59,-.25,0),(.78,.22,1),(.43,-.22,1)]:
                            across = u if side==0 else 1-u
                            d = (v-origin-slope*across)/.025
                            light += .15*d*math.exp(-d*d)*math.exp(-3*across)
                        light -= .12 * (abs(2*u-1)**5 + .45*abs(2*v-1)**4)
                    if name == "patch":
                        seam = min(u,v,1-u,1-v)
                        if .065 < seam < .105 and (int((u+v)*22)%2==0):
                            light += .27
                else:
                    light = 1 + .027*grain + .036*ripple
                    # Small chips in the matte patina, distributed in short irregular clusters.
                    worn = math.sin(31*u+13*v) + math.sin(41*v-8*u) + .5*grain
                    if worn>1.87:
                        color = tuple(.79*c+.21*o for c,o in zip(color,(126,85,53)))
                image.putpixel((left+i,top+j),tuple(max(0,min(255,round(c*light))) for c in color)+(alpha,))
    image.save(ART/"ShelterFurnitureFinish.png", optimize=True)


def tile_uv(position, old_uv, cot):
    x,y,z = position
    swatches = COT_SWATCHES if cot else LAMP_SWATCHES
    tile = next((name for (a,b),name in swatches if abs(old_uv[0]-a)+abs(old_uv[1]-b)<.00015),"iron")
    if tile in ("canvas","binding"):
        u,v=(x+.453)/.906,(z+.924)/1.848
    elif tile == "patch":
        u,v=(x-.25)/.135,(z-.446)/.157
    elif tile in ("strap","roll"):
        u,v=(x+.386)/.763,(z+.874)/.31
    elif tile == "glass":
        u,v=.5+x*2.8,(y-.631)/.26
    else:
        u,v=.5+.49*x+.23*z,(.09+.76*y+.12*z)
    a,b,w,h=TILES[tile]
    # Leave a gutter in each tile so lower mip levels stay inside the assigned surface.
    u=max(0,min(1,u));v=max(0,min(1,v))
    return (a+4+(w-8)*u)/256, 1-(b+4+(h-8)*v)/256


def replace_field(text, key, value):
    replaced, count = re.subn(r"(?m)^(\s*"+key+r": )\S+",lambda m:m[1]+str(value),text,count=1)
    if count != 1:
        raise ValueError(key)
    return replaced


def channels(layout):
    lines = ["    m_Channels:"]
    for index in range(14):
        offset, fmt, dimension = layout.get(index,(0,0,0))
        lines.extend(["    - stream: 0",f"      offset: {offset}",f"      format: {fmt}",f"      dimension: {dimension}"])
    return "\n".join(lines)+"\n"


def set_channels(text, layout):
    return re.sub(r"    m_Channels:\n.*?(?=    m_DataSize:)",channels(layout),text,count=1,flags=re.S)


def bake_mesh(path, cot):
    text=path.read_text()
    source=bytes.fromhex(re.search(r"_typelessdata: (\w+)",text)[1])
    count=int(re.search(r"m_VertexCount: (\d+)",text)[1])
    stride=len(source)//count
    if stride not in (48,56) or stride*count!=len(source):
        raise ValueError("unexpected authoring mesh layout: "+path.name)
    output=bytearray()
    for i in range(count):
        original=source[i*stride:i*stride+48]
        position=struct.unpack_from("<3f",original)
        uv=struct.unpack_from("<2f",original,40)
        output.extend(original)
        output.extend(struct.pack("<2f",*tile_uv(position,uv,cot)))
    text=set_channels(text,{0:(0,0,3),1:(12,0,3),2:(24,0,4),4:(40,0,2),5:(48,0,2)})
    write(path,replace_field(replace_field(text,"m_DataSize",len(output)),"_typelessdata",output.hex()))


def contact_mesh(source, name, cot):
    points=[]
    indices=[]
    def soft_box(cx,cz,width,depth,radius,opacity):
        start=len(points)
        for scale,weight in [(0.1,1),(.72,.95),(.88,.58),(1,0)]:
            for sx,sz,angle in [(1,1,0),(-1,1,90),(-1,-1,180),(1,-1,270)]:
                for step in (0,45,90):
                    a=math.radians(angle+step)
                    x=cx+scale*(sx*(width-radius)+radius*math.cos(a))
                    z=cz+scale*(sz*(depth-radius)+radius*math.sin(a))
                    points.append((x,.009,z,39,32,23,round(255*weight*opacity)))
        indices.extend(start+k for k in (0,2,1,0,3,2,0,4,3,0,5,4,0,6,5,0,7,6,0,8,7,0,9,8,0,10,9,0,11,10))
        for row in range(3):
            for i in range(12):
                a=start+12*row+i;b=start+12*row+(i+1)%12
                indices.extend([a,b,a+12,b,b+12,a+12])
    if cot:
        soft_box(0,.014,.519,.991,.145,.34)
        for sx in (-1,1):
            for sz in (-1,1):
                soft_box(sx*.444,.014+sz*.905,.078,.091,.05,.32)
    else:
        soft_box(0,0,.346,.346,.040,.57)
    data=b"".join(struct.pack("<3f4B",*p) for p in points)
    xy=(max(abs(p[0]) for p in points),max(abs(p[2]-(.014 if cot else 0)) for p in points))
    mesh=source.replace(re.search(r"m_Name: (.+)",source)[1],name,1)
    mesh=set_channels(mesh,{0:(0,0,3),3:(12,2,4)})
    for k,val in [("indexCount",len(indices)),("vertexCount",len(points)),("m_VertexCount",len(points)),
                  ("m_IndexBuffer",struct.pack("<"+"H"*len(indices),*indices).hex()),("m_DataSize",len(data)),("_typelessdata",data.hex())]:
        mesh=replace_field(mesh,k,val)
    for key,value in [("m_Center",(0,.009,.014 if cot else 0)),("m_Extent",(xy[0],0,xy[1]))]:
        mesh=re.sub(key+r": \{[^}]+\}",key+": {"+", ".join(f"{axis}: {n:.8g}" for axis,n in zip("xyz",value))+"}",mesh)
    write(ART/(name+".asset"),mesh)


def material(name, shader, texture=None):
    props = ("    - _BaseMap:\n        m_Texture: {fileID: 2800000, guid: "+texture+
             ", type: 3}\n        m_Scale: {x: 1, y: 1}\n        m_Offset: {x: 0, y: 0}") if texture else " []"
    content = HEADER + """--- !u!21 &2100000
Material:
  serializedVersion: 8
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_Name: NAME
  m_Shader: {fileID: 4800000, guid: SHADER, type: 3}
  m_Parent: {fileID: 0}
  m_ModifiedSerializedProperties: 0
  m_ValidKeywords: []
  m_InvalidKeywords: []
  m_LightmapFlags: 4
  m_EnableInstancingVariants: 0
  m_DoubleSidedGI: 0
  m_CustomRenderQueue: -1
  stringTagMap: {}
  disabledShaderPasses: []
  m_LockedProperties:
  m_SavedProperties:
    serializedVersion: 3
    m_TexEnvs:TEX
    m_Ints: []
    m_Floats: []
    m_Colors:
    - _BaseColor: {r: 1, g: 1, b: 1, a: 1}
  m_BuildTextureStacks: []
""".replace("NAME",name).replace("SHADER",shader).replace("TEX",("\n" if texture else "")+props)
    write(ART/(name+".mat"),content)


def attach_contact(path, mesh_guid):
    prefab=path.read_text().split("--- !u!1 &93001")[0]
    prefab=prefab.replace("5bb68a94905ffc0418608fc7e572ea42",GUIDS["finish"])
    prefab=prefab.replace("  m_Children: []","  m_Children:\n  - {fileID: 93002}",1)
    # Duplicate only the native renderer template, omitting scripts, physics and probes.
    child=prefab.split(HEADER)[1]
    ids=re.findall(r"^--- !u!\d+ &(\d+)$",child,re.M)
    for old,new in zip(ids,[93001,93002,93003,93004]):
        child=child.replace(old,str(new))
    child=re.sub(r"  m_Name: .+","  m_Name: ContactShade",child,count=1)
    child=child.replace("  m_Children:\n  - {fileID: 93002}","  m_Children: []").replace("  m_Father: {fileID: 0}","  m_Father: {fileID: 4443806456524942}")
    child=child.replace("m_CastShadows: 1","m_CastShadows: 0").replace("m_ReceiveShadows: 1","m_ReceiveShadows: 0")
    child=child.replace("m_LightProbeUsage: 1","m_LightProbeUsage: 0").replace("m_ReflectionProbeUsage: 1","m_ReflectionProbeUsage: 0")
    child=child.replace(GUIDS["finish"],GUIDS["contact"])
    child=re.sub(r"(m_Mesh: \{fileID: 4300000, guid: )\w+",lambda m:m[1]+mesh_guid,child)
    write(path,prefab+child)


def main():
    finish_atlas()
    metadata(ROOT/"StaticContactShade.shader.meta",ART/"ShelterFurnitureFinish.shader.meta",GUIDS["shader"])
    metadata(ROOT/"Ground/mud_cracked_dry_riverbed_002_albedo.jpg.meta",ART/"ShelterFurnitureFinish.png.meta",GUIDS["texture"],
             [("alphaUsage: 0","alphaUsage: 1"),("sRGBTexture: 1","sRGBTexture: 1"),("textureCompression: 1","textureCompression: 0")])
    material("ShelterFurnitureFinish",GUIDS["shader"],GUIDS["texture"])
    material("ShelterFurnitureContact","c24922da5bd5bd14fb5465c10b6c8c0a")
    for name,key in [("ShelterFurnitureFinish","finish"),("ShelterFurnitureContact","contact")]:
        metadata(ROOT/"DamRoadRailSteel.mat.meta",ART/(name+".mat.meta"),GUIDS[key])
    for prefab,mesh,contact in [("bed_fold","ShelterFieldCot","ShelterCotContact"),("lamp_cage","ShelterCagedLamp","ShelterLampContact")]:
        shape=ART/(mesh+".asset")
        bake_mesh(shape,prefab=="bed_fold")
        contact_mesh(shape.read_text(),contact,prefab=="bed_fold")
        metadata(ART/(mesh+".asset.meta"),ART/(contact+".asset.meta"),GUIDS[prefab])
        attach_contact(ART/(prefab+".prefab"),GUIDS[prefab])


if __name__=="__main__":
    main()
