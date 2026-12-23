#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// EN: The slash of held weapons (Docs/SandboxControlsPlan.md 13, SC4): a look a strike NAMES in its data (`"look": "project_n:held_slash"` in the perform payload of a `project_n:combo_strike_action`), so a new
//     weapon, a mod's too, gets it with one line and no code. It is drawn on every machine that shows the run, from the run's age alone, one slash for each of the strike's `hits`, on that hit's own sector
//     (radius, angle, yawDegrees; a `box` strike gets the sector that covers its far edge) at the size the hit really has (`melee_scale`). Its colour is the sandbox's (PNSandboxEffectColour), never the data's.
//     Three ribbons of All In 1 materials (Resources/PNVfx/HeldSlash, exported from Assets/VFX/AllIn1/Prefabs/HeldSlash.prefab) in one mesh: a grey underlay that carries it on pale ground, the blade, a thin
//     bright edge on the hit radius. The head is home at the hit, the tail leaves after it, the rest breaks up. Edit Mode preview: Assets/Tests/Core/PNHeldSlashPreview.cs draws with this same class.
// VI: Hình chém chung của vũ khí cầm tay: đòn gọi tên nó trong dữ liệu, máy nào cũng vẽ theo tuổi của đòn, mỗi hit một nhát đúng vùng đánh và đúng cỡ. Màu lấy ở chỗ chung của sandbox.
public sealed class PNHeldSlashLook : PNLook
{
    public static readonly EveId Prewarm = EveId.Parse("project_n:prewarm_held_slash");
    // Evidence for checks: slashes drawn at least once on this machine, and how far the last one reached.
    public static int Drawn { get; private set; }
    public static float LastReach { get; private set; }

    private readonly List<PNHeldSlash> slashes = new List<PNHeldSlash>();
    private bool drawn;

    public PNHeldSlashLook(PNLookBuild build)
    {
        var strike = build.Data.Action.Perform as JObject; if (!(strike?["hits"] is JArray hits)) return;
        float duration = strike["duration"].Value<float>(), scale = (float)build.Scale; var colour = PNSandboxEffectColour.Of(build.Skill); var aim = new Vector3(build.Direction.x, 0f, build.Direction.z);
        if (aim.sqrMagnitude < 1e-6f) aim = Vector3.forward;
        float radius, angle;
        if (strike["box"] is JObject box) { float width = box["width"].Value<float>(), length = box["length"].Value<float>(); radius = length; angle = Mathf.Clamp(2f * Mathf.Atan2(width * .5f, length) * Mathf.Rad2Deg, 40f, 180f); }
        else { radius = strike["radius"].Value<float>(); angle = strike["angle"].Value<float>(); }
        foreach (var hit in hits)
            slashes.Add(new PNHeldSlash(build.Skill.transform, Quaternion.AngleAxis(hit["yawDegrees"]?.Value<float>() ?? 0f, Vector3.up) * aim, (hit["radius"]?.Value<float>() ?? radius) * scale,
                hit["angle"]?.Value<float>() ?? angle, hit["at"].Value<float>(), duration, colour));
    }
    public override void Advance(double age, double rate, bool seeking)
    {
        foreach (var slash in slashes) if (slash.Sample((float)age) && !drawn) { drawn = true; Drawn++; LastReach = slash.Radius; }
    }
    public override void End(PNActionViewEnd kind) { foreach (var slash in slashes) slash.Dispose(); slashes.Clear(); }

    // The three materials' shader variants go into the warm-up queue instead of compiling at the first strike.
    internal static void Warm() { foreach (var material in PNHeldSlash.Materials) if (material != null && material.shader != null) PNShaderWarmup.Enqueue(material.shader, material.shaderKeywords); }
}

// One slash laid on a sector: a mesh rebuilt from an age, one renderer. The owner of the picture calls Sample and Dispose; there is no clock here.
public sealed class PNHeldSlash : IDisposable
{
    public const string Folder = "PNVfx/HeldSlash/";
    // `Width` metres at its widest for a sector of 1.7 m, `Outer` its outer edge as a part of the radius, `Belly` where it is widest (0 tail .. 1 head), `Linger` how much longer its tail stays, `White` how far
    // its colour goes to white, `Light` its strength. The order is the drawing order and the order of the materials.
    private readonly struct Ribbon
    {
        public readonly string Name; public readonly float Width, Outer, Belly, Linger, Light, White; public readonly bool Under;
        public Ribbon(string name, float width, float outer, float belly, float linger, float light, float white, bool under) { Name = name; Width = width; Outer = outer; Belly = belly; Linger = linger; Light = light; White = white; Under = under; }
    }
    private static readonly Ribbon[] Ribbons =
    {
        new Ribbon("Under", 1.18f, 1.015f, .68f, .03f, .55f, 0f, true),
        new Ribbon("Blade", .82f, 1f, .68f, 0f, 1.15f, .05f, false),
        new Ribbon("Edge", .30f, 1.005f, .74f, 0f, 1.1f, .8f, false),
    };
    private const float ModelRadius = 1.7f, Height = .42f, Lead = .085f, Rest = .24f, Tilt = 13f;
    private const int Columns = 48, Rows = 2, PerRibbon = (Columns + 1) * (Rows + 1), Order = 10;
    // Shared scratch: the pictures are drawn one after another on the main thread.
    private static readonly Vector3[] Points = new Vector3[PerRibbon * 3], Normals = new Vector3[PerRibbon * 3];
    private static readonly Vector2[] Uv = new Vector2[PerRibbon * 3];
    private static readonly Color[] Colors = new Color[PerRibbon * 3];
    private static readonly int TimeOn = Shader.PropertyToID("_VfxTimeOn"), TimeValue = Shader.PropertyToID("_VfxTime");
    private static Material[] materials;
    public static Material[] Materials
    {
        get
        {
            if (materials != null && materials[0] != null) return materials;
            materials = new Material[Ribbons.Length];
            for (int i = 0; i < Ribbons.Length; i++) if ((materials[i] = Resources.Load<Material>(Folder + Ribbons[i].Name)) == null) Debug.LogError("Missing effect material " + Folder + Ribbons[i].Name);
            return materials;
        }
    }

