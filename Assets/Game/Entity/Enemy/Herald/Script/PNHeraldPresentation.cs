#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.Rendering;

// The Herald's Sidus cast picture (Docs/BuffLookPlan.md 3.6, user-approved draft G, Herald colours from the VFX skill), placed by the cast's
// AGE (PNHeraldSidusView calls Cast every frame), so a joiner sees the same moment:
//  windup  - a turning ray ring behind the halo brightens, five stars appear round the halo and draw into a cluster above it,
//            a small light wall (radius 0.6 m, 0.45 m tall, streaks running up) grows round the feet;
//  release - a small flash at the cluster; the wall spreads to the registered radius in 0.45 s with an even floor line and 12 twinkles on it;
//  after   - 24 stars stay where the wall passed (fixed seeded spots), each lighting as the wall reaches it and fading by 1.2 s.
// A completed cast lets the left stars finish on the Herald's own clock; a cancel, death or unload removes everything at once.
// Drawn after the camera pose of the frame (PNCameraFacingSystem): three atlas batches (above, over the floor, on the floor) and two walls
// (each a static tube scaled, drawn twice: back faces before the puppets, front faces after them). Art and colours: PNHeraldArt.
[DefaultExecutionOrder(250), DisallowMultipleComponent, ExecuteAlways]   // ExecuteAlways: OnDisable/OnDestroy also release in Edit Mode (checks, previews)
public sealed class PNHeraldPresentation : MonoBehaviour, IPNCameraFacing, IDisposable
{
    public static Color Pale => PNHeraldArt.Pale;
    public const float RingSeconds = .45f, GatherRadius = .6f, WallHeight = .45f, LeftLife = 1.2f;
    public const int GatherStars = 5, Twinkles = 12, LeftStars = 24;

    private sealed class Wall
    {
        public MeshRenderer Back, Front; public MaterialPropertyBlock Block = new MaterialPropertyBlock();
        public void Hide() { if (Back != null) Back.enabled = false; if (Front != null) Front.enabled = false; }
        public void Show(Vector3 position, Vector3 scale, Color color, float alpha, float time)
        {
            if (alpha <= .001f) { Hide(); return; }
            Block.SetColor("_Color", color); Block.SetFloat("_Alpha", Mathf.Clamp01(alpha)); Block.SetFloat("_VfxTime", time);
            foreach (var r in new[] { Back, Front }) { r.enabled = true; r.transform.SetPositionAndRotation(position, Quaternion.identity); r.transform.localScale = scale; r.SetPropertyBlock(Block); }
        }
    }

    private PNHeraldArt.Lease art; private GameObject root; private Mesh gatherMesh, ringMesh;
    private PNHeraldQuads above, overFloor, floor; private Wall gatherWall, ringWall;
    private PNVisualBody body; private PNStat stat; private PNVisualActor actor; private bool registered;
    private float age = -1, windup, release, recovery, radius; private bool casting, tail; private Vector3 feet;
    private readonly Vector3[] leftAt = new Vector3[LeftStars]; private readonly float[] leftBorn = new float[LeftStars];
    public bool HasEffects => root != null;
    // Logical state (no camera needed): the spreading wall is out, and how many left stars are alive now.
    public bool RingVisible => (casting || tail) && age >= windup && age - windup <= RingSeconds;
    public int LiveLeftStars { get { if (!(casting || tail)) return 0; int n = 0; for (int i = 0; i < LeftStars; i++) { float la = age - leftBorn[i]; if (la >= 0 && la <= LeftLife) n++; } return n; } }
    public float TailEnd => windup + RingSeconds + LeftLife + .05f;

    private void Awake() { body = GetComponent<PNVisualBody>(); stat = GetComponent<PNStat>(); }
    private void LateUpdate()
    {
        if (root == null) return;
        if (body == null) body = GetComponent<PNVisualBody>();
        if (body != null && body.Actor != null) actor = body.Actor;
        if (actor == null || (stat != null && stat.IsReady && stat.IsDead)) { Release(); return; }
        AdvanceTail(actor.ClockDelta());
    }
    // After a completed cast: what is left runs on the Herald's clock (pause included) and ends by itself.
    public void AdvanceTail(float dt) { if (!tail) return; age += Mathf.Max(0, dt); if (age > TailEnd) Release(); }

