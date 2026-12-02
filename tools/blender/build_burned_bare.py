"""Package the unclothed Burned reference as a native-sized static 3D base.

Offline rebuild from the immutable Rodin source. No game asset is replaced.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path
import bpy
import bmesh
import numpy as np
from mathutils import Matrix,Vector
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview
from build_unified_radscorpion_review import mesh_statistics


def bounds(obj):
    lo=Vector([min(v.co[i] for v in obj.data.vertices) for i in range(3)])
    hi=Vector([max(v.co[i] for v in obj.data.vertices) for i in range(3)])
    return lo,hi


def detail_skin(obj):
    """Bake restrained skin mottling and pores without changing the source atlas."""
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=1
    scene.render.bake.use_pass_direct=False;scene.render.bake.use_pass_indirect=False
    scene.render.bake.use_pass_color=True;scene.render.bake.margin=8
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
    audits=[]
    for mat in obj.data.materials:
        nodes,links=mat.node_tree.nodes,mat.node_tree.links
        shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        original=shader.inputs['Base Color'].links[0].from_socket;source=original.node.image
        w,h=source.size;before=np.empty(w*h*4,dtype=np.float32);source.pixels.foreach_get(before)
        rgba=before.reshape(h,w,4);r,g,b=rgba[:,:,0],rgba[:,:,1],rgba[:,:,2]
        orange=(r>.28)&(g>.015)&(g<r*.65)&(b<r*.25)
        luma=r*.2126+g*.7152+b*.0722
        survival=np.clip((luma-.08)/.24,0,1)*(~orange)
        image=bpy.data.images.new('Burned surviving skin detail mask',width=w,height=h,alpha=False)
        image.colorspace_settings.name='Non-Color'
        pixels=np.stack((survival,survival,survival,np.ones_like(survival)),axis=-1).astype(np.float32)
        image.pixels.foreach_set(pixels.ravel());image.update();image.pack()
        mask=nodes.new('ShaderNodeTexImage');mask.image=image
        geometry=nodes.new('ShaderNodeNewGeometry')
        noise=nodes.new('ShaderNodeTexNoise');noise.inputs['Scale'].default_value=48;noise.inputs['Detail'].default_value=3
        links.new(geometry.outputs['Position'],noise.inputs['Vector'])
        ramp=nodes.new('ShaderNodeValToRGB')
        ramp.color_ramp.elements[0].color=(.66,.71,.73,1)
        ramp.color_ramp.elements[1].color=(1.03,.99,.96,1)
        links.new(noise.outputs['Fac'],ramp.inputs[0])
        factor=nodes.new('ShaderNodeMixRGB');factor.inputs[1].default_value=(1,1,1,1)
        links.new(mask.outputs['Color'],factor.inputs[0]);links.new(ramp.outputs['Color'],factor.inputs[2])
        multiply=nodes.new('ShaderNodeMixRGB');multiply.blend_type='MULTIPLY';multiply.inputs[0].default_value=1
        links.new(original,multiply.inputs[1]);links.new(factor.outputs[0],multiply.inputs[2])
        links.new(multiply.outputs[0],shader.inputs['Base Color'])
        fine=nodes.new('ShaderNodeTexNoise');fine.inputs['Scale'].default_value=280;fine.inputs['Detail'].default_value=2
        links.new(geometry.outputs['Position'],fine.inputs['Vector'])
        bump=nodes.new('ShaderNodeBump');bump.inputs['Distance'].default_value=.0012
        power=nodes.new('ShaderNodeMath');power.operation='MULTIPLY';power.inputs[1].default_value=.28
        links.new(mask.outputs['Color'],power.inputs[0]);links.new(power.outputs[0],bump.inputs['Strength'])
        links.new(fine.outputs['Fac'],bump.inputs['Height'])
        old_normal=shader.inputs['Normal'].links[0].from_socket
        links.new(old_normal,bump.inputs['Normal']);links.new(bump.outputs['Normal'],shader.inputs['Normal'])
        albedo=bpy.data.images.new('Burned_bare_textured_skin',width=w,height=h,alpha=False)
        color=nodes.new('ShaderNodeTexImage');color.image=albedo;nodes.active=color
        bpy.ops.object.bake(type='DIFFUSE');albedo.pack()
        normal=bpy.data.images.new('Burned_bare_skin_normal',width=w,height=h,alpha=False)
        normal.colorspace_settings.name='Non-Color'
        target=nodes.new('ShaderNodeTexImage');target.image=normal;nodes.active=target
        scene.render.bake.normal_space='TANGENT';bpy.ops.object.bake(type='NORMAL');normal.pack()
        n=nodes.new('ShaderNodeNormalMap');n.inputs['Strength'].default_value=1
        links.new(target.outputs['Color'],n.inputs['Color']);links.new(n.outputs['Normal'],shader.inputs['Normal'])
        links.new(color.outputs['Color'],shader.inputs['Base Color'])
        after=np.empty_like(before);source.pixels.foreach_get(after)
        if not np.array_equal(before,after):raise RuntimeError('Source skin texture changed')
        audits.append({'sourceAlbedo':source.name,'sourceAlbedoUnchanged':True,'detail':'baked survival-masked skin mottling and tangent-space pores; orange fissures excluded'})
    return audits


def ember_material(obj):
    audit=[]
    for mat in obj.data.materials:
        nodes,links=mat.node_tree.nodes,mat.node_tree.links
        shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        albedo=shader.inputs['Base Color'].links[0].from_node.image
        w,h=albedo.size
        pixels=np.empty(w*h*4,dtype=np.float32);albedo.pixels.foreach_get(pixels)
        rgba=pixels.reshape((h,w,4));r,g,b=rgba[:,:,0],rgba[:,:,1],rgba[:,:,2]
        # A separate emission map selects orange fissures. Albedo is retained
        # byte-for-byte in Blender; surviving skin is never replaced by white.
        mask=(r>.28)&(g>.015)&(g<r*.65)&(b<r*.25)
        fraction=float(np.mean(mask))
        if not .00001<fraction<.15:raise RuntimeError('Unexpected ember mask fraction: '+str(fraction))
        emission=np.zeros_like(rgba);emission[:,:,:3]=rgba[:,:,:3]*mask[:,:,None];emission[:,:,3]=1
        image=bpy.data.images.new('Burned_bare_ember_emission',width=w,height=h,alpha=False)
        image.pixels.foreach_set(emission.ravel());image.update();image.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=image
        links.new(tex.outputs['Color'],shader.inputs['Emission Color']);shader.inputs['Emission Strength'].default_value=1.5
        for name in ('Metallic','Roughness'):
            for link in list(shader.inputs[name].links):links.remove(link)
        shader.inputs['Metallic'].default_value=0;shader.inputs['Roughness'].default_value=.88
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.35
        after=np.empty(w*h*4,dtype=np.float32);albedo.pixels.foreach_get(after)
        if not np.array_equal(pixels,after):raise RuntimeError('Original skin albedo was modified')
        audit.append({'albedo':albedo.name,'width':w,'height':h,'emberTexelFraction':fraction,
                      'sourceAlbedoUnchanged':True,'emissionStrength':1.5})
    return audit


def render_detail(directory,obj):
    scene=bpy.context.scene;camera=scene.camera
    lo,hi=bounds(obj);center=(lo+hi)/2;extent=max(hi-lo)
    for name,direction in [('back',(0,4,.8)),('face',(1,-4,.4))]:
        target=Vector((0,-.01,hi.z*.87)) if name=='face' else center
        camera.data.ortho_scale=hi.z*.34 if name=='face' else extent*1.37
        camera.location=target+Vector(direction).normalized()*extent*3
        camera.rotation_euler=(target-camera.location).to_track_quat('-Z','Y').to_euler()
        scene.render.filepath=str(directory/('burned-bare-'+name+'.png'))
        bpy.ops.render.render(write_still=True)


def build(root,render=True):
    directory=root/'art/models/burned-bare';source=directory/'source/burned-bare-raw.glb'
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(source));bpy.context.view_layer.update()
    meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
    if not meshes:raise RuntimeError('Empty source')
    for obj in meshes:
        world=obj.matrix_world.copy();obj.parent=None;obj.data.transform(world);obj.matrix_world=Matrix.Identity(4)
    bpy.ops.object.select_all(action='DESELECT')
    for obj in meshes:obj.select_set(True)
    bpy.context.view_layer.objects.active=meshes[0]
    if len(meshes)>1:bpy.ops.object.join()
    obj=meshes[0];obj.name='Burned_Bare_Surface'
    for other in list(bpy.context.scene.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    lo,hi=bounds(obj);native_size=hi-lo;delta=Vector((-(lo.x+hi.x)/2,-(lo.y+hi.y)/2,-lo.z))
    for v in obj.data.vertices:v.co+=delta
    bm=bmesh.new();bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update()
    native=mesh_statistics(obj)
    if bpy.context.scene.world is None:bpy.context.scene.world=bpy.data.worlds.new('Burned neutral studio world')
    for image in bpy.data.images:
        if image.size[0]:image.pack()
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'source/burned-bare-clean.blend'))
    mod=obj.modifiers.new('Preserve human anatomy and fissure detail','DECIMATE');mod.ratio=.60
    mod.use_collapse_triangulate=True;bpy.ops.object.modifier_apply(modifier=mod.name)
    if obj.data.validate():raise RuntimeError('Invalid output topology')
    for poly in obj.data.polygons:poly.use_smooth=True
    skin_detail=detail_skin(obj)
    material=ember_material(obj)
    lo,hi=bounds(obj)
    if max(abs((hi-lo)[i]-native_size[i]) for i in range(3))>.005:raise RuntimeError('Native dimensions changed excessively')
    obj['asset_role']='unclothed adult Burned humanoid body base; no baked equipment'
    obj['native_size_preserved']=True
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'burned-bare.blend'))
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
    file=directory/'npc_burned_bare.glb'
    bpy.ops.export_scene.gltf(filepath=str(file),export_format='GLB',use_selection=True,export_yup=True,
        export_animations=False,export_extras=True,export_copyright='Realm of Ashes Burned bare-body concept, Rodin Gen-2.5 High surface and textures; project matte and ember materials.')
    report={'species':'burned','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'bytes':file.stat().st_size,
        'sourceSHA256':hashlib.sha256(source.read_bytes()).hexdigest(),'nativeTopology':native,'topology':mesh_statistics(obj),
        'nativeDimensionsBlenderXYZ':list(native_size),'dimensionsBlenderXYZ':list(hi-lo),
        'boundsBlenderXYZ':{'min':list(lo),'max':list(hi)},'nativeScale':[1,1,1],
        'materials':material,'skinDetail':skin_detail,'rig':False,'animations':[],
        'status':'standalone unclothed body model; rigging, animation and Unity publication are not part of this asset build'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print('BURNED_BARE_ASSET '+json.dumps(report,ensure_ascii=False))
    if render:render_preview(directory,None,[obj],'burned-bare');render_detail(directory,obj)


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:]);build(args.root,not args.skip_render)
