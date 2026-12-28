#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// The picture of the Starweaver while it weaves its web, placed by the run's age on every machine: the body's motion (`cast_web`), its golden needle held up like a spindle, and one gold thread end running up out of the needle's eye
// for each needle that has left, all of them jerked back at the snap. The needles and the threads across the field are the projectiles' and the blasts' own pictures.
public sealed class PNStarweaverWebView : IPNActionView
{
    public const string WebFact = "web";
    // The motion's own time: the snap is at this part of it whatever the number of needles.
    public const float SnapPhase = .9f;
    private readonly float windup, interval, recovery, glow; private PNVisualBody body; private PNStarweaverPresentation presentation; private PNStarweaverWebLight light; private int count; private float snapAt; private bool lead = true, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public int Needles => count;
    public float SnapAt => snapAt;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarweaverWebView(build);
    private PNStarweaverWebView(PNActionViewBuild build)
    {
        var skill = build.Skill; var p = (JObject)build.Data.Action.Perform; windup = p["windup"].Value<float>(); interval = p["interval"].Value<float>(); recovery = p["recovery"].Value<float>(); glow = p["glow"].Value<float>();
        // Until the fact comes (it is presented as the run begins) the largest web is assumed.
        count = p["maxCount"].Value<int>(); snapAt = windup + (count - 1) * interval + 1.5f + glow; body = skill.GetComponent<PNVisualBody>(); presentation = skill.GetComponent<PNStarweaverPresentation>(); body?.FaceAction(build.Direction);
        try { light = new PNStarweaverWebLight(skill.transform, skill.gameObject.layer); } catch { light?.Dispose(); throw; }
    }
    public static float Phase(float age, float snap, float rest) => age < snap ? SnapPhase * age / Mathf.Max(.01f, snap) : SnapPhase + (1f - SnapPhase) * Mathf.Clamp01((age - snap) / Mathf.Max(.01f, rest));
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return; float t = (float)age;
        if (lead) body?.PlayActionAt("cast_web", Phase(t, snapAt, recovery), 1d, seeking);
        presentation?.SetWebVisual(t, windup, interval, count, snapAt, glow); light?.Set(presentation, t, windup, interval, count, snapAt, glow);
    }
    public void Fact(string key, double[] values, double age) { if (!ended && key == WebFact && values != null && values.Length >= 2) { count = Mathf.Clamp((int)values[0], 1, PNStarweaverCombatContent.MaxNeedles); snapAt = Mathf.Max(.1f, (float)values[1]); } }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { light?.Hide(); }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; light?.Dispose(); light = null; presentation?.EndCastVisual(); presentation = null; body?.EndAction(); body = null; }
}

