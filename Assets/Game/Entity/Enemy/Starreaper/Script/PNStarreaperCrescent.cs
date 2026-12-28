#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The way one cut of the moon cut goes, shared by the scythe in the hands and by the blade that leaves it, so that what flies off is exactly the sheet that was cut: `u` 0 where the cut begins, 1 where the blade leaves
// (the scythe goes on a little further). A lying cut sweeps in from the outer side of the half it is meant for to the middle; the last one comes down from above.
public static class PNStarreaperCutWay
{
    public const float Ahead = .35f, Lift = .2f;                                                 // where the blade starts, seen from the body
    public const float Inner = .34f, Outer = .92f, Body = 1.2f, Hands = .29f * Body;             // of the sheet, for a body of size 1; the size of a blessed one; the height of its hands
    // The upward direction of a cut that comes down: leaning away from the eye, so that a camera that looks along the way still sees the whole of it.
    public static Vector3 Up(Vector3 toward, Camera camera)
    { var right = Vector3.Cross(Vector3.up, toward).normalized; return (Vector3.up + right * (camera != null && Vector3.Dot(right, camera.transform.forward) < 0f ? -.5f : .5f)).normalized; }
    public static Vector3 Dir(Vector3 toward, float aside, bool upright, float u, Vector3 up)
    {
        if (!upright) return (Quaternion.AngleAxis((aside < 0f ? -1f : 1f) * Mathf.LerpUnclamped(82f, -10f, u), Vector3.up) * toward + Vector3.up * Mathf.LerpUnclamped(.30f, -.06f, u)).normalized;
        float a = Mathf.LerpUnclamped(116f, -16f, u) * Mathf.Deg2Rad; return toward * Mathf.Cos(a) + up * Mathf.Sin(a);
    }
}

// A blade of darkness cut out of the air (the moon cut): a directional projectile that goes through whom it meets and hurts him once. Its picture is made of the same black ink with violet veins as what the scythe leaves in the air.
public sealed class PNStarreaperCrescentProjectile : PNDirectionalProjectile
{
    private PNStarreaperCrescentVisual visual; private readonly List<PNProjectileContact> single = new List<PNProjectileContact>(1);
    public PNStarreaperCrescentVisual Visual => visual;
    public override void OnPoolCreated() { base.OnPoolCreated(); visual = new PNStarreaperCrescentVisual(transform, gameObject.layer); }
    protected override void OnStart(PNProjectileSpawn spawn)
    {
        base.OnStart(spawn); var input = Launch.Input; visual?.Begin(HalfExtents, input?["upright"]?.Value<bool>() ?? false, input?["aside"]?.Value<float>() ?? 0f); PNViewCamera.Updated += OnView; OnView();
    }
    protected override void OnTargets(IReadOnlyList<PNProjectileContact> targets)
    {
        for (int i = 0; i < targets.Count && IsRunning; i++) { int before = HitCount; single.Clear(); single.Add(targets[i]); base.OnTargets(single); if (HitCount > before) visual?.Contact(targets[i].Point, Age); }
        single.Clear();
    }
    private void OnView() { if (IsRunning) visual?.Render(Position, Forward, Age, (LifeHint - Age) * Velocity.magnitude, Distance, PNViewCamera.Current); }
    protected override void Cleanup() { PNViewCamera.Updated -= OnView; try { visual?.End(); single.Clear(); } finally { base.Cleanup(); } }
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; base.DisposePooledResources(); }
}

