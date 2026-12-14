using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// Draws the crowd. Every person wears one of the baked bodies in Resources/People (made by tools/bake_people.py): a skinned mesh at four detail
// levels, a texture whose alpha marks the clothes, and seven motion clips stored as a texture of bone matrices. Each wearer's clothes are
// recoloured in the shader, so no two people in a body are dressed alike. One instanced draw per body puts all of its wearers on screen;
// the vertex shader bends each one by reading their own row of that motion texture.
public class People
{
    // the clips, in the order the bake writes them
    const int WALK = 0, IDLE = 1, TALK = 2, DRINK = 3, WAVE = 4, CHEER = 5, PHONE = 6;
    const int BONES = 22, BATCH = 1023;   // BATCH: the most instances Unity draws in one call
    const float FADE = 0.3f;              // seconds to ease from one motion into the next
    static readonly int AnimId = Shader.PropertyToID("_Anim"), ShadeId = Shader.PropertyToID("_Shade");

    struct Clip { public int start, count; public float seconds, speed; }

    class Body
    {
        public Mesh[] lods; public Material material; public Clip[] clips; public bool child, rare;
        // this frame's wearers who are in view, a list for each detail level: the near ones are drawn finely, the far ones coarsely
        public MaterialPropertyBlock[] props; public Matrix4x4[][] at; public Vector4[][] anim, shade;
        public int[] drawn; public int wearers;
    }

    readonly Sim sim;
    readonly Body[] bodies;
    readonly byte[] body, clip, last;        // per person: which body, the clip playing, the clip being eased out of
    readonly float[] size, t, lastT, fade;   // per person: scale, place in the clip (0 to 1), the same for the old clip, how far the ease has got
    readonly float[] dye;
    readonly Vector4[] shade;
    readonly Mesh blob; readonly Material blobMaterial; readonly Matrix4x4[] blobAt;
    readonly Bounds everywhere = new Bounds(new Vector3(0, 70, 0), new Vector3(400, 400, 400));
    public int Drawn { get; private set; }
    public int Lod { get; private set; }   // the finest detail level anyone was drawn at this frame
    public int Count => bodies.Length;

    public People(Sim sim, Vector3 sunDir, Layout L)
    {
        this.sim = sim;
        var found = new List<Body>();
        var files = Resources.LoadAll<TextAsset>("People");
        Array.Sort(files, (a, b) => string.CompareOrdinal(a.name, b.name));
        var template = Resources.Load<Material>("Materials/People");
        foreach (TextAsset file in files)
        {
            NativeArray<byte> d = file.GetData<byte>();
            if (d.Length < 24 || d[0] != 'C' || d[1] != 'T' || d[2] != 'P' || d[3] != '1') continue;   // the licence note sits in the same folder
            found.Add(Load(file.name, d, template, sunDir, L));
        }
        foreach (TextAsset file in files) Resources.UnloadAsset(file);   // the meshes and motions are on the graphics card now; a browser tab never gives memory back otherwise
        bodies = found.ToArray();
        Tower.Check(bodies.Length > 0, "no baked people in Resources/People");

        int n = sim.n;
        body = new byte[n]; clip = new byte[n]; last = new byte[n];
        size = new float[n]; t = new float[n]; lastT = new float[n]; fade = new float[n]; shade = new Vector4[n]; dye = new float[n];
        var adults = new List<int>(); var children = new List<int>();
        for (int b = 0; b < bodies.Length; b++) (bodies[b].child ? children : adults).Add(b);
        if (adults.Count == 0) adults = children;
        // Who wears what. Each walking loop (a floor, the roof, a plaza band), and the rest together, deals bodies from a shuffled deck: a face
        // comes round again on a floor only when every body has been out once. The simulation makes people a loop at a time, so the deck starts
        // afresh whenever the loop they were put on changes (not the loop they are on now: by this point a few are already in a lift).
        var r = new Rng(23);
        var deck = new List<int>(); var kids = new List<int>();
        var turned = new float[bodies.Length];   // the turn of the colour wheel the last wearer of each body on this loop got
        int loop = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            if (sim.Born(i) != loop) { loop = sim.Born(i); deck.Clear(); kids.Clear(); for (int b = 0; b < turned.Length; b++) turned[b] = -1; }
            bool kid = children.Count > 0 && r.Next() < 0.05;
            int mine = Deal(kid ? kids : deck, kid ? children : adults, ref r);
            body[i] = (byte)mine;
            bodies[mine].wearers++;
            size[i] = 0.94f + (float)r.Next() * 0.12f;
            if (kid) sim.speed[i] *= 0.8f;   // shorter legs
            // a little lighter or darker, a little warmer or cooler
            float light = 0.84f + (float)r.Next() * 0.24f, warm = ((float)r.Next() - 0.5f) * 0.08f;
            // Clothes: their colours are turned round the colour wheel by the wearer's own amount. The first wearer of a body on a loop gets
            // any turn; the next gets one at least a third of the wheel on from the last, so the same face on the same floor is dressed differently.
            float turn = turned[mine] < 0 ? (float)r.Next() : turned[mine] + 0.3f + 0.4f * (float)r.Next();
            turned[mine] = turn -= Mathf.Floor(turn);
            shade[i] = new Vector4(light * (1 + warm), light, light * (1 - warm), turn * 2 * Mathf.PI);
            dye[i] = (float)r.Next() * 2 * Mathf.PI;   // greys, blacks and whites have no colour to turn: they take a tint of this instead
            t[i] = (float)r.Next(); fade[i] = 1; clip[i] = last[i] = (byte)Wanted(i);
        }
        foreach (Body b in bodies)
        {
            // shortcut: one draw call per body, so one body can dress at most 1023 people; split the call if a bigger crowd needs it
            Tower.Check(b.wearers <= BATCH, "more people wear one body than one draw call takes");
            int room = Mathf.Clamp(b.wearers, 1, BATCH), levels = b.lods.Length;
            b.props = new MaterialPropertyBlock[levels]; b.at = new Matrix4x4[levels][]; b.anim = new Vector4[levels][]; b.shade = new Vector4[levels][]; b.drawn = new int[levels];
            for (int l = 0; l < levels; l++) { b.props[l] = new MaterialPropertyBlock(); b.at[l] = new Matrix4x4[room]; b.anim[l] = new Vector4[room]; b.shade[l] = new Vector4[room]; }
        }

