#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// How the scythe is held at one moment: where its zero (the bow's grip) is, how it is turned, and how large it is against the bow.
public struct PNStarreaperHold
{
    public Vector3 At; public Quaternion Turn; public float Big;
    public PNStarreaperHold(Vector3 at, Quaternion turn, float big) { At = at; Turn = turn; Big = big; }
    public static PNStarreaperHold Between(in PNStarreaperHold a, in PNStarreaperHold b, float u) => new PNStarreaperHold(Vector3.Lerp(a.At, b.At, u), Quaternion.Slerp(a.Turn, b.Turn, u), Mathf.Lerp(a.Big, b.Big, u));
}

// The Starreaper's scythe: the bow's upper limb on a long shaft, black steel with violet edges as long as it is the scythe. Every picture that shows it (the reap, the three forms of the scythe skill) poses it through this class.
public sealed class PNStarreaperScythe : IDisposable
{
    private readonly Transform home; private readonly float bowHeight; private readonly GameObject node, blade, shaft, plate; private readonly MeshRenderer[] steel; private readonly Material lit; private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
    public Transform Node => node.transform;
    public Material Dark { get; }                                    // of a scythe, or a copy of its blade, that is made of darkness
    public Mesh BladeMesh { get; }
    public float Mounted => PNStarreaperBowGeometry.Mount(bowHeight).y;
    public bool Shown => node != null && node.activeSelf;
    // What the shader is told now: 0 = it does not shine.
    public float Glow { get; private set; }

