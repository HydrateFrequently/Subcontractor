"""Preview renders for the owner, in Blender, headless:
    flatpak run --user org.blender.Blender -b --python "$PWD/art/render_previews.py"

Writes art/previews/:
- sign_closeup.png: one picket sign at an angle: corrugated cardboard board with thickness, a slight warp and soft corners,
  a square wooden pole with grain, staples and tape where they meet.
- sign_held.png: a simple human-sized figure (1.75 m) holding one.
- picket_line.png: a row of them with different slogans, seen from above at the angle a player looks at a city.
- office_signage.png: a stand-in office block with the Subcontracting Office roof boards and the round sign over the door.
The sizes are the game's: board 0.6 x 0.45 m, 1 cm thick, pole 1.2 m. Textures: art/ProtestSign (make_signs.py) and
art/OfficeSigns (make_office_signs.py). This is a look at the design, not the game's own renderer.
"""
import math
import os
import random

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "previews")
SIGNS = os.path.join(HERE, "ProtestSign")
random.seed(7)


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    s = bpy.context.scene
    s.render.engine = "CYCLES"
    s.cycles.device = "CPU"
    s.cycles.samples = 96
    s.cycles.use_denoising = True
    s.render.resolution_x, s.render.resolution_y = 1600, 1000
    s.view_settings.view_transform = "AgX"
    w = bpy.data.worlds.new("sky")
    s.world = w
    w.use_nodes = True
    bg = w.node_tree.nodes["Background"]
    bg.inputs[0].default_value = (0.62, 0.72, 0.85, 1)
    bg.inputs[1].default_value = 0.6
    return s


def mat(name, color=(0.5, 0.5, 0.5), rough=0.8, image=None, normal=None, bump=None, uv_rows=None):
    """A principled material; image textures sampled from the object's UVs. bump: ('wave'|'noise', scale, strength)."""
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    p = nt.nodes["Principled BSDF"]
    p.inputs["Roughness"].default_value = rough
    p.inputs["Base Color"].default_value = (*color, 1)
    if image:
        t = nt.nodes.new("ShaderNodeTexImage")
        t.image = bpy.data.images.load(image, check_existing=True)
        nt.links.new(t.outputs["Color"], p.inputs["Base Color"])
    if normal:
        t = nt.nodes.new("ShaderNodeTexImage")
        t.image = bpy.data.images.load(normal, check_existing=True)
        t.image.colorspace_settings.name = "Non-Color"
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nt.links.new(t.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], p.inputs["Normal"])
    if bump:
        kind, scale, strength = bump
        tc = nt.nodes.new("ShaderNodeTexCoord")
        if kind == "wave":  # corrugation, or the grain of wood
            tx = nt.nodes.new("ShaderNodeTexWave")
            tx.inputs["Scale"].default_value = scale
            tx.inputs["Distortion"].default_value = 2.0 if strength < 0.5 else 0.0
            nt.links.new(tc.outputs["Object"], tx.inputs["Vector"])
            if strength < 0.5:  # grain: also darker streaks in the colour
                mix = nt.nodes.new("ShaderNodeMix")
                mix.data_type = "RGBA"
                mix.inputs[6].default_value = (*color, 1)
                mix.inputs[7].default_value = (color[0] * 0.6, color[1] * 0.55, color[2] * 0.5, 1)
                nt.links.new(tx.outputs["Fac"], mix.inputs[0])
                nt.links.new(mix.outputs[2], p.inputs["Base Color"])
        else:
            tx = nt.nodes.new("ShaderNodeTexNoise")
            tx.inputs["Scale"].default_value = scale
            nt.links.new(tc.outputs["Object"], tx.inputs["Vector"])
        b = nt.nodes.new("ShaderNodeBump")
        b.inputs["Strength"].default_value = abs(strength)
        nt.links.new(tx.outputs["Fac"], b.inputs["Height"])
        nt.links.new(b.outputs["Normal"], p.inputs["Normal"])
    return m


