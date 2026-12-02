"""Pack the immutable Rodin surface, preserving native size and PBR images."""
import argparse
import json
import sys
from pathlib import Path
import bpy
from mathutils import Matrix,Vector
sys.path.insert(0,str(Path(__file__).resolve().parent))
from build_kromka_creatures import render_preview

parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True)
parser.add_argument('--yaw',type=float,default=0);parser.add_argument('--render',action='store_true')
args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
directory=args.root/'art/models/fold-reference'
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=str(directory/'source/fold-rodin-raw.glb'))
meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
bpy.context.view_layer.update()
for obj in meshes:
    world=obj.matrix_world.copy();obj.parent=None;obj.data.transform(world);obj.matrix_world=Matrix.Identity(4)
    import math
    obj.data.transform(Matrix.Rotation(math.radians(args.yaw),4,'Z'))
points=[v.co for o in meshes for v in o.data.vertices]
lo=Vector([min(p[i] for p in points) for i in range(3)])
hi=Vector([max(p[i] for p in points) for i in range(3)])
delta=Vector((-(lo.x+hi.x)/2,-(lo.y+hi.y)/2,-lo.z))
for obj in meshes:
    for v in obj.data.vertices:v.co+=delta
    obj.data.update()
bpy.ops.object.select_all(action='DESELECT')
for obj in meshes:obj.select_set(True)
bpy.context.view_layer.objects.active=meshes[0];bpy.ops.object.join();obj=meshes[0]
obj.name='Fold_Reference_Base'
for other in list(bpy.context.scene.objects):
    if other!=obj:bpy.data.objects.remove(other,do_unlink=True)
for image in bpy.data.images:
    if image.size[0]:image.pack()
if bpy.context.scene.world is None:bpy.context.scene.world=bpy.data.worlds.new('Fold neutral world')
obj['source_generation_id']='942d98ed-64b7-4b93-b73f-a77419ff9918'
obj['native_size_preserved']=True
bpy.context.preferences.filepaths.save_version=0
bpy.ops.wm.save_as_mainfile(filepath=str(directory/'source/fold-reference-clean.blend'))
print('FOLD_NATIVE_DIMENSIONS '+json.dumps(list(hi-lo)))
if args.render:render_preview(directory,None,[obj],'rodin-base')
