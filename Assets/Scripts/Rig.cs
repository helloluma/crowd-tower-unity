using System;
using System.Globalization;
using UnityEngine;

// The camera and the hands on it. A real (perspective) view of a point in or near the tower, from the front right to start.
// Drag to go round the tower and tilt, right-drag (Shift and drag, or two fingers) to slide the view, wheel, pinch or plus and minus to move in
// on whatever the pointer is on, arrow keys to slide, W A S D to move over the ground. A click or tap that does not drag is handed to the
// tower (Tapped), which has the person under it wave.
// The page opens with a flight in: from far out and high up, a third of the way round the tower, down to the opening view. Reset on the
// page (or R, or Home) flies back there from anywhere.
// Wall mode (?wall in the address): left alone for 20 seconds it drifts back to the whole tower and turns slowly round it.
public class Rig : MonoBehaviour
{
    const float VIEW = 100;     // half the height in view at the point looked at, in metres, at zoom 1
    const float FOV = 32, TAN = 0.28675f;   // the camera's field of view top to bottom, and the tangent of half of it
    const float CLOSEST = 80, LOW = 1.5f, HIGH = 0.12f;   // the most zoom; the flattest and steepest tilt (radians from straight down)
    const float KEY_PAN = 0.78f;   // of the window's height a second, while a key is held
    const float SLACK = 6;         // pixels a press may wander and still be a click
    const float COAST = 2.5f;      // the fastest a let-go turn keeps going, radians a second: a quick flick does not send the tower spinning
    const float TURN = 0.5487f, TILT = 1.2916f;   // the opening view: from the front right, a little above level
    static readonly int DepthId = Shader.PropertyToID("_LookDepth");

    public Camera cam;
    public bool wall, calm, away, flying;   // away: the camera is somewhere other than the opening view; flying: on its way there
    public bool pointer;                    // a mouse has moved since the last finger: after a touch the mouse position is only where the finger lifted
    public Vector3 target;      // the point looked at, in Unity's axes
    public float zoom = 1, fit = 1, turn = TURN, tilt = TILT, idle;
    public Func<Ray, float> surface;   // how far along a ray the tower or the ground is, or -1: the tower fills this in
    float Far => VIEW / zoom / TAN;    // metres from the camera to the point looked at

    Vector3 home, top, drift;   // drift: how fast the view is still sliding after a drag is let go, metres a second
    Vector2 aim, lastMouse, lastMid, spin, tap;   // aim: where on screen a zoom holds still (-1 to 1); spin: turn and tilt still running after a drag
    float goal, lastSpread, wander, pressed;      // goal: the zoom being glided to, 0 when at rest; wander: pixels the press has moved
    Vector3 flyTarget;                            // where a flight to the opening view set off from
    float flyZoom, flyArc, flyTilt, clock, span;  // its zoom (as a share of the whole-tower fit), turn and tilt; how far through it is (0 to 1); its seconds
    int lastTouches, w, h;
    bool tapped;

    public void Begin(Camera camera, float roofY, bool wallMode, bool reducedMotion)
    {
        cam = camera; wall = wallMode; calm = reducedMotion;
        cam.orthographic = false; cam.fieldOfView = FOV; cam.farClipPlane = 4000;
        Tower.Check(Mathf.Abs(Mathf.Tan(FOV * Mathf.Deg2Rad / 2) - TAN) < 0.0001f, "the camera's field of view and its tangent disagree");
        target = home = new Vector3(0, roofY / 2 - 4, 0);
        top = new Vector3(90, roofY + 20, 90);
        Resize();
        if (!calm) { zoom = fit * 0.5f; turn = TURN + 2.2f; tilt = 0.8f; Fly(3.6f); }   // with reduced motion the page opens on the opening view
        Place();
    }

    // True once after a click or tap that did not drag, with where it landed (pixels).
    public bool Tapped(out Vector2 at) { at = tap; bool was = tapped; tapped = false; return was; }

    void Resize()
    {
        w = Screen.width; h = Screen.height;
        if (w == 0 || h == 0) return;   // a hidden frame reports no size, which would zero the zoom for good
        float was = fit;
        fit = Mathf.Min(VIEW / 100, VIEW * w / h / 56);   // the whole tower and its plaza, whichever way the window is tighter
        zoom *= fit / was; goal *= fit / was;            // same framing when the window changes
    }

