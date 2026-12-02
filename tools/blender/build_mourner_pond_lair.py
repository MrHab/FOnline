"""Package the pond-den reference with the owner's requested enlargement.

Runs in a separate background Blender; no API calls or changes to a user scene.
The immutable Rodin source and its native dimensions remain auditable.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
import struct
from pathlib import Path
import sys

import bpy
from mathutils import Vector, Matrix
sys.path.insert(0,str(Path(__file__).resolve().parent))
from mourner_habitat_geometry import build as build_habitat, blend_den_ground, OUTER_CENTER, OUTER_RADII
from mourner_ground_union import fuse


def bounds(objects):
    points = [o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    lo = Vector(tuple(min(p[i] for p in points) for i in range(3)))
    hi = Vector(tuple(max(p[i] for p in points) for i in range(3)))
    return lo, hi


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def render(directory, objects, fast=False, draft=False, view_filter=None):
    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 8 if fast or draft else 16
    scene.cycles.use_denoising = True
    scene.render.resolution_x = 960 if fast else 1280
    scene.render.resolution_y = 720 if fast else 960
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = 'PNG'
    scene.view_settings.view_transform = 'AgX'
    if scene.world is None:
        scene.world = bpy.data.worlds.new('PreviewOnly_StudioWorld')
    scene.world.use_nodes = True
    scene.world.node_tree.nodes['Background'].inputs['Color'].default_value = (.32, .34, .36, 1)
    scene.world.node_tree.nodes['Background'].inputs['Strength'].default_value = .6
    lo, hi = bounds(objects)
    center, extent = (lo + hi) / 2, max(hi - lo)
    if any(o.name=='Pond_Water_Independent' for o in objects):
        from mourner_habitat_geometry import boundary
        vertices=[];faces=[]
        for i in range(144):
            a=math.tau*i/144;p=boundary(a,1.34)
            vertices.extend([(p.x,p.y,-.046),(math.cos(a)*extent*100,math.sin(a)*extent*100,-.046)])
        for i in range(144):
            a=i*2;b=((i+1)%144)*2;faces.append((a,a+1,b+1,b))
        mesh=bpy.data.meshes.new('PreviewOnly_GroundWithBasinOpening');mesh.from_pydata(vertices,[],faces);mesh.update()
        floor=bpy.data.objects.new('PreviewOnly_StudioGround',mesh);bpy.context.collection.objects.link(floor)
    else:
        bpy.ops.mesh.primitive_plane_add(size=extent * 200, location=(0, 0, lo.z-.008))
        floor = bpy.context.object
    floor.name = 'PreviewOnly_StudioGround'
    mat = bpy.data.materials.new('PreviewOnly_WarmGrey')
    mat.diffuse_color = (.21, .22, .21, 1)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes['Principled BSDF']
    bsdf.inputs['Base Color'].default_value = (.21, .22, .21, 1)
    bsdf.inputs['Roughness'].default_value = .85
    floor.data.materials.append(mat)
    for direction, energy, size in [((-3, -4, 6), 420, 4), ((4, -1, 4), 240, 3), ((0, 4, 5), 380, 3)]:
        bpy.ops.object.light_add(type='AREA', location=center + Vector(direction) * extent / 2)
        light = bpy.context.object
        light.name = 'PreviewOnly_StudioLight'
        light.data.energy = energy * extent * extent / 4
        light.data.shape = 'DISK'
        light.data.size = size * extent / 2
        light.rotation_euler = (center - light.location).to_track_quat('-Z', 'Y').to_euler()
    bpy.ops.object.camera_add()
    camera = bpy.context.object
    camera.name = 'PreviewOnly_Camera'
    camera.data.type = 'ORTHO'
    camera.data.ortho_scale = extent * 1.30
    scene.camera = camera
    views = [('three-quarter', (3, 4, 3.6)), ('rear', (-3, -4, 3)),
             ('top', (0, -.001, 5)), ('front', (0, 5, 1.7))]
    if view_filter:views=[v for v in views if v[0]==view_filter]
    elif draft:views=views[:1]
    for name, direction in views:
        camera.location = center + Vector(direction).normalized() * extent * 3
        camera.rotation_euler = (center - camera.location).to_track_quat('-Z', 'Y').to_euler()
        scene.render.filepath = str(directory / (('root-probe-' if fast else 'model-') + name + '.png'))
        bpy.ops.render.render(write_still=True)
    if not fast and not draft and not view_filter:
        # Presentation-only scale comparison, never part of the static GLB/blend.
        before=set(bpy.context.scene.objects)
        actor_file=directory.parents[2]/'public/assets/models/wasteland/npc_kromka_mourner.glb'
        bpy.ops.import_scene.gltf(filepath=str(actor_file))
        imported=set(bpy.context.scene.objects)-before
        carrier=bpy.data.objects.new('PreviewOnly_NativeAdultMourner',None)
        bpy.context.collection.objects.link(carrier)
        for obj in imported:
            if obj.parent not in imported:obj.parent=carrier
        carrier.location=(1.15,4.25,0)
        camera.location=center+Vector((3,4,3.6)).normalized()*extent*3
        camera.rotation_euler=(center-camera.location).to_track_quat('-Z','Y').to_euler()
        scene.render.filepath=str(directory/'model-with-mourner.png')
        bpy.ops.render.render(write_still=True)


def build(root, previews, core_only=False, draft=False):
    directory = root / 'art/models/mourner-pond-lair'
    source = directory / 'source/root-burrow-raw.glb'
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(source))
    meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
    if not meshes:
        raise RuntimeError('Source contains no mesh')
    bpy.context.view_layer.update()
    original_lo, original_hi = bounds(meshes)
    native_dimensions = original_hi - original_lo
    # Bake source transforms exactly, including glTF Y-up to Blender Z-up.
    # Translation centres the footprint and grounds the native surface; no scale.
    delta = Vector((-(original_hi.x + original_lo.x)/2,
                    -(original_hi.y + original_lo.y)/2, -original_lo.z))
    for index, obj in enumerate(meshes):
        obj.data.transform(obj.matrix_world)
        obj.matrix_world = Matrix.Identity(4)
        obj.parent = None
        for vertex in obj.data.vertices:
            vertex.co += delta
        obj.name = 'MournerPond_RootBurrow' if len(meshes) == 1 else 'MournerPond_RootBurrow_%02d' % index
        obj.data.name = obj.name + '_Mesh'
        obj.data.update()
        if obj.data.validate(verbose=True):
            raise RuntimeError('Invalid source mesh required correction')
        if any(not all(math.isfinite(v) for v in vertex.co) for vertex in obj.data.vertices):
            raise RuntimeError('Nonfinite source vertex')
        if not obj.data.uv_layers:
            raise RuntimeError('PBR mesh requires UV coordinates')
    for obj in list(bpy.context.scene.objects):
        if obj not in meshes:
            bpy.data.objects.remove(obj, do_unlink=True)
    bpy.context.view_layer.update()
    new_lo, new_hi = bounds(meshes)
    if ((new_hi-new_lo) - native_dimensions).length > .00001:
        raise RuntimeError('Native source dimensions changed')
    for image in bpy.data.images:
        if image.source == 'FILE' and image.size[0]:
            image.pack()
    for obj in meshes:
        obj['asset_role'] = 'natural pond and root burrow environment'
        obj['source_generation_id'] = 'b5bbf1aa-07a6-4d4d-9dbe-49f67d2cfe8a'
        obj['native_dimensions_preserved'] = True
    if core_only:
        print('ROOT_NATIVE_BOUNDS ' + str(list(native_dimensions)))
        render(directory,meshes,True)
        return
    # Narrow floor clearance only; preserve the generated root arch.
    bpy.ops.mesh.primitive_cube_add(size=2, location=(0,-.65,.20))
    cutter=bpy.context.object;cutter.name='AuthoringOnly_EntranceClearance'
    cutter.scale=(.19,.65,.25)
    bpy.ops.object.transform_apply(location=False,rotation=False,scale=True)
    bevel=cutter.modifiers.new('Rounded soil cut','BEVEL');bevel.width=.025;bevel.segments=3
    bpy.ops.object.modifier_apply(modifier=bevel.name)
    for obj in meshes:
        bpy.context.view_layer.objects.active=obj
        cut=obj.modifiers.new('Actual undercut entrance','BOOLEAN');cut.operation='DIFFERENCE';cut.solver='EXACT';cut.object=cutter
        bpy.ops.object.modifier_apply(modifier=cut.name)
        obj['authoring_edit']='narrow floor clearance; user-requested 2x den enlargement'
    bpy.data.objects.remove(cutter,do_unlink=True)
    # The owner explicitly requested enlargement and a shore-facing entrance.
    # Bake that authored change; no runtime scale compensation is needed.
    for obj in meshes:
        obj.data.transform(Matrix.Rotation(math.pi,4,'Z') @ Matrix.Scale(2.0,4))
        obj.data.update();obj['native_dimensions_preserved']=False
        obj['owner_requested_scale']=2.0
        obj.location = Vector((1.15,2.3,-.055))
    bpy.context.view_layer.update()
    blend_den_ground(root,meshes)
    root_dimensions=list(bounds(meshes)[1]-bounds(meshes)[0])
    root_obj=meshes[0]
    footprint=max(math.hypot((p.x-OUTER_CENTER[0])/OUTER_RADII[0],
                            (p.y-OUTER_CENTER[1])/OUTER_RADII[1])
                  for p in (root_obj.matrix_world@v.co for v in root_obj.data.vertices))
    if footprint>.96:raise RuntimeError('Burrow protrudes beyond the common bank outline')
    meshes=build_habitat(root)
    ground,union_audit=fuse(meshes,root_obj)
    bpy.context.view_layer.update()
    new_lo,new_hi=bounds(meshes)
    from mathutils.bvhtree import BVHTree
    probe_points=[];probe_faces=[]
    for obj in meshes:
        if obj.name=='Pond_Water_Independent':continue
        offset=len(probe_points)
        probe_points.extend([obj.matrix_world@v.co for v in obj.data.vertices])
        probe_faces.extend([tuple(offset+i for i in p.vertices) for p in obj.data.polygons])
    tree=BVHTree.FromPolygons(probe_points,probe_faces)
    entrance_hits=[]
    for x in [1.15-.30+i*.05 for i in range(13)]:
        for z in [.08+i*.05 for i in range(16)]:
            hit=tree.ray_cast(Vector((x,4.8,z)),Vector((0,-1,0)),1.25)[0]
            if hit is not None:entrance_hits.append(list(hit))
    if entrance_hits:raise RuntimeError('Adult emergence clearance blocked: '+str(entrance_hits))
    blend = directory / 'mourner-pond-lair.blend'
    output = directory / 'mourner-pond-lair.glb'
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(blend))
    bpy.ops.object.select_all(action='DESELECT')
    for obj in meshes:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.export_scene.gltf(filepath=str(output), export_format='GLB', use_selection=True,
        export_yup=True, export_animations=False, export_extras=True,
        export_copyright='Realm of Ashes; generated from project-authored pond den concept via Rodin')
    binary=output.read_bytes()
    json_length=struct.unpack_from('<I',binary,12)[0]
    gltf=json.loads(binary[20:20+json_length])
    for obj in meshes:
        obj.data.calc_loop_triangles()
    report = {
        'schema': 'kromka.mourner-pond-lair-asset.v1',
        'sourceSHA256': digest(source), 'glbSHA256': digest(output),
        'bytes': output.stat().st_size,
        'nativeRootDimensionsBlenderXYZ': list(native_dimensions),
        'deliveredRootDimensionsBlenderXYZ': root_dimensions,
        'groundUnion':union_audit,
        'outline':{'centerXY':OUTER_CENTER,'radiiXY':OUTER_RADII,'rootMaxNormalizedRadius':footprint},
        'dimensionsBlenderXYZ': list(new_hi-new_lo),
        'boundsBlenderXYZ': {'min':list(new_lo),'max':list(new_hi)},
        'transform': 'owner-requested 2x den enlargement, 180 degree turn away from water; closed continuous root/bank earth with relaxed union collar and shared baked soil',
        'rootAuthorScale':2.0,'rootYawDegrees':180,'rootBaseHeight':-.055,
        'stones':json.loads(next(o for o in meshes if o.name=='Pond irregular bank stones')['grounding_audit']),
        'meshes': len(meshes),
        'triangles': sum(len(o.data.loop_triangles) for o in meshes),
        'vertices': sum(len(o.data.vertices) for o in meshes),
        'exportedVertices': sum(gltf['accessors'][p['attributes']['POSITION']]['count'] for m in gltf['meshes'] for p in m['primitives']),
        'materials': len({m.name for o in meshes for m in o.data.materials}),
        'textures': [{'name': i.name, 'width': i.size[0], 'height': i.size[1], 'packed': bool(i.packed_file)}
                     for i in bpy.data.images if i.size[0]],
        'water': {'object':'Pond_Water_Independent','level':-.129,'horizontal':True},
        'entrance': {'clearWidth':.6,'clearHeight':.82,'probeRays':208,'blockedRays':len(entrance_hits),'pathY':[4.80,3.55],'faces':'away from pond'},
        'pivot':'outer bank grade near z=0; basin extends below grade',
        'integration': 'standalone asset; not placed in live lairs yet'
    }
    (directory / 'technical-report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('MOURNER_POND_ASSET ' + json.dumps(report))
    if previews:
        render(directory, meshes,draft=draft)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, required=True)
    parser.add_argument('--render', action='store_true')
    parser.add_argument('--core-only', action='store_true')
    parser.add_argument('--draft', action='store_true')
    parser.add_argument('--preview-saved', action='store_true')
    parser.add_argument('--view',choices=['three-quarter','rear','top','front'])
    args = parser.parse_args(sys.argv[sys.argv.index('--')+1:] if '--' in sys.argv else [])
    if args.preview_saved:
        directory=args.root/'art/models/mourner-pond-lair'
        bpy.ops.wm.open_mainfile(filepath=str(directory/'mourner-pond-lair.blend'))
        render(directory,[o for o in bpy.context.scene.objects if o.type=='MESH'],draft=args.draft,view_filter=args.view)
    else:
        build(args.root, args.render,args.core_only,args.draft)
