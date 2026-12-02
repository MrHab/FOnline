"""Polygon Apocalypse-based Burned pilot. Preserves native anatomy and units."""
from __future__ import annotations
import argparse
from array import array
import hashlib
import json
import math
import shutil
import statistics
import sys
from pathlib import Path
import bpy
from mathutils import Matrix, Vector

sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview, export_glb
from build_unified_radscorpion_review import clear_scene, mesh_statistics, maximum_influences, lock_action_ground_contact


def import_base(root, variant):
    source=root/'unity-client/Assets/Synty/PolygonApocalypse/Models/Characters.fbx'
    bpy.ops.import_scene.fbx(filepath=str(source))
    obj=bpy.data.objects['SM_Chr_Zombie_'+variant]
    rig=obj.find_armature()
    for animated in list(bpy.data.objects): animated.animation_data_clear()
    for action in list(bpy.data.actions): bpy.data.actions.remove(action)
    # FBX centimetres and axis conversion are baked into data. Dimensions in
    # world metres do not change; no fitting/resizing of the imported asset.
    mesh_world=obj.matrix_world.copy(); rig_world=rig.matrix_world.copy()
    obj.parent=None; obj.data.transform(mesh_world); obj.matrix_world=Matrix.Identity(4)
    rig.parent=None; rig.data.transform(rig_world); rig.matrix_world=Matrix.Identity(4)
    obj.parent=rig; obj.matrix_parent_inverse=Matrix.Identity(4)
    for bone in rig.pose.bones: bone.matrix_basis=Matrix.Identity(4)
    bpy.context.view_layer.update()
    for other in list(bpy.data.objects):
        if other not in (obj,rig): bpy.data.objects.remove(other,do_unlink=True)
    rig.name='Burned_Polygon_Rig'; obj.name='Burned_Polygon_Surface'
    for material in list(obj.data.materials): print('POLYGON_MATERIAL',material.name)
    material=bpy.data.materials.new('Polygon_original_palette')
    material.use_nodes=True
    shader=material.node_tree.nodes.get('Principled BSDF')
    shader.inputs['Roughness'].default_value=.88
    tex=material.node_tree.nodes.new('ShaderNodeTexImage')
    tex.image=bpy.data.images.load(str(root/'unity-client/Assets/Synty/PolygonApocalypse/Textures/Alt/PolygonApocalypse_01_A.png'))
    tex.interpolation='Closest'
    material.node_tree.links.new(tex.outputs['Color'],shader.inputs['Base Color'])
    obj.data.materials.clear(); obj.data.materials.append(material)
    for poly in obj.data.polygons: poly.material_index=0; poly.use_smooth=False
    return rig,obj


def relaxed_pose(rig):
    for suffix,sign in (('L',1),('R',-1)):
        bone=rig.pose.bones['Shoulder_'+suffix]
        rest=rig.data.bones[bone.name].matrix_local
        bone.matrix=Matrix.Translation(rest.translation) @ Matrix.Rotation(sign*math.radians(72),4,'Y') @ rest.to_quaternion().to_matrix().to_4x4()
        bpy.context.view_layer.update()


