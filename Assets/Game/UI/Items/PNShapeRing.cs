#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The shape hammer's ring (Docs/PlaceablePlan.md 3.8, PL6): while the right button is held, the choices of the aimed ground (its one-cell shapes, each variant, then "automatic") stand in a
//     circle around the pointer; the one in the pointer's direction is lit and releasing the button picks it (released near the centre picks nothing). No block backdrop: a thin circle and the
//     shapes only, each drawn from its polygons. The choice the layer has now is marked. Drawing only; PNHandShapeBehavior opens it and uses what is lit.
// VI: Vòng chọn hình của búa: giữ chuột phải, các hình quanh con trỏ, hướng con trỏ sáng lên, thả ra là chọn. Không nền khối: một vòng mảnh và các hình.
internal sealed class PNShapeRing : VisualElement
{
    public const float MinRadius = 80f, Item = 30f, Gap = 9f, DeadZone = 22f;
    // The circle grows with the choices so they never overlap.
    public float Radius => Mathf.Max(MinRadius, choices.Count * (Item + Gap) / (2 * Mathf.PI));
    private readonly List<(PNGroundShape Shape, int Variant)> choices = new List<(PNGroundShape, int)>();
    private Vector2 centre;
    public Vector2 Centre => centre;
    public int Current { get; private set; } = -1;
    public int Lit { get; private set; } = -1;
    public int Count => choices.Count;
    public bool Shown => style.display == DisplayStyle.Flex;

    public PNShapeRing()
    {
        name = "shape-ring"; pickingMode = PickingMode.Ignore;
        style.position = Position.Absolute; style.left = 0; style.top = 0; style.right = 0; style.bottom = 0;
        style.display = DisplayStyle.None;
        generateVisualContent += Draw;
    }

    // `choices`: a null shape is the automatic stop. `centre` in panel coordinates.
    public void Open(IEnumerable<(PNGroundShape Shape, int Variant)> list, int current, Vector2 at)
    {
        choices.Clear(); choices.AddRange(list);
        Current = current; Lit = -1; centre = at;
        style.display = DisplayStyle.Flex; MarkDirtyRepaint();
    }
    public void Close() { style.display = DisplayStyle.None; Lit = -1; choices.Clear(); }

    // The pointer (panel coordinates): lights the choice in its direction, or none near the centre.
    public void Point(Vector2 at)
    {
        int lit = -1; var d = at - centre;
        if (choices.Count > 0 && d.magnitude >= DeadZone)
        {
            // the first choice stands at the top, the rest go clockwise
            float angle = Mathf.Atan2(d.x, -d.y); if (angle < 0) angle += 2 * Mathf.PI;
            float step = 2 * Mathf.PI / choices.Count;
            lit = Mathf.FloorToInt((angle + step * .5f) / step) % choices.Count;
        }
        if (lit != Lit) { Lit = lit; MarkDirtyRepaint(); }
    }

    private Vector2 Spot(int i)
    {
        float angle = 2 * Mathf.PI * i / Math.Max(1, choices.Count);
        return centre + new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * Radius;
    }

    private void Draw(MeshGenerationContext context)
    {
        if (choices.Count == 0) return;
        var p = context.painter2D;
        p.lineWidth = 1.5f; p.strokeColor = new Color(1f, 1f, 1f, .45f);
        p.BeginPath(); p.Arc(centre, Radius, 0f, 360f); p.Stroke();
        p.strokeColor = new Color(1f, 1f, 1f, .35f);
        p.BeginPath(); p.Arc(centre, DeadZone, 0f, 360f); p.Stroke();
        for (int i = 0; i < choices.Count; i++)
        {
            var at = Spot(i); bool lit = i == Lit; float size = lit ? Item * 1.25f : Item;
            var min = at - new Vector2(size, size) * .5f;
            var fill = lit ? new Color(1f, 1f, 1f, .95f) : new Color(1f, 1f, 1f, .7f);
            var (shape, variant) = choices[i];
            if (shape == null) Automatic(p, min, size, fill);
            else
                foreach (var polygon in shape.Polygons(variant))
                {
                    if (polygon.Count < 3) continue;
                    p.fillColor = fill; p.BeginPath();
                    for (int k = 0; k < polygon.Count; k++)
                    {
                        // ground z grows north, the panel's y grows down
                        var v = min + new Vector2(polygon.X(k) / (float)PNGroundLimits.Lattice * size, (1f - polygon.Z(k) / (float)PNGroundLimits.Lattice) * size);
                        if (k == 0) p.MoveTo(v); else p.LineTo(v);
                    }
                    p.ClosePath(); p.Fill();
                }
            // the cell's frame, thin, a dark line under a light one so it reads on light and dark ground; the current choice gets a second frame
            p.lineWidth = lit ? 3f : 2f; p.strokeColor = new Color(0f, 0f, 0f, .35f); Frame(p, min, size);
            p.lineWidth = lit ? 1.5f : 1f; p.strokeColor = lit ? new Color(1f, 1f, 1f, 1f) : new Color(1f, 1f, 1f, .6f);
            Frame(p, min, size);
            if (i == Current) { p.lineWidth = 1f; p.strokeColor = new Color(1f, .86f, .45f, .95f); Frame(p, min - new Vector2(4, 4), size + 8); }
        }
    }
    private static void Frame(Painter2D p, Vector2 min, float size)
    {
        p.BeginPath(); p.MoveTo(min); p.LineTo(min + new Vector2(size, 0)); p.LineTo(min + new Vector2(size, size)); p.LineTo(min + new Vector2(0, size)); p.ClosePath(); p.Stroke();
    }
    // "Automatic": a curved arrow in the cell (the rules round the layer again).
    private static void Automatic(Painter2D p, Vector2 min, float size, Color colour)
    {
        var c = min + new Vector2(size, size) * .5f; float r = size * .28f;
        p.lineWidth = 2.5f; p.strokeColor = colour; p.lineCap = LineCap.Round;
        p.BeginPath(); p.Arc(c, r, 200f, 470f); p.Stroke();
        float end = 470f * Mathf.Deg2Rad; var tip = c + new Vector2(Mathf.Cos(end), Mathf.Sin(end)) * r;
        p.fillColor = colour; p.BeginPath(); p.MoveTo(tip + new Vector2(-5f, -3f)); p.LineTo(tip + new Vector2(5f, -3f)); p.LineTo(tip + new Vector2(0f, 5f)); p.ClosePath(); p.Fill();
        p.lineCap = LineCap.Butt;
    }
}
#endif
