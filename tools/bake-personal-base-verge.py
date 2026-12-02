"""Bake shelter stone and grass into opaque sections with local culling bounds."""
import json
import math
import random
import re
import runpy
import struct
from pathlib import Path
from PIL import Image

tools = Path(__file__).resolve().parent
art = tools.parent / "unity-client/Assets/Art/Kromka/PreparedGround/personalBase"
furniture = tools.parent / "unity-client/Assets/Resources/RealmOfAshes/PersonalBase"
native = runpy.run_path(str(tools / "bake-shelter-furniture-finish.py"))
write, metadata = native["write"], native["metadata"]
layout = json.loads((tools / "data/personal-base-verge.json").read_text())
mesh_id = "ef75f703e23e4a2aa693c5263c573ee1"
mat_id = "8fc5ab559dc0430ca656cd09d7179bfe"
tex_id = "576048ff377543fb95bb56cc55f218d7"
# The jointed oxide-stained outcrop, shale fans and grass tussocks share the
# same atlas. The narrow natural verge skirts all tiers.
stone_colors = [(151,112,94),(146,116,107),(135,109,110),(160,127,106),
                (145,112,100),(158,127,117),(124,105,101),(168,136,109)]
straw_colors = [(187,150,88),(179,142,77),(193,156,92),(171,139,83),
                (186,152,92),(168,136,91),(205,169,100),(199,162,92)]
vertices, indices, indexed = [], [], {}
rock_count = tuft_count = 0


