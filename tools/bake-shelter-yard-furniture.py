"""Author the six movable service-yard objects. Run with Python 3, NumPy and Pillow."""
from pathlib import Path
import argparse
import io
import json
import math
import os
import random
import re
import runpy
import struct
import uuid

import numpy as np
from PIL import Image

FINISH = runpy.run_path(str(Path(__file__).with_name("bake-shelter-furniture-finish.py")))
ART, ROOT = FINISH["ART"], FINISH["ROOT"]
NAMES = {"tool_bench":"ShelterToolBench", "medical_bench":"ShelterMedicalBench",
         "water_collector":"ShelterCondensateCollector", "garden_tray":"ShelterHerbTray",
         "storage_crate":"ShelterStorageCrate", "generator_small":"ShelterPortableGenerator"}
PALETTE = {
    "oak":(142,103,64), "endgrain":(108,78,49), "weatherwood":(115,88,61), "iron":(70,66,62),
    "edge":(124,118,103), "rust":(125,82,51), "zinc":(157,157,141), "ochre":(193,151,72),
    "linen":(196,178,142), "mark":(139,66,45), "drum":(72,100,107), "glass":(106,80,51),
    "soil":(77,58,41), "leaf":(92,110,48), "sage":(126,143,71), "underleaf":(70,83,42)
}
SIZE = 512
CELL = SIZE//4
CHECK_ONLY = False


def write_bytes(path, data):
    """Do not modify a linked historical copy when regenerating owned art."""
    assert path.parent == ART
    if path.exists() and path.read_bytes() == data:
        return
    if CHECK_ONLY:
        raise ValueError(f"Generated asset differs: {path}")
    pending = path.with_name(path.name + "." + uuid.uuid4().hex + ".pending")
    try:
        pending.write_bytes(data)
        os.replace(pending, path)
    finally:
        if pending.exists():
            pending.unlink()


def write(path, content):
    write_bytes(path, content.encode("utf-8"))


def metadata(template, target, asset_guid, substitutions=()):
    text = re.sub(r"(?m)^guid: \w+", "guid: " + asset_guid, template.read_text())
    for old, new in substitutions:
        text = text.replace(old, new)
    write(target, text)


def guid(name):
    path=ART/(name+".meta")
    if path.exists():
        return re.search(r"(?m)^guid: (\w+)",path.read_text())[1]
    return uuid.uuid5(uuid.NAMESPACE_URL,"realm-of-ashes/personal-base/"+name).hex


def atlas():
    x,y=np.meshgrid((np.arange(CELL)+.5)/CELL,(np.arange(CELL)+.5)/CELL)
    out=np.empty((SIZE,SIZE,4),np.uint8)
    for idx,(kind,base) in enumerate(PALETTE.items()):
        rng=np.random.default_rng(537+idx)
        noise=rng.normal(0,.018,x.shape)
        if kind in ("oak","weatherwood","endgrain"):
            grain=y*36+.72*np.sin(x*9+y*12)+.38*np.sin(x*17+y*7)
            knot=np.hypot((x-.32)*3.1,(y-.61)*7.6)
            light=1+noise-.092*np.maximum(0,np.sin(grain*2*np.pi))**12
            light+=.069*np.cos(grain*.46)+.068*np.sin(knot*38)*np.exp(-knot*2.8)
            if kind=="endgrain":
                light=1+noise+.09*np.sin(knot*23+.8*np.cos(y*8))
        elif kind in ("linen","mark"):
            light=1+noise+.046*np.sin(16*y+4*np.cos(x*3))+.018*np.sin(216*x)*np.sin(189*y)
            light-=.1*(abs(x*2-1)**8+abs(y*2-1)**9)
        elif kind in ("leaf","sage","underleaf"):
            # Centre vein and uneven side veins remain visible at the nearest gameplay zoom.
            light=1+noise+.16*(1-y)-.09*abs(x*2-1)+.12*np.exp(-((x-.5)/.035)**2)
            light+=.05*np.maximum(0,np.cos(50*y+15*abs(x-.5)))**8
        elif kind=="soil":
            light=1+noise*2.4+.10*np.sin(x*24+y*4)*np.sin(y*27-x*3)
        else:
            mottling=np.sin(x*24+y*9)+np.cos(y*31-x*7)+.57*np.sin(x*73+y*48)
            light=1+noise+.035*mottling+.10*np.exp(-((y-.05)/.035)**2)
            light-=.095*(mottling>1.94)
        rgb=np.clip(np.asarray(base)*light[...,None],0,255).astype(np.uint8)
        rgba=np.zeros((CELL,CELL,4),np.uint8);rgba[:,:,:3]=rgb
        # Solid opaque finish; shader alpha encodes incandescent material only.
        j,i=divmod(idx,4)
        out[j*CELL:(j+1)*CELL,i*CELL:(i+1)*CELL]=rgba
    encoded = io.BytesIO()
    Image.fromarray(out).save(encoded, format="PNG", optimize=True)
    write_bytes(ART/"ShelterYardSupplies.png", encoded.getvalue())


def unit(v):
    return v/np.linalg.norm(v)


