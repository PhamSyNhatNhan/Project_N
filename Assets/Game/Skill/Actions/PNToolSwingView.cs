#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: The picture of one tool swing (Docs/ToolWorkPlan.md 5, TW3), a stand-in until the puppets have a swing of their own: the held item's icon (grip at its lower left, head at its upper right) sweeps an arc in
//     front of the body, in the plane that faces the camera. Built and driven by the engine on every machine that shows the run. What it needs comes as facts of the run: `tool` (which tool item, its
//     interval) and `bounce` (the hit was refused: the tool springs back instead of following through). An item without an icon is drawn as a plain stick.
// VI: Hình vung tạm: icon của món đang cầm quét một vòng cung trước mặt, máy nào cũng thấy. Bị từ chối thì dội ngược lại.
public sealed class PNToolSwingView : IPNActionView, IPNActionViewState
{
    // The picture is this big (metres, the icon's side) and turns around a point this high on the body.
    public const float Size = .95f, HandHeight = .62f, HandReach = .12f;
    // The arc, in degrees beside the way it is swung: raised, and where it ends.
    public const float Raised = 115f, Through = -40f;
    public const string ToolFact = "tool", BounceFact = "bounce";

    private static Mesh quad, mirrored; private static Texture2D stick; private static Material shared;
    private static readonly int MainTex = Shader.PropertyToID("_MainTex");
    // Evidence for checks: swings shown, the last tool shown, and the swings that sprang back.
    public static int Shown { get; private set; }
    public static int Bounced { get; private set; }
    public static string LastItem { get; private set; }

    private readonly PNSkill skill; private readonly Vector3 direction; private readonly float hitShare;
    private GameObject holder; private MeshRenderer renderer;
    private int item = -1; private float interval = .35f; private double bounceAt = -1, age; private bool ended;

    private PNToolSwingView(PNActionViewBuild build)
    {
        skill = build.Skill; direction = build.Direction; hitShare = (float?)build.Data.Action.Perform["hitAt"] ?? .5f;
    }
    public static IPNActionView Create(PNActionViewBuild build) => new PNToolSwingView(build);

    public bool HasTail => false;
    // What is in the hand holds for the whole swing: a machine that sees the swing late still draws the right tool.
    public bool IsState(string factKey) => factKey == ToolFact;
    public bool Lead { set { } }
    public void Result(in PNActionViewResult result) { }
    public void Fact(string key, double[] values, double at)
    {
        if (key == BounceFact) { if (bounceAt < 0) { bounceAt = at; Bounced++; } return; }
        if (key != ToolFact || values.Length < 2) return;
        item = (int)values[0]; interval = Mathf.Clamp((float)values[1], PNToolLimits.MinInterval, PNToolLimits.MaxInterval);
        Dress(); Pose();
    }
    public void Advance(double now, double rate, bool seeking)
    {
        if (ended) return;
        age = now; if (item < 0 && holder == null) return;
        if (holder == null) Dress();
        if (holder != null && !holder.activeSelf) holder.SetActive(true);
        Pose();
    }
    public void Hide() { if (holder != null) holder.SetActive(false); }
    public void End(PNActionViewEnd kind) { ended = true; if (holder != null) Object.Destroy(holder); holder = null; }

    // The holder with the item's picture.
    private void Dress()
    {
        var registry = skill.GetComponent<EveEntityLoader>()?.LoadContext?.Identity.World?.Session.Registry; if (registry == null) return;
        var entry = PNToolWorkService.ItemAt(registry, item); if (entry == null) return;
        var texture = string.IsNullOrEmpty(entry.Definition.Icon) ? null : Resources.Load<Texture2D>(entry.Definition.Icon);
        if (holder == null)
        {
            Ensure(); if (shared == null) return;
            holder = new GameObject("PN tool swing") { layer = skill.gameObject.layer }; holder.transform.SetParent(skill.transform, false);
            holder.AddComponent<MeshFilter>().sharedMesh = direction.x >= -.01f ? quad : mirrored;
            renderer = holder.AddComponent<MeshRenderer>(); renderer.sharedMaterial = shared; renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; renderer.receiveShadows = false;
            Shown++;
        }
        var block = new MaterialPropertyBlock(); block.SetTexture(MainTex, texture != null ? texture : stick); renderer.SetPropertyBlock(block);
        LastItem = entry.Identity.ToString();
    }