def author_surface(root, obj, directory):
    """Paint in surface coordinates, bake onto a unique UV atlas, keep donor topology."""
    mesh=obj.data
    original_uv=mesh.uv_layers.active; original_uv.name='PolygonPaletteUV'
    mask=mesh.color_attributes.new(name='ShiftBurnMask',type='FLOAT_COLOR',domain='POINT')
    for vertex in mesh.vertices:
        x,y,z=vertex.co
        head=math.exp(-(((x-.085)/.13)**2+((z-1.66)/.19)**2)) if z>1.45 else 0
        shoulder=math.exp(-(((x-.19)/.24)**2+((z-1.37)/.22)**2))
        arm=math.exp(-(((x-.56)/.45)**2+((z-1.39)/.14)**2)) if x>.2 else 0
        amount=min(1,max(head*1.5,shoulder*1.3,arm*1.35))
        mask.data[vertex.index].color=(amount,amount,amount,1)
        # Local scar contraction, centimetres at most, preserving body size.
        if z>1.50 and y<-.045:
            vertex.co.y+=.006*amount
            vertex.co.x-=.004*amount
    mat=obj.data.materials[0]; mat.name='Burned_authoring_surface'
    n=mat.node_tree.nodes; links=mat.node_tree.links
    shader=n.get('Principled BSDF'); source=next(node for node in n if node.type=='TEX_IMAGE')
    uv=n.new('ShaderNodeUVMap'); uv.uv_map='PolygonPaletteUV'; links.new(uv.outputs['UV'],source.inputs['Vector'])
    def node(kind): return n.new(kind)
    def math_node(op,a,b=None):
        m=node('ShaderNodeMath'); m.operation=op
        if isinstance(a,(float,int)): m.inputs[0].default_value=a
        else: links.new(a,m.inputs[0])
        if b is not None:
            if isinstance(b,(float,int)): m.inputs[1].default_value=b
            else: links.new(b,m.inputs[1])
        return m.outputs[0]
    color=node('ShaderNodeVertexColor'); color.layer_name='ShiftBurnMask'
    sep=node('ShaderNodeSeparateColor'); links.new(color.outputs['Color'],sep.inputs[0])
    coords=node('ShaderNodeTexCoord')
    noise=node('ShaderNodeTexNoise'); noise.inputs['Scale'].default_value=48; noise.inputs['Detail'].default_value=3
    links.new(coords.outputs['Object'],noise.inputs['Vector'])
    threshold=math_node('MULTIPLY',sep.outputs['Red'],1.8)
    burn=math_node('SUBTRACT',threshold,noise.outputs['Fac']); burn=math_node('MULTIPLY',burn,2.8)
    clamp=node('ShaderNodeClamp'); links.new(burn,clamp.inputs[0]); burn=clamp.outputs[0]
    ramp=node('ShaderNodeValToRGB'); links.new(noise.outputs['Fac'],ramp.inputs[0])
    ramp.color_ramp.elements[0].color=(.002,.0015,.001,1)
    ramp.color_ramp.elements[1].color=(.026,.022,.018,1)
    mix=node('ShaderNodeMixRGB'); mix.blend_type='MIX'; links.new(burn,mix.inputs[0])
    # Keep the native palette and its skin/clothing details outside the burn.
    links.new(source.outputs['Color'],mix.inputs[1]); links.new(ramp.outputs['Color'],mix.inputs[2])
    # Thin, irregular residual fissures restricted to charred tissue. These
    # are baked surface marks; no floating tubes, cubes or light attachments.
    vor=node('ShaderNodeTexVoronoi'); vor.feature='DISTANCE_TO_EDGE'; vor.inputs['Scale'].default_value=30
    links.new(coords.outputs['Object'],vor.inputs['Vector'])
    crack=math_node('LESS_THAN',vor.outputs['Distance'],.007)
    crack=math_node('MULTIPLY',crack,math_node('GREATER_THAN',sep.outputs['Red'],.68))
    crack=math_node('MULTIPLY',crack,math_node('GREATER_THAN',noise.outputs['Fac'],.66))
    fissure=node('ShaderNodeMixRGB'); links.new(crack,fissure.inputs[0]); links.new(mix.outputs[0],fissure.inputs[1])
    fissure.inputs[2].default_value=(.17,.045,.018,1)
    links.new(fissure.outputs[0],shader.inputs['Base Color'])
    shader.inputs['Roughness'].default_value=.94
    emission=node('ShaderNodeMixRGB'); links.new(crack,emission.inputs[0])
    emission.inputs[1].default_value=(0,0,0,1); emission.inputs[2].default_value=(.11,.020,.005,1)
    links.new(emission.outputs[0],shader.inputs['Emission Color']); shader.inputs['Emission Strength'].default_value=.35
    # Independent packed islands prevent marks leaking onto other body parts.
    target_uv=mesh.uv_layers.new(name='BurnedSurfaceUV'); mesh.uv_layers.active=target_uv
    bpy.context.view_layer.objects.active=obj
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True)
    bpy.ops.object.mode_set(mode='EDIT');bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(66),island_margin=.018)
    bpy.ops.object.mode_set(mode='OBJECT')
    mesh.uv_layers['BurnedSurfaceUV'].active_render=True
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=8
    scene.render.bake.use_pass_direct=False;scene.render.bake.use_pass_indirect=False;scene.render.bake.use_pass_color=True
    output=n.get('Material Output'); directory.mkdir(parents=True,exist_ok=True)
    images={}
    for kind in ('albedo','emission'):
        image=bpy.data.images.new('Burned_'+kind,width=2048,height=2048,alpha=False)
        target=node('ShaderNodeTexImage');target.image=image;n.active=target
        if kind=='emission':
            emit=node('ShaderNodeEmission');links.new(emission.outputs[0],emit.inputs['Color']);links.new(emit.outputs[0],output.inputs['Surface'])
        bpy.ops.object.bake(type='DIFFUSE' if kind=='albedo' else 'EMIT',margin=12)
        image.filepath_raw=str(directory/('burned-'+kind+'.png'));image.file_format='PNG';image.save();image.pack()
        images[kind]=image
    # Compare actual saved texels outside the burn with the donor atlas. This
    # catches lost UVs and missing OCIO resources (which otherwise double-gamma
    # the bake and turn unburned skin/clothes white).
    saved=bpy.data.images.load(str(directory/'burned-albedo.png'),check_existing=False)
    original=source.image
    def pixels(image):
        values=array('f',[0])*(image.size[0]*image.size[1]*4)
        image.pixels.foreach_get(values)
        return values
    native_pixels=pixels(original); baked_pixels=pixels(saved)
    def sample(image, values, coords):
        w,h=image.size
        x=min(w-1,max(0,int((coords[0]%1)*w)))
        y=min(h-1,max(0,int((coords[1]%1)*h)))
        offset=4*(y*w+x)
        return values[offset:offset+3]
    errors=[]
    mesh.calc_loop_triangles()
    for triangle in mesh.loop_triangles:
        if any(mesh.color_attributes['ShiftBurnMask'].data[v].color[0]>.005 for v in triangle.vertices):continue
        def centroid(name):
            layer=mesh.uv_layers[name]
            return tuple(sum(layer.data[i].uv[k] for i in triangle.loops)/3 for k in (0,1))
        a=sample(original,native_pixels,centroid('PolygonPaletteUV'))
        b=sample(saved,baked_pixels,centroid('BurnedSurfaceUV'))
        errors.append(max(abs(x-y) for x,y in zip(a,b)))
    preservation={'samples':len(errors),'medianChannelError':statistics.median(errors) if errors else 1}
    bpy.data.images.remove(saved)
    if preservation['samples']<100 or preservation['medianChannelError']>.035:
        raise RuntimeError('Unburned Polygon texture was not preserved: '+str(preservation)+'. Use a complete Blender installation with OCIO datafiles.')
    # Ship a standard glTF material. Complex authoring graph remains reproducible
    # in this generator; runtime requires no custom shader or procedural nodes.
    runtime=bpy.data.materials.new('Burned_Polygon_charred_skin');runtime.use_nodes=True
    nodes=runtime.node_tree.nodes; links=runtime.node_tree.links; bsdf=nodes.get('Principled BSDF')
    for kind,image in images.items():
        tex=nodes.new('ShaderNodeTexImage');tex.image=image
        links.new(tex.outputs['Color'],bsdf.inputs['Base Color' if kind=='albedo' else 'Emission Color'])
    bsdf.inputs['Emission Strength'].default_value=.35;bsdf.inputs['Roughness'].default_value=.94
    mesh.materials.clear();mesh.materials.append(runtime)
    mesh.color_attributes.remove(mesh.color_attributes['ShiftBurnMask'])
    mesh.uv_layers.remove(mesh.uv_layers['PolygonPaletteUV'])
    mesh.uv_layers.active=mesh.uv_layers['BurnedSurfaceUV']
    mesh.uv_layers['BurnedSurfaceUV'].active_render=True
    normalize_uvs(mesh)
    mesh.update()
    return preservation


