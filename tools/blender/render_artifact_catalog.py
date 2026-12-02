"""Render reference views from shipped GLBs without changing authored transforms.
Run: blender --background --factory-startup --python-exit-code 1 --python tools/blender/render_artifact_catalog.py [-- --ids spring,vein]
Then: node tools/build-artifact-presentation.js
"""
import argparse
import hashlib
import json
import math
from pathlib import Path
import sys
import bpy
from mathutils import Vector

ROOT = Path(__file__).resolve().parents[2]

def aim(obj, target):
    obj.rotation_euler = (target - obj.location).to_track_quat('-Z', 'Y').to_euler()

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--ids', default='')
    args = parser.parse_args(sys.argv[sys.argv.index('--')+1:] if '--' in sys.argv else [])
    selected = set(args.ids.split(',')) if args.ids else None
    catalog = json.loads((ROOT/'data/artifact-presentation.json').read_text(encoding='utf-8'))
    for row in catalog['artifacts']:
        if selected and row['id'] not in selected:
            continue
        file = ROOT / row['model']
        if hashlib.sha256(file.read_bytes()).hexdigest() != row['modelSha256']:
            raise RuntimeError(row['id'] + ': model changed; review the presentation manifest first')
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.gltf(filepath=str(file))
        meshes = [obj for obj in bpy.context.scene.objects if obj.type == 'MESH']
        if not meshes:
            raise RuntimeError(row['id'] + ': empty GLB')
        transforms = {obj.name: obj.matrix_world.copy() for obj in meshes}
        if row.get('blend'):
            blend = ROOT / row['blend']; blend.parent.mkdir(parents=True, exist_ok=True)
            bpy.context.preferences.filepaths.save_version = 0
            bpy.ops.wm.save_as_mainfile(filepath=str(blend), compress=True)
        points = [obj.matrix_world @ Vector(p) for obj in meshes for p in obj.bound_box]
        low = Vector([min(p[a] for p in points) for a in range(3)])
        high = Vector([max(p[a] for p in points) for a in range(3)])
        center = (low+high)*.5
        extent = max(high-low)
        scene = bpy.context.scene
        scene.render.engine = 'BLENDER_EEVEE_NEXT'
        scene.render.resolution_x = scene.render.resolution_y = 512
        scene.render.resolution_percentage = 100
        scene.render.film_transparent = True
        scene.render.image_settings.file_format = 'PNG'
        scene.render.image_settings.color_mode = 'RGBA'
        scene.world = bpy.data.worlds.new("Artifact studio")
        scene.world.color = (.19,.21,.24)
        scene.view_settings.view_transform = 'AgX'
        scene.view_settings.look = 'AgX - Medium High Contrast'
        scene.view_settings.exposure = .3
        for name, offset, power, color in [
            ('Key',(-1,-1.8,2.5),120,(1,.89,.74)),
            ('Fill',(1.5,-.6,.7),70,(.61,.78,1)),
            ('Rim',(.2,1.8,1.3),140,(.72,.91,1))]:
            bpy.ops.object.light_add(type='AREA', location=center+Vector(offset)*.65)
            light = bpy.context.object
            light.name=name;light.data.energy=power;light.data.shape='DISK';light.data.size=1.2;light.data.color=color
            aim(light,center)
        bpy.ops.object.camera_add(location=center+Vector((0,-2,0)))
        camera=bpy.context.object;camera.data.type='ORTHO';scene.camera=camera
        # Identical orthographic scale for every view of an artifact. The GLB is never resized.
        camera.data.ortho_scale=extent*1.45
        output=(ROOT/row['reference']).parent;output.mkdir(parents=True,exist_ok=True)
        for name, direction in [('front',(0,-1,0)),('side',(1,0,0)),('back',(0,1,0)),('hero',(.65,-1,.6))]:
            camera.location=center+Vector(direction).normalized()*2
            aim(camera,center)
            scene.render.filepath=str(output/(name+'.png'))
            bpy.ops.render.render(write_still=True)
        for obj in meshes:
            if obj.matrix_world != transforms[obj.name]:
                raise RuntimeError(row['id']+': renderer changed model transform')
        (output/'render.json').write_text(json.dumps({'itemId':row['itemId'],'modelSha256':row['modelSha256'],
            'nativeBoundsBlender':{'min':list(low),'max':list(high)},'orthographicScaleMeters':camera.data.ortho_scale,
            'views':['front','side','back','hero'],'renderer':'Blender '+bpy.app.version_string,
            'authoredTransformsUnchanged':True},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
        print('ARTIFACT_RENDER_OK='+row['id'],flush=True)

if __name__=='__main__':main()
