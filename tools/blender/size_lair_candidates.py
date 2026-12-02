"""User-approved game-size variants, retaining the reviewed native sculptures.

No service calls, creature rescaling, runtime changes or source overwrites.
"""
import argparse, hashlib, json, struct, sys
from pathlib import Path
import bpy
from mathutils import Vector
sys.path.insert(0, str(Path(__file__).resolve().parent))

def digest(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()

def scale_glb(source, destination, factor):
    """Scale only POSITION float32s; keep normals, UV, topology, PBR byte-exact.

    These reviewed static sources have identity nodes. Avoid recomputing the
    normals of sub-millimetre boolean slivers through Blender's float geometry.
    """
    raw=source.read_bytes()
    size=struct.unpack_from('<I',raw,12)[0]
    document=json.loads(raw[20:20+size])
    at=20+size
    binary=bytearray(raw[at+8:at+8+struct.unpack_from('<I',raw,at)[0]])
    positions={p['attributes']['POSITION'] for m in document['meshes'] for p in m['primitives']}
    for index in positions:
        a=document['accessors'][index]
        assert a['componentType']==5126 and a['type']=='VEC3' and 'sparse' not in a
        view=document['bufferViews'][a['bufferView']]
        base=view.get('byteOffset',0)+a.get('byteOffset',0)
        low=[float('inf')]*3;high=[-float('inf')]*3
        for vertex in range(a['count']):
            start=base+vertex*view.get('byteStride',12)
            for axis in range(3):
                value=struct.unpack_from('<f',binary,start+axis*4)[0]*factor
                struct.pack_into('<f',binary,start+axis*4,value)
                actual=struct.unpack_from('<f',binary,start+axis*4)[0]
                low[axis]=min(low[axis],actual);high[axis]=max(high[axis],actual)
        a['min']=low;a['max']=high
    for node in document['nodes']:
        assert node.get('scale',[1,1,1])==[1,1,1] and 'matrix' not in node
        if 'mesh' in node:
            node.setdefault('extras',{}).update({'asset_role':'user-approved game-sized lair candidate',
                'authored_enlargement_factor':factor,'native_scale_preserved':False,'native_source_preserved':True})
    encoded=json.dumps(document,separators=(',',':'),ensure_ascii=False).encode('utf8')
    encoded+=b' '*((-len(encoded))%4)
    binary+=b'\0'*((-len(binary))%4)
    total=28+len(encoded)+len(binary)
    destination.write_bytes(struct.pack('<5I',0x46546c67,2,total,len(encoded),0x4e4f534a)+encoded+struct.pack('<2I',len(binary),0x004e4942)+binary)

def box(objects):
    graph = bpy.context.evaluated_depsgraph_get()
    points = []
    for obj in objects:
        evaluated = obj.evaluated_get(graph)
        mesh = evaluated.to_mesh()
        points.extend(evaluated.matrix_world @ v.co for v in mesh.vertices)
        evaluated.to_mesh_clear()
    return Vector([min(p[i] for p in points) for i in range(3)]), Vector([max(p[i] for p in points) for i in range(3)])

def preview(directory, habitat, creature, floor_z):
    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 4
    scene.cycles.use_denoising = True
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 960
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = 'PNG'
    scene.view_settings.view_transform = 'AgX'
    world = bpy.data.worlds.new('PreviewOnly world')
    world.use_nodes = True
    world.node_tree.nodes['Background'].inputs['Color'].default_value = (.32,.34,.36,1)
    world.node_tree.nodes['Background'].inputs['Strength'].default_value = .35
    scene.world = world
    objects = habitat + creature
    lo, hi = box(objects)
    center, extent = (lo+hi)/2, max(hi-lo)
    bpy.ops.mesh.primitive_plane_add(size=extent*150, location=(0,0,floor_z))
    floor = bpy.context.object
    floor.name = 'PreviewOnly studio floor'
    mat = bpy.data.materials.new('PreviewOnly neutral')
    mat.diffuse_color = (.22,.23,.22,1)
    mat.use_nodes = True
    mat.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = (.22,.23,.22,1)
    mat.node_tree.nodes['Principled BSDF'].inputs['Roughness'].default_value = .95
    floor.data.materials.append(mat)
    for direction, energy in [((-3,-4,6),480),((4,-1,4),250),((0,4,5),380)]:
        bpy.ops.object.light_add(type='AREA', location=center+Vector(direction)*extent/2)
        light=bpy.context.object
        light.data.energy=energy*extent*extent/4
        light.data.shape='DISK'
        light.data.size=extent*1.5
        light.rotation_euler=(center-light.location).to_track_quat('-Z','Y').to_euler()
    bpy.ops.object.camera_add()
    camera=bpy.context.object
    camera.data.type='ORTHO'
    scene.camera=camera
    for name, direction in [('three-quarter',(3,-4,3.3)),('front',(0,-5,1.8)),('top',(0,-.001,5))]:
        camera.location=center+Vector(direction).normalized()*extent*3
        camera.rotation_euler=(center-camera.location).to_track_quat('-Z','Y').to_euler()
        rotation=camera.rotation_euler.to_matrix().transposed()
        points=[rotation@(o.matrix_world@Vector(p)-center) for o in objects for p in o.bound_box]
        width=max(p.x for p in points)-min(p.x for p in points)
        height=max(p.y for p in points)-min(p.y for p in points)
        camera.data.ortho_scale=max(width,height*4/3)*1.15
        scene.render.filepath=str(directory/('scale-'+name+'.png'))
        bpy.ops.render.render(write_still=True)

def build(root, spec, render_preview=True):
    species, factor = spec['id'], spec['factor']
    directory=root/'art/models/lairs'/species
    out=directory/'game-scale'
    out.mkdir(exist_ok=True)
    source=directory/(species+'-lair.blend')
    source_glb=directory/(species+'-lair.glb')
    original=digest(source_glb)
    assert factor > 1
    file=out/(species+'-lair.glb')
    scale_glb(source_glb,file,factor)
    soil = None
    if spec.get('earthContact'):
        from human_lair_earth import partition_soil
        soil = partition_soil(file, spec['earthContact'])
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(file))
    meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
    bpy.context.view_layer.update()
    lo,hi=box(meshes)
    bpy.ops.object.select_all(action='DESELECT')
    for obj in meshes: obj.select_set(True)
    bpy.context.view_layer.objects.active=meshes[0]
    bpy.context.preferences.filepaths.save_version=0
    blend=out/(species+'-lair.blend')
    bpy.ops.wm.save_as_mainfile(filepath=str(blend))
    # Proof-only native-size adult, excluded from both saved habitat files.
    existing=set(bpy.context.scene.objects)
    creature_file=root/spec['creature']
    bpy.ops.import_scene.gltf(filepath=str(creature_file))
    imported=[o for o in bpy.context.scene.objects if o not in existing]
    for obj in imported:
        if obj.animation_data: obj.animation_data_clear()
        if obj.type=='ARMATURE': obj.data.pose_position='REST'
    bpy.context.view_layer.update()
    # glTF import also creates hidden bone-display meshes. They are not part of
    # the creature; including them invents a two-metre cube in the measurements.
    visible=[o for o in imported if o.type=='MESH' and not o.hide_render and o.visible_get()]
    graph=bpy.context.evaluated_depsgraph_get()
    adults=[]
    for obj in visible:
        evaluated=obj.evaluated_get(graph)
        mesh=bpy.data.meshes.new_from_object(evaluated,depsgraph=graph)
        mesh.transform(evaluated.matrix_world)
        baked=bpy.data.objects.new('PreviewOnly native adult',mesh)
        bpy.context.scene.collection.objects.link(baked)
        adults.append(baked)
    for obj in imported: bpy.data.objects.remove(obj,do_unlink=True)
    bpy.context.view_layer.update()
    adult_lo,adult_hi=box(adults)
    adult_size=adult_hi-adult_lo
    # Front-left forecourt gives an unoccluded size comparison; never implies
    # an untested emergence path inside the sculptural cavity.
    offset=Vector((lo.x-adult_hi.x-.35,-(adult_lo.y+adult_hi.y)/2, -adult_lo.z))
    for obj in adults: obj.location+=offset
    bpy.context.view_layer.update()
    report={'schema':'kromka.lair-sized-candidate.v1','species':species,
            'factor':factor,'sourceGLBSHA256':original,'sourceBlendSHA256':digest(source),
            'file':file.name,'sha256':digest(file),'dimensionsBlenderXYZ':list(hi-lo),
            'boundsBlenderXYZ':{'min':list(lo),'max':list(hi)},
            'creature':spec['creature'],'creatureSHA256':digest(creature_file),
            'nativeCreatureDimensionsBlenderXYZ':list(adult_size),
            'creatureScaleChanged':False,'exportNodeScale':[1,1,1],
            'preview':'Native-size adult alongside lair, not an emergence/collision test.',
            'integration':'Standalone sized candidate; not installed in Unity.'}
    if soil:
        report['earthContact'] = soil
    (out/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
    if render_preview:
        preview(out,meshes,adults,(-.022 if species=='lantern' else -.001)*factor)
    assert original==digest(source_glb)
    print('SIZED_LAIR '+json.dumps(report),flush=True)

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,required=True)
    parser.add_argument('--species')
    parser.add_argument('--contract', default='art/models/lair-review/game-scale.json')
    parser.add_argument('--no-preview', action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    contract=json.loads((args.root/args.contract).read_text(encoding='utf8'))
    for spec in contract['assets']:
        if args.species and args.species!=spec['id']: continue
        build(args.root,spec,not args.no_preview)