class Model:
    def __init__(self):
        self.vertices=[]
        self.indices=[]
        self.lookup={}

    def face(self,points,outward,material,uv=None):
        p=np.asarray(points,dtype=float)
        normal=unit(np.cross(p[1]-p[0],p[2]-p[0]))
        if np.dot(normal,outward)<0:
            normal=-normal
        if uv is None:
            axis=np.argmax(abs(normal));axes=[i for i in range(3) if i!=axis]
            if axis==0:axes=[2,1]
            elif axis==2:axes=[0,1]
            q=p[:,axes]
            uv=(q-q.min(axis=0))/np.maximum(np.ptp(q,axis=0),.001)
        row,col=divmod(list(PALETTE).index(material),4)
        ids=[]
        for v,(u,t) in zip(p,uv):
            uv2=((col*CELL+5+(CELL-10)*u)/SIZE,1-(row*CELL+5+(CELL-10)*t)/SIZE)
            key=struct.pack("<3f3f2f",*v,*normal,*uv2)
            if key not in self.lookup:
                self.lookup[key]=len(self.vertices);self.vertices.append(key)
            ids.append(self.lookup[key])
        for k in range(1,len(p)-1):
            a,b,c=0,k,k+1
            cross=np.cross(p[b]-p[a],p[c]-p[a])
            if np.dot(cross,cross)<1e-15:continue
            if np.dot(cross,normal)<0:b,c=c,b
            self.indices.extend([ids[a],ids[b],ids[c]])

    def board(self,x,y,z,w,h,d,material="oak",bevel=.008):
        """Bevel all top edges and the corner posts without increasing the outside dimensions."""
        b=min(bevel,w*.12,h*.22,d*.12)
        def rim(W,Y,D):
            c=min(b,W*.1,D*.1)
            return np.array([(x+a,Y,z+t) for a,t in [(-W+c,-D),(W-c,-D),(W,-D+c),(W,D-c),
                (W-c,D),(-W+c,D),(-W,D-c),(-W,-D+c)]])
        low=rim(w/2,y,d/2);mid=rim(w/2,y+h-b,d/2);high=rim(w/2-b,y+h,d/2-b)
        for a,B in [(low,mid),(mid,high)]:
            for i in range(8):
                k=(i+1)%8
                v=(a[i]+a[k])/2-[x,y,z];v[1]=0
                self.face([a[i],a[k],B[k],B[i]],v,material)
        self.face(high,[0,1,0],material)
        self.face(low,[0,-1,0],material)

    def tube(self,a,b,r,material="iron",sides=8,r2=None,cap=True):
        a=np.array(a,float);b=np.array(b,float)
        axis=unit(b-a)
        t=unit(np.cross(axis,[1,0,0] if abs(axis[0])<.8 else [0,1,0]));s=np.cross(axis,t)
        normals=[t*math.cos(math.tau*i/sides)+s*math.sin(math.tau*i/sides) for i in range(sides)]
        top=r if r2 is None else r2
        left=[a+n*r for n in normals];right=[b+n*top for n in normals]
        for i,n in enumerate(normals):
            k=(i+1)%sides
            self.face([left[i],left[k],right[k],right[i]],n+normals[k],material)
        if cap:
            self.face(left,-axis,material);self.face(right,axis,material)

    def post(self,x,z,y1,y2,r,material,sides=10,r2=None):
        self.tube((x,y1,z),(x,y2,z),r,material,sides,r2)


def crate(m,x,y,z,w,h,d,small=False):
    # Four horizontal side planks on cleats, a separate lid and oxidized wrapping bands.
    m.board(x,y,z,w*.90,h*.10,d*.92,"endgrain")
    m.board(x,y+h*.09,z,w*.975,h*.865,d*.975,"weatherwood")
    courses=1 if small else 3
    for j in range(courses):
        H=h*.47/courses
        for side in (-1,1):
            m.board(x,y+h*.12+j*H,z+side*d*.486,w*.97,H-.006,d*.026,"oak")
            if not small:
                m.board(x+side*w*.486,y+h*.12+j*H,z,w*.026,H-.006,d*.94,"weatherwood")
    m.board(x,y+h*.61,z,w*.99,h*.06,d*.99,"endgrain")
    lid_boards=1 if small else 3
    for j in range(lid_boards):
        m.board(x,y+h*.67,z+d*((j+.5)/lid_boards-.5),w,h*.31,d/lid_boards-.006,"oak")
    for sx in (-.31,.31):
        bx=x+sx*w
        m.board(bx,y+h*.963,z,w*.058,h*.037,d,"iron")
        for side in (-1,1):
            m.board(bx,y+h*.1,z+side*d*.5,w*.058,h*.865,.014,"iron")
            if not small:
                for yy in (.22,.80):
                    m.tube((bx,y+h*yy,z+side*(d*.5+.005)),(bx,y+h*yy,z+side*(d*.5+.017)),.019,"edge",6)
    m.board(x,y+h*.54,z-d*.506,w*.098,h*.22,.026,"iron")
    m.board(x,y+h*.58,z-d*.516,w*.060,h*.13,.030,"edge")


