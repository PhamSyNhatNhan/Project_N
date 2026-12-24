using System;

// EN: How much memory and how much of a frame the pictures of a grid world may take on this machine (Docs/PlaceablePagesPlan.md Q3 and Q5; the user, 2026-12-24): two levels of phones by their memory, three of
//     PCs by the memory of their card. These are the MOST: the pages of the placeables grow only as far as a world needs. Pure: whoever asks says what the machine has.
//     Machines report less than their box says (a card of 4 GB 3935 MB, a phone of 12 GB 11044 MB), so the borders lie well below the round numbers.
// VI: Mức bộ nhớ và số mảnh nướng mỗi khung cho ảnh vật đặt và ảnh nền, theo bộ nhớ của máy: điện thoại hai mức, PC ba mức. Đây là mức tối đa.
public readonly struct PNPictureBudget
{
    public const int LargePhoneMemory = 7000, MediumCard = 3500, LargeCard = 7000;   // MB as reported
    public const int PcPageSize = 2048, PhonePageSize = 1024;

    public string Name { get; }
    public bool Phone { get; }
    // The pages of the placeable pictures: pixels a side, and how many at most (21 MB each at 2048, 5.3 MB at 1024).
    public int PageSize { get; }
    public int Pages { get; }
    // Sharp tiles baked per frame while one walks (more under the loading cover and while something is missing).
    public int TilesPerFrame { get; }
    // The baked ground.
    public long GroundBytes { get; }
    private PNPictureBudget(string name, bool phone, int pageSize, int pages, int tilesPerFrame, int groundMegabytes) { Name = name; Phone = phone; PageSize = pageSize; Pages = pages; TilesPerFrame = tilesPerFrame; GroundBytes = (long)groundMegabytes << 20; }

    // `memory`, `card`: MB as the system reports them; 0 or less = unknown, taken for little. `shared`: the card has no memory of its own.
    public static PNPictureBudget Of(bool phone, int memory, int card, bool shared)
    {
        if (phone) return memory >= LargePhoneMemory ? new PNPictureBudget("phone, much memory", true, PhonePageSize, 32, 6, 96) : new PNPictureBudget("phone", true, PhonePageSize, 16, 3, 32);
        if (shared || card < MediumCard) return new PNPictureBudget("PC, small card", false, PcPageSize, 8, 6, 160);
        return card >= LargeCard ? new PNPictureBudget("PC, large card", false, PcPageSize, 32, 6, 160) : new PNPictureBudget("PC", false, PcPageSize, 16, 6, 160);
    }

    // Whether a graphics device lives on the machine's own memory; the driver may report gigabytes for it all the same. By the maker (PCI id) and the name: every Intel one, and AMD's without a model of a card.
    public static bool Shared(int maker, string name)
    {
        name = name ?? ""; if (maker == 0x8086) return true;
        return maker == 0x1002 && name.IndexOf(" RX ", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf(" Pro ", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf(" VII", StringComparison.OrdinalIgnoreCase) < 0;
    }
#if UNITY_5_3_OR_NEWER
    // This machine's own, or the one a check sets.
    public static PNPictureBudget? Override;
    public static PNPictureBudget Current => Override ?? Of(UnityEngine.Application.isMobilePlatform, UnityEngine.SystemInfo.systemMemorySize, UnityEngine.SystemInfo.graphicsMemorySize, Shared(UnityEngine.SystemInfo.graphicsDeviceVendorID, UnityEngine.SystemInfo.graphicsDeviceName));
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => Override = null;
#endif
}