    void Place()
    {
        // keep the tower in reach: the point looked at stays inside a box around it
        target = new Vector3(Mathf.Clamp(target.x, -top.x, top.x), Mathf.Clamp(target.y, 0, top.y), Mathf.Clamp(target.z, -top.z, top.z));
        // from nearly straight down to nearly level, and the camera never goes under the ground
        tilt = Mathf.Clamp(tilt, HIGH, Mathf.Max(HIGH, Mathf.Min(LOW, Mathf.Acos(Mathf.Clamp((1.2f - target.y) / Far, -1, 1)))));
        float s = Mathf.Sin(tilt);
        var back = new Vector3(s * Mathf.Sin(turn), Mathf.Cos(tilt), -s * Mathf.Cos(turn));   // from the point looked at to the camera
        cam.transform.SetPositionAndRotation(target + back * Far, Quaternion.LookRotation(-back, Vector3.up));
        cam.nearClipPlane = Mathf.Clamp(Far * 0.02f, 0.3f, 4);
        Shader.SetGlobalFloat(DepthId, Far);   // the city's haze starts behind the point looked at
        // Is this the opening view? Judged by where the camera is, not by the point looked at: a click moves that without moving the picture.
        float s0 = Mathf.Sin(TILT), far0 = VIEW / fit / TAN;
        var out0 = new Vector3(s0 * Mathf.Sin(TURN), Mathf.Cos(TILT), -s0 * Mathf.Cos(TURN));
        away = (cam.transform.position - (home + out0 * far0)).magnitude > far0 * 0.01f || Vector3.Angle(cam.transform.forward, -out0) > 0.5f;
        // shortcut: nothing keeps the camera out of the floors; tilted steeply right up against a walkway it can end up inside the floor above.
        // Give the tower a hull the camera is pushed out of if that gets in the way.
    }

    // Puts the point looked at on whatever is under a spot on screen (pixels), without moving the camera: the view does not change, but a
    // zoom that follows closes on what the visitor is pointing at, and a slide or a turn carries it along at the pointer's own pace.
    void Anchor(Vector2 at)
    {
        if (surface == null) return;
        Place();
        Ray ray = cam.ScreenPointToRay(at);
        float t = surface(ray);
        if (t < 0) return;
        Transform ct = cam.transform;
        float depth = Mathf.Clamp(t * Vector3.Dot(ray.direction, ct.forward), VIEW / CLOSEST / TAN, VIEW / (fit / 2) / TAN);
        Vector3 to = ct.position + ct.forward * depth;
        if (Mathf.Abs(to.x) > top.x || Mathf.Abs(to.z) > top.z || to.y < 0 || to.y > top.y) return;   // outside the box the view would jump back
        float now = VIEW / depth / TAN;
        if (goal > 0) goal = Mathf.Clamp(goal * now / zoom, fit / 2, CLOSEST);   // a glide under way keeps its ratio, and its limits
        target = to; zoom = now;
    }

    // Sets off for the opening view from wherever the view is, the short way round. A hand on the view takes over from wherever it has got to.
    void Fly(float seconds)
    {
        flyTarget = target; flyZoom = zoom / fit; flyTilt = tilt;
        flyArc = Mathf.Repeat(turn - TURN + Mathf.PI, 2 * Mathf.PI) - Mathf.PI;
        clock = 0; span = seconds; flying = true;
        goal = 0; drift = Vector3.zero; spin = Vector2.zero;
    }

    // Back to the opening view. The Reset control on the page calls this by name; R and Home do the same.
    [UnityEngine.Scripting.Preserve]
    public void Home()
    {
        idle = 0;
        Fly(1.2f);
        if (calm) clock = 1;   // with reduced motion the view is simply there
    }

    // Slide the view by a drag of d pixels: what was under the pointer stays under it.
    Vector3 Pan(Vector2 d)
    {
        Vector3 move = -(cam.transform.right * d.x + cam.transform.up * d.y) * (2 * VIEW / zoom / h);
        target += move;
        return move;
    }

    // Go round the tower by `by` radians: the camera and the point it looks at both circle the tower's axis, so close in the floors slide past.
    void Round(float by)
    {
        float c = Mathf.Cos(by), s = Mathf.Sin(by);
        turn += by;
        if (turn < -Mathf.PI) turn += 2 * Mathf.PI; else if (turn > Mathf.PI) turn -= 2 * Mathf.PI;   // kept small: left turning for days, a growing number would lose the fine steps
        target = new Vector3(target.x * c - target.z * s, target.y, target.x * s + target.z * c);
    }

