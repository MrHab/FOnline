"""Rig the newer native-sized art candidates without publishing new skins."""
import argparse,hashlib,json,math,sys
from pathlib import Path
import bpy
from mathutils import Matrix,Vector
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_creature_combat_animations import add_actions,rotate,move,ease
from build_kromka_creatures import export_glb
from build_reference_listener import solve_leg
from build_unified_radscorpion_review import lock_action_ground_contact,maximum_influences

def skeleton(rows,name):
    data=bpy.data.armatures.new(name);rig=bpy.data.objects.new(name,data);bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active=rig;rig.select_set(True);bpy.ops.object.mode_set(mode='EDIT')
    for name,a,b,parent in rows:
        bone=data.edit_bones.new(name);bone.head=a;bone.tail=b
        if parent:bone.parent=data.edit_bones[parent]
    bpy.ops.object.mode_set(mode='OBJECT');return rig

def create_rig(obj,cow):
    lo=Vector([min(v.co[i] for v in obj.data.vertices) for i in range(3)]);hi=Vector([max(v.co[i] for v in obj.data.vertices) for i in range(3)]);w,d,h=hi-lo
    def p(x,y,z):return (x*w,y*d,z*h)
    if cow:
        rows=[('Root',p(0,0,0),p(0,0,.1),None),('Body',p(0,.25,.65),p(0,.03,.65),'Root'),
              ('Torso',p(0,.03,.65),p(0,-.13,.66),'Body'),('Neck',p(0,-.13,.66),p(0,-.29,.62),'Torso'),
              ('Head',p(0,-.29,.62),p(0,-.46,.40),'Neck'),('Jaw',p(0,-.34,.43),p(0,-.47,.34),'Head'),
              ('Tail1',p(0,.39,.68),p(0,.44,.44),'Body'),('Tail2',p(0,.44,.44),p(0,.47,.23),'Tail1')]
        for side,sign in [('L',1),('R',-1)]:
            rows.append(('Ear.'+side,p(sign*.23,-.28,.67),p(sign*.43,-.28,.63),'Head'))
            # Landmarks measured from native leg cross-sections: front hoof
            # y=-.145D, rear hoof y=.40D, and the rear hock at y=.45D.
            rows.extend([('FrontUpper.'+side,p(sign*.24,-.14,.58),p(sign*.18,-.13,.30),'Torso'),
                ('FrontLower.'+side,p(sign*.18,-.13,.30),p(sign*.18,-.145,.08),'FrontUpper.'+side),
                ('FrontFoot.'+side,p(sign*.18,-.145,.08),p(sign*.18,-.19,.02),'FrontLower.'+side),
                ('RearUpper.'+side,p(sign*.27,.28,.65),p(sign*.22,.26,.42),'Body'),
                ('RearLower.'+side,p(sign*.22,.26,.42),p(sign*.19,.45,.23),'RearUpper.'+side),
                ('RearHock.'+side,p(sign*.19,.45,.23),p(sign*.18,.40,.08),'RearLower.'+side),
                ('RearFoot.'+side,p(sign*.18,.40,.08),p(sign*.18,.35,.02),'RearHock.'+side)])
    else:
        rows=[('root',p(0,0,0),p(0,0,.1),None),('pelvis',p(0,0,.51),p(0,0,.59),'root'),
              ('spine_01',p(0,0,.59),p(0,0,.68),'pelvis'),('spine_02',p(0,0,.68),p(0,0,.78),'spine_01'),
              ('neck_01',p(0,0,.78),p(0,-.03,.86),'spine_02'),('head',p(0,-.03,.86),p(0,-.04,.97),'neck_01'),
              ('jaw',p(0,-.12,.88),p(0,-.26,.85),'head')]
        for side,sign in [('l',1),('r',-1)]:
            rows.extend([('clavicle_'+side,p(sign*.07,0,.79),p(sign*.29,0,.80),'spine_02'),
                ('upperarm_'+side,p(sign*.29,0,.80),p(sign*.39,0,.64),'clavicle_'+side),
                ('lowerarm_'+side,p(sign*.39,0,.64),p(sign*.44,-.02,.49),'upperarm_'+side),
                ('hand_'+side,p(sign*.44,-.02,.49),p(sign*.46,-.03,.42),'lowerarm_'+side),
                ('thigh_'+side,p(sign*.12,0,.52),p(sign*.14,-.03,.29),'pelvis'),
                ('calf_'+side,p(sign*.14,-.03,.29),p(sign*.14,0,.065),'thigh_'+side),
                ('foot_'+side,p(sign*.14,0,.065),p(sign*.14,-.28,.025),'calf_'+side)])
    return skeleton(rows,'Lantern_Cow_Rig' if cow else 'Burned_Bare_Rig'),(w,d,h)

