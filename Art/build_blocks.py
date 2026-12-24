"""Builds one of the plugin's four 25 cm blocks and exports it.

Usage: blender --background --factory-startup --python build_blocks.py -- <Art folder> <preview folder> <Camera|Remote|Relay|Traffic>
The tools (block_tools.py) model a 25 cm cube round the origin. Blender's -Y becomes the game's +Z ("Backward"), +Y its
-Z ("Forward"), +Z is up. The camera looks out of its -Y face. The remote control block flies toward +Y: its nose.
"""
import os
import sys

ART, PREVIEW, KIND = sys.argv[sys.argv.index("--") + 1:][:3]
exec(compile(open(os.path.join(ART, "block_tools.py"), encoding="utf-8").read(), "block_tools.py", "exec"), globals())

YELLOW = "PaintedMetalYellow"
MATERIALS[YELLOW] = ((0.86, 0.58, 0.04), 0.3, 0.5, 0, 0.4)
SCENE, NAME = KIND, {"Camera": "Camera25", "Remote": "RemoteControl25", "Relay": "ActionRelay25", "Traffic": "TrafficControl25"}[KIND]


def quad(p, pts, mat, towards):
    """A flat face through 3D points, facing the given way."""
    f = p.bm.faces.new([p.bm.verts.new(q) for q in pts])
    f.normal_update()
    if f.normal.dot(Vector(towards)) < 0:
        f.normal_flip()
    p._finish([f], mat)


def prism(p, outline, lo, hi, axis, mat):
    """A flat shape given as (a, b) points, pushed out along an axis: 0 = x (a = y, b = z), 2 = z (a = x, b = y)."""
    at = (lambda a, b, h: (h, a, b)) if axis == 0 else (lambda a, b, h: (a, b, h))
    bottom = [p.bm.verts.new(at(a, b, lo)) for a, b in outline]
    top = [p.bm.verts.new(at(a, b, hi)) for a, b in outline]
    n = len(outline)
    faces = [p.bm.faces.new((bottom[k], bottom[(k + 1) % n], top[(k + 1) % n], top[k])) for k in range(n)]
    faces += [p.bm.faces.new(top), p.bm.faces.new(bottom[::-1])]
    p._finish(faces, mat)


def arc(p, centre, r0, r1, a0, a1, y, mat, segments):
    cx, cz = centre
    for k in range(segments):
        a, b = (math.radians(a0 + (a1 - a0) * j / segments) for j in (k, k + 1))
        p.flat([(cx + r * math.cos(t), cz + r * math.sin(t)) for r, t in ((r0, a), (r1, a), (r1, b), (r0, b))], y, mat)


def bolts(p):
    for b in BOLTS:
        p.lathe([(0.0068, -H + 0.004), (0.0068, -H + 0.0016), (0.0054, -H + 0.0004), (0, -H + 0.0004)], METAL, 6, b)


def fins(p, detail):
    count = 8 if detail else 4
    for s in (-1, 1):
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0012)))
        for k in range(count):
            z, w = -0.063 + 0.126 * k / (count - 1), 0.0032 if detail else 0.005
            p.box((a, -0.038, z - w), (b, 0.092, z + w), METAL)


def plates(p, detail, light):
    for s in (-1, 1):
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0022)))
        p.box((-0.066, -0.008, a), (0.066, 0.09, b), PAINT, bevel=0.003 if detail else 0)
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0045)))
        p.box((-0.045, -0.034, a), (0.045, -0.024, b), light)


def common_cutters(scene, detail):
    cutters = []
    for s in (-1, 1):
        inner, outer = sorted((s * (H - 0.008), s * (H + 0.01)))
        cutters.append(cutter_box(scene, (inner, -0.046, -0.078), (outer, 0.1, 0.078)))
        cutters.append(cutter_box(scene, (-0.078, -0.046, inner), (0.078, 0.1, outer)))
    if detail:
        cutters.append(cutter_belt(scene, -0.076, -0.066, 0.006))
        cutters += [cutter_round(scene, 0.0095, -H - 0.01, -H + 0.004, 10, b) for b in BOLTS]
    return cutters


