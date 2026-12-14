using System;
using System.Collections.Generic;

// The simulation: who is where and what they are doing. It is the browser version's oct.js, crowd.js and lift code carried over, and it works in
// that version's coordinates (z toward the viewer). Nothing here draws; the drawing code turns these numbers into Unity's when it reads them.

[Serializable] public class Floor { public float y, core, edge; public bool terrace, food; }
[Serializable] public class Roof { public float y, edge; }
[Serializable] public class Seat { public float x, y, z, heading; }
// `taken` counts everyone bound for this stop's queue, and `line` those who have reached it: a place in line is given on arrival.
[Serializable] public class Dock { public int level; public float y, mouth; [NonSerialized] public int ring, taken, line; [NonSerialized] public float off, u, uIn, x, z; }
[Serializable] public class Car
{
    public float x, z, door; public Dock[] docks;
    // `open` is true while the cabin waits at a stop; `busy` counts people stepping in or out, and `seats` is a bit per taken place.
    // `leaving` counts those stepping out: nobody steps in until they are clear.
    [NonSerialized] public float y, wait; [NonSerialized] public int at, dir, busy, leaving, seats; [NonSerialized] public bool open;
}
[Serializable] public class Layout
{
    public Roof roof; public Floor[] floors; public Car[] cars; public Seat[] seats;
    public float[] sunDir, sun, sky, ground, haze, street, roofing, wallA, wallB, glassA, glassB, lamp;
}

// Every outline in the tower (cores, floor edges, railings, walking lanes) is one octagon pushed outward by `off` metres.
public static class Oct
{
    public const float WALK = 3.6f;   // covered walkway width
    static readonly int[] SX = { 1, 1, 1, -1, -1, -1, -1, 1 }, CX = { 0, 0, 1, 1, 0, 0, 1, 1 };
    static readonly int[] SZ = { -1, 1, 1, 1, 1, -1, -1, -1 }, CZ = { 1, 1, 0, 0, 1, 1, 0, 0 };
    const float R = 0.70710678f;
    // Unit direction of edge k (corner k to corner k+1). The outward normal is (DZ, -DX).
    public static readonly float[] DX = { 0, -R, -1, -R, 0, R, 1, R };
    public static readonly float[] DZ = { 1, R, 0, -R, -1, -R, 0, R };

    public static float Cut(float off) => 2.5f + off * (2f - 1.41421356f);
    public static float CornerX(int k, float off) => SX[k] * (12.5f + off - CX[k] * Cut(off));
    public static float CornerZ(int k, float off) => SZ[k] * (7.5f + off - CZ[k] * Cut(off));

    // Fills `cum` (nine numbers) with where each corner sits along the loop, 0 to 1, and returns the loop's length in metres.
    public static float Loop(float off, float[] cum)
    {
        cum[0] = 0;
        for (int k = 0; k < 8; k++)
        {
            int j = (k + 1) & 7;
            float dx = CornerX(j, off) - CornerX(k, off), dz = CornerZ(j, off) - CornerZ(k, off);
            cum[k + 1] = cum[k] + (float)Math.Sqrt(dx * dx + dz * dz);
        }
        float len = cum[8];
        for (int k = 0; k < 9; k++) cum[k] /= len;
        return len;
    }

    // The point at loop position u (0 to 1) on the octagon at `off`, and which edge it is on.
    public static void Locate(float[] cum, float u, float off, out float x, out float z, out int k)
    {
        k = 0;
        while (k < 7 && u >= cum[k + 1]) k++;
        float t = (u - cum[k]) / (cum[k + 1] - cum[k]);
        int j = (k + 1) & 7;
        float ax = CornerX(k, off), az = CornerZ(k, off);
        x = ax + (CornerX(j, off) - ax) * t;
        z = az + (CornerZ(j, off) - az) * t;
    }
}

// Seeded random numbers, so the tower fills the same way on every load.
public struct Rng
{
    uint a;
    public Rng(uint seed) { a = seed; }
    public double Next()
    {
        unchecked
        {
            a += 0x6D2B79F5u;
            uint t = (a ^ (a >> 15)) * (1u | a);
            t = (t + (t ^ (t >> 7)) * (61u | t)) ^ t;
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }
}

public class Sim
{
    // What a person is doing. The first three happen on a floor's loop; the rest are a trip by lift, or a place at a roof table.
    public const int WALKING = 0, SEEKING = 1, STANDING = 2, RIDING = 3, TO_BRIDGE = 4, TO_QUEUE = 5, QUEUED = 6, BOARDING = 7, ALIGHTING = 8, FROM_LIFT = 9, DINING = 10;
    // What their arms are doing.
    public const int WAVE = 1, HANDS_UP = 2, EAT = 3, TALK = 4;
    // A cabin holds six, in two rows; five can wait at one stop, in a line along the bridge.
    const int CABIN = 6, QUEUE = 5;
    static readonly float[] SEAT_X = { -0.9f, 0, 0.9f, -0.9f, 0, 0.9f }, SEAT_Z = { -0.6f, -0.6f, -0.6f, 0.6f, 0.6f, 0.6f };
    const float PI = 3.14159265f;
    // Keeping people out of each other. BODY is how close two people's middles come when there is room (shoulder to shoulder); squeezing past
    // in a tight spot they turn a shoulder and come as close as TIGHT, and anyone nearer than that is eased apart. A walker looks REACH metres
    // ahead. Everyone on foot is filed each frame in a grid of CELL metre squares, a layer per loop.
    const float BODY = 0.45f, TIGHT = 0.34f, REACH = 2.2f, CELL = 2f;
    const int CELLS = 64, STRIPS = 16;

