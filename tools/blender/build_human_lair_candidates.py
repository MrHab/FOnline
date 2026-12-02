"""Package the new human-lair reconstructions without replacing game assets.

Source GLBs are immutable. Retain the principal reconstruction at native size,
UVs and PBR maps; discard detached miniature copies of reference-sheet views.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path

import bpy
import bmesh
from mathutils import Matrix, Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_lair_candidates import bounds, render
from human_lair_materials import soot


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def build(root, species, draft=False, preview_only=False, view=None):
    directory = root / 'art/models/lairs' / species
    source = directory / 'source/rodin-raw.glb'
    blend = directory / (species + '-lair.blend')
    views = [view] if view else (['three-quarter'] if draft else None)
    if preview_only:
        bpy.ops.wm.open_mainfile(filepath=str(blend))
        render(directory, [o for o in bpy.context.scene.objects if o.type == 'MESH'], views, draft)
        return
    source_hash = sha(source)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(source))
    bpy.context.view_layer.update()
    objects = [o for o in bpy.context.scene.objects if o.type == 'MESH']
    if not objects:
        raise RuntimeError('Reconstruction has no mesh')
    low, high = bounds(objects)
    source_size = high - low
    for obj in objects:
        matrix = obj.matrix_world.copy()
        obj.parent = None
        obj.data = obj.data.copy()
        obj.data.transform(matrix)
        obj.matrix_world = Matrix.Identity(4)
    for obj in list(bpy.context.scene.objects):
        if obj not in objects:
            bpy.data.objects.remove(obj, do_unlink=True)
    bpy.ops.object.select_all(action='DESELECT')
    for obj in objects:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    if len(objects) > 1:
        bpy.ops.object.join()
    obj = bpy.context.view_layer.objects.active
    obj.name = species.title() + '_Lair_Native'
    obj.data.name = obj.name + '_Mesh'
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm, verts=list(bm.verts), dist=.000001)
    pending = set(bm.verts)
    components = []
    while pending:
        first = pending.pop()
        found, stack = {first}, [first]
        while stack:
            vertex = stack.pop()
            for edge in vertex.link_edges:
                other = edge.other_vert(vertex)
                if other in pending:
                    pending.remove(other)
                    found.add(other)
                    stack.append(other)
        components.append(found)
    components.sort(key=len, reverse=True)
    principal = components[0]
    principal_low = Vector([min(v.co[i] for v in principal) for i in range(3)])
    principal_high = Vector([max(v.co[i] for v in principal) for i in range(3)])
    removed = []
    discarded = []
    for component in components[1:]:
        center = sum((v.co for v in component), Vector()) / len(component)
        if all(principal_low[i] - .005 <= center[i] <= principal_high[i] + .005 for i in range(3)):
            continue
        removed.append({'vertices': len(component),
            'min': [min(v.co[i] for v in component) for i in range(3)],
            'max': [max(v.co[i] for v in component) for i in range(3)]})
        discarded.extend(component)
    bmesh.ops.delete(bm, geom=discarded, context='VERTS')
    cleanup = {'method': 'Retain largest connected habitat and its spatially associated props; remove detached reference-view miniature copies',
        'weldDistance': .000001, 'sourceComponents': len(components),
        'removedComponents': removed, 'boundaryEdgesAfterWeld': sum(edge.is_boundary for edge in bm.edges)}
    bm.to_mesh(obj.data)
    bm.free()
    bpy.context.view_layer.update()
    low, high = bounds([obj])
    native_size = high - low
    shift = Vector((-(low.x + high.x) / 2, -(low.y + high.y) / 2, -low.z - .012))
    for vertex in obj.data.vertices:
        vertex.co += shift
    repaired = obj.data.validate(clean_customdata=False)
    if obj.data.validate(clean_customdata=False):
        raise RuntimeError('Persistent invalid mesh')
    obj.data.calc_loop_triangles()
    triangle_count = len(obj.data.loop_triangles)
    material_audit = soot(obj, native_size.z) if species == 'burned' else []
    for image in bpy.data.images:
        if image.size[0]:
            image.pack()
    low, high = bounds([obj])
    if max(abs((high - low)[i] - native_size[i]) for i in range(3)) > .0001:
        raise RuntimeError('Imported reconstruction dimensions changed')
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    geometry = {'boundaryEdges': sum(edge.is_boundary for edge in bm.edges),
                'nonManifoldEdges': sum(not edge.is_manifold for edge in bm.edges)}
    bm.free()
    obj['asset_role'] = 'standalone human lair art candidate'
    obj['native_scale_preserved'] = True
    obj['source_sha256'] = source_hash
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(blend))
    delivered = directory / (species + '-lair.glb')
    bpy.ops.export_scene.gltf(filepath=str(delivered), export_format='GLB',
        use_selection=True, export_yup=True, export_animations=False,
        export_extras=True, export_tangents=True)
    report = {'schema': 'kromka.human-lair-candidate.v1', 'species': species,
        'file': delivered.name, 'sha256': sha(delivered), 'sourceSHA256': source_hash,
        'bytes': delivered.stat().st_size, 'nativeDimensionsBlenderXYZ': list(native_size),
        'rawSourceDimensionsBlenderXYZ': list(source_size), 'cleanup': cleanup,
        'dimensionsBlenderXYZ': list(high - low),
        'boundsBlenderXYZ': {'min': list(low), 'max': list(high)},
        'triangles': triangle_count, 'vertices': len(obj.data.vertices),
        'materials': len(obj.data.materials), 'nativeScale': [1, 1, 1],
        'meshRepair': repaired, 'geometry': geometry,
        'materialEdits': material_audit,
        'groundOffset': -.012, 'rescaled': False,
        'textures': [{'name': image.name, 'size': list(image.size),
                      'packed': bool(image.packed_file)}
                     for image in bpy.data.images if image.size[0]],
        'integration': 'Standalone art candidate; native reconstruction size, no Unity replacement or collision acceptance.'}
    (directory / 'technical-report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    if sha(source) != source_hash:
        raise RuntimeError('Source reconstruction was modified')
    print('HUMAN_LAIR_ASSET ' + json.dumps(report), flush=True)
    render(directory, [obj], views, draft)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, required=True)
    parser.add_argument('--species', choices=['burned', 'raider'], required=True)
    parser.add_argument('--draft', action='store_true')
    parser.add_argument('--preview-only', action='store_true')
    parser.add_argument('--view')
    args = parser.parse_args(sys.argv[sys.argv.index('--') + 1:])
    build(args.root, args.species, args.draft, args.preview_only, args.view)
