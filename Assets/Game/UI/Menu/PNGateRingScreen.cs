#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

// EN: One card of a gate ring: what the ring needs to draw it. `Bind` (optional) lets the owner keep the name localised; 
// VI: Một thẻ của vòng cổng: tên, màu, ảnh, tên đối tượng, cách gắn dịch cho tên và mô tả.
internal sealed class PNGateEntry
{
    public string ObjectName, Name, Art; public int[] Accent;
    public Action<Label> BindName;
}

// EN: The ring of gates the pre-run screens share (Docs/ModeMenuPlan.md M3): up to five gates show at once; the ring turns without ends (two gates or fewer stand in a line with spring ends) by dragging, wheel, arrows / A D, gamepad d-pad or a click on a side gate;
//     picking the front gate (click, Enter / Space, gamepad A) calls `Picked`. The shared backdrop behind it comes from PNMenuBackdrop and takes the front gate's colour. The mode screen draws it with the hexagon gate,
//     the map screen with the rhombus gate (`PNGateGeometry`), so the two read differently at a glance; everything else is the same code.
// VI: Vòng cổng dùng chung cho các màn trước run: quay không đầu cuối bằng kéo, lăn chuột, phím mũi tên / A D, tay cầm; chọn cổng ở giữa gọi `Picked`. Màn chế độ dùng cổng lục giác, màn map dùng cổng thoi.
internal abstract class PNGateRingScreen : IPNMenuScreen
{
    private readonly int count;
    private readonly VisualElement root, ringHost;
    private readonly List<PNGateView> gates = new List<PNGateView>();
    private readonly List<Texture2D> loaded = new List<Texture2D>();
    private readonly int[] mixed = new int[3];
    private readonly int[] order, zs;
    private readonly int[][] accents;
    private readonly VisualElement[] items;
    private readonly PNGateGeometry geometry;
    private InputAction left, right, confirm;
    private float pos;
    private int target;
    private bool dragging, disposed;
    private Vector2 downPoint, lastPoint; private float downPos, lastTime, velocity, moved;
    private Color tint = Color.white;
    private Rect[] hit;
    // Two gates or fewer do not make a ring: a ring of two sends the other gate round the back when the front one is dragged away from it. They stand in a line instead; the ends pull back like a spring.
    private bool Linear => count <= 2;
    private int WrapN => Linear ? 1024 : count;