def table(m,workshop):
    w=2.18 if workshop else 1.96
    d=.99 if workshop else .865
    for x in (-1,1):
        for z in (-1,1):
            xx=x*(w/2-.09);zz=z*(d/2-.075)
            m.board(xx,0,zz,.104,.82,.103,"weatherwood" if workshop else "iron")
            m.board(xx,0,zz,.13,.061,.128,"iron")
        m.board(x*(w/2-.09),.19,0,.068,.089,d-.13,"weatherwood")
    for z in (-1,1):
        m.board(0,.704,z*(d/2-.064),w-.1,.11,.061,"weatherwood")
    for j in range(4):
        m.board(0,.797,(j-1.5)*d/4,w,.07,d/4-.006,"oak" if workshop else "edge")
    return .867


def spanner(m,x,y,z,scale,wall):
    """A long slim handle with an open jaw. Readable on both the rack and the top."""
    def P(a,b,depth):
        return (x+a*scale,y+b*scale,z+depth*scale) if wall else (x+a*scale,y+depth*scale,z+b*scale)
    for A,B,r in [((0,-.18),(0,.115),.019),((0,.113),(-.044,.159),.024),
                  ((-.044,.159),(-.038,.214),.019),((0,.113),(.044,.159),.024),
                  ((.044,.159),(.043,.195),.017)]:
        m.tube(P(*A,0),P(*B,0),r*scale,"edge",6)


def workbench(m):
    h=table(m,True)
    for j in range(3):
        m.board(0,.17,(j-1)*.245,1.92,.047,.24,"weatherwood")
    crate(m,.49,.217,.01,.59,.37,.43,True)
    crate(m,-.35,.217,.045,.70,.28,.44,True)
    for x in (-.97,.97):
        m.board(x,h,.405,.058,.99,.064,"iron")
    for j in range(3):
        m.board(0,h+.37+j*.18,.421,2.0,.177,.065,"weatherwood")
    m.board(0,h+.900,.401,2.04,.045,.097,"iron")
    m.board(0,h+.346,.401,2.04,.045,.097,"iron")
    for i,x in enumerate([-.64,-.33,-.02,.29,.61]):
        yy=h+.62+.018*math.sin(i*2.0)
        m.tube((x,yy+.185,.389),(x,yy+.185,.33),.024,"iron",6)
        spanner(m,x,yy,.329,.82+.07*(i%3),True)
    m.post(-.69,-.22,h,h+.052,.13,"iron")
    m.board(-.69,h+.05,-.205,.25,.155,.22,"drum")
    for z in (-.27,-.13):
        m.board(-.69,h+.197,z,.251,.069,.046,"edge")
    m.tube((-.69,h+.112,-.27),(-.69,h+.112,-.385),.027,"iron")
    m.tube((-.767,h+.06,-.385),(-.613,h+.164,-.385),.018,"edge")
    spanner(m,-.09,h+.026,-.02,.83,False)
    m.tube((.20,h+.032,-.25),(.60,h+.033,.028),.028,"weatherwood",8)
    m.tube((.54,h+.035,.102),(.648,h+.035,-.051),.057,"iron",6)
    workbench_use(m)
    working_ground(m,False)


def workbench_use(m):
    """Floor storage and cuttings stay below the shelf and within the native table bounds."""
    # Rough stock, visibly separate from the two closed boxes on the upper shelf.
    for x,y,z,w,d,material in [(-.42,.008,-.30,.86,.20,"weatherwood"),
                              (-.45,.043,-.33,.80,.17,"oak"),
                              (-.38,.076,-.31,.73,.14,"weatherwood")]:
        m.board(x,y,z,w,.028,d,material)
    m.board(-.58,.104,-.31,.10,.024,.24,"endgrain")

    # Open offcut bin, not another sealed storage chest. Its opening and contents
    # remain in the empty space below the existing 0.17m shelf.
    x,z,w,d=.59,-.32,.47,.30
    m.board(x,.008,z,w,.018,d,"endgrain")
    for side in (-1,1):
        m.board(x,.026,z+side*(d/2-.013),w,.078,.026,"weatherwood")
        m.board(x+side*(w/2-.014),.026,z,.028,.078,d-.04,"oak")
    for sx in (-1,1):
        for sz in (-1,1):
            m.board(x+sx*(w/2-.022),.024,z+sz*(d/2-.022),.033,.120,.033,"weatherwood")
    for xx,yy,zz,ww,dd in [(.48,.027,-.32,.19,.11),(.66,.051,-.30,.25,.08),
                            (.55,.076,-.35,.22,.065),(.70,.102,-.34,.15,.07)]:
        m.board(xx,yy,zz,ww,.024,dd,"oak")

    # A few broad curls/chips survive the game camera; no grass-like particle
    # field, loose GameObjects, extra material, collision or per-frame work.
    for i in range(12):
        x=-.37+i*.071
        z=-.459+.011*math.sin(i*2.17)
        a=i*2.39996
        direction=np.array([math.cos(a),0,math.sin(a)])
        side=np.array([-direction[2],0,direction[0]])
        center=np.array([x,.008,z])
        length=.035+.006*(i%3)
        width=.009+.002*(i%2)
        points=[center-direction*length*.5-side*width,
                center+direction*length*.45-side*width*.7,
                center+direction*length*.5+side*width+[0,.011,0],
                center-direction*length*.43+side*width*.7]
        for point in points:
            point[2]=max(-.486,point[2])
        m.face(points,[0,1,0],"endgrain" if i%3==0 else "oak")