# ---------------------------------------------------------------- camera: a small housing with a lens barrel and hood
if KIND == "Camera":
    BODY = 0.098           # half width of the housing
    FRONT = -0.050         # where the housing ends and the barrel begins

    def shell(scene, detail):
        p = Part()
        p.box((-BODY, FRONT, -0.080), (BODY, H, 0.080), PAINT, bevel=0.010, segments=2 if detail else 1)
        body = scratch(scene, "shell", p.mesh("shell", True))
        cutters = [cutter_round(scene, 0.066, FRONT - 0.01, FRONT + 0.012, 40 if detail else 16)]
        for s in (-1, 1):
            a, b = sorted((s * (BODY - 0.006), s * (BODY + 0.01)))
            cutters.append(cutter_box(scene, (a, -0.025, -0.052), (b, 0.100, 0.052)))
        return cut(scene, body, cutters)

    def fittings(detail):
        p = Part()
        n = 48 if detail else 16
        # barrel, focus ring, and a hood that flares toward the front
        p.lathe([(0.064, FRONT + 0.012), (0.064, -0.078), (0.070, -0.080), (0.070, -0.096), (0.064, -0.098), (0.064, -0.104), (0.078, -H + 0.0005),
                 (0.074, -H + 0.0005), (0.058, -0.100), (0.056, -0.074)] if detail
                else [(0.064, FRONT + 0.012), (0.066, -0.098), (0.078, -H + 0.0005), (0.056, -0.074)], DARK, n)
        if detail:
            for k in range(24):  # grips on the focus ring
                t = 2 * math.pi * k / 24
                c, s = math.cos(t), math.sin(t)
                q = [(0.0698, -0.002), (0.0722, -0.002), (0.0722, 0.002), (0.0698, 0.002)]
                ring = [[p.bm.verts.new((r * c - w * s, y, r * s + w * c)) for r, w in q] for y in (-0.081, -0.095)]
                p._finish([p.bm.faces.new((ring[0][j], ring[0][(j + 1) % 4], ring[1][(j + 1) % 4], ring[1][j])) for j in range(4)] + [p.bm.faces.new(ring[0]), p.bm.faces.new(ring[1][::-1])], METAL)
            p.lathe([(0.056, -0.0745), (0.056, -0.0775), (0.050, -0.0775), (0.050, -0.0745)], METAL, n)
        # glass: a dark dome with a bright glint, so it reads as a lens from any side
        dome = [(0.052, -0.0745), (0.046, -0.082), (0.034, -0.088), (0.018, -0.0915), (0, -0.0925)]
        p.lathe(dome if detail else [dome[0], dome[2], dome[4]], DARK, n)
        p.ring(0.044, 0.047, -0.0835, WHITE, n)
        p.lathe([(0.0065, -0.0885), (0.004, -0.0915), (0, -0.092)], WHITE, 12, (-0.017, 0.018))
        # recording light and a sight on top
        p.lathe([(0.0065, FRONT), (0.0065, FRONT - 0.003), (0, FRONT - 0.005)], GREEN, 12, (0.080, 0.062))
        p.box((-0.022, -0.030, 0.079), (0.022, 0.095, 0.094), DARK, bevel=0.004 if detail else 0)
        p.box((-0.006, -0.040, 0.094), (0.006, -0.012, 0.106), WHITE)
        p.box((-0.022, -0.030, 0.094), (-0.012, 0.095, 0.1), METAL)
        p.box((0.012, -0.030, 0.094), (0.022, 0.095, 0.1), METAL)
        for s in (-1, 1):  # vents on both sides
            a, b = sorted((s * (BODY - 0.0065), s * (BODY - 0.001)))
            for k in range(7 if detail else 4):
                y = -0.012 + 0.100 * k / (6 if detail else 3)
                p.box((a, y - 0.003, -0.046), (b, y + 0.003, 0.046), METAL)
        # mounting feet, out to the edge of the cell on every side it can be fixed by
        for lo, hi in (((-0.040, 0.030, -H), (0.040, 0.100, -0.078)), ((-0.030, 0.040, 0.092), (0.030, 0.090, H)), ((-H, 0.035, -0.028), (-BODY + 0.004, 0.090, 0.028)), ((BODY - 0.004, 0.035, -0.028), (H, 0.090, 0.028))):
            p.box(lo, hi, DARK, bevel=0.003 if detail else 0)
        return p.mesh("fittings", True)

    def far_model():
        p = Part()
        p.box((-BODY, FRONT, -0.080), (BODY, H, 0.080), PAINT)
        p.lathe([(0.066, FRONT), (0.078, -H), (0, -H + 0.02)], DARK, 8)
        p.ring(0.030, 0.050, -H - 0.0005, WHITE, 8)
        p.box((-0.04, 0.03, -H), (0.04, 0.1, -0.078), DARK)
        return p.mesh("far", True)

