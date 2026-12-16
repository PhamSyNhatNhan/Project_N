#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;

// The look the project's own editor windows share (map editor, ink editor): dark panels, rounded chips, no frames.
internal static class PNEditorStyle
{
    public static readonly Color Panel = new Color(.13f, .14f, .17f, .94f), Edge = new Color(1, 1, 1, .09f), Accent = new Color(.25f, .5f, .92f), Text = new Color(.87f, .88f, .91f), Dim = new Color(.6f, .62f, .67f), Field = new Color(.2f, .21f, .25f, 1f), Bar = new Color(.12f, .13f, .15f), Back = new Color(.1f, .11f, .13f);

    public static void Pad(IStyle s, float v) { s.paddingLeft = v; s.paddingRight = v; s.paddingTop = v; s.paddingBottom = v; }
    public static void Radius(IStyle s, float v) { s.borderTopLeftRadius = v; s.borderTopRightRadius = v; s.borderBottomLeftRadius = v; s.borderBottomRightRadius = v; }
    public static void Border(IStyle s, float w, Color c) { s.borderTopWidth = w; s.borderBottomWidth = w; s.borderLeftWidth = w; s.borderRightWidth = w; s.borderTopColor = c; s.borderBottomColor = c; s.borderLeftColor = c; s.borderRightColor = c; }

    public static Label Label(string text, bool dim = false, bool bold = false)
    {
        var l = new Label(text); l.style.color = dim ? Dim : Text; l.style.fontSize = 12; if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold; l.style.whiteSpace = WhiteSpace.Normal; return l;
    }
    public static Button Chip(string text, Action click, bool active = false)
    {
        var b = new Button(click) { text = text }; var s = b.style; s.backgroundColor = active ? Accent : Field; s.color = Text; Radius(s, 5); Border(s, 0, Color.clear);
        s.marginLeft = 0; s.marginRight = 4; s.marginTop = 2; s.marginBottom = 2; s.paddingLeft = 8; s.paddingRight = 8; s.paddingTop = 3; s.paddingBottom = 3; s.fontSize = 12; return b;
    }
    public static void Skin(VisualElement field)
    {
        field.style.marginLeft = 0; field.style.marginRight = 0; field.style.marginTop = 2; field.style.marginBottom = 2;
        field.Query<Label>().ForEach(l => l.style.color = Dim);
        field.Query<TextElement>(className: "unity-base-field__input").ForEach(t => t.style.color = Text);
        field.Query(className: "unity-base-field__input").ForEach(t => { t.style.backgroundColor = Field; Radius(t.style, 4); Border(t.style, 0, Color.clear); });
    }
}
#endif