def medical(m):
    h=table(m,False)
    # The cross is part of the rolled field dressing on both the front and the top.
    xs=[-.59,-.31,0,.31,.59]
    def point(x,k):
        fold=.016*math.sin(x*14+.8)
        return [(x,h+.012,.304),(x,h+.014,-.398),(x,h-.033,-.458+fold),
                (x,h-.405+.015*math.cos(x*12),-.461+fold)][k]
    for a,b in zip(xs,xs[1:]):
        for k in range(3):
            m.face([point(a,k),point(b,k),point(b,k+1),point(a,k+1)],(0,1,-.4) if k==0 else (0,0,-1),"linen")
    # Public-facing worn red-brown marking, large enough to survive mobile resolution.
    for yy,ww,hh in [(.616,.19,.061),(.555,.064,.062),(.678,.064,.062)]:
        m.board(0,yy,-.49,ww,hh,.009,"mark",.001)
    for xx,ww,dd in [(-.108,.114,.09),(0,.10,.32),(.108,.114,.09)]:
        m.board(xx,h+.015,-.088,ww,.005,dd,"mark",.001)
    m.board(-.69,h,-.034,.36,.044,.32,"zinc")
    for z in (-.153,.084):
        m.board(-.69,h+.044,z,.335,.02,.025,"edge")
    for x,z,r,hh in [(-.73,.22,.071,.24),(-.54,.23,.052,.156),(.33,.235,.056,.196)]:
        m.post(x,z,h,h+hh*.70,r,"glass",10);m.post(x,z,h+hh*.70,h+hh*.83,r,"glass",10,r*.53)
        m.post(x,z,h+hh*.83,h+hh*.96,r*.52,"glass",10);m.post(x,z,h+hh*.94,h+hh,r*.57,"linen",10)
    m.board(.67,h,.025,.42,.17,.275,"ochre")
    m.board(.67,h+.17,.025,.44,.037,.29,"endgrain")
    m.board(.67,h+.206,.025,.14,.063,.026,"iron")


def generator(m):
    # Native portable-generator envelope is 0.636 x 0.835 x 0.598 m.
    for x in (-.274,.274):
        for z in (-.307,.307):
            m.board(x,0,z,.08,.079,.112,"iron")
        path=[(x,.07,-.36),(x,.106,-.397),(x,.489,-.397),(x,.56,-.324),(x,.56,.312),(x,.49,.398),(x,.105,.398),(x,.07,.36),(x,.07,-.36)]
        for a,b in zip(path,path[1:]):m.tube(a,b,.023,"iron",8)
    for z in (-.34,.34):
        m.tube((-.275,.087,z),(.275,.087,z),.024,"iron")
    m.board(0,.093,0,.531,.063,.71,"iron")
    m.board(-.025,.142,.035,.422,.254,.37,"iron",.025)
    for k in range(5):
        m.board(-.014,.171+k*.039,.066,.456,.018,.293,"edge")
    m.tube((0,.262,-.153),(0,.262,-.34),.15,"iron",12)
    m.tube((0,.262,-.332),(0,.262,-.36),.081,"edge",12)
    m.board(0,.414,.003,.526,.119,.65,"ochre",.024)
    m.post(-.057,-.111,.527,.557,.054,"iron",10)
    m.board(.205,.293,-.15,.117,.108,.32,"ochre")
    for z in (-.23,-.14):
        m.tube((.256,.344,z),(.273,.344,z),.028,"iron")
    m.board(0,.205,.32,.31,.136,.1,"endgrain")


def storage(m):
    crate(m,0,0,0,1.455,.789,.80)


