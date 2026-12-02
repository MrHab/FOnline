"""Build a native-sized bovine Lantern candidate from saved Rodin geometry."""
import argparse
import hashlib
import json
import sys
from pathlib import Path
import bpy
import bmesh
import numpy as np
from mathutils import Matrix,Vector
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview
from build_unified_radscorpion_review import mesh_statistics


def bounds(obj):
    lo=Vector([min(v.co[i] for v in obj.data.vertices) for i in range(3)])
    hi=Vector([max(v.co[i] for v in obj.data.vertices) for i in range(3)])
    return lo,hi


def cyan_material(obj):
    audits=[];masks={}
    for index,mat in enumerate(obj.data.materials):
        nodes,links=mat.node_tree.nodes,mat.node_tree.links
        shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        image=shader.inputs['Base Color'].links[0].from_node.image
        w,h=image.size;before=np.empty(w*h*4,dtype=np.float32);image.pixels.foreach_get(before)
        rgba=before.reshape((h,w,4));r,g,b=rgba[:,:,0],rgba[:,:,1],rgba[:,:,2]
        mask=(g>.18)&(b>.15)&(g>r*1.25)&(b>r*1.25)
        fraction=float(np.mean(mask))
        if not .0001<fraction<.20:raise RuntimeError('Unexpected pod mask fraction: '+str(fraction))
        pixels=np.zeros_like(rgba);pixels[:,:,:3]=rgba[:,:,:3]*mask[:,:,None];pixels[:,:,3]=1
        emission=bpy.data.images.new('Lantern_cow_cyan_pod_emission',width=w,height=h,alpha=False)
        emission.pixels.foreach_set(pixels.ravel());emission.update();emission.pack()
        tex=nodes.new('ShaderNodeTexImage');tex.image=emission
        links.new(tex.outputs['Color'],shader.inputs['Emission Color']);shader.inputs['Emission Strength'].default_value=1.25
        for name in ('Metallic','Roughness'):
            for link in list(shader.inputs[name].links):links.remove(link)
        shader.inputs['Metallic'].default_value=0;shader.inputs['Roughness'].default_value=.86
        # Portable texture masks distinguish matte hide from the living pod
        # membranes without making the cow itself glossy or translucent.
        def scalar_map(name,values):
            target=bpy.data.images.new(name,width=w,height=h,alpha=False)
            target.colorspace_settings.name='Non-Color'
            rgba=np.stack((values,values,values,np.ones_like(values)),axis=-1).astype(np.float32)
            target.pixels.foreach_set(rgba.ravel());target.update();target.pack()
            node=nodes.new('ShaderNodeTexImage');node.image=target;return node
        roughness=scalar_map('Lantern_cow_hide_and_membrane_roughness',np.where(mask,.32,.86))
        links.new(roughness.outputs['Color'],shader.inputs['Roughness'])
        transmission=scalar_map('Lantern_cow_living_membrane_transmission',np.where(mask,.10,0))
        links.new(transmission.outputs['Color'],shader.inputs['Transmission Weight'])
        shader.inputs['IOR'].default_value=1.35
        for node in nodes:
            if node.type=='NORMAL_MAP':node.inputs['Strength'].default_value=.35
        after=np.empty_like(before);image.pixels.foreach_get(after)
        if not np.array_equal(before,after):raise RuntimeError('Original cow texture changed')
        audits.append({'albedo':image.name,'width':w,'height':h,'cyanTexelFraction':fraction,
                       'sourceAlbedoUnchanged':True,'emissionStrength':1.25,
                       'hideRoughness':.86,'podRoughness':.32,'podTransmission':.10})
        masks[index]=mask
    return audits,masks


def pod_anchors(obj,masks):
    """Record three light/rig landmarks from cyan surface samples, not guesses."""
    lo,hi=bounds(obj);uv=obj.data.uv_layers.active.data;points=[]
    for p in obj.data.polygons:
        mask=masks[p.material_index];h,w=mask.shape
        selected=False
        for li in p.loop_indices:
            u,v=uv[li].uv
            if mask[min(h-1,max(0,int(v*h))),min(w-1,max(0,int(u*w)))]:selected=True
        center=sum((obj.data.vertices[i].co for i in p.vertices),Vector())/len(p.vertices)
        if selected and center.z>hi.z*.55:points.append(tuple(center))
    if len(points)<30:raise RuntimeError('Insufficient actual cyan pod surface')
    xyz=np.array(points)
    centers=xyz[[np.argmin(xyz[:,0]),np.argmax(xyz[:,2]),np.argmax(xyz[:,0])]].copy()
    for iteration in range(32):
        labels=np.argmin(((xyz[:,None,:]-centers[None,:,:])**2).sum(axis=2),axis=1)
        if any(np.sum(labels==i)<5 for i in range(3)):raise RuntimeError('Three distinct pod regions not found')
        centers=np.array([xyz[labels==i].mean(axis=0) for i in range(3)])
    centers=centers[np.argsort(centers[:,0])]
    if min(np.linalg.norm(centers[i]-centers[j]) for i in range(3) for j in range(i))<hi.z*.08:
        raise RuntimeError('Pod landmarks are not separated')
    anchors=[]
    for name,position in zip(('Right','Center','Left'),centers):
        obj_anchor=bpy.data.objects.new('LanternPod.'+name,None);bpy.context.collection.objects.link(obj_anchor)
        obj_anchor.location=Vector(position);obj_anchor.empty_display_type='SPHERE';obj_anchor.empty_display_size=.025
        obj_anchor['role']='surface-derived landmark for future rig/light attachment; not a runtime light'
        anchors.append(obj_anchor)
    return anchors,{'method':'three spatial clusters of actual upper-head cyan surface samples; bulb count also visually reviewed',
                    'surfaceSamples':len(points),'positionsBlenderXYZ':{a.name:list(a.location) for a in anchors}}


