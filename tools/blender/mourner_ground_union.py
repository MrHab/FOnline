"""Fuse the den and pond earth, keeping the source bark UV atlas intact."""
import json
import bpy
import bmesh
from mathutils import Vector
from mathutils.bvhtree import BVHTree


def fuse(objects, root):
    earth=[o for o in objects if o.name in ('Pond earthen basin','Pond dry bank')]
    # The old skirt is superseded by the closed ground body.
    skirt=next(o for o in objects if o.name=='Pond buried perimeter seam')
    objects.remove(skirt);bpy.data.objects.remove(skirt,do_unlink=True)
    bpy.ops.object.select_all(action='DESELECT')
    for obj in earth:obj.select_set(True)
    bpy.context.view_layer.objects.active=earth[0]
    bpy.ops.object.join();ground=earth[0]
    for obj in earth:objects.remove(obj)
    bm=bmesh.new();bm.from_mesh(ground.data)
    bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.00001)
    # Close only the outside perimeter; basin and shore already share vertices.
    edges=[e for e in bm.edges if e.is_boundary]
    boundary=set(v for e in edges for v in e.verts)
    lower={v:bm.verts.new((v.co.x,v.co.y,-.65)) for v in boundary}
    for e in edges:bm.faces.new((e.verts[1],e.verts[0],lower[e.verts[0]],lower[e.verts[1]]))
    bmesh.ops.holes_fill(bm,edges=[e for e in bm.edges if e.is_boundary],sides=0)
    # Uniform small ground faces let the join relax over an actual soil collar.
    bmesh.ops.triangulate(bm,faces=list(bm.faces))
    long=[e for e in bm.edges if e.calc_length()>.12 and all(v.co.z>-.45 for v in e.verts)]
    bmesh.ops.subdivide_edges(bm,edges=long,cuts=2,use_grid_fill=True)
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces))
    bm.to_mesh(ground.data);bm.free();ground.data.update()
    # Boolean transfers loop data by layer name. Preserve both atlases instead
    # of silently filling source UVs with zeros on the destination mesh.
    root.data.uv_layers.active.name=ground.data.uv_layers.active.name
    uv=ground.data.uv_layers.active
    for loop in ground.data.loops:
        p=ground.data.vertices[loop.vertex_index].co
        uv.data[loop.index].uv=(p.x*.65,p.y*.65)
    # A low native plinth is not part of a burrow in continuous terrain.
    for v in root.data.vertices:
        if v.co.z<.42:
            t=max(0,min(1,v.co.z/.42))
            v.co.z=.42*t*t
    root.data.update()
    bpy.context.view_layer.objects.active=ground
    union=ground.modifiers.new('Continuous root and bank volume','BOOLEAN')
    union.operation='UNION';union.solver='EXACT';union.object=root
    if hasattr(union,'material_mode'):union.material_mode='TRANSFER'
    bpy.ops.object.modifier_apply(modifier=union.name)
    bpy.data.objects.remove(root,do_unlink=True)
    ground.name='MournerPond_ContinuousEarth'
    bm=bmesh.new();bm.from_mesh(ground.data)
    # Relax a collar at the actual material intersection, without remeshing bark.
    seam=[e for e in bm.edges if len(e.link_faces)==2 and e.link_faces[0].material_index!=e.link_faces[1].material_index
          and min(v.co.z for v in e.verts)>-.10 and max(v.co.z for v in e.verts)<.32]
    seam_points=[v.co.copy() for e in seam for v in e.verts]
    from mathutils.kdtree import KDTree
    kd=KDTree(len(seam_points))
    for i,p in enumerate(seam_points):kd.insert(p,i)
    kd.balance()
    collar=[]
    if seam_points:
        for v in bm.verts:
            if -.10<v.co.z<.38:
                distance=kd.find(v.co)[2]
                if distance<.32:collar.append((v,max(0,1-distance/.32)))
        for iteration in range(18):
            updates=[]
            for v,weight in collar:
                adjacent=[e.other_vert(v).co for e in v.link_edges]
                if adjacent:updates.append((v,v.co.lerp(sum(adjacent,Vector())/len(adjacent),.32*weight)))
            for v,p in updates:v.co=p
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces))
    # Audit actual edge connectivity after fusion (not merely object joining).
    todo=set(bm.verts);components=[]
    while todo:
        stack=[todo.pop()];count=0
        while stack:
            v=stack.pop();count+=1
            for edge in v.link_edges:
                other=edge.other_vert(v)
                if other in todo:todo.remove(other);stack.append(other)
        components.append(count)
    audit={'method':'exact volume union with relaxed soil collar','intersectionEdges':len(seam),
           'relaxedVertices':len(collar),'componentVertices':sorted(components,reverse=True),
           'boundaryEdges':sum(e.is_boundary for e in bm.edges)}
    if not seam:raise RuntimeError('Root and bank did not intersect')
    bm.to_mesh(ground.data);bm.free();ground.data.update()
    for p in ground.data.polygons:p.use_smooth=True
    ground['ground_union_audit']=json.dumps(audit)
    # Ground stones again on the final fused surface, not the earlier bank.
    tree=BVHTree.FromPolygons([v.co for v in ground.data.vertices],
                             [list(p.vertices) for p in ground.data.polygons])
    stones=next(o for o in objects if o.name=='Pond irregular bank stones')
    maximum=-float('inf');samples_count=0
    for start in range(0,len(stones.data.vertices),21):
        verts=list(stones.data.vertices[start:start+21]);base=verts[:7]
        center=sum((v.co for v in base),Vector())/7
        points=[v.co.copy() for v in base]+[center]
        for v in base:
            points.extend([center.lerp(v.co,.33),center.lerp(v.co,.67)])
        hits=[tree.ray_cast(Vector((p.x,p.y,100)),Vector((0,0,-1)),200)[0] for p in points]
        if any(h is None for h in hits):raise RuntimeError('Stone footprint outside final ground')
        target=min(h.z for h in hits)-.006
        delta=target-base[0].co.z
        for v in verts:v.co.z+=delta
        maximum=max(maximum,max(target-h.z for h in hits));samples_count+=len(points)
    stones.data.update()
    stones['grounding_audit']=json.dumps({'stones':len(stones.data.vertices)//21,'surfaceSamples':samples_count,
        'maxAirGap':maximum,'surface':'final fused earth triangles','placement':'translation only; entire base embedded at least 6 mm'})
    objects.append(ground)
    return ground,audit
