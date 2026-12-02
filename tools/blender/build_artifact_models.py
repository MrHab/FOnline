"""Original artifact geometry authored from the v2 concept images.
No model is loaded or imported. All vertices, UVs and PBR textures are authored here.
blender --background --factory-startup --python-exit-code 1 --python tools/blender/build_artifact_models.py
"""
import argparse
import hashlib
import json
import math
import random
import sys
from pathlib import Path
import bpy
import numpy as np
from mathutils import Vector, Euler, noise

ROOT=Path(__file__).resolve().parents[2]
OUT=ROOT/'public/assets/models/items/artifacts-v2'
SOURCE=ROOT/'source-assets/artifacts-v2'
PI=math.pi
MATS={}
ROOT_OBJECT=None
RNG=random.Random(7319)


def noise_at(p,scale=1):
    return noise.noise(Vector(p)*scale,noise_basis='PERLIN_ORIGINAL')


def image(name,data,noncolor=False):
    img=bpy.data.images.new(name,width=data.shape[1],height=data.shape[0],alpha=True)
    img.colorspace_settings.name='Non-Color' if noncolor else 'sRGB'
    img.pixels.foreach_set(np.ascontiguousarray(data,dtype=np.float32).ravel())
    img.pack()
    return img


def material(name,color,metal=.2,rough=.65,glow=0,alpha=1):
    if name in MATS:return MATS[name]
    mat=bpy.data.materials.new(name);mat.use_nodes=True
    shader=mat.node_tree.nodes.get('Principled BSDF')
    shader.inputs['Metallic'].default_value=metal
    shader.inputs['Roughness'].default_value=rough
    shader.inputs['Alpha'].default_value=alpha
    if alpha<1:mat.surface_render_method='DITHERED'
    shader.inputs['Emission Color'].default_value=(*color,1)
    shader.inputs['Emission Strength'].default_value=glow
    if glow<=.5:
        n=256
        yy,xx=np.mgrid[0:n,0:n].astype(np.float32)/n
        rng=np.random.default_rng(4721)
        height=np.zeros((n,n),np.float32)
        for cells,weight in [(4,.30),(8,.23),(16,.17),(32,.13),(64,.09),(128,.05),(256,.03)]:
            grid=rng.random((cells,cells),dtype=np.float32)
            sx=xx*cells;sy=yy*cells;ix=sx.astype(int)%cells;iy=sy.astype(int)%cells
            fx=sx-np.floor(sx);fy=sy-np.floor(sy);fx=fx*fx*(3-2*fx);fy=fy*fy*(3-2*fy)
            value=(grid[iy,ix]*(1-fx)+grid[iy,(ix+1)%cells]*fx)*(1-fy)+(grid[(iy+1)%cells,ix]*(1-fx)+grid[(iy+1)%cells,(ix+1)%cells]*fx)*fy
            height+=value*weight
        height=(height-height.min())/(height.max()-height.min())
        grain=rng.random((n,n),dtype=np.float32)
        # Irregular Voronoi seams and small pits, without periodic cross-hatching.
        cells=19;coords=np.floor(np.dstack((xx,yy))*cells).astype(int);fraction=np.dstack((xx,yy))*cells-coords
        lattice=rng.random((cells,cells,2),dtype=np.float32);first=np.full((n,n),100.,np.float32);second=first.copy()
        for dy in [-1,0,1]:
            for dx in [-1,0,1]:
                offset=lattice[(coords[:,:,1]+dy)%cells,(coords[:,:,0]+dx)%cells]+np.array([dx,dy])-fraction
                distance=np.sqrt(np.sum(offset*offset,axis=2))
                second=np.minimum(second,np.maximum(first,distance));first=np.minimum(first,distance)
        cracks=np.exp(-(second-first)*65)
        height=height*.74-cracks*.07+grain*.035
        tone=np.clip(.40+height*.82+grain*.10-cracks*.19,.22,1.12)
        data=np.ones((n,n,4),np.float32)
        data[:,:,:3]=np.asarray(color)[None,None,:]*tone[:,:,None]
        data[:,:,:3]+=((grain>.985)*.13)[:,:,None]
        texture=mat.node_tree.nodes.new('ShaderNodeTexImage');texture.image=image(name+'_albedo',data)
        mat.node_tree.links.new(texture.outputs['Color'],shader.inputs['Base Color'])
        data=np.ones((n,n,4),np.float32);data[:,:,:3]=np.clip(rough+(height-.5)*.25, .12,.98)[:,:,None]
        tex=mat.node_tree.nodes.new('ShaderNodeTexImage');tex.image=image(name+'_roughness',data,True)
        mat.node_tree.links.new(tex.outputs['Color'],shader.inputs['Roughness'])
        gy,gx=np.gradient(height+grain*.045)
        normal=np.dstack((-gx*4.8,-gy*4.8,np.ones_like(gx)))
        normal/=np.linalg.norm(normal,axis=2,keepdims=True)
        data=np.ones((n,n,4),np.float32);data[:,:,:3]=normal*.5+.5
        tex=mat.node_tree.nodes.new('ShaderNodeTexImage');tex.image=image(name+'_normal',data,True)
        node=mat.node_tree.nodes.new('ShaderNodeNormalMap');node.inputs['Strength'].default_value=.8
        mat.node_tree.links.new(tex.outputs['Color'],node.inputs['Color']);mat.node_tree.links.new(node.outputs['Normal'],shader.inputs['Normal'])
    else:shader.inputs['Base Color'].default_value=(*color,1)
    mat.diffuse_color=(*color,alpha);MATS[name]=mat
    return mat


