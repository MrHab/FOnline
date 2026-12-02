"""Offline, additive combat clips for the shipped anatomical skeletons.

Original sculpture, skin, native scale and six locomotion/reaction actions
are retained. Damage and world displacement are never authored here.
"""
import argparse,hashlib,json,math,sys
from pathlib import Path
import bpy
from mathutils import Matrix,Vector,Quaternion
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import export_glb
from build_reference_listener import solve_leg
from build_unified_radscorpion_review import lock_action_ground_contact,evaluated_bounds

def ease(a,b,t):
    t=max(0,min(1,(t-a)/(b-a)));return t*t*(3-2*t)

def rotate(rig,name,axis,angle):
    bone=rig.pose.bones.get(name)
    if bone is None:return
    # Increment about a rig-space axis, expressed in the rest bone's basis.
    local=bone.bone.matrix_local.to_quaternion().inverted()@Vector(axis)
    bone.rotation_mode='QUATERNION'
    bone.rotation_quaternion=bone.rotation_quaternion@Quaternion(local,angle)

def move(rig,name,delta):
    bone=rig.pose.bones.get(name)
    if bone:bone.location+=bone.bone.matrix_local.to_quaternion().inverted()@Vector(delta)

def anatomical_feet(rig,attack,t,impact,h,d):
    """Plant support feet with IK; strike limbs leave the ground deliberately."""
    brace=ease(0,.30,t)*(1-ease(impact,1,t))
    hit=ease(.40,impact,t)*(1-ease(impact,.91,t))
    for side in ('L','R'):
        for front in (True,False):
            prefix='Front' if front else 'Rear';upper=prefix+'Upper.'+side;lower=prefix+'Lower.'+side
            footname=(prefix+'Foot.' if front or 'RearHock.'+side not in rig.data.bones else 'RearHock.')+side
            if upper not in rig.data.bones or footname not in rig.data.bones:continue
            rest=rig.data.bones[upper];parent=rest.parent
            hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
            foot=rig.data.bones[footname].head_local.copy()
            if attack=='fold_slam' and front:
                foot.z+=h*(.23*brace-.20*hit);foot.y-=d*.13*hit
            elif attack=='tissue_grab' and front and side=='R':
                foot.z+=h*.13*brace;foot.y-=d*.22*hit;foot.x*=1-.28*hit
            elif attack=='echo_pounce' and front:
                foot.z+=h*.12*brace;foot.y-=d*.14*hit
            elif attack=='shallow_burrow' and front:
                wave=max(0,math.sin(t*math.tau*3+(0 if side=='L' else math.pi)))
                foot.y+=d*.08*wave*brace;foot.z+=h*.06*wave*brace
            elif attack=='bone_charge' and front and side=='R':
                wave=max(0,math.sin(t*math.tau*2))*brace
                foot.y+=d*.07*wave;foot.z+=h*.04*wave
            elif attack=='panic_kick' and not front:
                foot.y+=d*.28*hit;foot.z+=h*.20*hit
            solve_leg(rig,upper,lower,footname,foot,hip,rest.tail_local+(hip-rest.head_local))