    // Called every frame of the cast by the view with its own age (0 .. windup + release + recovery).
    public void Cast(float castAge, float castWindup, float castRelease, float castRecovery, float castRadius)
    {
        Ensure();
        if (!casting || castRadius != radius || castWindup != windup) Place(castWindup, castRadius);
        casting = true; tail = false; age = Mathf.Max(0, castAge); windup = castWindup; release = castRelease; recovery = castRecovery; radius = castRadius;
        if (age <= windup + RingSeconds || feet == default) feet = Feet();   // the ring stays where it was released
    }
    // Completed: what is left (the ring, the left stars) finishes on the Herald's clock. Cancelled: gone at once.
    public void EndCast(bool completed)
    {
        if (!casting) return; casting = false;
        if (completed && root != null && age < TailEnd) tail = true; else Release();
    }

    private Vector3 Feet() => transform.position + PNPhysicsPose.OffsetOf(transform);
    private static float Hash(int i) => Mathf.Repeat(Mathf.Sin(i * 127.1f + 19.7f) * 43758.5453f, 1f);
    private static float Smooth(float a, float b, float x) => PNSidusCrownTimeline.Smooth(a, b, x);
    private static float EaseOut(float t) => PNSidusCrownTimeline.EaseOut(t);
    public float RingRadius(float at) => Mathf.Lerp(GatherRadius, radius, EaseOut((at - windup) / RingSeconds));
    // Seeded spots of the left stars (relative to the feet) and when the wall reaches each.
    private void Place(float castWindup, float castRadius)
    {
        float scale = castRadius / 4f;
        for (int i = 0; i < LeftStars; i++)
        {
            float a = i * 2.39996f + .4f, d = Mathf.Lerp(1f, 3.8f, Mathf.Sqrt(Hash(i * 3 + 1))) * scale, h = Mathf.Lerp(.12f, 1.05f, Hash(i * 5 + 2));
            leftAt[i] = new Vector3(Mathf.Cos(a) * d, h, Mathf.Sin(a) * d);
            float y = Mathf.Clamp01((d - GatherRadius) / Mathf.Max(.01f, castRadius - GatherRadius));
            leftBorn[i] = castWindup + (1f - Mathf.Sqrt(1f - y)) * RingSeconds;
        }
    }

