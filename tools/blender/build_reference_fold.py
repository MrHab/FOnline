"""Native-sized Fold reconstruction with an authored knuckle-walking rig.

Builds a review candidate only. The packed source permits offline rebuilds.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
from pathlib import Path
import sys
import bpy
import bmesh
from mathutils import Vector,Matrix
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import export_glb,render_preview
from build_unified_radscorpion_review import mesh_statistics,maximum_influences,lock_action_ground_contact
from build_reference_listener import smooth,solve_leg
from build_reference_dustling import local_world_rotation

ACTIONS=('idle','walk','run','attack','hurt','death')


def surface(root):
    source=root/'art/models/fold-reference/source/fold-reference-clean.blend'
    bpy.ops.wm.open_mainfile(filepath=str(source));obj=bpy.data.objects['Fold_Reference_Base']
    for other in list(bpy.data.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    obj.data.transform(obj.matrix_world);obj.matrix_world=Matrix.Identity(4)
    obj.name='Fold_Reference_Surface'
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update()
    native=mesh_statistics(obj)
    bpy.context.view_layer.objects.active=obj;obj.select_set(True)
    mod=obj.modifiers.new('Preserve reference fold silhouette','DECIMATE');mod.ratio=.65
    mod.use_collapse_triangulate=True;bpy.ops.object.modifier_apply(modifier=mod.name)
    if obj.data.validate():raise RuntimeError('Invalid Fold source topology')
    for p in obj.data.polygons:p.use_smooth=True
    for mat in obj.data.materials:
        nodes,links=mat.node_tree.nodes,mat.node_tree.links
        shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        for name in ('Metallic','Roughness'):
            for link in list(shader.inputs[name].links):links.remove(link)
        shader.inputs['Metallic'].default_value=0;shader.inputs['Roughness'].default_value=.87
        image=bpy.data.images.new('Fold_matte_roughness',width=4,height=4,alpha=False)
        image.colorspace_settings.name='Non-Color';image.pixels=[.87,.87,.87,1]*16;image.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=image;links.new(tex.outputs['Color'],shader.inputs['Roughness'])
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.25
    return obj,native,hashlib.sha256(source.read_bytes()).hexdigest()


def create_rig(size):
    w,d,h=size
    def p(x,y,z):return (x*w,y*d,z*h)
    bones=[('Root',p(0,0,0),p(0,0,.10),None),
           ('Body',p(0,.20,.48),p(0,.03,.61),'Root'),
           ('Torso',p(0,.03,.61),p(0,-.08,.78),'Body'),
           ('Neck',p(0,-.08,.78),p(0,-.23,.69),'Torso'),
           ('Head',p(0,-.23,.69),p(0,-.45,.43),'Neck')]
    for sign,side in ((1,'L'),(-1,'R')):
        def q(x,y,z):return p(sign*x,y,z)
        bones.extend([
            ('Fold.'+side,q(.13,-.09,.82),q(.15,-.28,.76),'Torso'),
            ('FrontUpper.'+side,q(.26,-.02,.63),q(.36,-.12,.33),'Torso'),
            ('FrontLower.'+side,q(.36,-.12,.33),q(.38,-.36,.085),'FrontUpper.'+side),
            ('FrontFoot.'+side,q(.38,-.36,.085),q(.39,-.45,.025),'FrontLower.'+side),
            ('Knuckles.'+side,q(.39,-.45,.025),q(.40,-.49,.018),'FrontFoot.'+side),
            ('RearUpper.'+side,q(.22,.24,.40),q(.26,.14,.21),'Body'),
            ('RearLower.'+side,q(.26,.14,.21),q(.26,.35,.065),'RearUpper.'+side),
            ('RearFoot.'+side,q(.26,.35,.065),q(.26,.22,.025),'RearLower.'+side)])
    data=bpy.data.armatures.new('Fold_Anatomical_Skeleton')
    rig=bpy.data.objects.new('Fold_Reference_Rig',data);bpy.context.collection.objects.link(rig)
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True);bpy.context.view_layer.objects.active=rig
    bpy.ops.object.mode_set(mode='EDIT')
    for name,a,b,parent in bones:
        bone=data.edit_bones.new(name);bone.head=a;bone.tail=b
        if parent:bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode='OBJECT');return rig


def skin(obj,rig,size):
    w,d,h=size;groups={b.name:obj.vertex_groups.new(name=b.name) for b in rig.data.bones}
    def nearest(point,names):
        scores={}
        for n in names:
            b=rig.data.bones[n];a=b.head_local;ab=b.tail_local-a
            t=max(0,min(1,(point-a).dot(ab)/ab.length_squared))
            scores[n]=1/((point-a-ab*t).length+.022*h)**4
        total=sum(scores.values());return {n:value/total for n,value in scores.items()}
    for v in obj.data.vertices:
        x,y,z=v.co;side='L' if x>=0 else 'R'
        head=smooth(-.16,-.35,y/d)*smooth(.17,.38,z/h)*(1-smooth(.27,.36,abs(x)/w))
        torso=nearest(v.co,['Body','Torso','Neck'])
        weights={n:value*(1-head) for n,value in torso.items()};weights['Head']=head
        fold=smooth(.65,.86,z/h)*(1-smooth(.04,.20,y/d))*smooth(.025,.10,abs(x)/w)*(1-smooth(.25,.35,abs(x)/w))
        weights={n:value*(1-fold) for n,value in weights.items()};weights['Fold.'+side]=fold
        front=y/d<.12;prefix='Front' if front else 'Rear'
        names=[prefix+part+'.'+side for part in ('Upper','Lower','Foot')]
        if front:names.append('Knuckles.'+side)
        limb=nearest(v.co,names)
        amount=smooth(.17,.28,abs(x)/w)*(1-smooth(.33,.65,z/h))
        if z/h<.11 and abs(x)/w>.20:amount=1
        weights={n:value*(1-amount) for n,value in weights.items()}
        for n,value in limb.items():weights[n]=weights.get(n,0)+value*amount
        # Keep the palm and thumb together when the forearm is raised. A
        # distance-only blend otherwise lets a thumb follow the lower arm.
        hand=smooth(.25,.34,-y/d)*(1-smooth(.16,.23,z/h))*smooth(.17,.24,abs(x)/w) if front else 0
        if hand:
            finger=smooth(.42,.48,-y/d)
            weights={n:value*(1-hand) for n,value in weights.items()}
            for n,value in [('FrontFoot.'+side,1-finger),('Knuckles.'+side,finger)]:
                weights[n]=weights.get(n,0)+value*hand
        top=sorted(((n,value) for n,value in weights.items() if value>.00001),key=lambda row:-row[1])[:4]
        total=sum(value for n,value in top)
        for n,value in top:groups[n].add([v.index],value/total,'REPLACE')
    obj.parent=rig;mod=obj.modifiers.new('Fold anatomical skin','ARMATURE');mod.object=rig
    bpy.context.view_layer.update();evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluated.to_mesh_clear()
    if error>.00001:raise RuntimeError('Skin changed native Fold silhouette')
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}


def translation(bone,delta):
    bone.location=bone.bone.matrix_local.to_quaternion().inverted()@Vector(delta)


def animate(rig,size):
    w,d,h=size;scene=bpy.context.scene;scene.render.fps=24
    durations={'idle':72,'walk':48,'run':32,'attack':36,'hurt':18,'death':42}
    for name in ACTIONS:
        action=bpy.data.actions.new(name);action.use_fake_user=True
        rig.animation_data_create();rig.animation_data.action=action;end=durations[name]
        for frame in range(end+1):
            t=frame/end;phase=math.tau*t;scene.frame_set(frame)
            for bone in rig.pose.bones:bone.rotation_mode='QUATERNION';bone.matrix_basis=Matrix.Identity(4)
            body=rig.pose.bones['Body']
            breath=.003*h*math.sin(phase)
            if name in ('walk','run'):breath+=h*(.005 if name=='walk' else .012)*math.sin(phase*2)
            translation(body,(0,0,breath))
            local_world_rotation(rig.pose.bones['Head'],(0,0,1),.012*math.sin(phase))
            local_world_rotation(rig.pose.bones['Torso'],(0,1,0),.008*math.sin(phase))
            for sign,side in ((1,'L'),(-1,'R')):
                local_world_rotation(rig.pose.bones['Fold.'+side],(0,0,1),sign*.012*math.sin(phase))
            tell=smooth(.02,.38,t)*(1-smooth(.40,.70,t)) if name=='attack' else 0
            strike=smooth(.35,.50,t)*(1-smooth(.60,.85,t)) if name=='attack' else 0
            if name=='attack':
                translation(body,(0,d*(.035*tell-.06*strike),breath-.025*h*tell))
                local_world_rotation(rig.pose.bones['Torso'],(1,0,0),-.06*tell+.11*strike)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),.07*strike)
            if name=='hurt':
                local_world_rotation(body,(0,1,0),.07*math.sin(math.pi*t))
                translation(body,(0,.035*d*math.sin(math.pi*t),breath))
            if name=='death':
                fall=smooth(.05,.82,t)
                local_world_rotation(rig.pose.bones['Head'],(1,0,0),.10*fall)
                bpy.context.view_layer.update()
                for sign,side in ((1,'L'),(-1,'R')):
                    for prefix in ('Front','Rear'):
                        upper=prefix+'Upper.'+side;lower=prefix+'Lower.'+side;footname=prefix+'Foot.'+side
                        rest=rig.data.bones[upper];parent=rest.parent
                        hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
                        target=rig.data.bones[footname].head_local.copy()
                        tucked=Vector((sign*.21*w,-.32*d,.33*h)) if prefix=='Front' else Vector((sign*.18*w,.22*d,.18*h))
                        target=target.lerp(tucked,fall)
                        solve_leg(rig,upper,lower,footname,target,hip,rest.tail_local+(hip-rest.head_local))
                # Fold limbs in the native body frame before rolling the
                # whole organism, so the corpse rests on its flank, not a palm.
                local_world_rotation(rig.pose.bones['Root'],(0,1,0),1.50*fall)
            else:
                bpy.context.view_layer.update()
                for sign,side in ((1,'L'),(-1,'R')):
                    for front in (True,False):
                        prefix='Front' if front else 'Rear';upper=prefix+'Upper.'+side;lower=prefix+'Lower.'+side;footname=prefix+'Foot.'+side
                        rest=rig.data.bones[upper];parent=rest.parent
                        hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
                        target=rig.data.bones[footname].head_local.copy()
                        if name in ('walk','run'):
                            offsets={('L',True):0,('R',False):.25,('R',True):.5,('L',False):.75}
                            offset=offsets[(side,front)] if name=='walk' else (0 if (side=='L')==front else .5)
                            cycle=(t+offset)%1;swing=.28 if name=='walk' else .38
                            stride=d*(.065 if name=='walk' else .105);lift=h*(.022 if name=='walk' else .045)
                            if cycle<swing:
                                u=cycle/swing;target.y+=stride*(1-2*smooth(0,1,u));target.z+=lift*math.sin(math.pi*u)
                            else:target.y+=stride*(-1+2*(cycle-swing)/(1-swing))
                        if name=='attack' and front:
                            target.z+=h*(.20*tell+.13*strike)
                            target.y+=d*(.035*tell-.13*strike)
                            target.x-=sign*w*.15*strike
                        pole=rest.tail_local+(hip-rest.head_local)
                        solve_leg(rig,upper,lower,footname,target,hip,pole)
                        if front:
                            local_world_rotation(rig.pose.bones['Knuckles.'+side],(1,0,0),.08*strike)
            bpy.context.view_layer.update()
            for bone in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
        rig.animation_data.action=None
    return {'source':'project-authored heavy four-beat knuckle walk, diagonal hurry, two-arm strike and sideways collapse',
            'limbs':4,'locomotion':'anatomical IK; native segment lengths; no root locomotion baked into world position',
            'durationsFrames':durations,'fps':24}


def build(root,render=True):
    obj,native,source_hash=surface(root)
    size=Vector([max(v.co[i] for v in obj.data.vertices)-min(v.co[i] for v in obj.data.vertices) for i in range(3)])
    rig=create_rig(size);weights=skin(obj,rig,size);motion=animate(rig,size)
    contact=lock_action_ground_contact(rig,obj,action_names=ACTIONS)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    directory=root/'art/models/fold-reference'
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'fold-reference.blend'))
    file=directory/'npc_fold_reference.glb'
    export_glb(file,rig,[obj],copyright='Fold surface generated with Rodin Gen-2.5 High from Realm of Ashes concept; project anatomical rig, skin and six authored animations.')
    report={'species':'fold','label':'Складень','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
        'bytes':file.stat().st_size,'topology':mesh_statistics(obj),'joints':len(rig.data.bones),'maxInfluences':maximum_influences(obj),
        'animations':list(ACTIONS),'groundContact':contact,'rawSourceSHA256':hashlib.sha256((directory/'source/fold-rodin-raw.glb').read_bytes()).hexdigest(),
        'packedSourceSHA256':source_hash,'nativeTopology':native,'nativeScale':[1,1,1],'dimensionsBlenderXYZ':list(size),
        'weightValidation':weights,'motion':motion,'status':'standalone review candidate; not published to Unity; owner artistic acceptance pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print('REFERENCE_FOLD '+json.dumps(report,ensure_ascii=False))
    if render:render_preview(directory,rig,[obj],'fold-reference')


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:]);build(args.root,not args.skip_render)
