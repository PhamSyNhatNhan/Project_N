using System;
using EveEngine;

// EN: One decor of a map (Docs/PlaceablePlan.md 3.9, PL7): a placeable that declares `decor: true`, put down by the map tool or a scatter step. It has no id and no code; it is the definition id, its centre
//     on the fine lattice (ticks of PNPlacementFine, from the world's corner), the picture style, the direction and a lift in centimetres (up or down, on top of the look's own `lift`). It lives in the
//     chunk of its centre (PNGridWorldData.DecorOf) and goes wherever that chunk goes: chunk format 3 (save, map file, the chunk channel).
// VI: Một món trang trí của bản đồ: mã định nghĩa, tâm trên lưới mịn, kiểu hình, hướng, độ nâng (cm). Không có mã vật, không đồng bộ riêng; nằm trong chunk chứa tâm và đi theo khối ô định dạng 3.
public static class PNGridDecorLimits
{
    // Per chunk: decor, and distinct definitions (the blob's own little palette). A lift is within +-10 m.
    public const int MaxPerChunk = 512, MaxKindsPerChunk = 16, IdChars = 128, MaxStyle = 15, MaxLiftCentimetres = 1000;
    // Bytes of one decor in the raw chunk form: kind 1, x 2, z 2, style and direction 1, lift 2.
    public const int RecordBytes = 8;
    // The decor section's largest size: the count (2), the kind count (1), the kinds (length byte + id), the records.
    public const int MaxSectionBytes = 3 + MaxKindsPerChunk * (1 + IdChars) + MaxPerChunk * RecordBytes;
}

public readonly struct PNGridDecor : IEquatable<PNGridDecor>
{
    public readonly string Definition;
    public readonly int Px, Pz;
    public readonly byte Style, Direction;
    public readonly short Lift;

    public PNGridDecor(string definition, int px, int pz, int style = 0, int direction = 0, int liftCentimetres = 0)
    {
        if (!ValidId(definition)) throw new ArgumentException("A decor names a placeable id of at most " + PNGridDecorLimits.IdChars + " characters.", nameof(definition));
        if (style < 0 || style > PNGridDecorLimits.MaxStyle) throw new ArgumentOutOfRangeException(nameof(style), "A decor's style is 0 to " + PNGridDecorLimits.MaxStyle + ".");
        if (direction < 0 || direction > 3) throw new ArgumentOutOfRangeException(nameof(direction), "A decor's direction is 0 to 3.");
        if (Math.Abs(liftCentimetres) > PNGridDecorLimits.MaxLiftCentimetres) throw new ArgumentOutOfRangeException(nameof(liftCentimetres), "A decor is lifted at most " + PNGridDecorLimits.MaxLiftCentimetres + " cm.");
        Definition = definition; Px = px; Pz = pz; Style = (byte)style; Direction = (byte)direction; Lift = (short)liftCentimetres;
    }
    public static bool ValidId(string id) => !string.IsNullOrEmpty(id) && id.Length <= PNGridDecorLimits.IdChars && EveId.TryParse(id, out _);
    public float LiftMetres => Lift / 100f;
    public bool Equals(PNGridDecor o) => string.Equals(Definition, o.Definition, StringComparison.Ordinal) && Px == o.Px && Pz == o.Pz && Style == o.Style && Direction == o.Direction && Lift == o.Lift;
    public override bool Equals(object obj) => obj is PNGridDecor o && Equals(o);
    public override int GetHashCode() { unchecked { return ((Definition?.GetHashCode() ?? 0) * 31 + Px) * 31 + Pz; } }
    public override string ToString() => Definition + " @" + Px + "," + Pz + (Style != 0 ? " s" + Style : "") + (Direction != 0 ? " d" + Direction : "") + (Lift != 0 ? " lift " + Lift + "cm" : "");
}
