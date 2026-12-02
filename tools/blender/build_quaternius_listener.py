"""Listener pilot: preserve the approved Quaternius wolf, author organic pinnae.

The existing approved wolf GLB is an immutable donor. Its native world size,
limb topology, skin and authored six clips are retained; no fit scaling.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
from pathlib import Path
import shutil
import sys

import bpy
import bmesh
from mathutils import Vector, Quaternion, Matrix

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview
from build_unified_radscorpion_review import clear_scene, mesh_statistics, maximum_influences, evaluated_bounds
from build_unified_quaternius_wolf_review import limit_skin_influences

DONOR_SHA='60489f6e6f0ff2a374dc3db7da374728aa3976bceef2ac7230de92184f5646f8'
ACTIONS=('idle','walk','run','attack','hurt','death')


def import_donor(root):
    donor=root/'public/assets/models/wasteland/npc_ash_wolf.glb'
    if hashlib.sha256(donor.read_bytes()).hexdigest()!=DONOR_SHA:
        raise RuntimeError('Wolf donor changed; review the native anatomy before rebuilding Listener.')
    clear_scene()
    bpy.ops.import_scene.gltf(filepath=str(donor))
    rig=next(o for o in bpy.data.objects if o.type=='ARMATURE')
    body=bpy.data.objects['ash_wolf_quaternius_continuous_body']
    outer=rig.parent
    meshes=[o for o in bpy.data.objects if o.type=='MESH' and o.find_armature()==rig]
    for other in list(bpy.data.objects):
        if other not in [rig,outer,*meshes]:bpy.data.objects.remove(other,do_unlink=True)
    bpy.ops.object.select_all(action='DESELECT')
    for mesh in meshes:mesh.select_set(True)
    bpy.context.view_layer.objects.active=body
    bpy.ops.object.join()
    bm=bmesh.new();bm.from_mesh(body.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.00001)
    bm.to_mesh(body.data);bm.free();body.data.update()
    outer.name='Listener_Quaternius_Native';rig.name='Listener_Quaternius_Rig';body.name='Listener_Surface'
    # A complete Blender distribution is required; the portable runtime can
    # import without a world datablock, whereas the studio requires one.
    if bpy.context.scene.world is None:bpy.context.scene.world=bpy.data.worlds.new('ListenerStudio')
    return outer,rig,body


def tint_skin(body):
    """Retain the donor's actual UV, albedo wear and tangent normal detail."""
    materials=list(body.data.materials)
    skin=next(i for i,m in enumerate(materials) if 'graphite_fur' in m.name)
    for polygon in body.data.polygons:
        if 'amber_eyes' in materials[polygon.material_index].name:polygon.material_index=skin
    for mat in materials:
        if not any(k in mat.name for k in ('graphite','underfur','contact_dust','amber_eyes')):continue
        nodes=mat.node_tree.nodes;links=mat.node_tree.links
        bsdf=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        original=bsdf.inputs['Base Color'].links[0].from_socket
        grey=nodes.new('ShaderNodeRGBToBW');links.new(original,grey.inputs[0])
        ramp=nodes.new('ShaderNodeValToRGB');links.new(grey.outputs[0],ramp.inputs[0])
        belly=any(k in mat.name for k in ('underfur','contact_dust'))
        ramp.color_ramp.elements[0].color=(.085,.082,.075,1) if belly else (.045,.053,.067,1)
        ramp.color_ramp.elements[1].position=.65
        ramp.color_ramp.elements[1].color=(.30,.29,.25,1) if belly else (.24,.27,.32,1)
        links.new(ramp.outputs['Color'],bsdf.inputs['Base Color'])
    # Explicit source UVs survive adding the independent bake atlas.
    body.data.uv_layers.active.name='DonorUV'
    for mat in materials:
        nodes=mat.node_tree.nodes;links=mat.node_tree.links
        uv=nodes.new('ShaderNodeUVMap');uv.uv_map='DonorUV'
        for tex in [n for n in nodes if n.type=='TEX_IMAGE']:
            links.new(uv.outputs['UV'],tex.inputs['Vector'])