def water(m):
    # The original blue drum is retained at native scale from its prepared Unity mesh.
    section=mesh_section(ROOT/"MeshDetails.asset","SM_Prop_Barrel_Water_01_Far")
    rows=np.frombuffer(bytes.fromhex(re.search(r"_typelessdata: (\w+)",section)[1]),"<f4").reshape(-1,12)
    indices=np.frombuffer(bytes.fromhex(re.search(r"m_IndexBuffer: (\w+)",section)[1]),"<u2").reshape(-1,3)
    for ids in indices:
        pts=rows[ids,:3]+[-.13,.116,.016]
        m.face(pts,rows[ids,3:6].mean(axis=0),"iron" if np.max(pts[:,1])>1.145 else "drum")
    for z in (-.31,.34):
        m.board(-.13,0,z,1.025,.116,.118,"weatherwood")
    for yy in (.24,.71,1.09):
        m.post(-.13,.016,yy,yy+.026,.391,"iron",16)
    cx,cz=-.13,.016
    for j in range(6):
        a=math.tau*j/6
        def point(radius,h):return (cx+radius*math.cos(a),h,cz+radius*math.sin(a))
        m.tube(point(.41,.095),point(.6,1.71),.025,"iron")
        foot=point(.41,.095)
        m.post(foot[0],foot[2],0,.105,.067,"iron",8)
    # Sewn canvas funnel with inward-facing panels, rim binding and a central strainer.
    fan=12
    for i in range(fan):
        a,b=math.tau*i/fan,math.tau*(i+1)/fan
        def point(angle,r,h):return (cx+r*math.cos(angle),h,cz+r*math.sin(angle))
        lower=[point(k,.088,1.165) for k in (a,b)]
        upper=[point(k,.607,1.745-.014*(idx%2)) for idx,k in ((i,a),(i+1,b))]
        mid=[point(k,.346,1.424-.006*(idx%2)) for idx,k in ((i,a),(i+1,b))]
        material="linen"
        for lo,hi in [(lower,mid),(mid,upper)]:
            p=[lo[0],lo[1],hi[1],hi[0]]
            m.face(p,(-math.cos(a),1,-math.sin(a)),material)
            m.face(p,(math.cos(a),-.4,math.sin(a)),"weatherwood")
        m.tube(upper[0],upper[1],.018,"iron",6)
    m.post(cx,cz,1.161,1.178,.081,"iron",12)
    m.tube((cx,.419,-.336),(cx,.419,-.47),.035,"rust")
    m.tube((cx,.419,-.47),(cx,.36,-.47),.033,"edge")
    m.tube((cx-.065,.455,-.425),(cx+.065,.455,-.425),.016,"mark",6)
    # Open galvanized pail beside the tap; both are picked up within the same footprint.
    px,pz=.49,-.405
    for i in range(10):
        a,b=math.tau*i/10,math.tau*(i+1)/10
        P=lambda angle,r,h:(px+r*math.cos(angle),h,pz+r*math.sin(angle))
        p=[P(a,.128,.006),P(b,.128,.006),P(b,.161,.251),P(a,.161,.251)]
        m.face(p,(math.cos(a),0,math.sin(a)),"zinc");m.face(p,(-math.cos(a),0,-math.sin(a)),"edge")
    m.post(px,pz,0,.013,.128,"iron",10)
    water_use(m,px,pz)
    working_ground(m,True)


def mesh_section(path,name):
    """Read the selected drum, not the entire 94MB shared mesh bank into RAM."""
    found=False
    lines=[]
    with path.open(encoding="utf-8") as source:
        for line in source:
            if found and line.startswith("--- !u!"):
                break
            if found:
                lines.append(line)
            elif line.strip()=="m_Name: "+name:
                found=True
    if not found:
        raise ValueError("Missing native mesh "+name)
    return "".join(lines)


def water_use(m,px,pz):
    """Clarify the existing second vessel and its damp working spot, inside old bounds."""
    # Rolled rim and a wire bail: preserve the existing pail's body and diameter.
    for i in range(10):
        a,b=math.tau*i/10,math.tau*(i+1)/10
        A=(px+.153*math.cos(a),.251,pz+.153*math.sin(a))
        B=(px+.153*math.cos(b),.251,pz+.153*math.sin(b))
        m.tube(A,B,.007,"zinc",6,cap=False)
    for i in range(8):
        a,b=math.pi*i/8,math.pi*(i+1)/8
        A=(px,.251+.139*math.sin(a),pz+.145*math.cos(a))
        B=(px,.251+.139*math.sin(b),pz+.145*math.cos(b))
        m.tube(A,B,.008,"edge",6,cap=False)

    # Quiet, irregular wet soil, not a blue decal or a broad replacement floor.
    # The tap-to-pail trail is attached to this mesh and rotates/moves with it.
    outline=[(-.28,-.43),(-.16,-.414),(-.02,-.455),(.15,-.434),(.28,-.442),
             (.37,-.46),(.57,-.49),(.56,-.553),(.36,-.568),(.22,-.58),
             (.07,-.55),(-.12,-.585),(-.25,-.54)]
    center=np.array([.12,.008,-.505])
    edge=[np.array([x,.0035,z]) for x,z in outline]
    inner=[center+(p-center)*.73 for p in edge]
    for i,p in enumerate(edge):
        k=(i+1)%len(edge)
        m.face([center,inner[i],inner[k]],[0,1,0],"soil")
        m.face([inner[i],p,edge[k],inner[k]],[0,1,0],"rust")
    for x,z,r,h in [(.38,-.559,.028,.020),(.61,-.48,.025,.018),(.57,-.19,.032,.025),
                     (.19,-.563,.024,.019),(-.19,-.54,.032,.023),(-.32,-.42,.027,.018),
                     (.05,-.28,.028,.020)]:
        ring=[np.array([x+r*math.cos(a),.004,z+r*.72*math.sin(a)])
              for a in (0,math.pi/2,math.pi,math.pi*1.5)]
        tip=np.array([x+r*.12,h,z-r*.13])
        for i,p in enumerate(ring):
            m.face([p,ring[(i+1)%4],tip],p-[x,0,z],"edge")