    // A walking loop, measured out from the core: people keep between `inner` and `outer`. Each direction has its own lane either side of
    // `mid`, a body's width apart, so the two streams never meet; `laneLo` and `laneHi` are the lanes' far edges. Beside the lanes there may be
    // a row at the shop counters (inner side) and one at the rail (outer side), and that is where people stop: nobody stands in a lane.
    class Ring
    {
        public float y, inner, outer, mid, laneLo, laneHi, density, len; public bool counters, rail, food; public int count;
        public float[] cum = new float[9];
        public List<(Dock d, int ci, int di)> docks;
    }

    public readonly int n;
    public readonly Car[] cars;
    public string firstTrip;   // set once, when someone first rides from one level and steps back onto a floor at another
    // read by whatever draws the crowd: a place and heading for everyone, how much they are walking (0 to 1), their pace, their gesture and state
    public readonly float[] x, y, z, head, move, speed;
    public readonly float[] pace;   // how fast each is moving right now, metres a second: less than `speed` when someone is in their way
    public readonly byte[] state, pose;
    public readonly sbyte[] face;

    readonly Ring[] rings;
    readonly float[] outward = new float[8];
    readonly byte[] ring, car, dock, spot;
    readonly sbyte[] dir, origin;
    readonly float[] u, off, goal, timer, poseT, look, fx, fy, fz, vx, vz, held, left;
    readonly int[] cell, next;   // the grid: the first person in each square, and the next in the same square; both plus one, 0 for none
    readonly float[] stripLo = new float[STRIPS], stripHi = new float[STRIPS];   // the strips of walkway other people put out of bounds
    float limit, steer, nudgeAlong, nudgeAcross; bool crowded, settling;         // what Look() found
    readonly Random rand;      // every choice made while the crowd runs; the same seed plays the same crowd again
    readonly byte[] born;      // the loop each person was put on at the start
    int trips;

    float Rand() => (float)rand.NextDouble();
    static int Free(int taken, int size) { for (int k = 0; k < size; k++) if ((taken >> k & 1) == 0) return k; return -1; }
    // Keep-right traffic: one direction takes the outer lane, the other the inner one.
    float Lane(Ring R, int d) => d > 0 ? R.mid + BODY / 2 + Rand() * (R.laneHi - R.mid - BODY / 2) : R.laneLo + Rand() * (R.mid - BODY / 2 - R.laneLo);
    // A place in the row beside someone's own lane, where they can stop. On a loop with no row on their side they stop where they are if their
    // half is wide enough to walk round them; otherwise there is nowhere, and the answer is -1.
    float Row(Ring R, int i, float jitter)
    {
        if (dir[i] < 0) return R.counters ? R.inner + jitter * 0.1f : R.mid - R.inner > 1.2f ? off[i] : -1;
        return R.rail ? R.outer - jitter * 0.1f : R.outer - R.mid > 1.2f ? off[i] : -1;
    }

    // The loop someone is walking, or -1 while they ride, queue or sit.
    public int Born(int i) => born[i];

