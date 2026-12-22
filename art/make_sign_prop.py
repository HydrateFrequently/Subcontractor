"""Build the protest sign prop in Blender, headless, for the game's asset importer.

Run after art/make_signs.py (which draws the textures):
    flatpak run --user org.blender.Blender -b --python "$PWD/art/make_sign_prop.py"

A picket sign: a wooden pole 1.2 m long, 3 cm square, and a cardboard board 0.6 x 0.45 m, 1 cm thick, nailed to the top of the pole.
The front of the board shows the slogan (top half of the texture), the back and edges plain cardboard, the pole wood (bottom quarter).
One asset per slogan and colour: art/ProtestSign/ProtestSignNNv/ProtestSignNNv.fbx next to its textures, the layout of the game's example assets.
The origin is where a hand holds the pole (0.35 m above its lower end), so that it can be attached like the game's Umbrella01.
Still open until the in-game probe shows how Umbrella01 is rigged: the bone it hangs on and its axes. See TODO.md.
Also renders art/ProtestSign_preview.png: the boards only (the poles hang below the frame), 6 across.
"""
import math
import os

import bpy
import bmesh

HERE = os.path.dirname(os.path.abspath(__file__))
POLE_LEN, POLE_W = 1.2, 0.03
BOARD_W, BOARD_H, BOARD_T = 0.6, 0.45, 0.01
GRIP = 0.35  # from the lower end of the pole

# UV rows of the 512 x 512 texture (v grows upwards in Blender: the top of the image is v = 1)
FACE = (0.0, 0.5, 1.0, 1.0)      # u0, v0, u1, v1: the slogan
CARD = (0.0, 0.25, 1.0, 0.5)     # plain cardboard
WOOD = (0.0, 0.0, 1.0, 0.25)     # the pole


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def box(bm, uvl, x0, x1, y0, y1, z0, z1, uv_for_face):
    """A box from bmesh verts; uv_for_face(normal) gives the (u0, v0, u1, v1) rectangle for that side."""
    v = [bm.verts.new((x, y, z)) for x in (x0, x1) for y in (y0, y1) for z in (z0, z1)]
    idx = lambda i, j, k: v[i * 4 + j * 2 + k]
    quads = [  # outward normals
        ((0, 0, 0), (0, 0, 1), (0, 1, 1), (0, 1, 0)),  # -x
        ((1, 0, 0), (1, 1, 0), (1, 1, 1), (1, 0, 1)),  # +x
        ((0, 0, 0), (1, 0, 0), (1, 0, 1), (0, 0, 1)),  # -y (front)
        ((0, 1, 0), (0, 1, 1), (1, 1, 1), (1, 1, 0)),  # +y (back)
        ((0, 0, 0), (0, 1, 0), (1, 1, 0), (1, 0, 0)),  # -z
        ((0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1)),  # +z
    ]
    for q in quads:
        f = bm.faces.new([idx(*c) for c in q])
        f.normal_update()
        u0, v0, u1, v1 = uv_for_face(f.normal)
        # map the face's own two widest axes to u and v
        pts = [l.vert.co for l in f.loops]
        n = f.normal
        axes = [a for a in range(3) if abs(n[a]) < 0.5]
        ua, va = axes if axes[0] != 2 else (axes[1], axes[0])
        if 2 in axes:
            ua, va = [a for a in axes if a != 2][0], 2  # vertical faces: v along z
        lo = [min(p[a] for p in pts) for a in range(3)]
        hi = [max(p[a] for p in pts) for a in range(3)]
        for l in f.loops:
            p = l.vert.co
            fu = (p[ua] - lo[ua]) / max(hi[ua] - lo[ua], 1e-9)
            fv = (p[va] - lo[va]) / max(hi[va] - lo[va], 1e-9)
            if n[1] > 0.5:
                fu = 1 - fu  # the back reads the right way round from behind
            l[uvl].uv = (u0 + fu * (u1 - u0), v0 + fv * (v1 - v0))


def sign(name):
    mesh = bpy.data.meshes.new(name)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    z_pole0 = -GRIP
    z_pole1 = POLE_LEN - GRIP
    h = POLE_W / 2
    box(bm, uvl, -h, h, -h, h, z_pole0, z_pole1, lambda n: WOOD)
    # the board, in front of the pole (-y is the front), its top 5 cm below the pole's top
    zb1 = z_pole1 - 0.05
    zb0 = zb1 - BOARD_H
    yb1 = -h
    yb0 = yb1 - BOARD_T
    box(bm, uvl, -BOARD_W / 2, BOARD_W / 2, yb0, yb1, zb0, zb1, lambda n: FACE if n[1] < -0.5 else CARD)
    bm.to_mesh(mesh)
    bm.free()
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
    path = os.path.join(HERE, "ProtestSign", name, name + "_BaseColor.png")
    tex.image = bpy.data.images.load(path)
    bsdf = mat.node_tree.nodes["Principled BSDF"]
    mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.85
    mesh.materials.append(mat)
    return obj


def export(obj, path):
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, apply_scale_options="FBX_SCALE_ALL",
                             axis_forward="-Z", axis_up="Y", mesh_smooth_type="FACE", add_leaf_bones=False,
                             path_mode="STRIP", bake_space_transform=True)


def preview(objs):
    for i, o in enumerate(objs):
        o.location = ((i % 6) * 0.72 - 1.8, (i % 2) * 0.01, -(i // 6) * 0.62)  # 6 across: the 3 colours of one slogan, then the next
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    bpy.context.collection.objects.link(cam)
    cam.location = (0, -6, -0.66)
    cam.rotation_euler = (math.radians(90), 0, 0)
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 4.45
    bpy.context.scene.camera = cam
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.rotation_euler = (math.radians(35), 0, math.radians(-15))
    sun.data.energy = 4
    bpy.context.collection.objects.link(sun)
    world = bpy.data.worlds.new("w")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.62, 0.7, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.6
    bpy.context.scene.world = world
    s = bpy.context.scene
    s.render.engine = "CYCLES"
    s.cycles.device = "CPU"
    s.cycles.samples = 16
    s.view_settings.view_transform = "Standard"  # the texture colours as drawn
    s.render.resolution_x, s.render.resolution_y = 1600, 1180
    s.render.filepath = os.path.join(HERE, "ProtestSign_preview.png")
    bpy.ops.render.render(write_still=True)


clear()
names = sorted(n for n in os.listdir(os.path.join(HERE, "ProtestSign")) if n.startswith("ProtestSign"))
objs = []
for n in names:
    o = sign(n)
    export(o, os.path.join(HERE, "ProtestSign", n, n + ".fbx"))
    objs.append(o)
    print("exported", n)
preview(objs)
print("preview", os.path.join(HERE, "ProtestSign_preview.png"))