# ---------------------------------------------------------------- remote control: it has a nose, a tail, and arrows
if KIND == "Remote":
    def arrow(length, width, head):
        """An arrow along +b, centred: outline points (across, along)."""
        l, w = length / 2, width / 2
        return [(-w, -l), (w, -l), (w, l - head), (w * 2.3, l - head), (0, l), (-w * 2.3, l - head), (-w, l - head)]

    def shell(scene, detail):
        """A box whose nose (+Y) tapers: which end is the front can be felt from any side."""
        p = Part()
        back, neck, tip, t = -H, 0.055, H, 0.072
        rings = [[p.bm.verts.new((sx * w, y, sz * w)) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))] for y, w in ((back, H), (neck, H), (tip, t))]
        faces = [p.bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k])) for a, b in zip(rings, rings[1:]) for k in range(4)]
        faces += [p.bm.faces.new(rings[0]), p.bm.faces.new(rings[-1][::-1])]
        p._finish(faces, PAINT)
        res = bmesh.ops.bevel(p.bm, geom=list(p.bm.edges), offset=0.007, segments=2 if detail else 1, profile=0.5, affect="EDGES")
        p._finish(res["faces"], PAINT)
        body = scratch(scene, "shell", p.mesh("shell", True))
        cutters = [cutter_box(scene, (-0.085, -0.108, H - 0.007), (0.085, 0.046, H + 0.01)),
                   cutter_box(scene, (-0.092, -H - 0.01, -0.092), (0.092, -H + 0.008, 0.092))]
        for s in (-1, 1):
            a, b = sorted((s * (H - 0.007), s * (H + 0.01)))
            cutters.append(cutter_box(scene, (a, -0.108, -0.060), (b, 0.046, 0.060)))
        cutters.append(cutter_box(scene, (-0.085, -0.108, -H - 0.01), (0.085, 0.046, -H + 0.007)))
        return cut(scene, body, cutters)

    def fittings(detail):
        p = Part()
        floor, top = H - 0.0075, H - 0.0010
        # top: a broad glowing arrow. It is the only green one, so green up = right way up
        for lo, hi, axis, size, mat in ((floor, top, 2, (0.140, 0.036, 0.062), GREEN),):
            prism(p, [(a, b - 0.031) for a, b in arrow(*size)], lo, hi, axis, mat)
        # sides: white arrows, with a tick on the side that is up
        for s in (-1, 1):
            a, b = sorted((s * floor, s * top))
            prism(p, [(y - 0.031, z - 0.010) for z, y in arrow(0.140, 0.022, 0.050)], a, b, 0, WHITE)
            p.box((a, -0.045, 0.040), (b, -0.017, 0.050), GREEN)
        # underneath: yellow bars instead of an arrow
        for k in range(4):
            y = -0.090 + 0.040 * k
            p.box((-0.070, y - 0.009, -top), (0.070, y + 0.009, -floor), YELLOW)
        # nose: a glowing ring round a dark eye
        n = 32 if detail else 12
        y = H + 0.0002
        for r0, r1, mat in ((0.0, 0.024, DARK), (0.024, 0.034, GREEN), (0.034, 0.050, DARK)):
            for k in range(n):
                a, b = 2 * math.pi * k / n, 2 * math.pi * (k + 1) / n
                pts = [(r * math.cos(t), y - 0.0004, r * math.sin(t)) for r, t in ((r0, a), (r1, a), (r1, b), (r0, b))]
                quad(p, pts if r0 else pts[1:3] + [(0, y - 0.0004, 0)], mat, (0, 1, 0))
        # tail: a console plate with a stick and buttons
        p.box((-0.084, -H + 0.002, -0.084), (0.084, -H + 0.0085, 0.084), DARK)
        p.lathe([(0.030, -H + 0.002), (0.030, -H + 0.0008), (0.010, -H + 0.0004), (0, -H + 0.0004)], METAL, n, (-0.030, 0.010))
        for bx, bz, mat in ((0.040, 0.050, GREEN), (0.040, 0.020, WHITE), (0.040, -0.010, WHITE), (0.040, -0.040, YELLOW)):
            p.box((bx - 0.018, -H + 0.0006, bz - 0.009), (bx + 0.018, -H + 0.003, bz + 0.009), mat)
        p.box((-0.066, -H + 0.0006, -0.066), (0.004, -H + 0.003, -0.054), YELLOW)
        return p.mesh("fittings", True)

    def far_model():
        p = Part()
        rings = [[p.bm.verts.new((sx * w, y, sz * w)) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))] for y, w in ((-H, H), (0.055, H), (H, 0.072))]
        faces = [p.bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k])) for a, b in zip(rings, rings[1:]) for k in range(4)]
        p._finish(faces + [p.bm.faces.new(rings[0]), p.bm.faces.new(rings[-1][::-1])], PAINT)
        prism(p, [(a, b - 0.031) for a, b in arrow(0.140, 0.040, 0.062)], H - 0.002, H + 0.0005, 2, GREEN)
        for s in (-1, 1):
            a, b = sorted((s * (H - 0.002), s * (H + 0.0005)))
            prism(p, [(y - 0.031, z) for z, y in arrow(0.140, 0.026, 0.050)], a, b, 0, WHITE)
        return p.mesh("far", True)