def mesh(name,vertices,faces,uv,mat,smooth=True):
    data=bpy.data.meshes.new(name);data.from_pydata(vertices,[],faces);data.update()
    obj=bpy.data.objects.new(name,data);bpy.context.collection.objects.link(obj);obj.parent=ROOT_OBJECT
    layer=data.uv_layers.new(name='UVMap')
    for poly in data.polygons:
        poly.use_smooth=smooth
        for loop in poly.loop_indices:layer.data[loop].uv=uv[data.loops[loop].vertex_index]
    data.materials.append(mat)
    return obj


def blob(name,center,radii,mat,rough=.08,segments=28,rings=18,rotation=(0,0,0)):
    vertices=[];uv=[];faces=[];rot=Euler(rotation).to_matrix();center=Vector(center)
    for j in range(rings+1):
        v=j/rings;t=PI*v
        for i in range(segments+1):
            u=i/segments;a=u*2*PI
            unit=Vector((math.sin(t)*math.cos(a),math.sin(t)*math.sin(a),math.cos(t)))
            dent=1+rough*(noise_at(unit*6+Vector((2,4,1)))*.7+noise_at(unit*19)*.3)
            p=rot@Vector((unit.x*radii[0]*dent,unit.y*radii[1]*dent,unit.z*radii[2]*dent))+center
            vertices.append(tuple(p));uv.append((u,v))
    for j in range(rings):
        for i in range(segments):
            a=j*(segments+1)+i;b=a+segments+1
            faces.append((a,a+1,b+1,b))
    return mesh(name,vertices,faces,uv,mat)


