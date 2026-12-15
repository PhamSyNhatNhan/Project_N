#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The picture of an item in the bag screen and the quick bar (Docs/ItemFoundationPlan.md IT5). An item that names an icon in Resources shows it; the shipped sample items have temporary shapes drawn
//     here (to be replaced by art); anything else shows a plain ring.
// VI: Hình của vật phẩm. Món khai icon trong Resources thì dùng; món mẫu có hình tạm vẽ bằng nét; còn lại là một vòng tròn.
internal sealed class PNItemIcon : VisualElement
{
    private string shown;
    private string shape = "";
    public PNItemIcon()
    {
        pickingMode = PickingMode.Ignore; AddToClassList("pn-item-icon");
        style.display = DisplayStyle.None;
        generateVisualContent += Draw;
    }
    // An item the loaded content does not know (a save made with other content) shows the plain ring, whatever its id says: the slot is not empty.
    public void Show(EveId? item, PNItemDefinition definition, bool unknown = false)
    {
        string id = item.HasValue ? item.Value.ToString() : null;
        if (id == shown) return;
        shown = id; shape = unknown ? "?" : item.HasValue ? item.Value.Path : "";
        var texture = definition != null && !string.IsNullOrEmpty(definition.Icon) ? Resources.Load<Texture2D>(definition.Icon) : null;
        style.backgroundImage = texture != null ? new StyleBackground(texture) : new StyleBackground(StyleKeyword.None);
        if (texture != null) shape = "";
        style.display = id == null ? DisplayStyle.None : DisplayStyle.Flex;
        MarkDirtyRepaint();
    }

    private void Draw(MeshGenerationContext context)
    {
        float w = contentRect.width, h = contentRect.height;
        if (shape.Length == 0 || w < 4 || h < 4) return;
        var p = context.painter2D; p.lineJoin = LineJoin.Round; p.lineCap = LineCap.Round;
        var edge = new Color(.12f, .16f, .21f, .85f);
        Vector2 At(float x, float y) => new Vector2(x * w, y * h);
        void Fill(Color color, params float[] xy)
        {
            p.fillColor = color; p.strokeColor = edge; p.lineWidth = Mathf.Max(1f, w * .04f);
            p.BeginPath(); p.MoveTo(At(xy[0], xy[1]));
            for (int i = 2; i < xy.Length; i += 2) p.LineTo(At(xy[i], xy[i + 1]));
            p.ClosePath(); p.Fill(); p.Stroke();
        }
        void Disc(Color color, float x, float y, float r)
        {
            p.fillColor = color; p.strokeColor = edge; p.lineWidth = Mathf.Max(1f, w * .04f);
            p.BeginPath(); p.Arc(At(x, y), r * w, 0f, 360f); p.ClosePath(); p.Fill(); p.Stroke();
        }
        switch (shape)
        {
            case "wood":
                Fill(new Color(.72f, .50f, .31f), .10f, .62f, .70f, .20f, .88f, .42f, .28f, .84f); Disc(new Color(.88f, .72f, .50f), .79f, .31f, .13f); break;
            case "health_potion":
                Fill(new Color(.85f, .92f, .95f), .40f, .10f, .60f, .10f, .60f, .40f, .40f, .40f); Disc(new Color(.90f, .33f, .42f), .50f, .62f, .29f);
                Fill(new Color(.62f, .45f, .30f), .37f, .06f, .63f, .06f, .63f, .16f, .37f, .16f); break;
            case "stone_block":
                Fill(new Color(.78f, .80f, .83f), .50f, .12f, .88f, .32f, .50f, .52f, .12f, .32f); Fill(new Color(.55f, .58f, .62f), .12f, .32f, .50f, .52f, .50f, .90f, .12f, .70f);
                Fill(new Color(.66f, .69f, .73f), .88f, .32f, .50f, .52f, .50f, .90f, .88f, .70f); break;
            case "torch":
                Fill(new Color(.62f, .43f, .27f), .43f, .46f, .57f, .46f, .55f, .92f, .45f, .92f); Fill(new Color(1f, .62f, .20f), .50f, .05f, .68f, .32f, .60f, .48f, .40f, .48f, .32f, .32f);
                Disc(new Color(1f, .90f, .50f), .50f, .36f, .08f); break;
            case "wooden_crate":
                Fill(new Color(.76f, .55f, .34f), .14f, .30f, .86f, .30f, .86f, .86f, .14f, .86f); Fill(new Color(.62f, .43f, .26f), .14f, .16f, .86f, .16f, .86f, .36f, .14f, .36f);
                Fill(new Color(.93f, .80f, .42f), .43f, .28f, .57f, .28f, .57f, .48f, .43f, .48f); break;
            case "practice_blade":
                Fill(new Color(.90f, .92f, .95f), .78f, .08f, .92f, .08f, .92f, .22f, .42f, .72f, .28f, .58f); Fill(new Color(.55f, .38f, .24f), .20f, .52f, .48f, .80f, .40f, .88f, .12f, .60f);
                Fill(new Color(.55f, .38f, .24f), .20f, .72f, .28f, .80f, .16f, .92f, .08f, .84f); break;
            case "ui_bag":
                p.strokeColor = Color.white; p.lineWidth = Mathf.Max(2f, w * .09f); p.BeginPath(); p.Arc(At(.5f, .34f), w * .18f, 180f, 360f); p.Stroke();
                Fill(new Color(.93f, .95f, .97f), .22f, .34f, .78f, .34f, .90f, .88f, .10f, .88f); break;
            case "practice_charm":
                Fill(new Color(1f, .84f, .45f), .50f, .08f, .60f, .40f, .92f, .50f, .60f, .60f, .50f, .92f, .40f, .60f, .08f, .50f, .40f, .40f); break;
            default:
                p.strokeColor = Color.white; p.lineWidth = Mathf.Max(1.5f, w * .08f); p.BeginPath(); p.Arc(At(.5f, .5f), w * .30f, 0f, 360f); p.Stroke(); break;
        }
    }
}
#endif