def board(slogan):
    """The board as the game would get it: a thin box, 0.6 x 0.45 x 0.01 m, with one vertical edge loop in the middle so that
    it can bend a little. 20 triangles. Everything else (corrugated edges, wear, the slogan) is in the textures."""
    import bmesh
    bm = bmesh.new()
    xs, zs, ys = (-0.3, 0.0, 0.3), (-0.225, 0.225), (-0.005, 0.005)
    bend = math.radians(random.uniform(3, 7))
    V = {}
    for xi, x in enumerate(xs):
        for zi, z in enumerate(zs):
            for yi, y in enumerate(ys):
                V[xi, zi, yi] = bm.verts.new((x, y + (0.012 * math.sin(bend * 10) if xi == 1 else 0.0), z))
    uvl = bm.loops.layers.uv.new()
    front_m, back_m, edge_m = 0, 1, 2

    def quad(vs, m, uvs):
        f = bm.faces.new(vs)
        f.material_index = m
        for l, uv in zip(f.loops, uvs):
            l[uvl].uv = uv

    for xi in range(2):  # front (y-) and back (y+), two quads each
        u0, u1 = xi * 0.5, xi * 0.5 + 0.5
        quad([V[xi, 0, 0], V[xi + 1, 0, 0], V[xi + 1, 1, 0], V[xi, 1, 0]], front_m, [(u0, 0.5), (u1, 0.5), (u1, 1.0), (u0, 1.0)])
        quad([V[xi, 0, 1], V[xi, 1, 1], V[xi + 1, 1, 1], V[xi + 1, 0, 1]], back_m, [(u1, 0.25), (u1, 0.5), (u0, 0.5), (u0, 0.25)])
        quad([V[xi, 1, 0], V[xi + 1, 1, 0], V[xi + 1, 1, 1], V[xi, 1, 1]], edge_m, [(u0, 0.25), (u1, 0.25), (u1, 0.27), (u0, 0.27)])
        quad([V[xi, 0, 0], V[xi, 0, 1], V[xi + 1, 0, 1], V[xi + 1, 0, 0]], edge_m, [(u0, 0.25), (u0, 0.27), (u1, 0.27), (u1, 0.25)])
    for xi in (0, 2):  # the two short ends
        quad([V[xi, 0, 0], V[xi, 1, 0], V[xi, 1, 1], V[xi, 0, 1]] if xi == 0 else [V[xi, 0, 0], V[xi, 0, 1], V[xi, 1, 1], V[xi, 1, 0]],
             edge_m, [(0, 0.25), (0.02, 0.25), (0.02, 0.27), (0, 0.27)])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("Board")
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new("Board", me)
    bpy.context.collection.objects.link(o)
    folder = os.path.join(SIGNS, slogan)
    me.materials.append(mat("Slogan " + slogan, image=os.path.join(folder, slogan + "_BaseColor.png"),
                            normal=os.path.join(folder, slogan + "_Normal.png"), rough=0.85))
    for part in ("back", "edge"):  # the same texture: back of the board and its edges are drawn in it (make_signs.py)
        me.materials.append(mat(part + " " + slogan, image=os.path.join(folder, slogan + "_BaseColor.png"),
                                normal=os.path.join(folder, slogan + "_Normal.png"), rough=0.9))
    me["texture"] = folder
    return o


def pole(folder):
    """A six-sided pole, 1.2 m, 3 cm across, open at the ends (no one sees them): 12 triangles.
    Its UVs lie in the wood rows of the sign's texture (v 0..0.25), with the grain along the pole."""
    bpy.ops.mesh.primitive_cylinder_add(vertices=6, radius=0.017, depth=1.2, end_fill_type="NOTHING")
    o = bpy.context.object
    o.name = "Pole"
    uv = o.data.uv_layers.active.data
    for poly in o.data.polygons:
        for li in poly.loop_indices:
            v = o.data.vertices[o.data.loops[li].vertex_index].co
            ang = (math.atan2(v.y, v.x) / (2 * math.pi)) % 1.0
            uv[li].uv = (ang if ang > 1e-4 or poly.center.x < 0 else 1.0, 0.25 * (v.z / 1.2 + 0.5))
    name = os.path.basename(folder)
    o.data.materials.append(mat("Wood " + name, image=os.path.join(folder, name + "_BaseColor.png"),
                                normal=os.path.join(folder, name + "_Normal.png"), rough=0.7))
    return o


