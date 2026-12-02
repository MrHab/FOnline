"""Bake the personal base gate fittings and stocked service bay as two opaque native meshes.

Coordinates are metres in the authored site fixture's local space. Both meshes
share the movable workstations' existing lit atlas and add no gameplay geometry.
"""
from pathlib import Path
import math
import re
import runpy
import uuid

import numpy as np

library = runpy.run_path(str(Path(__file__).with_name("bake-shelter-yard-furniture.py")))
Model = library["Model"]
write, metadata = library["write"], library["metadata"]
art, finish = library["ART"], library["FINISH"]
out = Path(__file__).resolve().parents[1] / "unity-client/Assets/Art/Kromka/ShelterService"


def beam(m, start, end, width, depth, material, hint=(0, 0, 1)):
    """Cut a rectangular rail between two joints without rotating object transforms."""
    a, b = np.array(start), np.array(end)
    tangent = library["unit"](b - a)
    across = library["unit"](np.cross(tangent, hint))
    inward = np.cross(across, tangent)
    ring = [u * width / 2 * across + v * depth / 2 * inward for u,v in [(-1,-1),(1,-1),(1,1),(-1,1)]]
    for i in range(4):
        j = (i+1) % 4
        m.face([a+ring[i],b+ring[i],b+ring[j],a+ring[j]], ring[i]+ring[j], material,
               [(0,0),(1,0),(1,1),(0,1)])
    m.face([a+v for v in ring], -tangent, material)
    m.face([b+v for v in ring], tangent, material)


def block(m,x,y,z,w,h,d,mat):
    beam(m,(x-w/2,y+h/2,z),(x+w/2,y+h/2,z),h,d,mat)


def panel(m,points,thickness,mat):
    """Front gusset, blanking plate or hanging canvas; fronts face the approach."""
    front=np.array(points,dtype=float)
    back=front+[0,0,thickness]
    m.face(front,[0,0,-1],mat)
    m.face(back,[0,0,1],mat)
    for i in range(len(front)):
        j=(i+1)%len(front)
        m.face([front[i],front[j],back[j],back[i]], (front[i]+front[j])/2-front.mean(axis=0),mat)


def bolt(m,x,y,z,r=.045):
    m.tube((x,y,z+.012),(x,y,z-.018),r,"edge",6)


def gate(m):
    # Saddle plates, anchor studs and feet occupy the two original solid islands.
    for side in (-1,1):
        x=4.8*side
        m.board(x,.294,0,.75,.066,.96,"rust",.025)
        for dx in (-.28,.28):
            for dz in (-.365,.365):
                m.post(x+dx,dz,.36,.405,.048,"edge",6)
        for dz in (-.237,.237):
            block(m,x,.36,dz,.51,3.19,.047,"rust")
            block(m,x,.39,dz,.235,3.12,.057,"iron")
        for dx in (-.135,.135):
            beam(m,(x+dx,.36,-.26),(x+dx,.70,-.19),.048,.07,"iron",(1,0,0))
        for y in (1.05,2.65):
            m.board(x,y,-.258,.425,.19,.042,"edge")
            bolt(m,x-.14,y+.095,-.28,.032)
            bolt(m,x+.14,y+.095,-.28,.032)
        # Triangular haunches with a bent return flange below the original lintel.
        a=x-.15*side
        for z in (-.265,.188):
            panel(m,[(a,3.10,z),(a,3.69,z),(a-1.02*side,3.69,z)],.056,"rust")
        for dx,y in [(.09,3.33),(.12,3.57),(.63,3.60)]:
            bolt(m,a-dx*side,y,-.270)
    # Rolled steel edge flanges, the seam at the field splice, and fishplates.
    for y,w in ((3.565,.072),(3.91,.055)):
        block(m,0,y,0,10.16,w,.62,"edge")
    for x in (-3.72,-1.63,1.63,3.72):
        block(m,x,3.631,-.289,.32,.228,.054,"rust")
        for dx in (-.093,.093):
            bolt(m,x+dx,3.754,-.318,.033)


