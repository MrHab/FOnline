"""Read-only source topology diagnostics for the two new reconstructions."""
import json
import sys
from pathlib import Path
import bpy
import bmesh
from mathutils import Matrix

root = Path(sys.argv[sys.argv.index('--') + 1])
species = sys.argv[sys.argv.index('--') + 2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=str(root / 'art/models/lairs' / species / 'source/rodin-raw.glb'))
for obj in [o for o in bpy.context.scene.objects if o.type == 'MESH']:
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
        points = [obj.matrix_world @ v.co for v in found]
        components.append({'vertices': len(found),
            'min': [min(p[i] for p in points) for i in range(3)],
            'max': [max(p[i] for p in points) for i in range(3)]})
    components.sort(key=lambda row: row['vertices'], reverse=True)
    report = {'species': species, 'components': len(components),
        'boundaryEdgesAfterWeld': sum(edge.is_boundary for edge in bm.edges),
        'largest': components[:30]}
    (root / 'art/models/lairs' / species / 'source/component-inspection.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(json.dumps(report), flush=True)
    bm.free()