# ---------------------------------------------------------------- action relay: a radio sign, sending to both sides
if KIND == "Relay":
    def shell(scene, detail):
        p = Part()
        p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011, segments=2 if detail else 1)
        body = scratch(scene, "shell", p.mesh("shell", True))
        return cut(scene, body, [cutter_box(scene, (-0.092, -H - 0.01, -0.030), (0.092, FLOOR, 0.086)),
                                 cutter_box(scene, (-0.080, -H - 0.01, -0.082), (0.080, FLOOR, -0.046))] + common_cutters(scene, detail))

    def fittings(detail):
        p = Part()
        y = FLOOR - 0.0012
        c = (0.0, 0.028)
        # the sign: a mast with waves going out both ways
        p.lathe([(0.0105, FLOOR), (0.0105, -0.114), (0.006, -0.118), (0, -0.119)], WHITE, 20 if detail else 8, c)
        p.flat([(-0.004, -0.026), (0.004, -0.026), (0.004, 0.020), (-0.004, 0.020)], y, METAL)
        for r in ((0.024, 0.044, 0.064) if detail else (0.030, 0.058)):
            w = 0.0055 if detail else 0.010
            arc(p, c, r, r + w, -42, 42, y, GREEN, 10 if detail else 4)
            arc(p, c, r, r + w, 138, 222, y, GREEN, 10 if detail else 4)
        # the channel strip: eight segments, some lit
        for k in range(8):
            x = -0.066 + 0.132 * k / 7
            p.box((x - 0.0065, -H + 0.003, -0.076), (x + 0.0065, FLOOR, -0.052), WHITE if k in (0, 3, 5) else METAL)
        if detail:
            bolts(p)
        fins(p, detail)
        plates(p, detail, GREEN)
        return p.mesh("fittings", True)

    def far_model():
        p = Part()
        p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011)
        p.flat([(-0.092, -0.030), (0.092, -0.030), (0.092, 0.086), (-0.092, 0.086)], -H - 0.0006, DARK)
        for a0, a1 in ((-42, 42), (138, 222)):
            arc(p, (0, 0.028), 0.036, 0.052, a0, a1, -H - 0.0012, GREEN, 4)
        p.flat([(-0.012, 0.016), (0.012, 0.016), (0.012, 0.040), (-0.012, 0.040)], -H - 0.0012, WHITE)
        return p.mesh("far", False)

