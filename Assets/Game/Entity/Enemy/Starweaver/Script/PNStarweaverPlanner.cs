using System;

// Where the needles of the web start and how they miss (Docs/StarSidusSkillsPlan.md 4.4): pure numbers from the cast's random source, no physics and no Unity types, so the standalone suite can check it.
public static class PNStarweaverPlanner
{
    // The bearings (degrees seen from the target, 0 = +z, clockwise from above) the needles start from, in the order they leave. The lines are spread evenly over half a turn, so no two lie on each other, and every other one
    // comes from the opposite side, so they come from all around.
    public static float[] Bearings(int count, PNSkillRandom random)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count)); if (random == null) throw new ArgumentNullException(nameof(random));
        var list = new float[count]; float turn = random.Range(0f, 360f), step = 180f / count;
        for (int i = 0; i < count; i++) list[i] = (turn + (i + random.Range(-.2f, .2f)) * step + (i % 2 == 0 ? 0f : 180f)) % 360f;
        for (int i = count - 1; i > 0; i--) { int j = random.Range(0, i + 1); (list[i], list[j]) = (list[j], list[i]); }
        return list;
    }
    // How far to the side of the target the needle `index` is aimed: every other one straight at him, the rest `min`..`max` metres to one side, which leaves holes in the web.
    public static float Miss(int index, float min, float max, PNSkillRandom random) => index % 2 == 0 ? 0f : random.Range(min, max) * (random.Chance(.5) ? 1f : -1f);
    // How far from the target a needle that comes from `bearing` may start: `wanted` at most, in front of the wall `free` metres behind that place, and no more than `leash` from the Starweaver, which stands at (x, z) seen from the
    // target. 0 when there is no such place.
    public static float StartDistance(float wanted, float free, float bearing, float x, float z, float leash)
    {
        double a = bearing * Math.PI / 180d, along = Math.Sin(a) * x + Math.Cos(a) * z, inside = along * along - (double)x * x - (double)z * z + (double)leash * leash; if (inside < 0d) return 0f;
        double root = Math.Sqrt(inside), near = along - root, far = along + root, best = Math.Min(Math.Min(wanted, free), far);
        return best <= 0d || best < near ? 0f : (float)best;
    }
}