    // How far the arc is at `now` (1 = raised, 0 = the end): slowly up to speed, through the moment it hits, then it settles; after a bounce it springs back up.
    internal static float Arc(double now, float interval, float hitShare, double bounceAt)
    {
        float hit = Mathf.Max(.01f, interval * Mathf.Clamp(hitShare, .1f, .9f)), met = .26f;   // `met`: where the arc is when it hits
        if (bounceAt >= 0 && now >= bounceAt) { float b = Mathf.Clamp01((float)(now - bounceAt) / Mathf.Max(.05f, interval - hit)); return met + .42f * Mathf.Sin(Mathf.Min(1f, b * 1.6f) * Mathf.PI * .5f) * (1f - .35f * b); }
        if (now <= hit) { float t = (float)now / hit; return Mathf.Lerp(1f, met, t * t); }
        float s = Mathf.Clamp01((float)(now - hit) / Mathf.Max(.05f, interval - hit)); return met * (1f - s) * (1f - s);
    }
    private void Pose()
    {
        if (holder == null) return;
        float size = PNBodyScale.Of(skill);   // a bigger body holds a bigger tool (body_scale)
        var camera = PNViewCamera.Current; var f = camera != null ? camera.transform.forward : Vector3.forward;
        float pitch = PNCameraFacing.PitchDegrees(f.x, f.y, f.z), side = direction.x >= -.01f ? 1f : -1f;
        var plane = PNCameraFacing.Rotation(pitch, 0f);
        // the way it is swung, as it looks on the screen: the ground's depth is foreshortened by the pitch
        float aim = Mathf.Atan2(direction.z * Mathf.Sin(pitch * Mathf.Deg2Rad), direction.x) * Mathf.Rad2Deg;
        float angle = aim + side * Mathf.Lerp(Through, Raised, Arc(age, interval, hitShare, bounceAt));
        var out2 = new Vector3(Mathf.Cos(angle * Mathf.Deg2Rad), Mathf.Sin(angle * Mathf.Deg2Rad), 0f) * (HandReach * size);
        // in front of the body when it is swung toward the camera or sideways, behind it when away
        float depth = (direction.z > .35f ? .12f : -.12f) * size;
        holder.transform.SetPositionAndRotation(skill.transform.position + plane * (new Vector3(0f, HandHeight * size, depth) + out2), plane * Quaternion.Euler(0f, 0f, angle - 45f));
        var parent = skill.transform.lossyScale; holder.transform.localScale = new Vector3(size * Size / Safe(parent.x), size * Size / Safe(parent.y), size * Size / Safe(parent.z));
    }
    private static float Safe(float v) => Mathf.Abs(v) < 1e-4f ? 1f : v;

    private static void Ensure()
    {
        if (shared == null) { var shader = Shader.Find("Sprites/Default"); if (shader != null) shared = new Material(shader) { name = "PN tool swing", hideFlags = HideFlags.HideAndDontSave }; }
        if (quad == null) { quad = Quad(false); mirrored = Quad(true); }
        if (stick != null) return;
        // a plain stick from the lower left to the upper right
        const int n = 64; stick = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "PN tool swing stick", hideFlags = HideFlags.HideAndDontSave }; var pixels = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            float along = (x + y) * .5f, off = Mathf.Abs(x - y) * .7071f;
            if (along < 5 || along > n - 6 || off > 3.5f) continue;
            pixels[y * n + x] = off > 2f ? new Color32(48, 34, 30, 255) : new Color32(150, 108, 72, 255);
        }
        stick.SetPixels32(pixels); stick.Apply(false);
    }
    // One metre, turning around its grip (the lower left corner, a little in). The mirrored one is turned over its own diagonal, so the head keeps pointing the way it is swung.
    private static Mesh Quad(bool flip)
    {
        const float grip = .12f; var mesh = new Mesh { name = flip ? "PN tool swing (mirrored)" : "PN tool swing", hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = new[] { new Vector3(-grip, -grip), new Vector3(1 - grip, -grip), new Vector3(1 - grip, 1 - grip), new Vector3(-grip, 1 - grip) };
        mesh.uv = flip ? new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right } : new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
        mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white }; mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 }; mesh.RecalculateBounds(); return mesh;
    }
}
#endif
