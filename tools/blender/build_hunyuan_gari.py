"""Reference-derived Gari with a native-sized canine rig.

Offline rebuild: the packed local surface is retained. The gait and actions
are authored for this anatomy; no external animation donor is required.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
from pathlib import Path
import shutil
import sys
import random

import bpy
import bmesh
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree

sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview, export_glb
from build_unified_radscorpion_review import mesh_statistics, maximum_influences, lock_action_ground_contact
from build_reference_listener import smooth, solve_leg
from build_reference_dustling import local_world_rotation

ACTIONS=('idle','walk','run','attack','hurt','death')


def native_surface(root):
    source=root/'art/models/gari-reference/source/gari-reference-clean.blend'
    bpy.ops.wm.open_mainfile(filepath=str(source))
    obj=bpy.data.objects['Gari_Reference_Base']
    for other in list(bpy.data.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    obj.data.transform(obj.matrix_world);obj.matrix_world=Matrix.Identity(4)
    obj.name='Gari_Reference_Surface'
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    remaining=set(bm.verts);components=[]
    while remaining:
        seed=remaining.pop();part={seed};stack=[seed]
        while stack:
            for edge in stack.pop().link_edges:
                for vertex in edge.verts:
                    if vertex in remaining:remaining.remove(vertex);part.add(vertex);stack.append(vertex)
        components.append(part)
    body=max(components,key=len)
    bmesh.ops.delete(bm,geom=[v for part in components if part is not body for v in part],context='VERTS')
    bm.to_mesh(obj.data);bm.free();obj.data.update();native=mesh_statistics(obj)
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    mod=obj.modifiers.new('Reference_hide_and_keratin_planes','DECIMATE');mod.ratio=.054
    mod.use_collapse_triangulate=True;bpy.ops.object.modifier_apply(modifier=mod.name)
    obj.data.validate()
    if obj.data.validate():raise RuntimeError('Gari topology validation is unstable')
    for poly in obj.data.polygons:poly.use_smooth=False
    author_eyes(obj)
    author_material(root,obj)
    return obj,hashlib.sha256(source.read_bytes()).hexdigest(),native


def author_eyes(obj):
    """Almond surfaces embedded 3 mm in front of the actual eye sockets.

    Every vertex is raycast onto the hide. These joined eye surfaces share
    the animal's material, skin and UV, rather than using floating spheres.
    """
    bvh=BVHTree.FromObject(obj,bpy.context.evaluated_depsgraph_get())
    bm=bmesh.new();bm.from_mesh(obj.data);region=bm.faces.layers.int.new('Gari_Eye')
    for sign in (-1,1):
        rings=[]
        for radius_y,radius_z,offset in ((.067,.031,.002),(.052,.023,.003),(.007,.018,.004)):
            ring=[]
            for i in range(16):
                a=2*math.pi*i/16;y=-.90+radius_y*math.cos(a);z=1.08+radius_z*math.sin(a)+.13*(y+.90)
                p,n,_,_=bvh.ray_cast(Vector((sign*2,y,z)),Vector((-sign,0,0)))
                if p is None:raise RuntimeError('Missing Gari eye socket surface')
                ring.append(bm.verts.new(p+n*offset))
            rings.append(ring)
        for layer in range(2):
            for i in range(16):
                face=bm.faces.new((rings[layer][i],rings[layer][(i+1)%16],rings[layer+1][(i+1)%16],rings[layer+1][i]))
                face[region]=1 if layer==0 else 2
        face=bm.faces.new(tuple(rings[-1]));face[region]=3
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces))
    bmesh.ops.triangulate(bm,faces=list(bm.faces))
    bm.to_mesh(obj.data);bm.free();obj.data.update()


def author_material(root,obj):
    """Bake project concept colours into a portable UV albedo, without a service.

    Lateral projection follows the animal's own y/z coordinates. A labelled
    mask defines keratin, nose, claws and amber eyes on the actual surface;
    colour samples outside the concept silhouette use the hide palette.
    """
    import numpy as np
    image=bpy.data.images.load(str(root/'art/concepts/creatures-v1/01-gari-rykhlyak.png'),check_existing=True)
    pixels=np.array(image.pixels[:],dtype=np.float32).reshape(image.size[1],image.size[0],4)
    colour=obj.data.color_attributes.new(name='Gari_Authored_Colour',type='FLOAT_COLOR',domain='CORNER')
    rng=random.Random(171016)
    for poly in obj.data.polygons:
        tint=rng.uniform(.86,1.12)
        for loop_id in poly.loop_indices:
            x,y,z=obj.data.vertices[obj.data.loops[loop_id].vertex_index].co
            px=int(max(0,min(image.size[0]-1,374+8+(y+1.105)/2.21*660)))
            py=int(max(0,min(image.size[1]-1,image.size[1]-1-(76+405-z/1.652*390))))
            rgb=pixels[py,px,:3].copy()
            # Do not project the grey studio background onto the coat.
            if float(rgb.mean())>.48 and float(rgb.max()-rgb.min())<.065:rgb=np.array([.31,.255,.205])
            # Keratin ridge lies along the upper line, including its tail.
            back_height=1.44-.29*max(0,y+.25)
            if y>-.66 and z>back_height and abs(x)<.22:rgb=np.array([.105,.115,.12])
            # The muzzle and ears are layers of red keratin, with dark seams.
            face=y<-.68 and z>.72
            if face:
                seam=(math.sin(y*51+x*31+z*18)> .72)
                rgb=np.array([.16,.135,.12] if seam else [.60,.235,.16])
            if z>1.30 and y<-.40:
                rgb=np.array([.16,.15,.14] if abs(x)<.095 else [.58,.225,.155])
            if y<-.99 and z<.85:rgb=np.array([.055,.06,.058])
            # Paw toes have pale claws at their forward edge.
            if z<.075 and (y<-.80 or .51<y<.64):rgb=np.array([.57,.52,.42])
            eye=obj.data.attributes['Gari_Eye'].data[poly.index].value
            if eye:rgb=np.array([1.0,.57,.055] if eye==2 else [.035,.022,.012])
            rgb=np.clip(rgb*tint,0,1)
            linear=np.where(rgb<=.04045,rgb/12.92,((rgb+.055)/1.055)**2.4)
            colour.data[loop_id].color=(*linear,1)
    obj.data.materials.clear()
    mat=bpy.data.materials.new('Gari_ash_hide_and_keratin');mat.use_nodes=True
    obj.data.materials.append(mat);nodes=mat.node_tree.nodes;links=mat.node_tree.links
    bsdf=nodes.get('Principled BSDF');bsdf.inputs['Roughness'].default_value=.89
    attr=nodes.new('ShaderNodeVertexColor');attr.layer_name=colour.name
    emission=nodes.new('ShaderNodeEmission');links.new(attr.outputs['Color'],emission.inputs['Color'])
    output=nodes.get('Material Output');links.new(emission.outputs[0],output.inputs['Surface'])
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    bpy.ops.object.mode_set(mode='EDIT');bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(66),island_margin=.008)
    bpy.ops.object.mode_set(mode='OBJECT')
    # Give the small eye rings enough texels; generic island packing made
    # their amber iris collapse into a dark line at gameplay distance.
    uv=obj.data.uv_layers.active
    for poly in obj.data.polygons:
        eye=obj.data.attributes['Gari_Eye'].data[poly.index].value
        for loop_id in poly.loop_indices:
            if eye:
                p=obj.data.vertices[obj.data.loops[loop_id].vertex_index].co
                uv.data[loop_id].uv=(.81+(p.y+.967)/.134*.18,.20+(p.z-1.04)/.08*.6)
            else:uv.data[loop_id].uv.x*=.79
    albedo=bpy.data.images.new('Gari_authored_albedo',1024,1024,alpha=False)
    tex=nodes.new('ShaderNodeTexImage');tex.image=albedo;nodes.active=tex
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=1
    scene.render.bake.margin=8;bpy.ops.object.bake(type='EMIT');albedo.pack()
    links.new(bsdf.outputs[0],output.inputs['Surface']);links.new(tex.outputs['Color'],bsdf.inputs['Base Color'])
    nodes.remove(attr);nodes.remove(emission)
    obj.data.color_attributes.remove(obj.data.color_attributes['Gari_Authored_Colour'])
    # Tangent normal stays neutral: the facets are real mesh geometry.
    normal=bpy.data.images.new('Gari_geometry_normal',4,4,alpha=False)
    normal.colorspace_settings.name='Non-Color';normal.pixels=[.5,.5,1,1]*16;normal.pack()
    nt=nodes.new('ShaderNodeTexImage');nt.image=normal
    nm=nodes.new('ShaderNodeNormalMap');links.new(nt.outputs['Color'],nm.inputs['Color']);links.new(nm.outputs[0],bsdf.inputs['Normal'])
    rough=bpy.data.images.new('Gari_matte_roughness',4,4,alpha=False)
    rough.colorspace_settings.name='Non-Color';rough.pixels=[.89,.89,.89,1]*16;rough.pack()
    rt=nodes.new('ShaderNodeTexImage');rt.image=rough;links.new(rt.outputs['Color'],bsdf.inputs['Roughness'])


def create_rig():
    bones=[('Root',(0,0,0),(0,0,.16),None),
        ('Body',(-.06,.45,1.02),(-.06,.10,1.09),'Root'),
        ('Torso',(-.06,.10,1.09),(-.06,-.30,1.15),'Body'),
        ('Neck',(-.06,-.30,1.15),(-.06,-.63,1.19),'Torso'),
        ('Head',(.08,-.63,1.19),(.08,-1.02,.82),'Neck'),
        ('Jaw',(.08,-.80,.89),(.08,-1.02,.72),'Head'),
        ('Ear.L',(.26,-.64,1.28),(.32,-.66,1.61),'Head'),
        ('Ear.R',(-.10,-.64,1.28),(-.16,-.66,1.61),'Head'),
        ('Tail1',(-.10,.64,1.07),(-.13,.80,.91),'Body'),
        ('Tail2',(-.13,.80,.91),(-.16,.96,.73),'Tail1'),
        ('Tail3',(-.16,.96,.73),(-.18,1.105,.61),'Tail2')]
    for sign,side in ((1,'L'),(-1,'R')):
        # The generated stance is slightly staggered. Preserve it in the bind
        # pose rather than forcing the native surface into a symmetric cage.
        def p(x,y,z):return (sign*x-.06,y,z)
        bones.extend([
            ('FrontUpper.'+side,p(.28,-.43,1.10),p(.29,-.40,.58),'Torso'),
            ('FrontLower.'+side,p(.29,-.40,.58),p(.30,-.70,.12),'FrontUpper.'+side),
            ('FrontFoot.'+side,p(.30,-.70,.12),p(.30,-.83,.035),'FrontLower.'+side),
            ('RearUpper.'+side,p(.25,.46,1.02),p(.25,.26,.64),'Body'),
            ('RearLower.'+side,p(.25,.26,.64),p(.25,.74,.32),'RearUpper.'+side),
            ('RearHock.'+side,p(.25,.74,.32),p(.25,.71,.12),'RearLower.'+side),
            ('RearFoot.'+side,p(.25,.71,.12),p(.25,.61,.035),'RearHock.'+side)])
    data=bpy.data.armatures.new('Gari_Anatomical_Skeleton')
    rig=bpy.data.objects.new('Gari_Reference_Rig',data);bpy.context.collection.objects.link(rig)
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True);bpy.context.view_layer.objects.active=rig
    bpy.ops.object.mode_set(mode='EDIT')
    for name,a,b,parent in bones:
        bone=data.edit_bones.new(name);bone.head=a;bone.tail=b
        if parent:bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode='OBJECT')
    return rig


def skin_surface(obj,rig):
    groups={b.name:obj.vertex_groups.new(name=b.name) for b in rig.data.bones}
    def distance(point,bone):
        a=bone.head_local;ab=bone.tail_local-a
        t=max(0,min(1,(point-a).dot(ab)/ab.length_squared))
        return (point-(a+ab*t)).length
    def nearest(point,names):
        scores={n:1/(distance(point,rig.data.bones[n])+.025)**5 for n in names}
        total=sum(scores.values());return {n:w/total for n,w in scores.items()}
    for v in obj.data.vertices:
        x,y,z=v.co;side='L' if x>=-.06 else 'R';lateral=abs(x+.06)
        head=smooth(-.43,-.76,y)*smooth(.58,.91,z)
        if z<.15 and lateral>.13:
            weights={('FrontFoot.' if y<.15 else 'RearFoot.')+side:1}
        elif head>.999:
            side='L' if x>=.08 else 'R'
            ear=smooth(.10,.17,abs(x-.08))*smooth(1.27,1.42,z)*smooth(-.36,-.56,y)
            jaw=(1-smooth(.77,.88,z))*smooth(-.79,-.93,y)*(1-smooth(.13,.21,lateral))
            weights={'Head':(1-ear)*(1-jaw),'Ear.'+side:ear,'Jaw':(1-ear)*jaw}
        elif y>.70 and z>.35 and lateral<.22:
            weights=nearest(v.co,['Tail1','Tail2','Tail3'])
        else:
            front=y<.05
            names=[('FrontUpper.' if front else 'RearUpper.')+side,
                ('FrontLower.' if front else 'RearLower.')+side,
                ('FrontFoot.' if front else 'RearHock.')+side]
            if not front:names.append('RearFoot.'+side)
            limb=nearest(v.co,names)
            limb_amount=smooth(.12,.24,lateral)*(1-smooth(.68,1.11,z))
            torso=nearest(v.co,['Body','Torso','Neck'])
            weights={n:w*(1-limb_amount)*(1-head) for n,w in torso.items()}
            for n,w in limb.items():weights[n]=w*limb_amount*(1-head)
            weights['Head']=head
        weights=sorted(((n,w) for n,w in weights.items() if w>.00001),key=lambda a:-a[1])[:4]
        total=sum(w for _,w in weights)
        for n,w in weights:groups[n].add([v.index],w/total,'REPLACE')
    obj.parent=rig;modifier=obj.modifiers.new('Gari_skin','ARMATURE');modifier.object=rig
    bpy.context.view_layer.update();evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluated.to_mesh_clear()
    if error>.00001:raise RuntimeError('Skin changed native Gari silhouette: '+str(error))
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}


def world_translation(bone,delta):
    bone.location=bone.bone.matrix_local.to_quaternion().inverted()@Vector(delta)


def animate(rig):
    scene=bpy.context.scene;scene.render.fps=24
    durations={'idle':64,'walk':40,'run':24,'attack':32,'hurt':16,'death':36}
    for name in ACTIONS:
        action=bpy.data.actions.new(name);action.use_fake_user=True
        rig.animation_data_create();rig.animation_data.action=action;end=durations[name]
        for frame in range(end+1):
            t=frame/end;phase=t*2*math.pi;scene.frame_set(frame)
            for bone in rig.pose.bones:bone.rotation_mode='QUATERNION';bone.matrix_basis=Matrix.Identity(4)
            body=rig.pose.bones['Body'];world_translation(body,(0,0,.003*math.sin(phase)))
            local_world_rotation(rig.pose.bones['Head'],(1,0,0),.012*math.sin(phase))
            local_world_rotation(rig.pose.bones['Jaw'],(1,0,0),.018*max(0,math.sin(phase)))
            for sign,side in ((1,'L'),(-1,'R')):
                local_world_rotation(rig.pose.bones['Ear.'+side],(0,0,1),sign*.045*math.sin(phase+sign*.4))
            local_world_rotation(rig.pose.bones['Tail1'],(0,0,1),.07*math.sin(phase))
            local_world_rotation(rig.pose.bones['Tail2'],(0,0,1),.08*math.sin(phase+.5))
            local_world_rotation(rig.pose.bones['Tail3'],(0,0,1),.10*math.sin(phase+1))
            anticipation=smooth(.03,.48,t)*(1-smooth(.52,.82,t)) if name=='attack' else 0
            if name=='attack':
                local_world_rotation(rig.pose.bones['Neck'],(1,0,0),.10*anticipation)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),.18*anticipation)
                bite=smooth(.35,.52,t)*(1-smooth(.56,.76,t))
                local_world_rotation(rig.pose.bones['Jaw'],(1,0,0),.32*anticipation-.27*bite)
                world_translation(body,(0,-.12*math.sin(math.pi*t),-.035*anticipation))
            if name=='hurt':local_world_rotation(body,(0,1,0),.07*math.sin(math.pi*t))
            bpy.context.view_layer.update()
            if name!='death':
                for side in ('L','R'):
                    for front in (True,False):
                        prefix='Front' if front else 'Rear';upper=prefix+'Upper.'+side;lower=prefix+'Lower.'+side
                        ankle_name=('FrontFoot.' if front else 'RearHock.')+side
                        rest=rig.data.bones[upper];parent=rest.parent
                        hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
                        foot=rig.data.bones[ankle_name].head_local.copy()
                        if name in ('walk','run'):
                            if name=='walk':offset={('L',True):0,('R',True):.5,('L',False):.75,('R',False):.25}[(side,front)]
                            else:offset=0 if ((side=='L')==front) else .5
                            p=(t+offset)%1;swing=.30 if name=='walk' else .42
                            stride=.12 if name=='walk' else .22;lift=.055 if name=='walk' else .10
                            if p<swing:
                                u=p/swing;foot.y+=stride*(1-2*smooth(0,1,u));foot.z+=lift*math.sin(math.pi*u)
                            else:foot.y+=stride*(-1+2*(p-swing)/(1-swing))
                        elif name=='attack' and front and side=='L':
                            plant=smooth(.30,.48,t)*(1-smooth(.68,.90,t))
                            foot.y-=.07*plant;foot.z+=.045*plant
                        pole=rig.data.bones[upper].tail_local+(hip-rest.head_local)
                        solve_leg(rig,upper,lower,ankle_name,foot,hip,pole)
                        if not front:
                            foot_bone=rig.pose.bones['RearFoot.'+side];rest_foot=rig.data.bones[foot_bone.name]
                            foot_bone.matrix=Matrix.LocRotScale(foot_bone.matrix.translation,rest_foot.matrix_local.to_quaternion(),Vector((1,1,1)))
                            bpy.context.view_layer.update()
            else:
                fall=smooth(.06,.80,t);local_world_rotation(rig.pose.bones['Root'],(0,1,0),1.48*fall)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),.045*fall)
                for side in ('L','R'):
                    for prefix in ('Front','Rear'):
                        local_world_rotation(rig.pose.bones[prefix+'Upper.'+side],(0,1,0),(-1 if side=='L' else 1)*.12*fall)
            bpy.context.view_layer.update()
            for bone in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
        rig.animation_data.action=None
    rig.animation_data.action=bpy.data.actions['death'];scene.frame_set(durations['death']);bpy.context.view_layer.update()
    corpse_up=rig.pose.bones['Root'].matrix.to_quaternion()@Vector((0,1,0))
    if abs(corpse_up.z)>.20:raise RuntimeError('Gari death must fall sideways')
    rig.animation_data.action=None
    return {'source':'project authored canine walk, diagonal trot and anatomical IK',
        'deathStandingAxisDotUp':round(corpse_up.z,6),'legCount':4,
        'attackTell':'neck lowers, jaws open then bite; forepaw plants during lunge'}


def publish_candidate(root,render=True):
    directory=root/'art/models/gari-reference';report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    file=directory/report['file']
    if hashlib.sha256(file.read_bytes()).hexdigest()!=report['sha256']:raise RuntimeError('Stale Gari report')
    runtime=root/'public/assets/models/wasteland/npc_kromka_gari.glb';shutil.copyfile(file,runtime)
    packaged=root/'art/models/creatures-v1/gari';shutil.copyfile(directory/'gari-reference.blend',packaged/'gari.blend')
    if render:
        for angle in ('front','side','three-quarter'):
            shutil.copyfile(directory/('gari-reference-'+angle+'.png'),packaged/('gari-'+angle+'.png'))
    (packaged/'technical-report.json').write_text(json.dumps({**report,'file':runtime.name,'sourceDirectory':'art/models/gari-reference'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    return report


def build(root,render=True,publish=False):
    surface,source_hash,native=native_surface(root);rig=create_rig()
    weights=skin_surface(surface,rig);motion=animate(rig);ground=lock_action_ground_contact(rig,surface)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    directory=root/'art/models/gari-reference';directory.mkdir(parents=True,exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'gari-reference.blend'))
    file=directory/'npc_gari_reference.glb'
    export_glb(file,rig,[surface],copyright='Gari surface generated with Hunyuan3D 2.0 from Realm of Ashes owned concepts; project anatomical rig, skin and six actions.')
    report={'species':'gari','label':'Гарь','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
        'bytes':file.stat().st_size,'topology':mesh_statistics(surface),'joints':len(rig.data.bones),'maxInfluences':maximum_influences(surface),
        'animations':list(ACTIONS),'groundContact':ground,'source':'Hunyuan3D 2.0 shape from project three-quarter concept; local authored surface materials; project anatomical rig, skin and six actions',
        'rawSourceSHA256':source_hash,'nativeTopology':native,'nativeScale':[1,1,1],'weightValidation':weights,'motion':motion,
        'status':'reference reconstruction; owner artistic acceptance pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render:render_preview(directory,rig,[surface],'gari-reference')
    if publish:publish_candidate(root,render)
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--publish',action='store_true')
    parser.add_argument('--publish-existing',action='store_true');parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    report=publish_candidate(args.root,not args.skip_render) if args.publish_existing else build(args.root,render=not args.skip_render,publish=args.publish)
    print('REFERENCE_GARI='+json.dumps(report,ensure_ascii=False))