def pinna_material(name, dark=False, palette=None):
    mat=bpy.data.materials.new(name);mat.use_nodes=True
    nodes=mat.node_tree.nodes;links=mat.node_tree.links
    bsdf=nodes.get('Principled BSDF');bsdf.inputs['Roughness'].default_value=.86
    noise=nodes.new('ShaderNodeTexNoise');noise.inputs['Scale'].default_value=65;noise.inputs['Detail'].default_value=2
    coords=nodes.new('ShaderNodeTexCoord');links.new(coords.outputs['Object'],noise.inputs['Vector'])
    ramp=nodes.new('ShaderNodeValToRGB');links.new(noise.outputs['Fac'],ramp.inputs[0])
    ramp.color_ramp.elements[0].color=(.012,.008,.010,1) if dark else (.11,.058,.052,1)
    ramp.color_ramp.elements[1].color=(.055,.028,.031,1) if dark else (.28,.16,.14,1)
    if palette:
        for element,color in zip(ramp.color_ramp.elements,palette):element.color=(*color,1)
    links.new(ramp.outputs['Color'],bsdf.inputs['Base Color'])
    bump=nodes.new('ShaderNodeBump');bump.inputs['Strength'].default_value=.12;bump.inputs['Distance'].default_value=.015
    links.new(noise.outputs['Fac'],bump.inputs['Height']);links.new(bump.outputs[0],bsdf.inputs['Normal'])
    return mat


