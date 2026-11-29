#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;

// EN: The magic stars of Gura's Burst: the four-point stars of her finisher as small accents on her other strikes, her Skill and her Dash, so that Burst reads differently at a glance. They
//     follow the strike's own path and have no shape of their own; the finisher stays the place with the most. A view asks `InBurst` once, when it is made, and keeps the answer; the answer
//     comes from the Burst look on her (her lit eyes, present on every machine that shows her), not from her Ability. Everything is placed from the age the caller passes. Display only.
// VI: Sao ma thuat trong Burst (sao cua don ket) lam diem nhan tren don danh, Skill va Dash. Hoi InBurst mot lan luc tao view (nhin doi mat sang cua Burst); chi la hinh.
internal sealed class PNGuraStarFx : IDisposable
{
    private static readonly Color White = new(.95f, 1f, 1f), Foam = new(.54f, .94f, 1f), Teal = new(.10f, .90f, .82f);

    private readonly PNGuraTideLayer layer;
    private Vector3 right, up;
    // The size of all her magic stars against how they were first drawn (the user, 2026-11-30: a little smaller in every skill).
    internal const float Trim = .75f;
    // Multiplies every star's size: a strike the camera sees from far away needs larger ones.
    internal float Size = 1f;

    internal PNGuraStarFx(Transform owner) => layer = new PNGuraTideLayer(owner, "Star");

    internal static bool InBurst(Transform owner)
    {
        if (owner == null) return false;
        foreach (var eyes in owner.GetComponentsInChildren<PNGuraBurstEyesVisual>())
            if (!eyes.Releasing) return true;
        return false;
    }

    // For what is not on her: a projectile knows only who shot it.
    internal static bool InBurst(EveEntityId shooter) =>
        shooter.Value != 0 && EveRegistrySession.IsReady && EveRegistrySession.Context.Entities.TryGet(shooter, out var loader) && loader != null && InBurst(loader.transform);

    internal void Begin()
    {
        var camera = PNViewCamera.Current;
        right = camera != null ? camera.transform.right : Vector3.right;
        up = camera != null ? camera.transform.up : Vector3.up;
        layer.Begin();
    }

    internal void Draw(float age) => layer.Draw(age);
    internal void Hide() => layer.Hide();
    public void Dispose() => layer.Dispose();

    // Thrown off the head of a sweep as it passes: centred, reaching and lifted as the slash itself. `since` is from the hit.
    internal void Sweep(Vector3 centre, Vector3 aim, float radius, float angle, float side, Func<float, float, float> lift, float since, int count, int seed)
    {
        for (int i = 0; i < count; i++)
        {
            int k = seed * 61 + i;
            float swing = Mathf.Lerp(.28f, 1f, (i + Hash(k)) / count);
            float born = -PNGuraSlashArc.Lead * (1f - swing);
            float q = (since - born) / (.23f + .12f * Hash(k + 1));
            if (q < 0f || q >= 1f) continue;
            Vector3 outward = Quaternion.AngleAxis(side * Mathf.Lerp(-angle * .5f, angle * .5f, swing), Vector3.up) * aim;
            Vector3 along = Vector3.Cross(Vector3.up, outward) * side;
            float reach = radius * Mathf.Lerp(.9f, 1.12f, Hash(k + 2));
            float gone = 1f - (1f - q) * (1f - q);
            Vector3 at = centre + outward * (reach + radius * .26f * Hash(k + 3) * gone) + along * (radius * .18f * gone)
                + Vector3.up * ((lift != null ? lift(swing, reach) : 0f) + .05f + .22f * Hash(k + 4) * gone);
            Star(at, Mathf.Lerp(.13f, .25f, Hash(k + 5)), k, q);
        }
    }

