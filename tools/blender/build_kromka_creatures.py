"""Original faceted Kromka creatures, in metres, facing -Y (glTF +Z).

Rebuild with Blender 4.5 LTS --background --python this_file -- --root REPO.
Four creature surfaces and actions are authored here; Burned delegates to the
Polygon adaptation, Listener, Dustling and Rykhlyak to their reference-derived
builders. Concept PNGs are references, never planes
standing in for geometry. Old approved assets survive.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import sys

import bpy
from mathutils import Matrix, Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_unified_radscorpion_review import (
    MeshBuilder, MATERIAL_ORDER, clear_scene, create_box_uv, reset_pose,
    lock_action_ground_contact, mesh_statistics, maximum_influences,
)

SPECIES = ("listener", "mourner", "fold", "gari", "rykhlyak", "dustling", "lantern", "burned")
LABELS = ("Слухач", "Плакальщик", "Складень", "Гарь", "Рыхляк", "Пыльник", "Фонарник", "Выжженный")
ACTIONS = ("idle", "walk", "run", "attack", "hurt", "death")
PALETTES = {
    "listener": [(0.21,.27,.29),(.32,.39,.40),(.10,.14,.16),(.16,.12,.14),(.035,.045,.05),(.09,.10,.10),(.3,.18,.18)],
    "mourner": [(.045,.043,.065),(.10,.075,.14),(.16,.105,.18),(.035,.03,.04),(.15,.13,.14),(.60,.38,.09),(.29,.13,.20)],
    "fold": [(.33,.27,.30),(.44,.36,.38),(.22,.16,.20),(.29,.22,.25),(.15,.11,.13),(.05,.04,.045),(.42,.24,.27)],
    "gari": [(.20,.16,.13),(.055,.055,.052),(.34,.27,.20),(.14,.105,.08),(.065,.055,.045),(.63,.36,.08),(.32,.21,.14)],
    "rykhlyak": [(.22,.16,.12),(.62,.56,.40),(.31,.235,.16),(.12,.08,.06),(.79,.73,.56),(.31,.14,.055),(.36,.27,.17)],
    "dustling": [(.31,.205,.09),(.48,.34,.16),(.19,.14,.07),(.105,.085,.045),(.13,.105,.065),(.38,.18,.055),(.40,.27,.12)],
    "lantern": [(.28,.20,.13),(.41,.30,.18),(.53,.40,.26),(.14,.10,.065),(.09,.07,.05),(.12,.35,.33),(.12,.80,.74)],
    "burned": [(.07,.06,.055),(.16,.13,.11),(.045,.042,.04),(.085,.09,.075),(.025,.022,.02),(.25,.14,.065),(.8,.20,.035)],
}


class Creature:
    def __init__(self, species):
        self.species = species
        self.mesh = MeshBuilder()
        self.bones = [("root", (0,0,0), (0,0,.18), None),
                      ("body", (0,0,.45), (0,0,.85), "root")]
        self.legs = []

    def bone(self, name, a, b, parent="body"):
        self.bones.append((name, tuple(a), tuple(b), parent))
        return name

    def tube(self, points, radii, bone="body", material="carapace", weights=None, sides=10):
        self.mesh.append_tube(points, radii, weights or [{bone:1}]*len(points), material,
                              sides=sides, organic_variation=.08)

    def oval(self, center, radius, bone="body", material="carapace", sides=12, rings=5):
        self.mesh.append_ellipsoid(center, radius, {bone:1}, material, sides=sides, rings=rings)

    def body(self, rows):
        # Each row is longitudinal y, half-width, centre height, half-height.
        self.tube([(0,y,z) for y,w,z,h in rows], [(w,h) for y,w,z,h in rows], sides=14)

    def spike(self, a, b, width, bone="body", material="plate"):
        a,b = Vector(a),Vector(b)
        self.tube([a, a.lerp(b,.35), a.lerp(b,.78), b],
                  [width,width*.84,width*.36,.002], bone,material,sides=6)

    def head(self, pos, radius, muzzle, ear_kind=None):
        x,y,z = pos
        self.bone("head", (0,y+.12,z-.08), (0,y-.15,z+.05))
        self.oval(pos,radius,"head",sides=14,rings=6)
        my,mz,mw = muzzle
        self.tube([(0,y-.05,z-.06),(0,my+.1,mz+.05),(0,my,mz)],
                  [(radius[0]*.8,radius[2]*.6),(mw,.09),(mw*.8,.065)],"head",sides=10)
        self.bone("jaw",(0,y-.10,z-.13),(0,my,mz-.08),"head")
        self.tube([(0,y-.13,z-.17),(0,my+.04,mz-.085)],
                  [(radius[0]*.62,.06),(mw*.75,.035)],"jaw","joint")
        for sign in (-1,1):
            if self.species != "listener":
                self.oval((sign*radius[0]*.72,y-.17,z+.045),(.027,.033,.013),"head","eye",8,3)
                self.tube([(sign*radius[0]*.55,y-.21,z+.075),(sign*radius[0]*.85,y-.13,z+.085)],
                          [.025,.018],"head","plate",sides=6)
            if ear_kind == "hound":
                self.tube([(sign*.16,y+.02,z+.15),(sign*.21,y+.08,z+.40),(sign*.26,y+.12,z+.58)],
                          [(.105,.09),(.07,.04),.003],"head","carapace",sides=6)
            elif ear_kind == "boar":
                self.tube([(sign*.23,y+.10,z+.12),(sign*.36,y+.19,z+.29),(sign*.42,y+.26,z+.28)],
                          [(.11,.08),(.10,.045),.002],"head","ventral",sides=6)

    def leg(self, name, hip, knee, ankle, toe, width=.12, toes=3, hoof=False):
        hip,knee,ankle,toe = map(Vector,(hip,knee,ankle,toe))
        upper=self.bone(name+"_upper",hip,knee)
        lower=self.bone(name+"_lower",knee,ankle,upper)
        foot=self.bone(name+"_foot",ankle,toe,lower)
        points=[hip,hip.lerp(knee,.28),hip.lerp(knee,.78),knee,knee.lerp(ankle,.35),knee.lerp(ankle,.8),ankle]
        weights=[{upper:1}]*3+[{upper:.45,lower:.55}]+[{lower:1}]*3
        self.tube(points,[width,width*1.03,width*.70,width*.66,width*.66,width*.40,width*.35],
                  weights=weights,sides=8)
        self.tube([ankle,ankle.lerp(toe,.35),toe],[width*.4,(width*.8,.065),(width*.65,.035)],
                  foot,"joint",sides=8)
        for i in range(2 if hoof else toes):
            dx=(i-(1 if hoof else toes-1)/2)*width*.46
            a=toe+Vector((dx,.025,.005))
            self.tube([a,a+Vector((0,-.07,.015)),a+Vector((0,-.12,-.005))],
                      [(.04 if hoof else .025,.035),(.035,.025),.003],foot,"claw",sides=6)
        self.legs.append((name,hip,knee,ankle,toe))

    def quad(self, front_y, rear_y, top, spread, bulk, hoof=False):
        for j,y in enumerate((front_y,rear_y)):
            for s in (-1,1):
                knee_y=y+(.09 if j==0 else -.20)
                self.leg(f"leg{j}_{'l' if s<0 else 'r'}",(s*spread,y,top),
                         (s*(spread+.07),knee_y,top*.49),
                         (s*(spread+.06),y+.11,.13),(s*(spread+.06),y-.06,.065),bulk,hoof=hoof)

    def tail(self, points, radii):
        self.bone("tail",points[0],points[-1])
        self.tube(points,radii,"tail","carapace",sides=8)


def quadruped(c):
    s=c.species
    if s=="gari":
        c.body([(.86,.06,.79,.08),(.63,.24,.89,.28),(.22,.22,.93,.23),(-.26,.31,1.0,.37),(-.63,.23,1.06,.29)])
        c.quad(-.48,.52,.89,.22,.105)
        c.head((0,-.82,1.14),(.22,.29,.23),(-1.28,1.02,.095),"hound")
        c.tail([(0,.72,.85),(0,1.02,.7),(0,1.30,.57),(0,1.52,.64)],[.12,.11,.075,.005])
        for y,h in ((-.68,.34),(-.44,.40),(-.20,.37),(.04,.30),(.28,.21),(.52,.16)):
            # Swept keratin scutes: broad roots, ridged triangular silhouette.
            c.tube([(0,y,1.18),(0,y+.08,1.18+h),(0,y+.23,1.23)],
                   [(.13,.13),(.027,.09),.003],material="plate",sides=6)
        for sign in (-1,1):
            for i in range(3): c.spike((sign*.19,-.53+i*.13,1.08),(sign*.30,-.25+i*.13,1.29),.065)
    elif s=="listener":
        c.body([(.67,.08,.64,.08),(.45,.28,.72,.27),(.12,.23,.73,.25),(-.26,.34,.78,.32),(-.60,.25,.82,.23)])
        c.quad(-.46,.42,.74,.26,.115)
        c.head((0,-.82,.86),(.26,.30,.23),(-1.18,.75,.13))
        c.tail([(0,.56,.70),(0,.88,.63),(0,1.03,.66)],[.09,.055,.003])
        # Open ear cups with a rolled rim, interior and visible throat; not cylinders.
        for sign in (-1,1):
            name=c.bone("ear_l" if sign<0 else "ear_r",(sign*.18,-.72,.97),(sign*.54,-.68,1.29),"head")
            rings=[]
            for radius,depth in ((.07,.10),(.22,.04),(.33,-.02),(.35,-.045),(.29,-.07),(.16,-.035),(.035,.045)):
                ring=[]
                for i in range(14):
                    a=i*2*math.pi/14
                    # Pointed upper lobe and narrower root, with a sealed dark
                    # floor: a biological pinna rather than a torus/dish prop.
                    taper=.72+.28*max(0,math.sin(a))
                    p=(sign*(.35+radius*math.cos(a)*.8*taper),-.77+depth,
                       1.13+radius*math.sin(a)*(1.34 if math.sin(a)>0 else .82))
                    ring.append(c.mesh.add_vertex(p,{name:1}))
                rings.append(ring)
            for j in range(len(rings)-1):
                for i in range(14): c.mesh.add_face((rings[j][i],rings[j][(i+1)%14],rings[j+1][(i+1)%14],rings[j+1][i]),"ventral" if j>=3 else "carapace")
            c.mesh.add_face(tuple(reversed(rings[-1])),"joint")
            for i in range(3): c.spike((sign*.18,-1.01,.81+i*.045),(sign*.27,-1.09,.82+i*.045),.025,"head","ventral")
    elif s=="rykhlyak":
        c.body([(.9,.11,.70,.13),(.65,.40,.78,.43),(.20,.48,.84,.48),(-.35,.49,.86,.48),(-.72,.33,.80,.33)])
        c.quad(-.47,.58,.62,.35,.155,True)
        c.head((0,-.91,.74),(.35,.34,.31),(-1.38,.58,.22),"boar")
        for sign in (-1,1):
            c.tube([(sign*.24,-1.14,.49),(sign*.35,-1.24,.51),(sign*.39,-1.28,.69),(sign*.34,-1.24,.81)],
                   [.08,.065,.04,.001],"head","claw",sides=8)
        # Shield in fitted overlapping segments; seams read as natural cracks.
        for y,z,w in ((-.77,1.01,.39),(-.49,1.17,.48),(-.18,1.24,.44),(.14,1.25,.38)):
            c.tube([(0,y-.13,z-.06),(0,y,z+.05),(0,y+.15,z-.01)],[(w*.8,.06),(w,.10),(w*.88,.06)],material="plate",sides=10)
        for i in range(8):
            y=-.3+i*.145
            c.spike((0,y,1.20),(0,y+.09,1.47-i*.025),.075,material="carapace")
        c.tail([(0,.86,.77),(.11,1.04,.75),(.10,1.16,.83)],[.045,.028,.004])
    elif s=="lantern":
        c.body([(.75,.09,1.12,.12),(.50,.29,1.19,.29),(.05,.27,1.19,.31),(-.35,.30,1.25,.34),(-.58,.20,1.38,.28)])
        c.quad(-.4,.48,1.13,.22,.075,True)
        c.tube([(0,-.48,1.30),(0,-.62,1.63),(0,-.66,1.86)],[(.2,.24),(.15,.20),(.14,.17)])
        c.head((0,-.74,1.91),(.16,.23,.22),(-1.06,1.78,.11))
        c.tail([(0,.65,1.23),(0,.92,1.12),(0,1.03,1.06)],[.09,.06,.004])
        for sign in (-1,1):
            c.tube([(sign*.12,-.65,2.0),(sign*.35,-.58,2.09),(sign*.48,-.57,2.05)],
                   [.075,(.09,.04),.002],"head","ventral",sides=8)
        for i,(x,z) in enumerate(((-.43,2.30),(0,2.63),(.43,2.30))):
            name=c.bone(f"symbiont{i}",(0,-.68,2.02),(x,-.76,z),"head")
            c.tube([(0,-.68,2.02),(x*.55,-.62,z-.05),(x,-.66,z+.1),(x,-.79,z+.09),(x,-.85,z-.06)],
                   [.055,.045,.033,.022,.013],name,"plate",sides=7)
            c.oval((x,-.85,z-.16),(.10,.09,.15),name,"venom",10,5)
            for sign in (-1,1):
                c.spike((x*.55,-.62,z-.05),(x*.55+sign*.08,-.6,z+.03),.028,name,"plate")


def fold(c):
    base=[(-.64,.38,1.1,.36),(-.28,.56,1.12,.57),(.12,.51,.99,.56),(.46,.40,.84,.40),(.7,.15,.73,.16)]
    rows=[]
    for i in range(39):
        y=-.64+i*1.34/38
        a,b=next(((a,b) for a,b in zip(base,base[1:]) if a[0]-1e-6<=y<=b[0]+1e-6),(base[-2],base[-1]))
        t=(y-a[0])/(b[0]-a[0]); ripple=.035*math.sin(i*1.72)
        rows.append((y,a[1]*(1-t)+b[1]*t+ripple,a[2]*(1-t)+b[2]*t,a[3]*(1-t)+b[3]*t+ripple))
    c.body(rows)
    # Unequal heavy forearms and compact haunches; fingers carry the weight.
    for sign in (-1,1):
        c.leg("arm_l" if sign<0 else "arm_r",(sign*.43,-.35,1.03),
              (sign*.68,-.44,.53),(sign*.64,-.82,.14),(sign*.65,-1.03,.075),.235,4)
        c.leg("leg_l" if sign<0 else "leg_r",(sign*.33,.40,.74),
              (sign*.49,.61,.36),(sign*.44,.42,.13),(sign*.44,.20,.065),.16,3)
    c.bone("head",(0,-.55,1.11),(0,-.83,1.30))
    c.oval((0,-.69,1.23),(.34,.27,.32),"head",sides=14,rings=6)
    c.bone("jaw",(0,-.84,1.1),(0,-.98,1.1),"head")
    c.tube([(0,-.945,1.34),(0,-.99,1.21),(0,-.96,1.07)],
           [(.035,.035),(.018,.03),.004],"jaw","joint",sides=6)
    # Integrated circumferential folds above replace the old attached ribs.
    for i in range(4):
        z=1.44-i*.075
        points=[]
        for j in range(13):
            x=-.25+j*.5/12; zz=z+.025*math.cos(j*math.pi/12)
            y=-.69-.27*math.sqrt(max(.01,1-(x/.34)**2-((zz-1.23)/.32)**2))-.007
            points.append((x,y,zz))
        c.tube(points,[.022]*len(points),"head","plate",sides=7)
    for sign in (-1,1):
        c.oval((sign*.15,-.925,1.32),(.026,.016,.012),"head","eye",8,3)


def dustling(c):
    c.body([(.83,.07,.48,.08),(.60,.39,.51,.23),(.13,.48,.53,.27),(-.32,.45,.50,.25),(-.66,.24,.44,.18)])
    for row,y in enumerate((-.40,.07,.50)):
        for sign in (-1,1):
            c.leg(f"leg{row}_{'l' if sign<0 else 'r'}",(sign*.31,y,.46),
                  (sign*.68,y+(.16 if row>0 else -.15),.42),
                  (sign*.82,y+.02,.10),(sign*.85,y-.09,.035),.065,1)
    c.bone("head",(0,-.55,.43),(0,-.86,.40))
    c.bone("jaw",(0,-.77,.36),(0,-.98,.31),"head")
    c.tube([(0,-.55,.44),(0,-.72,.44),(0,-.89,.39)],[(.19,.13),(.25,.16),(.19,.09)],"head",sides=12)
    for sign in (-1,1):
        c.tube([(sign*.16,-.88,.34),(sign*.27,-1.04,.27),(sign*.13,-1.13,.27)],
               [.065,.05,.002],"jaw","claw",sides=7)
        c.tube([(sign*.14,-.8,.51),(sign*.30,-.98,.72),(sign*.32,-1.14,.71)],
               [.022,.015,.002],"head","joint",sides=6)
    # Two broad elytra, each with three interlocking shell segments.
    for sign in (-1,1):
        for i,y in enumerate((-.33,.02,.37,.63)):
            c.oval((sign*.18,y,.64),(.265,.255 if i<3 else .17,.20),material="plate",sides=10,rings=4)
    for i in range(4):
        y=-.18+i*.21
        c.tube([(0,y,.72),(0,y+.03,.91),(0,y+.09,.92)],
               [(.07,.07),(.045,.04),(.035,.025)],material="joint",sides=8)


def feather(c, a, b, width, bone, material="plate"):
    a,b=Vector(a),Vector(b)
    axis=b-a
    side=axis.cross(Vector((0,0,1))).normalized()*width
    # Ridged, tapered feather, not a box or a floating plane.
    points=[a,a.lerp(b,.35)+side,a.lerp(b,.78)+side*.45,b,
            a.lerp(b,.78)-side*.45,a.lerp(b,.35)-side,a.lerp(b,.45)+Vector((0,0,.025))]
    ids=[c.mesh.add_vertex(p,{bone:1}) for p in points]
    for i in range(6): c.mesh.add_face((ids[i],ids[(i+1)%6],ids[6]),material)
    c.mesh.add_face(tuple(reversed(ids[:6])),"carapace")


def mourner(c):
    c.body([(.45,.06,.81,.08),(.22,.25,.89,.29),(-.12,.29,.99,.35),(-.36,.19,1.16,.23)])
    c.bone("head",(0,-.33,1.22),(0,-.49,1.42))
    c.oval((0,-.44,1.36),(.18,.22,.23),"head",sides=12,rings=5)
    c.bone("jaw",(0,-.58,1.28),(0,-.81,1.25),"head")
    c.tube([(0,-.59,1.39),(0,-.77,1.33),(0,-.91,1.22)],
           [(.10,.105),(.065,.065),.002],"head","claw",sides=8)
    c.oval((0,-.37,1.05),(.16,.16,.19),"head","venom")
    for sign in (-1,1):
        c.oval((sign*.115,-.58,1.42),(.022,.018,.017),"head","eye",8,3)
        c.leg("leg_l" if sign<0 else "leg_r",(sign*.15,.05,.79),
              (sign*.18,.22,.45),(sign*.19,.08,.12),(sign*.19,-.12,.055),.055,0)
        for i in (-1,0,1):
            x=sign*.19
            c.tube([(x,.04,.10),(x+i*.065,-.12,.035),(x+i*.095,-.27+abs(i)*.04,.02)],
                   [.02,.018,.002],"leg_l_foot" if sign<0 else "leg_r_foot","claw",sides=6)
        name=c.bone("wing_l" if sign<0 else "wing_r",(sign*.17,-.16,1.15),(sign*.40,.32,.96))
        c.tube([(sign*.18,-.12,1.13),(sign*.35,.05,1.14),(sign*.43,.31,1.02),(sign*.39,.58,.80)],
               [(.09,.12),(.105,.13),(.08,.10),.015],name,sides=10)
        for i in range(10):
            a=(sign*(.32+i*.012),-.02+i*.040,1.24-i*.019)
            b=(sign*(.39+i*.020),.55+i*.037,.87-i*.024)
            feather(c,a,b,.065,name,"plate" if i%2 else "ventral")
        for i in range(5):
            feather(c,(sign*.11,-.34,1.49),(sign*(.12+i*.018),.02+i*.04,1.60-i*.013),.04,"head")
    c.bone("tail",(0,.30,.87),(0,.95,.65))
    for i in range(7):
        feather(c,((i-3)*.035,.30,.92),((i-3)*.08,1.04,.65),.075,"tail")


def materials(species):
    result=[]
    for key,color in zip(MATERIAL_ORDER,PALETTES[species]):
        m=bpy.data.materials.new(species+"_"+key)
        m.diffuse_color=(*color,1)
        m.use_nodes=True
        shader=m.node_tree.nodes.get("Principled BSDF")
        shader.inputs["Base Color"].default_value=(*color,1)
        shader.inputs["Roughness"].default_value=.82
        if key=="venom" and species in ("lantern","burned"):
            shader.inputs["Emission Color"].default_value=(*color,1)
            shader.inputs["Emission Strength"].default_value=.75 if species=="lantern" else .3
        result.append(m)
    return result


def build_objects(c):
    data=bpy.data.armatures.new(c.species+"_skeleton")
    rig=bpy.data.objects.new(c.species+"_rig",data)
    bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active=rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    for name,a,b,parent in c.bones:
        bone=data.edit_bones.new(name)
        bone.head=a; bone.tail=b
        if parent: bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode="OBJECT")
    return rig, bind_mesh(c,rig)


def bind_mesh(c,rig):
    mesh=bpy.data.meshes.new(c.species+"_surface")
    mesh.from_pydata(c.mesh.vertices,[],c.mesh.faces)
    mesh.update()
    obj=bpy.data.objects.new(c.species+"_skin",mesh)
    bpy.context.collection.objects.link(obj)
    for m in materials(c.species): mesh.materials.append(m)
    for poly,slot in zip(mesh.polygons,c.mesh.face_materials): poly.material_index=slot
    for bone in rig.data.bones: obj.vertex_groups.new(name=bone.name)
    for index,weights in c.mesh.weights.items():
        for name,weight in weights.items(): obj.vertex_groups[name].add([index],weight,"REPLACE")
    obj.modifiers.new("DeformingSkin","ARMATURE").object=rig
    obj.parent=rig
    create_box_uv(obj)
    return obj


def set_segment(rig, name, a, b):
    rest=rig.data.bones[name]
    q=(rest.tail_local-rest.head_local).rotation_difference(Vector(b)-Vector(a))
    rig.pose.bones[name].matrix=Matrix.Translation(a) @ q.to_matrix().to_4x4() @ rest.matrix_local.to_quaternion().to_matrix().to_4x4()
    bpy.context.view_layer.update()


def ik_knee(a, b, rest_knee, l1, l2):
    delta=b-a
    length=min(delta.length,l1+l2-.001)
    direction=delta.normalized()
    along=(l1*l1-l2*l2+length*length)/(2*length)
    height=math.sqrt(max(0,l1*l1-along*along))
    pole=rest_knee-a
    pole=(pole-direction*pole.dot(direction)).normalized()
    return a+direction*along+pole*height


def animate(c,rig,obj):
    for action in ACTIONS:
        clip=bpy.data.actions.new(action)
        clip.use_fake_user=True
        rig.animation_data_create(); rig.animation_data.action=clip
        for frame in range(1,34):
            reset_pose(rig)
            t=(frame-1)/32
            phase=t*2*math.pi
            bob=.012*math.sin(phase)
            if action in ("walk","run"): bob=.025*abs(math.sin(phase*2))
            if action=="attack": bob=-.045*math.sin(math.pi*t)
            rig.pose.bones["body"].location=(0,bob,0) # body local Y points up.
            bpy.context.view_layer.update()
            for i,(name,hip,knee,ankle,toe) in enumerate(c.legs):
                newhip=hip+Vector((0,0,bob))
                newankle=ankle.copy()
                if action in ("walk","run"):
                    p=phase+(i%2+(i//2))%2*math.pi
                    stride=.15 if action=="walk" else .27
                    newankle.y+=math.cos(p)*stride
                    newankle.z+=max(0,math.sin(p))*(.10 if action=="walk" else .17)
                if action=="attack":
                    pulse=max(0,math.sin(math.pi*(t-.18)/.68)) if .18<t<.86 else 0
                    if c.species=="fold" and name=="arm_r":
                        newankle.z+=pulse*.55; newankle.y-=pulse*.16
                    elif c.species=="listener" and name.startswith("leg0"):
                        newankle.z+=pulse*.29; newankle.y-=pulse*.15
                    elif c.species=="lantern" and name.startswith("leg1"):
                        newankle.z+=pulse*.28; newankle.y+=pulse*.25
                    elif c.species=="mourner":
                        newankle.z+=pulse*.06
                reach=(hip-knee).length+(knee-ankle).length-.001
                if (newankle-newhip).length>reach:
                    newankle=newhip+(newankle-newhip).normalized()*reach
                newknee=ik_knee(newhip,newankle,knee,(hip-knee).length,(knee-ankle).length)
                set_segment(rig,name+"_upper",newhip,newknee)
                set_segment(rig,name+"_lower",newknee,newankle)
                set_segment(rig,name+"_foot",newankle,newankle+(toe-ankle))
            # Local X is the sagittal hinge for forward head and jaw bones.
            if "head" in rig.pose.bones:
                head=rig.pose.bones["head"]
                head.rotation_mode="XYZ"
                head.rotation_euler.x=.04*math.sin(phase)
                if action=="attack": head.rotation_euler.x=-.30*math.sin(math.pi*t)+.42*max(0,math.sin((t-.42)*math.pi*2))
                if action=="hurt": head.rotation_euler.z=.18*math.sin(math.pi*t)
            if "jaw" in rig.pose.bones:
                jaw=rig.pose.bones["jaw"]; jaw.rotation_mode="XYZ"
                jaw.rotation_euler.x=(.40 if action=="attack" else .035)*max(0,math.sin(math.pi*t))
            for bone in rig.pose.bones:
                if bone.name.startswith(("wing_","ear_","symbiont")) or bone.name=="tail":
                    bone.rotation_mode="XYZ"
                    bone.rotation_euler.y=.06*math.sin(phase)
                    if bone.name.startswith("wing_") and action in ("run","attack"):
                        bone.rotation_euler.y=(1 if bone.name.endswith("l") else -1)*.7*math.sin(math.pi*t)
            if action=="death":
                root=rig.pose.bones["root"]; root.rotation_mode="XYZ"
                root.rotation_euler.y=1.4*min(1,t*1.7)
            for bone in rig.pose.bones:
                bone.keyframe_insert("location",frame=frame)
                bone.keyframe_insert("rotation_euler" if bone.rotation_mode=="XYZ" else "rotation_quaternion",frame=frame)
                bone.keyframe_insert("scale",frame=frame)
        for curve in clip.fcurves:
            for k in curve.keyframe_points: k.interpolation="LINEAR"
        rig.animation_data.action=None
    reset_pose(rig)
    return lock_action_ground_contact(rig,obj)


def export_glb(file,rig,meshes,copyright="Realm of Ashes original creature geometry and animation"):
    bpy.ops.object.select_all(action="DESELECT")
    rig.select_set(True)
    for obj in meshes: obj.select_set(True)
    bpy.context.view_layer.objects.active=rig
    bpy.ops.export_scene.gltf(filepath=str(file),export_format="GLB",use_selection=True,
        export_yup=True,export_apply=False,export_animations=True,export_animation_mode="ACTIONS",
        export_frame_range=False,export_force_sampling=True,export_def_bones=True,
        export_leaf_bone=False,export_armature_object_remove=False,export_skins=True,
        export_all_influences=False,export_morph=False,export_extras=True,
        export_copyright=copyright)


def render_preview(directory,rig,objects,species):
    # Save native source before adding presentation-only studio objects.
    scene=bpy.context.scene
    scene.render.engine="CYCLES"; scene.cycles.samples=24
    scene.render.resolution_x=800; scene.render.resolution_y=800; scene.render.resolution_percentage=100
    scene.world.color=(.22,.22,.22)
    bounds=[obj.matrix_world @ Vector(corner) for obj in objects for corner in obj.bound_box]
    minimum=Vector(tuple(min(p[i] for p in bounds) for i in range(3)))
    maximum=Vector(tuple(max(p[i] for p in bounds) for i in range(3)))
    center=(minimum+maximum)/2
    extent=max(maximum-minimum)
    bpy.ops.mesh.primitive_plane_add(size=200,location=(0,0,-.015))
    floor=bpy.context.object; floor.name="StudioFloor"
    m=bpy.data.materials.new("StudioWarmGrey"); m.diffuse_color=(.17,.18,.19,1); floor.data.materials.append(m)
    for location,energy,size in (((-3,-4,6),400,4),((4,-1,4),180,3),((0,4,5),400,3)):
        bpy.ops.object.light_add(type="AREA",location=location)
        light=bpy.context.object; light.data.energy=energy; light.data.shape="DISK"; light.data.size=size
        light.rotation_euler=(center-light.location).to_track_quat("-Z","Y").to_euler()
    bpy.ops.object.camera_add()
    camera=bpy.context.object; camera.data.type="ORTHO"; camera.data.ortho_scale=extent*1.37
    scene.camera=camera
    for name,direction in (("three-quarter",(3,-4,2.1)),("side",(4,0,1)),("front",(0,-4,.8))):
        camera.location=center+Vector(direction).normalized()*extent*3
        camera.rotation_euler=(center-camera.location).to_track_quat("-Z","Y").to_euler()
        scene.render.filepath=str(directory/(species+"-"+name+".png"))
        bpy.ops.render.render(write_still=True)


def build(root,species,render):
    if species=='listener':
        from build_reference_listener import build as build_listener
        return build_listener(root,render=render,publish=True)
    if species=='dustling':
        from build_reference_dustling import build as build_dustling
        return build_dustling(root,render=render,publish=True)
    if species=='rykhlyak':
        from build_reference_rykhlyak import build as build_rykhlyak
        return build_rykhlyak(root,render=render,publish=True)
    if species=='gari':
        from build_reference_gari import build as build_gari
        return build_gari(root,render=render,publish=True)
    if species=='mourner':
        from build_reference_mourner import build as build_mourner
        return build_mourner(root,render=render,publish=True)
    clear_scene()
    c=Creature(species)
    if species in ("gari","listener","rykhlyak","lantern"): quadruped(c)
    elif species=="fold": fold(c)
    elif species=="dustling": dustling(c)
    elif species=="mourner": mourner(c)
    else: return build_burned(root,render)
    rig,obj=build_objects(c)
    ground=animate(c,rig,obj)
    rig["realm_species"]=species
    rig["realm_authoring_units"]="metres; no runtime scale compensation"
    scene=bpy.context.scene; scene.render.fps=24; scene.frame_start=1; scene.frame_end=33
    scene.frame_set(1); reset_pose(rig)
    directory=root/"art"/"models"/"creatures-v1"/species
    directory.mkdir(parents=True,exist_ok=True)
    output=root/"public"/"assets"/"models"/"wasteland"/("npc_kromka_"+species+".glb")
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/(species+".blend")))
    export_glb(output,rig,[obj])
    report={"species":species,"label":LABELS[SPECIES.index(species)],"file":output.name,
            "sha256":hashlib.sha256(output.read_bytes()).hexdigest(),"bytes":output.stat().st_size,
            "topology":mesh_statistics(obj),"joints":len(rig.data.bones),
            "maxInfluences":maximum_influences(obj),"animations":list(ACTIONS),"groundContact":ground,
            "source":"Original project geometry, rig and animations; no external mesh donor",
            "status":"candidate; requires visual and Unity acceptance"}
    (directory/"technical-report.json").write_text(json.dumps(report,ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    if render: render_preview(directory,rig,[obj],species)
    return report


def build_burned(root,render):
    # Preserve the accepted donor-based pilot when rebuilding the creature set.
    from build_polygon_burned import build as build_polygon_burned
    return build_polygon_burned(root,render=render,publish=True)


def main():
    argv=sys.argv[sys.argv.index("--")+1:] if "--" in sys.argv else []
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,required=True)
    parser.add_argument("--species",choices=SPECIES,nargs="+",default=SPECIES)
    parser.add_argument("--render",action="store_true")
    args=parser.parse_args(argv)
    reports=[build(args.root,s,args.render) for s in args.species]
    print("KROMKA_CREATURES="+json.dumps(reports,ensure_ascii=False))


if __name__=="__main__": main()