def render_detail(directory,obj):
    scene=bpy.context.scene;camera=scene.camera;lo,hi=bounds(obj);center=(lo+hi)/2;extent=max(hi-lo)
    for name,direction in [('back',(0,4,1.5)),('head',(1,-4,1))]:
        target=Vector((0,lo.y+(hi.y-lo.y)*.18,hi.z*.74)) if name=='head' else center
        camera.data.ortho_scale=max((hi.x-lo.x)*1.35,hi.z*.70) if name=='head' else extent*1.37
        camera.location=target+Vector(direction).normalized()*extent*3
        camera.rotation_euler=(target-camera.location).to_track_quat('-Z','Y').to_euler()
        scene.render.filepath=str(directory/('lantern-cow-'+name+'.png'))
        bpy.ops.render.render(write_still=True)


def build(root,render=True):
    directory=root/'art/models/lantern-cow';source=directory/'source/lantern-cow-raw.glb'
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(source));bpy.context.view_layer.update()
    meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
    if not meshes:raise RuntimeError('Empty cow source')
    for obj in meshes:
        world=obj.matrix_world.copy();obj.parent=None;obj.data.transform(world);obj.matrix_world=Matrix.Identity(4)
    bpy.ops.object.select_all(action='DESELECT')
    for obj in meshes:obj.select_set(True)
    bpy.context.view_layer.objects.active=meshes[0]
    if len(meshes)>1:bpy.ops.object.join()
    obj=meshes[0];obj.name='Lantern_Cow_Surface'
    for other in list(bpy.context.scene.objects):
        if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
    lo,hi=bounds(obj);native_size=hi-lo;delta=Vector((-(lo.x+hi.x)/2,-(lo.y+hi.y)/2,-lo.z))
    for v in obj.data.vertices:v.co+=delta
    bm=bmesh.new();bm.from_mesh(obj.data);bmesh.ops.remove_doubles(bm,verts=list(bm.verts),dist=.000001)
    bm.to_mesh(obj.data);bm.free();obj.data.update();native=mesh_statistics(obj)
    if bpy.context.scene.world is None:bpy.context.scene.world=bpy.data.worlds.new('Lantern neutral world')
    for image in bpy.data.images:
        if image.size[0]:image.pack()
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'source/lantern-cow-clean.blend'))
    mod=obj.modifiers.new('Preserve bovine and pod detail','DECIMATE');mod.ratio=.60;mod.use_collapse_triangulate=True
    bpy.ops.object.modifier_apply(modifier=mod.name)
    if obj.data.validate():raise RuntimeError('Invalid candidate topology')
    for p in obj.data.polygons:p.use_smooth=True
    materials,masks=cyan_material(obj);anchors,anchor_report=pod_anchors(obj,masks)
    lo,hi=bounds(obj)
    if max(abs((hi-lo)[i]-native_size[i]) for i in range(3))>.005:raise RuntimeError('Native dimensions changed excessively')
    obj['asset_role']='bovine Lantern; exactly three organic cyan lantern pods; static review candidate'
    obj['native_size_preserved']=True
    bpy.ops.wm.save_as_mainfile(filepath=str(directory/'lantern-cow.blend'))
    bpy.ops.object.select_all(action='DESELECT')
    for entity in [obj]+anchors:entity.select_set(True)
    bpy.context.view_layer.objects.active=obj
    file=directory/'npc_lantern_cow.glb'
    bpy.ops.export_scene.gltf(filepath=str(file),export_format='GLB',use_selection=True,export_yup=True,
        export_animations=False,export_extras=True,export_copyright='Realm of Ashes bovine Lantern concept; Rodin Gen-2.5 High surface and textures; authored cyan emission and attachment landmarks.')
    report={'species':'lantern','file':file.name,'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'bytes':file.stat().st_size,
        'sourceSHA256':hashlib.sha256(source.read_bytes()).hexdigest(),'nativeTopology':native,'topology':mesh_statistics(obj),
        'nativeDimensionsBlenderXYZ':list(native_size),'dimensionsBlenderXYZ':list(hi-lo),'boundsBlenderXYZ':{'min':list(lo),'max':list(hi)},
        'nativeScale':[1,1,1],'materials':materials,'podAnchors':anchor_report,'rig':False,'animations':[],
        'status':'standalone static cow candidate; rig, animations, map icon and Unity publication pending'}
    (directory/'technical-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print('LANTERN_COW_ASSET '+json.dumps(report,ensure_ascii=False))
    if render:render_preview(directory,None,[obj],'lantern-cow');render_detail(directory,obj)


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True);parser.add_argument('--skip-render',action='store_true')
    args=parser.parse_args(sys.argv[sys.argv.index('--')+1:]);build(args.root,not args.skip_render)