def case(m,x,y,z,w,h,d,timber="oak"):
    # Planked cargo crate. The shadow gap behind the battens also reads at mobile scale.
    block(m,x,y,z,w*.974,h,d*.966,"endgrain")
    for n in range(3):
        e=h/3
        block(m,x,y+n*e+.006,z-d*.486,w-.018,e-.012,.028,timber)
    for n in range(3):
        block(m,x,y+h-.004,z+(n-1)*d/3,w,.026,d/3-.01,timber)
    for side in (-1,1):
        sx=x+side*w*.365
        block(m,sx,y+.003,z-d*.51,w*.085,h-.004,.032,"weatherwood")
        block(m,sx,y+h+.018,z,w*.085,.024,d*1.02,"weatherwood")
        bolt(m,sx,y+h*.82,z-d*.532,.018)
    # Branding panel on one ply of the box.
    block(m,x+w*.13,y+h*.48,z-d*.508,.13*w,.09*h,.012,"linen")


def rack(m,x,left):
    z=1.53
    # Front legs start at z=.83, behind the server-authored boundary at z=.75.
    for dx in (-.726,.726):
        for zz in (.87,2.12):
            m.board(x+dx,0,zz,.074,2.25,.09,"iron",.007)
        beam(m,(x+dx,.135,.87),(x+dx,1.13,2.12),.05,.043,"rust",(1,0,0))
    for y in (.08,.85,1.64):
        block(m,x,y,z,1.5,.065,1.33,"weatherwood")
        block(m,x,y-.028,.865,1.53,.104,.064,"rust")
    if left:
        case(m,x-.28,.145,1.40,.81,.53,.91)
        case(m,x+.39,.145,1.40,.45,.47,.89,"weatherwood")
        case(m,x,.915,1.38,1.22,.54,.92,"weatherwood")
        case(m,x-.24,1.705,1.41,.85,.38,.82)
    else:
        case(m,x,.145,1.42,1.23,.54,.96,"weatherwood")
        case(m,x+.26,.915,1.43,.8,.51,.89)
        # Galvanised parts bin with an open dark interior and rolled upper rim.
        bx=x-.42
        block(m,bx,.916,1.40,.44,.26,.56,"drum")
        block(m,bx,1.177,1.40,.393,.009,.50,"iron")
        for s in (-1,1):
            block(m,bx+s*.206,1.18,1.4,.029,.038,.55,"edge")
            block(m,bx,1.18,1.4+s*.265,.42,.038,.026,"edge")
        for px,r,h,paint in [(x-.41,.145,.39,"drum"),(x-.1,.118,.29,"rust")]:
            m.post(px,1.26,1.705,1.705+h,r,paint,12)
            for y in (1.735,1.705+h-.025):
                m.post(px,1.26,y,y+.024,r+.006,"edge",12)
            m.post(px+r*.4,1.26,1.705+h,1.723+h,.034,"iron",8)
        case(m,x+.38,1.705,1.50,.57,.36,.75,"weatherwood")


