#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// EN: The picture of Gura's tide (the area of her Burst, PNGuraTideArea): a shallow pool (PNGuraTidePool) that opens with a wave running out to the radius, then stays quiet because the fight
//     happens inside it. Its water answers whoever wades through it and heavy blows; drops fall on it now and then; a few threads of water and magic stars lift near the shore; a dozen of her
//     fans' small glowing shrimps (two faces and a glow of their shape, Resources/PNVfx/GuraShrimp) swim along the surface in small groups and leap out now and then. When it ends the water draws
//     in and the shrimps dive one after another. What is not an answer to someone is placed from the area's own age, so every machine shows the same frame. Display only.
// VI: Hinh vung thuy trieu cua Burst: vung nuoc nong, gon theo buoc chan va don manh, giot roi, 12 con tom boi sat mat nuoc thinh thoang nhay. Ket thuc nuoc rut va tom lan.
internal sealed class PNGuraTideVisual : IDisposable
{
    internal const float EndingSeconds = .8f;
    private const float OpenSeconds = .8f;
    private const int Shrimps = 12;
    private const float LeapSeconds = .55f;
    // Groups of two or three, unevenly placed round the circle: {angle in degrees, distance as a part of the radius, members}.
    private static readonly float[,] Groups = { { 18f, .78f, 3 }, { 98f, .66f, 2 }, { 163f, .84f, 3 }, { 245f, .72f, 2 }, { 312f, .81f, 2 } };
    private static readonly Color Glow = new(.55f, 1f, 1f);

    private readonly Transform host;
    private readonly PNGuraWaterFx water;
    private readonly PNGuraStarFx stars;
    private readonly GameObject[] shrimps = new GameObject[Shrimps];
    private readonly SpriteRenderer[] faces = new SpriteRenderer[Shrimps];
    private readonly Sprite dot, happy;
    // A soft light of the shrimp's own shape, behind each.
    private readonly SpriteRenderer[] glows = new SpriteRenderer[Shrimps];
    private readonly List<Vector3> threads = new(12);
    private readonly Material faceMaterial;
    private readonly PNGuraTidePool pool;
    // Who is standing about this frame (key, position): filled by the area before Draw.
    internal readonly List<(long key, Vector3 at)> Waders = new(16);

    internal PNGuraTideVisual(Transform host)
    {
        this.host = host;
        water = new PNGuraWaterFx(host, "Gura tide water");
        stars = new PNGuraStarFx(host) { Size = 1.7f };
        pool = new PNGuraTidePool(host);
        dot = Resources.Load<Sprite>("PNVfx/GuraShrimp/shrimp_dot");
        happy = Resources.Load<Sprite>("PNVfx/GuraShrimp/shrimp_happy");
        var shine = Resources.Load<Sprite>("PNVfx/GuraShrimp/shrimp_glow");
        for (int i = 0; i < Shrimps; i++)
        {
            shrimps[i] = new GameObject("Gura tide shrimp " + i) { layer = host.gameObject.layer };
            shrimps[i].transform.SetParent(host, false);
            faces[i] = shrimps[i].AddComponent<SpriteRenderer>();
            faces[i].sprite = i % 5 == 1 || i % 5 == 3 || i == 10 ? happy : dot;
            var glow = new GameObject("glow") { layer = host.gameObject.layer };
            glow.transform.SetParent(shrimps[i].transform, false);
            glows[i] = glow.AddComponent<SpriteRenderer>();
            glows[i].sprite = shine;
            glow.transform.localScale = Vector3.one * 1.6f;
            glows[i].sortingOrder = -1;
            shrimps[i].SetActive(false);
        }
        var shader = Shader.Find("Sprites/Default");
        if (shader != null)
        {
            // Unlit, so that no 2D light of a world pales her shrimps.
            faceMaterial = new Material(shader) { name = "Gura tide shrimp", hideFlags = HideFlags.HideAndDontSave };
            foreach (var face in faces) face.sharedMaterial = faceMaterial;
            foreach (var glow in glows) glow.sharedMaterial = faceMaterial;
        }
    }

