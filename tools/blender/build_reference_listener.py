"""Rig the reference-derived Listener without resizing or replacing its surface.

Raw surface: Rodin Sketch, generated from the project's three concept views.
Animation trajectories: Quaternius Wolf CC0, adapted through anatomical IK.
The raw source is retained; generation credentials are never saved here.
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
from mathutils import Vector, Matrix, Quaternion
from mathutils.geometry import barycentric_transform

sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview, export_glb
from build_unified_radscorpion_review import mesh_statistics, maximum_influences, lock_action_ground_contact

ACTIONS=('idle','walk','run','attack','hurt','death')


def smooth(a,b,x):
    t=max(0,min(1,(x-a)/(b-a)))
    return t*t*(3-2*t)


def native_surface(root):
    source=root/'art/models/listener-reference/source/listener-reference-clean.blend'
    bpy.ops.wm.open_mainfile(filepath=str(source))
    obj=bpy.data.objects['Listener_Reference_Base']
    for other in list(bpy.data.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    obj.data.transform(obj.matrix_world);obj.matrix_world=Matrix.Identity(4)
    obj.name='Listener_Reference_Surface'
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update()
    # A matte animal surface: the generated reflective material obscures folds.
    for mat in obj.data.materials:
        nodes=mat.node_tree.nodes;links=mat.node_tree.links
        bsdf=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        for name in ('Metallic','Roughness'):
            for link in list(bsdf.inputs[name].links):links.remove(link)
        bsdf.inputs['Metallic'].default_value=0;bsdf.inputs['Roughness'].default_value=.92
        rough=bpy.data.images.new('Listener_matte_roughness',width=4,height=4,alpha=False)
        rough.colorspace_settings.name='Non-Color';rough.pixels=[.92,.92,.92,1]*16;rough.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=rough
        links.new(tex.outputs['Color'],bsdf.inputs['Roughness'])
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.22
    return obj,hashlib.sha256(source.read_bytes()).hexdigest()


def sculpt_reference_planes(obj):
    """Retopologize smooth generated patches and build curved ear lamellae.

    Folds follow the actual inner ear surface, with their edges embedded into
    it. UVs are sampled from the same skin; these are not floating accessories.
    The original native silhouette and object scale are retained.
    """
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    mod=obj.modifiers.new('Reference_surface_planes','DECIMATE');mod.ratio=.55
    mod.use_collapse_triangulate=True
    bpy.ops.object.modifier_apply(modifier=mod.name)
    mesh=obj.data;mesh.calc_loop_triangles()
    uv=mesh.uv_layers.active
    vertices=[];faces=[];uvs=[]
    for sign in (-1,1):
        for row in range(9):
            base_z=.845+row*.047
            outer_x=.635+.035*math.sin(math.pi*(row+.5)/9)
            inner_x=.365+.025*abs(row-4)/4
            hit,rim,_,rim_index=obj.ray_cast(Vector((sign*(outer_x+.025),-2,base_z)),Vector((0,1,0)))
            if not hit:raise RuntimeError('Missing pinna rim')
            rim_loops=list(mesh.polygons[rim_index].loop_indices)[:3]
            rim_tex=barycentric_transform(rim,
                *[mesh.vertices[mesh.loops[i].vertex_index].co for i in rim_loops],
                *[Vector((*uv.data[i].uv,0)) for i in rim_loops])
            offset=len(vertices)
            for longitudinal in range(9):
                t=longitudinal/8
                x=sign*(outer_x+(inner_x-outer_x)*t)
                center_z=base_z+.045*math.sin(math.pi*t)*((4-row)/5)
                for transverse in range(5):
                    q=transverse/4
                    z=center_z+(q-.5)*.038*(1-.7*t)
                    hit,point,normal,index=obj.ray_cast(Vector((x,-2,z)),Vector((0,1,0)))
                    if not hit:raise RuntimeError('Lamella outside native pinna')
                    # Embedded edges, a broad angular ridge, and a pointed tip.
                    crest=math.sin(math.pi*q)*math.sin(math.pi*t)**.5
                    point.y+=.004-.052*crest
                    vertices.append(tuple(point));uvs.append(tuple(rim_tex.xy))
            for a in range(8):
                for b in range(4):
                    k=offset+a*5+b
                    triangles=[(k,k+5,k+6),(k,k+6,k+1)]
                    faces.extend([tuple(reversed(f)) if sign>0 else f for f in triangles])
    folds=bpy.data.meshes.new('Reference_curved_lamellae');folds.from_pydata(vertices,[],faces);folds.update()
    layer=folds.uv_layers.new(name=uv.name)
    for poly in folds.polygons:
        for loop in poly.loop_indices:layer.data[loop].uv=uvs[folds.loops[loop].vertex_index]
    fold_obj=bpy.data.objects.new('Listener_lamellae',folds);bpy.context.collection.objects.link(fold_obj)
    for mat in mesh.materials:folds.materials.append(mat)
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);fold_obj.select_set(True)
    bpy.context.view_layer.objects.active=obj;bpy.ops.object.join()
    obj.data.validate(verbose=True)
    if obj.data.validate():raise RuntimeError('Listener surface validation is unstable')
    for poly in obj.data.polygons:poly.use_smooth=False
    return {'nativeSurfaceRetopologyRatio':.55,'curvedLamellae':18,'lamellaEdges':'embedded in native inner pinnae','surfaceShading':'faceted'}


def create_rig():
    bones=[('Root',(0,0,0),(0,0,.16),None),
           ('Body',(0,.18,.78),(0,.05,.89),'Root'),
           ('Torso',(0,.18,.89),(0,-.26,.94),'Body'),
           ('Neck',(0,-.26,.94),(0,-.48,.99),'Torso'),
           ('Head',(0,-.48,.99),(0,-.86,.57),'Neck'),
           ('Jaw',(0,-.56,.66),(0,-.87,.46),'Head'),
           ('Hearing.L',(.22,-.51,1.01),(.59,-.56,1.31),'Head'),
           ('Hearing.R',(-.22,-.51,1.01),(-.59,-.56,1.31),'Head'),
           ('Tail1',(0,.46,1.00),(0,.70,.97),'Body'),
           ('Tail2',(0,.70,.97),(0,.93,.87),'Tail1')]
    for sign,side in ((1,'L'),(-1,'R')):
        def p(x,y,z):return (sign*x,y,z)
        bones.extend([
            ('FrontUpper.'+side,p(.25,-.24,.91),p(.37,-.16,.48),'Torso'),
            ('FrontLower.'+side,p(.37,-.16,.48),p(.53,-.56,.105),'FrontUpper.'+side),
            ('FrontFoot.'+side,p(.53,-.56,.105),p(.55,-.72,.045),'FrontLower.'+side),
            ('RearUpper.'+side,p(.26,.38,.98),p(.35,.29,.46),'Body'),
            ('RearLower.'+side,p(.35,.29,.46),p(.43,.68,.23),'RearUpper.'+side),
            ('RearHock.'+side,p(.43,.68,.23),p(.43,.60,.08),'RearLower.'+side),
            ('RearFoot.'+side,p(.43,.60,.08),p(.43,.49,.045),'RearHock.'+side)])
    data=bpy.data.armatures.new('Listener_Anatomical_Skeleton')
    rig=bpy.data.objects.new('Listener_Reference_Rig',data);bpy.context.collection.objects.link(rig)
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True);bpy.context.view_layer.objects.active=rig
    bpy.ops.object.mode_set(mode='EDIT')
    for name,a,b,parent in bones:
        bone=data.edit_bones.new(name);bone.head=a;bone.tail=b
        if parent:bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode='OBJECT')
    return rig


def skin_surface(obj,rig):
    """Anatomically restricted, normalized weights; rigid digits and pinnae."""
    groups={b.name:obj.vertex_groups.new(name=b.name) for b in rig.data.bones}
    def segment_distance(point,bone):
        a=bone.head_local;b=bone.tail_local;ab=b-a
        t=max(0,min(1,(point-a).dot(ab)/ab.length_squared))
        return (point-(a+ab*t)).length
    def nearest(point,names):
        scores={n:1/(segment_distance(point,rig.data.bones[n])+.035)**4 for n in names}
        total=sum(scores.values());return {n:w/total for n,w in scores.items()}
    for v in obj.data.vertices:
        x,y,z=v.co;side='L' if x>=0 else 'R'
        head=smooth(-.27,-.44,y)*smooth(.43,.64,z)
        if head>.999:
            ear=smooth(.22,.38,abs(x))*smooth(.63,.85,z)
            jaw=(1-smooth(.49,.64,z))*smooth(-.60,-.78,y)*(1-smooth(.19,.28,abs(x)))
            weights={'Head':(1-ear)*(1-jaw),'Hearing.'+side:ear,'Jaw':(1-ear)*jaw}
        elif y>.49 and z>.77 and abs(x)<.16:
            t=smooth(.60,.82,y);weights={'Tail1':1-t,'Tail2':t}
        elif z<.145 and abs(x)>.19:
            weights={('FrontFoot.' if y<.07 else 'RearFoot.')+side:1}
        else:
            front=y<.07
            limb_names=[('FrontUpper.' if front else 'RearUpper.')+side,
                        ('FrontLower.' if front else 'RearLower.')+side,
                        ('FrontFoot.' if front else 'RearHock.')+side]
            if not front:limb_names.append('RearFoot.'+side)
            limb=nearest(v.co,limb_names)
            limb_amount=smooth(.12,.25,abs(x))*(1-smooth(.64,.99,z))
            if z<.65:limb_amount=max(limb_amount,smooth(.12,.21,abs(x)))
            torso=nearest(v.co,['Body','Torso','Neck'])
            weights={n:w*(1-limb_amount)*(1-head) for n,w in torso.items()}
            for n,w in limb.items():weights[n]=w*limb_amount*(1-head)
            weights['Head']=head
        weights=sorted(((n,w) for n,w in weights.items() if w>.00001),key=lambda a:-a[1])[:4]
        total=sum(w for n,w in weights)
        for n,w in weights:groups[n].add([v.index],w/total,'REPLACE')
    obj.parent=rig;modifier=obj.modifiers.new('Listener_skin','ARMATURE');modifier.object=rig
    bpy.context.view_layer.update()
    evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluated.to_mesh_clear()
    if error>.00001:raise RuntimeError('Binding changed the reference silhouette: '+str(error))
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}


def aim(rig,name,head,tail):
    bone=rig.data.bones[name];pb=rig.pose.bones[name]
    rotation=(bone.tail_local-bone.head_local).normalized().rotation_difference((tail-head).normalized())@bone.matrix_local.to_quaternion()
    pb.matrix=Matrix.LocRotScale(head,rotation,Vector((1,1,1)));bpy.context.view_layer.update()


def solve_leg(rig,upper,lower,foot,ankle,hip,pole):
    a=rig.data.bones[upper].length;b=rig.data.bones[lower].length
    direction=ankle-hip;distance=max(abs(a-b)+.0001,min(a+b-.0001,direction.length));axis=direction.normalized()
    projected=(pole-hip)-axis*(pole-hip).dot(axis)
    if projected.length<.001:projected=Vector((0,1,0))
    along=(a*a-b*b+distance*distance)/(2*distance)
    knee=hip+axis*along+projected.normalized()*math.sqrt(max(0,a*a-along*along))
    aim(rig,upper,hip,knee);aim(rig,lower,knee,hip+axis*distance)
    pb=rig.pose.bones[foot];rest=rig.data.bones[foot]
    pb.matrix=Matrix.LocRotScale(hip+axis*distance,rest.matrix_local.to_quaternion(),Vector((1,1,1)))
    bpy.context.view_layer.update()


def animate(root,rig):
    before=set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(root/'public/assets/models/wasteland/npc_ash_wolf.glb'))
    imported=[o for o in bpy.data.objects if o not in before]
    donor=next(o for o in imported if o.type=='ARMATURE')
    originals={a.name:a for a in bpy.data.actions}
    scene=bpy.context.scene;scene.render.fps=24
    donor.animation_data.action=originals['idle'];scene.frame_set(0);bpy.context.view_layer.update()
    foot_names=['FF.L','FF.R','FFB.L','FFB.R']
    baseline={n:donor.matrix_world@donor.pose.bones[n].matrix.translation for n in foot_names}
    source_samples={}
    for name in ACTIONS:
        donor.animation_data.action=originals[name];start,end=originals[name].frame_range
        frames=sorted(set([*range(math.floor(start),math.ceil(end)),end]));samples=[]
        for frame in frames:
            scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame));bpy.context.view_layer.update()
            samples.append((frame,{n:(donor.matrix_world@donor.pose.bones[n].matrix.translation)-baseline[n] for n in foot_names}))
        source_samples[name]=(start,end,samples)
    for other in imported:bpy.data.objects.remove(other,do_unlink=True)
    for action in list(bpy.data.actions):bpy.data.actions.remove(action)
    for name,(start,end,samples) in source_samples.items():
        action=bpy.data.actions.new(name);action.use_fake_user=True
        rig.animation_data_create();rig.animation_data.action=action
        for frame,feet in samples:
            t=(frame-start)/max(1,end-start);phase=t*2*math.pi
            scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame))
            for bone in rig.pose.bones:bone.rotation_mode='QUATERNION';bone.matrix_basis=Matrix.Identity(4)
            bpy.context.view_layer.update()
            body=rig.pose.bones['Body'];body.location.y=.005*math.sin(phase)
            if name=='attack':body.location.y=-.075*math.sin(math.pi*t)
            if name=='hurt':body.rotation_quaternion=Quaternion((0,1,0),.10*math.sin(math.pi*t))
            rig.pose.bones['Head'].rotation_quaternion=Quaternion((1,0,0),(.24 if name=='attack' else .025)*math.sin(math.pi*t if name=='attack' else phase))
            rig.pose.bones['Jaw'].rotation_quaternion=Quaternion((1,0,0),(.26 if name=='attack' else .015)*max(0,math.sin(math.pi*t)))
            for sign,side in ((1,'L'),(-1,'R')):
                rig.pose.bones['Hearing.'+side].rotation_quaternion=Quaternion((0,0,1),sign*.035*math.sin(phase+sign*.2))
            rig.pose.bones['Tail1'].rotation_quaternion=Quaternion((0,0,1),.06*math.sin(phase))
            bpy.context.view_layer.update()
            if name!='death':
                for side in ('L','R'):
                    for front in (True,False):
                        prefix='Front' if front else 'Rear';upper=prefix+'Upper.'+side;lower=prefix+'Lower.'+side
                        ankle_name=('FrontFoot.' if front else 'RearHock.')+side
                        rest=rig.data.bones[upper];parent=rest.parent
                        hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
                        foot=rig.data.bones[ankle_name].head_local.copy()
                        delta=feet[('FF.' if front else 'FFB.')+side]
                        if name in ('walk','run'):
                            foot+=Vector((delta.x*.6,delta.y*.55,max(0,delta.z)*.60))
                        elif name=='attack':foot+=Vector((0,-.025*math.sin(math.pi*t),max(0,delta.z)*.20))
                        pole=rig.data.bones[upper].tail_local+(hip-rest.head_local)
                        solve_leg(rig,upper,lower,ankle_name,foot,hip,pole)
                        if not front:
                            foot_bone=rig.pose.bones['RearFoot.'+side]
                            rest_foot=rig.data.bones[foot_bone.name]
                            foot_bone.matrix=Matrix.LocRotScale(foot_bone.matrix.translation,rest_foot.matrix_local.to_quaternion(),Vector((1,1,1)))
                            bpy.context.view_layer.update()
            else:
                fall=smooth(.08,.80,t);bone=rig.pose.bones['Root']
                # Root local Y points up in the authored armature. Use the
                # world longitudinal axis explicitly, otherwise this is yaw.
                basis=bone.bone.matrix_local.to_quaternion()
                bone.rotation_quaternion=basis.inverted()@Quaternion((0,1,0),1.46*fall)@basis
                rig.pose.bones['Head'].rotation_quaternion=Quaternion((1,0,0),.08*fall)
            bpy.context.view_layer.update()
            for bone in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
        rig.animation_data.action=None
    rig.animation_data.action=bpy.data.actions['death'];scene.frame_set(math.ceil(end));bpy.context.view_layer.update()
    corpse_up=rig.pose.bones['Root'].matrix.to_quaternion()@Vector((0,1,0))
    if abs(corpse_up.z)>.20:raise RuntimeError('Death must fall sideways rather than turn standing')
    rig.animation_data.action=None
    return {'trajectorySource':'Quaternius Wolf CC0 foot cycles','retargeting':'anatomical two-bone IK with native target segment lengths',
            'authoredActions':['idle breathing and listening','attack bite','hurt','side fall death'],'boneCount':len(rig.data.bones),
            'deathStandingAxisDotUp':round(corpse_up.z,6)}


def publish_candidate(root,render=True):
    directory=root/'art/models/listener-reference';report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    file=directory/report['file']
    if hashlib.sha256(file.read_bytes()).hexdigest()!=report['sha256']:raise RuntimeError('Stale reference Listener report')
    runtime=root/'public/assets/models/wasteland/npc_kromka_listener.glb';shutil.copyfile(file,runtime)
    packaged=root/'art/models/creatures-v1/listener';shutil.copyfile(directory/'listener-reference.blend',packaged/'listener.blend')
    for angle in ('front','side','three-quarter'):
        if render:shutil.copyfile(directory/('listener-reference-'+angle+'.png'),packaged/('listener-'+angle+'.png'))
    (packaged/'technical-report.json').write_text(json.dumps({**report,'file':runtime.name,'sourceDirectory':'art/models/listener-reference'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    return report


def build(root,render=True,publish=False):
    surface,source_hash=native_surface(root);native=mesh_statistics(surface)
    detail=sculpt_reference_planes(surface)
    rig=create_rig();weights=skin_surface(surface,rig);motion=animate(root,rig)
    ground=lock_action_ground_contact(rig,surface)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    directory=root/'art/models/listener-reference'
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'listener-reference.blend'))
    file=directory/'npc_listener_reference.glb'
    export_glb(file,rig,[surface],copyright='Listener surface generated with Rodin Sketch from Realm of Ashes owned concepts; Quaternius Wolf CC0 gait trajectories; project rig, skin and actions.')
    report={'species':'listener','label':'Слухач','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
            'bytes':file.stat().st_size,'topology':mesh_statistics(surface),'joints':len(rig.data.bones),'maxInfluences':maximum_influences(surface),
            'animations':list(ACTIONS),'groundContact':ground,'source':'Rodin Sketch from three project concept views; project anatomical rig and skin; Quaternius Wolf CC0 gait trajectories',
            'rawSourceSHA256':source_hash,'nativeTopology':native,'nativeScale':[1,1,1],'referenceDetail':detail,'weightValidation':weights,'motion':motion,
            'status':'reference reconstruction; appearance owner accepted'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render:
        render_preview(directory,rig,[surface],'listener-reference')
        camera=bpy.context.scene.camera;target=Vector((0,-.65,.98));camera.data.ortho_scale=1.15
        camera.location=target+Vector((.30,-2,.35));camera.rotation_euler=(target-camera.location).to_track_quat('-Z','Y').to_euler()
        bpy.context.scene.render.filepath=str(directory/'listener-reference-head.png');bpy.ops.render.render(write_still=True)
    if publish:publish_candidate(root,render)
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--publish',action='store_true')
    parser.add_argument('--publish-existing',action='store_true');parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    print('REFERENCE_LISTENER='+json.dumps(publish_candidate(args.root,not args.skip_render) if args.publish_existing else build(args.root,render=not args.skip_render,publish=args.publish),ensure_ascii=False))