    // A drag of d pixels goes round the tower and tilts. Far out, a drag the height of the window is one full turn; close in, the turn slows
    // so the floor under the pointer keeps pace with it.
    Vector2 Turn(Vector2 d)
    {
        float reach = Mathf.Max(new Vector2(target.x, target.z).magnitude, 1);
        var by = new Vector2(-d.x * Mathf.Min(2 * Mathf.PI, 2 * VIEW / zoom / reach), d.y * 2 * Mathf.PI) / h;
        Round(by.x); tilt += by.y;
        return by;
    }

    // Zoom so the spot at `at` (-1 to 1 across the screen) stays put: the view closes on the point looked at, which slides toward that spot
    // by what the spot would have drifted.
    void ZoomTo(float to, Vector2 at)
    {
        Place();
        var port = new Vector2((at.x + 1) / 2, (at.y + 1) / 2);
        Vector3 before = cam.ViewportToWorldPoint(new Vector3(port.x, port.y, Far));
        float d = 1 / zoom - 1 / to, was = tilt;
        target += cam.transform.right * (at.x * VIEW * w / h * d) + cam.transform.up * (at.y * VIEW * d);
        zoom = to;
        Place();
        // only when the box round the tower did not stop the slide, and the ground did not lift the camera's tilt
        if (tilt == was && target.y > 0.01f && target.y < top.y - 0.01f && Mathf.Abs(target.x) < top.x - 0.01f && Mathf.Abs(target.z) < top.z - 0.01f)
            Tower.Check((cam.ViewportToWorldPoint(new Vector3(port.x, port.y, Far)) - before).magnitude < 0.05f, "zooming let the spot under the pointer drift");
    }

    void ZoomBy(float factor, float x = 0, float y = 0)
    {
        Anchor(new Vector2((x + 1) / 2 * w, (y + 1) / 2 * h));
        goal = Mathf.Clamp((goal > 0 ? goal : zoom) * factor, fit / 2, CLOSEST);
        aim = new Vector2(x, y);
    }