    // `ending` < 0 while the area runs; afterwards the seconds since it ended.
    internal void Draw(float radius, float age, float ending)
    {
        var camera = PNViewCamera.Current;
        Vector3 view = camera != null ? camera.transform.forward : new Vector3(0f, -.7f, .7f);
        Quaternion facing = camera != null ? camera.transform.rotation : Quaternion.Euler(45f, 0f, 0f);
        Vector3 centre = host.position;
        float open = 1f - Mathf.Pow(1f - Mathf.Clamp01(age / OpenSeconds), 3f);
        float close = ending < 0f ? 0f : Mathf.Clamp01(ending / EndingSeconds);
        float alive = 1f - Mathf.SmoothStep(0f, 1f, close);
        // The wave of the opening starts about where the crown of the landing stands; at the end the edge draws in.
        float edge = radius * Mathf.Lerp(.45f, 1f, open) * (1f - .55f * close * close);

        water.Begin();
        Vector3 floor = centre + Vector3.up * .035f;
        if (age < OpenSeconds + .25f && ending < 0f)
        {
            float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(OpenSeconds * .55f, OpenSeconds + .25f, age));
            water.BlastEdge(floor, edge, fade);
            water.Ripple(floor + Vector3.up * .01f, edge * .93f, .24f, .8f * fade);
            water.ArcFoam(floor + Vector3.up * .012f, Vector3.forward, edge * .97f, 360f, radius * .08f, fade, age);
        }
        Threads(floor, edge, age, alive * open, view);
        water.Draw();

        pool.Begin(centre, edge, age);
        foreach (var wader in Waders) pool.Wade(wader.key, wader.at);
        Drops(centre, edge, age);

        stars.Begin();
        for (int i = 0; i < 9; i++)
        {
            float period = 1.5f + .9f * Hash(i + 3), local = age + period * Hash(i + 11);
            int cycle = Mathf.FloorToInt(local / period);
            float turn = Hash(i * 31 + cycle * 7) * Mathf.PI * 2f, out_ = Mathf.Lerp(.55f, .98f, Hash(i * 17 + cycle));
            float since = local - cycle * period;
            if (age - since >= 0f && ending < 0f)
                stars.Left(centre + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (edge * out_) + Vector3.up * (.25f + .5f * since), since * .55f, 61 + i);
        }
        stars.Draw(age);