def normalize_uvs(mesh):
    # FBX carries another unused UV set. Export only the baked surface set so
    # runtime shaders do not need a TEXCOORD_1 selector for facial palette data.
    for name in list(mesh.uv_layers.keys()):
        if name!='BurnedSurfaceUV':mesh.uv_layers.remove(mesh.uv_layers[name])
    mesh.uv_layers.active=mesh.uv_layers['BurnedSurfaceUV']
    mesh.uv_layers['BurnedSurfaceUV'].active_render=True


def retarget_actions(root, rig, mesh):
    before=set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(root/'public/assets/models/wasteland/npc_ghoul.glb'))
    imported=[o for o in bpy.data.objects if o not in before]
    source=next(o for o in imported if o.type=='ARMATURE')
    # Normalize the source coordinate conversion without resizing the target.
    source.data.transform(source.matrix_world);source.matrix_world=Matrix.Identity(4)
    source_actions=list(bpy.data.actions)
    def source_name(bone):
        name=bone.name.lower(); stem=name[:-2] if name.endswith(('_l','_r')) else name
        side=name[-1] if name.endswith(('_l','_r')) else ''
        known={'hips':'pelvis','neck':'neck_01','shoulder':'upperarm_'+side,'elbow':'lowerarm_'+side,
               'upperleg':'thigh_'+side,'lowerleg':'calf_'+side,'ankle':'foot_'+side,'toes':'ball_leaf_'+side}
        if stem in known:return known[stem]
        if stem.startswith(('thumb_','indexfinger_','finger_')):
            parent=bone
            while parent and not parent.name.startswith('Hand_'):parent=parent.parent
            side='l' if parent and parent.name=='Hand_L' else 'r'
            finger='thumb' if stem.startswith('thumb') else 'index' if stem.startswith('index') else 'middle'
            index=stem.split('_')[-1].split('.')[0]
            return finger+'_'+index+('_leaf_' if index=='04' else '_')+side
        return name
    names={b.name:source_name(b) for b in rig.data.bones}
    # Compatibility joints for existing equipment. These do not alter or stretch
    # the Polygon surface; missing finger chains inherit the corresponding hand.
    bpy.context.view_layer.objects.active=rig
    bpy.ops.object.select_all(action='DESELECT');rig.select_set(True);bpy.ops.object.mode_set(mode='EDIT')
    original={b.name:b for b in rig.data.edit_bones}
    mapped={new:old for old,new in names.items()}
    for b in source.data.bones:
        if b.name in mapped:continue
        if b.name.startswith(('ring_','pinky_','thumb_04_leaf_')):
            parent_name=b.parent.name
            target_parent=mapped.get(parent_name)
            if target_parent is None:continue
            new=rig.data.edit_bones.new(b.name)
            # Rest offsets follow the target hand's native metrical position.
            source_parent=source.data.bones[parent_name]
            new.head=original[target_parent].head+(b.head_local-source_parent.head_local)
            new.tail=new.head+(b.tail_local-b.head_local)
            new.parent=original[target_parent];original[new.name]=new
            names[new.name]=b.name;mapped[b.name]=new.name
    bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()
    # Rename before keying so both mesh groups and imported animations retain
    # stable hand_r/spine/pelvis names used by the game's equipment system.
    for old,new in names.items():
        if old!=new:
            rig.data.bones[old].name=new
            if old in mesh.vertex_groups:mesh.vertex_groups[old].name=new
    target_names=list(rig.data.bones.keys())
    ratio=rig.data.bones['pelvis'].head_local.z/source.data.bones['pelvis'].head_local.z
    scene=bpy.context.scene;scene.render.fps=24
    for action in source_actions:
        source.animation_data.action=action
        clip=bpy.data.actions.new('pilot_'+action.name);clip.use_fake_user=True
        rig.animation_data_create();rig.animation_data.action=clip
        start,end=[int(v) for v in action.frame_range]
        for frame in range(start,end+1):
            scene.frame_set(frame);bpy.context.view_layer.update()
            for name in target_names:
                pb=rig.pose.bones[name];rest=rig.data.bones[name]
                pb.rotation_mode='QUATERNION';pb.matrix_basis=Matrix.Identity(4)
                bpy.context.view_layer.update()
                if name in source.pose.bones:
                    src=source.pose.bones[name];src_rest=source.data.bones[name]
                    rotation=src.matrix.to_quaternion() @ src_rest.matrix_local.to_quaternion().inverted() @ rest.matrix_local.to_quaternion()
                    location=pb.matrix.translation.copy()
                    if name=='pelvis':location=rest.head_local+(src.matrix.translation-src_rest.head_local)*ratio
                    pb.matrix=Matrix.LocRotScale(location,rotation,Vector((1,1,1)))
                    bpy.context.view_layer.update()
                pb.keyframe_insert('location',frame=frame);pb.keyframe_insert('rotation_quaternion',frame=frame);pb.keyframe_insert('scale',frame=frame)
        rig.animation_data.action=None
    for obj in imported:bpy.data.objects.remove(obj,do_unlink=True)
    for action in source_actions:action.use_fake_user=False;bpy.data.actions.remove(action)
    for action in bpy.data.actions:
        if action.name.startswith('pilot_'):action.name=action.name[6:]
    for pb in rig.pose.bones:pb.matrix_basis=Matrix.Identity(4)
    bpy.context.view_layer.update()
    return lock_action_ground_contact(rig,mesh)