    // The page sends each wheel step here as "factor x y" (see the template): browsers disagree on wheel units, and the page already sorts that out.
    [UnityEngine.Scripting.Preserve]   // called by name from the page, so nothing in the code points at it
    public void Wheel(string step)
    {
        string[] p = step.Split(' ');
        if (p.Length != 3) return;
        ZoomBy(float.Parse(p[0], CultureInfo.InvariantCulture), float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture));
        idle = 0;
    }

    public void Step(float dt)
    {
        if (Screen.width != w || Screen.height != h) Resize();
        if (w == 0 || h == 0) return;
        bool used = false, held = false;
        Vector2 mouse = Input.mousePosition;
        int touches = Input.touchCount;

        if (touches > 0)
        {
            used = held = true; pointer = false;
            Vector2 a = Input.GetTouch(0).position;
            if (touches == 1)
            {
                // one finger goes round the tower, once it has moved further than a tap would
                if (lastTouches != 1) { lastMid = a; if (lastTouches == 0) { wander = 0; pressed = Time.unscaledTime; tap = a; Anchor(a); } }
                wander += (a - lastMid).magnitude;
                if (wander > SLACK) { Vector2 by = Turn(a - lastMid); if (dt > 0) spin = Vector2.Lerp(spin, by / dt, 0.5f); }
                drift = Vector3.zero; lastMid = a;
            }
            else
            {
                // two fingers: spreading zooms about the point between them, moving together slides the view
                Vector2 b = Input.GetTouch(1).position, mid = (a + b) / 2;
                float spread = Mathf.Max((a - b).magnitude, 1);
                if (lastTouches < 2) { lastMid = mid; lastSpread = spread; Anchor(mid); }
                Vector3 move = Pan(mid - lastMid);
                if (dt > 0) drift = Vector3.Lerp(drift, move / dt, 0.5f);
                goal = 0; spin = Vector2.zero; wander = SLACK + 1;
                ZoomTo(Mathf.Clamp(zoom * spread / lastSpread, fit / 2, CLOSEST), new Vector2(mid.x / w * 2 - 1, mid.y / h * 2 - 1));
                lastMid = mid; lastSpread = spread;
            }
        }
        else
        {
            if (lastTouches == 1 && wander <= SLACK && Time.unscaledTime - pressed < 0.5f) tapped = true;   // a finger came down and went up again
            bool left = Input.GetMouseButton(0), right = Input.GetMouseButton(1) || Input.GetMouseButton(2);
            Vector2 d = mouse - lastMouse;
            if (d != Vector2.zero && lastTouches == 0) pointer = true;
            if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
            {
                d = Vector2.zero; drift = Vector3.zero; spin = Vector2.zero; wander = 0; pressed = Time.unscaledTime;
                Anchor(mouse);
            }
            if (d != Vector2.zero || left || right) used = true;
            if (left || right) { held = true; wander += d.magnitude; }
            if (Input.GetMouseButtonUp(0) && wander <= SLACK && Time.unscaledTime - pressed < 0.5f) { tapped = true; tap = mouse; }
            if (wander > SLACK)
            {
                // the left button goes round the tower; the right one, or the left with Shift, slides the view
                bool slide = right || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                // (each stills the other, so a drag that changed from one to the other mid-way lets go with only its own motion)
                if (slide && (left || right)) { Vector3 move = Pan(d); if (dt > 0) drift = Vector3.Lerp(drift, move / dt, 0.5f); spin = Vector2.zero; }
                else if (left) { Vector2 by = Turn(d); if (dt > 0) spin = Vector2.Lerp(spin, by / dt, 0.5f); drift = Vector3.zero; }
            }
        }
        lastMouse = mouse; lastTouches = touches;

        var keys = new Vector2((Input.GetKey(KeyCode.LeftArrow) ? 1 : 0) - (Input.GetKey(KeyCode.RightArrow) ? 1 : 0), (Input.GetKey(KeyCode.DownArrow) ? 1 : 0) - (Input.GetKey(KeyCode.UpArrow) ? 1 : 0));
        if (keys != Vector2.zero) Pan(keys * (KEY_PAN * h) * dt);
        // W and S move the view over the ground the way it faces, A and D sideways
        var walk = new Vector2((Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0), (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0));
        if (walk != Vector2.zero)
        {
            Vector3 ahead = cam.transform.forward; ahead.y = 0;
            target += (cam.transform.right * walk.x + ahead.normalized * walk.y) * (KEY_PAN * 2 * VIEW / zoom * dt);
        }
        if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.Plus) || Input.GetKeyDown(KeyCode.KeypadPlus)) ZoomBy(1.25f);
        if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus)) ZoomBy(0.8f);
        if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Home)) Home();
        if (Input.anyKey) used = true;

        // let go, a drag keeps sliding (or turning) and eases to rest; with reduced motion it stops where it was left
        if (!held)
        {
            if (calm) { drift = Vector3.zero; spin = Vector2.zero; }
            float keep = Mathf.Exp(-dt * 6);
            spin = Vector2.ClampMagnitude(spin, COAST);
            target += drift * dt; Round(spin.x * dt); tilt += spin.y * dt;
            drift *= keep; spin *= keep;
        }

        // wheel and key zoom glide to their goal, the way a smooth-scrolling page does; with reduced motion they jump
        if (goal > 0)
        {
            float to = zoom * Mathf.Pow(goal / zoom, calm ? 1 : 1 - Mathf.Exp(-dt * 9));
            if (Mathf.Abs(to / goal - 1) < 0.002f) { to = goal; goal = 0; }
            ZoomTo(to, aim);
        }

        bool landed = false;
        if (held || keys != Vector2.zero || walk != Vector2.zero || goal > 0) flying = false;   // a hand on the view takes over
        if (flying)
        {
            clock = Mathf.Min(clock + Mathf.Min(dt, 1 / 30f) / span, 1);   // a slow frame while the page is still starting does not eat the flight
            float left = 1 - clock, k = 1 - left * left * left * (1 + 3 * clock);   // off gently, quickest a third of the way through, a long settle
            target = Vector3.Lerp(flyTarget, home, k);
            zoom = fit * Mathf.Pow(flyZoom, 1 - k);
            turn = TURN + flyArc * (1 - k);
            tilt = Mathf.Lerp(flyTilt, TILT, k);
            flying = clock < 1; landed = !flying;
        }

        idle = used ? 0 : idle + dt;
        if (wall && !calm && idle > 20)
        {
            float ease = 1 - Mathf.Exp(-dt * 0.5f);
            Round(-0.0314f * dt);                 // one turn in a little over three minutes
            target += (home - target) * ease;     // back to the tower's middle, and out to the whole of it
            zoom *= Mathf.Pow(fit / zoom, ease);
            tilt += (TILT - tilt) * ease;         // and to the opening angle, however steep the last visitor left it
            goal = 0; drift = Vector3.zero; spin = Vector2.zero;
        }
        Place();
        if (landed) Tower.Check(!away, "a flight to the opening view ended somewhere else");
    }
}
