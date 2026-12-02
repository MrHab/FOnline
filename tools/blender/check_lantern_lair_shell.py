import bpy,bmesh,json,sys,hashlib
from pathlib import Path
p=Path(__file__).resolve().parents[2]/'art/models/lairs/lantern'
bpy.ops.wm.open_mainfile(filepath=str(p/'lantern-lair.blend'))
rows=[]
for o in bpy.context.scene.objects:
    if o.type!='MESH':continue
    bm=bmesh.new();bm.from_mesh(o.data)
    rows.append({'object':o.name,'boundaryEdges':sum(e.is_boundary for e in bm.edges),'nonManifoldEdges':sum(not e.is_manifold for e in bm.edges),'wireEdges':sum(len(e.link_faces)==0 for e in bm.edges),'overlappingEdges':sum(len(e.link_faces)>2 for e in bm.edges),'vertices':len(bm.verts)})
    bm.free()
assert rows and all(r['boundaryEdges']==0 for r in rows),rows
report={'scope':'actual saved native model; open mesh boundaries, not adult passage','deliveredSHA256':hashlib.sha256((p/'lantern-lair.glb').read_bytes()).hexdigest(),'objects':rows}
(p/'shell-verification.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf8')
print('SHELL_CHECK '+json.dumps(report))
