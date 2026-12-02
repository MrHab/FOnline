"""Reproducible offline packaging of the reviewed Rodin lair sculptures.

Never calls a generation service, edits the immutable source or rescales it.
The output remains a standalone art candidate until reviewed and integrated.
"""
import argparse,hashlib,json,math,sys
from pathlib import Path
import bpy,bmesh
from mathutils import Vector,Matrix
sys.path.insert(0,str(Path(__file__).resolve().parent))
from lair_materials import detail as detail_materials
from lair_ground import sculpt,join_ground,remove_union_fragments,clear_native_opening

def bounds(objects):
    pts=[o.matrix_world@v.co for o in objects for v in o.data.vertices]
    return Vector([min(p[i] for p in pts) for i in range(3)]),Vector([max(p[i] for p in pts) for i in range(3)])

def render(directory,objects,views=None,fast=False):
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=8 if fast else 16
    scene.cycles.use_denoising=True;scene.render.resolution_x=960 if fast else 1280;scene.render.resolution_y=720 if fast else 960
    scene.render.resolution_percentage=100;scene.render.image_settings.file_format='PNG';scene.view_settings.view_transform='AgX'
    world=bpy.data.worlds.new('PreviewOnly studio');world.use_nodes=True;scene.world=world
    world.node_tree.nodes['Background'].inputs['Color'].default_value=(.32,.34,.36,1);world.node_tree.nodes['Background'].inputs['Strength'].default_value=.3
    lo,hi=bounds(objects);center=(lo+hi)/2;extent=max(hi-lo)
    # Bedding dips to -.018: the studio floor stays just below that surface,
    # without exposing the buried closing volume as a tall display plinth.
    floor_z=-.022 if directory.name=='lantern' else -.001
    bpy.ops.mesh.primitive_plane_add(size=extent*200,location=(0,0,floor_z));floor=bpy.context.object;floor.name='PreviewOnly floor'
    mat=bpy.data.materials.new('PreviewOnly warm neutral');mat.use_nodes=True
    mat.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value=(.21,.22,.21,1);mat.node_tree.nodes['Principled BSDF'].inputs['Roughness'].default_value=.9
    floor.data.materials.append(mat)
    for direction,energy,size in [((-3,-4,6),420,4),((4,-1,4),240,3),((0,4,5),380,3)]:
        bpy.ops.object.light_add(type='AREA',location=center+Vector(direction)*extent/2);light=bpy.context.object;light.name='PreviewOnly light'
        light.data.energy=energy*extent*extent/4;light.data.shape='DISK';light.data.size=size*extent/2
        light.rotation_euler=(center-light.location).to_track_quat('-Z','Y').to_euler()
    bpy.ops.object.camera_add();camera=bpy.context.object;camera.name='PreviewOnly camera';camera.data.type='ORTHO';camera.data.ortho_scale=extent*1.32;scene.camera=camera
    for name,direction in [('three-quarter',(3,-4,3.3)),('front',(0,-5,1.3)),('rear',(-3,4,2.7)),('top',(0,-.001,5))]:
        if views and name not in views:continue
        camera.location=center+Vector(direction).normalized()*extent*3;camera.rotation_euler=(center-camera.location).to_track_quat('-Z','Y').to_euler()
        rotation=camera.rotation_euler.to_matrix().transposed();projected=[rotation@(o.matrix_world@Vector(p)-center) for o in objects for p in o.bound_box]
        width=max(p.x for p in projected)-min(p.x for p in projected);height=max(p.y for p in projected)-min(p.y for p in projected)
        camera.data.ortho_scale=max(width,height*scene.render.resolution_x/scene.render.resolution_y)*1.12
        scene.render.filepath=str(directory/('model-'+name+'.png'));bpy.ops.render.render(write_still=True)

