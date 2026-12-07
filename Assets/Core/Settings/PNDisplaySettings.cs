using System;
using System.Globalization;

// Machine preferences of what is drawn and where (settings schema 8). Pure; the service applies them.
// How sharp the baked ground is. Device = not chosen: the device's own level (PC high, phone low).
public enum PNGroundDetail { Device = 0, High = 1, Medium = 2, Low = 3 }

public static class PNGroundDetails
{
    public const string DeviceId = "device", HighId = "high", MediumId = "medium", LowId = "low";
    public const int HighPixelsPerMetre = 64, MediumPixelsPerMetre = 32, LowPixelsPerMetre = 16;
    public static string Id(PNGroundDetail detail)
    {
        switch (detail)
        {
            case PNGroundDetail.Device: return DeviceId; case PNGroundDetail.High: return HighId;
            case PNGroundDetail.Medium: return MediumId; case PNGroundDetail.Low: return LowId;
            default: throw new ArgumentOutOfRangeException(nameof(detail));
        }
    }
    // Strict: the exact lowercase id, nothing else.
    public static PNGroundDetail Parse(string id)
    {
        switch (id)
        {
            case DeviceId: return PNGroundDetail.Device; case HighId: return PNGroundDetail.High;
            case MediumId: return PNGroundDetail.Medium; case LowId: return PNGroundDetail.Low;
            default: throw new FormatException("Unknown ground detail.");
        }
    }
    // The level in force on a device.
    public static PNGroundDetail Effective(PNGroundDetail chosen, bool phone) => chosen != PNGroundDetail.Device ? chosen : phone ? PNGroundDetail.Low : PNGroundDetail.High;
    public static int PixelsPerMetre(PNGroundDetail chosen, bool phone)
    {
        switch (Effective(chosen, phone))
        {
            case PNGroundDetail.High: return HighPixelsPerMetre;
            case PNGroundDetail.Medium: return MediumPixelsPerMetre;
            default: return LowPixelsPerMetre;
        }
    }
}

// Default = leave the window as the system opened it.
public enum PNWindowMode { Default = 0, Fullscreen = 1, Windowed = 2 }

public static class PNWindowModes
{
    public const string DefaultId = "default", FullscreenId = "fullscreen", WindowedId = "windowed";
    public static string Id(PNWindowMode mode)
    {
        switch (mode)
        {
            case PNWindowMode.Default: return DefaultId; case PNWindowMode.Fullscreen: return FullscreenId; case PNWindowMode.Windowed: return WindowedId;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }
    public static PNWindowMode Parse(string id)
    {
        switch (id)
        {
            case DefaultId: return PNWindowMode.Default; case FullscreenId: return PNWindowMode.Fullscreen; case WindowedId: return PNWindowMode.Windowed;
            default: throw new FormatException("Unknown window mode.");
        }
    }
}

// "default" (0 x 0, not chosen) or "WIDTHxHEIGHT".
public static class PNScreenSizes
{
    public const string DefaultId = "default";
    public const int MinWidth = 640, MinHeight = 360, Max = 16384;
    public static bool Valid(int width, int height) => width == 0 && height == 0 || width >= MinWidth && width <= Max && height >= MinHeight && height <= Max;
    public static string Id(int width, int height) => width == 0 ? DefaultId : width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture);
    public static void Parse(string id, out int width, out int height)
    {
        width = height = 0;
        if (id == DefaultId) return;
        var parts = (id ?? "").Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out width) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height) ||
            width == 0 || !Valid(width, height) || Id(width, height) != id) throw new FormatException("Unknown screen size.");
    }
}
