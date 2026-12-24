using System;

// EN: How much memory and how much of a frame the pictures of a grid world may take on this machine (Docs/PlaceablePagesPlan.md Q3 and Q5; the user, 2026-12-24): two levels of phones by their memory, three of
//     PCs by the memory of their card. These are the MOST: the pages of the placeables grow only as far as a world needs. Pure: whoever asks says what the machine has.
//     The player may choose a level in Settings (`Chosen`): a PC one above its own, a phone only when it has memory to spare, for Android closes a game that takes too much.
//     Machines report less than their box says (a card of 4 GB 3935 MB, a phone of 12 GB 11044 MB), so the borders lie well below the round numbers.
// VI: Mức bộ nhớ và số mảnh nướng mỗi khung cho ảnh vật đặt và ảnh nền, theo bộ nhớ của máy: điện thoại hai mức, PC ba mức. Đây là mức tối đa. Người chơi đổi được trong cài đặt, không vượt quá sức máy.
public readonly struct PNPictureBudget
{
    public const int LargePhoneMemory = 7000, SparePhoneMemory = 10000, MediumCard = 3500, LargeCard = 7000;   // MB as reported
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
    // The most the placeable pictures can come to, in MB: what a level is shown as.
    public int Megabytes => (int)(PNLookTileCache.BytesOf(PageSize, Pages) >> 20);
    private PNPictureBudget(string name, bool phone, int pageSize, int pages, int tilesPerFrame, int groundMegabytes) { Name = name; Phone = phone; PageSize = pageSize; Pages = pages; TilesPerFrame = tilesPerFrame; GroundBytes = (long)groundMegabytes << 20; }

    // `memory`, `card`: MB as the system reports them; 0 or less = unknown, taken for little. `shared`: the card has no memory of its own.
    // The level a machine takes by itself, and the highest it can bear.
    public static PNPictureMemory Own(bool phone, int memory, int card, bool shared)
        => phone ? memory >= LargePhoneMemory ? PNPictureMemory.Medium : PNPictureMemory.Low : shared || card < MediumCard ? PNPictureMemory.Low : card >= LargeCard ? PNPictureMemory.High : PNPictureMemory.Medium;
    public static PNPictureMemory Most(bool phone, int memory, int card, bool shared)
        => phone ? memory >= SparePhoneMemory ? PNPictureMemory.High : Own(true, memory, card, shared) : shared || card < MediumCard ? PNPictureMemory.Medium : PNPictureMemory.High;
    // `chosen` above what the machine can bear counts as the most it can (a settings file moved from another machine, or a graphics level that asks for much).
    public static PNPictureBudget Of(bool phone, int memory, int card, bool shared, PNPictureMemory chosen = PNPictureMemory.Device)
    {
        var level = chosen == PNPictureMemory.Device ? Own(phone, memory, card, shared) : chosen; var most = Most(phone, memory, card, shared); if (level > most) level = most;
        if (phone)
        {
            int tiles = memory >= LargePhoneMemory ? 6 : 3;   // the phone's strength, whatever memory was chosen
            return level == PNPictureMemory.High ? new PNPictureBudget("phone, most memory", true, PhonePageSize, 64, tiles, 160) : level == PNPictureMemory.Medium ? new PNPictureBudget("phone, much memory", true, PhonePageSize, 32, tiles, 96)
                : new PNPictureBudget("phone", true, PhonePageSize, 16, tiles, 32);
        }
        return level == PNPictureMemory.High ? new PNPictureBudget("PC, large card", false, PcPageSize, 32, 6, 160) : level == PNPictureMemory.Medium ? new PNPictureBudget("PC", false, PcPageSize, 16, 6, 160)
            : new PNPictureBudget("PC, small card", false, PcPageSize, 8, 6, 160);
    }

    // Whether a graphics device lives on the machine's own memory; the driver may report gigabytes for it all the same. By the maker (PCI id) and the name: every Intel one, and AMD's without a model of a card.
    public static bool Shared(int maker, string name)
    {
        name = name ?? ""; if (maker == 0x8086) return true;
        return maker == 0x1002 && name.IndexOf(" RX ", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf(" Pro ", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf(" VII", StringComparison.OrdinalIgnoreCase) < 0;
    }
#if UNITY_5_3_OR_NEWER
    // This machine at the level the player chose (PNSettingsService sets it), or the one a check sets.
    public static PNPictureBudget? Override;
    public static PNPictureMemory Chosen;
    private static bool OnPhone => UnityEngine.Application.isMobilePlatform;
    private static int Memory => UnityEngine.SystemInfo.systemMemorySize;
    private static int Card => UnityEngine.SystemInfo.graphicsMemorySize;
    // Asked every frame, and the name would be a new string each time.
    private static bool? shares;
    private static bool OnMachine => (shares ?? (shares = Shared(UnityEngine.SystemInfo.graphicsDeviceVendorID, UnityEngine.SystemInfo.graphicsDeviceName))).Value;
    public static PNPictureBudget Current => Override ?? Here(Chosen);
    public static PNPictureBudget Here(PNPictureMemory chosen) => Of(OnPhone, Memory, Card, OnMachine, chosen);
    public static PNPictureMemory OwnHere => Own(OnPhone, Memory, Card, OnMachine);
    public static PNPictureMemory MostHere => Most(OnPhone, Memory, Card, OnMachine);
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Override = null; Chosen = PNPictureMemory.Device; }
#endif
}