def working_ground(m,wet):
    """Visible movable working apron, without scaling or recentering the original furniture."""
    native=np.frombuffer(b"".join(m.vertices),"<f4").reshape(-1,8)[:,:3]
    low,high=native.min(0),native.max(0)
    m.contact_bounds=(low.copy(),high.copy())
    center=(low+high)*.5
    cx,cz=float(center[0]),float(center[2])
    # Ground-only dressing may use the authored placement rectangle. Opposite
    # cardinal points keep the original centre; feet at y=0 keep grounding exact.
    rx,rz=(.92,.90) if wet else (1.18,.64)
    outer=[];inner=[]
    for i in range(32):
        a=math.tau*i/32
        radius=1 if i%8==0 else .84+.12*(.5+.5*math.sin(i*2.73+.6*math.cos(i*.61)))
        outer.append(np.array([cx+rx*radius*math.cos(a),.014,cz+rz*radius*math.sin(a)]))
        inner.append(np.array([cx+rx*.74*math.cos(a),.022,cz+rz*.72*math.sin(a)-(.08 if wet else .015)]))
    middle=np.array([cx,.024,cz-(.08 if wet else .015)])
    for i,p in enumerate(outer):
        k=(i+1)%len(outer)
        m.face([middle,inner[i],inner[k]],[0,1,0],"soil")
        m.face([inner[i],p,outer[k],inner[k]],[0,1,0],"rust")
    if wet:
        # Drainage stones and damp lobes remain outside the drum/wood supports,
        # rather than disappearing beneath the old 0.009m contact shade.
        stones=[(-.61,-.51,.052),(-.38,-.71,.045),(-.13,-.78,.056),(.13,-.76,.044),
                (.38,-.66,.050),(.63,-.44,.044),(.72,-.16,.045),(-.73,-.18,.046)]
    else:
        # A short, uneven duckboard working strip on the exposed front edge.
        for x,z,w,d in [(-.82,-.545,.43,.12),(-.29,-.565,.48,.13),
                         (.27,-.555,.44,.12),(.78,-.535,.42,.11)]:
            m.board(x,.025,z,w,.025,d,"weatherwood" if x<0 else "oak")
        for i in range(8):
            x=-.92+i*.25;z=-.595+.016*math.sin(i*2.1)
            m.face([(x-.055,.026,z-.008),(x+.065,.028,z-.005),
                    (x+.044,.034,z+.013),(x-.043,.026,z+.012)],
                   [0,1,0],"oak" if i%2 else "endgrain")
        stones=[(-1.08,-.34,.035),(1.08,-.33,.033),(-.9,.38,.030),(.94,.36,.034)]
    for x,z,r in stones:
        base=[np.array([cx+x+r*math.cos(a),.017,cz+z+r*.72*math.sin(a)])
              for a in (0,math.pi/2,math.pi,math.pi*1.5)]
        tip=np.array([cx+x+r*.14,.04,cz+z-r*.11])
        for i,p in enumerate(base):
            m.face([p,base[(i+1)%4],tip],p-[cx+x,0,cz+z],"edge")


def garden(m):
    rng=random.Random(2481)
    # Rounded ends and substantial boards contain the soil without changing the planting footprint.
    outline=[(-1.47,-.61),(-1.17,-.932),(.92,-.932),(1.46,-.614),(1.46,.54),(1.09,.93),(-1.08,.93),(-1.47,.61)]
    soil=[]
    for i,(x,z) in enumerate(outline):
        X,Z=outline[(i+1)%len(outline)]
        d=unit(np.array([X-x,0,Z-z]));n=np.array([d[2],0,-d[0]])
        a=np.array([x,0,z]);b=np.array([X,0,Z])
        for k in range(2):
            low=.024+k*.144;hi=low+.137
            m.face([a+[0,low,0],b+[0,low,0],b+[0,hi,0],a+[0,hi,0]],n,"weatherwood" if k==0 else "oak")
            m.face([a+[0,hi,0],b+[0,hi,0],b-.068*n+[0,hi,0],a-.068*n+[0,hi,0]],[0,1,0],"endgrain")
        m.board(x*.964,0,z*.961,.094,.405,.093,"weatherwood")
        soil.append((x*.962,.252+rng.random()*.015,z*.96))
    for i,p in enumerate(soil):
        m.face([(0,.303,0),p,soil[(i+1)%len(soil)]],[0,1,0],"soil")
    def herbs(x,z,height,radius,species):
        for j in range(7):
            a=j*2.39996+rng.uniform(-.23,.23)
            reach=np.array([math.cos(a),0,math.sin(a)]);side=np.array([-reach[2],0,reach[0]])
            inner=j>4
            length=radius*rng.uniform(.87,1.11)*(.64 if inner else 1)
            h=height*rng.uniform(.86,1.13)*(1 if inner else .68)
            width=radius*(.38 if species else .29)*rng.uniform(.84,1.16)
            base=np.array([x,.283,z]);center=base+reach*length*.54+[0,h*.89,0];tip=base+reach*length+[0,h*.78,0]
            for sign in (-1,1):
                shoulder=center+sign*side*width-[0,.024,0]
                low=base+reach*length*.25+side*sign*width*.50+[0,h*.49,0]
                upper=base+reach*length*.81+side*sign*width*.73+[0,h*.92,0]
                mat="sage" if (j%3==0 or (species and sign==1)) else "leaf"
                for p,uv in [([base,low,shoulder,center],[(.5,1),(0,.74),(0,.47),(.5,.47)]),
                             ([center,shoulder,upper,tip],[(.5,.47),(0,.47),(.13,.24),(.5,0)])]:
                    m.face(p,[0,1,0],mat,uv);m.face(p,[0,-1,0],"underleaf",uv)
    for x,z,h,r,s in [(-1.05,-.36,.33,.32,1),(-.41,-.52,.44,.31,0),(.31,-.48,.31,.33,1),
                      (.91,-.25,.39,.28,0),(-.91,.31,.56,.36,0),(-.28,.24,.72,.39,1),
                      (.36,.31,.52,.37,0),(.94,.34,.33,.28,1),(.08,-.04,.37,.26,0)]:
        herbs(x,z,h,r,s)