def author_pinnae(body,rig):
    """Replace ear tips with two closed organic shells, bridged into the skin."""
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True)
    bpy.context.view_layer.objects.active=rig;bpy.ops.object.mode_set(mode='EDIT')
    for sign,side in ((1,'L'),(-1,'R')):
        bone=rig.data.edit_bones.new('Hearing.'+side)
        bone.head=(sign*.28,-1.98,2.42);bone.tail=(sign*.53,-1.96,2.80)
        bone.parent=rig.data.edit_bones['Head']
    bpy.ops.object.mode_set(mode='OBJECT')
    for side in ('L','R'):body.vertex_groups.new(name='Hearing.'+side)
    inner=len(body.data.materials);body.data.materials.append(pinna_material('Listener_pinna_membrane'))
    throat=len(body.data.materials);body.data.materials.append(pinna_material('Listener_pinna_throat',True))
    ridge=len(body.data.materials);body.data.materials.append(pinna_material('Listener_pinna_cartilage',palette=((.16,.084,.068),(.38,.23,.19))))
    skin=next(i for i,m in enumerate(body.data.materials) if 'graphite_fur' in m.name)
    bm=bmesh.new();bm.from_mesh(body.data)
    layer=bm.verts.layers.deform.active;groups={g.index:g.name for g in body.vertex_groups}
    new_bones={s:body.vertex_groups['Hearing.'+s].index for s in ('L','R')}
    head=body.vertex_groups['Head'].index
    reports=[]
    for sign,side in ((1,'L'),(-1,'R')):
        removed=[v for v in bm.verts if v.co.z>2.49 and sign*v.co.x>.17 and
                 sum(w for g,w in v[layer].items() if groups[g].startswith('Ear') and groups[g].endswith(side))>.30]
        if len(removed)!=27:raise RuntimeError('Native ear cut changed: '+str(len(removed)))
        bmesh.ops.delete(bm,geom=removed,context='VERTS')
        boundary=[e for e in bm.edges if e.is_boundary and all(sign*v.co.x>.12 and v.co.z>2.35 and -2.2<v.co.y<-1.8 for v in e.verts)]
        if len(boundary)!=11:raise RuntimeError('Ear attachment is not a closed 11-edge boundary: '+str(len(boundary)))
        bmesh.ops.subdivide_edges(bm,edges=boundary,cuts=5,use_grid_fill=False)
        boundary=[e for e in bm.edges if e.is_boundary and all(sign*v.co.x>.12 and v.co.z>2.35 and -2.2<v.co.y<-1.8 for v in e.verts)]
        vertices=set(v for e in boundary for v in e.verts)
        start=min(vertices,key=lambda v:v.co.z);ring=[start];previous=None;current=start
        while True:
            candidates=[e.other_vert(current) for e in current.link_edges if e in boundary and e.other_vert(current)!=previous]
            nxt=candidates[0]
            if nxt==start:break
            ring.append(nxt);previous,current=current,nxt
            if len(ring)>len(vertices):raise RuntimeError('Invalid ear skin boundary')
        # Choose winding by signed area in the head's horizontal cross-section.
        center=sum((v.co for v in ring),Vector())/len(ring)
        area=sum((ring[i].co.x-center.x)*(ring[(i+1)%len(ring)].co.y-center.y)-
                 (ring[(i+1)%len(ring)].co.x-center.x)*(ring[i].co.y-center.y) for i in range(len(ring)))
        if area*sign<0:ring.reverse()
        # Start at the anatomical lower root. Each closed cross-section forms
        # a rear shell, rolled rim, pleated concha and sealed deep throat.
        count=len(ring);rings=[ring]
        sections=((.48,-2.12,skin),(.84,-2.30,skin),(1.02,-2.47,inner),
                  (1.04,-2.57,inner),(.97,-2.65,inner),(.91,-2.59,inner),
                  (.82,-2.45,inner),(.67,-2.35,inner),(.47,-2.29,inner),
                  (.26,-2.26,throat),(.08,-2.27,throat))
        fold_angles=(-2.70,-2.13,-1.52,-.88,-.26,.34,.91,1.46,2.03,2.60)
        def fold_height(angle,radius):
            envelope=max(0,math.sin(math.pi*max(0,min(1,(radius-.30)/.65))))
            return envelope*sum((.10+.018*math.sin(j*2.3))*math.exp(-((math.atan2(math.sin(angle-a),math.cos(angle-a)))/.09)**2)
                                for j,a in enumerate(fold_angles))
        for index,(radius,depth,material) in enumerate(sections):
            new=[]
            for i in range(count):
                angle=-math.pi/2+2*math.pi*i/count
                if index>=5:angle+=.23*(1-radius)
                silhouette=1+.055*math.sin(3*angle)+.018*math.cos(7*angle)
                width=.56*(.76+.24*math.sin(angle))
                x=sign*(.62+radius*silhouette*(width*math.cos(angle)+.07*max(0,math.sin(angle))))
                z=2.43+radius*silhouette*.67*math.sin(angle)*(1.12 if math.sin(angle)>0 else .65)
                y=depth+.14*math.cos(angle)-(fold_height(angle,radius) if index>=5 else 0)
                v=bm.verts.new((x,y,z));v[layer][head]=.18;v[layer][new_bones[side]]=.82;new.append(v)
            old=rings[-1]
            for i in range(count):
                face=bm.faces.new((old[i],old[(i+1)%count],new[(i+1)%count],new[i]));face.material_index=material
            rings.append(new)
        cap=bm.faces.new(tuple(reversed(rings[-1])));cap.material_index=throat
        # Each conchal fold grows from an existing wall cell. Its swept apex
        # overhangs toward the throat, like the cartilage blades in the concept.
        # Sharing the cell boundary keeps the fold part of the closed ear skin.
        for a in fold_angles:
            i=round(((a+math.pi/2-.23*(1-.865))%(2*math.pi))/(2*math.pi)*count)%count
            following=(i+1)%count
            corners=(rings[6][i],rings[6][following],rings[7][following],rings[7][i])
            wall=bm.faces.get(corners)
            if wall is None:raise RuntimeError('Conchal fold lost its attached wall cell')
            bm.faces.remove(wall)
            angle=-math.pi/2+2*math.pi*(i+.5)/count+.12
            radius=.54+.06*math.sin(a*2.7)
            width=.56*(.76+.24*math.sin(angle))
            tip=bm.verts.new((sign*(.62+radius*(width*math.cos(angle)+.07*max(0,math.sin(angle)))),
                              -2.68+.14*math.cos(angle),
                              2.43+radius*.67*math.sin(angle)*(1.12 if math.sin(angle)>0 else .65)))
            tip[layer][head]=.18;tip[layer][new_bones[side]]=.82
            for j in range(4):
                f=bm.faces.new((corners[j],corners[(j+1)%4],tip));f.material_index=ridge
        reports.append({'side':side,'replacedNativeTipVertices':len(removed),'attachmentVertices':count,
                        'shellSections':len(sections),'cartilageFolds':len(fold_angles),'bone':'Hearing.'+side})
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(body.data);bm.free();body.data.update()
    for poly in body.data.polygons:poly.use_smooth=False
    limit_skin_influences(body)
    return reports