    public PNStarreaperScythe(Transform home, float bowHeight)
    {
        this.home = home; this.bowHeight = bowHeight;
        try
        {
            lit = Own(new Material(Resources.Load<Shader>("PNStarreaperWeapon")) { name = "Starreaper scythe", hideFlags = HideFlags.HideAndDontSave }); lit.SetTexture("_VeinTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); Dark = Own(PNStarreaperDarkBody.Material("Starreaper scythe in the dark", 2));
            node = Own(Child(home, "Starreaper scythe", home)); blade = Child(home, "Blade", node.transform); shaft = Child(home, "Shaft", node.transform); BladeMesh = PNStarreaperBowGeometry.Blade(bowHeight);
            steel = new[] { Part(blade, BladeMesh, Vector3.zero), Part(plate = Child(home, "Plate", node.transform), PNStarreaperBowGeometry.Plate(bowHeight, true), new Vector3(0, 0, -.024f)), Part(shaft, PNStarreaperBowGeometry.Shaft(bowHeight), Vector3.zero) };
            node.SetActive(false);
        }
        catch { Dispose(); throw; }
    }
    private T Own<T>(T item) where T : UnityEngine.Object { owned.Add(item); return item; }
    internal static GameObject Child(Transform home, string name, Transform parent) { var go = new GameObject(name) { layer = home.gameObject.layer }; go.transform.SetParent(parent, false); return go; }
    private MeshRenderer Part(GameObject on, Mesh mesh, Vector3 at)
    {
        Own(mesh); var go = Child(home, mesh.name, on.transform); go.transform.localPosition = at; go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = lit; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return r;
    }

    // The pose in which the blade's point looks along `tip` and the shaft along `shaft`.
    public static Quaternion Held(Vector3 tip, Vector3 shaft) => Quaternion.LookRotation(Vector3.Cross(-tip, shaft), shaft);
    // Upright beside the body, in its own plane: leaning `lean` degrees forward; `turned` 0 = the point of the blade looks at the target, 180 = behind it, where the bow's upper limb looks.
    public static Quaternion Upright(PNVisualActor actor, float side, float lean, float turned)
    {
        var plane = actor.transform.rotation * Quaternion.Euler(0f, side * -16f, 0f); var ahead = plane * Vector3.right * side; var up = plane * Vector3.up; float a = lean * Mathf.Deg2Rad, b = turned * Mathf.Deg2Rad;
        return Held((ahead * Mathf.Cos(a) - up * Mathf.Sin(a)) * Mathf.Cos(b) + plane * Vector3.back * Mathf.Sin(b), up * Mathf.Cos(a) + ahead * Mathf.Sin(a));
    }
    // As the bow itself is held: the pose in which the one turns into the other.
    public static PNStarreaperHold AsBow(Transform bow, float side) => new PNStarreaperHold(bow.position, Held(bow.rotation * Vector3.right * -side, bow.rotation * Vector3.up), 1f);
    public void Show(bool shown) { if (node.activeSelf != shown) node.SetActive(shown); if (!shown) Glow = 0f; }
    public void Put(in PNStarreaperHold hold, float size, float widened) => Put(node.transform, blade.transform, hold, size, widened);
    // Also for a copy of the blade (`bladeOf` on its own `node`).
    public void Put(Transform on, Transform bladeOf, in PNStarreaperHold hold, float size, float widened)
    {
        on.SetPositionAndRotation(hold.At, hold.Turn); float whole = hold.Big * size; var one = home.lossyScale; on.localScale = new Vector3(whole / one.x, whole / one.y, whole / one.z);
        var mount = PNStarreaperBowGeometry.Mount(bowHeight); bladeOf.localScale = new Vector3(widened, widened, 1f); bladeOf.localPosition = mount - new Vector3(mount.x * widened, mount.y * widened, 0f);
    }
    // `out` 0..1: how far the shaft has grown out of the bow's limb; `turned` 1 = it is the bow again.
    public void Grow(float grownOut, float turned)
    {
        float reach = Mathf.Lerp(.30f, 1f, grownOut) * Mathf.Lerp(1f, .52f, turned); shaft.transform.localScale = new Vector3(1f, reach, 1f); shaft.transform.localPosition = new Vector3(0f, PNStarreaperBowGeometry.Mount(bowHeight).y * (1f - reach), 0f);
        plate.transform.localScale = Vector3.one * Mathf.Max(.001f, turned);            // the bow's armour plate is only there as far as it is the bow
    }
    // `gone`: how far it has dissolved into darkness; `night` 1 = black steel with violet edges, 0 = the bow's own steel; `glow`: how much it shines.
    public void Light(float age, float gone, float night, float glow)
    {
        bool dim = gone > .001f; foreach (var r in steel) r.sharedMaterial = dim ? Dark : lit; Dark.SetFloat("_FxTime", age); Dark.SetFloat("_EchoHeight", .5f); Dark.SetFloat("_EchoDissolve", Mathf.Clamp01(gone)); Dark.SetFloat("_EchoGlow", .30f);
        lit.SetFloat("_Night", night); Dark.SetFloat("_EchoVein", night); lit.SetFloat("_ChargeGlow", Glow = glow);
    }
    // A place on the blade's back, 0 = at the shaft, 1 = its point.
    public Vector3 Edge(float u)
    {
        float at = Mathf.Clamp01(u) * (BackX.Length - 1); int i = Mathf.Min((int)at, BackX.Length - 2); float s = bowHeight / 362f, f = at - i;
        return blade.transform.TransformPoint(new Vector3((790f - Mathf.Lerp(BackX[i], BackX[i + 1], f)) * s, (1040f - Mathf.Lerp(BackY[i], BackY[i + 1], f)) * s, 0f));
    }
    private static readonly float[] BackX = { 812f, 872f, 950f, 1040f, 1104f, 1140f }, BackY = { 770f, 722f, 690f, 686f, 702f, 725f };
    // The light the shining blade throws around itself: along the whole of it, never one lump.
    public void Halo(PNStarchanterTone tone, Camera camera)
    {
        if (!Shown || Glow <= .02f) return; const int Parts = 9; float strength = Mathf.Min(1f, Glow * .6f), s = bowHeight / .34f * node.transform.lossyScale.x;
        for (int i = 0; i < Parts; i++) { float u = i / (Parts - 1f); tone.Quad(PNStarchanterTone.Layer.Light, Edge(u) + camera.transform.forward * .01f, camera.transform.right, camera.transform.up, .17f * s, .17f * s, PNStarchanterTone.Glow, PNStarchanterTone.Fade(tone.Paint.Body, .20f * strength * (1f - .35f * u))); }
    }
    public void Dispose() { foreach (var o in owned) if (o != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); } owned.Clear(); }
}