// The thread ends at the needle's eye and the light that gathers there. A pure function of the cast's age; it hangs on the needle, which the presentation has placed before it is drawn.
public sealed class PNStarweaverWebLight : IDisposable
{
    private const int Points = 22;
    private readonly GameObject root; private readonly List<Material> materials = new List<Material>(); private readonly LineRenderer[] ends = new LineRenderer[PNStarweaverCombatContent.MaxNeedles]; private readonly Material wire, halo, spark; private readonly Mesh quad;
    private readonly Transform eyeGlow, eyeSpark; private readonly Vector3[] path = new Vector3[Points]; private PNStarweaverPresentation needle; private float age, windup, interval, snapAt, glow; private int count; private bool shown, disposed;
    public int Shown { get; private set; }
    public PNStarweaverWebLight(Transform parent, int layer)
    {
        root = new GameObject("Starweaver web hold"); root.layer = layer; root.transform.SetParent(parent, false);
        try
        {
            wire = Make(13, null, new Color(1.25f, 1.15f, 1f), false, 3012); halo = Make(5, "Glow", new Color(.75f, .2f, 1.3f), true, 3011); spark = Make(1, null, new Color(1.6f, 1.1f, .4f), false, 3013);
            quad = new Mesh { name = "Web hold quad", hideFlags = HideFlags.HideAndDontSave, vertices = new[] { new Vector3(-.5f, -.5f, 0), new Vector3(.5f, -.5f, 0), new Vector3(.5f, .5f, 0), new Vector3(-.5f, .5f, 0) }, uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, triangles = new[] { 0, 1, 2, 0, 2, 3 }, colors = new[] { Color.white, Color.white, Color.white, Color.white } };
            for (int i = 0; i < ends.Length; i++) { var line = Child<LineRenderer>("Thread end " + i, wire); line.useWorldSpace = true; line.positionCount = Points; line.enabled = false; ends[i] = line; }
            eyeGlow = Child<MeshRenderer>("Light in the eye", halo).transform; eyeGlow.gameObject.AddComponent<MeshFilter>().sharedMesh = quad; eyeSpark = Child<MeshRenderer>("Spark in the eye", spark).transform; eyeSpark.gameObject.AddComponent<MeshFilter>().sharedMesh = quad; root.SetActive(false); PNViewCamera.Updated += OnView;
        }
        catch { Dispose(); throw; }
    }
    private Material Make(int mode, string mask, Color tint, bool additive, int queue)
    {
        var m = new Material(Resources.Load<Shader>("PNStarweaverEffects")) { name = "Starweaver web hold " + mode, hideFlags = HideFlags.HideAndDontSave, renderQueue = queue }; materials.Add(m); m.SetFloat("_Mode", mode); m.SetFloat("_DstBlend", additive ? 1 : 10); m.SetColor("_Tint", tint);
        m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); if (mask != null) m.SetTexture("_MainTex", Resources.Load<Texture2D>("StarweaverVfx/" + mask)); return m;
    }
    private T Child<T>(string name, Material material) where T : Renderer { var go = new GameObject(name); go.layer = root.layer; go.transform.SetParent(root.transform, false); var r = go.AddComponent<T>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return r; }
    public void Set(PNStarweaverPresentation from, float seconds, float start, float every, int needles, float snap, float brighten)
    { if (disposed) return; needle = from; age = seconds; windup = start; interval = every; count = Mathf.Min(needles, ends.Length); snapAt = snap; glow = brighten; shown = true; root.SetActive(true); OnView(); }
    public void Hide() { shown = false; if (root != null) root.SetActive(false); }
    private void OnView() => Render(PNViewCamera.Current);
    public void Render(Camera camera)
    {
        if (disposed || !shown || camera == null || needle == null) return;
        needle.TickWeapon(0f); root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); foreach (var m in materials) m.SetFloat("_FxTime", age);
        var eye = needle.EyePosition; var right = camera.transform.right; var up = camera.transform.up; var front = -camera.transform.forward * .012f; var facing = Quaternion.LookRotation(camera.transform.forward, up);
        float pull = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(1f - (snapAt - age) / Mathf.Max(.01f, glow))), after = age - snapAt, back = after > 0f ? 1f - Mathf.Clamp01(after / .14f) : 1f; Shown = 0;
        for (int i = 0; i < ends.Length; i++)
        {
            float since = age - (windup + i * interval), grown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(since / .22f)) * back; bool on = i < count && since > 0f && grown > .01f; ends[i].enabled = on; if (!on) continue; Shown++;
            // Fanned out over the body, the order mixed so they do not open like a hand of cards; slack at first, straight when it pulls.
            float place = count > 1 ? ((i * 5) % count) / (count - 1f) - .5f : 0f, angle = Mathf.Clamp(place, -.5f, .5f) * 2.35f, reach = (.40f + .10f * Mathf.Sin(i * 2.4f)) * grown; var way = right * Mathf.Sin(angle) + up * Mathf.Cos(angle); var across = right * Mathf.Cos(angle) - up * Mathf.Sin(angle);
            float kick = .05f * Mathf.Exp(-since * 9f) * Mathf.Sin(since * 40f);
            for (int j = 0; j < Points; j++)
            {
                float u = j / (Points - 1f), arch = Mathf.Sin(u * Mathf.PI); float sway = (Mathf.Sin(age * 3.1f + i * 1.9f - u * 2.6f) * .030f + kick) * (1f - pull) + Mathf.Sin(age * 88f + i) * .004f * pull;
                path[j] = eye + front + way * (reach * u) + across * (sway * arch + Mathf.Sin(age * 2.3f + i) * .035f * u * (1f - pull));
            }
            ends[i].SetPositions(path); ends[i].startWidth = .007f + .004f * pull; ends[i].endWidth = .004f; ends[i].startColor = Color.white; ends[i].endColor = new Color(1f, 1f, 1f, 0f);
        }
        wire.SetColor("_Tint", Color.Lerp(new Color(1.2f, 1.1f, .95f), new Color(2.6f, 2.2f, 1.7f), pull));
        float gather = Mathf.Clamp01(age / windup), burst = after > 0f ? Mathf.Clamp01(1f - after / .22f) : 0f, light = after > 0f ? burst : .35f * gather + .5f * pull + .4f * Mathf.Exp(-Mathf.Repeat(Mathf.Max(0f, age - windup), interval) * 14f) * (age > windup && age < windup + count * interval ? 1f : 0f);
        halo.SetFloat("_Opacity", light); eyeGlow.SetPositionAndRotation(eye + front * .5f, facing); eyeGlow.localScale = Vector3.one * (.13f + .10f * pull + .06f * burst);
        spark.SetFloat("_Opacity", Mathf.Clamp01(light * 1.2f)); eyeSpark.SetPositionAndRotation(eye + front * 1.5f, facing * Quaternion.Euler(0f, 0f, age * 40f)); eyeSpark.localScale = Vector3.one * (.05f + .04f * pull);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; shown = false; PNViewCamera.Updated -= OnView; foreach (var m in materials) Destroy(m); materials.Clear(); Destroy(quad); Destroy(root);
    }
    private static void Destroy(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
}
#endif
