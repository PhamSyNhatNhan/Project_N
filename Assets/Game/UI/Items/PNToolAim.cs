#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;

// A rectangle drawn on the ground around cells, white or red: what a placement would cover (PNItemHand) and what a tool points at when it has no picture (PNToolAim).
internal sealed class PNCellFrame : IDisposable
{
    public static readonly Color Allowed = new Color(1f, 1f, 1f, .95f), Refused = new Color(1f, .38f, .34f, .95f);
    private readonly string name; private LineRenderer line; private Material material;
    public bool Shown => line != null && line.enabled;
    public PNCellFrame(string name) { this.name = name; }
    public void Hide() { if (line != null) line.enabled = false; }
    public void Show(Vector3 origin, float x0, float z0, float x1, float z1, bool allowed)
    {
        if (line == null) Make();
        line.enabled = true; var o = origin + Vector3.up * .06f;
        line.SetPosition(0, o + new Vector3(x0, 0, z0)); line.SetPosition(1, o + new Vector3(x1, 0, z0));
        line.SetPosition(2, o + new Vector3(x1, 0, z1)); line.SetPosition(3, o + new Vector3(x0, 0, z1));
        line.startColor = line.endColor = allowed ? Allowed : Refused;
    }
    private void Make()
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave }; UnityEngine.Object.DontDestroyOnLoad(go);
        line = go.AddComponent<LineRenderer>(); line.positionCount = 4; line.loop = true; line.useWorldSpace = true; line.widthMultiplier = .06f;
        var shader = Shader.Find("Sprites/Default");
        if (shader != null) { material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave }; line.sharedMaterial = material; }
        line.sortingOrder = 20; line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; line.receiveShadows = false;
    }
    public void Dispose()
    {
        if (line != null) { UnityEngine.Object.Destroy(line.gameObject); line = null; }
        if (material != null) { UnityEngine.Object.Destroy(material); material = null; }
    }
}

// EN: What this machine's player would hit with the held tool (Docs/ToolWorkPlan.md 5, TW3): the thing under the pointer, outlined white when the tool works it and red when it does not (the same
//     functions the skill and the host use: PNToolWorkService.Aim, PNToolTargeting.Unfit). Drawing only. What only the host knows (a chest that holds items, a mod's lock) still looks white; the swing then
//     springs back and the reason is shown. While the button is held, only the kind of target the press began on counts (decision 6). Ground (TW4) has a frame around the 2 m cell that is dug.
// VI: Viền vật mà công cụ đang cầm nhắm tới: trắng là làm được, đỏ là không. Chỉ để nhìn; điều chỉ máy chủ biết (rương còn đồ) thì vẫn trắng.
internal sealed class PNToolAim : IDisposable
{
    private readonly PNCellFrame frame = new PNCellFrame("PN tool frame");
    private PNPlaceableLookView view; private PNToolTargetKind began; private bool pressed;
    public PNToolTarget Target { get; private set; }
    // Why the tool does nothing to it (a refusal code), or null.
    public string Unfit { get; private set; }
    public bool Framed => frame.Shown;
    // Where the target is in the scene, for the words of a pad or a phone (no pointer to stand beside); null without a target.
    public Vector3? Point { get; private set; }

    // `pressing`: the attack button of the device in use is down, and not on a button of the screen.
    public void Update(EveEntityLoader actor, bool shown, bool pressing)
    {
        var skill = !shown || actor == null ? null : actor.GetComponent<PNPlayerSkill>(); var tool = skill == null ? null : PNToolWorkService.ToolOf(skill);
        var controller = tool == null ? null : PNGridWorldController.Find(actor.LoadContext.Identity.World);
        if (controller == null || !controller.ItemTools) { Hide(); return; }
        if (!pressing) began = PNToolTargetKind.None;
        var target = PNToolWorkService.Aim(skill, tool, began);
        if (pressing && !pressed) began = target.Kind;
        pressed = pressing;
        var placed = target.Kind == PNToolTargetKind.Thing ? controller.Placements.Get(target.Id) : null;
        Target = target; float size = controller.Data.CellSize; Point = null;
        if (placed != null) { var a = placed.Area(size); Point = controller.Host.transform.position + new Vector3(a.X, PNToolTargeting.TallOf(placed) * .5f, a.Z); }
        else if (target.Kind == PNToolTargetKind.Ground) Point = controller.Host.transform.position + new Vector3((target.X + .5f) * size, 0, (target.Z + .5f) * size);
        if (placed == null)
        {
            Unfit = target.Kind == PNToolTargetKind.Ground ? controller.Ground?.Unfit(target.X, target.Z, tool.CreatePacket()) : null; Show(controller, null);
            if (target.Kind == PNToolTargetKind.Ground) { float c = controller.Data.CellSize; var g = PNItemPlacing.GroundCell(controller.Data, target.X, target.Z); frame.Show(controller.Host.transform.position, g.X0 * c, g.Z0 * c, (g.X1 + 1) * c, (g.Z1 + 1) * c, Unfit == null); }
            return;
        }
        Unfit = PNToolTargeting.Unfit(placed.Definition.Settings, tool.CreatePacket());
        Show(controller, placed);
    }
    private void Show(PNGridWorldController controller, PNPlacedObject placed)
    {
        var looks = controller.Looks; if (view != null && !ReferenceEquals(view, looks)) view.Outline(0, default);
        view = looks; bool allowed = Unfit == null;
        if (view != null && view.Outline(placed?.Id ?? 0, allowed ? PNCellFrame.Allowed : PNCellFrame.Refused) || placed == null) { frame.Hide(); return; }
        float s = controller.Data.CellSize; var r = placed.Region;
        if (placed.IsSmall) { var a = placed.Area(s); frame.Show(controller.Host.transform.position, a.X - a.SizeX * .5f, a.Z - a.SizeZ * .5f, a.X + a.SizeX * .5f, a.Z + a.SizeZ * .5f, allowed); return; }
        frame.Show(controller.Host.transform.position, r.X0 * s, r.Z0 * s, (r.X1 + 1) * s, (r.Z1 + 1) * s, allowed);
    }
    public void Hide() { Target = PNToolTarget.None; Unfit = null; Point = null; began = PNToolTargetKind.None; pressed = false; frame.Hide(); if (view != null) { view.Outline(0, default); view = null; } }
    public void Dispose() { Hide(); frame.Dispose(); }
}
#endif
