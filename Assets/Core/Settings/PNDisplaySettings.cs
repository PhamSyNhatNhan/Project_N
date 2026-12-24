using System;
using System.Globalization;

// Machine preferences of what is drawn and where (settings schemas 8 and 10). Pure; the service applies them.
// How sharp the baked ground is. Device = not chosen: the device's own level (PC high, a phone with much memory medium, one with less low; the user, 2026-12-24).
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
    // The level in force on a device; `memory` is what a phone reports (MB; 0 = unknown, taken for little).
    public static PNGroundDetail Effective(PNGroundDetail chosen, bool phone, int memory)
        => chosen != PNGroundDetail.Device ? chosen : !phone ? PNGroundDetail.High : memory >= PNPictureBudget.LargePhoneMemory ? PNGroundDetail.Medium : PNGroundDetail.Low;
    public static int PixelsPerMetre(PNGroundDetail chosen, bool phone, int memory)
    {
        switch (Effective(chosen, phone, memory))
        {
            case PNGroundDetail.High: return HighPixelsPerMetre;
            case PNGroundDetail.Medium: return MediumPixelsPerMetre;
            default: return LowPixelsPerMetre;
        }
    }
}

// How much memory the pictures of a grid world may take (settings schema 10). Device = not chosen: the machine's own level. What a level means on a machine, and the most it can bear, is PNPictureBudget's.
public enum PNPictureMemory { Device = 0, Low = 1, Medium = 2, High = 3 }

public static class PNPictureMemories
{
    public const string DeviceId = "device", LowId = "low", MediumId = "medium", HighId = "high";
    public static string Id(PNPictureMemory memory)
    {
        switch (memory)
        {
            case PNPictureMemory.Device: return DeviceId; case PNPictureMemory.Low: return LowId;
            case PNPictureMemory.Medium: return MediumId; case PNPictureMemory.High: return HighId;
            default: throw new ArgumentOutOfRangeException(nameof(memory));
        }
    }
    public static PNPictureMemory Parse(string id)
    {
        switch (id)
        {
            case DeviceId: return PNPictureMemory.Device; case LowId: return PNPictureMemory.Low;
            case MediumId: return PNPictureMemory.Medium; case HighId: return PNPictureMemory.High;
            default: throw new FormatException("Unknown picture memory.");
        }
    }
}

// How finely a phone draws the scene, in percent of its screen a side (settings schema 10); 0 = not chosen. Buttons and menus are always drawn at the full screen. A PC has its window size for this and ignores it.
public static class PNRenderScales
{
    public const string DeviceId = "device";
    public const int Device = 0, Full = 100, Min = 50;
    // What the settings screen offers. A file may hold any valid percentage, so the offer can change without making older files invalid.
    public static readonly int[] Offered = { 100, 85, 70 };
    public static bool Valid(int percent) => percent == Device || percent >= Min && percent <= Full;
    public static string Id(int percent) => !Valid(percent) ? throw new ArgumentOutOfRangeException(nameof(percent)) : percent == Device ? DeviceId : percent.ToString(CultureInfo.InvariantCulture);
    public static int Parse(string id)
    {
        if (id == DeviceId) return Device;
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int percent) || percent == Device || !Valid(percent) || Id(percent) != id) throw new FormatException("Unknown render scale.");
        return percent;
    }
    public static int Effective(int chosen, bool phone) => phone && chosen != Device ? chosen : Full;
}

// One choice for all the rows above it covers: the ground, the picture memory and, on a phone, how finely the scene is drawn. It is never stored: it is what the rows amount to, so the two cannot disagree.
// Shadow, ink and frame rate are taste and stay out of it.
public enum PNGraphicsLevel { Custom = 0, Automatic = 1, Low = 2, Medium = 3, High = 4 }

public static class PNGraphicsLevels
{
    public static readonly PNGraphicsLevel[] Choices = { PNGraphicsLevel.Automatic, PNGraphicsLevel.Low, PNGraphicsLevel.Medium, PNGraphicsLevel.High };
    public static string Id(PNGraphicsLevel level)
    {
        switch (level)
        {
            case PNGraphicsLevel.Custom: return "custom"; case PNGraphicsLevel.Automatic: return "auto"; case PNGraphicsLevel.Low: return "low";
            case PNGraphicsLevel.Medium: return "medium"; case PNGraphicsLevel.High: return "high"; default: throw new ArgumentOutOfRangeException(nameof(level));
        }
    }
    public static PNGraphicsLevel Parse(string id)
    {
        foreach (PNGraphicsLevel level in Enum.GetValues(typeof(PNGraphicsLevel))) if (Id(level) == id) return level;
        throw new FormatException("Unknown graphics level.");
    }
    private static void Rows(PNGraphicsLevel level, out PNGroundDetail ground, out PNPictureMemory memory, out int scale)
    {
        switch (level)
        {
            case PNGraphicsLevel.Automatic: ground = PNGroundDetail.Device; memory = PNPictureMemory.Device; scale = PNRenderScales.Device; break;
            case PNGraphicsLevel.Low: ground = PNGroundDetail.Low; memory = PNPictureMemory.Low; scale = 70; break;
            case PNGraphicsLevel.Medium: ground = PNGroundDetail.Medium; memory = PNPictureMemory.Device; scale = PNRenderScales.Device; break;
            case PNGraphicsLevel.High: ground = PNGroundDetail.High; memory = PNPictureMemory.High; scale = PNRenderScales.Full; break;
            default: throw new ArgumentOutOfRangeException(nameof(level));
        }
    }
    // The rows as this level sets them. Custom changes nothing. A PC has no row for the scale, so there it is left alone.
    public static PNUserSettings Apply(PNUserSettings settings, PNGraphicsLevel level, bool phone)
    {
        if (level == PNGraphicsLevel.Custom) return settings;
        Rows(level, out var ground, out var memory, out int scale); settings = settings.WithGroundDetail(ground).WithPictureMemory(memory);
        return phone ? settings.WithRenderScale(scale) : settings;
    }
    public static PNGraphicsLevel Of(PNUserSettings settings, bool phone)
    {
        foreach (var level in Choices)
        {
            Rows(level, out var ground, out var memory, out int scale);
            if (settings.GroundDetail == ground && settings.PictureMemory == memory && (!phone || settings.RenderScale == scale)) return level;
        }
        return PNGraphicsLevel.Custom;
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