def detail_anatomy(body):
    """Sculpt the native skin and add weighted digits, keratin and dentition."""
    mats=body.data.materials
    skull=len(mats);mats.append(pinna_material('Listener_cranial_skin',palette=((.18,.115,.10),(.47,.34,.29))))
    pad=len(mats);mats.append(pinna_material('Listener_digital_pads',palette=((.022,.026,.032),(.09,.102,.12))))
    claw=len(mats);mats.append(pinna_material('Listener_keratin',palette=((.006,.008,.010),(.035,.040,.047))))
    teeth=next(i for i,m in enumerate(mats) if 'bone_teeth' in m.name)
    bm=bmesh.new();bm.from_mesh(body.data);layer=bm.verts.layers.deform.active
    groups={g.index:g.name for g in body.vertex_groups};index={g.name:g.index for g in body.vertex_groups}
    def weight(v,prefix):return sum(w for g,w in v[layer].items() if groups[g].startswith(prefix))
    # Add support topology where anatomical sculpting needs it, without
    # inflating the untouched silhouette or changing the imported root scale.
    edges=[e for e in bm.edges if all(weight(v,'Hearing.')<.01 for v in e.verts) and
           all(not any(k in mats[f.material_index].name for k in ('mouth','teeth','pinna')) for f in e.link_faces)]
    bmesh.ops.subdivide_edges(bm,edges=edges,cuts=1,use_grid_fill=True)
    mouth=next(i for i,m in enumerate(mats) if 'mouth_interior' in m.name)
    mouth_faces=set()
    for face in bm.faces:
        center=sum((v.co for v in face.verts),Vector())/len(face.verts)
        if center.y< -2.0 and 1.965<center.z<2.055 and abs(center.x)>.05:
            if all(weight(v,'Head')+weight(v,'Jaw')>.50 and weight(v,'Hearing.')<.01 for v in face.verts):mouth_faces.add(face)
    def sculpt_head(co):
        p=Vector(co);t=max(0,min(1,(-p.y-1.65)/.95))
        if p.y< -1.65:
            p.x*=1-.40*t
            p.y-=.25*t
            p.z+=.15*math.exp(-(p.x/.14)**2)*math.sin(math.pi*t)-.105*t
            # Shallow, paired cranial channels leave a central wedge ridge.
            p.z-=.038*math.exp(-((abs(p.x)-.115)/.04)**2)*math.sin(math.pi*t)
            point=max(0,min(1,(-co[1]-2.39)/.17))
            p.x*=1-.68*point
            p.z=p.z*(1-.55*point)+1.85*.55*point
        return p
    moved=0
    for v in bm.verts:
        if weight(v,'Hearing.')>.01:continue
        head=weight(v,'Head')+weight(v,'Jaw')
        if head>.50 and v.co.y< -1.6:
            v.co=sculpt_head(v.co);moved+=1
        elif weight(v,'Tail')>.50:
            t=max(0,min(1,(v.co.y-.80)/2.15))
            v.co.x*=.62
            center=1.91+.07*max(0,t-.6)
            v.co.z=center+(v.co.z-center)*.60-.33*t*t
        else:
            x,y,z=v.co;sign=1 if x>0 else -1
            shoulder=math.exp(-((abs(x)-.31)/.23)**2-((y+.85)/.42)**2-((z-1.65)/.35)**2)
            v.co.x+=sign*.055*shoulder;v.co.z+=.05*shoulder
            ribs=sum(math.exp(-((y-a)/.045)**2) for a in (-.42,-.18,.06,.30,.51))
            rib_mask=math.exp(-((abs(x)-.35)/.15)**2-((z-1.63)/.28)**2)
            v.co.x+=sign*.018*ribs*rib_mask
            v.co.z+=.035*math.exp(-(x/.10)**2-((y+.20)/.95)**2-((z-1.96)/.13)**2)
            if .24<z<1.25 and -1.27<y<-.71 and .16<abs(x)<.48:
                axis_y=-1.048+(z-.216)/.899*.212
                radial=Vector((x-sign*.327,y-axis_y,0))
                if radial.length>.001:
                    relief=.038*math.exp(-((z-.83)/.31)**2)+.012*math.exp(-((z-.32)/.11)**2)
                    v.co+=radial.normalized()*relief
    for face in bm.faces:
        original=mats[face.material_index].name
        if any(k in original for k in ('mouth','teeth','pinna')):continue
        if all(weight(v,'Head')+weight(v,'Jaw')>.50 and weight(v,'Hearing.')<.01 for v in face.verts):
            face.material_index=skull
        elif all(v.co.z<.23 for v in face.verts):face.material_index=pad
        if face in mouth_faces:face.material_index=mouth
    def loft(points,radii,group,material,sides=8):
        rings=[]
        for point,(rx,rz) in zip(points,radii):
            ring=[]
            for j in range(sides):
                a=2*math.pi*j/sides
                v=bm.verts.new(Vector(point)+Vector((rx*math.cos(a),0,rz*math.sin(a))))
                v[layer][index[group]]=1;ring.append(v)
            if rings:
                for j in range(sides):
                    f=bm.faces.new((rings[-1][j],rings[-1][(j+1)%sides],ring[(j+1)%sides],ring[j]));f.material_index=material
            rings.append(ring)
        for ring in (list(reversed(rings[0])),rings[-1]):
            f=bm.faces.new(ring);f.material_index=material
    digits=0
    for front,center_y,center_x in ((True,-1.26,.327),(False,.83,.341)):
        for sign,side in ((1,'L'),(-1,'R')):
            count=4 if front else 3;bone=('FF.' if front else 'FFB.')+side
            for j in range(count):
                x=sign*center_x+(j-(count-1)/2)*.074
                stagger=.024*abs(j-(count-1)/2)
                y=center_y+stagger
                loft([(x,y+.085,.08),(x,y-.015,.11),(x,y-.135,.075)],
                     [(.048,.045),(.049,.052),(.034,.031)],bone,pad)
                loft([(x,y-.105,.085),(x,y-.18,.11),(x,y-.25,.078),(x,y-.285,.035)],
                     [(.030,.025),(.027,.028),(.017,.020),(.0015,.002)],bone,claw)
                digits+=1
    # Small interlocking teeth along the jaw supplement the donor's canines.
    tooth_count=0
    for bone,base,tip in (('Head',2.04,1.975),('Jaw',1.91,1.975)):
        for sign in (-1,1):
            for j in range(5):
                y=-2.06-j*.077;x=sign*(.20-j*.023)
                a=sculpt_head((x,y,base));b=sculpt_head((x,y-.018,tip))
                # Pointed tetrahedral teeth, with roots hidden inside the gums.
                verts=[]
                for p in (a+Vector((-.018,-.017,0)),a+Vector((.018,-.017,0)),a+Vector((0,.023,0)),b):
                    v=bm.verts.new(p);v[layer][index[bone]]=1;verts.append(v)
                for ids in ((0,1,2),(0,3,1),(1,3,2),(2,3,0)):
                    f=bm.faces.new([verts[k] for k in ids]);f.material_index=teeth
                tooth_count+=1
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(body.data);bm.free();body.data.update()
    for poly in body.data.polygons:poly.use_smooth=False
    limit_skin_influences(body)
    return {'sculptedHeadVertices':moved,'digitsAndClaws':digits,'additionalTeeth':tooth_count,
            'features':['cranial wedge and channels','scapular and rib contours','tapered lowered tail','four front digits, three hind digits']}