def skin(obj,rig,size,cow):
    w,d,h=size;groups={b.name:obj.vertex_groups.new(name=b.name) for b in rig.data.bones}
    def nearest(v,names):
        scores=[]
        for name in names:
            b=rig.data.bones[name];ab=b.tail_local-b.head_local;t=max(0,min(1,(v-b.head_local).dot(ab)/ab.length_squared))
            scores.append((name,1/((v-b.head_local-ab*t).length+.012*h)**4))
        scores=sorted(scores,key=lambda r:-r[1])[:4];total=sum(s for _,s in scores);return [(n,s/total) for n,s in scores]
    for v in obj.data.vertices:
        x,y,z=v.co;side=('L' if x>=0 else 'R') if cow else ('l' if x>=0 else 'r')
        blended=None
        if cow:
            if y/d<-.28 and z/h>.30:names=['Head','Neck','Jaw','Ear.'+side] if abs(x)/w>.24 else ['Head','Neck','Jaw']
            elif y/d>.47 and z/h>.25 and abs(x)/w<.08:names=['Tail1','Tail2']
            elif z/h<.65 and abs(x)/w>.025 and (y/d<.02 or y/d>.20):
                prefix='Front' if y/d<.06 else 'Rear';names=[prefix+s+'.'+side for s in (('Upper','Lower','Foot') if prefix=='Front' else ('Upper','Lower','Hock','Foot'))]
                # The central abdominal sheet must follow the torso, never
                # stretch as a skirt between the two kicking hind legs.
                hip_y=-.18 if prefix=='Front' else .30
                amount=(1-ease(.05,.16,abs(y/d-hip_y)))*ease(.10,.20,abs(x)/w)*(1-ease(.23,.62,z/h))
                if y/d<0 or y/d>.22:amount=max(amount,1-ease(.30,.45,z/h))
                body=dict(nearest(v.co,['Body','Torso','Neck']));limb=dict(nearest(v.co,names))
                blended={n:s*(1-amount) for n,s in body.items()}
                for n,s in limb.items():blended[n]=blended.get(n,0)+s*amount
                if z/h<.09:names=[prefix+'Foot.'+side]
                if z/h<.09:blended=None
            else:names=['Body','Torso','Neck']
            # Horns and living light pods move rigidly with the skull.
            if y/d<-.20 and z/h>.76:names=['Head']
        else:
            if z/h>.84:names=['head','neck_01','jaw']
            elif abs(x)/w>.25 and z/h>.40:names=['upperarm_'+side,'lowerarm_'+side,'hand_'+side,'clavicle_'+side]
            elif z/h<.52:names=['thigh_'+side,'calf_'+side,'foot_'+side,'pelvis']
            else:names=['pelvis','spine_01','spine_02','neck_01']
            if z/h<.075:names=['foot_'+side]
            if abs(x)/w>.36 and z/h<.51:names=['hand_'+side]
        weights=nearest(v.co,names) if blended is None else sorted(blended.items(),key=lambda r:-r[1])[:4]
        total=sum(s for _,s in weights)
        for name,weight in weights:groups[name].add([v.index],weight/total,'REPLACE')
    obj.parent=rig;obj.modifiers.new('Native anatomical skin','ARMATURE').object=rig
    bpy.context.view_layer.update();evaluation=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluation.to_mesh()
    error=max((a.co-b.co).length for a,b in zip(obj.data.vertices,mesh.vertices));evaluation.to_mesh_clear()
    if error>1e-5:raise RuntimeError('Skin changed native sculpture '+str(error))
    return {'maximumRestPoseDisplacementMetres':error,'maximumInfluences':maximum_influences(obj)}