    public bool Align()
    {
        if (root == null) return false;
        var camera = PNHeraldArt.ViewCamera();
        above.Begin(); overFloor.Begin(); floor.Begin(); gatherWall.Hide(); ringWall.Hide();
        if (camera != null && (casting || tail) && actor != null) Draw(camera);
        above.End(); overFloor.End(); floor.End();
        return true;
    }
    private void Draw(Camera camera)
    {
        var right = camera.transform.right; var up = camera.transform.up;
        float r = age - windup, charge = Smooth(0f, windup, age);
        bool hasL = actor.TryGetSocketWorld("halo_l", out var haloL), hasR = actor.TryGetSocketWorld("halo_r", out var haloR);
        var haloMid = hasL && hasR ? (haloL + haloR) * .5f + Vector3.up * .08f : transform.position + Vector3.up * .5f;
        if (casting)
        {
            // the halo's glow and the turning ray ring behind it: brighten through the windup, a beat at the release, gone in the recovery
            overFloor.Billboard(camera, haloMid, Vector2.one * Mathf.Lerp(.35f, .6f, charge), 0f, PNHeraldArt.Soft, PNHeraldArt.Pale, .45f * charge * (1f - Smooth(0f, .2f, r)));
            float pulse = r >= 0f ? Mathf.Exp(-r / .1f) : 0f, end = 1f - Smooth(.1f, release + recovery, r);
            overFloor.Billboard(camera, haloMid + camera.transform.forward * .04f, Vector2.one * Mathf.Lerp(.45f, .8f, charge) * (1f + .25f * pulse), age * 40f, PNHeraldArt.Rays, PNHeraldArt.Pale * 1.5f, Mathf.Clamp01(.8f * charge + .4f * pulse) * end);
            // five stars appear round the halo one by one and draw in to a small cluster above it
            var cluster = haloMid + Vector3.up * .22f; float fade = 1f - Smooth(0f, .1f, r);
            for (int i = 0; i < GatherStars; i++)
            {
                float born = .05f + i * .08f, pop = Smooth(born, born + .07f, age), pull = EaseOut(Smooth(born + .05f, windup, age));
                float a = (i * 72f + 20f) * Mathf.Deg2Rad;
                var start = haloMid + right * Mathf.Cos(a) * .32f + up * Mathf.Sin(a) * .32f; var stop = cluster + right * Mathf.Cos(a) * .06f + up * Mathf.Sin(a) * .06f;
                above.Billboard(camera, Vector3.Lerp(start, stop, pull), Vector2.one * .075f * (1f + .4f * pull), age * 120f + i * 30f, PNHeraldArt.Star, PNHeraldArt.White * 1.5f, pop * fade);
            }
            if (r >= 0f && r <= .25f) above.Billboard(camera, cluster, Vector2.one * Mathf.Lerp(.2f, .45f, EaseOut(r / .06f)), r * 80f, PNHeraldArt.Flash, PNHeraldArt.White * 1.4f, 1f - Smooth(.03f, .25f, r));
            // the small wall round the feet grows through the windup
            if (r < 0f) gatherWall.Show(Feet() + Vector3.up * .02f, new Vector3(1f, Mathf.Lerp(.25f, 1f, EaseOut(charge)), 1f), PNHeraldArt.Pale, .8f * Smooth(.03f, .45f, age), age);
        }
        // the release: the wall spreads to the radius with an even floor line and twinkles on its edge
        if (r >= 0f && r <= RingSeconds)
        {
            float t = r / RingSeconds, at = RingRadius(age), fade = 1f - Smooth(.55f, 1f, t), width = .16f - .06f * t;
            ringWall.Show(feet + Vector3.up * .02f, new Vector3(at, WallHeight * Mathf.Lerp(1f, .55f, t), at), PNHeraldArt.Pale, .8f * fade, age);
            const int segments = 96; var center = feet + Vector3.up * .03f;
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2f / segments, a1 = (i + 1) * Mathf.PI * 2f / segments;
                var d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)); var d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                floor.Corners(center + d0 * (at - width * .5f), center + d1 * (at - width * .5f), center + d1 * (at + width * .5f), center + d0 * (at + width * .5f), PNHeraldArt.Line, .5f, .5f, PNHeraldArt.Pale * 1.3f, fade);
            }
            for (int i = 0; i < Twinkles; i++)
            {
                float a = (i * 30f + 7f) * Mathf.Deg2Rad, tw = .5f + .5f * Mathf.Sin(age * 40f + i * 2.1f);
                above.Billboard(camera, feet + new Vector3(Mathf.Cos(a) * at, .06f, Mathf.Sin(a) * at), Vector2.one * .11f * (.6f + .4f * tw), age * 200f + i * 40f, PNHeraldArt.Star, PNHeraldArt.White * 1.4f, fade * tw);
            }
        }
        // stars left where the wall passed: light as it reaches them, twinkle, drift down and fade
        for (int i = 0; i < LeftStars; i++)
        {
            float la = age - leftBorn[i]; if (la < 0f || la > LeftLife) continue;
            float blink = .6f + .4f * Mathf.Sin(i * 3f + age * 9f), alpha = Smooth(0f, .05f, la) * (1f - Smooth(.55f, LeftLife, la)) * blink;
            above.Billboard(camera, feet + leftAt[i] + Vector3.down * (.14f * la), Vector2.one * (.09f + (i % 3) * .03f) * (1f + .5f * (1f - Smooth(0f, .1f, la))), age * 70f + i * 37f, PNHeraldArt.Star, PNHeraldArt.White * 1.5f, alpha);
        }
    }

    // A tube with alpha by height (vertex colour): full at the floor edge, fading to the top.
    private static Mesh Tube(string name, float r, float height, float uScale, float vScale, int segments, int bands)
    {
        var v = new Vector3[(segments + 1) * (bands + 1)]; var uv = new Vector2[v.Length]; var c = new Color[v.Length]; var tri = new int[segments * bands * 6]; int k = 0;
        for (int i = 0; i <= segments; i++) for (int j = 0; j <= bands; j++)
        {
            float u = i / (float)segments, h = j / (float)bands, a = u * Mathf.PI * 2f; int n = i * (bands + 1) + j;
            v[n] = new Vector3(Mathf.Cos(a) * r, h * height, Mathf.Sin(a) * r); uv[n] = new Vector2(u * uScale, h * vScale);
            c[n] = new Color(1f, 1f, 1f, Mathf.Pow(1f - h, 1.6f) * Smooth(0f, .08f, h));
            if (i < segments && j < bands) { tri[k++] = n; tri[k++] = n + 1; tri[k++] = n + bands + 1; tri[k++] = n + 1; tri[k++] = n + bands + 2; tri[k++] = n + bands + 1; }
        }
        var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.vertices = v; mesh.uv = uv; mesh.colors = c; mesh.triangles = tri; mesh.RecalculateBounds(); return mesh;
    }
    private Wall MakeWall(string name, Mesh mesh, PNHeraldArt.Layer back, PNHeraldArt.Layer front)
    {
        MeshRenderer Part(string suffix, Material m)
        {
            var node = new GameObject(name + suffix) { layer = gameObject.layer }; node.transform.SetParent(root.transform, false);
            node.AddComponent<MeshFilter>().sharedMesh = mesh; var renderer = node.AddComponent<MeshRenderer>(); renderer.sharedMaterial = m; renderer.enabled = false;
            renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; return renderer;
        }
        return new Wall { Back = Part(" back", art.Get(back)), Front = Part(" front", art.Get(front)) };
    }
    private void Ensure()
    {
        if (root != null) return;
        root = new GameObject("Herald sidus effect") { hideFlags = HideFlags.DontSave, layer = gameObject.layer }; PNHeraldArt.Adopt(root, gameObject.scene);
        try
        {
            art = PNHeraldArt.Acquire();
            if (body == null) body = GetComponent<PNVisualBody>(); if (body != null) actor = body.Actor;
            above = new PNHeraldQuads("Herald sidus above", art.Get(PNHeraldArt.Layer.Above), gameObject.layer);
            overFloor = new PNHeraldQuads("Herald sidus halo", art.Get(PNHeraldArt.Layer.OverFloor), gameObject.layer);
            floor = new PNHeraldQuads("Herald sidus floor", art.Get(PNHeraldArt.Layer.Floor), gameObject.layer);
            foreach (var q in new[] { above, overFloor, floor }) q.Node.transform.SetParent(root.transform, false);
            gatherMesh = Tube("Herald gathering wall", GatherRadius, WallHeight, 4f, .8f, 64, 12);
            ringMesh = Tube("Herald spreading wall", 1f, 1f, 24f, .8f, 128, 8);
            gatherWall = MakeWall("Gathering wall", gatherMesh, PNHeraldArt.Layer.WallBack, PNHeraldArt.Layer.WallFront);
            ringWall = MakeWall("Spreading wall", ringMesh, PNHeraldArt.Layer.RingWallBack, PNHeraldArt.Layer.RingWallFront);
            PNCameraFacingSystem.Register(this); registered = true;
        }
        catch { Release(); throw; }
    }
    private void OnDisable() { Release(); }
    private void OnDestroy() { Release(); }
    public void Dispose() { Release(); }
    private void Release()
    {
        if (registered) { PNCameraFacingSystem.Unregister(this); registered = false; }
        above?.Dispose(); overFloor?.Dispose(); floor?.Dispose(); above = overFloor = floor = null;
        if (!ReferenceEquals(root, null)) { root.SetActive(false); PNHeraldArt.Destroy(root); }
        PNHeraldArt.Destroy(gatherMesh); PNHeraldArt.Destroy(ringMesh); gatherMesh = ringMesh = null;
        art?.Dispose(); art = null;
        root = null; gatherWall = ringWall = null; casting = tail = false; age = -1; feet = default;
    }
}
#endif