def animate_ears(rig):
    for action_name in ACTIONS:
        action=bpy.data.actions[action_name];rig.animation_data.action=action
        start,end=action.frame_range
        for step in range(9):
            t=step/8;frame=start+(end-start)*t
            for sign,side in ((1,'L'),(-1,'R')):
                bone=rig.pose.bones['Hearing.'+side];bone.rotation_mode='QUATERNION'
                angle=.055*math.sin(2*math.pi*t+sign*.3)
                if action_name=='attack':angle-=.20*math.sin(math.pi*t)
                if action_name=='run':angle-=.10
                if action_name=='hurt':angle+=sign*.12*math.sin(math.pi*t)
                bone.rotation_quaternion=Quaternion((0,0,1),sign*angle)
                bone.keyframe_insert('rotation_quaternion',frame=frame,group=bone.name)
        # Keep the new small teeth visible in the resting mouth without
        # replacing the donor's authored bite and death motion.
        jaw=rig.pose.bones['Jaw'];curve_path='pose.bones["Jaw"].rotation_quaternion'
        key_frames=sorted(set(float(k.co.x) for c in action.fcurves if c.data_path==curve_path for k in c.keyframe_points))
        values=[]
        for frame in key_frames:
            bpy.context.scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame))
            values.append((frame,jaw.rotation_quaternion.copy()@Quaternion((1,0,0),.16)))
        for frame,rotation in values:
            jaw.rotation_quaternion=rotation;jaw.keyframe_insert('rotation_quaternion',frame=frame,group='Jaw')