def workbench_groundblend(m):
    """One low, non-colliding child: exposed working ground beyond the tabletop."""
    # Front and rear soil patches share opposite cardinal bounds. Their symmetry
    # keeps CreateGrounded's combined renderer centre exactly at the old origin.
    for sign in (-1, 1):
        outer = []
        inner = []
        for i in range(24):
            angle = math.tau * i / 24
            radius = 1 if i % 6 == 0 else .87 + .09 * (.5 + .5 * math.sin(i * 2.31))
            outer.append(np.array([1.16 * radius * math.cos(angle), .012,
                                   sign * (.96 + .38 * radius * math.sin(angle))]))
            inner.append(np.array([1.04 * math.cos(angle), .019,
                                   sign * (.96 + .30 * math.sin(angle))]))
        middle = np.array([0, .021, sign * .96])
        for i, point in enumerate(outer):
            next_index = (i + 1) % len(outer)
            m.face([middle, inner[i], inner[next_index]], [0, 1, 0], "soil")
            m.face([inner[i], point, outer[next_index], inner[next_index]], [0, 1, 0], "rust")

    # Loose, substantial offcuts on the working side, clear of the furniture's
    # projected front edge. These are not a platform or a replacement collider.
    for x, z, width, depth in [(-.78, -.88, .44, .26), (-.25, -.96, .49, .28),
                                (.29, -.90, .45, .25), (.79, -1.00, .43, .25)]:
        m.board(x, .018, z, width, .028, depth, "weatherwood")
        # A broad, fresh exposed cut, using the existing palette/atlas.
        end = x + width / 2 + .0005
        m.face([(end, .020, z - depth * .43), (end, .043, z - depth * .43),
                (end, .043, z + depth * .43), (end, .020, z + depth * .43)],
               [1, 0, 0], "oak")
    for i in range(14):
        x = -.95 + i * .145
        z = -1.13 + .055 * math.sin(i * 2.17)
        length = .12 + .05 * (i % 3)
        m.face([(x - length / 2, .021, z - .018), (x + length / 2, .024, z - .015),
                (x + length * .31, .038, z + .025), (x - length * .37, .023, z + .019)],
               [0, 1, 0], "ochre" if i % 4 == 0 else "oak")


def groundblend_prefab(prefab, mesh_guid, material_guid):
    """Append one explicitly named renderer; leave all original components intact."""
    assert "GroundBlend" not in prefab
    prefab = prefab.replace("  m_Children:\n  - {fileID: 93002}",
                            "  m_Children:\n  - {fileID: 93002}\n  - {fileID: 94002}", 1)
    marker = "--- !u!23 &23320383736939458"
    renderer = prefab[prefab.index(marker):prefab.index("--- !u!33 &33414143141593694")]
    renderer = renderer.replace("&23320383736939458", "&94003").replace("{fileID: 1762450614453468}", "{fileID: 94001}")
    renderer = renderer.replace("m_CastShadows: 1", "m_CastShadows: 0")
    renderer = renderer.replace("m_LightProbeUsage: 1", "m_LightProbeUsage: 0")
    renderer = renderer.replace("m_ReflectionProbeUsage: 1", "m_ReflectionProbeUsage: 0")
    return prefab + f"""--- !u!1 &94001
GameObject:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  serializedVersion: 5
  m_Component:
  - component: {{fileID: 94002}}
  - component: {{fileID: 94003}}
  - component: {{fileID: 94004}}
  m_Layer: 0
  m_Name: GroundBlend_WorkbenchUse
  m_TagString: Untagged
  m_Icon: {{fileID: 0}}
  m_NavMeshLayer: 0
  m_StaticEditorFlags: 0
  m_IsActive: 1
--- !u!4 &94002
Transform:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: 94001}}
  m_LocalRotation: {{x: 0, y: 0, z: 0, w: 1}}
  m_LocalPosition: {{x: 0, y: 0, z: 0}}
  m_LocalScale: {{x: 1, y: 1, z: 1}}
  m_Children: []
  m_Father: {{fileID: 4443806456524942}}
  m_RootOrder: 1
  m_LocalEulerAnglesHint: {{x: 0, y: 0, z: 0}}
""" + renderer + f"""--- !u!33 &94004
MeshFilter:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: 94001}}
  m_Mesh: {{fileID: 4300000, guid: {mesh_guid}, type: 2}}
"""