    public Sim(Layout L, int seed)
    {
        rand = new Random(seed);
        cars = L.cars;
        foreach (Car c in cars) { c.wait = 2; c.dir = 1; c.open = true; }
        Floor[] floors = L.floors;
        // The heading that faces out over the rail, for each octagon edge.
        for (int k = 0; k < 8; k++) outward[k] = (float)Math.Atan2(Oct.DZ[k], -Oct.DX[k]);

        // Where people walk: one loop per tower floor, one round the roof outside its tables, and a broad band on the plaza beyond the lift shafts.
        var list = new List<Ring>();
        for (int level = 0; level < floors.Length; level++)
        {
            Floor f = floors[level];
            list.Add(new Ring
            {
                // from the shop counters out to the rail; on a terrace only as far as the stalls and benches, and the ground floor has no rail
                y = f.y, inner = f.core + 0.5f, outer = f.terrace ? f.core + Oct.WALK + 0.4f : level > 0 ? f.edge - 1.1f : f.core + Oct.WALK - 0.9f,   // the ground floor stops a body short of the lift queues' end
                counters = true, rail = level > 0, density = 1.25f, food = f.food,
            });
        }
        list.Add(new Ring { y = L.roof.y, inner = 2.0f, outer = L.roof.edge - 0.3f, rail = true, density = 0.6f });
        float b = floors[0].edge;
        // the strip between the tower and the lift shafts is left to the ground floor's lift queues
        list.Add(new Ring { y = 0, inner = b + 7.6f, outer = b + 17.4f, density = 1.9f });
        rings = list.ToArray();
        int total = cars.Length * 2 + L.seats.Length;
        foreach (Ring R in rings)
        {
            // the lanes leave a body's width clear of each row
            R.laneLo = R.inner + (R.counters ? BODY + 0.1f : 0); R.laneHi = R.outer - (R.rail ? BODY + 0.1f : 0); R.mid = (R.laneLo + R.laneHi) / 2;
            Check(R.mid - BODY / 2 >= R.laneLo, "a walkway is too narrow for two lanes");
            R.len = Oct.Loop(R.mid, R.cum); R.count = (int)Math.Floor(R.len * R.density + 0.5f); total += R.count;
        }
        n = total;

        // Tie each lift stop to the loop it lands on: a stop at level L meets that floor's loop, and the roof's comes right after the floors.
        // `u` and `off` say where on the loop people rejoin it, and (x, z) is that same spot in the world: in line with the side of the bridge
        // people leave by, no further out than the outer lane, so they come in along the strip kept clear and not across the terrace's stalls.
        // `uIn` is where those bound for the lift step off the loop, in line with the bridge's other side, where the queue stands.
        for (int ci = 0; ci < cars.Length; ci++)
        {
            Car c = cars[ci];
            for (int di = 0; di < c.docks.Length; di++)
            {
                Dock d = c.docks[di];
                d.ring = d.level;
                Ring R = rings[d.ring];
                d.off = Math.Min(Math.Abs(d.mouth) - 12.5f, R.laneHi);
                float jx = Math.Sign(d.mouth) * (12.5f + d.off), side = Math.Sign(c.x) * 0.55f, best = float.MaxValue, bestIn = float.MaxValue;
                for (int k = 0; k < 4000; k++)
                {
                    Oct.Locate(R.cum, k / 4000f, d.off, out float ax, out float az, out _);
                    float far = (ax - jx) * (ax - jx) + (az - c.z + side) * (az - c.z + side), farIn = (ax - jx) * (ax - jx) + (az - c.z - side) * (az - c.z - side);
                    if (far < best) { best = far; d.u = k / 4000f; d.x = ax; d.z = az; }
                    if (farIn < bestIn) { bestIn = farIn; d.uIn = k / 4000f; }
                }
                Check(best < 0.04f && bestIn < 0.04f, "a lift stop does not meet its floor");
                (R.docks ??= new List<(Dock, int, int)>()).Add((d, ci, di));
            }
        }

        x = new float[n]; y = new float[n]; z = new float[n]; head = new float[n]; move = new float[n]; speed = new float[n];
        state = new byte[n]; pose = new byte[n]; face = new sbyte[n];
        ring = new byte[n]; car = new byte[n]; dock = new byte[n]; spot = new byte[n]; dir = new sbyte[n]; origin = new sbyte[n];
        u = new float[n]; off = new float[n]; goal = new float[n]; timer = new float[n]; poseT = new float[n]; look = new float[n];
        fx = new float[n]; fy = new float[n]; fz = new float[n]; vx = new float[n]; vz = new float[n]; pace = new float[n]; held = new float[n]; left = new float[n];
        cell = new int[rings.Length * CELLS * CELLS]; next = new int[n];
        Check(rings.Length < 256 && floors.Length < 128, "too many floors for the byte fields");

        var r = new Rng(11);
        int i = 0;
        for (int index = 0; index < rings.Length; index++)
        {
            Ring R = rings[index];
            for (int j = 0; j < R.count; j++, i++)
            {
                ring[i] = (byte)index; u[i] = (float)r.Next(); dir[i] = (sbyte)(r.Next() < 0.5 ? 1 : -1); speed[i] = 0.9f + (float)r.Next() * 0.8f;
                off[i] = goal[i] = Lane(R, dir[i]);
                // about a quarter start out standing in the row beside their lane: at a counter, at the rail, or just stopped there
                double k = r.Next();
                float row = Row(R, i, (float)r.Next());
                if (k < 0.27 && row >= 0)
                {
                    state[i] = STANDING; off[i] = row;
                    if (k < 0.21 && (dir[i] < 0 ? R.counters : R.rail)) { face[i] = dir[i]; if (dir[i] < 0 && R.food) pose[i] = EAT; }
                }
                timer[i] = poseT[i] = (float)r.Next() * 14; head[i] = (float)r.Next() * 6.28f; move[i] = state[i] == STANDING ? 0 : 1;
                origin[i] = -1;
            }
        }
        // two riders start in each cabin, bound for the first stop up
        for (int ci = 0; ci < cars.Length; ci++)
            foreach (int seat in new[] { 0, 4 })
            {
                state[i] = RIDING; car[i] = (byte)ci; dock[i] = 1; spot[i] = (byte)seat; cars[ci].seats |= 1 << seat;
                speed[i] = 0.9f + (float)r.Next() * 0.8f; head[i] = (float)r.Next() * 6.28f; origin[i] = -1; i++;
            }
        foreach (Seat s in L.seats) { state[i] = DINING; fx[i] = s.x; fy[i] = s.y; fz[i] = s.z; head[i] = s.heading; timer[i] = (float)r.Next() * 5; speed[i] = 1; origin[i] = -1; i++; }
        Check(i == n, "the crowd was counted wrong");
        Update(0);   // everyone gets a place before the first frame is drawn
        // They were dropped at random, so some stand inside each other: six seconds or more of walking with everyone, standing or not, easing
        // apart, until nobody is inside anybody (twenty seconds at the most).
        born = (byte[])ring.Clone();
        settling = true;
        for (int k = 0; k < 1200 && (k < 360 || k % 60 != 0 || Touching() > 0); k++) Update(1 / 60f);
        settling = false;
        Check(Touching() == 0, "people start out standing inside each other");
    }

