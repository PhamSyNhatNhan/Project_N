using System;
using System.Collections.Generic;

// Pure geometry and choices of the Starreaper's skills (no Unity types, no physics), so the smoke suite can check them:
// where the arrows of the rain land, how a shadow's second arrow is turned, and whether a retreat has room. Callers pass the random source.
public static class PNStarreaperPlanner
{
    public struct Point { public float X, Z; public Point(float x, float z) { X = x; Z = z; } }

    // A random number of landing points (minCount..maxCount) inside the disc (centerX, centerZ, radius), spread out: each is at least `minSpacing` from the others.
    // A point that cannot be placed after a bounded number of tries takes the best of its candidates, so the count is always met.
    public static List<Point> RainPoints(float centerX, float centerZ, float radius, float minSpacing, int minCount, int maxCount, PNSkillRandom random)
    {
        if (random == null) throw new ArgumentNullException(nameof(random));
        if (!(radius > 0f) || minSpacing < 0f || minCount < 1 || maxCount < minCount) throw new ArgumentOutOfRangeException(nameof(radius));
        int count = random.Range(minCount, maxCount + 1);
        var points = new List<Point>(count);
        for (int i = 0; i < count; i++)
        {
            Point best = default; float bestGap = -1f;
            for (int attempt = 0; attempt < 48; attempt++)
            {
                double angle = random.NextDouble() * Math.PI * 2, distance = radius * Math.Sqrt(random.NextDouble());
                var candidate = new Point(centerX + (float)(Math.Cos(angle) * distance), centerZ + (float)(Math.Sin(angle) * distance));
                float gap = NearestGap(points, candidate);
                if (gap >= minSpacing) { best = candidate; bestGap = gap; break; }
                if (gap > bestGap) { best = candidate; bestGap = gap; }
            }
            points.Add(best);
        }
        return points;
    }

    private static float NearestGap(List<Point> points, Point candidate)
    {
        float nearest = float.MaxValue;
        foreach (var p in points) { float dx = p.X - candidate.X, dz = p.Z - candidate.Z; nearest = Math.Min(nearest, (float)Math.Sqrt(dx * dx + dz * dz)); }
        return nearest;
    }

    // The planar direction (x, z) turned by `degrees` about the vertical axis (positive turns from +x toward +z).
    public static Point Rotate(float x, float z, float degrees)
    {
        double radians = degrees * Math.PI / 180d, c = Math.Cos(radians), s = Math.Sin(radians);
        return new Point((float)(x * c - z * s), (float)(x * s + z * c));
    }

    // The bearings (degrees, clockwise from above) at which the shadows of the ring stand around the target, seen from where the body stands: with the body they are spread evenly, so the arrows come round in order and the body's is last.
    public static float[] RingTurns(int shadows)
    {
        if (shadows < 1) throw new ArgumentOutOfRangeException(nameof(shadows));
        var turns = new float[shadows]; for (int i = 0; i < shadows; i++) turns[i] = 360f * (i + 1) / (shadows + 1); return turns;
    }

    // The bearings to try for the lit side of an eclipse, in order: eight ways round from a rolled one, so that the side which is open is not always the same.
    public static float[] LitTurns(PNSkillRandom random)
    { if (random == null) throw new ArgumentNullException(nameof(random)); float first = random.Range(0f, 360f); var turns = new float[8]; for (int i = 0; i < turns.Length; i++) turns[i] = (first + (i + 1) / 2 * (i % 2 == 0 ? -45f : 45f) + 360f) % 360f; return turns; }

    // The shadow's second arrow leaves `side` * angle away from the first; the side alternates between uses (side is +1 or -1).
    public static int NextSide(int side) => side >= 0 ? -1 : 1;

    // A retreat of `distance` along (dx, dz) needs `free` clear length; a small margin keeps the body off the wall.
    public static bool HasRoom(float free, float distance, float margin = .05f) => free >= distance + margin;
}

// When the cuts of the crescents fall, in seconds of the cast: it dissolves (`dissolve`), stands off its target, raises the scythe (`windup`) and cuts `count` times, `interval` apart, then rests.
public sealed class PNStarreaperCutTimes
{
    private readonly float first, interval;
    public int Count { get; }
    public float Appear { get; }
    public float End { get; }
    public float Interval => interval;
    public PNStarreaperCutTimes(float dissolve, float windup, float interval, int count, float recovery)
    { if (count < 1) throw new ArgumentOutOfRangeException(nameof(count)); Appear = dissolve; first = dissolve + windup; this.interval = interval; Count = count; End = Cut(count - 1) + recovery; }
    public float Cut(int index) => first + index * interval;
}

// When the parts of a reap fall, in seconds of the cast, for the Action and for its picture: for every sweep the Starreaper dissolves (`dissolve`), stands behind its target, warns (`warnings[i]`) and sweeps; it follows through for
// `follow` before it dissolves again, and rests for `recovery` after the last one.
public sealed class PNStarreaperReapTimes
{
    private readonly float[] vanish, appear, hit;
    public int Count => hit.Length;
    public float Dissolve { get; }
    public float End { get; }
    public PNStarreaperReapTimes(float dissolve, float[] warnings, float follow, float recovery)
    {
        if (warnings == null || warnings.Length < 1) throw new ArgumentException("A reap has at least one sweep.", nameof(warnings));
        Dissolve = dissolve; vanish = new float[warnings.Length]; appear = new float[warnings.Length]; hit = new float[warnings.Length]; float at = 0f;
        for (int i = 0; i < warnings.Length; i++) { vanish[i] = at; appear[i] = at + dissolve; hit[i] = appear[i] + warnings[i]; at = hit[i] + follow; }
        End = hit[hit.Length - 1] + recovery;
    }
    public float Vanish(int sweep) => vanish[sweep];
    public float Appear(int sweep) => appear[sweep];
    public float Hit(int sweep) => hit[sweep];
}
