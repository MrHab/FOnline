"""Reference-derived Dustling, native-sized surface and anatomical insect rig.

The packed local source is sufficient for offline rebuilds. No generation
credentials or live service calls are used by this generator.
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

sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview, export_glb
from build_unified_radscorpion_review import mesh_statistics, maximum_influences, lock_action_ground_contact

ACTIONS=('idle','walk','run','attack','hurt','death')
LEG_LANDMARKS={
    'Front':((.27,-.30,.49),(.45,-.44,.48),(.64,-.52,.30),(.60,-.64,.035),(.60,-.675,.005)),
    'Middle':((.37,.04,.44),(.57,.06,.49),(.78,.05,.32),(.80,.05,.025),(.80,.02,.005)),
    'Rear':((.30,.47,.50),(.46,.56,.47),(.58,.64,.29),(.63,.65,.03),(.64,.64,.005)),
}


def smooth(a,b,x):
    t=max(0,min(1,(x-a)/(b-a)))
    return t*t*(3-2*t)


def native_surface(root):
    source=root/'art/models/dustling-reference/source/dustling-reference-clean.blend'
    bpy.ops.wm.open_mainfile(filepath=str(source))
    obj=bpy.data.objects['Dustling_Reference_Base']
    for other in list(bpy.data.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    obj.data.transform(obj.matrix_world);obj.matrix_world=Matrix.Identity(4)
    obj.name='Dustling_Reference_Surface'
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update()
    native=mesh_statistics(obj)
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    mod=obj.modifiers.new('Reference_shell_planes','DECIMATE');mod.ratio=.55
    mod.use_collapse_triangulate=True;bpy.ops.object.modifier_apply(modifier=mod.name)
    obj.data.validate()
    if obj.data.validate():raise RuntimeError('Dustling topology validation is unstable')
    for poly in obj.data.polygons:poly.use_smooth=False
    for mat in obj.data.materials:
        nodes=mat.node_tree.nodes;links=mat.node_tree.links
        bsdf=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        for name in ('Metallic','Roughness'):
            for link in list(bsdf.inputs[name].links):links.remove(link)
        bsdf.inputs['Metallic'].default_value=0;bsdf.inputs['Roughness'].default_value=.92
        rough=bpy.data.images.new('Dustling_matte_roughness',width=4,height=4,alpha=False)
        rough.colorspace_settings.name='Non-Color';rough.pixels=[.92,.92,.92,1]*16;rough.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=rough;links.new(tex.outputs['Color'],bsdf.inputs['Roughness'])
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.20
    return obj,hashlib.sha256(source.read_bytes()).hexdigest(),native


def create_rig():
    bones=[('Root',(0,0,0),(0,0,.15),None),
        ('Body',(0,.10,.43),(0,-.10,.48),'Root'),
        ('Head',(0,-.30,.49),(0,-.61,.53),'Body'),
        ('ShellFront',(0,.03,.67),(0,-.27,.68),'Body'),
        ('ShellRear',(0,.26,.69),(0,.65,.65),'Body')]
    for sign,side in ((1,'L'),(-1,'R')):
        def p(point):return (sign*point[0],point[1],point[2])
        bones.extend([
            ('Mandible.'+side,p((.17,-.68,.43)),p((.18,-.88,.21)),'Head'),
            ('AntennaBase.'+side,p((.23,-.72,.62)),p((.33,-.85,.72)),'Head'),
            ('AntennaTip.'+side,p((.33,-.85,.72)),p((.48,-.94,.66)),'AntennaBase.'+side)])
        for leg,points in LEG_LANDMARKS.items():
            parent='Body'
            for i,segment in enumerate(('Coxa','Femur','Tibia','Tarsus')):
                name=leg+segment+'.'+side
                bones.append((name,p(points[i]),p(points[i+1]),parent));parent=name
    data=bpy.data.armatures.new('Dustling_Anatomical_Skeleton')
    rig=bpy.data.objects.new('Dustling_Reference_Rig',data);bpy.context.collection.objects.link(rig)
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True);bpy.context.view_layer.objects.active=rig
    bpy.ops.object.mode_set(mode='EDIT')
    for name,a,b,parent in bones:
        bone=data.edit_bones.new(name);bone.head=a;bone.tail=b
        if parent:bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode='OBJECT')
    return rig


def segment_distance(point,bone):
    a=bone.head_local;b=bone.tail_local;ab=b-a
    t=max(0,min(1,(point-a).dot(ab)/ab.length_squared))
    return (point-(a+ab*t)).length


def skin_surface(obj,rig):
    groups={b.name:obj.vertex_groups.new(name=b.name) for b in rig.data.bones}
    for v in obj.data.vertices:
        x,y,z=v.co;side='L' if x>=0 else 'R'
        if y<-.74 and abs(x)>.25 and z>.55:
            names=['AntennaBase.'+side,'AntennaTip.'+side]
            scores={n:1/(segment_distance(v.co,rig.data.bones[n])+.018)**4 for n in names}
            total=sum(scores.values());weights={n:w/total for n,w in scores.items()}
        elif y<-.70 and abs(x)<.35 and z<.50:
            jaw=smooth(-.69,-.82,y)
            weights={'Mandible.'+side:jaw,'Head':1-jaw}
        else:
            names=[leg+segment+'.'+side for leg in LEG_LANDMARKS for segment in ('Coxa','Femur','Tibia','Tarsus')]
            closest=sorted(names,key=lambda n:segment_distance(v.co,rig.data.bones[n]))
            leg=closest[0].split('.')[0]
            for segment in ('Coxa','Femur','Tibia','Tarsus'):leg=leg.replace(segment,'')
            chain=[leg+segment+'.'+side for segment in ('Coxa','Femur','Tibia','Tarsus')]
            scores={n:1/(segment_distance(v.co,rig.data.bones[n])+.022)**5 for n in chain}
            total=sum(scores.values());limb={n:w/total for n,w in scores.items()}
            limb_amount=smooth(.29,.48,abs(x))*(1-smooth(.48,.66,z))
            if z<.10 and abs(x)>.45:limb={leg+'Tarsus.'+side:1};limb_amount=1
            head=smooth(-.26,-.54,y)
            shell=smooth(.53,.70,z)*(1-head)
            rear=smooth(.12,.35,y)
            body={'Head':head,'Body':(1-head)*(1-shell),
                  'ShellFront':shell*(1-rear),'ShellRear':shell*rear}
            total=sum(body.values());body={n:w/total for n,w in body.items()}
            weights={n:w*(1-limb_amount) for n,w in body.items()}
            for n,w in limb.items():weights[n]=w*limb_amount
        weights=sorted(((n,w) for n,w in weights.items() if w>.00001),key=lambda a:-a[1])[:4]
        total=sum(w for _,w in weights)
        for n,w in weights:groups[n].add([v.index],w/total,'REPLACE')
    obj.parent=rig;modifier=obj.modifiers.new('Dustling_skin','ARMATURE');modifier.object=rig
    bpy.context.view_layer.update();evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluated.to_mesh_clear()
    if error>.00001:raise RuntimeError('Skin changed the native Dustling silhouette: '+str(error))
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}


def aim(rig,name,head,tail):
    bone=rig.data.bones[name];pb=rig.pose.bones[name]
    q=(bone.tail_local-bone.head_local).normalized().rotation_difference((tail-head).normalized())@bone.matrix_local.to_quaternion()
    pb.matrix=Matrix.LocRotScale(head,q,Vector((1,1,1)));bpy.context.view_layer.update()


def solve_leg(rig,leg,side,target):
    upper=leg+'Femur.'+side;lower=leg+'Tibia.'+side;foot=leg+'Tarsus.'+side
    bone=rig.data.bones[upper];parent=bone.parent
    hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@bone.head_local
    pole=bone.tail_local+(hip-bone.head_local)
    a=bone.length;b=rig.data.bones[lower].length;axis=target-hip
    distance=min(a+b-.00001,max(abs(a-b)+.00001,axis.length));axis.normalize()
    projected=(pole-hip)-axis*(pole-hip).dot(axis)
    if projected.length<.001:projected=Vector((1 if side=='L' else -1,0,0))
    along=(a*a-b*b+distance*distance)/(2*distance)
    knee=hip+axis*along+projected.normalized()*math.sqrt(max(0,a*a-along*along))
    aim(rig,upper,hip,knee);aim(rig,lower,knee,hip+axis*distance)
    rest=rig.data.bones[foot]
    rig.pose.bones[foot].matrix=Matrix.LocRotScale(hip+axis*distance,rest.matrix_local.to_quaternion(),Vector((1,1,1)))
    bpy.context.view_layer.update()


def local_world_rotation(bone,axis,angle):
    basis=bone.bone.matrix_local.to_quaternion()
    bone.rotation_quaternion=basis.inverted()@Quaternion(axis,angle)@basis


def animate(rig):
    scene=bpy.context.scene;scene.render.fps=24
    durations={'idle':48,'walk':32,'run':20,'attack':28,'hurt':16,'death':36}
    for name in ACTIONS:
        action=bpy.data.actions.new(name);action.use_fake_user=True
        rig.animation_data_create();rig.animation_data.action=action
        end=durations[name]
        for frame in range(end+1):
            t=frame/end;phase=t*math.pi*2;scene.frame_set(frame)
            for bone in rig.pose.bones:bone.rotation_mode='QUATERNION';bone.matrix_basis=Matrix.Identity(4)
            body=rig.pose.bones['Body'];body.location.y=.003*math.sin(phase)
            local_world_rotation(rig.pose.bones['Head'],(1,0,0),.012*math.sin(phase))
            for sign,side in ((1,'L'),(-1,'R')):
                local_world_rotation(rig.pose.bones['AntennaBase.'+side],(0,0,1),sign*.055*math.sin(phase))
                local_world_rotation(rig.pose.bones['AntennaTip.'+side],(1,0,0),.055*math.sin(phase+.5))
                local_world_rotation(rig.pose.bones['Mandible.'+side],(0,0,1),sign*.025*math.sin(phase))
            if name=='attack':
                anticipation=smooth(0,.45,t)*(1-smooth(.5,.8,t))
                local_world_rotation(rig.pose.bones['ShellFront'],(1,0,0),-.065*anticipation)
                local_world_rotation(rig.pose.bones['ShellRear'],(1,0,0),.05*anticipation)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),-.09*math.sin(math.pi*t))
                for sign,side in ((1,'L'),(-1,'R')):
                    local_world_rotation(rig.pose.bones['Mandible.'+side],(0,0,1),sign*.24*anticipation)
            if name=='hurt':local_world_rotation(body,(0,1,0),.08*math.sin(math.pi*t))
            if name=='death':
                fall=smooth(.06,.80,t);local_world_rotation(rig.pose.bones['Root'],(0,1,0),1.48*fall)
                for side in ('L','R'):
                    for leg in LEG_LANDMARKS:
                        local_world_rotation(rig.pose.bones[leg+'Femur.'+side],(0,1,0),(-1 if side=='L' else 1)*.45*fall)
                        local_world_rotation(rig.pose.bones[leg+'Tibia.'+side],(0,1,0),(1 if side=='L' else -1)*.65*fall)
            else:
                bpy.context.view_layer.update()
                for side in ('L','R'):
                    for i,leg in enumerate(LEG_LANDMARKS):
                        target=rig.data.bones[leg+'Tarsus.'+side].head_local.copy()
                        if name in ('walk','run'):
                            p=(t+(.5 if ((i==1)==(side=='L')) else 0))%1
                            stride=.07 if name=='walk' else .11
                            lift=.065 if name=='walk' else .10
                            if p<.45:
                                u=p/.45;target.y+=stride*(1-2*smooth(0,1,u));target.z+=lift*math.sin(math.pi*u)
                            else:target.y+=stride*(-1+2*(p-.45)/.55)
                        solve_leg(rig,leg,side,target)
            bpy.context.view_layer.update()
            for bone in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
        rig.animation_data.action=None
    rig.animation_data.action=bpy.data.actions['death'];scene.frame_set(durations['death']);bpy.context.view_layer.update()
    corpse_up=rig.pose.bones['Root'].matrix.to_quaternion()@Vector((0,1,0))
    if abs(corpse_up.z)>.20:raise RuntimeError('Dustling death must fall sideways')
    rig.animation_data.action=None
    return {'source':'project authored; alternating insect tripod gait and anatomical two-bone IK',
        'legCount':6,'jointsPerLeg':4,'deathStandingAxisDotUp':round(corpse_up.z,6),
        'attackTell':'front and rear shell lift, head and mandibles anticipate the server attack'}


def publish_candidate(root,render=True):
    directory=root/'art/models/dustling-reference';report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    file=directory/report['file']
    if hashlib.sha256(file.read_bytes()).hexdigest()!=report['sha256']:raise RuntimeError('Stale Dustling report')
    runtime=root/'public/assets/models/wasteland/npc_kromka_dustling.glb';shutil.copyfile(file,runtime)
    packaged=root/'art/models/creatures-v1/dustling'
    shutil.copyfile(directory/'dustling-reference.blend',packaged/'dustling.blend')
    if render:
        for angle in ('front','side','three-quarter'):
            shutil.copyfile(directory/('dustling-reference-'+angle+'.png'),packaged/('dustling-'+angle+'.png'))
    (packaged/'technical-report.json').write_text(json.dumps({**report,'file':runtime.name,'sourceDirectory':'art/models/dustling-reference'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    return report


def build(root,render=True,publish=False):
    surface,source_hash,native=native_surface(root)
    rig=create_rig();weights=skin_surface(surface,rig);motion=animate(rig)
    ground=lock_action_ground_contact(rig,surface)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    directory=root/'art/models/dustling-reference';directory.mkdir(parents=True,exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'dustling-reference.blend'))
    file=directory/'npc_dustling_reference.glb'
    export_glb(file,rig,[surface],copyright='Dustling surface generated with Rodin Sketch from Realm of Ashes owned concept views; project anatomical rig, skin and six actions.')
    report={'species':'dustling','label':'Пыльник','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
        'bytes':file.stat().st_size,'topology':mesh_statistics(surface),'joints':len(rig.data.bones),'maxInfluences':maximum_influences(surface),
        'animations':list(ACTIONS),'groundContact':ground,'source':'Rodin Sketch from three project concept views; project anatomical rig, skin and six actions',
        'rawSourceSHA256':source_hash,'nativeTopology':native,'nativeScale':[1,1,1],'weightValidation':weights,'motion':motion,
        'status':'reference reconstruction; owner artistic acceptance pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render:render_preview(directory,rig,[surface],'dustling-reference')
    if publish:publish_candidate(root,render)
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--publish',action='store_true')
    parser.add_argument('--publish-existing',action='store_true');parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    report=publish_candidate(args.root,not args.skip_render) if args.publish_existing else build(args.root,render=not args.skip_render,publish=args.publish)
    print('REFERENCE_DUSTLING='+json.dumps(report,ensure_ascii=False))