    int Slot(float v) => Math.Clamp((int)Math.Floor(v / CELL) + CELLS / 2, 0, CELLS - 1);
    int Layer(int i) { int st = state[i]; return st == RIDING || st == DINING ? -1 : st <= STANDING ? ring[i] : cars[car[i]].docks[dock[i]].ring; }
    // Someone who will step aside too: a walker (and, while the crowd settles at the start, anyone on a loop).
    bool Yields(int j) => state[j] < STANDING || (settling && state[j] == STANDING);

    // Files everyone on foot in the grid by where they are now. Those sitting at a table or in a cabin are left out: nobody walks there.
    void File()
    {
        Array.Clear(cell, 0, cell.Length);
        for (int i = 0; i < n; i++)
        {
            int layer = Layer(i);
            if (layer < 0) continue;
            int c = (layer * CELLS + Slot(z[i])) * CELLS + Slot(x[i]);
            next[i] = cell[c]; cell[c] = i + 1;
        }
    }

    // How many people have someone else's middle within a forearm of their own, which on screen is two bodies in one place. The check script
    // wants zero.
    public int Touching()
    {
        File();
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            int layer = Layer(i);
            if (layer < 0) continue;
            int cx = Slot(x[i]), cz = Slot(z[i]);
            bool hit = false;
            for (int gz = Math.Max(cz - 1, 0); gz <= Math.Min(cz + 1, CELLS - 1) && !hit; gz++)
                for (int gx = Math.Max(cx - 1, 0); gx <= Math.Min(cx + 1, CELLS - 1) && !hit; gx++)
                    for (int j = cell[(layer * CELLS + gz) * CELLS + gx] - 1; j >= 0 && !hit; j = next[j] - 1)
                        hit = j != i && (x[j] - x[i]) * (x[j] - x[i]) + (z[j] - z[i]) * (z[j] - z[i]) < 0.25f * 0.25f;
            if (hit) count++;
        }
        return count;
    }

    // What the people near a walker ask of them. (ex, ez) is the way the walker is going, (ox, oz) the outward side of their walkway, `fast`
    // the pace they would like, `room` how close they will pass someone just now, `see` how far ahead they plan their way round people, and
    // `lo` to `hi` the part of the walkway that is theirs.
    // Anyone they are catching up, meeting, or level with puts a strip of the walkway out of bounds; `steer` is the free spot nearest their
    // lane. Also sets `limit` (the most they may walk at without running into whoever is in their way), `nudgeAlong` and `nudgeAcross`
    // (metres that ease apart two people who have ended up too close) and `crowded` (someone stands within a body's width: no place to stop).
    void Look(int i, float px, float pz, float ex, float ez, float ox, float oz, float fast, float room, float see, float lo, float hi)
    {
        limit = fast; steer = off[i]; nudgeAlong = nudgeAcross = 0; crowded = false;
        int layer = ring[i], cx = Slot(px), cz = Slot(pz), strips = 0;
        for (int gz = Math.Max(cz - 1, 0); gz <= Math.Min(cz + 1, CELLS - 1); gz++)
            for (int gx = Math.Max(cx - 1, 0); gx <= Math.Min(cx + 1, CELLS - 1); gx++)
                for (int j = cell[(layer * CELLS + gz) * CELLS + gx] - 1; j >= 0; j = next[j] - 1)
                {
                    if (j == i) continue;
                    float dx = x[j] - px, dz = z[j] - pz, far2 = dx * dx + dz * dz;
                    if (far2 > 9) continue;
                    float ahead = dx * ex + dz * ez, side = dx * ox + dz * oz;
                    if (far2 < TIGHT * TIGHT)
                    {
                        // too close: ease apart. Someone standing, or on their way to a lift, holds their ground and the walker gives all of it.
                        float far = (float)Math.Sqrt(far2), give = (TIGHT - far) * (Yields(j) ? 0.5f : 1);
                        if (far < 0.001f) { side = i < j ? 1 : -1; ahead = 0; far = 1; }   // exactly on top of each other: one goes each way
                        nudgeAlong -= ahead / far * give; nudgeAcross -= side / far * give;
                    }
                    if (far2 < (BODY + 0.1f) * (BODY + 0.1f) && !Yields(j)) crowded = true;   // walkers passing by do not count: they move on
                    if (fast <= 0 || ahead <= -BODY || ahead > REACH) continue;
                    float theirs = vx[j] * ex + vz[j] * ez;   // how fast they move the way I am going
                    bool front = ahead > 0.05f;
                    if (front && theirs >= fast - 0.05f) continue;   // in front and pulling away
                    if (ahead <= see && strips < STRIPS) { stripLo[strips] = off[i] + side - room; stripHi[strips++] = off[i] + side + room; }
                    if (!front || Math.Abs(side) >= room) continue;
                    // Round a corner two people going the same way can each see the other as in front. The one further round the loop is the
                    // one in front, and does not wait for the other.
                    if (state[j] < STANDING && dir[j] == dir[i])
                    {
                        float on = u[j] - u[i];
                        on = (on - (float)Math.Round(on)) * dir[i];
                        if (on < 0 || (on == 0 && j > i)) continue;
                    }
                    // still in my way: come no closer than a short step behind them
                    limit = Math.Min(limit, Math.Max(theirs, 0) + Math.Max(ahead - BODY - 0.15f, 0) * 2.5f);
                }
        if (fast <= 0) return;
        // The free spot to make for: my lane if it is clear, else the nearest edge of a strip, counting a move across the walkway against it
        // so the choice does not flip from one side of someone to the other.
        lo = Math.Min(lo, off[i]); hi = Math.Max(hi, off[i]);   // wherever they are now is theirs to stand on
        float want = Math.Clamp(goal[i], lo, hi), best = float.MaxValue;
        for (int c = -1; c < strips * 2; c++)
        {
            float at = c < 0 ? want : (c & 1) == 0 ? stripLo[c >> 1] - 0.01f : stripHi[c >> 1] + 0.01f;
            if (c >= 0 && (at < lo || at > hi)) continue;   // a strip's edge outside my part of the walkway is no use
            bool free = true;
            for (int k = 0; k < strips && free; k++) free = at <= stripLo[k] || at >= stripHi[k];
            float cost = Math.Abs(at - want) + 0.3f * Math.Abs(at - off[i]);
            if (free && cost < best) { best = cost; steer = at; }
        }
    }

