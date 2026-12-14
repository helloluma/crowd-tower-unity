# Turns Rocketbox avatars into the files the Unity page loads: one binary per person (four detail levels, a 22-bone skin,
# seven motion clips baked as skin matrices at 15 samples a second) and one texture per person.
#
#   /Applications/Blender.app/Contents/MacOS/Blender -b --python tools/bake_people.py -- [--check DIR] [Name ...]
#
# No names means every folder in source-assets/Rocketbox/Avatars. --check DIR also saves a picture of each person mid-walk, posed
# with the baked matrices, so a reader can see the skin, the texture and the motion are right.
import bpy, os, struct, sys
import numpy as np
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'source-assets', 'Rocketbox')   # outside Assets, so Unity never imports the 900 MB of originals
OUT = os.path.join(ROOT, 'Assets', 'Resources', 'People')

# The bones that move a body at crowd distance. Fingers follow the hand and the face follows the head.
BODY = ['Bip01 Pelvis', 'Bip01 Spine', 'Bip01 Spine1', 'Bip01 Spine2', 'Bip01 Neck', 'Bip01 Head',
        'Bip01 L Clavicle', 'Bip01 L UpperArm', 'Bip01 L Forearm', 'Bip01 L Hand',
        'Bip01 R Clavicle', 'Bip01 R UpperArm', 'Bip01 R Forearm', 'Bip01 R Hand',
        'Bip01 L Thigh', 'Bip01 L Calf', 'Bip01 L Foot', 'Bip01 L Toe0',
        'Bip01 R Thigh', 'Bip01 R Calf', 'Bip01 R Foot', 'Bip01 R Toe0']
PELVIS = BODY[0]
CLIPS = ['walk_neutral', 'idle_neutral_01', 'gestic_talk_neutral_01', 'drink_drinking', 'wave_01', 'cheer_03', 'cell_phone_textmessage']
RATE, LONGEST = 15, 8.0            # samples a second, and the most seconds kept of one clip
LODS = [1.0, 0.3, 0.08, 0.03]      # share of the triangles kept at each detail level; the last is for a person a few pixels tall
ATLAS = (1024, 1024)               # a power of two each way, so the build can compress it: body 768 x 1024 on the left; head and hair 256 x 512 each, stacked on the right
BODY_W = 768
# Blender is Z up and right handed with people facing -Y; Unity is Y up and left handed, and they should face +Z.
C = Matrix(((-1, 0, 0, 0), (0, 0, 1, 0), (0, -1, 0, 0), (0, 0, 0, 1)))


def hsv(px):
    """Hue, saturation and value (each 0 to 1) of an array of colours."""
    mx, mn = px.max(-1), px.min(-1)
    d = np.maximum(mx - mn, 1e-6)
    r, g, b = px[..., 0], px[..., 1], px[..., 2]
    h = np.where(mx == r, ((g - b) / d) % 6, np.where(mx == g, (b - r) / d + 2, (r - g) / d + 4)) / 6.0
    return np.where(mx - mn > 1e-6, h % 1.0, 0.0), np.where(mx > 1e-6, (mx - mn) / np.maximum(mx, 1e-6), 0.0), mx


def rgb(h, s, v):
    """The colours of arrays of hue, saturation and value."""
    k = (np.stack([5.0 + h * 6, 3.0 + h * 6, 1.0 + h * 6], -1)) % 6
    return v[..., None] * (1 - s[..., None] * np.clip(np.minimum(k, 4 - k), 0, 1))


def box(a, r):
    """A square blur, r pixels each way."""
    k = 2 * r + 1
    c = np.cumsum(np.pad(a, ((r + 1, r), (0, 0)), mode='edge'), axis=0); a = (c[k:] - c[:-k]) / k
    c = np.cumsum(np.pad(a, ((0, 0), (r + 1, r)), mode='edge'), axis=1); return (c[:, k:] - c[:, :-k]) / k


