"""Rodin Gen-2.5 Mourner with a native-sized anatomical mustelid rig.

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

import bpy
import bmesh
from mathutils import Vector, Matrix

sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview, export_glb
from build_unified_radscorpion_review import mesh_statistics, maximum_influences, lock_action_ground_contact
from build_reference_listener import smooth, solve_leg
from build_reference_dustling import local_world_rotation

ACTIONS=('idle','walk','run','attack','hurt','death','lure')


def native_surface(root):
    source=root/'art/models/mourner-waterworks/source/mourner-waterworks-clean.blend'
    bpy.ops.wm.open_mainfile(filepath=str(source))
    obj=bpy.data.objects['Mourner_Waterworks_Base']
    for other in list(bpy.data.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    obj.data.transform(obj.matrix_world);obj.matrix_world=Matrix.Identity(4)
    obj.name='Mourner_Reference_Surface'
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update();native=mesh_statistics(obj)
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    mod=obj.modifiers.new('Reference_keratin_and_hide_planes','DECIMATE');mod.ratio=.75
    mod.use_collapse_triangulate=True;bpy.ops.object.modifier_apply(modifier=mod.name)
    obj.data.validate()
    if obj.data.validate():raise RuntimeError('Mourner topology validation is unstable')
    for poly in obj.data.polygons:poly.use_smooth=False
    for mat in obj.data.materials:
        nodes=mat.node_tree.nodes;links=mat.node_tree.links
        bsdf=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        for name in ('Metallic','Roughness'):
            for link in list(bsdf.inputs[name].links):links.remove(link)
        bsdf.inputs['Metallic'].default_value=0;bsdf.inputs['Roughness'].default_value=.78
        rough=bpy.data.images.new('Mourner_matte_roughness',width=4,height=4,alpha=False)
        rough.colorspace_settings.name='Non-Color';rough.pixels=[.78,.78,.78,1]*16;rough.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=rough;links.new(tex.outputs['Color'],bsdf.inputs['Roughness'])
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.18
    return obj,hashlib.sha256(source.read_bytes()).hexdigest(),native


def create_rig():
    bones=[('Root',(0,0,0),(0,0,.14),None),
        ('Body',(0,.15,.43),(0,-.10,.48),'Root'),
        ('Torso',(0,-.10,.48),(0,-.42,.55),'Body'),
        ('Neck',(0,-.42,.55),(0,-.67,.65),'Torso'),
        ('Head',(0,-.67,.65),(0,-.92,.66),'Neck'),
        ('Jaw',(0,-.73,.61),(0,-.94,.60),'Head'),
        ('Ear.L',(.12,-.69,.72),(.16,-.66,.78),'Head'),
        ('Ear.R',(-.12,-.69,.72),(-.16,-.66,.78),'Head'),
        ('Throat.L',(.075,-.68,.55),(.075,-.69,.40),'Neck'),
        ('Throat.R',(-.075,-.68,.55),(-.075,-.69,.40),'Neck'),
        ('Tail1',(0,.34,.39),(0,.52,.25),'Body'),
        ('Tail2',(0,.52,.25),(0,.68,.15),'Tail1'),
        ('Tail3',(0,.68,.15),(0,.81,.10),'Tail2'),
        ('Tail4',(0,.81,.10),(0,.94,.09),'Tail3')]
    for sign,side in ((1,'L'),(-1,'R')):
        def p(x,y,z):return (sign*x,y,z)
        bones.extend([
            ('FrontUpper.'+side,p(.17,-.40,.50),p(.21,-.30,.25),'Torso'),
            ('FrontLower.'+side,p(.21,-.30,.25),p(.22,-.48,.075),'FrontUpper.'+side),
            ('FrontFoot.'+side,p(.22,-.48,.075),p(.22,-.61,.025),'FrontLower.'+side),
            ('RearUpper.'+side,p(.17,.17,.42),p(.22,.02,.24),'Body'),
            ('RearLower.'+side,p(.22,.02,.24),p(.22,.32,.14),'RearUpper.'+side),
            ('RearHock.'+side,p(.22,.32,.14),p(.22,.28,.06),'RearLower.'+side),
            ('RearFoot.'+side,p(.22,.28,.06),p(.22,.14,.025),'RearHock.'+side)])
    data=bpy.data.armatures.new('Mourner_Anatomical_Skeleton')
    rig=bpy.data.objects.new('Mourner_Reference_Rig',data);bpy.context.collection.objects.link(rig)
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
        x,y,z=v.co;side='L' if x>=0 else 'R'
        head=smooth(-.59,-.75,y)*smooth(.54,.63,z)
        if y>.42:
            weights=nearest(v.co,['Tail1','Tail2','Tail3','Tail4'])
        elif z<.075 and abs(x)>.12:
            weights={('FrontFoot.' if y<-.1 else 'RearFoot.')+side:1}
        elif y<-.64 and z>.56:
            ear=smooth(.10,.14,abs(x))*smooth(.72,.76,z)*smooth(-.80,-.70,y)
            jaw=(1-smooth(.60,.64,z))*smooth(-.76,-.88,y)
            weights={'Head':(1-ear)*(1-jaw),'Ear.'+side:ear,'Jaw':(1-ear)*jaw}
        else:
            front=y<-.12
            names=[('FrontUpper.' if front else 'RearUpper.')+side,
                ('FrontLower.' if front else 'RearLower.')+side,
                ('FrontFoot.' if front else 'RearHock.')+side]
            if not front:names.append('RearFoot.'+side)
            limb=nearest(v.co,names)
            limb_amount=smooth(.11,.19,abs(x))*(1-smooth(.22,.48,z))
            torso=nearest(v.co,['Body','Torso','Neck'])
            weights={n:w*(1-limb_amount)*(1-head) for n,w in torso.items()}
            for n,w in limb.items():weights[n]=w*limb_amount*(1-head)
            weights['Head']=head
            # The paired bags lie below the jaw, separate from either foreleg.
            sac=smooth(-.50,-.66,y)*(1-smooth(.48,.60,z))*smooth(.28,.39,z)*(1-smooth(.12,.19,abs(x)))
            weights={n:w*(1-sac) for n,w in weights.items()}
            weights['Throat.'+side]=sac
        weights=sorted(((n,w) for n,w in weights.items() if w>.00001),key=lambda a:-a[1])[:4]
        total=sum(w for _,w in weights)
        for n,w in weights:groups[n].add([v.index],w/total,'REPLACE')
    obj.parent=rig;modifier=obj.modifiers.new('Mourner_skin','ARMATURE');modifier.object=rig
    bpy.context.view_layer.update();evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluated.to_mesh_clear()
    if error>.00001:raise RuntimeError('Skin changed native Mourner silhouette: '+str(error))
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}


def world_translation(bone,delta):
    bone.location=bone.bone.matrix_local.to_quaternion().inverted()@Vector(delta)


def animate(rig):
    scene=bpy.context.scene;scene.render.fps=24
    durations={'idle':64,'walk':40,'run':24,'attack':32,'hurt':16,'death':36,'lure':48}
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
            local_world_rotation(rig.pose.bones['Tail2'],(0,0,1),.06*math.sin(phase+.5))
            local_world_rotation(rig.pose.bones['Tail3'],(0,0,1),.08*math.sin(phase+1))
            local_world_rotation(rig.pose.bones['Tail4'],(0,0,1),.05*math.sin(phase+1.5))
            for side in ('L','R'):
                sac=rig.pose.bones['Throat.'+side]
                inflation=.025*math.sin(phase)
                if name=='lure':inflation=.40*smooth(.05,.30,t)*(1-smooth(.65,1,t))*(.9+.1*math.sin(phase*4))
                sac.scale=Vector((1+inflation,1+inflation*.4,1+inflation*.65))
            if name=='lure':
                call=smooth(.05,.30,t)*(1-smooth(.65,1,t))
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),-.10*call)
                local_world_rotation(rig.pose.bones['Jaw'],(1,0,0),.10*call)
            anticipation=smooth(.03,.48,t)*(1-smooth(.52,.82,t)) if name=='attack' else 0
            if name=='attack':
                local_world_rotation(rig.pose.bones['Neck'],(1,0,0),.07*anticipation)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),.13*anticipation)
                bite=smooth(.35,.52,t)*(1-smooth(.56,.76,t))
                local_world_rotation(rig.pose.bones['Jaw'],(1,0,0),.28*anticipation-.24*bite)
                world_translation(body,(0,-.075*math.sin(math.pi*t),-.018*anticipation))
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
                            stride=.065 if name=='walk' else .12;lift=.025 if name=='walk' else .045
                            if p<swing:
                                u=p/swing;foot.y+=stride*(1-2*smooth(0,1,u));foot.z+=lift*math.sin(math.pi*u)
                            else:foot.y+=stride*(-1+2*(p-swing)/(1-swing))
                        elif name=='attack' and front and side=='L':
                            plant=smooth(.30,.48,t)*(1-smooth(.68,.78,t))
                            foot.y-=.05*plant;foot.z+=.035*plant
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
    if abs(corpse_up.z)>.20:raise RuntimeError('Mourner death must fall sideways')
    rig.animation_data.action=None
    return {'source':'project authored short-legged four-beat walk, diagonal bound, paired vocal sacs and anatomical IK',
        'deathStandingAxisDotUp':round(corpse_up.z,6),'legCount':4,
        'attackTell':'lowered neck, opening jaw and forepaw plant before lunge and bite'}


def publish_candidate(root,render=True):
    directory=root/'art/models/mourner-waterworks';report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    file=directory/report['file']
    if hashlib.sha256(file.read_bytes()).hexdigest()!=report['sha256']:raise RuntimeError('Stale Mourner report')
    runtime=root/'public/assets/models/wasteland/npc_kromka_mourner.glb';shutil.copyfile(file,runtime)
    packaged=root/'art/models/creatures-v1/mourner';shutil.copyfile(directory/'mourner-waterworks.blend',packaged/'mourner.blend')
    if render:
        for angle in ('front','side','three-quarter'):
            shutil.copyfile(directory/('mourner-waterworks-'+angle+'.png'),packaged/('mourner-'+angle+'.png'))
    (packaged/'technical-report.json').write_text(json.dumps({**report,'file':runtime.name,'sourceDirectory':'art/models/mourner-waterworks'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    return report


def build(root,render=True,publish=False):
    surface,source_hash,native=native_surface(root);rig=create_rig()
    weights=skin_surface(surface,rig);motion=animate(rig);ground=lock_action_ground_contact(rig,surface,action_names=ACTIONS)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    directory=root/'art/models/mourner-waterworks';directory.mkdir(parents=True,exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'mourner-waterworks.blend'))
    file=directory/'npc_mourner_reference.glb'
    export_glb(file,rig,[surface],copyright='Mourner surface and textures generated with Rodin Gen-2.5 Medium from three Realm of Ashes owned concept views; project anatomical rig, skin and seven actions including paired throat-sac lure.')
    report={'species':'mourner','label':'Плакальщик','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
        'bytes':file.stat().st_size,'topology':mesh_statistics(surface),'joints':len(rig.data.bones),'maxInfluences':maximum_influences(surface),
        'animations':list(ACTIONS),'groundContact':ground,'source':'Rodin Gen-2.5 Medium from three project concept views; project anatomical rig, skin and seven actions including paired throat-sac lure',
        'rawSourceSHA256':hashlib.sha256((directory/'source/mourner-waterworks-raw.glb').read_bytes()).hexdigest(),
        'packedSourceSHA256':source_hash,'nativeTopology':native,'nativeScale':[1,1,1],'weightValidation':weights,'motion':motion,
        'status':'reference reconstruction; owner artistic acceptance pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render:render_preview(directory,rig,[surface],'mourner-waterworks')
    if publish:publish_candidate(root,render)
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--publish',action='store_true')
    parser.add_argument('--publish-existing',action='store_true');parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    report=publish_candidate(args.root,not args.skip_render) if args.publish_existing else build(args.root,render=not args.skip_render,publish=args.publish)
    print('REFERENCE_MOURNER='+json.dumps(report,ensure_ascii=False))