// The blade that flies: a thick black crescent with a bright edge and violet strands wrapped round it, in the form of the flying slash of the near form of Gura's Skill (user, 2026-12-28), but with a tail of its own: from its whole back
// streams one broad band of darkness, of the same stuff as the cloak it wears in the rush, black silk in folds with a violet hem, drawn together behind the blade and running out to one torn point. It is born out of the sheet the scythe has just cut, which draws together into it, and it slants the way the scythe was swung.
public sealed class PNStarreaperCrescentVisual : IDisposable
{
    private const float Fade = .9f, Settle = .75f, Trailing = 2.4f; private const int Parts = 28, Folds = 18;      // metres before its end in which it comes apart; after its start in which the sheet that was cut draws together into it, and in which its band grows out; pieces of it and of the band
    private struct Hit { public bool Active; public Vector3 Point; public float Age; }
    private readonly Transform parent; private PNStarreaperEnergyMesh mesh, ground; private readonly Hit[] hits = new Hit[6]; private Vector3 extents; private bool upright, running, disposed; private float aside; private int next;
    private Vector3 place, f, right, up, hands, floor; private float settled;                    // of the frame that is drawn
    public bool Running => running;
    public bool Upright => upright;
    public float Aside => aside;
    // Half its width across its way (its height when it is upright), as drawn once it is whole.
    public float HalfWidth => upright ? extents.y * 1.9f : extents.x * 1.04f;
    public PNStarreaperCrescentVisual(Transform parent, int layer) { this.parent = parent; mesh = new PNStarreaperEnergyMesh(parent, "Moon cut", Parts + Folds * 2 + 16); try { ground = new PNStarreaperEnergyMesh(parent, "Moon cut shadow"); ground.OnFloor(); } catch { Dispose(); throw; } }
    public void Begin(Vector3 halfExtents, bool standing, float metresAside) { extents = halfExtents; upright = standing; aside = metresAside; running = true; next = 0; Array.Clear(hits, 0, hits.Length); }
    public void Contact(Vector3 point, float age) { hits[next] = new Hit { Active = true, Point = point, Age = age }; next = (next + 1) % hits.Length; }
    public void End() { running = false; mesh?.Clear(); ground?.Clear(); }
    // The direction of its breadth, from the end where the cut left off to the one where it began: a lying one is higher on the side the scythe came from, the more the farther from the eye that side is, so that neither of the two is seen from its edge.
    private Vector3 across; private float raised;
    private void Slant(Camera camera)
    {
        if (upright) { across = up; raised = 0f; return; } var side = right * (aside < 0f ? -1f : 1f); var depth = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up); depth = depth.sqrMagnitude < 1e-4f ? Vector3.zero : depth.normalized;
        raised = Mathf.Tan((17f + 14f * Vector3.Dot(side, depth)) * Mathf.Deg2Rad); across = side + Vector3.up * raised;
    }
    private Vector3 Middle => upright ? floor + up * HalfWidth : place + Vector3.up * (HalfWidth * raised * .82f);
    // The two edges of the sheet at the part `u` of the cut: at first what the scythe has just cut, then the round front of the blade that flies.
    public void Edge(float u, out Vector3 inner, out Vector3 outer)
    {
        var ray = PNStarreaperCutWay.Dir(f, aside, upright, u, up); float y = 1f - 2f * u, half = HalfWidth, one = half / 1.17f, x = 1.52f * Mathf.Sqrt(Mathf.Max(0f, 1f - y * y * .96f)) - .6f; var edge = Middle + across * (y * half) + f * ((x - Nose) * one + extents.z);
        outer = Vector3.Lerp(hands + ray * (PNStarreaperCutWay.Outer * PNStarreaperCutWay.Body), edge, settled); inner = Vector3.Lerp(hands + ray * (PNStarreaperCutWay.Inner * PNStarreaperCutWay.Body), edge - f * (one * (.12f + .5f * Mathf.Sqrt(4f * u * (1f - u)))), settled);
    }
    private const float Nose = .92f;                                                             // its foremost point, in its own measure: it is where the hit's front is
    public void Render(Vector3 position, Vector3 heading, float age, float ahead, float flown, Camera camera)
    {
        if (!running || disposed || camera == null) return; f = heading.normalized; right = Vector3.Cross(Vector3.up, f).normalized; up = PNStarreaperCutWay.Up(f, camera); place = position; floor = new Vector3(position.x, position.y - extents.y + .02f, position.z);
        hands = position - f * PNStarreaperCutWay.Ahead - right * (upright ? 0f : aside) + Vector3.up * (PNStarreaperCutWay.Hands - PNStarreaperCutWay.Lift); Slant(camera); settled = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(flown / Settle));
        float gone = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(1f - ahead / Fade)), grown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(flown / (Settle * .8f))), half = HalfWidth, one = half / 1.17f; var front = -camera.transform.forward * .004f; mesh.Begin(age); ground.Begin(age);
        var span = upright ? f : right; ground.Quad(false, floor + f * (extents.z - .5f * one), span, Vector3.Cross(Vector3.up, span), upright ? 1.1f : half * 2.2f, upright ? .50f : 1.0f, new Color(.030f, .008f, .070f, .42f * (1f - gone) * grown), 9);
        float seed = upright ? 7.3f : aside < 0f ? 3.7f : 0f, out_ = Mathf.Clamp01(flown / Trailing);
        var normal = Vector3.Cross(f, across).normalized; var over = Vector3.Cross(normal, f).normalized; Edge(.5f, out _, out var nose);
        for (int i = 0; i < 2 && out_ > .03f; i++)
        {
            // Two of them, the longer one behind and drawn closer together; where it flies away from the eye or toward it they are shorter and run together, for there they would only hang down behind it.
            float aligned = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(f, camera.transform.forward)) / .75f), length = one * (i == 0 ? Mathf.Lerp(4.3f, 3.0f, aligned) : Mathf.Lerp(2.7f, 1.9f, aligned)) * out_ * (1f - .30f * gone), draw = i == 0 ? Mathf.Lerp(.80f, .95f, aligned) : Mathf.Lerp(.52f, .76f, aligned), sway = Mathf.Sin(age * 5f + i * 2f + seed) * .10f * one; Vector3 rootA = default, endA = default;
            for (int k = 0; k <= Folds; k++)
            {
                float u = Mathf.Lerp(.015f, .985f, k / (float)Folds); Edge(u, out var from, out var edge_); var rootB = Vector3.Lerp(from, edge_, .70f) - front * (2 - i); float level = Vector3.Dot(nose - rootB, f);
                var endB = rootB - f * (length - level * .55f) + over * (Vector3.Dot(nose - rootB, over) * draw + sway); if (k > 0) mesh.Veil(rootA, endA, rootB, endB, (k - 1f) / Folds, k / (float)Folds, length, gone, Mathf.Clamp01(out_ * 4f) * (i == 0 ? .92f : 1f), seed + i * 3.7f); rootA = rootB; endA = endB;
            }
        }
        mesh.Blade(Middle + f * (extents.z - Nose * one) + front, f, across, half * Mathf.Lerp(.72f, 1f, grown), gone, seed, grown, front);
        if (settled < 1f)
        {
            Vector3 innerA = default, outerA = default; float broadA = 0f; float going = Mathf.InverseLerp(.35f, 1f, settled);
            for (int k = 0; k <= Parts; k++) { float u = k / (float)Parts, broad = Mathf.Pow(4f * u * (1f - u), .5f); Edge(u, out var innerB, out var outerB); innerB += front * 2; outerB += front * 2; if (k > 0) mesh.Brush(innerA, outerA, innerB, outerB, 3.2f, (k - 1f) / Parts, u, going, going, broadA, broad, 1f, 2.1f); innerA = innerB; outerA = outerB; broadA = broad; }
        }
        foreach (var h in hits)
        {
            float t = (age - h.Age) / .24f; if (!h.Active || t < 0f || t >= 1f) continue; float left = (1f - t) * (1f - t); var y = Vector3.Cross(camera.transform.forward, f).normalized; if (y.sqrMagnitude < .01f) y = camera.transform.up;
            mesh.Quad(false, h.Point + front * 4, f, y, .34f + .24f * t, .24f + .16f * t, new Color(.017f, .004f, .040f, left * .9f), 9); mesh.Quad(true, h.Point + front * 6, f, y, .30f + .30f * t, .10f, new Color(.62f, .16f, 1.35f, left), 9);
        }
        mesh.End(); ground.End();
    }
    public void Dispose() { if (disposed) return; End(); disposed = true; mesh?.Dispose(); mesh = null; ground?.Dispose(); ground = null; }
}
#endif