def rigid(m):
    """A world matrix with its scale dropped: where a bone is and which way it points."""
    loc, rot, _ = m.decompose()
    return Matrix.Translation(loc) @ rot.to_matrix().to_4x4()


def load_fbx(path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path)
    new = [o for o in bpy.data.objects if o not in before]
    return next(o for o in new if o.type == 'ARMATURE'), [o for o in new if o.type == 'MESH']


def rest_pose(arm):
    return {b.name: rigid(arm.matrix_world @ b.matrix_local) for b in arm.data.bones}


def bake(name, check):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    folder = os.path.join(SRC, 'Avatars', name)
    arm, meshes = load_fbx(os.path.join(folder, name + '.fbx'))
    body = max(meshes, key=lambda o: len(o.data.vertices))
    # the children's skeleton is the same one under another name
    for bone in arm.data.bones:
        if bone.name.startswith('Bip02'):
            old, bone.name = bone.name, 'Bip01' + bone.name[5:]
            if old in body.vertex_groups:
                body.vertex_groups[old].name = bone.name
    rest = rest_pose(arm)
    bones = arm.data.bones
    assert all(b in bones for b in BODY), f'{name}: a body bone is missing'
    # every bone answers to the nearest body bone above it (itself, if it is one)
    owner = {}
    for b in bones:
        a = b
        while a.name not in BODY:
            a = a.parent
        owner[b.name] = a.name
    parents = {n: owner[bones[n].parent.name] for n in BODY if n != PELVIS}
    assert all(BODY.index(parents[n]) < BODY.index(n) for n in parents), 'a body bone is listed before its parent'
    # fingers, for the relaxed hand below: a finger hangs off a hand or another finger
    fingers = [b.name for b in bones if 'Finger' in b.name]
    finger_parent = {n: bones[n].parent.name for n in fingers}

    gender = 'f' if 'Female' in name else 'm'
    clips, rows, relaxed = [], [], None
    for clip in CLIPS:
        carm, _ = load_fbx(os.path.join(SRC, 'Animations', f'{gender}_{clip}.fbx'))
        action = carm.animation_data.action
        f0, f1 = action.frame_range
        seconds = min((f1 - f0) / scene.render.fps, LONGEST)
        count = max(2, round(seconds * RATE))
        crest = rest_pose(carm)
        lift = rest[PELVIS].translation.z / crest[PELVIS].translation.z   # this avatar's leg length against the clip's skeleton
        walk = clip.startswith('walk')
        track = []
        for k in range(count + 1):   # one extra, the end, to measure how far a walk travels
            t = f0 + k * seconds * scene.render.fps / count
            scene.frame_set(int(t), subframe=t - int(t))
            bpy.context.view_layer.update()
            pel = (carm.matrix_world @ carm.pose.bones[PELVIS].matrix).translation.copy()
            if k == 0:
                start = pel.copy()
            if k == count:
                end = pel.copy()
                break
            track.append((pel, {n: (carm.matrix_world @ carm.pose.bones[n].matrix).copy() for n in BODY + fingers}))
        travel = (end - start) if walk else Vector((0, 0, 0))
        travel.z = 0
        poses = []   # per sample: where the pelvis is, and which way every body bone points
        for k, (pel, mats) in enumerate(track):
            # the person stays over their own feet: a walk's forward travel is taken out, and everything is sized to this avatar's legs
            off = (pel - start - travel * (k / count)) * lift
            at = Vector((rest[PELVIS].translation.x + off.x, rest[PELVIS].translation.y + off.y, pel.z * lift))
            poses.append((at, {n: rigid(mats[n]).to_quaternion() for n in BODY}))
            if clip.startswith('idle') and k == 0:
                # Relaxed fingers: how each finger sits against its hand in the first idle frame, carried onto the rest pose.
                relaxed = {}
                for n in fingers:
                    hand = owner[n]
                    chain, a = [], n
                    while a != hand:
                        chain.append(a); a = finger_parent[a]
                    made = {hand: rest[hand]}
                    for a in reversed(chain):   # hand outwards: the avatar's own finger lengths, the clip's finger directions
                        q = finger_parent[a]
                        rot = rest[hand].to_3x3() @ (rigid(mats[hand]).inverted() @ rigid(mats[a])).to_3x3()
                        made[a] = Matrix.Translation(made[q] @ (rest[q].inverted() @ rest[a].translation)) @ rot.to_4x4()
                    relaxed[n] = made[n] @ rest[n].inverted()
        if not walk:
            # close the loop: the last samples ease back to the first pose, so a clip that repeats does not jump
            ease = min(6, count // 3)
            for j in range(ease):
                w = (j + 1) / (ease + 1)
                at, rots = poses[count - ease + j]
                poses[count - ease + j] = (at.lerp(poses[0][0], w), {n: rots[n].slerp(poses[0][1][n], w) for n in BODY})
        frames = []
        for at, rots in poses:
            world = {}
            for n in BODY:
                loc = at if n == PELVIS else world[parents[n]] @ (rest[parents[n]].inverted() @ rest[n].translation)
                world[n] = Matrix.Translation(loc) @ rots[n].to_matrix().to_4x4()
            frames.append([world[n] @ rest[n].inverted() for n in BODY])
        speed = travel.length * lift / seconds if walk else 0.0
        clips.append((clip, len(rows), count, seconds, speed))
        rows += frames
        bpy.data.objects.remove(carm)
    assert relaxed is not None

    # ---- the mesh: world-space rest pose, fingers relaxed, weights folded onto the body bones, UVs moved into the atlas
    me = body.data
    mw = body.matrix_world
    n3 = mw.to_3x3().inverted().transposed()
    groups = [g.name for g in body.vertex_groups]
    pos = np.array([mw @ v.co for v in me.vertices], dtype=np.float64)
    wts = np.zeros((len(me.vertices), len(BODY)))
    bend = [None] * len(me.vertices)
    for v in me.vertices:
        m = Matrix(((0,) * 4,) * 4); loose = 0.0
        for g in v.groups:
            gname = groups[g.group]
            if gname not in owner or g.weight <= 0:
                continue
            wts[v.index, BODY.index(owner[gname])] += g.weight
            if gname in relaxed:
                m = m + relaxed[gname] * g.weight; loose += g.weight
        total = wts[v.index].sum()
        if loose > 0:
            keep = max(0.0, 1.0 - loose / total)
            bend[v.index] = m * (1.0 / total) + Matrix.Identity(4) * keep
            pos[v.index] = bend[v.index] @ Vector(pos[v.index])
    # a few avatars carry stray vertices tied to no bone: each takes the skin of the nearest vertex that has one
    lost = np.flatnonzero(wts.sum(axis=1) <= 0)
    if len(lost):
        held = np.flatnonzero(wts.sum(axis=1) > 0)
        for i in lost:
            wts[i] = wts[held[np.argmin(((pos[held] - pos[i]) ** 2).sum(axis=1))]]
        print(f'{name}: {len(lost)} vertices had no bone')
    assert (wts.sum(axis=1) > 0).all()
    me.vertices.foreach_set('co', (np.array([mw.inverted() @ Vector(p) for p in pos])).ravel())
    slot = {i: ('head' if 'head' in (m.name if m else '') else 'opacity' if 'opacity' in (m.name if m else '') else 'body') for i, m in enumerate(me.materials)}
    aw, ah = ATLAS
    uv = me.uv_layers.active.data
    for poly in me.polygons:
        part = slot[poly.material_index]
        for li in poly.loop_indices:
            u, v = uv[li].uv
            u, v = min(max(u, 0.0), 1.0), min(max(v, 0.0), 1.0)
            if part == 'body':
                uv[li].uv = (u * BODY_W / aw, v)
            else:
                uv[li].uv = ((BODY_W + u * (aw - BODY_W)) / aw, (v + (1 if part == 'head' else 0)) / 2)
    me.update()

    order = np.argsort(-wts, axis=1)[:, :4]
    top = np.take_along_axis(wts, order, axis=1)
    top /= top.sum(axis=1, keepdims=True)
    top8 = np.round(top * 255).astype(np.int32)
    top8[:, 0] += 255 - top8.sum(axis=1)   # the four add up to exactly 255

    lods = []
    for ratio in LODS:
        mod = body.modifiers.new('lod', 'DECIMATE') if ratio < 1 else None
        if mod:
            mod.ratio = ratio
        deps = bpy.context.evaluated_depsgraph_get()
        ev = body.evaluated_get(deps)
        m = ev.to_mesh()
        m.calc_loop_triangles()
        # a decimated mesh has new vertices: each takes the skin of the nearest original vertex
        if mod:
            from mathutils import kdtree
            tree = kdtree.KDTree(len(me.vertices))
            for v in me.vertices:
                tree.insert(v.co, v.index)
            tree.balance()
            near = [tree.find(v.co)[1] for v in m.vertices]
        else:
            near = list(range(len(m.vertices)))
        uvl = m.uv_layers.active.data
        normals = m.corner_normals
        seen, P, N, U, B, W, I = {}, [], [], [], [], [], []
        for tri in m.loop_triangles:
            for li in tri.loops:
                vi = m.loops[li].vertex_index
                nrm = normals[li].vector
                key = (vi, round(uvl[li].uv[0], 5), round(uvl[li].uv[1], 5), round(nrm[0], 3), round(nrm[1], 3), round(nrm[2], 3))
                at = seen.get(key)
                if at is None:
                    at = seen[key] = len(P)
                    src = near[vi]
                    P.append(C @ (mw @ m.vertices[vi].co))
                    wn = (n3 @ nrm).normalized()
                    N.append((C.to_3x3() @ wn))
                    U.append(tuple(uvl[li].uv))
                    B.append(order[src]); W.append(top8[src])
                I.append(at)
        assert len(P) < 65536, f'{name}: too many vertices for one mesh'
        # the move to Unity's left-handed axes mirrors the mesh, so each triangle is listed the other way round to keep its front its front
        lods.append((np.array(P, np.float32), np.array(N, np.float32), np.array(U, np.float32), np.array(B, np.uint8), np.array(W, np.uint8), np.array(I, np.uint16).reshape(-1, 3)[:, ::-1].copy().ravel()))
        ev.to_mesh_clear()
        if mod:
            body.modifiers.remove(mod)

    # ---- the texture
    atlas = np.zeros((ah, aw, 4), np.float32)
    def paste(kind, x, y, w, h):
        path = next((os.path.join(folder, f) for f in os.listdir(folder) if f.endswith(f'_{kind}_color.tga')), None)
        if not path and kind == 'opacity':
            return   # the children have no separate hair sheet
        assert path, f'{name}: no {kind} texture'
        img = bpy.data.images.load(path)
        img.alpha_mode = 'STRAIGHT' if kind == 'opacity' else 'NONE'
        img.scale(w, h)   # the UVs are in fractions, so a sheet of any shape lands right once stretched to its slot
        px = np.empty(w * h * 4, np.float32); img.pixels.foreach_get(px)
        px = px.reshape(h, w, 4)
        if kind != 'opacity':
            px[..., 3] = 1.0
        atlas[y:y + h, x:x + w] = px
        bpy.data.images.remove(img)
    side, half = aw - BODY_W, ah // 2
    paste('body', 0, 0, BODY_W, ah); paste('opacity', BODY_W, 0, side, half); paste('head', BODY_W, half, side, half)   # image rows run bottom up, like v

    # Which parts of the body sheet are clothes: everything not the colour of this person's own skin, read off their cheeks.
    # Clothes get alpha 0.6 and skin 1.0, and the page's shader gives each wearer their own clothing colours without touching skin.
    # shortcut: clothes in a skin-like brown or tan count as skin and keep their colour; a hand-painted mask per body would catch them
    cheeks = {g.index for g in body.vertex_groups if g.name in ('Bip01 RCheek', 'Bip01 LCheek')}
    face = {v.index for v in me.vertices if any(g.group in cheeks and g.weight > 0.2 for g in v.groups)}
    spots = [uv[li].uv for poly in me.polygons if slot[poly.material_index] == 'head' for li in poly.loop_indices if me.loops[li].vertex_index in face]
    if len(spots) < 20:
        print(f'{name}: no cheeks found, reading skin from the whole head sheet')
        spots = [uv[li].uv for poly in me.polygons if slot[poly.material_index] == 'head' for li in poly.loop_indices]
    tone = np.median(np.array([atlas[min(int(v * ah), ah - 1), min(int(u * aw), aw - 1), :3] for u, v in spots]), axis=0)
    th, ts, tv = hsv(tone[None, :])
    h, sat, val = hsv(atlas[:, :BODY_W, :3])
    near = np.abs((h - th[0] + 0.5) % 1.0 - 0.5) < 0.06
    skin = near & (sat > max(0.1, 0.4 * ts[0])) & (sat < min(1.0, 1.9 * ts[0] + 0.1)) & (val > 0.25 * tv[0])
    skin = box((box(skin.astype(np.float32), 3) > 0.5).astype(np.float32), 2)   # drop specks, soften the edge
    atlas[:, :BODY_W, 3] = 0.6 + 0.4 * skin

    # self-check, before anything is written (a body that fails it must not be left for the next build to pack): bones keep their length,
    # so the far end of every bone sits where its own parent puts it in every sample
    worst = 0.0
    for frame in rows:
        for n, m in zip(BODY, frame):
            if n == PELVIS:
                continue
            p = frame[BODY.index(parents[n])]
            worst = max(worst, ((m @ rest[n].translation) - (p @ rest[n].translation)).length)
    assert worst < 0.02, f'{name}: a joint comes apart by {worst:.3f} m'

    os.makedirs(OUT, exist_ok=True)
    out = bpy.data.images.new(name, aw, ah, alpha=True)
    out.pixels.foreach_set(atlas.ravel())
    out.filepath_raw = os.path.join(OUT, name + '.png'); out.file_format = 'PNG'; out.save()

    # ---- the binary: header, clips, skin matrices (a 3 x 4 for every bone in every sample, as half floats), then the detail levels
    conv = lambda m: C @ m @ C.inverted()
    half = np.array([[[list(conv(m)[r]) for r in range(3)] for m in frame] for frame in rows], np.float16)
    height = float(max(p[1] for p in lods[0][0]))
    with open(os.path.join(OUT, name + '.bytes'), 'wb') as f:
        f.write(struct.pack('<4s4If', b'CTP1', len(BODY), len(lods), len(clips), len(rows), height))
        for cname, start, count, seconds, speed in clips:
            f.write(struct.pack('<16s2I2f', cname.encode()[:16], start, count, seconds, speed))
        f.write(half.tobytes())
        for P, N, U, B, W, I in lods:
            f.write(struct.pack('<2I', len(P), len(I)))
            for a in (P, N, U, B, W, I):
                f.write(a.tobytes())
            f.write(b'\0' * (-f.tell() % 4))   # the next level starts on a four byte boundary
    print(f'BAKED {name}: height {height:.2f} m, {len(rows)} samples, walk {clips[0][4]:.2f} m/s, triangles ' + ' / '.join(str(len(l[5]) // 3) for l in lods)
          + f', {os.path.getsize(os.path.join(OUT, name + ".bytes")) / 1e6:.2f} MB')

    if check:
        # pose detail level 0 with the baked matrices, in Unity's axes, and photograph it from the front quarter
        P, N, U, B, W, I = lods[0]
        frame = half[clips[0][1] + clips[0][2] // 4].astype(np.float64)   # a quarter of the way through the walk
        hom = np.concatenate([P.astype(np.float64), np.ones((len(P), 1))], axis=1)
        posed = np.zeros((len(P), 3))
        for j in range(4):
            mats = frame[B[:, j]]                                   # n x 3 x 4
            posed += (W[:, j:j + 1] / 255.0) * np.einsum('nrc,nc->nr', mats, hom)
        mesh = bpy.data.meshes.new('check')
        back = np.array([[-p[0], -p[2], p[1]] for p in posed])    # Unity axes back to Blender's
        mesh.from_pydata(back.tolist(), [], I.reshape(-1, 3)[:, ::-1].tolist())
        mesh.uv_layers.new(name='uv')
        mesh.polygons.foreach_set('use_smooth', [True] * len(mesh.polygons))   # or every triangle catches the light on its own
        for li, loop in enumerate(mesh.loops):
            mesh.uv_layers.active.data[li].uv = U[loop.vertex_index]
        mat = bpy.data.materials.new('check'); mat.use_nodes = True
        # the clothes are turned a third of the way round the colour wheel, so a reader can see what counts as clothes and that skin is left alone
        seen = atlas.copy()
        cloth = np.clip((1.0 - seen[:, :BODY_W, 3]) / 0.4, 0, 1)[..., None]
        seen[:, :BODY_W, :3] = seen[:, :BODY_W, :3] * (1 - cloth) + rgb((h + 0.33) % 1.0, sat, val) * cloth
        seen[:, :BODY_W, 3] = 1.0   # in the body's part of the sheet alpha marks clothes, it is not see-through
        shown = bpy.data.images.new(name + ' check', aw, ah, alpha=True)
        shown.pixels.foreach_set(seen.ravel()); shown.pack()
        tex = mat.node_tree.nodes.new('ShaderNodeTexImage'); tex.image = shown
        bsdf = mat.node_tree.nodes['Principled BSDF']
        mat.node_tree.links.new(tex.outputs['Color'], bsdf.inputs['Base Color'])
        mat.node_tree.links.new(tex.outputs['Alpha'], bsdf.inputs['Alpha'])
        mat.blend_method = 'CLIP'
        mesh.materials.append(mat)
        for o in list(bpy.data.objects):
            bpy.data.objects.remove(o)
        obj = bpy.data.objects.new('check', mesh); scene.collection.objects.link(obj)
        cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam')); scene.collection.objects.link(cam)
        cam.location = (1.6, -3.0, 1.25); cam.rotation_euler = (1.5, 0, 0.49); cam.data.lens = 50
        sun = bpy.data.objects.new('sun', bpy.data.lights.new('sun', 'SUN')); scene.collection.objects.link(sun)
        sun.rotation_euler = (0.9, 0, 0.6); sun.data.energy = 3
        scene.camera = cam
        scene.render.engine = 'BLENDER_EEVEE'
        scene.render.resolution_x, scene.render.resolution_y = 600, 900
        scene.world = bpy.data.worlds.new('w'); scene.world.use_nodes = True
        scene.world.node_tree.nodes['Background'].inputs[0].default_value = (0.6, 0.65, 0.7, 1)
        scene.render.filepath = os.path.join(check, name + '.png')
        bpy.ops.render.render(write_still=True)


args = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
check = None
if '--check' in args:
    check = args[args.index('--check') + 1]; args = [a for a in args if a not in ('--check', check)]
# left out: two in swimwear, two in riot gear and masks
SKIP = {'Sports_Female_01', 'Sports_Male_01', 'Police_Female_01', 'Police_Male_02'}
failed = []
for who in args or sorted(d for d in os.listdir(os.path.join(SRC, 'Avatars')) if d not in SKIP and os.path.isdir(os.path.join(SRC, 'Avatars', d))):   # isdir: Finder leaves a .DS_Store here
    try:
        bake(who, check)
    except Exception as why:   # one odd body should not stop the rest; the line is read afterwards
        print(f'FAILED {who}: {why!r}')
        failed.append(who)
if failed:
    sys.exit(f'{len(failed)} not baked: ' + ', '.join(failed))