    // Someone on a leg of a lift trip waits rather than step into a person standing in the way, or into anyone further along the same way.
    // On the way in, anyone in the queue is ahead of anyone still walking to its end, and within the queue whoever is nearer the door; on the
    // way out, whoever is nearer the floor. That order has no ties, so two people can never each wait for the other, and a queue stands in
    // the order people reached it. Someone leaving the loop for the bridge also lets by any walker on the move (one standing still may be
    // waiting for them, so they do not wait for those). Someone stepping into the cabin waits only for others doing the
    // same, never for the queue, or a full cabin could be held at its stop for good. (nx, nz) is where the step would put them, (dx, dz) the
    // way they are going.
    // shortcut: riders in their places are not in the grid, so people stepping in or out can brush through them; give the cabin real places to
    // stand if close-ups of the lifts need it
    bool Blocked(int i, int layer, float nx, float nz, float dx, float dz)
    {
        int si = state[i], cx = Slot(nx), cz = Slot(nz);
        for (int gz = Math.Max(cz - 1, 0); gz <= Math.Min(cz + 1, CELLS - 1); gz++)
            for (int gx = Math.Max(cx - 1, 0); gx <= Math.Min(cx + 1, CELLS - 1); gx++)
                for (int j = cell[(layer * CELLS + gz) * CELLS + gx] - 1; j >= 0; j = next[j] - 1)
                {
                    if (j == i) continue;
                    float ax = x[j] - nx, az = z[j] - nz;
                    if (ax * ax + az * az >= BODY * BODY || (x[j] - x[i]) * dx + (z[j] - z[i]) * dz <= 0) continue;
                    int sj = state[j];
                    if (sj < STANDING) { if (si == TO_BRIDGE && pace[j] > 0.2f) return true; continue; }   // leaving the loop, they let walkers by
                    if (si == BOARDING ? sj != BOARDING : car[j] != car[i] && sj != STANDING) continue;
                    if (sj == STANDING) return true;
                    if ((sj >= ALIGHTING) != (si >= ALIGHTING)) continue;   // going the other way, on the bridge's other side
                    float mine = Math.Abs(x[i]), theirs = Math.Abs(x[j]);
                    if (si >= ALIGHTING ? theirs < mine || (theirs == mine && j < i)
                        : sj == TO_BRIDGE && si == TO_BRIDGE ? left[j] < left[i] || (left[j] == left[i] && j < i)
                        : sj == TO_BRIDGE || si == TO_BRIDGE ? si == TO_BRIDGE
                        : theirs > mine || (theirs == mine && j < i)) return true;
                }
        return false;
    }

    // Nobody stops within a couple of steps of where a lift bridge meets the floor: that doorway is kept clear.
    bool Doorway(Ring R, float at)
    {
        if (R.docks != null)
            foreach (var k in R.docks) { float near = Math.Abs(at - k.d.u); if (Math.Min(near, 1 - near) * R.len < 1.5f) return true; }
        return false;
    }

    static void Check(bool ok, string what) { if (!ok) UnityEngine.Debug.LogError("Crowd Tower: " + what); }

