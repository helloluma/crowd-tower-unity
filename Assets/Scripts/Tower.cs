using System.Globalization;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// Starts everything and runs the frame: the tower and city (copied out of the browser version by tools/dump_world.mjs), the two lift cabins,
// the simulation, the crowd and the camera.
public class Tower : MonoBehaviour
{
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] static extern void CrowdTowerState(string json);
    [DllImport("__Internal")] static extern int CrowdTowerCalm();
    [DllImport("__Internal")] static extern void CrowdTowerPoint(int on);
    [DllImport("__Internal")] static extern void CrowdTowerAway(int on);
#else
    static void CrowdTowerState(string json) { }
    static int CrowdTowerCalm() => 0;
    static void CrowdTowerPoint(int on) { }
    static void CrowdTowerAway(int on) { }
#endif

    Sim sim; People people; Rig rig; Layout layout;
    Transform[] cabins;
    float told, fps = 60;
    bool tripTold, pointing, offered;
    int hot = -1, greeted;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin() => new GameObject("Crowd Tower").AddComponent<Tower>();

    // A self-check that still speaks in a release build: the page's check reads the browser console for these.
    public static void Check(bool ok, string what) { if (!ok) Debug.LogError("Crowd Tower: " + what); }

    static Vector4 V(float[] c) => new Vector4(c[0], c[1], c[2], 1);

    // One sun and one sky for everything. The numbers are linear light, so they go in as plain vectors: a Color would be converted on the way.
    public static void Light(Material m, Vector3 sunDir, Layout L)
    {
        m.SetVector("_SunDir", sunDir); m.SetVector("_Sun", V(L.sun)); m.SetVector("_Sky", V(L.sky)); m.SetVector("_Ground", V(L.ground));
    }

    void Awake()
    {
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        var L = JsonUtility.FromJson<Layout>(Resources.Load<TextAsset>("World/layout").text);
        var sunDir = new Vector3(L.sunDir[0], L.sunDir[1], -L.sunDir[2]);   // the layout is in the browser version's axes: z flips

        var lit = new Material(Resources.Load<Shader>("Shaders/Lit")); Light(lit, sunDir, L);
        var glow = new Material(Resources.Load<Shader>("Shaders/Glow"));
        var signs = new Material(Resources.Load<Shader>("Shaders/Signs")) { mainTexture = Resources.Load<Texture2D>("World/signs") };
        var city = new Material(Resources.Load<Shader>("Shaders/City")); Light(city, sunDir, L);
        city.SetVector("_Haze", V(L.haze)); city.SetVector("_Street", V(L.street)); city.SetVector("_Roof", V(L.roofing)); city.SetVector("_Lamp", V(L.lamp));
        city.SetVector("_WallA", V(L.wallA)); city.SetVector("_WallB", V(L.wallB)); city.SetVector("_GlassA", V(L.glassA)); city.SetVector("_GlassB", V(L.glassB));

        // geometry.bytes: 'CTW1', how many sections, then per section a 16 byte name, a corner count, flags (1 normals, 2 colours, 4 uv) and the arrays
        var world = Resources.Load<TextAsset>("World/geometry");
        NativeArray<byte> d = world.GetData<byte>();
        Check(d[0] == 'C' && d[1] == 'T' && d[2] == 'W' && d[3] == '1', "World/geometry is not a tower file");
        int sections = d.GetSubArray(4, 4).Reinterpret<int>(1)[0], at = 8;
        Mesh carLit = null, carGlow = null;
        for (int s = 0; s < sections; s++)
        {
            string name = "";
            for (int k = 0; k < 16 && d[at + k] != 0; k++) name += (char)d[at + k];
            var head = d.GetSubArray(at + 16, 8).Reinterpret<int>(1);
            int n = head[0], flags = head[1];
            at += 24;
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(d.GetSubArray(at, n * 12).Reinterpret<Vector3>(1)); at += n * 12;
            if ((flags & 1) != 0) { mesh.SetNormals(d.GetSubArray(at, n * 12).Reinterpret<Vector3>(1)); at += n * 12; }
            if ((flags & 2) != 0) { mesh.SetColors(d.GetSubArray(at, n * 4).Reinterpret<Color32>(1)); at += n * 4; }
            if ((flags & 4) != 0) { mesh.SetUVs(0, d.GetSubArray(at, n * 8).Reinterpret<Vector2>(1)); at += n * 8; }
            // the file holds loose triangles, three corners each, already in Unity's winding
            var order = new NativeArray<int>(n, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int k = 0; k < n; k++) order[k] = k;
            mesh.SetIndices(order, MeshTopology.Triangles, 0, false);
            order.Dispose();
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 6000);   // always drawn
            mesh.UploadMeshData(true);
            if (name == "car_lit") carLit = mesh;
            else if (name == "car_glow") carGlow = mesh;
            else Show(name, mesh, name == "lit" ? lit : name == "glow" ? glow : name == "signs" ? signs : city, transform);
        }
        Check(at == d.Length && carLit != null && carGlow != null, "World/geometry did not read to its end");
        Resources.UnloadAsset(world);   // the meshes are made; 33 MB a browser tab would otherwise hold for good

        layout = L;
        int seed = System.Environment.TickCount;   // a different crowd every visit; printed with the head count, so a visit that went wrong can be played again
        sim = new Sim(L, seed);
        cabins = new Transform[sim.cars.Length];
        for (int c = 0; c < cabins.Length; c++)
        {
            cabins[c] = new GameObject("lift " + c).transform;
            cabins[c].SetParent(transform, false);
            cabins[c].localScale = new Vector3(-Mathf.Sign(sim.cars[c].x), 1, 1);   // the cabin's open doorway (+x in the model) faces the tower
            Show("cabin", carLit, lit, cabins[c]); Show("lamps", carGlow, glow, cabins[c]);
        }
        people = new People(sim, sunDir, L);

        var cam = new GameObject("Camera").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(L.haze[0], L.haze[1], L.haze[2]).gamma;
        cam.allowHDR = false; cam.allowMSAA = true; cam.useOcclusionCulling = false;
        rig = gameObject.AddComponent<Rig>();
        rig.surface = Surface;
        rig.Begin(cam, L.roof.y, Application.absoluteURL.Contains("?wall") || Application.absoluteURL.Contains("&wall"), CrowdTowerCalm() != 0);

        Debug.Log(sim.n.ToString("N0", CultureInfo.InvariantCulture) + " people, in " + people.Count + " bodies, seed " + seed);
    }

    static void Show(string name, Mesh mesh, Material material, Transform parent)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    // One of the four pairs of walls an octagon is made of, or the floor and ceiling of a storey: narrows (t0, t1), the stretch of a ray
    // (from p, going v, measured along this one direction) that lies between `lo` and `hi`. False once nothing is left.
    static bool Slab(float p, float v, float lo, float hi, ref float t0, ref float t1)
    {
        if (Mathf.Abs(v) < 1e-6f) return p >= lo && p <= hi;
        float a = (lo - p) / v, b = (hi - p) / v;
        if (a > b) (a, b) = (b, a);
        t0 = Mathf.Max(t0, a); t1 = Mathf.Min(t1, b);
        return t0 <= t1;
    }

    // How far along a ray it enters the tower's octagon at `off` (see Oct) between two heights, or -1 if it misses. The outline is the same
    // in the simulation's axes and Unity's: it is symmetrical front to back.
    static float Enter(Ray r, float off, float y0, float y1)
    {
        float a = 12.5f + off, b = 7.5f + off, c = a + b - Oct.Cut(off), t0 = 0, t1 = float.MaxValue;
        Vector3 o = r.origin, d = r.direction;
        return Slab(o.x, d.x, -a, a, ref t0, ref t1) && Slab(o.z, d.z, -b, b, ref t0, ref t1) && Slab(o.x + o.z, d.x + d.z, -c, c, ref t0, ref t1)
            && Slab(o.x - o.z, d.x - d.z, -c, c, ref t0, ref t1) && Slab(o.y, d.y, y0, y1, ref t0, ref t1) ? t0 : -1;
    }

    // How far along a ray the tower is: each storey, as wide as the floor over it (so a terrace is the top of the storey below, with open air
    // above it), and each lift shaft with its bridges as one thin wall from the tower's middle out past the shaft, as high as its top stop.
    // Else the plaza and streets close by; -1 for none of them. A storey or shaft the ray sets off inside does not count: none of it is in
    // front of the camera to close in on.
    float Surface(Ray r)
    {
        float t = -1;
        Floor[] floors = layout.floors;
        for (int k = 0; k < floors.Length; k++)
        {
            bool last = k + 1 == floors.Length;
            float hit = Enter(r, last ? layout.roof.edge : floors[k + 1].edge, floors[k].y, last ? layout.roof.y : floors[k + 1].y);
            if (hit > 0 && (t < 0 || hit < t)) t = hit;
        }
        foreach (Car c in sim.cars)
        {
            float t0 = 0, t1 = float.MaxValue, x = c.x * 1.07f;
            Vector3 o = r.origin, d = r.direction;
            bool hit = Slab(o.x, d.x, Mathf.Min(0, x), Mathf.Max(0, x), ref t0, ref t1) && Slab(o.y, d.y, 0, c.docks[c.docks.Length - 1].y + 8, ref t0, ref t1) && Slab(o.z, d.z, -c.z - 2, -c.z + 2, ref t0, ref t1);
            if (hit && t0 > 0 && (t < 0 || t0 < t)) t = t0;
        }
        if (t < 0 && r.direction.y < -1e-4f)
        {
            t = -r.origin.y / r.direction.y;
            Vector3 p = r.GetPoint(t);
            if (Mathf.Abs(p.x) > 90 || Mathf.Abs(p.z) > 90) t = -1;
        }
        return t;
    }

    // Whether the tower stands between the camera and a point: the shops in the middle of a storey, or a floor (or the roof) seen through.
    bool Hidden(Vector3 eye, Vector3 point)
    {
        Vector3 d = point - eye;
        float far = d.magnitude;
        var r = new Ray(eye, d / far);
        Floor[] floors = layout.floors;
        for (int k = 0; k <= floors.Length; k++)
        {
            float y = k < floors.Length ? floors[k].y : layout.roof.y, edge = k < floors.Length ? floors[k].edge : layout.roof.edge;
            if (k < floors.Length)
            {
                float t = Enter(r, floors[k].core - 0.2f, y, k + 1 < floors.Length ? floors[k + 1].y : layout.roof.y);
                if (t >= 0 && t < far - 0.05f) return true;
            }
            if ((eye.y - y) * (point.y - y) >= 0) continue;   // both on the same side of this floor
            Vector3 through = eye + d * ((y - eye.y) / d.y);
            float a = 12.5f + edge, b = 7.5f + edge;
            if (Mathf.Abs(through.x) <= a && Mathf.Abs(through.z) <= b && Mathf.Abs(through.x) + Mathf.Abs(through.z) <= a + b - Oct.Cut(edge)) return true;
        }
        return false;
    }

    // The person under a spot on screen (pixels), if they are near enough to be about 18 pixels tall or more; -1 for nobody.
    int Under(Vector2 spot)
    {
        Camera cam = rig.cam;
        float reach = Screen.height * 1.75f / (2 * Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2) * 18);
        return people.Pick(cam.ScreenPointToRay(spot), reach, Hidden);
    }

    void Update()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        // a slow frame is walked in two steps: in one long step people could step past the room they keep between them
        int steps = dt > 0.025f ? 2 : 1;
        for (int k = 0; k < steps; k++) sim.Update(dt / steps);
        for (int c = 0; c < cabins.Length; c++) cabins[c].localPosition = new Vector3(sim.cars[c].x, sim.cars[c].y, -sim.cars[c].z);
        rig.Step(dt);
        // away from the opening view, Reset on the page can be pressed; not on a wall screen, which shows no control and finds its own way back
        bool offer = rig.away && !rig.flying && !rig.wall;
        if (offer != offered) { offered = offer; CrowdTowerAway(offer ? 1 : 0); }
        // The pointer on a person lights them up; a click or a tap has them stop, turn to the visitor and wave.
        if (rig.Tapped(out Vector2 spot))
        {
            int who = Under(spot);
            Vector3 eye = rig.cam.transform.position;
            if (who >= 0 && sim.Greet(who, eye.x, -eye.z)) greeted++;
        }
        bool free = Input.touchCount == 0 && !Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2);
        hot = free && !rig.wall && rig.pointer ? Under(Input.mousePosition) : -1;   // pointer: a finger leaves no pointer behind to light people up
        if ((hot >= 0) != pointing) { pointing = hot >= 0; CrowdTowerPoint(pointing ? 1 : 0); }
        people.Draw(dt, rig.cam, hot, rig.calm);

        if (!tripTold && sim.firstTrip != null) { tripTold = true; Debug.Log(sim.firstTrip); }
        // once a quarter second, leave the page a note of where things stand; the check script reads it
        fps += (1 / Mathf.Max(Time.unscaledDeltaTime, 0.0001f) - fps) * 0.05f;
        if ((told += dt) < 0.25f) return;
        told = 0;
        Vector3 t = rig.target;
        CrowdTowerState(string.Format(CultureInfo.InvariantCulture,
            "{{\"people\":{0},\"bodies\":{1},\"drawn\":{2},\"lod\":{3},\"fps\":{4:F1},\"zoom\":{5:F5},\"fit\":{6:F5},\"turn\":{7:F5},\"tilt\":{8:F5},\"x\":{9:F3},\"y\":{10:F3},\"z\":{11:F3},\"idle\":{12:F1},\"wall\":{13},\"trip\":{14},\"touching\":{15},\"hot\":{16},\"greeted\":{17},\"away\":{18},\"flying\":{19}}}",
            sim.n, people.Count, people.Drawn, people.Lod, fps, rig.zoom, rig.fit, rig.turn, rig.tilt, t.x, t.y, t.z, rig.idle, rig.wall ? "true" : "false", tripTold ? "true" : "false", sim.Touching(), hot, greeted, rig.away ? "true" : "false", rig.flying ? "true" : "false"));
    }
}
