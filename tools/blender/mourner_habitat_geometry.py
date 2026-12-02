"""Authored basin, level water and bank ecology around a native Rodin root den."""
import math
import random
import json
from pathlib import Path
import bpy
import numpy as np
from mathutils import Vector

TAU = math.tau
RNG = random.Random(194171)
OUTER_CENTER=(.2,.5)
OUTER_RADII=(4.2,5.5)


def material(name, color, roughness=.85, texture=None, normal=None):
    m = bpy.data.materials.new(name)
    m.diffuse_color = (*color, 1)
    m.use_nodes = True
    nodes, links = m.node_tree.nodes, m.node_tree.links
    shader = nodes.get('Principled BSDF')
    shader.inputs['Base Color'].default_value = (*color, 1)
    shader.inputs['Roughness'].default_value = roughness
    if texture:
        tex = nodes.new('ShaderNodeTexImage')
        tex.image = bpy.data.images.load(str(texture), check_existing=True)
        tex.image.pack()
        links.new(tex.outputs['Color'], shader.inputs['Base Color'])
    if normal:
        tex = nodes.new('ShaderNodeTexImage')
        tex.image = bpy.data.images.load(str(normal), check_existing=True)
        tex.image.colorspace_settings.name = 'Non-Color'; tex.image.pack()
        n = nodes.new('ShaderNodeNormalMap'); n.inputs['Strength'].default_value = .3
        links.new(tex.outputs['Color'], n.inputs['Color']); links.new(n.outputs['Normal'], shader.inputs['Normal'])
    return m


class Geometry:
    def __init__(self, name, mat):
        self.name, self.mat, self.vertices, self.faces, self.uv = name, mat, [], [], []

    def add(self, points, faces, uv=None):
        offset = len(self.vertices)
        self.vertices.extend([tuple(v) for v in points])
        self.faces.extend([tuple(offset+i for i in face) for face in faces])
        self.uv.extend(uv if uv is not None else [(v[0]*.65,v[1]*.65+v[2]*.32) for v in points])

    def tube(self, path, radii, sides=7):
        path = [Vector(p) for p in path]
        vertices, faces, uv = [], [], []
        along=0
        for i, p in enumerate(path):
            tangent = (path[min(i+1,len(path)-1)]-path[max(0,i-1)]).normalized()
            axis = tangent.cross(Vector((0,0,1)))
            if axis.length < .01: axis = tangent.cross(Vector((0,1,0)))
            axis.normalize(); other = tangent.cross(axis).normalized()
            if i:along+=(path[i]-path[i-1]).length
            for k in range(sides+1):
                a = TAU*k/sides
                vertices.append(p + radii[i]*(math.cos(a)*axis+math.sin(a)*other))
                uv.append((k/sides,along*1.5))
            if i:
                for k in range(sides):
                    a=(i-1)*(sides+1)+k;b=a+1
                    faces.append((a,b,b+sides+1,a+sides+1))
        faces.append(tuple(reversed(range(sides))))
        faces.append(tuple((len(path)-1)*(sides+1)+k for k in range(sides)))
        self.add(vertices,faces,uv)

    def build(self):
        mesh=bpy.data.meshes.new(self.name+'_Mesh');mesh.from_pydata(self.vertices,[],self.faces);mesh.update()
        mesh.uv_layers.new(name='HabitatUV')
        for p in mesh.polygons:
            for li in p.loop_indices:
                mesh.uv_layers.active.data[li].uv=self.uv[mesh.loops[li].vertex_index]
        obj=bpy.data.objects.new(self.name,mesh);bpy.context.collection.objects.link(obj)
        mesh.materials.append(self.mat)
        return obj


def boundary(angle, r=1):
    # The northeast bank is drawn back to leave the den a wide dry shelf.
    indent=.24*math.exp(-((angle-.85)/.43)**2)
    shape=1+.065*math.sin(3*angle+.7)+.035*math.sin(7*angle)-indent
    # Recess the waterline beneath the back of the den, while retaining the
    # outside footprint. This creates dry ground instead of a lip over water.
    shore_recess=.32*math.exp(-((angle-.85)/.68)**2)*max(0,min(1,(1.34-r)/.34))
    shape-=shore_recess
    if r>1:
        # One smooth outside oval contains the entire burrow, including roots.
        # Widen the bank instead of shrinking the owner's enlarged den.
        inner=boundary(angle,1)
        outer=Vector((OUTER_CENTER[0]+OUTER_RADII[0]*math.cos(angle),
                      OUTER_CENTER[1]+OUTER_RADII[1]*math.sin(angle),0))
        return inner.lerp(outer,min(1,(r-1)/.34))
    return Vector((-.4+math.cos(angle)*2.35*r*shape,-.45+math.sin(angle)*2.75*r*shape,0))