def base_actions(rig,cow,size,obj):
    w,d,h=size;scene=bpy.context.scene;scene.render.fps=24
    for name,seconds in [('idle',2.4),('walk',1.5),('run',.9),('attack',1.1),('hurt',.65),('death',1.5)]:
        action=bpy.data.actions.new(name);action.use_fake_user=True;rig.animation_data_create();rig.animation_data.action=action;end=round(seconds*24)
        for frame in range(end+1):
            t=frame/end;scene.frame_set(frame)
            for b in rig.pose.bones:b.rotation_mode='QUATERNION';b.matrix_basis=Matrix.Identity(4)
            phase=t*math.tau;body='Body' if cow else 'pelvis';head='Head' if cow else 'head'
            move(rig,body,(0,0,h*.002*math.sin(phase)))
            rotate(rig,head,(0,0,1),.012*math.sin(phase))
            if name in ('walk','run'):
                for side,offset in [('L' if cow else 'l',0),('R' if cow else 'r',.5)]:
                    for prefix,shift in ([('Front',0),('Rear',.5)] if cow else [('',0)]):
                        upper=prefix+'Upper.'+side if cow else 'thigh_'+side
                        lower=prefix+'Lower.'+side if cow else 'calf_'+side
                        footname=(('RearHock.' if prefix=='Rear' else 'FrontFoot.')+side) if cow else 'foot_'+side
                        rest=rig.data.bones[upper];parent=rest.parent
                        hip=(rig.pose.bones[parent.name].matrix@parent.matrix_local.inverted())@rest.head_local
                        target=rig.data.bones[footname].head_local.copy();cycle=(t+offset+shift)%1;swing=.34
                        stride=(d if cow else h)*(.07 if name=='walk' else .12)
                        if cycle<swing:
                            u=cycle/swing;target.y+=stride*(1-2*ease(0,1,u));target.z+=h*(.035 if name=='walk' else .065)*math.sin(math.pi*u)
                        else:target.y+=stride*(-1+2*(cycle-swing)/(1-swing))
                        solve_leg(rig,upper,lower,footname,target,hip,rest.tail_local+(hip-rest.head_local))
                    if not cow:rotate(rig,'upperarm_'+side,(1,0,0),.26*math.sin(phase+offset*math.tau))
            if name=='hurt':rotate(rig,body,(0,1,0),.10*math.sin(math.pi*t))
            if name=='attack':
                rotate(rig,head,(1,0,0),.18*math.sin(math.pi*t))
                if not cow:rotate(rig,'upperarm_r',(1,0,0),-.45*math.sin(math.pi*t))
            if name=='death':rotate(rig,'Root' if cow else 'root',(0,1,0),1.50*ease(.05,.8,t))
            for b in rig.pose.bones:
                for channel in ('location','rotation_quaternion','scale'):b.keyframe_insert(channel,frame=frame,group=b.name)
        for curve in action.fcurves:
            for key in curve.keyframe_points:key.interpolation='LINEAR'
    return lock_action_ground_contact(rig,obj,['idle','walk','run','attack','hurt','death'])

def build(root,id):
    directory=root/'art/models'/id;report_path=directory/'technical-report.json';report=json.loads(report_path.read_text(encoding='utf8'))
    bpy.ops.wm.open_mainfile(filepath=str(directory/(id+'.blend')))
    obj=next(o for o in bpy.context.scene.objects if o.type=='MESH')
    if id=='fold-reference':
        rig=next(o for o in bpy.context.scene.objects if o.type=='ARMATURE');weights=report.get('weightValidation',{})
    else:
        rig,size=create_rig(obj,id=='lantern-cow');weights=skin(obj,rig,size,id=='lantern-cow')
        report['groundContact']=base_actions(rig,id=='lantern-cow',size,obj)
        rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(0);bpy.context.view_layer.update()
        for o in list(bpy.context.scene.objects):
            if o.type=='EMPTY':
                matrix=o.matrix_world.copy();o.parent=rig;o.parent_type='BONE';o.parent_bone='Head';o.matrix_world=matrix
    for o in list(bpy.context.scene.objects):
        if o!=rig and o!=obj and o.type!='EMPTY':bpy.data.objects.remove(o,do_unlink=True)
    config=json.loads((root/'data/kromka/creature-animations.json').read_text(encoding='utf8'))['species'][report['species']]
    ground=add_actions(rig,report['species'],config,[obj]);report.setdefault('groundContact',{}).update(ground)
    bpy.context.preferences.filepaths.save_version=0;bpy.ops.wm.save_as_mainfile(filepath=str(directory/(id+'-animated.blend')))
    file=directory/report['file'];export_glb(file,rig,[obj]+[o for o in bpy.context.scene.objects if o.type=='EMPTY'])
    report.update({'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'bytes':file.stat().st_size,'rig':True,'joints':len(rig.data.bones),
        'animations':sorted(a.name for a in bpy.data.actions if a.use_fake_user),'weightValidation':weights,'combatAnimations':config,
        'animationSource':'tools/blender/animate_creature_candidates.py','animationBlend':id+'-animated.blend',
        'status':'animated native art candidate; no runtime skin replacement; Unity gameplay publication pending'})
    report_path.write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf8');print('CANDIDATE_ANIMATED '+id)

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--root',type=Path,required=True);p.add_argument('--candidate',required=True)
    args=p.parse_args(sys.argv[sys.argv.index('--')+1:])
    for id in args.candidate.split(','):build(args.root,id)