def geometry(mesh,name,ground_detail=False):
    template=(ART/"ShelterFieldCot.asset").read_text()
    text=template.replace("m_Name: ShelterFieldCot","m_Name: "+name,1)
    text=FINISH["set_channels"](text,{0:(0,0,3),1:(12,0,3),5:(24,0,2)})
    raw=b"".join(mesh.vertices)
    v=np.frombuffer(raw,"<f4").reshape(-1,8)
    lo=v[:,:3].min(axis=0);hi=v[:,:3].max(axis=0)
    assert np.isfinite(v).all() and len(mesh.vertices)<65536
    assert (.01 <= lo[1] <= hi[1] <= .055) if ground_detail else abs(lo[1])<.001
    for field,value in [("indexCount",len(mesh.indices)),("vertexCount",len(v)),("m_VertexCount",len(v)),
                        ("m_IndexBuffer",np.array(mesh.indices,"<u2").tobytes().hex()),("m_DataSize",len(raw)),("_typelessdata",raw.hex())]:
        text=FINISH["replace_field"](text,field,value)
    for field,vector in [("m_Center",(lo+hi)/2),("m_Extent",(hi-lo)/2)]:
        text=re.sub(field+r": \{[^}]+\}",field+": {"+", ".join(f"{axis}: {n:.8g}" for axis,n in zip("xyz",vector))+"}",text)
    write(ART/(name+".asset"),text);return lo,hi


def main():
    global CHECK_ONLY
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--objects",nargs="+",choices=NAMES,default=list(NAMES))
    parser.add_argument("--check",action="store_true",help="Validate deterministic output without writing assets")
    args=parser.parse_args()
    CHECK_ONLY=args.check
    atlas()
    texture_guid=guid("ShelterYardSupplies.png")
    metadata(ART/"ShelterFurnitureFinish.png.meta",ART/"ShelterYardSupplies.png.meta",texture_guid)
    finish_mat=(ART/"ShelterFurnitureFinish.mat").read_text().replace("m_Name: ShelterFurnitureFinish","m_Name: ShelterYardSupplies").replace(FINISH["GUIDS"]["texture"],texture_guid)
    write(ART/"ShelterYardSupplies.mat",finish_mat)
    mat_guid=guid("ShelterYardSupplies.mat")
    metadata(ART/"ShelterFurnitureFinish.mat.meta",ART/"ShelterYardSupplies.mat.meta",mat_guid)
    template=(ART/"bed_fold.prefab").read_text()
    models=[workbench,medical,water,garden,storage,generator]
    footprints={o["id"]:o["size"] for o in json.loads((Path(__file__).resolve().parents[1]/"data/kromka/base-building.json").read_text(encoding="utf8"))["objects"]}
    for (key,name),author in zip(NAMES.items(),models):
        if key not in args.objects:
            continue
        mesh=Model();author(mesh);low,high=geometry(mesh,name)
        assert all((high-low)[[0,2]]<=np.array(footprints[key])+.0001),(key,low,high)
        meshid=guid(name+".asset")
        metadata(ART/"ShelterFieldCot.asset.meta",ART/(name+".asset.meta"),meshid)
        prefab=template.replace("m_Name: bed_fold","m_Name: "+key,1)
        prefab=prefab.replace("1642f819988e45adac164b956b113224",meshid).replace(FINISH["GUIDS"]["finish"],mat_guid)
        # The authored contact mesh is cosmetic. Fit it within this object's visual envelope.
        before,shade=prefab.split("--- !u!1 &93001",1)
        # Reuse the single occlusion patch from the lamp, centered under the object's bounds.
        shade=shade.replace(FINISH["GUIDS"]["bed_fold"],FINISH["GUIDS"]["lamp_cage"])
        contact_low,contact_high=getattr(mesh,"contact_bounds",(low,high))
        half=(contact_high-contact_low)/2;center=(contact_high+contact_low)/2
        shade=shade.replace("m_LocalScale: {x: 1, y: 1, z: 1}",f"m_LocalScale: {{x: {half[0]/.346:.7f}, y: 1, z: {half[2]/.346:.7f}}}")
        shade=shade.replace("m_LocalPosition: {x: 0, y: 0, z: 0}",f"m_LocalPosition: {{x: {center[0]:.7f}, y: 0, z: {center[2]:.7f}}}")
        prefab = before+"--- !u!1 &93001"+shade
        if key == "tool_bench":
            ground_name = "ShelterToolBenchGroundBlend"
            ground = Model()
            workbench_groundblend(ground)
            ground_low,ground_high = geometry(ground,ground_name,ground_detail=True)
            assert np.allclose((ground_low+ground_high)[[0,2]],0,atol=.000001)
            assert all((ground_high-ground_low)[[0,2]] <= [2.5,2.70])
            ground_guid = guid(ground_name+".asset")
            metadata(ART/"ShelterFieldCot.asset.meta",ART/(ground_name+".asset.meta"),ground_guid)
            prefab = groundblend_prefab(prefab,ground_guid,mat_guid)
        write(ART/(key+".prefab"),prefab)
        metadata(ART/"bed_fold.prefab.meta",ART/(key+".prefab.meta"),guid(key+".prefab"))
        print(f"{key}: {(high-low).round(3)} m, {len(mesh.indices)//3} triangles")


if __name__=="__main__":
    main()
