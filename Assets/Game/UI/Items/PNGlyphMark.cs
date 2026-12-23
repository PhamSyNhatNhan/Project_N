#if UNITY_5_3_OR_NEWER
using UnityEngine;
using UnityEngine.UIElements;

// EN: The white marks on the round buttons of the quick bar and the bag (close, other page), drawn as strokes. They were characters of the system font before,
//     and a phone has no picture for some of them (an empty box on a Galaxy S23 Ultra).
// VI: Ký hiệu trắng trên các nút tròn, vẽ bằng nét; trước đây là ký tự của phông hệ thống, điện thoại thiếu vài ký tự nên hiện ô trống.
internal sealed class PNGlyphMark : VisualElement
{
    internal enum Mark { Close, Page }
    private readonly Mark mark;
    public PNGlyphMark(Mark mark) { this.mark = mark; pickingMode = PickingMode.Ignore; AddToClassList("pn-glyph-mark"); generateVisualContent += Draw; }

    private void Draw(MeshGenerationContext context)
    {
        float s = Mathf.Min(contentRect.width, contentRect.height); if (s < 4) return;
        var o = contentRect.center - new Vector2(s, s) * .5f; Vector2 At(float x, float y) => o + new Vector2(x, y) * s;
        var p = context.painter2D; p.strokeColor = p.fillColor = Color.white; p.lineWidth = Mathf.Max(1.5f, s * .09f); p.lineCap = LineCap.Round; p.lineJoin = LineJoin.Round;
        void Line(params float[] xy) { p.BeginPath(); p.MoveTo(At(xy[0], xy[1])); for (int i = 2; i < xy.Length; i += 2) p.LineTo(At(xy[i], xy[i + 1])); p.Stroke(); }
        switch (mark)
        {
            case Mark.Close: Line(.2f, .2f, .8f, .8f); Line(.8f, .2f, .2f, .8f); break;
            case Mark.Page: Line(.1f, .34f, .88f, .34f); Line(.7f, .16f, .88f, .34f, .7f, .52f); Line(.9f, .7f, .12f, .7f); Line(.3f, .52f, .12f, .7f, .3f, .88f); break;
        }
    }
}
#endif
