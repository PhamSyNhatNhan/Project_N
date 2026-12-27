#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;

// The three ways the fork is swung: across and down, back across and up, and from behind the head down onto the floor.
public enum PNStarchanterSwing { Across, Rising, Overhead }
public struct PNStarchanterBlowSpec { public PNStarchanterSwing Swing; public float Start, At, Radius, Angle, Forward; }

// The fork during the blows and during the throw, and what the blows leave in the air and on the floor. Everything is placed by the age of the run (SetAge), so it is the same on every machine and at every frame rate; after the
// run ends the rest plays out on the puppet's clock. A swing leaves ONE solid stroke that shivers like a struck string and dissolves (PNStarchanterTone, All In 1; user, 2026-12-27: not the Starkeeper's torn violet
// layers and not made their way; two strokes for the two prongs only where they hug the fork itself, which is the throw). Each blow leaves something else: motes of light off the edge, a halo around the place, and on the floor a pillar of light with a halo as wide as the hit.
public sealed class PNStarchanterStrikeVisual : IDisposable
{
    private const int Segments = 40, Blows = 3; private const float Sweep = .12f, Life = .34f, Hold = .22f, Back = .35f, Half = 62f, Grown = .55f;      // `Grown`: how much larger the fork gets in a blow
    private sealed class Blow
    {
        public PNStarchanterBlowSpec Spec; public bool Aimed; public Vector3 Point, Way;
        public float From => Spec.Swing == PNStarchanterSwing.Overhead ? Spec.At - Sweep : Spec.At - Sweep * .5f;       // a swing in the air passes the middle at the moment of the hit, one onto the floor ends there
    }
    private struct Grip { public Vector3 At, Axis; }
    private readonly GameObject root; private readonly Blow[] blows = new Blow[Blows]; private PNStarchanterTone tone; private int count; private float age, over; private bool driven, disposed;
    private float throwWindup; private bool throwing; private Vector3 throwWay; private Grip last; private bool posed;
    // A blow or the throw is being drawn back right now (motes gather in the fork and it trembles).
    public bool Charging { get { if (!driven) return false; if (throwing) return age < throwWindup; for (int i = 0; i < count; i++) if (age < blows[i].Spec.At) return true; return false; } }
    // The fork is a rod of light from the moment it is drawn back until the last blow has fallen.
    public bool Lit => driven && (throwing ? age < throwWindup : count > 0 && age < blows[count - 1].Spec.At + Hold);
    public bool Moving => driven || over < Back;
    public PNStarchanterStrikeVisual(Transform parent)
    {
        root = new GameObject("Starchanter fork blows"); root.layer = parent.gameObject.layer; root.transform.SetParent(parent, false); over = Back;
        for (int b = 0; b < Blows; b++) blows[b] = new Blow();
    }
    public void Begin(PNStarchanterBlowSpec[] specs, Vector3 way)
    {
        Clear(); count = Mathf.Min(Blows, specs.Length); driven = true; age = 0; over = 0; way = Flat(way, Vector3.right);
        for (int i = 0; i < count; i++) { blows[i].Spec = specs[i]; blows[i].Aimed = false; blows[i].Way = way; }
    }
    public void Aim(int index, Vector3 point, Vector3 way) { if (index < 0 || index >= count) return; var blow = blows[index]; blow.Aimed = true; blow.Point = point; blow.Way = Flat(way, blow.Way); }
    public void BeginThrow(float windup, Vector3 way) { Clear(); throwing = true; throwWindup = windup; throwWay = Flat(way, Vector3.right); driven = true; age = 0; over = 0; }
    public void AimThrow(Vector3 way) { throwWay = Flat(way, throwWay); }
    public void SetAge(float seconds) { if (driven) age = seconds; }
    public void End() { if (!driven) return; driven = false; over = 0; }
    public void Advance(float dt) { if (driven || dt <= 0f) return; age += dt; over += dt; }
    private void Clear() { count = 0; throwing = false; driven = false; posed = false; tone?.Clear(); }
    private static Vector3 Flat(Vector3 v, Vector3 fallback) { v.y = 0; return v.sqrMagnitude > 1e-6f ? v.normalized : fallback; }
    private static float Smooth(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));

    // How high over the floor the outer end of a swing in the air is: the first falls from the shoulder to the knee, the second climbs from the floor to over the head.
    private static float Climb(PNStarchanterSwing swing, float q) => swing == PNStarchanterSwing.Rising ? Mathf.Lerp(.04f, .95f, q * q) : Mathf.Lerp(.62f, .06f, q);
    // How far the swing has come (0 before it, 1 after it).
    private static float Progress(Blow blow, float t) { float q = Mathf.Clamp01((t - blow.From) / Sweep); return blow.Spec.Swing == PNStarchanterSwing.Overhead ? q * q : 1f - Mathf.Pow(1f - q, 2.2f); }
    // The direction the fork points in and how high the hands are, `q` along the swing. `draw` leans it further back before the swing, `past` lets it run on.
    private static Vector3 Ray(Blow blow, float q, float draw, float past, float mirror, out float height)
    {
        if (blow.Spec.Swing == PNStarchanterSwing.Overhead) { float up = Mathf.Lerp(122f, -50f, q) + draw * 20f - past * 4f; height = Mathf.Lerp(.40f, .20f, q); return blow.Way * Mathf.Cos(up * Mathf.Deg2Rad) + Vector3.up * Mathf.Sin(up * Mathf.Deg2Rad); }
        bool rising = blow.Spec.Swing == PNStarchanterSwing.Rising; float turn = Mathf.Lerp(-Half, Half, q) - draw * 34f + past * 16f; height = rising ? Mathf.Lerp(.13f, .50f, q) + past * .03f : Mathf.Lerp(.48f, .13f, q) - past * .02f;
        return Quaternion.AngleAxis(turn * mirror * (rising ? -1f : 1f), Vector3.up) * blow.Way;
    }
    private static Grip Hold1(Blow blow, float q, float draw, float past, float mirror, Vector3 body)
    {
        var ray = Ray(blow, q, draw, past, mirror, out float height); if (blow.Spec.Swing == PNStarchanterSwing.Overhead) return new Grip { At = body + Vector3.up * height + ray * .13f, Axis = ray };
        float tilt = blow.Spec.Swing == PNStarchanterSwing.Rising ? Mathf.Lerp(-.30f, .55f, q) : Mathf.Lerp(.55f, -.30f, q); return new Grip { At = body + Vector3.up * height + ray * .17f, Axis = (ray + Vector3.up * tilt).normalized };
    }
    private Grip Held(float t, Vector3 body, float mirror, Grip rest, out float weight)
    {
        weight = 1f;
        if (throwing)
        {   // over the shoulder like a spear, the spike of the shaft forward; then the hand is empty
            float back = Smooth(0f, throwWindup * .62f, t), go = Smooth(throwWindup - .09f, throwWindup, t); weight = back;
            return new Grip { At = body - throwWay * Mathf.Lerp(.12f, -.24f, go) + Vector3.up * Mathf.Lerp(.46f, .33f, go), Axis = (Vector3.up * Mathf.Lerp(.30f, .04f, go) - throwWay).normalized };
        }
        Grip held = rest; if (count == 0) { weight = 0f; return held; }
        for (int i = 0; i < count; i++)
        {
            var blow = blows[i]; if (t < blow.Spec.Start && i > 0) break; float span = blow.From - blow.Spec.Start, draw = Smooth(blow.Spec.Start + span * .25f, blow.From - .02f, t), past = Smooth(blow.From + Sweep, blow.From + Sweep + .12f, t);
            var own = Hold1(blow, Progress(blow, t), t < blow.From ? draw : 1f - Progress(blow, t), past, mirror, body); float into = Smooth(blow.Spec.Start, blow.Spec.Start + span * .55f, t);
            held.At = i == 0 ? own.At : Vector3.Lerp(held.At, own.At, into); held.Axis = i == 0 ? own.Axis : Vector3.Slerp(held.Axis, own.Axis, into); if (i == 0) weight = into;
        }
        float end = blows[count - 1].Spec.At + Hold; weight *= 1f - Smooth(end, end + Back, t); return held;
    }
    // Puts the fork where the hands have it. Its flat side stays turned to the camera.
    public void Pose(Transform fork, Transform caster, Camera camera)
    {
        if (!Moving) return; float mirror = Mirror(camera); var rest = new Grip { At = fork.position + fork.rotation * new Vector3(0, -.14f * fork.localScale.y, 0), Axis = fork.up }; float weight = 1f;
        if (driven) { last = Held(age, caster.position, mirror, rest, out weight); last.At -= caster.position; posed = true; }
        else if (!posed) return; else weight = 1f - Smooth(0f, Back, over);
        if (!driven) { Held(age, caster.position, mirror, rest, out float own); weight *= own; }
        var axis = Vector3.Slerp(rest.Axis, last.Axis, weight).normalized; var at = Vector3.Lerp(rest.At, caster.position + last.At, weight); var look = Vector3.ProjectOnPlane(camera.transform.forward, axis); if (look.sqrMagnitude < 1e-4f) look = camera.transform.up;
        if (throwing || count > 0 && blows[count - 1].Spec.Swing == PNStarchanterSwing.Overhead && age > blows[count - 1].Spec.Start) at -= camera.transform.forward * (.05f * weight);
        var rotation = Quaternion.Slerp(fork.rotation, Quaternion.LookRotation(look, axis), weight); fork.localScale *= 1f + Grown * weight; fork.SetPositionAndRotation(at - rotation * new Vector3(0, -.14f * fork.localScale.y, 0), rotation);
    }
    private float Mirror(Camera camera) => count > 0 && Vector3.Dot(blows[0].Way, camera.transform.right) < 0f ? -1f : 1f;
    public void Draw(Transform caster, Camera camera)
    {
        bool any = false; float mirror = Mirror(camera); for (int b = 0; b < count; b++) { float t = age - blows[b].From; any |= Warns(blows[b]) || t > .004f && t < Sweep + PNStarchanterTone.ChimeSeconds; } if (!any) { tone?.Clear(); return; }
        if (tone == null) tone = new PNStarchanterTone(root.transform, "Starchanter tone"); tone.Begin(age);
        for (int b = 0; b < count; b++)
        {
            var blow = blows[b]; if (Warns(blow)) tone.Omen(camera, blow.Point + blow.Way * blow.Spec.Forward, blow.Spec.Radius, (age - blow.Spec.Start) / (blow.Spec.At - blow.Spec.Start), age - blow.Spec.Start);
            float t = age - blow.From; if (t <= .004f) continue; var origin = blow.Aimed ? blow.Point : caster.position;
            if (t < Life) Stroke(blow, origin, mirror, t);
            if (blow.Spec.Swing == PNStarchanterSwing.Overhead) tone.Chime(camera, origin + blow.Way * blow.Spec.Forward, blow.Spec.Radius, age - blow.Spec.At, 1.7f); else Edge(blow, origin, t, mirror, camera);
        }
        tone.End();
    }
    // Only the blow onto the floor is warned of, and only once its place is known.
    private bool Warns(Blow blow) => driven && blow.Aimed && blow.Spec.Swing == PNStarchanterSwing.Overhead && age >= blow.Spec.Start && age < blow.Spec.At;
    public (Vector3 Centre, float Radius)? Warned => tone?.Warned;
    // Where the swing passes at `q`, `s` of the way from the hands (0) to its edge (1).
    private static void Reach(Blow blow, Vector3 origin, float q, float mirror, out Vector3 near, out Vector3 far)
    {
        var ray = Ray(blow, q, 0f, 0f, mirror, out float height); var centre = origin + Vector3.up * height; float reach = blow.Spec.Radius;
        if (blow.Spec.Swing == PNStarchanterSwing.Overhead) { float a = Mathf.Lerp(126f, -24f, q) * Mathf.Deg2Rad; ray = blow.Way * Mathf.Cos(a) + Vector3.up * Mathf.Sin(a); reach = Mathf.Lerp(.86f, Mathf.Max(.38f, blow.Spec.Forward * 1.15f), q * q); near = centre + ray * .10f; far = centre + ray * reach; return; }
        near = centre + ray * .10f; far = centre + ray * reach; far.y = origin.y + Climb(blow.Spec.Swing, q);
    }
    // The stroke of a swing: from the hands and the whole length of the fork out to its hard edge, which is the edge of the hit; its front lies along the fork. The head is home at the end of the swing, the tail leaves after it, and what is left shivers between fixed points and dissolves.
    private void Stroke(Blow blow, Vector3 origin, float mirror, float t)
    {
        if (t <= 0f) return; bool down = blow.Spec.Swing == PNStarchanterSwing.Overhead; float head = down ? Mathf.Pow(Mathf.Clamp01(t / Sweep), 2f) : 1f - Mathf.Pow(1f - Mathf.Clamp01(t / Sweep), 2.2f), after = Mathf.Max(0f, t - Sweep * (down ? 1f : .7f)), tail = Mathf.Pow(Mathf.Clamp01(after / .23f), 2f);
        if (head - tail < .01f) return; float gone = Mathf.InverseLerp(.04f, .22f, after), thin = Mathf.Lerp(1f, .40f, Mathf.InverseLerp(.02f, .20f, after)), shiver = .030f * Mathf.Sin(after * 88f) * Mathf.Clamp01(after * 26f) * (1f - .6f * gone);
        for (int pass = 0; pass < 3; pass++)
        {
            var paint = pass == 0 ? PNStarchanterTone.Colours.Under : pass == 1 ? PNStarchanterTone.Colours.Body : PNStarchanterTone.Colours.Edge; var near = pass == 1 ? PNStarchanterTone.Colours.Holy : paint; int first = tone.Open();
            for (int i = 0; i <= Segments; i++)
            {
                float u = i / (float)Segments, q = Mathf.Lerp(tail, head, u); Reach(blow, origin, q, mirror, out var hand, out var far); float s = 1f + shiver * Mathf.Sin(q * Mathf.PI * 7f) - Mathf.Abs(shiver);         // never past the edge of the hit
                float full = Mathf.Sin(Mathf.Min(1f, u / .72f) * Mathf.PI * .5f), width = pass == 2 ? .20f * thin * full : s * Mathf.Lerp(full, full * full * .55f, 1f - thin); near.a = paint.a = 1f - Mathf.Clamp01(gone * 1.5f - u * .5f);
                tone.Column(Vector3.LerpUnclamped(hand, far, s - width), Vector3.LerpUnclamped(hand, far, s), u, near, paint);
            }
            tone.Close(first, pass == 0 ? PNStarchanterTone.Layer.Under : pass == 1 ? PNStarchanterTone.Layer.Blade : PNStarchanterTone.Layer.Edge);
        }
    }
    // Motes the stroke leaves along its edge as it passes; the second blow throws them up, and a halo opens around the place it hit.
    private void Edge(Blow blow, Vector3 origin, float t, float mirror, Camera camera)
    {
        if (t < 0f || t > .75f) return; bool rising = blow.Spec.Swing == PNStarchanterSwing.Rising; int grains = rising ? 26 : 18;
        for (int i = 0; i < grains; i++)
        {
            float q = (i + .5f) / grains, left = Sweep * (1f - Mathf.Pow(1f - q, 1f / 2.2f)); if (t < left) continue; var ray = Ray(blow, q, 0f, 0f, mirror, out _); Reach(blow, origin, q, mirror, out var near, out var far);
            var tangent = Vector3.Cross(Vector3.up, ray) * mirror * (rising ? -1f : 1f); var way = (tangent * .8f + ray * .5f + Vector3.up * (rising ? 1.1f : .25f)).normalized;
            tone.Grain(camera, Vector3.Lerp(near, far, .55f + .42f * PNStarchanterTone.Hash(i + 7)), way, i + (rising ? 60 : 0), t - left, .55f, rising ? .42f : .30f, 1f, rising ? .55f : .30f);
        }
        if (!rising) return; float hit = t - Sweep * .5f; var middle = origin + blow.Way * (blow.Spec.Radius * .55f) + Vector3.up * .30f;
        float own = hit / .42f; if (own <= 0f || own >= 1f) return; float bright = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.35f, 1f, own)), wide = Mathf.Lerp(.14f, .46f, 1f - Mathf.Pow(1f - own, 3f));
        tone.Ring(PNStarchanterTone.Layer.Light, middle, wide, PNStarchanterTone.Halo, own, PNStarchanterTone.Colours.Holy, bright); tone.Ring(PNStarchanterTone.Layer.Light, middle, wide, PNStarchanterTone.Fine, -own, PNStarchanterTone.Colours.Edge, bright);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; tone?.Dispose(); tone = null; if (!ReferenceEquals(root, null)) { root.SetActive(false); DestroyOwned(root); }
    }
    private static void DestroyOwned(UnityEngine.Object value) { if (ReferenceEquals(value, null)) return; if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value); }
}
#endif
