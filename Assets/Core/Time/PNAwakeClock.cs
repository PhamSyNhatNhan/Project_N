using System;

// EN: Real seconds in which the game was running: the real clock without the time the process stood still (a phone keeps a game that was left for another app frozen, sometimes for minutes). For deadlines of
//     work that only goes on while frames run: loading a world, moving a team, building an actor, waiting for a scene. Read it every frame while a deadline runs: between two frames at most `LongestFrame`
//     seconds count, the rest is taken out for good. Not for the network (the other machines went on) and not for gameplay time.
// VI: Số giây thật mà game có chạy: đồng hồ thật trừ đi lúc tiến trình đứng yên (điện thoại đóng băng game khi người chơi sang ứng dụng khác). Dùng cho hạn chờ của việc chỉ chạy khi có khung hình: nạp thế giới,
//     chuyển đội, dựng nhân vật. Phải đọc mỗi khung trong lúc hạn chờ đang chạy; giữa hai khung chỉ tính nhiều nhất `LongestFrame` giây. Không dùng cho mạng và thời gian trong game.
public sealed class PNAwakeCounter
{
    public const double LongestFrame = 1d;
    private double last, skipped; private long frame; private bool started;
    // Seconds taken out so far.
    public double Skipped => skipped;
    public double Read(double real, long frameNumber)
    {
        if (double.IsNaN(real) || double.IsInfinity(real)) throw new ArgumentOutOfRangeException(nameof(real));
        if (started && frameNumber != frame && real - last > LongestFrame) skipped += real - last - LongestFrame;
        started = true; frame = frameNumber; last = Math.Max(last, real); return last - skipped;
    }
}

#if UNITY_5_3_OR_NEWER
public static class PNAwakeClock
{
    private static PNAwakeCounter counter = new PNAwakeCounter();
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => counter = new PNAwakeCounter();
    // Main thread only, like Unity's own clock.
    public static double Now => counter.Read(UnityEngine.Time.realtimeSinceStartupAsDouble, UnityEngine.Time.frameCount);
    public static double Skipped => counter.Skipped;
}
#endif