def build(root, render=True, publish=False):
    clear_scene();rig,obj=import_base(root,'Male_02')
    directory=root/'art/models/burned-polygon';directory.mkdir(parents=True,exist_ok=True)
    native=mesh_statistics(obj);native_vertices=[v.co.copy() for v in obj.data.vertices]
    preservation=author_surface(root,obj,directory/'textures')
    ground=retarget_actions(root,rig,obj)
    rig.animation_data.action=bpy.data.actions['idle'];bpy.context.scene.frame_set(1);bpy.context.view_layer.update()
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'burned-polygon.blend'))
    output=directory/'npc_burned_polygon.glb';export_glb(output,rig,[obj],
        copyright='Derived from Synty Polygon Apocalypse, SM_Chr_Zombie_Male_02. Realm of Ashes surface adaptation and animation retargeting.')
    report={'species':'burned','label':'Выжженный','file':output.name,'sha256':hashlib.sha256(output.read_bytes()).hexdigest(),
            'bytes':output.stat().st_size,'topology':mesh_statistics(obj),'joints':len(rig.data.bones),
            'maxInfluences':maximum_influences(obj),'animations':sorted(a.name for a in bpy.data.actions),'groundContact':ground,
            'source':'Synty Polygon Apocalypse Characters.fbx / SM_Chr_Zombie_Male_02; native geometry, weights, rig and size; original burned surface adaptation; npc_ghoul actions retargeted',
            'nativeTopology':native,'unburnedTexturePreservation':preservation,'maximumSurfaceEditMetres':max((a-v.co).length for a,v in zip(native_vertices,obj.data.vertices)),
            'status':'pilot candidate; requires visual and Unity review'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if render: render_pilot(directory,rig,obj)
    if publish:
        destination=root/'public/assets/models/wasteland/npc_kromka_burned.glb'
        shutil.copyfile(output,destination)
        packaged=root/'art/models/creatures-v1/burned';packaged.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(directory/'burned-polygon.blend',packaged/'burned.blend')
        for angle in ('front','side','three-quarter'):
            if render:shutil.copyfile(directory/('burned-polygon-'+angle+'.png'),packaged/('burned-'+angle+'.png'))
        runtime_report={**report,'file':destination.name,'sourceDirectory':'art/models/burned-polygon'}
        (packaged/'technical-report.json').write_text(json.dumps(runtime_report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
        return runtime_report
    return report


def render_pilot(directory,rig,obj):
    render_preview(directory,rig,[obj],'burned-polygon')
    # Closer head/shoulder views use the actual skinned mesh and same studio.
    scene=bpy.context.scene;camera=scene.camera
    for name,pos,target in (('face',(1.0,-2.3,1.85),(0,-.01,1.55)),('back',(1.5,2.4,1.8),(0,.01,1.3))):
        camera.data.ortho_scale=.80 if name=='face' else 1.45
        camera.location=pos;camera.rotation_euler=(Vector(target)-camera.location).to_track_quat('-Z','Y').to_euler()
        scene.render.filepath=str(directory/('burned-polygon-'+name+'.png'));bpy.ops.render.render(write_still=True)


def reexport(root,publish):
    directory=root/'art/models/burned-polygon'
    bpy.ops.wm.open_mainfile(filepath=str(directory/'burned-polygon.blend'))
    rig=next(o for o in bpy.data.objects if o.type=='ARMATURE')
    mesh=next(o for o in bpy.data.objects if o.type=='MESH')
    normalize_uvs(mesh.data)
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'burned-polygon.blend'))
    output=directory/'npc_burned_polygon.glb'
    export_glb(output,rig,[mesh],copyright='Derived from Synty Polygon Apocalypse, SM_Chr_Zombie_Male_02. Realm of Ashes surface adaptation and animation retargeting.')
    report=json.loads((directory/'technical-report.json').read_text(encoding='utf-8'))
    report.update(sha256=hashlib.sha256(output.read_bytes()).hexdigest(),bytes=output.stat().st_size)
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if publish:
        shutil.copyfile(output,root/'public/assets/models/wasteland/npc_kromka_burned.glb')
        packaged=root/'art/models/creatures-v1/burned'
        shutil.copyfile(directory/'burned-polygon.blend',packaged/'burned.blend')
        (packaged/'technical-report.json').write_text(json.dumps({**report,'file':'npc_kromka_burned.glb','sourceDirectory':'art/models/burned-polygon'},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')


def main():
    argv=sys.argv[sys.argv.index('--')+1:]
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,required=True)
    parser.add_argument('--base-previews',action='store_true')
    parser.add_argument('--publish',action='store_true')
    parser.add_argument('--reexport',action='store_true')
    parser.add_argument('--base-variants',nargs='+',default=('Male_01','Male_02','Female_01','Female_02'))
    args=parser.parse_args(argv)
    if args.reexport:
        reexport(args.root,args.publish);return
    if args.base_previews:
        for variant in args.base_variants:
            clear_scene()
            rig,obj=import_base(args.root,variant); relaxed_pose(rig)
            output=args.root/'art/models/burned-polygon/bases'/variant
            output.mkdir(parents=True,exist_ok=True)
            print('BASE_BOUNDS',variant,[list(obj.matrix_world@Vector(p)) for p in obj.bound_box])
            render_preview(output,rig,[obj],variant)
    else:
        print('POLYGON_BURNED='+json.dumps(build(args.root,publish=args.publish),ensure_ascii=False))


if __name__=='__main__': main()
