"""Bake spatially selective habitat materials; never grade presentation PNGs."""
import bpy

def detail(obj,species):
    scene=bpy.context.scene;scene.render.engine='CYCLES';scene.cycles.samples=1
    scene.render.bake.use_pass_direct=False;scene.render.bake.use_pass_indirect=False;scene.render.bake.use_pass_color=True;scene.render.bake.margin=8
    bpy.ops.object.select_all(action='DESELECT');obj.select_set(True);bpy.context.view_layer.objects.active=obj
    height=max(v.co.z for v in obj.data.vertices)
    audits=[]
    for mat in obj.data.materials:
        nodes,links=mat.node_tree.nodes,mat.node_tree.links;shader=next(n for n in nodes if n.type=='BSDF_PRINCIPLED')
        source=shader.inputs['Base Color'].links[0].from_socket
        geometry=nodes.new('ShaderNodeNewGeometry');xyz=nodes.new('ShaderNodeSeparateXYZ');links.new(geometry.outputs['Position'],xyz.inputs[0])
        region=nodes.new('ShaderNodeMapRange');links.new(xyz.outputs['Z'],region.inputs['Value'])
        region.inputs['From Min'].default_value=height*.13;region.inputs['From Max'].default_value=height*.47
        region.inputs['To Min'].default_value=0;region.inputs['To Max'].default_value=1;region.clamp=True
        palette=nodes.new('ShaderNodeMixRGB');links.new(region.outputs[0],palette.inputs[0])
        palettes={
            'gari':((.82,.78,.69,1),(.31,.35,.38,1)),
            'listener':((.74,.65,.54,1),(.67,.72,.78,1)),
            'dustling':((.77,.64,.40,1),(.89,.72,.47,1)),
            'rykhlyak':((.24,.20,.16,1),(.77,.69,.53,1)),
            'fold':((.66,.65,.60,1),(.79,.82,.83,1)),
            'lantern':((.68,.73,.56,1),(.56,.70,.50,1))}
        palette.inputs[1].default_value=palettes[species][0];palette.inputs[2].default_value=palettes[species][1]
        noise=nodes.new('ShaderNodeTexNoise');noise.inputs['Scale'].default_value=42/max(height,.25);noise.inputs['Detail'].default_value=4;noise.inputs['Roughness'].default_value=.72
        links.new(geometry.outputs['Position'],noise.inputs['Vector'])
        ramp=nodes.new('ShaderNodeValToRGB');ramp.color_ramp.elements[0].position=.22;ramp.color_ramp.elements[0].color=(.56,.53,.48,1)
        ramp.color_ramp.elements[1].position=.78;ramp.color_ramp.elements[1].color=(1.15,1.11,1.04,1);links.new(noise.outputs['Fac'],ramp.inputs[0])
        multiply=nodes.new('ShaderNodeMixRGB');multiply.blend_type='MULTIPLY';multiply.inputs[0].default_value=1
        links.new(source,multiply.inputs[1]);links.new(palette.outputs[0],multiply.inputs[2])
        micro=nodes.new('ShaderNodeMixRGB');micro.blend_type='MULTIPLY';micro.inputs[0].default_value=.8
        links.new(multiply.outputs[0],micro.inputs[1]);links.new(ramp.outputs[0],micro.inputs[2]);links.new(micro.outputs[0],shader.inputs['Base Color'])
        tissue=None;roof_mask=None
        if species=='fold':
            rgb=nodes.new('ShaderNodeSeparateColor');links.new(source,rgb.inputs['Color'])
            masks=[]
            for channel in ['Red','Blue']:
                diff=nodes.new('ShaderNodeMath');diff.operation='SUBTRACT';links.new(rgb.outputs[channel],diff.inputs[0]);links.new(rgb.outputs['Green'],diff.inputs[1])
                gate=nodes.new('ShaderNodeMath');gate.operation='GREATER_THAN';gate.inputs[1].default_value=.012;links.new(diff.outputs[0],gate.inputs[0]);masks.append(gate)
            tissue=nodes.new('ShaderNodeMath');tissue.operation='MULTIPLY';links.new(masks[0].outputs[0],tissue.inputs[0]);links.new(masks[1].outputs[0],tissue.inputs[1])
            inverse=nodes.new('ShaderNodeMath');inverse.operation='SUBTRACT';inverse.inputs[0].default_value=1;links.new(tissue.outputs[0],inverse.inputs[1])
            old=nodes.new('ShaderNodeTexNoise');old.inputs['Scale'].default_value=35/height;old.inputs['Detail'].default_value=3;links.new(geometry.outputs['Position'],old.inputs['Vector'])
            rust=nodes.new('ShaderNodeMapRange');rust.inputs['From Min'].default_value=.58;rust.inputs['From Max'].default_value=.73;rust.clamp=True;links.new(old.outputs['Fac'],rust.inputs['Value'])
            rust_mask=nodes.new('ShaderNodeMath');rust_mask.operation='MULTIPLY';links.new(rust.outputs[0],rust_mask.inputs[0]);links.new(inverse.outputs[0],rust_mask.inputs[1])
            normal_xyz=nodes.new('ShaderNodeSeparateXYZ');links.new(geometry.outputs['Normal'],normal_xyz.inputs[0])
            upright=nodes.new('ShaderNodeMath');upright.operation='ABSOLUTE';links.new(normal_xyz.outputs['Z'],upright.inputs[0])
            edge=nodes.new('ShaderNodeMapRange');edge.inputs['From Min'].default_value=.95;edge.inputs['From Max'].default_value=.25;edge.clamp=True;links.new(upright.outputs[0],edge.inputs['Value'])
            rust_side=nodes.new('ShaderNodeMath');rust_side.operation='MULTIPLY';links.new(edge.outputs[0],rust_side.inputs[0]);links.new(rust_mask.outputs[0],rust_side.inputs[1])
            weather=nodes.new('ShaderNodeMixRGB');links.new(rust_side.outputs[0],weather.inputs[0]);links.new(micro.outputs[0],weather.inputs[1]);weather.inputs[2].default_value=(.12,.045,.014,1)
            flesh=nodes.new('ShaderNodeMixRGB');flesh.inputs[0].default_value=.46;links.new(micro.outputs[0],flesh.inputs[1]);flesh.inputs[2].default_value=(.21,.16,.13,1)
            final=nodes.new('ShaderNodeMixRGB');links.new(tissue.outputs[0],final.inputs[0]);links.new(weather.outputs[0],final.inputs[1]);links.new(flesh.outputs[0],final.inputs[2]);links.new(final.outputs[0],shader.inputs['Base Color'])
            upper=nodes.new('ShaderNodeMapRange');upper.inputs['From Min'].default_value=height*.78;upper.inputs['From Max'].default_value=height*.90;upper.clamp=True;links.new(xyz.outputs['Z'],upper.inputs['Value'])
            horizontal=nodes.new('ShaderNodeMapRange');horizontal.inputs['From Min'].default_value=.45;horizontal.inputs['From Max'].default_value=.80;horizontal.clamp=True;links.new(upright.outputs[0],horizontal.inputs['Value'])
            roof_mask=nodes.new('ShaderNodeMath');roof_mask.operation='MULTIPLY';links.new(upper.outputs[0],roof_mask.inputs[0]);links.new(horizontal.outputs[0],roof_mask.inputs[1])
            metal=nodes.new('ShaderNodeMixRGB');metal.blend_type='MULTIPLY';metal.inputs[0].default_value=1;links.new(micro.outputs[0],metal.inputs[1]);metal.inputs[2].default_value=(.36,.42,.48,1)
            foam=nodes.new('ShaderNodeMixRGB');foam.blend_type='MULTIPLY';foam.inputs[0].default_value=1;links.new(micro.outputs[0],foam.inputs[1]);foam.inputs[2].default_value=(.73,.56,.31,1)
            layer=nodes.new('ShaderNodeMixRGB');links.new(horizontal.outputs[0],layer.inputs[0]);links.new(foam.outputs[0],layer.inputs[1]);links.new(metal.outputs[0],layer.inputs[2])
            cap=nodes.new('ShaderNodeMixRGB');links.new(upper.outputs[0],cap.inputs[0]);links.new(final.outputs[0],cap.inputs[1]);links.new(layer.outputs[0],cap.inputs[2]);links.new(cap.outputs[0],shader.inputs['Base Color'])
        fine=nodes.new('ShaderNodeTexNoise');fine.inputs['Scale'].default_value=350/max(height,.25);fine.inputs['Detail'].default_value=3
        links.new(geometry.outputs['Position'],fine.inputs['Vector'])
        bump=nodes.new('ShaderNodeBump');bump.inputs['Distance'].default_value=height*.0016;bump.inputs['Strength'].default_value=.42
        links.new(fine.outputs['Fac'],bump.inputs['Height'])
        if shader.inputs['Normal'].links:links.new(shader.inputs['Normal'].links[0].from_socket,bump.inputs['Normal'])
        links.new(bump.outputs['Normal'],shader.inputs['Normal'])
        color=bpy.data.images.new(species+'_habitat_albedo',width=2048,height=2048,alpha=False)
        target=nodes.new('ShaderNodeTexImage');target.image=color;nodes.active=target;bpy.ops.object.bake(type='DIFFUSE');color.pack()
        normal=bpy.data.images.new(species+'_habitat_normal',width=2048,height=2048,alpha=False);normal.colorspace_settings.name='Non-Color'
        normal_tex=nodes.new('ShaderNodeTexImage');normal_tex.image=normal;nodes.active=normal_tex;scene.render.bake.normal_space='TANGENT';bpy.ops.object.bake(type='NORMAL');normal.pack()
        normal_map=nodes.new('ShaderNodeNormalMap');links.new(normal_tex.outputs['Color'],normal_map.inputs['Color']);links.new(normal_map.outputs['Normal'],shader.inputs['Normal'])
        links.new(target.outputs['Color'],shader.inputs['Base Color'])
        # Wet mud is confined to low ground; other regions stay matte.
        roughness=nodes.new('ShaderNodeMapRange');links.new(region.outputs[0],roughness.inputs['Value'])
        roughness.inputs['To Min'].default_value=.43 if species=='rykhlyak' else .79
        roughness.inputs['To Max'].default_value=.92;links.new(roughness.outputs[0],shader.inputs['Roughness'])
        rough_output=roughness.outputs[0]
        if tissue:
            r=nodes.new('ShaderNodeMapRange');links.new(tissue.outputs[0],r.inputs['Value']);r.inputs['To Min'].default_value=.68;r.inputs['To Max'].default_value=.91
            rough_output=r.outputs[0];links.new(rough_output,shader.inputs['Roughness'])
        if roof_mask:
            r=nodes.new('ShaderNodeMixRGB');links.new(roof_mask.outputs[0],r.inputs[0]);links.new(rough_output,r.inputs[1]);r.inputs[2].default_value=(.50,.50,.50,1);rough_output=r.outputs[0];links.new(rough_output,shader.inputs['Roughness'])
        output=next(n for n in nodes if n.type=='OUTPUT_MATERIAL');emit=nodes.new('ShaderNodeEmission');links.new(rough_output,emit.inputs['Color']);links.new(emit.outputs[0],output.inputs['Surface'])
        rough=bpy.data.images.new(species+'_habitat_roughness',width=2048,height=2048,alpha=False);rough.colorspace_settings.name='Non-Color'
        rough_tex=nodes.new('ShaderNodeTexImage');rough_tex.image=rough;nodes.active=rough_tex;bpy.ops.object.bake(type='EMIT');rough.pack()
        links.new(shader.outputs[0],output.inputs['Surface']);links.new(rough_tex.outputs['Color'],shader.inputs['Roughness'])
        audits.append({'method':'spatially masked native albedo with baked fine surface and roughness','heightRegion':[height*.13,height*.47],
            'palette':palettes[species],'albedo':color.name,'normal':normal.name,'roughness':rough.name,'size':2048,'sourceAtlasPreserved':True})
    return audits