def service_bay(m):
    for xx in (-2.85,2.85):
        for zz in (-2.25,2.25):
            m.board(xx,0,zz,.244,.115,.39,"rust")
            block(m,xx,.12,zz,.213,.28,.211,"iron")
            # The braces leave 2.06 m of headroom across the open entrance.
            sx=1 if xx<0 else -1
            beam(m,(xx,2.07,zz),(xx+sx*.82,2.72,zz),.104,.119,"weatherwood")
    for zz in (-2.25,2.25):
        block(m,0,2.705,zz,5.85,.108,.146,"weatherwood")
    for xx in (-2.85,2.85):
        block(m,xx,2.705,0,.152,.108,4.58,"rust")
        for zz in (-2.25,2.25):
            beam(m,(xx,2.12,zz),(xx,2.735,zz-.63*math.copysign(1,zz)),.103,.097,"weatherwood",(1,0,0))
    rack(m,-1.94,True)
    rack(m,1.94,False)
    for x in (-.75,.75):
        for z in (.985,1.61):
            block(m,x,0,z,.09,.80,.089,"weatherwood")
        beam(m,(x,.20,.985),(x,.70,1.61),.055,.062,"iron",(1,0,0))
    block(m,0,.22,1.60,1.57,.08,.07,"weatherwood")
    # Slatted tool rack suspended from the rear crossrail above the dispatch table.
    for x in (-.78,.78):
        block(m,x,1.01,2.28,.092,1.22,.10,"rust")
    for i in range(4):
        block(m,0,1.24+i*.23,2.215,1.71,.205,.085,"weatherwood" if i%2 else "oak")
    for x in (-.60,-.36,-.12):
        bolt(m,x,1.87,2.135,.029)
        library["spanner"](m,x,1.68,2.107,1.13,True)
    # Hammer with steel head and a wooden measuring rule on the bench.
    beam(m,(.12,1.32,2.116),(.27,1.91,2.116),.059,.047,"oak")
    block(m,.27,1.88,2.109,.268,.09,.072,"edge")
    block(m,.37,1.22,2.153,.11,.68,.047,"ochre")
    for i in range(5):
        block(m,.354,1.27+i*.12,2.119,.055,.012,.012,"iron")
    block(m,-.39,.911,1.32,.57,.048,.17,"edge")
    block(m,.21,.911,1.33,.27,.075,.22,"drum")
    m.post(.21,1.33,.985,1.058,.106,"edge",10)
    m.board(.21,1.058,1.33,.22,.105,.124,"drum")
    block(m,.21,1.158,1.328,.24,.035,.14,"zinc")


def save(m,name):
    template=(art/"ShelterFieldCot.asset").read_text()
    text=template.replace("m_Name: ShelterFieldCot","m_Name: "+name,1)
    text=finish["set_channels"](text,{0:(0,0,3),1:(12,0,3),5:(24,0,2)})
    raw=b"".join(m.vertices)
    v=np.frombuffer(raw,"<f4").reshape(-1,8)
    idx=np.array(m.indices,"<u2")
    lo,hi=v[:,:3].min(axis=0),v[:,:3].max(axis=0)
    faces=v[idx.reshape(-1,3)]
    cross=np.cross(faces[:,1,:3]-faces[:,0,:3],faces[:,2,:3]-faces[:,0,:3])
    assert np.all(np.sum(cross*faces[:,0,3:6],axis=1)>0) and np.isfinite(v).all()
    assert abs(np.linalg.norm(v[:,3:6],axis=1)-1).max()<1e-5 and np.all((v[:,6:]>=0)&(v[:,6:]<=1))
    assert len(v)<65536 and hi[1]<4.1 and lo[1]>=0
    for key,value in [('indexCount',len(idx)),('vertexCount',len(v)),('m_VertexCount',len(v)),('m_IndexBuffer',idx.tobytes().hex()),('m_DataSize',len(raw)),('_typelessdata',raw.hex())]:
        text=finish["replace_field"](text,key,value)
    for key,vec in [('m_Center',(lo+hi)/2),('m_Extent',(hi-lo)/2)]:
        text=re.sub(key+r': \{[^}]+\}',key+': {'+', '.join(f'{axis}: {n:.8g}' for axis,n in zip('xyz',vec))+'}',text)
    write(out/(name+".asset"),text)
    meta=out/(name+".asset.meta")
    if not meta.exists():
        metadata(art/"ShelterFieldCot.asset.meta",meta,uuid.uuid5(uuid.NAMESPACE_URL,"kromka/shelter/"+name).hex)
    print(f"{name}: {len(idx)//3} triangles, {lo.round(3)} to {hi.round(3)} m")


if __name__=="__main__":
    for name,build in [('ShelterGateHardware',gate),('ShelterServiceInterior',service_bay)]:
        model=Model()
        build(model)
        save(model,name)