def tube(name,points,radius,mat,sides=10,jag=.12,cap=True):
    points=[Vector(p) for p in points];vertices=[];uv=[];faces=[]
    for i,p in enumerate(points):
        tangent=(points[min(i+1,len(points)-1)]-points[max(0,i-1)]).normalized()
        normal=tangent.cross(Vector((0,0,1)))
        if normal.length<.1:normal=tangent.cross(Vector((1,0,0)))
        normal.normalize();bitangent=tangent.cross(normal).normalized()
        r=radius[i] if isinstance(radius,list) else radius
        for j in range(sides+1):
            a=j/sides*2*PI;direction=normal*math.cos(a)+bitangent*math.sin(a)
            bulge=1+jag*noise_at((p+direction*.005)*200)
            vertices.append(tuple(p+direction*r*bulge));uv.append((i/max(1,len(points)-1),j/sides))
    for i in range(len(points)-1):
        for j in range(sides):
            a=i*(sides+1)+j;b=a+sides+1;faces.append((a,b,b+1,a+1))
    if cap:
        faces.append(tuple(reversed(range(sides))));faces.append(tuple((len(points)-1)*(sides+1)+j for j in range(sides)))
    return mesh(name,vertices,faces,uv,mat)


def patch(name,fn,mat,thickness=.004,nu=18,nv=18):
    vertices=[];uv=[];faces=[]
    for side in range(2):
        for j in range(nv+1):
            for i in range(nu+1):
                u=i/nu;v=j/nv;p=Vector(fn(u,v))
                du=Vector(fn(min(1,u+.001),v))-Vector(fn(max(0,u-.001),v))
                dv=Vector(fn(u,min(1,v+.001)))-Vector(fn(u,max(0,v-.001)))
                normal=du.cross(dv).normalized();p+=normal*((side-.5)*thickness)
                vertices.append(tuple(p));uv.append((u,v))
    layer=(nu+1)*(nv+1)
    for side in range(2):
        for j in range(nv):
            for i in range(nu):
                a=side*layer+j*(nu+1)+i;b=a+nu+1
                faces.append((a,a+1,b+1,b) if side==0 else (a,b,b+1,a+1))
    edge=list(range(nu+1))+[(j+1)*(nu+1)+nu for j in range(nv)]+[nv*(nu+1)+i for i in range(nu-1,-1,-1)]+[j*(nu+1) for j in range(nv-1,0,-1)]
    for i,a in enumerate(edge):
        b=edge[(i+1)%len(edge)];faces.append((a,b,b+layer,a+layer))
    return mesh(name,vertices,faces,uv,mat)


def shard(name,center,size,mat,rotation=(0,0,0)):
    center=Vector(center);rot=Euler(rotation).to_matrix()
    shape=[(-.5,-.4,-.5),(.5,-.35,-.5),(.4,.4,-.5),(-.45,.45,-.5),(-.3,-.25,.3),(.35,-.2,.45),(.15,.25,.65),(-.3,.22,.3)]
    vertices=[tuple(center+rot@Vector((p[0]*size[0],p[1]*size[1],p[2]*size[2]))) for p in shape]
    faces=[(0,3,2,1),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7),(4,5,6,7)]
    return mesh(name,vertices,faces,[(p[0]+.5,p[2]+.5) for p in shape],mat,False)


def crust_chips(center,radii,mat,count=32,seed=1):
    rng=random.Random(seed)
    for i in range(count):
        z=rng.uniform(-.9,.9);a=rng.random()*2*PI;r=math.sqrt(1-z*z)
        d=Vector((r*math.cos(a),r*math.sin(a),z))
        p=Vector(center)+Vector((d.x*radii[0],d.y*radii[1],d.z*radii[2]))*.97
        size=rng.uniform(.005,.014)
        shard('Crust chip',p,(size,size*.65,size*1.3),mat,(rng.random()*3,rng.random()*3,rng.random()*3))


def ellipse(name,center,rx,rz,mat,minor=.004,phase=0):
    c=Vector(center)
    points=[c+Vector((rx*math.cos(2*PI*i/64+phase),0,rz*math.sin(2*PI*i/64+phase))) for i in range(65)]
    return tube(name,points,minor,mat,8,cap=False)