def author_stance(rig):
    """Lower the listening head and splay forelimbs with their foot controls.

    Apply a rigid pose delta to each whole chain, preserving foot height and
    native segment lengths. Key the evaluated result for portable glTF FK.
    """
    scene=bpy.context.scene
    neck_names=[b.name for b in rig.data.bones if b.name=='Neck1' or any(a.name=='Neck1' for a in b.parent_recursive)]
    for name in ACTIONS:
        action=bpy.data.actions[name];rig.animation_data.action=action
        start,end=action.frame_range;frames=sorted(set([*range(math.floor(start),math.ceil(end)),end]))
        sampled=[]
        for frame in frames:
            scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame));bpy.context.view_layer.update()
            matrices={b.name:b.matrix.copy() for b in rig.pose.bones}
            fade=max(0,1-(frame-start)/max(1,end-start)) if name=='death' else 1
            pivot=matrices['Neck1'].translation
            neck=Matrix.Translation(pivot)@Matrix.Rotation(.16*fade,4,'X')@Matrix.Translation(-pivot)
            desired={n:neck@matrices[n] for n in neck_names}
            for sign,side in ((1,'L'),(-1,'R')):
                chain=[p+'.'+side for p in ('FrontShoulder','FrontUpperLeg','FrontLowerLeg','IKFrontLeg','FF')]
                pivot=matrices[chain[0]].translation
                spread=Matrix.Translation(pivot)@Matrix.Rotation(-sign*.22*fade,4,'Y')@Matrix.Translation(-pivot)
                foot=matrices['FF.'+side].translation
                spread=Matrix.Translation((0,0,foot.z-(spread@foot).z))@spread
                for n in chain:desired[n]=spread@matrices[n]
            sampled.append((frame,desired))
        for frame,desired in sampled:
            scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame))
            for bone in rig.pose.bones:
                if bone.name not in desired:continue
                bone.rotation_mode='QUATERNION';bone.matrix=desired[bone.name]
                bpy.context.view_layer.update()
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
    return {'headPitchRadians':.16,'forelimbSplayRadians':.22,'footHeightPreserved':True,'revision':1}


