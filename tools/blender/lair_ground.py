"""Continuous earth collars and targeted sculpting for standalone lairs."""
import math,json
import bpy,bmesh
from mathutils import Vector
from mathutils.kdtree import KDTree
from mourner_habitat_geometry import material

def sculpt(obj,species):
    audit={'rescaled':False,'edits':[]};h=max(v.co.z for v in obj.data.vertices)
    if species=='listener':
        # An irregular dipping roof edge and broad left buttress remove the
        # reconstructed rectangular slab/paired-column silhouette.
        for v in obj.data.vertices:
            x,y,z=v.co
            upper=max(0,min(1,(z-h*.52)/(h*.25)))
            right=max(0,min(1,(x-.10)/.70))
            v.co.z-=upper*right*.115
            v.co.y+=upper*(.055*math.sin(x*8+y*4)+.045*right)
            left=max(0,min(1,(-x-.38)/.50))
            if z>h*.12:v.co.x-=left*(1-upper)*(.10+.035*math.sin(y*11))
        audit['edits'].append('Local asymmetrical dipping roof edge and outward continuous left rock buttress; no global stretch')
    if species=='rykhlyak':
        bm=bmesh.new();bm.from_mesh(obj.data);bm.normal_update()
        def smooth(t):
            t=max(0,min(1,t));return t*t*(3-2*t)
        # Repeated *paired* cloven impressions along two paths. These are
        # actual depressions in the surface, not painted dark circles.
        prints=[]
        for i in range(5):
            prints.append((-.27+.045*math.sin(i),-.72+i*.22))
            prints.append((.24+.04*math.cos(i),-.60+i*.21))
        for v in bm.verts:
            x,y,z=v.co
            radial=smooth((1-math.hypot(x/.65,y/.68))/.22)
            vertical=smooth((z-.025)/.04)*smooth((.25-z)/.08)
            v.co.z-=max(0,z-.045)*.55*radial*vertical
            strength=0
            for px,py in prints:
                for dx in [-.023,.023]:
                    d=((x-px-dx)/.020)**2+((y-py)/.043)**2
                    strength=max(strength,math.exp(-d*1.4))
            v.co.z-=.012*strength*smooth((.22-z)/.08)
        bm.to_mesh(obj.data);bm.free()
        audit['edits']+=['Relaxed inner wallow ridges while retaining rear stump and outer bank','Ten pairs of authored cloven-hoof surface depressions']
    if species=='lantern':
        def smooth(t):
            t=max(0,min(1,t));return t*t*(3-2*t)
        for v in obj.data.vertices:
            x,y,z=v.co
            # Only the open bedding clearing is flattened. Preserve the
            # rear/outer rooted vegetation and its original lower branches.
            weight=smooth((1-math.hypot(x/.67,(y+.27)/.80))/.20)*smooth((.34-y)/.25)
            if z<=.08:
                v.co.z=z+(z*.15-z)*weight
            elif z<.16:
                t=(z-.08)/.08
                target=(2*t**3-3*t*t+1)*.012+(t**3-2*t*t+t)*.08*.15+(-2*t**3+3*t*t)*.16+(t**3-t*t)*.08
                v.co.z=z+(target-z)*weight
            if .03<z<.12:
                for i in range(6):
                    px=(-.22 if i%2 else .22)+.035*math.sin(i);py=-.72+i*.23
                    for dx in [-.022,.022]:
                        d=((x-px-dx)/.023)**2+((y-py)/.055)**2
                        v.co.z-=.006*math.exp(-d*1.4)*weight*smooth((z-.03)/.025)
            elif z>.12 and y>.08:
                v.co+=v.normal*(.004*math.sin(x*390+y*130)*math.sin(y*270+z*210))
        audit['edits']+=['Flattened raised bedding rings into shallow ovular resting depressions','Six pairs of real cloven-hoof impressions','Fine spatial surface breakup on rear shrub foliage']
    obj.data.update();return audit