    // A walker in the outer lane coming up to a lift stop may decide to ride, if its queue has room. They walk on along the lane's outer edge,
    // still a walker among walkers, and step off the loop where the queue's side of the bridge meets it: nobody cuts across a lane.
    bool TryLift(int i, Ring R, float dt)
    {
        if (dir[i] < 0) return false;
        foreach (var k in R.docks)
        {
            float ahead = k.d.uIn - u[i];
            ahead = (ahead - (float)Math.Floor(ahead)) * R.len;
            if (ahead < 1.5f || ahead > 4 || k.d.taken >= QUEUE || Rand() > dt * 0.12f) continue;
            k.d.taken++; car[i] = (byte)k.ci; dock[i] = (byte)k.di; state[i] = SEEKING; face[i] = 5; goal[i] = k.d.off;
            return true;
        }
        return false;
    }

    public bool Greets(int i) => state[i] <= STANDING || state[i] == DINING;

    // Someone the visitor picked out: they stop where they are, turn to the visitor (standing at (cx, cz)) and wave for a few seconds. People
    // riding, queueing or on their way to or from a lift are busy and carry on.
    public bool Greet(int i, float cx, float cz)
    {
        int st = state[i];
        if (!Greets(i)) return false;
        pose[i] = WAVE;
        if (st == DINING) { timer[i] = 3; return true; }
        if (st == SEEKING && face[i] == 5) cars[car[i]].docks[dock[i]].taken--;   // their place in the lift queue goes to someone else
        state[i] = STANDING; face[i] = 2; look[i] = (float)Math.Atan2(cx - x[i], cz - z[i]); poseT[i] = 3;
        timer[i] = Math.Max(st == STANDING ? timer[i] : 0, 3);
        return true;
    }

    // Stop and talk with someone walking the same way close by: the two step out of the lane into the row beside it and turn to each other.
    bool Chat(int i, Ring R)
    {
        for (int j = 0; j < n; j++)
        {
            if (j == i || state[j] != WALKING || ring[j] != ring[i] || dir[j] != dir[i]) continue;
            float dx = x[j] - x[i], dz = z[j] - z[i], far = dx * dx + dz * dz;
            if (far > 2.6f || far < BODY * BODY) continue;   // within 1.6 m, and not standing on each other
            float mine = Row(R, i, Rand()), theirs = Row(R, j, Rand()), t = 5 + Rand() * 9;
            if (mine < 0) return false;
            Stop(i, mine, (float)Math.Atan2(dx, dz), t); Stop(j, theirs, (float)Math.Atan2(-dx, -dz), t);
            return true;
        }
        return false;
    }
    void Stop(int who, float row, float toward, float t) { state[who] = SEEKING; goal[who] = row; face[who] = 4; look[who] = toward; timer[who] = t; }

    // Step out of the lane and stop for a moment, if there is somewhere to.
    void Pause(int i, Ring R)
    {
        float row = Row(R, i, Rand());
        if (row >= 0) { state[i] = SEEKING; goal[i] = row; face[i] = 3; }
    }

