"""Reproducible, UV-baked soot treatment for the new burned shelter."""
import bpy


def soot(obj, height):
    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 8
    scene.render.bake.margin = 12
    audit = []
    for material in obj.data.materials:
        nodes, links = material.node_tree.nodes, material.node_tree.links
        shader = next(node for node in nodes if node.type == 'BSDF_PRINCIPLED')
        output = next(node for node in nodes if node.type == 'OUTPUT_MATERIAL')
        original = shader.inputs['Base Color'].links[0].from_socket

        def math(operation, a, b=None):
            node = nodes.new('ShaderNodeMath')
            node.operation = operation
            if isinstance(a, (float, int)):
                node.inputs[0].default_value = a
            else:
                links.new(a, node.inputs[0])
            if b is not None:
                if isinstance(b, (float, int)):
                    node.inputs[1].default_value = b
                else:
                    links.new(b, node.inputs[1])
            return node.outputs[0]

        def range_node(value, low, high):
            node = nodes.new('ShaderNodeMapRange')
            node.clamp = True
            node.inputs['From Min'].default_value = low
            node.inputs['From Max'].default_value = high
            links.new(value, node.inputs['Value'])
            return node.outputs[0]

        geometry = nodes.new('ShaderNodeNewGeometry')
        xyz = nodes.new('ShaderNodeSeparateXYZ')
        links.new(geometry.outputs['Position'], xyz.inputs[0])
        normal = nodes.new('ShaderNodeSeparateXYZ')
        links.new(geometry.outputs['Normal'], normal.inputs[0])
        channels = nodes.new('ShaderNodeSeparateColor')
        links.new(original, channels.inputs[0])
        warm = range_node(math('SUBTRACT', channels.outputs['Red'], math('MULTIPLY', channels.outputs['Green'], 1.2)), .008, .05)
        upper = range_node(xyz.outputs['Z'], height * .38, height * .53)
        roof = math('MULTIPLY', math('MULTIPLY', warm, upper),
                    range_node(math('ABSOLUTE', normal.outputs['Z']), .35, .75))
        roof = math('MULTIPLY', roof, .92)
        gray = nodes.new('ShaderNodeRGBToBW')
        links.new(original, gray.inputs[0])
        iron = nodes.new('ShaderNodeMixRGB')
        iron.blend_type = 'MULTIPLY'
        iron.inputs[0].default_value = 1
        links.new(gray.outputs[0], iron.inputs[1])
        iron.inputs[2].default_value = (.55, .60, .63, 1)
        metal = nodes.new('ShaderNodeMixRGB')
        links.new(roof, metal.inputs[0])
        links.new(original, metal.inputs[1])
        links.new(iron.outputs[0], metal.inputs[2])

        noise = nodes.new('ShaderNodeTexNoise')
        noise.inputs['Scale'].default_value = 10 / max(height, .25)
        noise.inputs['Detail'].default_value = 3
        noise.inputs['Roughness'].default_value = .7
        links.new(geometry.outputs['Position'], noise.inputs['Vector'])
        patches = range_node(noise.outputs['Fac'], .35, .65)
        above_grade = range_node(xyz.outputs['Z'], height * .07, height * .30)
        scorch_mask = math('MULTIPLY', math('MULTIPLY', patches, above_grade), .78)
        charred = nodes.new('ShaderNodeMixRGB')
        charred.blend_type = 'MULTIPLY'
        charred.inputs[0].default_value = 1
        links.new(metal.outputs[0], charred.inputs[1])
        charred.inputs[2].default_value = (.10, .095, .085, 1)
        final = nodes.new('ShaderNodeMixRGB')
        links.new(scorch_mask, final.inputs[0])
        links.new(metal.outputs[0], final.inputs[1])
        links.new(charred.outputs[0], final.inputs[2])
        emission = nodes.new('ShaderNodeEmission')
        links.new(final.outputs[0], emission.inputs['Color'])
        links.new(emission.outputs[0], output.inputs['Surface'])
        image = bpy.data.images.new('BurnedShelter_ScorchedAlbedo', width=2048, height=2048, alpha=False)
        target = nodes.new('ShaderNodeTexImage')
        target.image = image
        nodes.active = target
        bpy.ops.object.bake(type='EMIT')
        image.pack()
        links.new(shader.outputs['BSDF'], output.inputs['Surface'])
        links.new(target.outputs['Color'], shader.inputs['Base Color'])
        nodes.remove(emission)
        audit.append({'material': material.name, 'albedo': image.name,
            'method': 'Baked spatial soot patches and desaturated rusty iron; retain unburned plaster and source normal/roughness maps',
            'resolution': [2048, 2048]})
    return audit
