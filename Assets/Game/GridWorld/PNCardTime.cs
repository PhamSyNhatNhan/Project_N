#if UNITY_5_3_OR_NEWER
using UnityEngine;

// EN: What the graphics card needed for the last frame it finished (some frames ago; 0 where the device does not say), and how long a frame should take here. Read by the paces of the grid world's pictures
//     (PNPicturePace). Works in a release build too (Player Settings: Frame Timing Stats). A Galaxy S23 Ultra now and then answers with a time of weeks: whatever is over a second counts as unknown.
//     A phone never draws faster than its display, so a higher limit than that asks for nothing.
// VI: Card đồ họa mất bao lâu cho khung gần nhất đã xong, và một khung nên dài bao lâu trên máy này.
public static class PNCardTime
{
    private static readonly FrameTiming[] latest = new FrameTiming[1];
    private static int read = -1; private static double milliseconds;

    public static double Milliseconds
    {
        get
        {
            if (read == Time.frameCount) return milliseconds; read = Time.frameCount; FrameTimingManager.CaptureFrameTimings();
            return milliseconds = FrameTimingManager.GetLatestTimings(1, latest) > 0 && latest[0].gpuFrameTime > 0 && latest[0].gpuFrameTime < 1000 ? latest[0].gpuFrameTime : 0;
        }
    }
    public static double Frame => Time.unscaledDeltaTime * 1000.0;
    // Without a limit on the frame rate: as at 60, so the pictures never ask for a rate nobody chose.
    private static int display;
    public static double Target
    {
        get
        {
            double rate = Application.targetFrameRate > 0 ? Application.targetFrameRate : 60; if (!Application.isMobilePlatform) return 1000 / rate;
            if (display == 0) display = PNSettingsService.DisplayRate; return 1000 / (display > 1 ? System.Math.Min(rate, display) : rate);
        }
    }
    public static long Next(this PNPicturePace pace, long least, long most) => pace.Next(least, most, Milliseconds, Frame, Target);
}
#endif
