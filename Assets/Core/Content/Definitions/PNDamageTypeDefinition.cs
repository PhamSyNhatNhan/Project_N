using System;
using EveEngine;

// EN: Defines a damage category and how much final defense applies to it.
// VI: Định nghĩa loại sát thương và tỷ lệ DEF cuối áp dụng cho loại đó.
public class PNDamageTypeDefinition : EveIIdentified
{
    public virtual EveId Id { get; }
    public virtual double DefenseFactor { get; }
    // Popup: bright hue for damage numbers over the world. Panel: deeper tone of the same hue for text on light UI.
    public virtual PNDisplayColor PopupColor { get; }
    public virtual PNDisplayColor PanelColor { get; }

    public PNDamageTypeDefinition(EveId id, double defenseFactor, PNDisplayColor popupColor, PNDisplayColor panelColor)
    {
        if (!id.IsValid) throw new ArgumentException("Damage type ID is required.", nameof(id));
        if (double.IsNaN(defenseFactor) || double.IsInfinity(defenseFactor) || defenseFactor < 0d)
            throw new ArgumentOutOfRangeException(nameof(defenseFactor));
        Id = id;
        DefenseFactor = defenseFactor;
        PopupColor = popupColor;
        PanelColor = panelColor;
    }
}