def pose(rig,species,attack,t,impact,h,d):
    brace=ease(0,.32,t)*(1-ease(impact,1,t))
    strike=ease(.40,impact,t)*(1-ease(impact,.92,t))
    body='Body' if 'Body' in rig.pose.bones else ('body' if 'body' in rig.pose.bones else 'pelvis')
    head='Head' if 'Head' in rig.pose.bones else 'head';jaw='Jaw' if 'Jaw' in rig.pose.bones else 'jaw'
    if attack=='recover':
        rotate(rig,head,(1,0,0),.10+.015*math.sin(t*math.tau))
        move(rig,body,(0,0,-h*.025+h*.005*math.sin(t*math.tau)))
    elif attack=='ragged_lunge':
        rotate(rig,'spine_02',(1,0,0),.16*brace-.23*strike)
        rotate(rig,'upperarm_r',(1,0,0),-.42*brace+.66*strike)
        rotate(rig,'lowerarm_r',(1,0,0),.35*brace-.20*strike)
        rotate(rig,'upperarm_l',(0,1,0),.18*strike)
    elif attack in ('fold_slam','tissue_grab'):
        rotate(rig,body,(1,0,0),-.09*brace+.14*strike)
        for side,sign in [('L',1),('R',-1)]:
            # Procedural production rig and newer anatomical candidate.
            if 'arm_'+side.lower()+'_upper' in rig.pose.bones:
                amount=(-.80*brace+1.08*strike) if attack=='fold_slam' else ((-.65*strike+.22*brace) if side=='R' else .06*brace)
                rotate(rig,'arm_'+side.lower()+'_upper',(1,0,0),amount)
                rotate(rig,'arm_'+side.lower()+'_lower',(1,0,0),(.25 if attack=='fold_slam' else .65)*strike)
            rotate(rig,'Knuckles.'+side,(1,0,0),.30*strike)
            rotate(rig,'Fold.'+side,(0,0,1),sign*.08*brace)
    elif attack in ('flank_bite','spillway_bite'):
        move(rig,body,(0,-d*.065*strike,-h*.025*brace))
        rotate(rig,'Neck',(1,0,0),.12*brace-.10*strike)
        rotate(rig,head,(1,0,0),-.12*strike)
        rotate(rig,jaw,(1,0,0),.42*brace*(1-ease(impact-.10,impact,t)))
    elif attack=='bone_charge':
        rotate(rig,'Neck',(1,0,0),.24*brace)
        rotate(rig,head,(1,0,0),.18*brace-.12*strike)
        move(rig,body,(0,-d*.055*strike,-h*.025*brace))
    elif attack=='shallow_burrow':
        rotate(rig,'Neck',(1,0,0),.28*brace)
        rotate(rig,head,(1,0,0),.17*brace+.035*math.sin(t*math.tau*6)*brace)
        move(rig,body,(0,0,-h*.06*brace))
    elif attack=='echo_pounce':
        move(rig,body,(0,-d*.065*strike,-h*.065*brace))
        rotate(rig,head,(1,0,0),-.10*strike)
        rotate(rig,jaw,(1,0,0),.27*brace)
        for side,sign in [('L',1),('R',-1)]:rotate(rig,'Hearing.'+side,(0,0,1),sign*.24*brace)
    elif attack=='panic_kick':
        rotate(rig,body,(1,0,0),.08*strike)
        for side in ('l','r'):
            rotate(rig,'leg1_'+side+'_upper',(1,0,0),.70*strike)
            rotate(rig,'leg1_'+side+'_lower',(1,0,0),-.55*strike)
        for name in ['symbiont0','symbiont1','symbiont2']:
            bone=rig.pose.bones.get(name)
            if bone:bone.scale=Vector((1,1,1))*(1+.08*brace*math.sin(t*math.tau*4))
    elif attack=='abrasive_cloud':
        rotate(rig,'ShellFront',(1,0,0),-.20*brace)
        rotate(rig,'ShellRear',(1,0,0),.18*brace)
        for side,sign in [('L',1),('R',-1)]:
            rotate(rig,'Mandible.'+side,(0,0,1),sign*.25*brace)
            rotate(rig,'AntennaBase.'+side,(1,0,0),-.16*brace)
    elif attack=='filter_burrow':
        rotate(rig,head,(1,0,0),.22*brace)
        for side,sign in [('L',1),('R',-1)]:
            rotate(rig,'Mandible.'+side,(0,0,1),sign*(.30*brace-.28*strike))
            rotate(rig,'AntennaBase.'+side,(0,0,1),sign*.12*math.sin(t*math.tau*3)*brace)
    bpy.context.view_layer.update()
    anatomical_feet(rig,attack,t,impact,h,d)

