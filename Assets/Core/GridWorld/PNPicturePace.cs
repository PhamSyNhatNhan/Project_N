using System;

// EN: How much of the pictures of a grid world may be drawn in this frame (Docs/PlaceablePagesPlan.md 17, 2026-12-24). A card that has little to do lowers its clock (measured on a GTX 1650 Ti: 450 to 750 MHz instead of
//     1350 to 1935), so a fixed amount of work that is harmless one moment makes a frame of 25 to 60 ms the next; it takes the card some tenths of a second to come back up. So the amount starts small, grows by a
//     third a frame while the card keeps up, and is halved as soon as a frame was late or the card needed most of it. What was given is measured only some frames later, so after halving it stands still for that long.
//     Pure: whoever asks says what the last frame took. One pace for each kind of work (PNGroundView, PNPlaceableLooks).
// VI: Mỗi khung được vẽ bao nhiêu ảnh nền và ảnh vật đặt: bắt đầu ít, tăng dần khi card theo kịp, giảm nửa ngay khi card chậm (card rảnh tự hạ xung nên cùng một việc có lúc lâu gấp ba).
public sealed class PNPicturePace
{
    public const double Growth = 1.3, Busy = .8, Late = 1.3;   // Busy: of a frame's time, what the card may need; Late: how long a frame may take
    public const int Delay = 4;                                // frames until the time of the card is known
    private double level; private int still;

    // The card did not keep up in the last frames: work nobody waits for can rest.
    public bool Strained { get; private set; }
    public long Level => (long)level;

    // Once a frame. `least` is given however slow the card is, `most` is the ceiling (the same = no growth). Milliseconds: what the card needed for the last frame it finished (0 = unknown), how long the last frame
    // took, and how long one should take.
    public long Next(long least, long most, double card, double frame, double target)
    {
        if (least <= 0 || most < least) throw new ArgumentOutOfRangeException(nameof(least), "An amount of work above 0, and a ceiling that is not lower.");
        bool late = target > 0 && (card > target * Busy || frame > target * Late); if (level < least) level = least;
        if (still > 0) still--; else if (late) { level *= .5; still = Delay; } else level *= Growth;
        level = Math.Min(Math.Max(level, least), most); Strained = late || still > 0; return (long)level;
    }
}