# ---------------------------------------------------------------- traffic control: a radar scope with a ship on its way in
if KIND == "Traffic":
    def shell(scene, detail):
        p = Part()
        p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011, segments=2 if detail else 1)
        body = scratch(scene, "shell", p.mesh("shell", True))
        return cut(scene, body, [cutter_box(scene, (-0.088, -H - 0.01, -0.088), (0.088, FLOOR, 0.088))] + common_cutters(scene, detail))

    def fittings(detail):
        p = Part()
        y = FLOOR - 0.0012
        lip, front = 0.007, -H + 0.0025
        for lo, hi in (((-0.088, 0.081), (0.088, 0.088)), ((-0.088, -0.088), (0.088, -0.081)), ((-0.088, -0.081), (-0.081, 0.081)), ((0.081, -0.081), (0.088, 0.081))):
            p.box((lo[0], front, lo[1]), (hi[0], FLOOR, hi[1]), YELLOW)
        # the dock: a bracket at the bottom, open upward
        w = 0.006 if detail else 0.010
        for x0, x1, z0, z1 in ((-0.034, 0.034, -0.070, -0.070 + w), (-0.034, -0.034 + w, -0.070, -0.034), (0.034 - w, 0.034, -0.070, -0.034)):
            p.flat([(x0, z0), (x1, z0), (x1, z1), (x0, z1)], y, WHITE)
        # the approach: chevrons pointing down into it, and the ship above them
        for z, s in ((-0.022, 1.0), (0.002, 1.0), (0.026, 1.0)) if detail else ((-0.016, 1.2), (0.016, 1.2)):
            for side in (-1, 1):
                p.flat([(0, z - 0.010 * s), (side * 0.024 * s, z + 0.008 * s), (side * 0.024 * s, z + 0.016 * s), (0, z - 0.002 * s)], y, GREEN)
        p.flat([(0, 0.044), (0.017, 0.072), (0, 0.065), (-0.017, 0.072)], y, WHITE)
        for x in (-0.062, 0.062):  # approach lights down both sides
            for z in (-0.060, -0.030, 0.0, 0.030, 0.060) if detail else (-0.045, 0.0, 0.045):
                p.flat([(x - 0.0045, z - 0.0045), (x + 0.0045, z - 0.0045), (x + 0.0045, z + 0.0045), (x - 0.0045, z + 0.0045)], y, GREEN)
        if detail:
            bolts(p)
        fins(p, detail)
        plates(p, detail, YELLOW)
        return p.mesh("fittings", True)

    def far_model():
        p = Part()
        p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011)
        p.flat([(-0.088, -0.088), (0.088, -0.088), (0.088, 0.088), (-0.088, 0.088)], -H - 0.0006, YELLOW)
        p.flat([(-0.080, -0.080), (0.080, -0.080), (0.080, 0.080), (-0.080, 0.080)], -H - 0.0010, DARK)
        for z in (-0.030, 0.020):
            for side in (-1, 1):
                p.flat([(0, z - 0.012), (side * 0.034, z + 0.012), (side * 0.034, z + 0.026), (0, z)], -H - 0.0014, GREEN)
        p.flat([(-0.036, -0.066), (0.036, -0.066), (0.036, -0.054), (-0.036, -0.054)], -H - 0.0014, WHITE)
        return p.mesh("far", False)

print("TRIANGLES", build())
scene = bpy.data.scenes[SCENE]
for o in scene.objects:
    if o.type == "MESH":
        print("BOUNDS", o.name, [round(min(v.co[i] for v in o.data.vertices), 4) for i in range(3)], [round(max(v.co[i] for v in o.data.vertices), 4) for i in range(3)], [m.name for m in o.data.materials])
print("FILES", len(export(os.path.join(ART, "fbx"))))
base = os.path.join(PREVIEW, KIND)
icon(base + "_icon.png")
img = bpy.data.images.load(base + "_icon.png")
w, h = img.size
px = list(img.pixels)
rows = [px[y * w * 4:(y + 1) * w * 4] for y in range(h)][::-1]  # Blender counts rows from the bottom
open(base + "_icon.raw", "wb").write(bytes(max(0, min(255, round(v * 255))) for r in rows for v in r))
icon(base + "_front.png", 420)
cam = scene.camera
cam.location = Vector((-0.75, 0.95, 0.55))
cam.rotation_euler = (-cam.location).to_track_quat("-Z", "Y").to_euler()
icon(base + "_back.png", 420)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(ART, NAME + ".blend"))