def tris(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


TRIS = {}


def sign(slogan, at=(0, 0, 0), turn=0.0, tilt=0.0):
    """A whole sign; `at` is the lower end of the pole."""
    root = bpy.data.objects.new("Sign " + slogan, None)
    bpy.context.collection.objects.link(root)
    p = pole(os.path.join(SIGNS, slogan))
    p.location = (0, 0.022, 0.6)  # behind the board
    b = board(slogan)
    b.location = (0, 0.0, 1.2 - 0.225 + 0.04)
    TRIS["board"], TRIS["pole"] = tris(b), tris(p)
    for o in (p, b):
        o.parent = root
    root.location = at
    root.rotation_euler = (tilt, 0, turn)
    return root


def figure(at, turn=0.0, shirt=(0.3, 0.35, 0.5)):
    """A plain mannequin, 1.75 m: legs, body, head, and one arm up to the pole at hand height."""
    root = bpy.data.objects.new("Figure", None)
    bpy.context.collection.objects.link(root)
    skin = mat("Skin", color=(0.78, 0.6, 0.48), rough=0.6)
    cloth = mat("Shirt", color=shirt, rough=0.85)
    trousers = mat("Trousers", color=(0.15, 0.16, 0.2), rough=0.85)

    def part(kind, loc, scale, m, rot=(0, 0, 0)):
        if kind == "cyl":
            bpy.ops.mesh.primitive_cylinder_add(vertices=20, radius=1, depth=1, location=loc, rotation=rot)
        else:
            bpy.ops.mesh.primitive_uv_sphere_add(segments=24, ring_count=12, radius=1, location=loc)
        o = bpy.context.object
        o.scale = scale
        o.data.materials.append(m)
        bpy.ops.object.shade_smooth()
        o.parent = root
        return o

    part("cyl", (-0.09, 0, 0.44), (0.07, 0.07, 0.88), trousers)
    part("cyl", (0.09, 0, 0.44), (0.07, 0.07, 0.88), trousers)
    part("sph", (0, 0, 1.18), (0.2, 0.13, 0.36), cloth)
    part("sph", (0, 0, 1.63), (0.1, 0.11, 0.12), skin)
    # arms forward to the pole held in front (y = -0.35) at 1.05 and 1.25 m
    part("cyl", (0.12, -0.17, 1.2), (0.04, 0.04, 0.42), cloth, rot=(math.radians(60), 0, math.radians(-15)))
    part("cyl", (-0.12, -0.17, 1.32), (0.04, 0.04, 0.42), cloth, rot=(math.radians(50), 0, math.radians(15)))
    root.location = at
    root.rotation_euler = (0, 0, turn)
    return root


def ground(color=(0.42, 0.42, 0.44), size=40):
    bpy.ops.mesh.primitive_plane_add(size=size)
    g = bpy.context.object
    g.data.materials.append(mat("Paving", color=color, rough=0.9, bump=("noise", 8, 0.1)))
    return g


def lights(sun_angle=(50, 0, 35), strength=3.5):
    bpy.ops.object.light_add(type="SUN", rotation=tuple(math.radians(a) for a in sun_angle))
    bpy.context.object.data.energy = strength
    bpy.context.object.data.angle = math.radians(3)


def camera(loc, look, lens=50):
    bpy.ops.object.camera_add(location=loc)
    c = bpy.context.object
    c.data.lens = lens
    d = [look[i] - loc[i] for i in range(3)]
    c.rotation_euler = (math.atan2(math.hypot(d[0], d[1]), -d[2]), 0, math.atan2(d[1], d[0]) - math.pi / 2)
    bpy.context.scene.camera = c


def render(name):
    s = bpy.context.scene
    s.render.filepath = os.path.join(OUT, name)
    bpy.ops.render.render(write_still=True)
    print("wrote", s.render.filepath)


SLOGANS = sorted(os.listdir(SIGNS))


def closeup():
    reset()
    ground()
    lights()
    sign(SLOGANS[0], at=(0, 0, 0), turn=math.radians(20))
    sign(SLOGANS[4], at=(0.75, 0.5, 0), turn=math.radians(-15), tilt=math.radians(4))
    camera((-1.1, -2.4, 1.35), (0.25, 0, 0.98), lens=45)
    render("sign_closeup.png")


def held():
    reset()
    ground()
    lights()
    figure((0, 0, 0))
    sign(SLOGANS[2], at=(0.0, -0.3, 0.95), tilt=math.radians(-8))
    camera((1.6, -3.2, 1.7), (0, -0.2, 1.3), lens=40)
    render("sign_held.png")


def picket():
    reset()
    ground(size=60)
    lights(sun_angle=(45, 0, -30))
    shirts = [(0.55, 0.2, 0.2), (0.2, 0.4, 0.25), (0.3, 0.35, 0.55), (0.6, 0.5, 0.2), (0.35, 0.35, 0.35), (0.45, 0.25, 0.5)]
    for i in range(8):
        x = -4.2 + i * 1.2 + random.uniform(-0.2, 0.2)
        y = random.uniform(-0.35, 0.35)
        turn = math.radians(random.uniform(-15, 15))
        figure((x, y, 0), turn, shirts[i % len(shirts)])
        sign(SLOGANS[(i * 4) % len(SLOGANS)], at=(x + 0.3 * math.sin(-turn), y - 0.3 * math.cos(turn), 0.95), turn=turn, tilt=math.radians(-8 + random.uniform(-4, 4)))
    camera((3.5, -16, 9.5), (0, 0, 1.0), lens=50)
    render("picket_line.png")


def office():
    reset()
    ground(color=(0.35, 0.36, 0.37), size=120)
    lights(sun_angle=(40, 0, 25))
    wall = mat("Wall", color=(0.55, 0.57, 0.6), rough=0.8)
    glass = mat("Windows", color=(0.12, 0.16, 0.22), rough=0.15)
    bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, 7))
    b = bpy.context.object
    b.scale = (22, 18, 14)
    b.data.materials.append(wall)
    for z in (3, 6.5, 10):  # window bands on the front
        bpy.ops.mesh.primitive_cube_add(size=1, location=(0, -9.02, z))
        w = bpy.context.object
        w.scale = (20, 0.05, 1.8)
        w.data.materials.append(glass)
    boardm = mat("Roof board", image=os.path.join(HERE, "OfficeSigns", "RoofBoard.png"), rough=0.5)
    for side in (-1, 1):  # boards on the roof edge, front and back
        bpy.ops.mesh.primitive_plane_add(size=1, location=(0, side * 9.15, 15.3), rotation=(math.radians(90), 0, 0 if side < 0 else math.pi))
        p = bpy.context.object
        p.scale = (12, 3, 1)
        p.data.materials.append(boardm)
        bpy.ops.mesh.primitive_cube_add(size=1, location=(0, side * 9.0, 15.3))
        f = bpy.context.object
        f.scale = (12.3, 0.15, 3.3)
        f.data.materials.append(mat("Frame", color=(0.1, 0.12, 0.16), rough=0.4))
    discm = mat("Round sign", image=os.path.join(HERE, "OfficeSigns", "RoundSign.png"), rough=0.4)
    bpy.ops.mesh.primitive_cylinder_add(vertices=48, radius=0.9, depth=0.12, location=(0, -9.15, 4.6), rotation=(math.radians(90), 0, 0))
    disc = bpy.context.object
    disc.data.materials.append(discm)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.uv.cylinder_project()  # rough; the cap faces are set below
    bpy.ops.object.mode_set(mode="OBJECT")
    uv = disc.data.uv_layers.active.data
    for poly in disc.data.polygons:
        if abs(poly.normal.y) > 0.9 or abs(poly.normal.z) > 0.9:
            for li in poly.loop_indices:
                v = disc.data.vertices[disc.data.loops[li].vertex_index].co
                uv[li].uv = (0.5 + v.x / 1.8, 0.5 + v.y / 1.8 if abs(poly.normal.z) > 0.9 else 0.5 + v.z / 1.8)
    bpy.ops.mesh.primitive_cube_add(size=1, location=(0, -9.2, 1.6))  # the door
    d = bpy.context.object
    d.scale = (3, 0.1, 3.2)
    d.data.materials.append(glass)
    camera((22, -42, 16), (0, 0, 8), lens=40)
    render("office_signage.png")


os.makedirs(OUT, exist_ok=True)
for step in (closeup, held, picket, office):
    step()
print("TRIANGLES", TRIS, "total LOD0", sum(TRIS.values()))