        for (int i = 0; i < Shrimps; i++) Shrimp(i, centre, radius, age, ending, facing);
        pool.Draw(alive * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age / .4f)));
    }

    // A few threads of water lifting off the edge, one after another, never the same place twice.
    private void Threads(Vector3 floor, float radius, float age, float alpha, Vector3 view)
    {
        if (alpha <= 0f) return;
        for (int i = 0; i < 8; i++)
        {
            float period = 1.3f + .8f * Hash(i + 21), local = age + period * Hash(i + 41);
            int cycle = Mathf.FloorToInt(local / period);
            float p = local / period - cycle;
            float turn = Hash(i * 13 + cycle * 5) * Mathf.PI * 2f;
            Vector3 root = floor + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (radius * Mathf.Lerp(.9f, 1f, Hash(i + cycle)));
            float tall = Mathf.Lerp(.5f, 1.2f, Hash(i * 7 + cycle));
            threads.Clear();
            for (int n = 0; n < 12; n++)
            {
                float u = n / 11f, h = tall * Mathf.Lerp(Mathf.Max(0f, p * 1.6f - .7f), Mathf.Min(1f, p * 1.6f), u);
                threads.Add(root + Vector3.up * h + new Vector3(Mathf.Sin(h * 6f + age * 3f + i), 0f, Mathf.Cos(h * 5f + i)) * .06f);
            }
            water.Strand(threads, .035f, alpha * .75f * Mathf.Sin(Mathf.PI * p), view);
        }
    }

    // A few drops falling here and there, so the water lives even when nobody moves.
    private void Drops(Vector3 centre, float radius, float age)
    {
        for (int i = 0; i < 5; i++)
        {
            float period = 1.1f + .9f * Hash(i + 201), local = age + period * Hash(i + 231);
            int cycle = Mathf.FloorToInt(local / period);
            float turn = Hash(i * 29 + cycle * 11 + 3) * Mathf.PI * 2f, distance = radius * Mathf.Sqrt(Hash(i * 43 + cycle * 7 + 1)) * .92f;
            pool.Drop(centre + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * distance, local - cycle * period, .34f);
        }
    }

    // Where a shrimp is over the floor (metres from the centre) at `age`: it drifts round with its group, jerking backwards in hops as shrimps do.
    private static Vector3 Swim(int i, float radius, float age, out float beat, out float way)
    {
        int group = 0, member = i;
        while (member >= (int)Groups[group, 2]) member -= (int)Groups[group++, 2];
        way = group % 2 == 0 ? 1f : -1f;
        float out_ = Mathf.Clamp01((age - Born(i)) / .55f);
        float period = Mathf.Lerp(.75f, 1.35f, Hash(i * 3 + 1)), local = age / period + Hash(i * 3 + 2);
        beat = local - Mathf.Floor(local);
        float jerk = 1f - Mathf.Pow(1f - Mathf.Clamp01(beat / .35f), 3f);
        // Steady drift plus the jerks, in radians.
        float travel = way * ((Mathf.Floor(local) + jerk) * .028f + age * .035f);
        float angle = (Groups[group, 0] + (member - 1) * 8.5f + (Hash(i + 51) - .5f) * 5f) * Mathf.Deg2Rad + travel;
        float distance = radius * (Groups[group, 1] + (member % 2 == 0 ? .055f : -.065f) + .025f * Mathf.Sin(age * (.9f + Hash(i)) + i * 2f));
        distance *= Mathf.Lerp(.35f, 1f, 1f - (1f - out_) * (1f - out_));
        return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;
    }

    private static float Born(int i) => .12f + .04f * i;

    // One shrimp: just over the surface, bobbing; it springs out with the opening wave, leaps out of the water now and then (a ring where it leaves and where it falls back), and dives at the end.
    private void Shrimp(int i, Vector3 centre, float radius, float age, float ending, Quaternion facing)
    {
        float closing = ending < 0f ? 0f : Mathf.Clamp01(ending / EndingSeconds);
        float drawn = radius * (1f - .55f * closing * closing);
        Vector3 offset = Swim(i, drawn, age, out float beat, out float way);
        float born = Born(i), out_ = Mathf.Clamp01((age - born) / .55f);
        float size = Mathf.Lerp(.4f, .6f, Hash(i + 71));
        float hop = Mathf.Sin(Mathf.PI * Mathf.Clamp01(beat / .5f));
        // Low over the water, yet high enough that the floor does not cut its halo.
        float height = .22f + .1f * size + .025f * Mathf.Sin(age * 2.3f + i) + .05f * hop + 1.1f * Mathf.Sin(Mathf.PI * out_) * (out_ < 1f ? 1f : 0f);

        // The leaps, each shrimp on its own slow clock.
        float every = Mathf.Lerp(2.6f, 5.2f, Hash(i + 131)), clock = age + every * Hash(i + 171);
        int turn = Mathf.FloorToInt(clock / every);
        float since = clock - turn * every, started = age - since;
        float leap = 0f;
        if (ending < 0f && started > 1f)
        {
            if (since < LeapSeconds) leap = since / LeapSeconds;
            pool.Drop(centre + Swim(i, radius, started, out _, out _), since, .45f);
            pool.Drop(centre + Swim(i, radius, started + LeapSeconds, out _, out _), since - LeapSeconds, .55f);
        }
        height += Mathf.Sin(Mathf.PI * leap) * .8f;

        // The shrimps dive one after another through the ending.
        float dive = ending < 0f ? 0f : Mathf.Clamp01((ending - .03f * i) / .35f);
        height += Mathf.Sin(Mathf.PI * Mathf.Min(1f, dive * 1.6f)) * .28f - dive * dive * .9f;

        bool shown = out_ > 0f && dive < 1f && faces[i].sprite != null;
        shrimps[i].SetActive(shown);
        if (!shown) return;
        var along = new Vector3(-offset.z, 0f, offset.x) * way;
        Vector3 at = centre + offset + Vector3.up * height;
        bool left = Vector3.Dot(along, facing * Vector3.right) < 0f;
        var node = shrimps[i].transform;
        float tilt = (left ? 1f : -1f) * (14f * hop - 5f + 50f * (Hash(i + 91) - .5f)) + 55f * dive * (left ? 1f : -1f)
            // Nose up on the way out, down on the way back.
            + (leap > 0f ? 35f * Mathf.Cos(Mathf.PI * leap) * (left ? -1f : 1f) : 0f);
        node.SetPositionAndRotation(at, facing * Quaternion.Euler(0f, 0f, tilt));
        node.localScale = Vector3.one * (size * Mathf.Clamp01(out_ * 3f));
        faces[i].flipX = left;
        faces[i].color = new Color(1f, 1f, 1f, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.55f, 1f, dive)));
        glows[i].flipX = left;
        glows[i].color = new Color(Glow.r, Glow.g, Glow.b, faces[i].color.a * .65f * (.85f + .15f * Mathf.Sin(age * 3.1f + i * 1.9f)));
    }

    internal void Hide()
    {
        water.Hide();
        stars.Hide();
        foreach (var shrimp in shrimps) if (shrimp != null) shrimp.SetActive(false);
        pool.Hide();
        Waders.Clear();
    }

    public void Dispose()
    {
        water.Dispose();
        stars.Dispose();
        foreach (var shrimp in shrimps) Free(shrimp);
        pool.Dispose();
        Free(faceMaterial);
    }

    private static void Free(Object item)
    {
        if (item == null) return;
        if (Application.isPlaying) Object.Destroy(item);
        else Object.DestroyImmediate(item);
    }

    private static float Hash(int n) => Mathf.Repeat(Mathf.Sin(n * 12.9898f) * 43758.5453f, 1f);
}
#endif