def build(kind):
    dark=material('Oxidized meteorite',(.105,.11,.115),.58,.76)
    iron=material('Iron laminae',(.28,.26,.21),.72,.52)
    if kind=='spring':
        cyan=material('Cyan crystalline vein',(.16,.64,.8),.15,.25,.32)
        for strand in range(2):
            points=[];radii=[]
            for i in range(137):
                t=i/136;a=t*PI*3.4+strand*PI
                r=.057*(.9+.1*math.sin(t*8))
                points.append((r*math.cos(a),r*math.sin(a),-.125+t*.25))
                radii.append(.009*(.35+.65*math.sin(PI*t)**.3))
            tube('Twisted meteoric helix',points,radii,dark,12,.3)
            tube('Exposed cyan seam',[(p[0]*1.07,p[1]*1.07,p[2]) for p in points],.0028,cyan,6,.2)
        for i in range(9):
            t=(i+.5)/9;a=t*PI*3.4;z=-.125+t*.25
            p=Vector((.056*math.cos(a),.056*math.sin(a),z))
            tube('Crystalline bridge',[p*(1-u)+Vector((-p.x,-p.y,z))*u for u in [j/8 for j in range(9)]],.0027,cyan,7,.35)
            shard('Torn helix edge',(p.x,p.y,z),(.014,.012,.027),iron,(i*.3,i*.8,a))
    elif kind=='vein':
        red=material('Hematite ribs',(.39,.065,.045),.36,.54)
        ember=material('Crimson fissures',(.65,.008,.004),.05,.3,1.5)
        blob('Dense hematite matrix',(0,0,-.025),(.125,.065,.045),dark,.19)
        for i in range(5):
            x=-.09+i*.044;h=.065+.035*math.sin((i+1)*.6)
            blob('Thick oblique hematite rib',(x,0,h*.22),(.017,.053,h*.68),red,.28,20,14,rotation=(.15,-.16,.06))
            shard('Broken hematite tip',(x+.005,-.006,h*.76),(.028,.042,.045),red,(.1,-.1,.03))
            tube('Inner crimson cleft',[(x+.016,(t-.5)*.105,-.012+h*.52*math.sin(PI*t)**.6) for t in [j/25 for j in range(26)]],.0016,ember,5)
        crust_chips((0,0,-.025),(.125,.065,.045),iron,42,11)
    elif kind=='node':
        violet=material('Porous violet mineral',(.13,.055,.22),.27,.62)
        light=material('Amethyst deposits',(.29,.11,.43),.13,.3,.08)
        # A real three-lobed torus knot, rather than intersecting plumbing parts.
        points=[]
        for i in range(193):
            t=i/192*2*PI;r=.063+.023*math.cos(3*t)
            points.append((r*math.cos(2*t),r*math.sin(2*t),.039*math.sin(3*t)))
        tube('Interwoven gravitational knot',points,.019,violet,14,.24,False)
        for i in range(44):
            t=i/44*2*PI;r=.063+.023*math.cos(3*t);p=(r*math.cos(2*t),r*math.sin(2*t),.039*math.sin(3*t))
            shard('Violet crust deposit',p,(.012,.009,.016),light,(t,t*.7,t*1.9))
    elif kind=='drop':
        aqua=material('Turquoise vitreous lens',(.085,.52,.55),.1,.17,.08,.64)
        silver=material('Suspended silver filaments',(.54,.68,.66),.8,.28)
        def tear(u,v):
            a=u*2*PI;t=v*PI;z=.10*math.cos(t)
            r=.064*math.sin(t)*(.68+.35*math.cos(t))
            return (r*math.cos(a)+.018*(1-math.cos(t)),r*.64*math.sin(a),z)
        # Closed parametric tear with a deliberately narrow, curved lower point.
        verts=[tear(i/40,j/30) for j in range(31) for i in range(41)]
        faces=[(j*41+i,j*41+i+1,(j+1)*41+i+1,(j+1)*41+i) for j in range(30) for i in range(40)]
        mesh('Single condensed tear',verts,faces,[(i/40,j/30) for j in range(31) for i in range(41)],aqua)
        tube('Meteoric seam along one edge',[(.065*math.sin(t)*(.68+.35*math.cos(t))+.018*(1-math.cos(t)),0,.10*math.cos(t)) for t in [j/50*PI for j in range(51)]],.0055,dark,9,.4)
        for k in range(3):
            points=[(.024*math.sin(t*8+k)+.007*k,-.012,.08-t*.16) for t in [j/40 for j in range(41)]]
            tube('Silver filament',points,.0007,silver,5,0)
        for i in range(12):
            x=RNG.uniform(-.026,.026);z=RNG.uniform(-.055,.065)
            blob('Trapped bubble',(x,-.006,z),(.0027,.0027,.0027),silver,0,8,6)
    elif kind=='bloodkin':
        blood=material('Ferric organ lobes',(.33,.055,.034),.18,.43)
        vein=material('Dark branching veins',(.095,.012,.01),.3,.45)
        blob('Joined ferric body',(0,.023,-.002),(.068,.035,.085),vein,.19,24,18)
        lobes=[(-.039,0,.036,.048,.05,.058),(.039,.004,.034,.05,.047,.061),(-.025,0,-.04,.033,.04,.043),(.027,.003,-.039,.034,.04,.045)]
        for k,(x,y,z,rx,ry,rz) in enumerate(lobes):
            blob('Swollen ferric lobe',(x,y,z),(rx,ry,rz),blood,.14,26,18)
            for branch in range(3):
                points=[]
                for i in range(23):
                    t=i/22;a=t*2.1-.8+branch*.6
                    latitude=(t-.5)*1.4
                    points.append((x+rx*math.cos(latitude)*math.sin(a)*1.01,y-ry*math.cos(latitude)*math.cos(a)*1.01,z+rz*math.sin(latitude)))
                tube('Branching ferric vein',points,.0017,vein,6)
        for i in range(8):shard('Central mineral cleft',(RNG.uniform(-.013,.013),-.025,-.09+i*.027),(.02,.02,.038),dark,(.1,i*.2,.1))
    elif kind=='shell':
        ochre=material('Stratified carapace',(.48,.31,.12),.27,.71)
        under=material('Recessed shell margins',(.12,.14,.13),.3,.8)
        blob('Overlapping crown plate',(0,0,.096),(.025,.025,.012),ochre,.1,20,12)
        for i in range(6):
            a=i/6*2*PI
            def plate(u,v,a=a):
                theta=.12+v*1.48;phi=a+(u-.5)*1.18
                r=.10*math.sin(theta)*(1+.05*math.sin(phi*11+theta*9))
                return (r*math.cos(phi),r*math.sin(phi),.095*math.cos(theta))
            patch('Overlapping shell foundation',plate,under,.012,12,14)
            def coat(u,v,a=a):
                theta=.15+v*1.4;phi=a+(u-.5)*1.01;r=.105*math.sin(theta)*(1+.04*math.sin(phi*13+theta*12))
                return (r*math.cos(phi),r*math.sin(phi),.101*math.cos(theta)+.003)
            patch('Ochre carapace plate',coat,ochre,.006,12,14)
    elif kind=='warmer':
        core=material('Amber incandescent honeycomb',(.62,.19,.015),.05,.28,.45)
        ember=material('Ember fissure light',(.8,.10,.004),0,.2,1.1)
        blob('Amber interior',(0,0,0),(.064,.058,.084),core,.11,28,20)
        for i in range(3):
            a=i/3*2*PI+.2
            def petal(u,v,a=a):
                theta=.52+v*2.2;phi=a+(u-.5)*1.22
                r=(.079+.011*math.sin(v*5))*math.sin(theta)
                return (r*math.cos(phi),r*math.sin(phi),.112*math.cos(theta))
            patch('Split curled basalt crust',petal,dark,.009,14,18)
            tube('Amber crust edge',[petal(0,j/40) for j in range(41)],.0014,ember,5)
        for i in range(34):
            a=RNG.random()*2*PI;z=RNG.uniform(-.06,.06);r=.059*math.sqrt(max(0,1-(z/.084)**2))
            shard('Honeycomb core cell',(r*math.cos(a),r*math.sin(a),z),(.013,.012,.015),core,(a,a*.6,a))
    elif kind=='sieve':
        lime=material('Porous filter ceramic',(.34,.37,.095),.16,.76)
        glow=material('Lime inner pore walls',(.32,.43,.08),.1,.55,.23)
        ellipse('Uneven filter rim',(0,0,0),.102,.099,lime,.012)
        for k in range(7):
            a=k/6*2*PI;x=0 if k==6 else .060*math.cos(a);z=0 if k==6 else .057*math.sin(a)
            ellipse('Open filter pore',(x,-.001,z),.023+(k%2)*.002,.024,glow,.007)
        for i in range(42):
            a=RNG.random()*2*PI;r=RNG.uniform(.086,.108)
            shard('Filter crust',(r*math.cos(a),RNG.uniform(-.012,.012),r*math.sin(a)),(.012,.012,.013),dark,(a,0,a))
    elif kind=='thunderer':
        blue=material('Cobalt crystal',(.025,.07,.24),.4,.31)
        charge=material('Electric inner vein',(.012,.13,.95),.12,.3,1.3)
        blob('Irregular conductive core',(0,0,-.015),(.035,.03,.068),blue,.29,22,16)
        for k in range(3):shard('Jagged cobalt spire',((k-1)*.017,.004*k,.017),(.026,.032,.16-k*.019),blue,(.05,-.1+k*.13,.06))
        for k in range(3):
            a=k/3*2*PI+.4;points=[]
            for i in range(49):
                t=i/48;r=.052+.035*math.sin(t*PI*.9)
                points.append((r*math.cos(a),r*math.sin(a),-.085+t*(.21-k*.014)))
            tube('Curving conductive prong',points,[.013*(1-i/49)**.7+.001 for i in range(49)],iron,10,.16)
            for i in range(5):
                p=points[5+i*5];shard('Cobalt electrode deposit',p,(.012,.014,.025),blue,(a,0,a*.5))
        tube('Electric core fissure',[(.006*math.sin(t*13),-.038,-.07+t*.14) for t in [i/32 for i in range(33)]],.0018,charge,6)
    elif kind=='husher':
        slate=material('Light absorbing slate',(.075,.078,.087),.27,.75)
        glass=material('Smoky polished glass edge',(.13,.145,.16),.52,.2)
        for k in range(3):
            def fin(u,v,k=k):
                z=-.11+v*.22;x=(k-1)*.035+(u-.5)*.067*math.sin(PI*v)**.7+.013*math.sin(v*PI*1.3+k*.4)
                y=k*.012+(u-.5)**2*.028+.006*math.sin(v*4+k)
                return(x,y,z)
            patch('Overlapping smoky fin',fin,slate,.005,12,24)
            tube('Polished slate edge',[fin(0,j/48) for j in range(49)],.0015,glass,5)
        blob('Joined lower slate root',(.01,.007,-.095),(.043,.022,.026),slate,.13,20,12)
    elif kind=='anchor':
        lodestone=material('Pitted magnetic iron',(.18,.17,.145),.71,.63)
        blob('Dense lobed lodestone',(0,0,0),(.074,.064,.07),lodestone,.18,28,20)
        for k in range(3):
            a=k/3*2*PI+.45;points=[]
            for i in range(49):
                t=i/48;r=.052+.047*math.sin(t*PI)-.025*t
                points.append((r*math.cos(a),r*math.sin(a),.02-.115*t+.045*t*t))
            tube('Downward curved mineral hook',points,[.026*(1-i/49)**.6+.001 for i in range(49)],lodestone,12,.2)
        for k in range(3):shard('Jagged magnetic ridge',((k-1)*.023,0,.073),(.027,.034,.082-k*.012),lodestone,(0,k*.18,0))
        for k in range(3):ellipse('Magnetic striation',(0,-.057,0),.026+k*.01,.022+k*.009,iron,.0009)
    elif kind=='dew':
        rind=material('Wet acid mineral rind',(.11,.17,.035),.38,.52)
        acid=material('Acid condensed interior',(.40,.59,.065),.05,.22,.2,.84)
        beads=material('Condensate bead',(.41,.64,.12),.08,.14,.06,.7)
        centers=[(-.043,0,-.028),(.044,.008,-.026),(.004,.005,.052)]
        for j,c in enumerate(centers):
            blob('Broken stony rind',c,(.054,.047,.056),rind,.22,26,18)
            front=Vector(c)+Vector((0,-.027,0))
            blob('Exposed acid interior',front,(.040,.033,.043),acid,.035,26,18)
            for k in range(12):
                a=k/12*2*PI;p=(c[0]+.039*math.cos(a),c[1]-.033,c[2]+.044*math.sin(a))
                shard('Broken rind border',p,(.009,.009,.013),rind,(a,0,a*.4))
            for k in range(8):
                a=k/8*2*PI;p=(c[0]+.041*math.cos(a),c[1]-.041,c[2]+.040*math.sin(a))
                blob('Condensate bead',p,(.0028,.0028,.0028),beads,0,8,6)
    elif kind=='memory':
        pearl=material('Smoky lilac crystal',(.30,.24,.39),.22,.24,.08,.83)
        lamina=material('Pearlescent echo lamina',(.53,.48,.60),.55,.19,.12)
        eye=material('Off center dark echo',(.052,.027,.09),.35,.23,.04)
        blob('Flattened echo crystal',(0,.006,0),(.073,.023,.112),pearl,.065,36,24)
        ellipse('Jagged outer crystal rim',(0,0,0),.074,.112,iron,.0043)
        for k in range(3):ellipse('Nested echo lamella',(.012+k*.002,-.023-k*.001,-.008),.06-k*.015,.089-k*.021,lamina,.0019)
        blob('Off center dark eye',(.018,-.027,-.018),(.021,.008,.029),eye,.035,24,16)
        for k in range(2):shard('Broken echo protrusion',(-.018+k*.032,0,.109),(.018,.022,.039),pearl,(0,k*.4,0))
    else:raise RuntimeError('Unknown concept '+kind)