def height(r, angle):
    levels=[(0,-.39),(.55,-.37),(.86,-.27),(1,-.13),(1.065,-.035),(1.17,.02),(1.34,-.045)]
    for (a,ha),(b,hb) in zip(levels,levels[1:]):
        if r<=b:
            t=(r-a)/(b-a)
            h=ha+(hb-ha)*t + (0 if r<=1 else .022*math.sin(angle*9)*math.sin(math.pi*t))
            return h
    return -.045


def authored_maps(mat, kind):
    """Small reproducible PBR maps for authored wood/water, not painted geometry."""
    size=512
    v,u=np.mgrid[0:1:complex(size),0:1:complex(size)]
    if kind=='bark':
        warped=u+.025*np.sin(v*17+u*13)+.013*np.sin(v*41+u*37)
        grain=(np.sin(warped*145)+.45*np.sin(warped*313+v*3))*.5
        cracks=np.maximum(0,np.cos(warped*87+.5*np.sin(v*19)))**12
        h=.55+.16*grain-.35*cracks+.03*np.sin(u*881+v*173)
        base=np.array([.27,.17,.095]);color=np.clip(base[None,None,:]*(.65+h[:,:,None]*.8),0,1)
    else:
        h=.022*np.sin(u*67+v*39)+.012*np.sin(u*137-v*73)+.008*np.sin(v*193+u*37)
        variation=(np.sin(u*9)*np.sin(v*7)+1)*.5
        color=np.stack([.055+.025*variation,.14+.04*variation,.105+.03*variation],axis=-1)
    def image(label,pixels,noncolor=False):
        im=bpy.data.images.new(label,width=size,height=size,alpha=False)
        if noncolor:im.colorspace_settings.name='Non-Color'
        rgba=np.concatenate([pixels,np.ones((size,size,1))],axis=-1).astype(np.float32)
        im.pixels.foreach_set(rgba.ravel());im.update();im.pack();return im
    nodes,links=mat.node_tree.nodes,mat.node_tree.links;shader=nodes.get('Principled BSDF')
    tex=nodes.new('ShaderNodeTexImage');tex.image=image('Habitat '+kind+' albedo',color)
    links.new(tex.outputs['Color'],shader.inputs['Base Color'])
    dy,dx=np.gradient(h);power=12 if kind=='bark' else 25
    normal=np.stack([-dx*power,-dy*power,np.ones_like(h)],axis=-1)
    normal/=np.linalg.norm(normal,axis=-1,keepdims=True)
    tex=nodes.new('ShaderNodeTexImage');tex.image=image('Habitat '+kind+' normal',normal*.5+.5,True)
    n=nodes.new('ShaderNodeNormalMap');n.inputs['Strength'].default_value=.6 if kind=='bark' else .45
    links.new(tex.outputs['Color'],n.inputs['Color']);links.new(n.outputs['Normal'],shader.inputs['Normal'])


def blend_den_ground(root, objects):
    """Bake shared world-aligned bank albedo into the den's lowest soil rim.

    Retains the original generated atlas and bark above the transition. The
    result is another portable image texture, not a Blender-only shader mix.
    """
    ground=bpy.data.images.load(str(root/'unity-client/Assets/Resources/RealmOfAshes/Ground/dirt_albedo.jpg'),check_existing=True)
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=1
    scene.render.bake.use_pass_direct=False;scene.render.bake.use_pass_indirect=False;scene.render.bake.use_pass_color=True
    scene.render.bake.margin=6
    for obj in objects:
        layer=obj.data.color_attributes.new(name='BankBlend',type='FLOAT_COLOR',domain='CORNER')
        for face in obj.data.polygons:
            for li in face.loop_indices:
                z=obj.data.vertices[obj.data.loops[li].vertex_index].co.z
                t=max(0,min(1,(.65-z)/.46));weight=t*t*(3-2*t)
                layer.data[li].color=(weight,weight,weight,1)
        for mat in obj.data.materials:
            nodes,links=mat.node_tree.nodes,mat.node_tree.links;shader=nodes.get('Principled BSDF')
            source=shader.inputs['Base Color'].links[0].from_socket
            bank=nodes.new('ShaderNodeTexImage');bank.image=ground;bank.extension='REPEAT'
            geometry=nodes.new('ShaderNodeNewGeometry')
            mapping=nodes.new('ShaderNodeVectorMath');mapping.operation='SCALE';mapping.inputs['Scale'].default_value=.65
            links.new(geometry.outputs['Position'],mapping.inputs[0]);links.new(mapping.outputs[0],bank.inputs['Vector'])
            attribute=nodes.new('ShaderNodeVertexColor');attribute.layer_name='BankBlend'
            mix=nodes.new('ShaderNodeMixRGB');mix.blend_type='MIX'
            links.new(attribute.outputs['Color'],mix.inputs[0]);links.new(source,mix.inputs[1]);links.new(bank.outputs['Color'],mix.inputs[2]);links.new(mix.outputs[0],shader.inputs['Base Color'])
            image=bpy.data.images.new('Mourner den bank-matched albedo',width=2048,height=2048,alpha=False)
            target=nodes.new('ShaderNodeTexImage');target.image=image;nodes.active=target
            bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
            bpy.ops.object.bake(type='DIFFUSE');image.pack()
            links.new(target.outputs['Color'],shader.inputs['Base Color'])
            # Keep only the portable baked input and the original normal/ORM chain.
            for node in [bank,geometry,mapping,attribute,mix]:nodes.remove(node)
        obj.data.color_attributes.remove(layer)