    public void Update(float dt)
    {
        foreach (Car c in cars)
        {
            c.wait -= dt;
            Check(c.busy >= 0, "more people left a lift doorway than entered it");
            c.open = c.wait > 0 || c.busy > 0;   // it waits five seconds at a stop, then for anyone still in the doorway
            if (c.open) continue;
            if (c.at + c.dir < 0 || c.at + c.dir >= c.docks.Length) c.dir = -c.dir;
            int next = c.at + c.dir;
            float to = c.docks[next].y, step = 7 * dt;
            if (Math.Abs(to - c.y) <= step) { c.y = to; c.at = next; c.wait = 5; c.open = true; }
            else c.y += Math.Sign(to - c.y) * step;
        }

        File();
        float cap = 1.5f * dt;   // the most a nudge moves anyone in one frame
        for (int i = 0; i < n; i++)
        {
            int st = state[i];
            float walking = 0, going = 0, want = head[i], px = fx[i], py = fy[i], pz = fz[i];
            if (st <= STANDING)
            {
                Ring R = rings[ring[i]];
                Oct.Locate(R.cum, u[i], off[i], out px, out pz, out int edge);
                float ex = Oct.DX[edge] * dir[i], ez = Oct.DZ[edge] * dir[i], ox = Oct.DZ[edge], oz = -Oct.DX[edge], drift = 0;
                // their own part of the walkway: the inner half one way round, the outer half the other
                float lo = dir[i] < 0 ? R.inner : R.mid + BODY / 2, hi = dir[i] < 0 ? R.mid - BODY / 2 : R.outer;
                // Someone turning back walks on the way they were going and edges over to the other lane when it has a gap, turning round as
                // they step into it. Nobody ever walks up a lane against the people in it.
                bool turning = st == WALKING && face[i] == 6;
                if (turning) { lo = R.inner; hi = R.outer; }
                if (st == STANDING)
                {
                    if ((timer[i] -= dt) <= 0) { state[i] = WALKING; goal[i] = Lane(R, dir[i]); pose[i] = 0; }
                    else if ((poseT[i] -= dt) <= 0) pose[i] = 0;
                    if (settling)
                    {
                        Look(i, px, pz, ex, ez, ox, oz, 0, BODY, 0, lo, hi);
                        u[i] += dir[i] * Math.Clamp(nudgeAlong, -cap, cap) / R.len; u[i] -= (float)Math.Floor(u[i]);
                        off[i] = Math.Clamp(off[i] + Math.Clamp(nudgeAcross, -cap, cap), R.inner, R.outer);
                    }
                }
                else
                {
                    // Held up for more than a moment, they settle for less room and squeeze past. Someone about to stop plans only a step
                    // ahead: they may pull in behind a person standing further along the row.
                    Look(i, px, pz, ex, ez, ox, oz, speed[i], Math.Clamp(BODY - 0.1f * (held[i] - 0.7f), TIGHT + 0.02f, BODY), st == SEEKING && face[i] != 5 ? 0.9f : REACH, lo, hi);
                    held[i] = limit < 0.3f * speed[i] ? held[i] + dt : Math.Max(0, held[i] - 2 * dt);
                    going = limit; walking = going > 0.25f ? 1 : 0;
                    u[i] += dir[i] * (going * dt + Math.Clamp(nudgeAlong, -cap, cap)) / R.len;
                    u[i] -= (float)Math.Floor(u[i]);
                    // sideways toward the free spot, a metre a second at most
                    float was = off[i];
                    off[i] = Math.Clamp(was + Math.Clamp(steer - was, -dt, dt) + Math.Clamp(nudgeAcross, -cap, cap), Math.Min(lo, was), Math.Max(hi, was));
                    if (dt > 0) drift = (off[i] - was) / dt;
                    if (turning && (dir[i] < 0 ? off[i] > R.mid + BODY / 2 : off[i] < R.mid - BODY / 2)) { dir[i] = (sbyte)-dir[i]; face[i] = 0; turning = false; }
                    if (st == SEEKING && face[i] == 5)
                    {
                        // bound for a lift: at the bridge they step off the loop, or walk on if they could not get to the lane's edge in time
                        Dock d = cars[car[i]].docks[dock[i]];
                        float ahead = d.uIn - u[i];
                        ahead = (ahead - (float)Math.Floor(ahead)) * R.len;
                        if (ahead < 0.05f || ahead > R.len / 2)
                        {
                            if (Math.Abs(goal[i] - off[i]) < 0.15f) { Oct.Locate(R.cum, u[i], off[i], out fx[i], out fz[i], out _); fy[i] = R.y; held[i] = 0; state[i] = TO_BRIDGE; }
                            else { d.taken--; face[i] = 0; goal[i] = Lane(R, dir[i]); state[i] = WALKING; }
                        }
                    }
                    else if (st == SEEKING)
                    {
                        if (Math.Abs(goal[i] - off[i]) < 0.02f && !crowded && !Doorway(R, u[i]))
                        {
                            state[i] = STANDING;
                            if (face[i] == 4) { face[i] = 2; pose[i] = TALK; poseT[i] = timer[i]; }   // how long was agreed when they stopped to talk
                            else if (face[i] == 3)
                            {
                                // stopped a moment; some stretch both hands up
                                face[i] = 0; timer[i] = 2 + Rand() * 6;
                                if (Rand() < 0.35f) { pose[i] = HANDS_UP; poseT[i] = 1.5f + Rand() * 2; }
                            }
                            else
                            {
                                timer[i] = poseT[i] = 4 + Rand() * 14;
                                // at a food or drink counter they eat; at the rail, some wave for a moment
                                if (face[i] < 0) pose[i] = (byte)(R.food ? EAT : 0);
                                else if (Rand() < 0.4f) { pose[i] = WAVE; poseT[i] = 2 + Rand() * 2.5f; }
                            }
                        }
                        // the spot they were making for is taken and they have waited behind it long enough: they walk on
                        else if (held[i] > 3) { state[i] = WALKING; face[i] = 0; goal[i] = Lane(R, dir[i]); }
                    }
                    else if (!turning && !(R.docks != null && TryLift(i, R, dt)) && Rand() < dt * 0.035f)
                    {
                        float k = Rand();
                        if (k < 0.5f)
                        {
                            // go to the row beside their lane: a shop counter one way round, the rail the other
                            if (dir[i] < 0 ? R.counters : R.rail) { state[i] = SEEKING; face[i] = dir[i]; goal[i] = Row(R, i, Rand()); }
                        }
                        else if (k < 0.9f) { if (k >= 0.8f || !Chat(i, R)) Pause(i, R); }   // talk with someone near, or just stop a moment
                        else { face[i] = 6; goal[i] = Lane(R, -dir[i]); }                    // turn back, by way of the other lane
                    }
                }
                Oct.Locate(R.cum, u[i], off[i], out px, out pz, out edge);
                py = R.y;
                // a walker faces the way they are really moving, sidestep included; held up behind someone they still face forward
                float on = Math.Max(going, 0.7f) * dir[i];
                want = state[i] < STANDING ? (float)Math.Atan2(Oct.DX[edge] * on + Oct.DZ[edge] * drift, Oct.DZ[edge] * on - Oct.DX[edge] * drift)
                    : face[i] == 2 ? look[i] : face[i] != 0 ? outward[edge] + (face[i] < 0 ? PI : 0) : head[i];
            }
            else if (st == DINING)
            {
                // at a roof table or the bar: eat, talk, now and then raise both hands, in turns
                if ((timer[i] -= dt) <= 0) { timer[i] = 3 + Rand() * 5; float k = Rand(); pose[i] = (byte)(k < 0.45f ? EAT : k < 0.8f ? TALK : k < 0.87f ? HANDS_UP : 0); }
            }
            else
            {
                Car c = cars[car[i]];
                Dock d = c.docks[dock[i]];
                int o = Math.Sign(c.x);   // points from the tower to the shaft
                if (st == RIDING)
                {
                    px = c.x + SEAT_X[spot[i]]; py = c.y + 0.2f; pz = c.z + SEAT_Z[spot[i]];
                    if (c.open && c.at == dock[i]) { c.seats &= ~(1 << spot[i]); c.busy++; c.leaving++; fx[i] = px; fy[i] = d.y; fz[i] = pz; state[i] = ALIGHTING; }
                }
                else if (st == QUEUED)
                {
                    want = o * 1.5708f;   // facing the shaft
                    int seat = Free(c.seats, CABIN);
                    // The front of the queue steps in once the doors have been open a moment and everyone getting off here is out; the
                    // rest move up a place, and the doors hold for them.
                    if (spot[i] == 0 && c.open && c.wait > 0 && c.wait < 4.7f && c.leaving == 0 && c.at == dock[i] && seat >= 0)
                    {
                        for (int j = 0; j < n; j++)
                            if (j != i && (state[j] == TO_QUEUE || state[j] == QUEUED) && car[j] == car[i] && dock[j] == dock[i]) { spot[j]--; state[j] = TO_QUEUE; }
                        d.taken--; d.line--; c.wait = Math.Max(c.wait, 1.2f);
                        c.seats |= 1 << seat; spot[i] = (byte)seat; c.busy++; state[i] = BOARDING;
                    }
                }
                else
                {
                    // one straight leg of the trip: onto the bridge, along it to a place in the queue, into the cabin, out of its doorway, or back onto the floor.
                    // The two directions keep to their own side of the bridge.
                    // The queue forms from the cabin's door back toward the floor; people join it at the bridge's mouth, or behind the queue's
                    // last place where the door is nearer than that (the ground stop).
                    float tx = st == TO_BRIDGE ? o * Math.Min(Math.Abs(d.mouth), Math.Abs(c.door) - 0.65f * QUEUE) : st == TO_QUEUE ? c.door - o * 0.65f * spot[i] : st == BOARDING ? c.x + SEAT_X[spot[i]] : st == ALIGHTING ? c.door - o * 0.4f : d.x;
                    float tz = st == BOARDING ? c.z + SEAT_Z[spot[i]] : st == FROM_LIFT ? d.z : c.z + (st == ALIGHTING ? -o : o) * 0.55f;
                    float dx = tx - px, dz = tz - pz, far = (float)Math.Sqrt(dx * dx + dz * dz), step = Math.Min(speed[i] * dt, far);
                    walking = 1; going = speed[i]; left[i] = far;
                    if (far > 0.0001f) { dx /= far; dz /= far; want = (float)Math.Atan2(dx, dz); }
                    if (far > 0.0001f && Blocked(i, d.ring, px + dx * step, pz + dz * step, dx, dz)) walking = going = 0;   // the last step into place too
                    else if (step < far) { px += dx * step; pz += dz * step; }
                    else
                    {
                        px = tx; pz = tz;
                        if (st == TO_BRIDGE) { spot[i] = (byte)d.line++; state[i] = TO_QUEUE; }   // the next place in line
                        else if (st == TO_QUEUE) state[i] = QUEUED;
                        else if (st == ALIGHTING) { c.busy--; if (--c.leaving == 0) c.wait = Math.Max(c.wait, 1.5f); state[i] = FROM_LIFT; }   // the doors hold a moment for those waiting
                        else if (st == BOARDING)
                        {
                            // in the cabin: pick any other stop to get off at
                            int to = rand.Next(c.docks.Length - 1);
                            if (to >= dock[i]) to++;
                            c.busy--; origin[i] = (sbyte)d.level; dock[i] = (byte)to; state[i] = RIDING;
                        }
                        else
                        {
                            Ring R = rings[ring[i] = (byte)d.ring];
                            // they step into the outer lane going its way; half of them mean to go the other way and cross when they can
                            bool across = Rand() < 0.5f;
                            u[i] = d.u; off[i] = d.off; dir[i] = 1; goal[i] = Lane(R, across ? -1 : 1); face[i] = (sbyte)(across ? 6 : 0); state[i] = WALKING;
                            if (origin[i] >= 0 && trips++ == 0) firstTrip = $"lift: first full trip, level {origin[i]} to level {d.level}";
                        }
                    }
                    fx[i] = px; fz[i] = pz;
                }
            }
            float turn = want - head[i];
            turn -= (float)Math.Round(turn / 6.2832f) * 6.2832f;
            head[i] += turn * Math.Min(1, dt * 7);
            move[i] += (walking - move[i]) * Math.Min(1, dt * 6);
            if (dt > 0) { vx[i] = (px - x[i]) / dt; vz[i] = (pz - z[i]) / dt; }   // others read this next frame, to judge who they are closing on
            pace[i] = going;
            x[i] = px; y[i] = py; z[i] = pz;
        }
    }
}