def main():
    global ROOT_OBJECT,RNG
    parser=argparse.ArgumentParser();parser.add_argument('--ids',default='')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:] if '--' in sys.argv else [])
    selected=set(args.ids.split(',')) if args.ids else None
    catalog_path=ROOT/'data/artifact-presentation.json'
    catalog=json.loads(catalog_path.read_text(encoding='utf-8'))
    if catalog.get('modelManifest', '').endswith('artifacts-rodin/manifest.json'):
        raise RuntimeError('The live catalog uses Rodin models. Import them with tools/import-rodin-artifacts.js; this procedural draft generator is retired.')
    OUT.mkdir(parents=True,exist_ok=True);(SOURCE/'blend').mkdir(parents=True,exist_ok=True)
    records=[]
    for row in catalog['artifacts']:
        if selected and row['id'] not in selected:continue
        reference=ROOT/row['reference'];ref_hash=hashlib.sha256(reference.read_bytes()).hexdigest()
        bpy.ops.wm.read_factory_settings(use_empty=True);MATS.clear();RNG=random.Random(7319+sum(map(ord,row['id'])))
        ROOT_OBJECT=bpy.data.objects.new('item_'+row['itemId'],None);bpy.context.collection.objects.link(ROOT_OBJECT)
        ROOT_OBJECT['realm_item_id']=row['itemId'];ROOT_OBJECT['realm_artifact_type']=row['id']
        ROOT_OBJECT['realm_schema']='realm.original-artifact.v2';ROOT_OBJECT['reference_sha256']=ref_hash
        ROOT_OBJECT['geometry_origin']='authored-from-scratch';ROOT_OBJECT['legacy_geometry_imported']=False
        build(row['id'])
        # Join meshes into one native object with material slots; preserve all UVs.
        objects=[obj for obj in bpy.context.scene.objects if obj.type=='MESH']
        bpy.ops.object.select_all(action='DESELECT')
        for obj in objects:obj.select_set(True)
        bpy.context.view_layer.objects.active=objects[0];bpy.ops.object.join()
        merged=bpy.context.object;merged.name='Artifact_'+row['id']+'_original';merged.parent=ROOT_OBJECT
        merged.data.calc_loop_triangles();triangles=len(merged.data.loop_triangles)
        if not 500<triangles<20000:raise RuntimeError(row['id']+': triangle budget '+str(triangles))
        points=[merged.matrix_world@v.co for v in merged.data.vertices]
        low=[min(p[a] for p in points) for a in range(3)];high=[max(p[a] for p in points) for a in range(3)]
        # Native dimensions are authored in metres; no post-import size fitting.
        bpy.context.preferences.filepaths.save_version=0
        blend=SOURCE/'blend'/(row['id']+'.blend');bpy.ops.wm.save_as_mainfile(filepath=str(blend),compress=True)
        bpy.ops.object.select_all(action='DESELECT');ROOT_OBJECT.select_set(True);merged.select_set(True)
        file=OUT/('item_'+row['itemId']+'.glb')
        bpy.ops.export_scene.gltf(filepath=str(file),export_format='GLB',use_selection=True,export_extras=True,
            export_yup=True,export_animations=False,export_skins=False,export_cameras=False,export_lights=False,
            export_materials='EXPORT',export_image_format='AUTO')
        model_hash=hashlib.sha256(file.read_bytes()).hexdigest()
        row['modelSha256']=model_hash;row['referenceSha256']=ref_hash;row['blend']='source-assets/artifacts-v2/blend/'+row['id']+'.blend'
        records.append({'id':row['itemId'],'typeId':row['id'],'file':'/assets/models/items/artifacts-v2/'+file.name,
            'sha256':model_hash,'bytes':file.stat().st_size,'triangles':triangles,'reference':row['reference'],
            'referenceSha256':ref_hash,'geometryOrigin':'authored-from-scratch','legacyGeometryImported':False,
            'boundsBlender':{'min':low,'max':high},'materials':len(merged.data.materials),
            'sourceBlend':row['blend'],'generator':'tools/blender/build_artifact_models.py'})
        print('ORIGINAL_ARTIFACT_OK='+row['id']+' triangles='+str(triangles)+' bytes='+str(file.stat().st_size),flush=True)
    if selected:
        manifest_path=OUT/'manifest.json'
        previous=json.loads(manifest_path.read_text(encoding='utf-8')) if manifest_path.exists() else {'files':[]}
        records=[r for r in previous['files'] if r['typeId'] not in selected]+records
        records.sort(key=lambda r:next(i for i,x in enumerate(catalog['artifacts']) if x['id']==r['typeId']))
    version='2-'+hashlib.sha256(''.join(r['sha256'] for r in records).encode()).hexdigest()[:8]
    manifest={'schema':'realm.original-artifacts.v2','version':version,'license':'Project-authored geometry and textures; original imagegen concept references',
        'generator':'tools/blender/build_artifact_models.py','files':records}
    (OUT/'manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    catalog['modelCatalogVersion']=version
    catalog_path.write_text(json.dumps(catalog,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print('ORIGINAL_ARTIFACT_CATALOG='+version,flush=True)

if __name__=='__main__':main()