def build(root):
    RNG.seed(194171)
    ground=root/'unity-client/Assets/Resources/RealmOfAshes/Ground'
    dry=material('Habitat dry loam',(.28,.23,.16),.94,ground/'dirt_albedo.jpg',ground/'dirt_normal.jpg')
    wet=material('Habitat wet mud',(.15,.13,.09),.72,ground/'muddy_tracks_albedo.jpg',ground/'muddy_tracks_normal.jpg')
    stone=material('Habitat river stones',(.25,.26,.24),.9,root/'unity-client/Assets/ThirdParty/OpenGameArt/MajadroidApocalypticBuildings/Textures/Rocks007_1K_Color.jpg')
    leaf=material('Habitat reeds olive',(.19,.235,.074),.92)
    stalk=material('Habitat faded reed stems',(.31,.28,.12),.9)
    cob=material('Habitat reed seed heads',(.115,.065,.027),.95)
    water=material('Habitat separate level water',(.035,.10,.073),.20)
    bsdf=water.node_tree.nodes['Principled BSDF']
    bsdf.inputs['IOR'].default_value=1.333
    bsdf.inputs['Transmission Weight'].default_value=.45
    bsdf.inputs['Coat Weight'].default_value=.35
    bsdf.inputs['Coat Roughness'].default_value=.12
    authored_maps(water,'water')
    objects=[]
    segments=144
    rings=[.035,.35,.55,.72,.86,.95,1]+[1+i*.34/20 for i in range(1,21)]
    for name,first,last,mat in [('Pond earthen basin',0,6,wet),('Pond dry bank',6,len(rings)-1,dry)]:
        geo=Geometry(name,mat)
        points=[];faces=[]
        selected=rings[first:last+1]
        for r in selected:
            for j in range(segments):
                a=TAU*j/segments;p=boundary(a,r);p.z=height(r,a)
                if r>1:
                    distance=math.hypot((p.x-1.15)/2.1,(p.y-2.3)/1.95)
                    t=max(0,min(1,(1.15-distance)/.25))
                    # Blend toward bank grade, never build a raised mound.
                    p.z+=(max(p.z,-.004)-p.z)*t*t*(3-2*t)
                points.append(p)
        for i in range(len(selected)-1):
            for j in range(segments):
                a=i*segments+j;b=i*segments+(j+1)%segments
                faces.append((a,a+segments,b+segments,b))
        if first==0:faces.append(tuple(reversed(range(segments))))
        geo.add(points,faces,[(p.x*.65,p.y*.65) for p in points]);objects.append(geo.build())
    # Low earthen seam extends below grade for eventual terrain insertion.
    geo=Geometry('Pond buried perimeter seam',dry)
    for j in range(segments):
        a=boundary(TAU*j/segments,1.34);b=boundary(TAU*(j+1)/segments,1.34)
        geo.add([(a.x,a.y,-.045),(b.x,b.y,-.045),(b.x,b.y,-.16),(a.x,a.y,-.16)],[(0,3,2,1)])
    objects.append(geo.build())
    geo=Geometry('Pond_Water_Independent',water)
    vertices=[(-.4,-.45,-.129)]
    for j in range(segments):
        p=boundary(TAU*j/segments);p.z=-.129;vertices.append(p)
    geo.add(vertices,[(0,j+1,(j+1)%segments+1) for j in range(segments)],[(p[0]/7+.5,p[1]/8+.5) for p in vertices])
    obj=geo.build();obj['water_surface_horizontal']=True;objects.append(obj)
    leaves=Geometry('Pond bank reeds and leaves',leaf);stems=Geometry('Pond bank stems',stalk);heads=Geometry('Pond cattail heads',cob)
    for group in range(33):
        angle=[2.45,3.45,5.25][group%3]+RNG.gauss(0,.24)
        # Keep the den approach and dry front-right shelf clear.
        if -.15 < math.atan2(math.sin(angle),math.cos(angle)) < 1.25: continue
        r=RNG.uniform(1.00,1.31);p=boundary(angle,r);p.z=height(r,angle)
        for k in range(RNG.randint(10,17)):
            theta=RNG.uniform(0,TAU);h=RNG.uniform(.28,.78)
            start=p+Vector((RNG.uniform(-.13,.13),RNG.uniform(-.13,.13),0))
            lean=Vector((math.cos(theta),math.sin(theta),0))*RNG.uniform(.14,.38)
            side=Vector((-math.sin(theta),math.cos(theta),0))*RNG.uniform(.017,.038)
            points=[];faces=[]
            for n in range(6):
                t=n/5;q=start+Vector((0,0,h*math.sin(t*1.5)))+lean*t*t
                w=math.sin(math.pi*t*.94)*.85+.07
                points.extend([q-side*w,q+side*w])
                if n: faces.append(((n-1)*2,n*2,n*2+1,(n-1)*2+1))
            leaves.add(points,faces)
        for k in range(RNG.randint(1,4)):
            q=p+Vector((RNG.uniform(-.14,.14),RNG.uniform(-.14,.14),0))
            h=RNG.uniform(.6,1.05)
            tip=q+Vector((RNG.uniform(-.07,.07),RNG.uniform(-.07,.07),h))
            stems.tube([q,(q+tip)/2,tip],[.008,.007,.004],5)
            heads.tube([tip-Vector((0,0,.13)),tip-Vector((0,0,.11)),tip,tip+Vector((0,0,.025))],[.014,.022,.021,.004],7)
    objects.extend([leaves.build(),stems.build(),heads.build()])
    rocks=Geometry('Pond irregular bank stones',stone)
    from mathutils.bvhtree import BVHTree
    support_vertices=[];support_faces=[]
    for obj in objects:
        if obj.name not in ('Pond earthen basin','Pond dry bank'):continue
        offset=len(support_vertices)
        support_vertices.extend([obj.matrix_world@v.co for v in obj.data.vertices])
        support_faces.extend([tuple(offset+i for i in face.vertices) for face in obj.data.polygons])
    support_tree=BVHTree.FromPolygons(support_vertices,support_faces)
    placed_stones=0;ground_samples=0;max_air_gap=-float('inf')
    # Deterministic low faceted stones with authored metre dimensions.
    for i in range(75):
        angle=RNG.uniform(0,TAU);r=RNG.uniform(1.01,1.32)
        if .25<angle<1.3: continue
        p=boundary(angle,r);p.z=height(r,angle)
        sx,sy,sz=RNG.uniform(.055,.19),RNG.uniform(.05,.16),RNG.uniform(.04,.14)
        points=[]
        for z,rad in [(0,.9),(sz,1),(sz*1.65,.45)]:
            for k in range(7):
                a=TAU*k/7;noise=RNG.uniform(.78,1.18)
                points.append(p+Vector((math.cos(a)*sx*rad*noise,math.sin(a)*sy*rad*noise,z)))
        # Sample the actual triangle surface under the whole stone footprint.
        # Translate the intact stone down until its lowest ring is embedded
        # everywhere, instead of grounding only its centre on a smooth formula.
        samples=[(v.x,v.y) for v in points[:7]]+[(p.x,p.y)]
        for u in [-.75,-.25,.25,.75]:
            for v in [-.75,-.25,.25,.75]:
                if u*u+v*v<.9:samples.append((p.x+u*sx*.7,p.y+v*sy*.7))
        supports=[]
        for x,y in samples:
            hit=support_tree.ray_cast(Vector((x,y,100)),Vector((0,0,-1)),200)[0]
            if hit is None:break
            supports.append(hit.z)
        if len(supports)!=len(samples):continue
        dz=min(supports)-p.z-.006
        for vertex in points:vertex.z+=dz
        gap=max(points[0].z-h for h in supports)
        if gap>-.005:raise RuntimeError('Stone is floating above the authored ground')
        max_air_gap=max(max_air_gap,gap);ground_samples+=len(samples);placed_stones+=1
        faces=[]
        for level in range(2):
            for k in range(7):faces.append((level*7+k,level*7+(k+1)%7,(level+1)*7+(k+1)%7,(level+1)*7+k))
        faces.append(tuple(14+k for k in range(7)));rocks.add(points,faces)
    obj=rocks.build()
    obj['grounding_audit']=json.dumps({'stones':placed_stones,'surfaceSamples':ground_samples,'maxAirGap':max_air_gap,'surface':'actual basin/bank triangles','placement':'translation only; base embedded at least 6 mm'})
    objects.append(obj)
    return objects