def bake_material(body,directory):
    """Bake authoring materials to one portable PBR slot and a unique atlas."""
    mesh=body.data
    uv=mesh.uv_layers.new(name='ListenerSurfaceUV');mesh.uv_layers.active=uv
    bpy.ops.object.select_all(action='DESELECT');body.select_set(True);bpy.context.view_layer.objects.active=body
    bpy.ops.object.mode_set(mode='EDIT');bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(66),island_margin=.012)
    bpy.ops.object.mode_set(mode='OBJECT');mesh.uv_layers['ListenerSurfaceUV'].active_render=True
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=8
    scene.render.bake.use_pass_direct=False;scene.render.bake.use_pass_indirect=False;scene.render.bake.use_pass_color=True
    images={};directory.mkdir(parents=True,exist_ok=True)
    for kind in ('albedo','normal','roughness'):
        image=bpy.data.images.new('Listener_'+kind,width=2048,height=2048,alpha=False)
        if kind!='albedo':image.colorspace_settings.name='Non-Color'
        for mat in mesh.materials:
            nodes=mat.node_tree.nodes;links=mat.node_tree.links
            target=nodes.new('ShaderNodeTexImage');target.image=image;nodes.active=target
            if kind=='roughness':
                bsdf=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
                emit=nodes.new('ShaderNodeEmission')
                if bsdf.inputs['Roughness'].is_linked:links.new(bsdf.inputs['Roughness'].links[0].from_socket,emit.inputs['Color'])
                else:emit.inputs['Color'].default_value=(*([bsdf.inputs['Roughness'].default_value]*3),1)
                links.new(emit.outputs[0],nodes.get('Material Output').inputs['Surface'])
        bpy.ops.object.bake(type={'albedo':'DIFFUSE','normal':'NORMAL','roughness':'EMIT'}[kind],margin=10)
        image.filepath_raw=str(directory/('listener-'+kind+'.png'));image.file_format='PNG';image.save();image.pack();images[kind]=image
    mat=bpy.data.materials.new('Listener_baked_skin');mat.use_nodes=True
    nodes=mat.node_tree.nodes;links=mat.node_tree.links;bsdf=nodes.get('Principled BSDF')
    for kind,image in images.items():
        tex=nodes.new('ShaderNodeTexImage');tex.image=image
        if kind=='normal':
            normal=nodes.new('ShaderNodeNormalMap');normal.inputs['Strength'].default_value=.4
            links.new(tex.outputs['Color'],normal.inputs['Color']);links.new(normal.outputs[0],bsdf.inputs['Normal'])
        else:links.new(tex.outputs['Color'],bsdf.inputs['Base Color' if kind=='albedo' else 'Roughness'])
    mesh.materials.clear();mesh.materials.append(mat)
    for poly in mesh.polygons:poly.material_index=0
    for name in list(mesh.uv_layers.keys()):
        if name!='ListenerSurfaceUV':mesh.uv_layers.remove(mesh.uv_layers[name])
    mesh.uv_layers.active=mesh.uv_layers['ListenerSurfaceUV'];mesh.update()


def ground_contact(rig,body):
    scene=bpy.context.scene;results={};parent_z=rig.parent.matrix_world.to_scale().z
    for name in ACTIONS:
        action=bpy.data.actions[name];rig.animation_data.action=action
        start,end=map(int,action.frame_range);corrections=[]
        for frame in range(start,end+1):
            scene.frame_set(frame);bpy.context.view_layer.update()
            bottom=evaluated_bounds([body])[0].z
            corrections.append((frame,rig.location.z+(.001-bottom)/parent_z))
        for c in list(action.fcurves):
            if c.data_path=='location' and c.array_index==2:action.fcurves.remove(c)
        for frame,value in corrections:
            rig.location.z=value;rig.keyframe_insert('location',index=2,frame=frame,group='GroundContact')
        for c in action.fcurves:
            if c.data_path=='location' and c.array_index==2:
                for key in c.keyframe_points:key.interpolation='LINEAR'
        results[name]={'frames':len(corrections),'contactMetres':.001}
    return results