        // A soft dark spot under each person, in place of real shadows.
        blob = new Mesh();
        blob.SetVertices(new[] { new Vector3(-0.5f, 0.05f, -0.5f), new Vector3(-0.5f, 0.05f, 0.5f), new Vector3(0.5f, 0.05f, 0.5f), new Vector3(0.5f, 0.05f, -0.5f) });
        blob.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) });
        blob.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        blobMaterial = new Material(Resources.Load<Material>("Materials/Blob")) { enableInstancing = true };
        blobAt = new Matrix4x4[n];
    }

    // The next body off a deck. An empty deck is refilled with every body in the pool and shuffled; people in uniform or sports kit go into
    // one deck in five, so a floor is mostly people in their own clothes.
    int Deal(List<int> deck, List<int> pool, ref Rng r)
    {
        if (deck.Count == 0)
        {
            foreach (int b in pool) if (!bodies[b].rare || r.Next() < 0.2) deck.Add(b);
            if (deck.Count == 0) deck.AddRange(pool);
            for (int k = deck.Count - 1; k > 0; k--) { int j = (int)(r.Next() * (k + 1)); (deck[k], deck[j]) = (deck[j], deck[k]); }
        }
        int top = deck[deck.Count - 1];
        deck.RemoveAt(deck.Count - 1);
        return top;
    }

    // One baked body. The file: a header, the clips, a 3 x 4 matrix for every bone in every sample (half floats), then the detail levels.
    static Body Load(string name, NativeArray<byte> d, Material template, Vector3 sunDir, Layout L)
    {
        var words = d.GetSubArray(0, 24).Reinterpret<int>(1);
        int bones = words[1], lods = words[2], clips = words[3], rows = words[4], at = 24;
        Tower.Check(bones == BONES && clips > PHONE, name + " was baked for another skeleton or clip list");
        // the library's everyday people are named Female_, Male_ and Business_; the rest are in uniform or sports kit
        var b = new Body { clips = new Clip[clips], lods = new Mesh[lods], child = name.Contains("Child"), rare = !(name.StartsWith("Female_") || name.StartsWith("Male_") || name.StartsWith("Business_")) };
        for (int c = 0; c < clips; c++, at += 32)
        {
            var ints = d.GetSubArray(at + 16, 8).Reinterpret<int>(1);
            var floats = d.GetSubArray(at + 24, 8).Reinterpret<float>(1);
            b.clips[c] = new Clip { start = ints[0], count = ints[1], seconds = floats[0], speed = floats[1] };
        }
        // the motion texture: one row per sample, three texels (the rows of a 3 x 4 matrix) per bone
        var motion = new Texture2D(BONES * 3, rows, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        int size = rows * BONES * 3 * 8;
        motion.SetPixelData(d.GetSubArray(at, size), 0);
        motion.Apply(false, true);
        at += size;

        for (int l = 0; l < lods; l++)
        {
            var count = d.GetSubArray(at, 8).Reinterpret<int>(1);
            int v = count[0], n = count[1];
            at += 8;
            var mesh = new Mesh { name = name + " " + l };
            mesh.SetVertices(d.GetSubArray(at, v * 12).Reinterpret<Vector3>(1)); at += v * 12;
            mesh.SetNormals(d.GetSubArray(at, v * 12).Reinterpret<Vector3>(1)); at += v * 12;
            mesh.SetUVs(0, d.GetSubArray(at, v * 8).Reinterpret<Vector2>(1)); at += v * 8;
            // which four bones move each vertex and by how much: they ride in two spare texture coordinate slots
            var which = new Vector4[v]; var weight = new Vector4[v];
            for (int k = 0; k < v; k++)
            {
                int o = at + k * 4, w = o + v * 4;
                which[k] = new Vector4(d[o], d[o + 1], d[o + 2], d[o + 3]);
                weight[k] = new Vector4(d[w], d[w + 1], d[w + 2], d[w + 3]) / 255f;
            }
            at += v * 8;
            mesh.SetUVs(1, which); mesh.SetUVs(2, weight);
            mesh.SetIndices(d.GetSubArray(at, n * 2).Reinterpret<ushort>(1), MeshTopology.Triangles, 0, false);
            at += n * 2; at += (4 - at % 4) % 4;
            mesh.UploadMeshData(true);
            b.lods[l] = mesh;
        }
        Tower.Check(at == d.Length, name + " did not read to its end");

        b.material = new Material(template) { name = name, mainTexture = Resources.Load<Texture2D>("People/" + name), enableInstancing = true };
        b.material.SetTexture("_Bones", motion);
        Tower.Light(b.material, sunDir, L);
        return b;
    }

    // The clip a person's state asks for.
    int Wanted(int i)
    {
        if (sim.move[i] > 0.5f) return WALK;
        switch (sim.pose[i])
        {
            case Sim.EAT: return DRINK;
            case Sim.TALK: return TALK;
            case Sim.WAVE: return WAVE;
            case Sim.HANDS_UP: return CHEER;
        }
        // some of those waiting in a queue, or stopped with nothing to do, read their phone
        int st = sim.state[i];
        return (st == Sim.QUEUED || (st == Sim.STANDING && sim.face[i] == 0)) && i % 3 == 0 ? PHONE : IDLE;
    }

    // The person a ray from the camera lands on, the nearest one within `reach` metres who is free to answer, or -1. `hidden` says whether
    // the tower stands between the camera and a point. Each person is a standing cylinder: the ray meets its side, or its top from above.
    public int Pick(Ray ray, float reach, Func<Vector3, Vector3, bool> hidden)
    {
        const float WIDE = 0.33f;
        Vector3 o = ray.origin, d = ray.direction;
        float a = d.x * d.x + d.z * d.z, nearest = reach;
        int best = -1;
        for (int i = 0; i < sim.n; i++)
        {
            if (!sim.Greets(i)) continue;
            float px = sim.x[i] - o.x, py = sim.y[i] - o.y, pz = -sim.z[i] - o.z, tall = (bodies[body[i]].child ? 1.3f : 1.8f) * size[i];
            float along = px * d.x + (py + tall / 2) * d.y + pz * d.z;
            if (along <= 0 || along > nearest + 1) continue;
            float b = px * d.x + pz * d.z, disc = b * b - a * (px * px + pz * pz - WIDE * WIDE), t = -1;
            if (a > 1e-6f && disc >= 0)
            {
                float side = (b - Mathf.Sqrt(disc)) / a, up = side * d.y - py;
                if (side > 0 && up >= 0 && up <= tall) t = side;
            }
            if (t < 0 && d.y < -1e-6f)
            {
                float cap = (py + tall) / d.y, cx = cap * d.x - px, cz = cap * d.z - pz;
                if (cap > 0 && cx * cx + cz * cz <= WIDE * WIDE) t = cap;
            }
            if (t > 0 && t < nearest && !hidden(o, o + d * t)) { nearest = t; best = i; }
        }
        return best;
    }

    // Moves everyone's motion on by dt and draws those in view, each at the detail their size on screen asks for. `hot` is the person under
    // the pointer, drawn lit up, or -1.
    public void Draw(float dt, Camera cam, int hot, bool calm)
    {
        Transform ct = cam.transform;
        Vector3 eye = ct.position, right = ct.right, up = ct.up, ahead = ct.forward;
        float tanH = Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2), tanW = tanH * cam.aspect;
        float scale = Screen.height / (2 * tanH);   // the pixels a metre takes on screen, one metre from the camera
        int levels = bodies[0].lods.Length, finest = levels - 1;
        foreach (Body b in bodies) Array.Clear(b.drawn, 0, levels);
        int blobs = 0;

        for (int i = 0; i < sim.n; i++)
        {
            Body b = bodies[body[i]];
            int want = Wanted(i);
            if (want != clip[i])
            {
                last[i] = clip[i]; lastT[i] = t[i]; clip[i] = (byte)want; fade[i] = calm ? 1 : 0;
                if (want != WALK) t[i] = 0;   // a gesture starts at its beginning; a walk picks up wherever the legs were
            }
            Clip c = b.clips[clip[i]];
            // a walk is played at the pace that puts the feet down where the ground passes, slower when someone ahead holds them up
            float rate = clip[i] == WALK ? Mathf.Clamp(sim.pace[i] / (c.speed * size[i]), 0.35f, 1.8f) : 1;
            t[i] += dt * rate / c.seconds; t[i] -= Mathf.Floor(t[i]);
            if (fade[i] < 1) { fade[i] = Mathf.Min(1, fade[i] + dt / FADE); Clip o = b.clips[last[i]]; lastT[i] += dt / o.seconds; lastT[i] -= Mathf.Floor(lastT[i]); }

            float x = sim.x[i], y = sim.y[i], z = -sim.z[i], s = size[i];
            float rx = x - eye.x, ry = y - eye.y, rz = z - eye.z;
            float sx = rx * right.x + ry * right.y + rz * right.z, sy = rx * up.x + ry * up.y + rz * up.z, sz = rx * ahead.x + ry * ahead.y + rz * ahead.z;
            if (sz < 0.2f || Mathf.Abs(sx) > sz * tanW + 1.5f || sy > sz * tanH + 0.5f || sy < -sz * tanH - 2.4f) continue;
            float metre = scale / sz;
            int lod = Mathf.Min(metre > 150 ? 0 : metre > 60 ? 1 : metre > 20 ? 2 : 3, levels - 1);   // full detail once a person is about 260 pixels tall
            if (b.drawn[lod] >= b.at[lod].Length) continue;
            if (lod < finest) finest = lod;

            // Which two rows of the motion texture to blend. Easing between clips: the nearest sample of each. Otherwise: the two samples either
            // side of now, so 15 samples a second still moves smoothly; from far away the nearest one alone is enough.
            float f = t[i] * c.count, rowA, rowB, mix;
            if (fade[i] < 1)
            {
                Clip o = b.clips[last[i]];
                float e = fade[i] * fade[i] * (3 - 2 * fade[i]);
                rowA = c.start + (int)(f + 0.5f) % c.count; rowB = o.start + (int)(lastT[i] * o.count + 0.5f) % o.count; mix = 1 - e;
            }
            else if (lod >= 2) { rowA = rowB = c.start + (int)(f + 0.5f) % c.count; mix = 0; }
            else { int f0 = (int)f % c.count; rowA = c.start + f0; rowB = c.start + (f0 + 1) % c.count; mix = f - Mathf.Floor(f); }

            // the simulation's heading h faces (sin h, cos h) with z toward the viewer; Unity's z runs the other way, so the turn is pi - h
            float turn = Mathf.PI - sim.head[i], cs = Mathf.Cos(turn) * s, sn = Mathf.Sin(turn) * s;
            int k = b.drawn[lod]++;
            b.at[lod][k] = new Matrix4x4(new Vector4(cs, 0, -sn, 0), new Vector4(0, s, 0, 0), new Vector4(sn, 0, cs, 0), new Vector4(x, y, z, 1));
            b.anim[lod][k] = new Vector4(rowA, rowB, i == hot ? mix + 2 : mix, dye[i]);   // two added to the blend marks the one under the pointer
            b.shade[lod][k] = shade[i];
            blobAt[blobs++] = Matrix4x4.Translate(new Vector3(x, y, z));
        }

        Drawn = blobs; Lod = finest;
        foreach (Body b in bodies)
            for (int l = 0; l < levels; l++)
            {
                if (b.drawn[l] == 0) continue;
                b.props[l].SetVectorArray(AnimId, b.anim[l]); b.props[l].SetVectorArray(ShadeId, b.shade[l]);
                var rp = new RenderParams(b.material) { matProps = b.props[l], worldBounds = everywhere, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderMeshInstanced(rp, b.lods[l], 0, b.at[l], b.drawn[l]);
            }
        var spots = new RenderParams(blobMaterial) { worldBounds = everywhere, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        for (int start = 0; start < blobs; start += BATCH) Graphics.RenderMeshInstanced(spots, blob, 0, blobAt, Mathf.Min(BATCH, blobs - start), start);
    }
}
