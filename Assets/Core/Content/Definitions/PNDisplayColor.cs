using System;
using System.Globalization;

// EN: Unity-independent opaque RGB colour (0..1) carried by registered definitions for presentation.
// VI: Màu RGB đục (0..1) không phụ thuộc Unity, gắn vào định nghĩa đã đăng ký để hiển thị.
public readonly struct PNDisplayColor : IEquatable<PNDisplayColor>
{
    public float R { get; }
    public float G { get; }
    public float B { get; }

    public PNDisplayColor(float r, float g, float b)
    {
        Check(r, nameof(r)); Check(g, nameof(g)); Check(b, nameof(b));
        R = r; G = g; B = b;
    }

    // Accepts "#rrggbb" or "rrggbb".
    public static PNDisplayColor FromHex(string hex)
    {
        if (hex == null) throw new ArgumentNullException(nameof(hex));
        string s = hex.StartsWith("#", StringComparison.Ordinal) ? hex.Substring(1) : hex;
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            throw new FormatException("Colour must be #rrggbb: " + hex);
        return new PNDisplayColor(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
    }

    public string ToHex() => "#" + Byte(R).ToString("x2", CultureInfo.InvariantCulture)
        + Byte(G).ToString("x2", CultureInfo.InvariantCulture) + Byte(B).ToString("x2", CultureInfo.InvariantCulture);

    public bool Equals(PNDisplayColor other) => R == other.R && G == other.G && B == other.B;
    public override bool Equals(object obj) => obj is PNDisplayColor other && Equals(other);
    public override int GetHashCode() => ToHex().GetHashCode();
    public override string ToString() => ToHex();

    private static int Byte(float v) => (int)Math.Round(v * 255f, MidpointRounding.AwayFromZero);
    private static void Check(float v, string name)
    {
        if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f || v > 1f) throw new ArgumentOutOfRangeException(name);
    }
}