def export(path,outer,rig,body):
    bpy.ops.object.select_all(action='DESELECT')
    for obj in (outer,rig,body):obj.select_set(True)
    bpy.context.view_layer.objects.active=rig
    bpy.ops.export_scene.gltf(filepath=str(path),export_format='GLB',use_selection=True,export_yup=True,
        export_apply=False,export_animations=True,export_animation_mode='ACTIONS',export_frame_range=False,
        export_force_sampling=True,export_def_bones=True,export_leaf_bone=False,export_armature_object_remove=False,
        export_skins=True,export_all_influences=False,export_morph=False,export_extras=True,
        export_copyright='Quaternius Wolf topology, skin and base animations CC0 1.0; Realm of Ashes Listener adaptation, pinnae and materials.')


def build(root,render=True,publish=False):
    outer,rig,body=import_donor(root)
    native=mesh_statistics(body);native_scale=list(outer.scale)
    tint_skin(body);ears=author_pinnae(body,rig);details=detail_anatomy(body);animate_ears(rig)
    stance=author_stance(rig)
    directory=root/'art/models/listener-quaternius';directory.mkdir(parents=True,exist_ok=True)
    bake_material(body,directory/'textures');ground=ground_contact(rig,body)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(1);bpy.context.view_layer.update()
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'listener-quaternius.blend'))
    output=directory/'npc_listener_quaternius.glb';export(output,outer,rig,body)
    report={'species':'listener','label':'Слухач','file':output.name,'sha256':hashlib.sha256(output.read_bytes()).hexdigest(),
            'bytes':output.stat().st_size,'topology':mesh_statistics(body),'joints':len(rig.data.bones),
            'maxInfluences':maximum_influences(body),'animations':list(ACTIONS),'groundContact':ground,
            'source':'Quaternius Wolf CC0 via approved npc_ash_wolf.glb; native body, weights, size and six animal clips; project organic pinnae and blind face',
            'donorSHA256':DONOR_SHA,'nativeTopology':native,'nativeRootScalePreserved':native_scale,'pinnae':ears,'anatomicalDetails':details,'stance':stance,
            'status':'pilot candidate; artistic acceptance pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render:
        render_preview(directory,rig,[body],'listener-quaternius')
        scene=bpy.context.scene;camera=scene.camera
        center=body.matrix_world@Vector((0,-2.0,2.55))
        camera.data.ortho_scale=1.9;camera.location=center+Vector((.5,-3,.5))
        camera.rotation_euler=(center-camera.location).to_track_quat('-Z','Y').to_euler()
        scene.render.filepath=str(directory/'listener-quaternius-head.png');bpy.ops.render.render(write_still=True)
    if publish:publish_candidate(root,render)
    return report


def publish_candidate(root,render=True):
    directory=root/'art/models/listener-quaternius'
    report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    output=directory/report['file']
    if hashlib.sha256(output.read_bytes()).hexdigest()!=report['sha256']:raise RuntimeError('Stale Listener report')
    runtime=root/'public/assets/models/wasteland/npc_kromka_listener.glb';shutil.copyfile(output,runtime)
    packaged=root/'art/models/creatures-v1/listener';shutil.copyfile(directory/'listener-quaternius.blend',packaged/'listener.blend')
    for angle in ('front','side','three-quarter'):
        if render:shutil.copyfile(directory/('listener-quaternius-'+angle+'.png'),packaged/('listener-'+angle+'.png'))
    (packaged/'technical-report.json').write_text(json.dumps({**report,'file':runtime.name,'sourceDirectory':'art/models/listener-quaternius'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    return report


if __name__=='__main__':
    args=argparse.ArgumentParser();args.add_argument('--root',type=Path,required=True);args.add_argument('--publish',action='store_true')
    args.add_argument('--publish-existing',action='store_true')
    options=args.parse_args(sys.argv[sys.argv.index('--')+1:])
    report=publish_candidate(options.root) if options.publish_existing else build(options.root,publish=options.publish)
    print('LISTENER_PILOT='+json.dumps(report,ensure_ascii=False))