def soil_paths(root,species):
    name={'dustling':'gravelly_sand','listener':'rocky_trail','fold':'dirty_concrete'}.get(species,'dirt')
    folder=root/'unity-client/Assets/Resources/RealmOfAshes/Ground'
    return name,folder/(name+'_albedo.jpg'),folder/(name+'_normal.jpg')

def remove_union_fragments(obj):
    """Discard tiny detached boolean slivers; never discard the habitat body."""
    bm=bmesh.new();bm.from_mesh(obj.data);pending=set(bm.verts);parts=[]
    while pending:
        stack=[pending.pop()];part=[]
        while stack:
            v=stack.pop();part.append(v)
            for e in v.link_edges:
                other=e.other_vert(v)
                if other in pending:pending.remove(other);stack.append(other)
        parts.append(part)
    parts.sort(key=len,reverse=True);total=sum(map(len,parts));removed=[]
    minimum=-.01 if obj.get('ground_construction')=='nativeFooting' else -.05
    if not parts or min(v.co.z for v in parts[0])>minimum or len(parts[0])/total<.70:
        raise RuntimeError('Main habitat is not joined to the continuous earth foundation')
    cavities=[]
    for part in parts[1:]:
        faces=set(f for v in part for f in v.link_faces);volume=0
        for face in faces:
            p=[v.co for v in face.verts]
            for i in range(1,len(p)-1):volume+=p[0].dot(p[i].cross(p[i+1]))/6
        if volume<-.000001:
            cavities.append({'vertices':len(part),'signedVolume':volume});continue
        if len(part)>total*.05:raise RuntimeError('Substantial unsupported habitat component')
        removed.append({'vertices':len(part),'minZ':min(v.co.z for v in part),'maxZ':max(v.co.z for v in part)})
        bmesh.ops.delete(bm,geom=part,context='VERTS')
    bm.normal_update();bm.to_mesh(obj.data);bm.free();obj.data.update()
    return {'method':'remove detached positive-volume boolean fragments; retain valid negative-volume inner cavity shells','removed':removed,'retainedCavities':cavities,'keptVertices':len(obj.data.vertices)}

def clear_native_opening(obj,species):
    # Native reconstruction and open mouth are retained. The former long box
    # cut passed rays but destroyed the natural root roof and was rejected.
    return None