def triangle(a, b, c, swatch, outward, foliage=False):
    ab = tuple(y-x for x,y in zip(a,b))
    ac = tuple(y-x for x,y in zip(a,c))
    normal = (ab[1]*ac[2]-ab[2]*ac[1],ab[2]*ac[0]-ab[0]*ac[2],ab[0]*ac[1]-ab[1]*ac[0])
    length = math.hypot(*normal)
    if length < 1e-6:
        return
    normal = tuple(v/length for v in normal)
    if sum(x*y for x,y in zip(normal,outward)) < 0:
        b,c = c,b
        normal = tuple(-v for v in normal)
    if foliage:
        # Faces of a bent straw share a broad leaf normal. Opposite sides keep
        # distinct normals, while the front and back each reuse their midpoints.
        normal = tuple(v/math.hypot(*outward) for v in outward)
    # A local planar projection per facet keeps strata running along the rock.
    # Each triangle fits one inset tile even across an integer texture period.
    nx, ny, nz = normal
    def coordinates(p):
        x,y,z = p
        if foliage:
            return (.49+.36*math.sin(x*13+z*8),.13+min(1,max(0,y/.85))*.77)
        horizontal = x*.65+z*.32 if abs(ny)>.72 else (z if abs(nx)>abs(nz) else x)
        vertical = (z*.73-x*.15) if abs(ny)>.72 else (y-.11*x+.062*z)*1.83
        return horizontal*.42,vertical*.42
    projected=[coordinates(p) for p in (a,b,c)]
    phase=lambda t: .2+.6*(t-math.floor(t))
    for p,(u,v) in zip((a,b,c),projected):
        if not foliage:
            midx=sum(q[0] for q in projected)/3
            midy=sum(q[1] for q in projected)/3
            u=max(.025,min(.975,phase(midx)+(u-midx)*.65))
            v=max(.025,min(.975,phase(midy)+(v-midy)*.65))
        uv=((swatch%4+u)/4,(swatch//4+v)/4)
        item=(*p,*normal,*uv)
        if item not in indexed:
            indexed[item]=len(vertices)
            vertices.append(item)
        indices.append(indexed[item])


def stone(r, centre, station, across, length, width, height, swatch):
    global rock_count
    rock_count += 1
    sides=r.choice([5,6,7]);phase=r.uniform(.12,.83);shear=r.uniform(-.2,.18)
    rings=[[],[],[]]
    def world(u,v,y):
        # A shared joint direction, fractured ends and an inclined weathered cap.
        return centre(station+u+v*shear,across+v+u*.035,y)
    for i in range(sides):
        ang=math.tau*i/sides+phase+r.uniform(-.13,.13)
        u=math.cos(ang)*length*r.uniform(.82,1);v=math.sin(ang)*width*r.uniform(.88,1)
        rings[0].append(world(u*.98,v*.95,-.07))
        rings[1].append(world(u,v,height*(.26+.12*r.random())))
        rings[2].append(world(u*.74+length*.09,v*.71,height*(.84+.13*u/length+r.uniform(-.085,.06))))
    x0,_,z0=world(0,0,0)
    crown=world(.11*length,-.07*width,height)
    for i in range(sides):
        j=(i+1)%sides
        out=(rings[0][i][0]+rings[0][j][0]-2*x0,.02,rings[0][i][2]+rings[0][j][2]-2*z0)
        if height>.28:
            for lower,upper in zip(rings,rings[1:]):
                triangle(lower[i],lower[j],upper[i],swatch,out)
                triangle(upper[i],lower[j],upper[j],swatch,out)
        else:
            triangle(rings[0][i],rings[0][j],rings[2][i],swatch,out)
            triangle(rings[2][i],rings[0][j],rings[2][j],swatch,out)
        triangle(rings[2][i],rings[2][j],crown,swatch,(0,1,0))


def grass(r,centre,along,across,height):
    global tuft_count
    tuft_count+=1
    cx,_,cz=centre(along,across,0)
    phase=r.uniform(0,math.tau)
    # Bent blades grow from several stems in one tussock. Their opposing faces
    # keep the opaque, backface-culled material readable in all camera headings.
    for i in range(r.randint(9,12)):
        a=phase+i*2.39996+r.uniform(-.3,.3)
        dx,dz=math.cos(a),math.sin(a)
        h=height*r.uniform(.47,1.13);w=h*r.uniform(.038,.071)+.012
        root=(cx+dx*.09,-.025,cz+dz*.08)
        mx=cx+dx*h*.30+.045; mz=cz+dz*h*.29
        tip=(cx+dx*h*.68+.13*h,h,cz+dz*h*.65)
        left=(mx+dz*w,h*.42,mz-dx*w); right=(mx-dz*w,h*.42,mz+dx*w)
        swatch=r.randrange(8,16)
        for front in [(dx,.22,dz),(-dx,-.22,-dz)]:
            if h<.58 or i%3==0:
                # Narrower dry leaves are already one pixel across at game zoom.
                v=(root[0]+dz*w,-.025,root[2]-dx*w)
                q=(root[0]-dz*w,-.025,root[2]+dx*w)
                triangle(v,tip,q,swatch,front,True)
            else:
                triangle(root,left,right,swatch,front,True)
                triangle(left,tip,right,swatch,front,True)
        if i==0 and height>.58:
            # One pale seed head above the blades anchors the grass silhouette.
            head=(tip[0]+.085*h,tip[1]+.19*h,tip[2]+.028*h)
            bulge=(tip[0]+.045*h,tip[1]+.096*h,tip[2]+.025*h)
            for front in [(dx,.12,dz),(-dx,-.12,-dz)]:
                l=(bulge[0]+dz*.033,bulge[1],bulge[2]-dx*.033)
                rr=(bulge[0]-dz*.033,bulge[1],bulge[2]+dx*.033)
                triangle(tip,l,rr,15,front,True)
                triangle(l,head,rr,15,front,True)


def generate(compact, side_name, positive):
    for group in layout["groups"]:
        if group["side"] != side_name or (group["at"] >= 0) != positive:
            continue
        side=group["side"];along=group["at"];span=group["length"];weight=group["weight"];kind=group["kind"]
        r=random.Random(f"stratified field yard {side} {along} {kind}")
        sign=1 if side in ("north","east") else -1
        def centre(station,across,y):
            # The ground baked into the live room extends 10 m farther than
            # the map boundary. Let the shoulders meander out over this floor.
            if not compact:
                pos=(station-along)/span
                depth={"ledge":2.30,"scree":2.52,"grass":2.95}[kind]
                sweep=.27+.72*(pos+.37)**2+.49*(1+math.sin(along*.62+pos*5.7))
                across=26.18+(across-26.18)*depth+sweep
            return (station,y,sign*across) if side in ("north","south") else (sign*across,y,station)
        # Inclusion of asymmetric talus and gaps matters more at this scale
        # than covering the boundary with equally spaced low pebbles.
        if kind=="ledge":
            for offset,length,width,h in [(-.16,.33,.74,1.43),(.19,.19,.56,.86),(-.41,.10,.35,.49)]:
                stone(r,centre,along+span*offset,27.08,length*span,width,h*weight,r.randrange(5))
            pebble_count=12;tufts=5
        elif kind=="scree":
            for offset,length,width,h in [(-.18,.12,.52,.62),(.06,.085,.38,.42)]:
                stone(r,centre,along+span*offset,27.12,length*span,width,h*weight,r.randrange(8))
            pebble_count=23;tufts=5
        else:
            pebble_count=5;tufts=12
        if not compact:
            if kind=="ledge":
                # Backing blocks break across the main joint at a different height.
                stone(r,centre,along-span*.25,27.79,span*.18,.46,1.02*weight,r.randrange(5))
                stone(r,centre,along+span*.12,28.08,span*.13,.38,.57*weight,r.randrange(8))
            if kind!="grass":
                for j in range(3):
                    size=r.uniform(.23,.60)*weight
                    stone(r,centre,along+r.uniform(-.54,.53)*span,r.uniform(27.32,28.03),size,
                          size*.54,size*r.uniform(.43,.81),r.randrange(8))
        for j in range(pebble_count):
            pos=along+r.triangular(-span*.55,span*.59,span*.12)
            size=(r.random()**1.6*.51+.10)*weight
            stone(r,centre,pos,r.uniform(26.66,27.46),size,size*r.uniform(.48,.74),
                  size*r.uniform(.36,.73),r.randrange(8))
        for j in range(tufts):
            # Two wind-leaned stands with broad dry leaves and exposed ground
            # between them, with small satellite bunches toward the tails.
            peak=(-.21 if j%3 else .18)*span
            pos=along+r.triangular(-span*.53,span*.55,peak)
            across = r.uniform(26.94,27.12) if compact else r.uniform(26.64,28.05)
            grass(r,centre,pos,across,weight*r.uniform(.51,.89))

def mesh_section(compact, side, positive, name):
    vertices.clear();indices.clear();indexed.clear()
    generate(compact, side, positive)
    assert 0<len(vertices)<65535
    limit = 28.0 if compact else 35.0
    assert all(26.03 < max(abs(v[0]),abs(v[2])) < limit for v in vertices)
    assert all(not (v[2] < -26 and abs(v[0]) < 8) for v in vertices)
    template = (furniture/"ShelterLampContact.asset").read_text()
    mesh = template.replace("m_Name: ShelterLampContact","m_Name: "+name)
    mesh = native["set_channels"](mesh,{0:(0,0,3),1:(12,0,3),5:(24,0,2)})
    data = b"".join(struct.pack("<8f",*v) for v in vertices)
    fields = {"indexCount":len(indices),"vertexCount":len(vertices),"m_VertexCount":len(vertices),
              "m_IndexBuffer":struct.pack(f"<{len(indices)}H",*indices).hex(),
              "m_DataSize":len(data),"_typelessdata":data.hex()}
    for key,value in fields.items():
        mesh = native["replace_field"](mesh,key,value)
    for field,sign in [("m_Center",1),("m_Extent",-1)]:
        values=[(max(v[k] for v in vertices)+sign*min(v[k] for v in vertices))*.5 for k in range(3)]
        mesh=re.sub(field+r": \{[^}]+\}",field+": {"+", ".join(f"{a}: {v:.6f}" for a,v in zip("xyz",values))+"}",mesh)
    return mesh


def bake_mesh(compact):
    global rock_count, tuft_count
    rock_count=tuft_count=0
    asset = "YardVergeCompact" if compact else "YardVerge"
    documents = []
    for side in ("north", "east", "south", "west"):
        halves = ("West", "East") if side in ("north", "south") else ("South", "North")
        for i, half in enumerate(halves):
            name = side.capitalize() + half
            mesh = mesh_section(compact, side, bool(i), name)
            header, body = mesh.split("--- !u!43 &4300000", 1)
            file_id = 4300000 + len(documents)
            documents.append(f"--- !u!43 &{file_id}" + body)
    write(art/(asset+".asset"), header + "".join(documents))
    print(f"{asset}: {rock_count} rocks, {tuft_count} tufts in eight static sections.")


def bake_backdrop():
    # The editable floor is a unit cube. This ring meets its top exactly, with
    # the same mirrored UV axes. Fold back into the outer soil swatch so the
    # clamped macro map does not streak beyond the edge; PBR detail uses metres.
    axis = [(-3, .46), (-.56, .44), (-.5, .5), (.5, -.5), (.56, -.44), (3, -.46)]
    points = [(x, .5, z, 0, 1, 0, .5+u, .5+v) for z,v in axis for x,u in axis]
    faces = []
    for z in range(len(axis)-1):
        for x in range(len(axis)-1):
            if x == 2 and z == 2:
                continue
            a = z*len(axis)+x
            b = a+len(axis)
            faces.extend((a,b,a+1,a+1,b,b+1))
    template = furniture/"ShelterLampContact.asset"
    name = "YardBackdrop"
    mesh = template.read_text().replace("m_Name: ShelterLampContact", "m_Name: "+name)
    mesh = native["set_channels"](mesh, {0:(0,0,3), 1:(12,0,3), 4:(24,0,2)})
    data = b"".join(struct.pack("<8f", *p) for p in points)
    for key,value in {"indexCount":len(faces), "vertexCount":len(points), "m_VertexCount":len(points),
                      "m_IndexBuffer":struct.pack(f"<{len(faces)}H", *faces).hex(),
                      "m_DataSize":len(data), "_typelessdata":data.hex()}.items():
        mesh = native["replace_field"](mesh, key, value)
    mesh = re.sub(r"m_Center: \{[^}]+\}", "m_Center: {x: 0, y: 0.5, z: 0}", mesh)
    mesh = re.sub(r"m_Extent: \{[^}]+\}", "m_Extent: {x: 3, y: 0, z: 3}", mesh)
    write(art/(name+".asset"), mesh)
    metadata(template.with_suffix(".asset.meta"), art/(name+".asset.meta"), "a123ced872984126a7567a877a7b503f")


def bake():
    bake_backdrop()
    bake_mesh(True)
    bake_mesh(False)
    material=(furniture/"ShelterFurnitureFinish.mat").read_text().replace("m_Name: ShelterFurnitureFinish","m_Name: YardVerge")
    write(art/"YardVerge.mat",material.replace(native["GUIDS"]["texture"],tex_id))
    # Same inexpensive matte/fogged pass used for the cots. Alpha zero is
    # non-emissive. The grass darkens at its roots in this tiny opaque palette.
    # Local strata, weathering and root-to-tip straw colour are baked once.
    atlas=Image.new("RGBA",(256,256))
    for swatch,base in enumerate(stone_colors+straw_colors):
        r=random.Random(f"yard-verge-atlas-{swatch}")
        phase=r.uniform(0,math.tau)
        for y in range(64):
            for x in range(64):
                grit=r.uniform(-7,7)
                if swatch<8:
                    strata=y+.13*x+2.8*math.sin(x*.065+phase)+1.7*math.sin(.19*x+phase)
                    band=.88+.10*math.sin(strata*.47+phase)+.055*math.sin(strata*.21+phase)
                    vein=.12*max(0,1-abs((strata+5)%23-11.5)/1.9)
                    shade=band+vein
                else:
                    shade=1.21-.53*y/63 + .065*math.sin(x*.44+phase)+.10*max(0,1-abs(x-31.5)/8)
                rgb=tuple(round(max(0,min(255,c*shade+grit))) for c in base)
                atlas.putpixel(((swatch%4)*64+x,(3-swatch//4)*64+y),(*rgb,0))
    atlas.save(art/"YardVerge.png")
    for name,source,guid in [("YardVerge.asset","ShelterLampContact.asset",mesh_id),
                             ("YardVergeCompact.asset","ShelterLampContact.asset","cb3d404edfb44880a1280f151c4878a9"),
                             ("YardVerge.mat","ShelterFurnitureFinish.mat",mat_id),
                             ("YardVerge.png","ShelterFurnitureFinish.png",tex_id)]:
        changes=(("enableMipMap: 0","enableMipMap: 1"),("alphaIsTransparency: 1","alphaIsTransparency: 0"),
                 ("textureCompression: 1","textureCompression: 0")) if name.endswith(".png") else ()
        metadata(furniture/(source+".meta"),art/(name+".meta"),guid,changes)


if __name__ == "__main__":
    bake()