    protected PNGateRingScreen(string prefix, IReadOnlyList<PNGateEntry> entries, PNGateGeometry geometry, int startIndex)
    {
        if (entries == null || entries.Count == 0) throw new ArgumentException("At least one gate is needed.");
        count = entries.Count; this.geometry = geometry ?? PNGateGeometry.Gate;
        root = new VisualElement { name = prefix + "-screen", pickingMode = PickingMode.Position };
        Stretch(root);
        ringHost = new VisualElement { name = prefix + "-ring", pickingMode = PickingMode.Ignore }; Stretch(ringHost); root.Add(ringHost);
        order = new int[count]; zs = new int[count]; accents = new int[count][]; items = new[] { ringHost };
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i]; Texture2D art = null;
            if (!string.IsNullOrEmpty(entry.Art)) { art = Resources.Load<Texture2D>(entry.Art); if (art != null) loaded.Add(art); }
            var gate = new PNGateView(entry.Name, entry.Accent, art, this.geometry) { name = entry.ObjectName };
            entry.BindName?.Invoke(gate.NameLabel); gates.Add(gate); ringHost.Add(gate);
            order[i] = i; accents[i] = entry.Accent;
        }
        target = PNMenuMath.Mod(startIndex, count); pos = target;
        root.RegisterCallback<PointerDownEvent>(OnDown); root.RegisterCallback<PointerMoveEvent>(OnMove);
        root.RegisterCallback<PointerUpEvent>(OnUp); root.RegisterCallback<PointerCancelEvent>(_ => dragging = false);
        root.RegisterCallback<WheelEvent>(OnWheel);
        hit = new Rect[count];
    }

    // The owner reacts to the gate at `index` being picked.
    protected abstract void Picked(int index);

    private static void Stretch(VisualElement e) { e.style.position = Position.Absolute; e.style.left = 0; e.style.right = 0; e.style.top = 0; e.style.bottom = 0; }
    public VisualElement Root => root;
    // The whole ring fades and rises with the flow's item motion; the gates inside keep their own layout transforms.
    public IReadOnlyList<VisualElement> Items => items;
    public bool UsesBackdrop => true;
    public Color Tint => tint;
    public bool HandleBack() => false;
    public int FrontIndex => PNMenuMath.Mod(target, count);
    internal PNGateGeometry Geometry => geometry;

    public void Entered()
    {
        if (left != null) return;
        left = new InputAction("Gate left", InputActionType.Button); left.AddBinding("<Keyboard>/leftArrow"); left.AddBinding("<Keyboard>/a"); left.AddBinding("<Gamepad>/dpad/left");
        right = new InputAction("Gate right", InputActionType.Button); right.AddBinding("<Keyboard>/rightArrow"); right.AddBinding("<Keyboard>/d"); right.AddBinding("<Gamepad>/dpad/right");
        confirm = new InputAction("Gate confirm", InputActionType.Button); confirm.AddBinding("<Keyboard>/enter"); confirm.AddBinding("<Keyboard>/space"); confirm.AddBinding("<Gamepad>/buttonSouth");
        left.performed += _ => Turn(-1); right.performed += _ => Turn(1); confirm.performed += _ => Pick();
        left.Enable(); right.Enable(); confirm.Enable();
    }

    private static float Rubber(float d) => Mathf.Sign(d) * .35f * (1f - Mathf.Exp(-Mathf.Abs(d) * 1.2f));
    // A position past either end of a line of gates: resisted and settled back.
    private float Elastic(float raw) => raw < 0 ? Rubber(raw) : raw > count - 1 ? count - 1 + Rubber(raw - (count - 1)) : raw;
    private int Limit(int value) => Linear ? Mathf.Clamp(value, 0, count - 1) : value;
    public void Turn(int steps) { if (!disposed && count > 1) target = Limit(Mathf.RoundToInt(pos) + steps); }
    public void Pick() { if (!disposed && Mathf.Abs(pos - target) < .35f) Picked(FrontIndex); }

    private void OnDown(PointerDownEvent e)
    {
        dragging = true; moved = 0; downPoint = lastPoint = (Vector2)e.position; downPos = pos; velocity = 0; lastTime = Time.unscaledTime;
        root.CapturePointer(e.pointerId);
    }

    private void OnMove(PointerMoveEvent e)
    {
        if (!dragging) return;
        float spacing = PNMenuMath.DragSpacing(gates[0].Width);
        var p = (Vector2)e.position; float dx = p.x - downPoint.x; moved = Mathf.Max(moved, Mathf.Abs(dx));
        if (moved > 6f)
        {
            pos = Linear ? Elastic(downPos - dx / spacing) : downPos - dx / spacing;
            float now = Time.unscaledTime, dt = Mathf.Max(.001f, now - lastTime);
            velocity = (lastPoint.x - p.x) / dt / spacing; lastPoint = p; lastTime = now;
        }
    }

    private void OnUp(PointerUpEvent e)
    {
        if (!dragging) return; dragging = false; if (root.HasPointerCapture(e.pointerId)) root.ReleasePointer(e.pointerId);
        if (moved < 6f)
        {
            var p = root.WorldToLocal((Vector2)e.position); int hitIndex = -1; float bestZ = -1;
            for (int i = 0; i < hit.Length; i++)
            {
                var slot = PNMenuMath.Layout(i, pos, WrapN);
                if (slot.Visibility > .5f && hit[i].Contains(p) && slot.Z > bestZ) { bestZ = slot.Z; hitIndex = i; }
            }
            if (hitIndex >= 0)
            {
                int turn = Linear ? hitIndex - target : PNMenuMath.TurnFor(hitIndex, Mathf.RoundToInt(target), count);
                if (turn == 0) Picked(hitIndex); else target = Limit(Mathf.RoundToInt(target) + turn);
            }
            return;
        }
        target = count == 1 ? Mathf.RoundToInt(target) : Limit(PNMenuMath.Fling(Linear ? Mathf.Clamp(pos, 0, count - 1) : pos, velocity));
    }

    private void OnWheel(WheelEvent e)
    {
        float amount = Mathf.Abs(e.delta.x) > Mathf.Abs(e.delta.y) ? e.delta.x : e.delta.y;
        if (Mathf.Abs(amount) < .01f || count == 1) return;
        target = Limit(Mathf.RoundToInt(target) + (amount > 0 ? 1 : -1)); e.StopPropagation();
    }

    public void Tick(float dt)
    {
        if (disposed) return;
        if (!dragging) pos = PNMenuMath.Settle(pos, target, dt);
        float w = root.resolvedStyle.width, h = root.resolvedStyle.height;
        if (!float.IsFinite(w) || !float.IsFinite(h) || w < 2 || h < 2) return;
        float gateW = Mathf.Max(90f, Mathf.Min(h * .5f / 2.2f, w * .2f)) * geometry.CardScale; // the demo's width: about a quarter of the stage height, at most a fifth of its width
        float cx = w * .5f, cy = h * .54f, rise = h * PNMenuMath.RiseOfStage;
        int n = count;
        for (int i = 0; i < n; i++)
        {
            var gate = gates[i]; var slot = PNMenuMath.Layout(i, pos, WrapN);
            if (Mathf.Abs(gate.Width - gateW) > .5f) gate.SetWidth(gateW);
            float x = cx + slot.X * gateW, y = cy - slot.Rise * rise;
            gate.style.left = cx - gateW * .5f; gate.style.top = cy - gate.Height * .5f;
            gate.style.translate = new Translate(slot.X * gateW, -slot.Rise * rise);
            gate.style.scale = new Scale(new Vector2(slot.Scale, slot.Scale));
            gate.style.opacity = slot.Opacity; gate.style.display = slot.Visibility > .01f ? DisplayStyle.Flex : DisplayStyle.None;
            gate.SetFront(slot.Front);
            float sw = gateW * slot.Scale, sh = gate.Height * slot.Scale;
            hit[i] = new Rect(x - sw * .5f, y - sh * .5f, sw, sh);
        }
        // Painting order: far gates first. Re-sorted only when the order changes.
        for (int i = 0; i < n; i++) zs[i] = PNMenuMath.Layout(i, pos, WrapN).Z;
        for (int i = 1; i < n; i++) { int v = order[i], j = i - 1; while (j >= 0 && zs[order[j]] > zs[v]) { order[j + 1] = order[j]; j--; } order[j + 1] = v; }
        for (int k = 0; k < n; k++) if (ringHost[k] != gates[order[k]]) gates[order[k]].BringToFront();
        // The aura follows the nearest two accents.
        float q = Linear ? Mathf.Clamp(pos, 0, n - 1) : ((pos % n) + n) % n; int lo = Mathf.Min(Mathf.FloorToInt(q), n - 1), hi = Linear ? Mathf.Min(lo + 1, n - 1) : (lo + 1) % n;
        PNMenuMath.Mix(accents[lo], accents[hi], q - lo, mixed);
        tint = new Color(mixed[0] / 255f, mixed[1] / 255f, mixed[2] / 255f, 1f);
    }

    // The orbits and the travelling star belong to the shared backdrop (PNMenuBackdrop); this screen only draws the ring.
    public void Animate(bool entering, float elapsed) { }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var action in new[] { left, right, confirm }) { action?.Disable(); action?.Dispose(); }
        left = right = confirm = null;
        root.RemoveFromHierarchy();
    }
}
#endif