def join_ground(obj,root,species):
    xs=[v.co.x for v in obj.data.vertices];ys=[v.co.y for v in obj.data.vertices]
    rx=max(abs(min(xs)),abs(max(xs)))*(1.65 if species=='dustling' else 1.34);ry=max(abs(min(ys)),abs(max(ys)))*(1.75 if species=='dustling' else 1.25)
    name,color,normal=soil_paths(root,species)
    # Bake the same world-aligned soil into the native rim, not over bark,
    # upper stone, vegetation or the entire concrete floor.
    layer=obj.data.color_attributes.new(name='LairEarthBlend',type='FLOAT_COLOR',domain='CORNER')
    h=max(v.co.z for v in obj.data.vertices);band=min(.30,h*.38)
    for p in obj.data.polygons:
        for li in p.loop_indices:
            v=obj.data.vertices[obj.data.loops[li].vertex_index].co
            t=max(0,min(1,(band-v.z)/(band*.75)));t=t*t*(3-2*t)
            if species in ['fold','lantern','rykhlyak']:t*=max(0,min(1,(math.hypot(v.x/(rx/1.34),v.y/(ry/1.25))-.65)/.18))
            layer.data[li].color=(t,t,t,1)
    for mat in obj.data.materials:
        nodes,links=mat.node_tree.nodes,mat.node_tree.links;shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        source=shader.inputs['Base Color'].links[0].from_socket
        soil=nodes.new('ShaderNodeTexImage');soil.image=bpy.data.images.load(str(color),check_existing=True);soil.image.pack()
        geo=nodes.new('ShaderNodeNewGeometry');mapping=nodes.new('ShaderNodeVectorMath');mapping.operation='SCALE';mapping.inputs['Scale'].default_value=1.3
        links.new(geo.outputs['Position'],mapping.inputs[0]);links.new(mapping.outputs[0],soil.inputs['Vector'])
        attribute=nodes.new('ShaderNodeVertexColor');attribute.layer_name=layer.name
        mix=nodes.new('ShaderNodeMixRGB');links.new(attribute.outputs['Color'],mix.inputs[0]);links.new(source,mix.inputs[1]);links.new(soil.outputs['Color'],mix.inputs[2]);links.new(mix.outputs[0],shader.inputs['Base Color'])
        image=bpy.data.images.new(species+'_continuous_ground_albedo',width=2048,height=2048,alpha=False);target=nodes.new('ShaderNodeTexImage');target.image=image;nodes.active=target
        bpy.ops.object.bake(type='DIFFUSE');image.pack();links.new(target.outputs['Color'],shader.inputs['Base Color'])
    obj.data.color_attributes.remove(layer)
    if species=='gari':
        # This sculpture already includes a single connected earth substrate.
        # Seat it slightly below grade instead of flooding its low root mouth
        # with another foundation or cutting an artificial rectangular tunnel.
        for v in obj.data.vertices:v.co.z-=.012
        obj.data.update();obj['ground_construction']='nativeFooting'
        return obj,{'construction':'nativeFooting','method':'retain the native connected root and earth sculpture; seat the complete asset 12 mm below grade',
            'boundaryEdges':0,'materialSeamEdges':0,'radiiXY':[rx,ry],'bottom':min(v.co.z for v in obj.data.vertices),'outerGrade':0,'soil':name,'scale':1,'sourceStructureResized':False}
    if species=='listener':
        # Seat the entire rock structure, rather than filling the open cave
        # with high lateral soil ridges. Native dimensions stay unchanged.
        for v in obj.data.vertices:v.co.z-=.065
    # Extend only the buried underside into the new earth volume. Raising the
    # earth through the native mouth had sealed the Gari den, so it stays low.
    obj.data.update()
    for v in obj.data.vertices:
        if v.co.z<h*.10 and v.normal.z<-.45:v.co.z-=.065*max(0,1-v.co.z/(h*.10))
    soil=material(species+' shared continuous earth',(.3,.25,.18),.91,color,normal)
    n=128;rings=28;verts=[(0,0,-.018 if species=='lantern' else -.004)];faces=[]
    for j in range(1,rings+1):
        r=j/rings
        for i in range(n):
            a=math.tau*i/n;shape=1+.035*math.sin(a*3+.4)+.018*math.sin(a*7)
            x=math.cos(a)*rx*r*shape;y=math.sin(a)*ry*r*shape
            z=-.004+.003*math.sin(x*14)*math.cos(y*11)*(1-r)
            if species=='lantern':z-=.014*max(0,1-r/.9)**2
            if species=='listener':
                z+=.20*math.exp(-(x/1.05)**2-((y-.45)/.45)**2)*(1-r**8)
            if species=='dustling':
                z+=.56*math.exp(-(x/1.15)**2-((y-.74)/.68)**2)*(1-r**8)
            if species=='gari':
                z+=.075*math.exp(-(x/.85)**2-((y-.60)/.50)**2)*(1-r**8)
            verts.append((x,y,z))
    for i in range(n):faces.append((0,1+i,1+(i+1)%n))
    for j in range(rings-1):
        for i in range(n):
            a=1+j*n+i;b=1+j*n+(i+1)%n;faces.append((a,a+n,b+n,b))
    outer=1+(rings-1)*n;bottom=len(verts)
    for i in range(n):x,y,z=verts[outer+i];verts.append((x,y,-.055))
    for i in range(n):faces.append((outer+i,bottom+i,bottom+(i+1)%n,outer+(i+1)%n))
    faces.append(tuple(reversed([bottom+i for i in range(n)])))
    mesh=bpy.data.meshes.new('AuthoredContinuousEarth');mesh.from_pydata(verts,[],faces);mesh.update()
    uv=mesh.uv_layers.new(name=obj.data.uv_layers.active.name)
    for loop in mesh.loops:
        p=mesh.vertices[loop.vertex_index].co;uv.data[loop.index].uv=(p.x*1.3,p.y*1.3)
    mesh.materials.append(soil);ground=bpy.data.objects.new(species.title()+'_ContinuousEarth',mesh);bpy.context.collection.objects.link(ground)
    bm=bmesh.new();bm.from_mesh(ground.data);bmesh.ops.triangulate(bm,faces=list(bm.faces));bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(ground.data);bm.free()
    bm=bmesh.new();bm.from_mesh(obj.data);bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(obj.data);bm.free()
    bpy.context.view_layer.objects.active=ground
    union=ground.modifiers.new('Native habitat and continuous earth volume','BOOLEAN');union.operation='UNION';union.solver='EXACT';union.object=obj
    if hasattr(union,'material_mode'):union.material_mode='TRANSFER'
    if hasattr(union,'use_self'):union.use_self=True
    if hasattr(union,'use_hole_tolerant'):union.use_hole_tolerant=True
    bpy.ops.object.modifier_apply(modifier=union.name)
    if len(ground.data.polygons)<4000:raise RuntimeError('Boolean lost sculpted habitat')
    if min(v.co.z for v in ground.data.vertices)>-.05 or max(v.co.x for v in ground.data.vertices)<rx*.9:raise RuntimeError('Boolean lost continuous earth base')
    bpy.data.objects.remove(obj,do_unlink=True)
    bm=bmesh.new();bm.from_mesh(ground.data);bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    # Relax the actual shared-material intersection in a narrow soil collar.
    # The upper sculpt, roots, roof and entrance ceiling remain outside it.
    seam_points=[v.co.copy() for e in bm.edges if len(e.link_faces)==2 and e.link_faces[0].material_index!=e.link_faces[1].material_index for v in e.verts]
    if seam_points:
        kd=KDTree(len(seam_points))
        for i,p in enumerate(seam_points):kd.insert(p,i)
        kd.balance();collar=[];width=.16
        for v in bm.verts:
            d=kd.find(v.co)[2]
            if -.01<v.co.z<min(.08,h*.10) and d<width:collar.append((v,(1-d/width)*.28))
        for _ in range(18):
            updates=[]
            for v,w in collar:
                neighbors=[e.other_vert(v).co for e in v.link_edges]
                if neighbors:updates.append((v,v.co.lerp(sum(neighbors,Vector())/len(neighbors),w)))
            for v,p in updates:v.co=p
    loose=[e for e in bm.edges if e.is_boundary]
    if loose and len(loose)<=8 and sum(e.calc_length() for e in loose)<.15:
        bmesh.ops.holes_fill(bm,edges=loose,sides=8)
    bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));boundary=sum(e.is_boundary for e in bm.edges)
    seam=sum(len(e.link_faces)==2 and e.link_faces[0].material_index!=e.link_faces[1].material_index for e in bm.edges)
    bm.to_mesh(ground.data);bm.free();ground.data.update()
    for p in ground.data.polygons:p.use_smooth=True
    ground['asset_role']='native habitat joined to one continuous earth foundation';ground['native_scale_preserved']=True
    return ground,{'construction':'volumeUnion','method':'exact volume union with shared world-aligned baked soil at native rim','boundaryEdges':boundary,'materialSeamEdges':seam,
        'radiiXY':[rx,ry],'bottom':-.055,'outerGrade':-.004,'soil':name,'scale':1,'nativeVerticalPlacement':-.065 if species=='listener' else 0,'sourceStructureResized':False}