    public float Radius { get; }
    private readonly float angle, at, lead, pace; private readonly Color tint;
    private readonly GameObject node; private readonly Mesh mesh; private readonly MeshRenderer renderer; private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();

    // `at` is the age of the hit, `duration` the whole Action: a strike with little time after its hit gets a quicker tail, so the picture ends with it.
    public PNHeldSlash(Transform owner, Vector3 direction, float radius, float angle, float at, float duration, Color colour)
    {
        Radius = radius; this.angle = angle; this.at = at; lead = Mathf.Clamp(at, .02f, Lead); pace = Mathf.Max(1f, Rest / Mathf.Max(.06f, duration - at)); tint = colour.linear;
        node = new GameObject("PN held slash") { layer = owner.gameObject.layer }; node.transform.SetParent(owner, false); node.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
        mesh = new Mesh { name = node.name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic();
        mesh.SetVertices(Points); mesh.subMeshCount = Ribbons.Length;
        for (int i = 0; i < Ribbons.Length; i++) mesh.SetTriangles(Strip(i), i, false);
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (radius * 2.6f + 2f));
        node.AddComponent<MeshFilter>().sharedMesh = mesh; renderer = node.AddComponent<MeshRenderer>(); renderer.sharedMaterials = Materials;
        renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.sortingOrder = Order; renderer.enabled = false;
    }

    // Draws the picture of one age of the Action. False when nothing of it shows at that age.
    public bool Sample(float age)
    {
        if (node == null) return false;
        float t = age - at, after = t * pace; bool any = false; float scale = Radius / ModelRadius, slope = Mathf.Tan(Tilt * Mathf.Deg2Rad), head = Out((t + lead) / lead);
        for (int i = 0; i < Ribbons.Length; i++)
        {
            var ribbon = Ribbons[i]; float tail = In(after / (.20f + ribbon.Linger)), gone = Mathf.InverseLerp(.03f, .21f + ribbon.Linger, after); bool on = t > -lead && head - tail > .01f && gone < 1f; any |= on;
            float radius = Radius * ribbon.Outer, width = on ? ribbon.Width * scale * Mathf.Lerp(1f, .35f, Mathf.InverseLerp(.02f, .20f, after)) : 0f; var paint = Paint(ribbon);
            for (int c = 0, n = i * PerRibbon; c <= Columns; c++)
            {
                float u = c / (float)Columns, way = (angle * .5f - angle * Mathf.Lerp(tail, head, u)) * Mathf.Deg2Rad, across = Mathf.Sin(way), along = Mathf.Cos(way);
                float shape = u < ribbon.Belly ? Mathf.Sin(u / ribbon.Belly * Mathf.PI * .5f) : Mathf.Pow(Mathf.Max(0f, Mathf.Cos((u - ribbon.Belly) / (1f - ribbon.Belly) * Mathf.PI * .5f)), .55f);
                paint.a = 1f - Mathf.Clamp01(gone * 1.5f - u * .5f);
                for (int r = 0; r <= Rows; r++, n++)
                {
                    float v = r / (float)Rows, reach = radius - width * shape * (1f - v);
                    Points[n] = on ? new Vector3(across * reach, Height * scale + slope * reach * across * .7f, along * reach) : Vector3.zero; Uv[n] = new Vector2(u, v); Colors[n] = paint; Normals[n] = Vector3.up;
                }
            }
        }
        renderer.enabled = any; if (!any) return false;
        const MeshUpdateFlags quick = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
        mesh.SetVertices(Points, 0, Points.Length, quick); mesh.SetNormals(Normals, 0, Normals.Length, quick); mesh.SetUVs(0, Uv, 0, Uv.Length, quick); mesh.SetColors(Colors, 0, Colors.Length, quick);
        block.SetFloat(TimeOn, 1f); block.SetFloat(TimeValue, age); renderer.SetPropertyBlock(block); return true;
    }
    public void Dispose() { if (node == null) return; Free(mesh); Free(node); }

    private Color Paint(in Ribbon ribbon)
    {
        if (ribbon.Under) return new Color(tint.r * tint.r * ribbon.Light, tint.g * tint.g * ribbon.Light, tint.b * ribbon.Light + .012f);
        var paint = Color.Lerp(tint, Color.white, ribbon.White); return new Color(paint.r * ribbon.Light, paint.g * ribbon.Light, paint.b * ribbon.Light);
    }
    private static int[] Strip(int ribbon)
    {
        var triangles = new int[Columns * Rows * 6]; int n = 0, first = ribbon * PerRibbon;
        for (int c = 0; c < Columns; c++) for (int r = 0; r < Rows; r++) { int a = first + c * (Rows + 1) + r, b = a + Rows + 1; triangles[n++] = a; triangles[n++] = a + 1; triangles[n++] = b; triangles[n++] = b; triangles[n++] = a + 1; triangles[n++] = b + 1; }
        return triangles;
    }
    private static float Out(float t) { t = Mathf.Clamp01(t); return 1f - (1f - t) * (1f - t); }
    private static float In(float t) { t = Mathf.Clamp01(t); return t * t; }
    private static void Free(Object item) { if (Application.isPlaying) Object.Destroy(item); else Object.DestroyImmediate(item); }
}
#endif