def add_actions(rig,species,definitions,objects):
    scene=bpy.context.scene;scene.render.fps=24
    points=[o.matrix_world@v.co for o in objects for v in o.data.vertices]
    h=max(v.z for v in points)-min(v.z for v in points);d=max(v.y for v in points)-min(v.y for v in points)
    idle=bpy.data.actions.get('idle');rig.animation_data_create();rig.animation_data.action=idle;scene.frame_set(int(idle.frame_range[0]));bpy.context.view_layer.update()
    base={b.name:(b.location.copy(),b.rotation_quaternion.copy(),b.scale.copy()) for b in rig.pose.bones}
    added=[]
    for attack,definition in definitions.items():
        name=definition['clip']
        if name=='lure' and bpy.data.actions.get('lure'):continue
        old=bpy.data.actions.get(name)
        if old:bpy.data.actions.remove(old)
        action=bpy.data.actions.new(name);action.use_fake_user=True;rig.animation_data.action=action
        end=round(definition['seconds']*24)
        for frame in range(end+1):
            scene.frame_set(frame)
            for bone in rig.pose.bones:
                bone.rotation_mode='QUATERNION';bone.location, bone.rotation_quaternion, bone.scale=base[bone.name]
            pose(rig,species,attack,frame/end,definition['impact01'],h,d)
            for bone in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):bone.keyframe_insert(channel,frame=frame,group=bone.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
        added.append(name)
    ground=lock_action_ground_contact(rig,objects[0],added)
    rig.animation_data.action=idle;scene.frame_set(int(idle.frame_range[0]));bpy.context.view_layer.update()
    return ground

def subframe_ground(rig,obj,name):
    """Correct the donor run between keys, not just at integer frames."""
    scene=bpy.context.scene;action=bpy.data.actions[name];rig.animation_data.action=action
    for curve in tuple(action.fcurves):
        if curve.data_path=='location' and curve.array_index==2:action.fcurves.remove(curve)
    start,end=action.frame_range;frames=[start+i/8 for i in range(round((end-start)*8)+1)];values=[]
    for frame in frames:
        rig.location.z=0;scene.frame_set(math.floor(frame),subframe=frame%1);bpy.context.view_layer.update()
        values.append(.001-evaluated_bounds([obj])[0].z)
    curve=action.fcurves.new(data_path='location',index=2,action_group='SubframeGroundContact');curve.keyframe_points.add(len(frames))
    for point,frame,z in zip(curve.keyframe_points,frames,values):point.co=(frame,z);point.interpolation='LINEAR'
    curve.update();return {'samples':len(frames),'subframes':8,'maximumAbsoluteCorrectionMetres':max(map(abs,values))}

def build(root,species):
    directory=root/'art/models/creatures-v1'/species;report_path=directory/'technical-report.json'
    report=json.loads(report_path.read_text(encoding='utf8'));base=directory/(species+'.blend')
    bpy.ops.wm.open_mainfile(filepath=str(base))
    rig=next(o for o in bpy.context.scene.objects if o.type=='ARMATURE')
    objects=[o for o in bpy.context.scene.objects if o.type=='MESH' and o.find_armature()==rig]
    for o in list(bpy.context.scene.objects):
        if o!=rig and o not in objects:bpy.data.objects.remove(o,do_unlink=True)
    contract=json.loads((root/'data/kromka/creature-animations.json').read_text(encoding='utf8'));config=contract['species'][species]
    definitions=dict(config)
    for name in contract.get('supportClips',{}).get(species,[]):definitions[name]={'clip':name,'seconds':2,'impact01':.65}
    ground=add_actions(rig,species,definitions,objects)
    report.pop('subframeGround',None);report.pop('subframeRunGround',None)
    if species in ('listener','burned'):
        dense_clips=['run'] if species=='listener' else ['run','attack']
        report['subframeGround']={name:subframe_ground(rig,objects[0],name) for name in dense_clips}
        # glTF's forced armature bake samples whole frames. Bake eight times
        # denser while preserving every clip's duration in seconds.
        for action in bpy.data.actions:
            for curve in action.fcurves:
                for key in curve.keyframe_points:
                    key.co.x*=8;key.handle_left.x*=8;key.handle_right.x*=8
        bpy.context.scene.render.fps*=8
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/(species+'-combat.blend')))
    file=root/'public/assets/models/wasteland'/report['file'];export_glb(file,rig,objects)
    report.update({'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'bytes':file.stat().st_size,
        'animations':sorted(a.name for a in bpy.data.actions if a.use_fake_user),'combatAnimations':config,
        'combatAnimationSource':str(Path('tools/blender')/Path(__file__).name),'combatBlend':species+'-combat.blend'})
    report['groundContact'].update(ground)
    report_path.write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
    print('COMBAT_ANIMATIONS '+species+' '+report['sha256'])

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--root',type=Path,required=True);p.add_argument('--species',required=True)
    args=p.parse_args(sys.argv[sys.argv.index('--')+1:])
    for species in args.species.split(','):build(args.root,species)