def build(root,species,fast=False,views=None):
    directory=root/'art/models/lairs'/species;source=directory/'source/rodin-raw.glb'
    (directory/'verification.json').unlink(missing_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True);bpy.ops.import_scene.gltf(filepath=str(source));bpy.context.view_layer.update()
    objects=[o for o in bpy.context.scene.objects if o.type=='MESH'];native_lo,native_hi=bounds(objects);native_size=native_hi-native_lo
    shift=Vector((-(native_lo.x+native_hi.x)/2,-(native_lo.y+native_hi.y)/2,-native_lo.z))
    for o in objects:
        world=o.matrix_world.copy();o.parent=None;o.data.transform(world);o.matrix_world=Matrix.Identity(4)
        for v in o.data.vertices:v.co+=shift
    for o in list(bpy.context.scene.objects):
        if o not in objects:bpy.data.objects.remove(o,do_unlink=True)
    bpy.ops.object.select_all(action='DESELECT')
    for o in objects:o.select_set(True)
    bpy.context.view_layer.objects.active=objects[0]
    if len(objects)>1:bpy.ops.object.join()
    obj=objects[0];objects=[obj];obj.name=species.title()+'_NativeHabitat';obj.data.name=obj.name+'_Mesh'
    bm=bmesh.new();bm.from_mesh(obj.data);bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001);bm.to_mesh(obj.data);bm.free()
    obj.data.calc_loop_triangles();native_triangles=len(obj.data.loop_triangles)
    for image in bpy.data.images:
        if image.size[0]:image.pack()
    bpy.context.preferences.filepaths.save_version=0;bpy.ops.wm.save_as_mainfile(filepath=str(directory/'source/native-clean.blend'))
    # Keep the watertight 60k native shell during earth union. A premature
    # collapse can open minute holes and invalidate a later volume operation.
    sculpt_audit=sculpt(obj,species)
    for polygon in obj.data.polygons:polygon.use_smooth=True
    for mat in obj.data.materials:
        shader=next(n for n in mat.node_tree.nodes if n.type=='BSDF_PRINCIPLED')
        for name in ['Metallic','Roughness']:
            for link in list(shader.inputs[name].links):mat.node_tree.links.remove(link)
        shader.inputs['Metallic'].default_value=0;shader.inputs['Roughness'].default_value=.82 if species=='fold' else .9
        for n in mat.node_tree.nodes:
            if n.type=='NORMAL_MAP':n.inputs['Strength'].default_value=.85
    material_audit=detail_materials(obj,species)
    obj['asset_role']='standalone lair art candidate';obj['native_scale_preserved']=True
    # Collapse can leave a zero-area face at an atlas seam. Repair that on the
    # working mesh, retain the source and require the repaired result to validate.
    repaired=obj.data.validate(clean_customdata=False)
    if obj.data.validate(clean_customdata=False):raise RuntimeError('Persistent invalid mesh')
    bpy.context.view_layer.update();core_lo,core_hi=bounds(objects)
    if species=='lantern':
        # Bedding is sculpted down locally; retain native footprint and upper
        # silhouette. This is a vertex edit, never a global import rescale.
        if max(abs((core_hi-core_lo)[i]-native_size[i]) for i in range(2))>.008 or abs(core_hi.z-native_size.z)>.008:
            raise RuntimeError('Lantern native footprint or upper silhouette changed')
    elif species not in ['listener','rykhlyak'] and max(abs((core_hi-core_lo)[i]-native_size[i]) for i in range(3))>.008:raise RuntimeError('Native dimensions changed')
    obj,ground_audit=join_ground(obj,root,species);objects=[obj]
    entrance=clear_native_opening(obj,species)
    cleanup=remove_union_fragments(obj)
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
    bpy.context.view_layer.update();lo,hi=bounds(objects)
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/(species+'-lair.blend')))
    file=directory/(species+'-lair.glb');bpy.ops.export_scene.gltf(filepath=str(file),export_format='GLB',use_selection=True,export_yup=True,export_animations=False,export_extras=True)
    obj.data.calc_loop_triangles()
    report={'schema':'kromka.lair-candidate.v1','species':species,'file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),
        'sourceSHA256':hashlib.sha256(source.read_bytes()).hexdigest(),'bytes':file.stat().st_size,'nativeDimensionsBlenderXYZ':list(native_size),
        'dimensionsBlenderXYZ':list(hi-lo),'boundsBlenderXYZ':{'min':list(lo),'max':list(hi)},'triangles':len(obj.data.loop_triangles),
        'vertices':len(obj.data.vertices),'materials':len(obj.data.materials),'nativeTriangles':native_triangles,'nativeScale':[1,1,1],'collapseRepair':repaired,
        'coreDimensionsBlenderXYZ':list(core_hi-core_lo),'sculpt':sculpt_audit,'ground':ground_audit,'unionCleanup':cleanup,'nativeEntrance':entrance,
        'materialDetail':material_audit,'textures':[{'name':i.name,'size':list(i.size),'packed':bool(i.packed_file)} for i in bpy.data.images if i.size[0]],
        'integration':'standalone native sculpture; habitat clearance and Unity publication remain to be reviewed'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf8');print('LAIR_ASSET '+json.dumps(report))
    render(directory,objects,views,fast)

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--root',type=Path,required=True);p.add_argument('--species',required=True);p.add_argument('--draft',action='store_true');p.add_argument('--all-views',action='store_true');p.add_argument('--finish-saved',action='store_true');p.add_argument('--preview-saved',action='store_true');p.add_argument('--view')
    a=p.parse_args(sys.argv[sys.argv.index('--')+1:]);views=[a.view] if a.view else (['three-quarter','front'] if a.draft and not a.all_views else None)
    if a.finish_saved:
        directory=a.root/'art/models/lairs'/a.species;bpy.ops.wm.open_mainfile(filepath=str(directory/(a.species+'-lair.blend')))
        objects=[o for o in bpy.context.scene.objects if o.type=='MESH'];obj=objects[0];entrance=clear_native_opening(obj,a.species);cleanup=remove_union_fragments(obj)
        bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
        bpy.context.preferences.filepaths.save_version=0;bpy.ops.wm.save_as_mainfile(filepath=str(directory/(a.species+'-lair.blend')))
        file=directory/(a.species+'-lair.glb');bpy.ops.export_scene.gltf(filepath=str(file),export_format='GLB',use_selection=True,export_yup=True,export_animations=False,export_extras=True)
        report=json.loads((directory/'technical-report.json').read_text(encoding='utf8'));obj.data.calc_loop_triangles();lo,hi=bounds(objects)
        report.update({'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'bytes':file.stat().st_size,'triangles':len(obj.data.loop_triangles),'vertices':len(obj.data.vertices),'dimensionsBlenderXYZ':list(hi-lo),'boundsBlenderXYZ':{'min':list(lo),'max':list(hi)},'unionCleanup':cleanup,'nativeEntrance':entrance})
        (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf8');render(directory,objects,views,a.draft)
    elif a.preview_saved:
        directory=a.root/'art/models/lairs'/a.species;bpy.ops.wm.open_mainfile(filepath=str(directory/(a.species+'-lair.blend')));render(directory,[o for o in bpy.context.scene.objects if o.type=='MESH'],views,a.draft)
    else:build(a.root,a.species,a.draft,views)
