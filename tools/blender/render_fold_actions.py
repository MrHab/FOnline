"""Render actual deformed poses from the saved Fold candidate for review."""
import argparse
import sys
from pathlib import Path
import bpy
from mathutils import Vector

parser=argparse.ArgumentParser();parser.add_argument('--root',type=Path,required=True)
args=parser.parse_args(sys.argv[sys.argv.index('--')+1:])
directory=args.root/'art/models/fold-reference'
bpy.ops.wm.open_mainfile(filepath=str(directory/'fold-reference.blend'))
rig=bpy.data.objects['Fold_Reference_Rig'];obj=bpy.data.objects['Fold_Reference_Surface']
scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=16
scene.cycles.use_denoising=True
scene.render.resolution_x=800;scene.render.resolution_y=800;scene.render.resolution_percentage=100
scene.render.image_settings.file_format='PNG'
bpy.ops.mesh.primitive_plane_add(size=200,location=(0,0,-.015))
floor=bpy.context.object;floor.name='PreviewOnly_floor'
mat=bpy.data.materials.new('PreviewOnly_floor');mat.diffuse_color=(.17,.18,.19,1);floor.data.materials.append(mat)
for location,energy,size in (((-3,-4,6),400,4),((4,-1,4),180,3),((0,4,5),400,3)):
    bpy.ops.object.light_add(type='AREA',location=location)
    light=bpy.context.object;light.data.energy=energy;light.data.shape='DISK';light.data.size=size
    light.rotation_euler=(Vector((0,0,.7))-light.location).to_track_quat('-Z','Y').to_euler()
bpy.ops.object.camera_add();camera=bpy.context.object;camera.data.type='ORTHO';scene.camera=camera
for action,frame in [('walk',12),('attack',17),('death',42)]:
    rig.animation_data.action=bpy.data.actions[action];scene.frame_set(frame);bpy.context.view_layer.update()
    evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());mesh=evaluated.to_mesh()
    points=[evaluated.matrix_world@v.co for v in mesh.vertices]
    lo=Vector([min(p[i] for p in points) for i in range(3)])
    hi=Vector([max(p[i] for p in points) for i in range(3)]);evaluated.to_mesh_clear()
    center=(lo+hi)/2;extent=max(hi-lo)
    camera.data.ortho_scale=extent*1.37
    camera.location=center+Vector((3,-4,2.1)).normalized()*extent*3
    camera.rotation_euler=(center-camera.location).to_track_quat('-Z','Y').to_euler()
    scene.render.filepath=str(directory/('pose-'+action+'.png'))
    bpy.ops.render.render(write_still=True)