// The puppet dissolving into darkness and coming out of it: its dark copy, and the pool and wisps at the place it leaves or arrives at.
public sealed class PNStarreaperDarkBody : IDisposable
{
    private readonly Transform home; private readonly GameObject coat; private readonly MeshFilter filter; private readonly Material ink; private PNVisualActor actor; private PNGroundShadow shadow; private bool hidden, disposed;
    public PNStarreaperDarkBody(Transform home)
    {
        this.home = home; ink = Material("Starreaper body in the dark", 1); coat = PNStarreaperScythe.Child(home, "Starreaper darkness", home); filter = coat.AddComponent<MeshFilter>(); var r = coat.AddComponent<MeshRenderer>(); r.sharedMaterial = ink; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; coat.SetActive(false);
    }
    internal static Material Material(string name, float mode)
    {
        var m = new Material(Resources.Load<Shader>("PNStarreaperPierce")) { name = name, hideFlags = HideFlags.HideAndDontSave, renderQueue = 3011 }; m.SetFloat("_EchoMode", mode); m.SetFloat("_DstBlend", 10); m.SetTexture("_RainNoiseTex", Resources.Load<Texture2D>("StarreaperVfx/RainNoise")); m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); return m;
    }
    // `gone` 0..1. First the darkness comes over it, then it runs away from the feet up; on the other side the same backwards.
    public void Draw(PNVisualActor puppet, float gone, float age, Camera camera)
    {
        if (disposed) return; actor = puppet;
        bool hide = gone > .30f; if (hide != hidden) { hidden = hide; actor.Renderer.enabled = !hide; if (hide) actor.HideStrings(); else actor.LowerStrings(.18f); if (shadow == null) shadow = home.GetComponentInChildren<PNGroundShadow>(true); if (shadow != null) shadow.Suppressed = hide; }
        bool covered = gone > .001f; if (coat.activeSelf != covered) coat.SetActive(covered); if (!covered) return;
        filter.sharedMesh = actor.Mesh; coat.transform.SetPositionAndRotation(actor.transform.position - camera.transform.forward * .006f, actor.transform.rotation); var parent = home.lossyScale.x; coat.transform.localScale = actor.transform.lossyScale / Mathf.Max(1e-4f, parent);
        ink.SetTexture("_MainTex", actor.Renderer.sharedMaterial.GetTexture("_MainTex")); ink.SetFloat("_FxTime", age); ink.SetFloat("_EchoHeight", Mathf.Max(.1f, actor.Mesh.bounds.max.y)); ink.SetFloat("_EchoOpacity", Mathf.Clamp01(gone / .26f)); ink.SetFloat("_EchoDissolve", Mathf.Clamp01((gone - .30f) / .70f));
    }
    // Darkness that only covers it (`over` 0..1): its body stays, black with violet rims and veins, and while it runs (`running` 0..1) dark copies of it are left behind it along `back`, fading.
    private const int Copies = 3; private GameObject[] trail; private Material[] trailInk;
    public void Cover(PNVisualActor puppet, float over, float running, Vector3 back, float age, Camera camera)
    {
        if (disposed) return; ink.SetFloat("_EchoVein", 1f); Draw(puppet, .29f * Mathf.Clamp01(over), age, camera); if (running <= 0f && trail == null) return;
        if (trail == null)
        {
            trail = new GameObject[Copies]; trailInk = new Material[Copies];
            for (int i = 0; i < Copies; i++) { trailInk[i] = Material("Starreaper dark copy", 1); trailInk[i].renderQueue = 3009; trailInk[i].SetFloat("_EchoVein", 1f); trail[i] = PNStarreaperScythe.Child(home, "Starreaper dark copy", home); trail[i].AddComponent<MeshFilter>(); var r = trail[i].AddComponent<MeshRenderer>(); r.sharedMaterial = trailInk[i]; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; }
        }
        for (int i = 0; i < Copies; i++)
        {
            bool shown = running > 0f; if (trail[i].activeSelf != shown) trail[i].SetActive(shown); if (!shown) continue; float far = (i + 1f) / Copies; trail[i].GetComponent<MeshFilter>().sharedMesh = actor.Mesh; trail[i].transform.SetPositionAndRotation(actor.transform.position + back * (1.15f * far * running) + camera.transform.forward * (.012f * (i + 1)), actor.transform.rotation); trail[i].transform.localScale = coat.transform.localScale;
            trailInk[i].SetTexture("_MainTex", actor.Renderer.sharedMaterial.GetTexture("_MainTex")); trailInk[i].SetFloat("_FxTime", age); trailInk[i].SetFloat("_EchoHeight", Mathf.Max(.1f, actor.Mesh.bounds.max.y)); trailInk[i].SetFloat("_EchoOpacity", (.72f - .20f * i) * running); trailInk[i].SetFloat("_EchoDissolve", .04f + .13f * i);
        }
    }
    // The darkness it goes into (`into`, lasting `dissolve` seconds) and comes out of: a pool on the floor and dark wisps that go up with a few sparks. `t`: seconds since it began; `seed` tells the places of one cast apart.
    public static void Pool(PNStarchanterTone tone, Camera camera, Vector3 at, float t, bool into, float dissolve, int seed)
    {
        float life = into ? dissolve + .28f : .42f; if (t <= 0f || t >= life) return; var paint = tone.Paint; var right = camera.transform.right; var up = camera.transform.up; float u = t / life, pool = into ? Mathf.Sin(Mathf.Clamp01(u * 1.15f) * Mathf.PI) : 1f - Mathf.SmoothStep(0f, 1f, u);
        Color Shade(Color colour, float alpha) => PNStarchanterTone.Fade(colour, Mathf.Clamp01(alpha));
        tone.Quad(PNStarchanterTone.Layer.Floor, at + Vector3.up * .016f, Vector3.right, Vector3.forward, .95f * (.6f + .4f * pool), .95f * (.6f + .4f * pool), PNStarchanterTone.Glow, Shade(paint.Under, .85f * pool)); tone.Quad(PNStarchanterTone.Layer.Floor, at + Vector3.up * .018f, Vector3.right, Vector3.forward, .55f, .55f, PNStarchanterTone.Glow, Shade(paint.Body, .45f * pool));
        for (int k = 0; k < 13; k++)
        {
            float own = PNStarchanterTone.Hash(k + 61 + seed * 13), late = own * .35f, q = Mathf.Clamp01((u - late) / (1f - late)); if (q <= 0f || q >= 1f) continue; float swirl = k * 2.39996f + (into ? 1f : -1f) * q * 1.8f, wide = .16f * (into ? 1f - .55f * q : .35f + .65f * (1f - q));
            var p = at + right * (Mathf.Cos(swirl) * wide) + Vector3.up * (.05f + .42f * own + (into ? .22f * q : .10f * (1f - q))) - camera.transform.forward * (.03f + .02f * Mathf.Sin(swirl)); float s = (.15f + .10f * own) * (1f - .6f * q);
            tone.Quad(PNStarchanterTone.Layer.Light, p, right, up, s, s * 1.25f, PNStarchanterTone.Glow, Shade(paint.Under, .80f * Mathf.Sin(q * Mathf.PI)));
        }
        for (int k = 0; k < 12; k++) { float own = PNStarchanterTone.Hash(k + 91 + seed * 7), a = k * 2.39996f; tone.Grain(camera, at + right * (Mathf.Cos(a) * .15f) + Vector3.up * (.04f + .38f * own), right * Mathf.Cos(a), k + 30, t - own * .16f, .36f, .16f, .85f, .7f); }
    }
    // The puppet is itself again, whatever stopped the picture.
    public void Restore() { if (hidden && actor != null) { actor.Renderer.enabled = true; actor.ShowStrings(); if (shadow != null) shadow.Suppressed = false; } hidden = false; if (coat != null) coat.SetActive(false); if (trail != null) foreach (var copy in trail) if (copy != null) copy.SetActive(false); }
    public void Dispose()
    {
        if (disposed) return; Restore(); disposed = true; var owned = new List<UnityEngine.Object> { coat, ink }; if (trail != null) { owned.AddRange(trail); owned.AddRange(trailInk); } foreach (var o in owned) if (o != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    }
}

// A picture that takes the Starreaper's bow away while it shows something else in its hands. Owned and advanced by PNStarreaperPresentation; placed by the cast's age.
public interface IPNStarreaperHeld : IDisposable
{
    // It is over and may be thrown away.
    bool Finished { get; }
    // The bow is drawn by its own presentation, dissolved so far (0 = whole).
    bool ShowsBow { get; }
    float BowDissolve { get; }
    void SetAge(float seconds);
    // The cast is over or was stopped: the body is whole at once, what is still in the air goes out.
    void End();
    // One frame: `bow` is where the bow would be.
    void Draw(float dt, PNVisualActor puppet, Transform bow, Camera camera);
}
#endif