    // A cluster thrown out from a point where something lands.
    internal void Scatter(Vector3 centre, float since, int count, float reach, int seed)
    {
        for (int i = 0; i < count; i++)
        {
            int k = seed * 61 + i;
            float q = (since - .03f * Hash(k)) / (.24f + .14f * Hash(k + 1));
            if (q < 0f || q >= 1f) continue;
            float turn = (i + Hash(k + 2) * .8f) / count * Mathf.PI * 2f;
            var way = new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn));
            float gone = 1f - (1f - q) * (1f - q) * (1f - q);
            Vector3 at = centre + way * (reach * (.3f + .7f * Hash(k + 3)) * gone) + Vector3.up * (reach * (.55f * Hash(k + 4) - .1f) * gone - .12f * q * q);
            Star(at, Mathf.Lerp(.12f, .26f, Hash(k + 5)), k, q);
        }
    }

    // Drawn into a point while it charges. `strength` 0..1.
    internal void Gather(Vector3 target, float age, float strength, int count, float reach, int seed)
    {
        if (strength <= 0f) return;
        for (int i = 0; i < count; i++)
        {
            int k = seed * 61 + i;
            float q = Mathf.Repeat(age * (2.1f + .9f * Hash(k)) + Hash(k + 1), 1f);
            float turn = i * 2.39996f + age * 2.5f;
            Vector3 from = new Vector3(Mathf.Cos(turn), .9f * Hash(k + 2) - .25f, Mathf.Sin(turn)) * (reach * (.6f + .4f * Hash(k + 3)));
            Vector3 at = target + from * (1f - q * q);
            float size = Size * Trim * Mathf.Lerp(.1f, .19f, Hash(k + 4)) * (1f - .5f * q);
            layer.Sprite(at, size, Fade(Tint(k), strength * Mathf.Sin(Mathf.PI * q)), right, up);
        }
    }

    // One left where something passed: it hangs, sinks a little and goes out.
    internal void Left(Vector3 at, float since, int seed)
    {
        float q = since / (.28f + .18f * Hash(seed * 61));
        if (q < 0f || q >= 1f) return;
        Star(at + new Vector3((Hash(seed * 61 + 1) - .5f) * .5f, (Hash(seed * 61 + 2) - .5f) * .35f - .16f * q, (Hash(seed * 61 + 3) - .5f) * .3f), Mathf.Lerp(.14f, .26f, Hash(seed * 61 + 4)), seed, q);
    }

    // Rising off the edge of a ring as it reaches its place.
    internal void Rim(Vector3 centre, float radius, float since, int count, int seed)
    {
        for (int i = 0; i < count; i++)
        {
            int k = seed * 61 + i;
            float q = (since - .06f - .06f * Hash(k)) / (.28f + .16f * Hash(k + 1));
            if (q < 0f || q >= 1f) continue;
            float turn = (i + .6f * Hash(k + 2)) / count * Mathf.PI * 2f;
            Vector3 at = centre + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (radius * Mathf.Lerp(.88f, 1.04f, Hash(k + 3)))
                + Vector3.up * (.1f + (.5f + .9f * Hash(k + 4)) * (1f - (1f - q) * (1f - q)));
            Star(at, Mathf.Lerp(.15f, .28f, Hash(k + 5)), k, q);
        }
    }

    // Left along a way she covers in `duration`: each appears as she passes its place and the ones near the start go first. `travelled` is how far she got.
    internal void Along(Vector3 start, Vector3 direction, float distance, float travelled, float age, float duration, int count, int seed)
    {
        Vector3 side = Vector3.Cross(Vector3.up, direction).normalized;
        for (int i = 0; i < count; i++)
        {
            int k = seed * 61 + i;
            float f = (i + .2f + .6f * Hash(k)) / count;
            if (distance * f > travelled + .1f) continue;
            float q = (age - duration * f) / (.14f + .2f * f);
            if (q < 0f || q >= 1f) continue;
            Vector3 at = start + direction * (distance * f) + side * ((Hash(k + 1) - .5f) * .46f) + Vector3.up * (.08f + .36f * Hash(k + 2) + .1f * q);
            Star(at, Mathf.Lerp(.12f, .23f, Hash(k + 3)), k, q);
        }
    }

    private void Star(Vector3 at, float size, int k, float q)
    {
        float twinkle = .75f + .25f * Mathf.Sin(q * 19f + k * 1.7f);
        layer.Sprite(at, Size * Trim * size * twinkle * (1f - .45f * q), Fade(Tint(k), Mathf.Clamp01(q / .1f) * (1f - q * q)), right, up);
    }

    private static Color Tint(int k) => (k % 3) switch { 0 => White, 1 => Foam, _ => Teal };
    private static Color Fade(Color color, float alpha) { color.a = alpha; return color; }
    private static float Hash(int n) => Mathf.Repeat(Mathf.Sin(n * 12.9898f) * 43758.5453f, 1f);
}
#endif
