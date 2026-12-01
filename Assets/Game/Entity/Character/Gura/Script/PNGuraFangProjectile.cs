#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: A Fang of the Ultimate inside Burst: the homing projectile drawn as a bright point of water with a star and a short tail of running water, and a small star-burst of water where it hits
//     (picture only: the damage is the projectile's own). The burst plays in the projectile's Ending, so it lives on after the hit on every machine that shows the projectile. A Fang that ends without
//     a target hit shows nothing. `Launched` tells that one has appeared on this machine (real, guess or copy), so her view can take its crescent from the crown wherever it is watched.
// VI: Rang cua Ultimate trong Burst: dan tu dan la diem nuoc sang co sao va duoi nuoc chay, trung thi no sao nuoc nho (chi la hinh).
public sealed class PNGuraFangProjectile : PNHomingProjectile
{
    public const float BurstSeconds = .6f, BurstRadius = 1f;
    private const int TrailPoints = 8;
    public static event Action<EveEntityId, Vector3> Launched;
    private PNGuraTideLayer ribbon, foam, soft, light, star, flare, splash;
    private PNGuraTideLayer[] layers;
    private readonly List<Vector3> arc = new List<Vector3>(12);
    private readonly List<Vector3> trail = new List<Vector3>(TrailPoints);
    private Vector3 at;
    private float age;
    private bool hit;

    public override void OnPoolCreated()
    {
        base.OnPoolCreated();
        layers = new[]
        {
            soft = new PNGuraTideLayer(transform, "Halo"), ribbon = new PNGuraTideLayer(transform, "Flow", true), foam = new PNGuraTideLayer(transform, "Foam", true),
            light = new PNGuraTideLayer(transform, "Glow"), flare = new PNGuraTideLayer(transform, "Flare"), splash = new PNGuraTideLayer(transform, "Splash"), star = new PNGuraTideLayer(transform, "Star"),
        };
    }

    protected override void OnStart(PNProjectileSpawn spawn)
    {
        base.OnStart(spawn);
        hit = false; age = 0f;
        trail.Clear(); trail.Add(spawn.Position);
        HidePicture();
        Launched?.Invoke(Launch.SourceId, spawn.Position);
    }

    private void LateUpdate()
    {
        if (!IsRunning || hit || layers == null) return;
        age += Time.deltaTime;
        if (trail.Count == 0 || (trail[trail.Count - 1] - Position).sqrMagnitude > .0009f)
        {
            if (trail.Count == TrailPoints) trail.RemoveAt(0);
            trail.Add(Position);
        }
        Basis(out var view, out var right, out var up);
        foreach (var layer in layers) layer.Begin();
        soft.Ribbon(trail, u => .34f * u * u, u => new Color(.02f, .2f, .6f, .5f * u), view);
        ribbon.Ribbon(trail, u => .03f + .24f * u * u, u => new Color(.15f + .55f * u, .65f + .32f * u, 1f, Mathf.Clamp01(u * 1.5f)), view, 1.3f);
        foam.Ribbon(trail, u => .015f + .11f * u * u, u => new Color(.8f, .97f, 1f, .8f * u * u), view, 1f);
        Vector3 head = Position + Forward * .1f;
        light.Sprite(head, .27f, new Color(.4f, .86f, 1f, 1f), right, up);
        light.Sprite(head, .12f, Color.white, right, up);
        Star(head, .32f, new Color(.95f, 1f, 1f, 1f), age * 11f, right, up);
        foreach (var layer in layers) layer.Draw(age);
    }

    private static void Basis(out Vector3 view, out Vector3 right, out Vector3 up)
    {
        var camera = PNViewCamera.Current;
        view = camera != null ? camera.transform.forward : Vector3.forward;
        right = camera != null ? camera.transform.right : Vector3.right;
        up = camera != null ? camera.transform.up : Vector3.up;
    }

    private void Star(Vector3 where, float size, Color color, float turn, Vector3 right, Vector3 up)
        => star.Sprite(where, size * PNGuraStarFx.Trim, color, right * Mathf.Cos(turn) + up * Mathf.Sin(turn), up * Mathf.Cos(turn) - right * Mathf.Sin(turn));

    // The burst where it hit: a flash, short curls of water thrown out, drops and a few stars.
    private void Burst(float progress)
    {
        Basis(out var view, out var right, out var up);
        foreach (var layer in layers) layer.Begin();
        float fade = 1f - progress, out_ = 1f - fade * fade * fade, flash = 1f - Mathf.Clamp01(progress / .35f);
        Vector3 centre = at - view * .35f;
        soft.Sprite(centre, BurstRadius * (.5f + .5f * out_), new Color(.03f, .3f, .75f, .55f * fade), right, up);
        if (flash > 0f)
        {
            light.Sprite(centre, .55f + .4f * (1f - flash), new Color(.5f, .9f, 1f, flash), right, up);
            flare.Sprite(centre, .8f + .5f * (1f - flash), new Color(.9f, 1f, 1f, flash), right, up);
            Star(centre, .8f, new Color(1f, 1f, 1f, flash), .4f + progress * 3f, right, up);
        }
        float turned = at.x * 7f + at.z * 13f;
        for (int i = 0; i < 6; i++)
        {
            float a = turned + i * 1.0472f;
            Vector3 along = right * Mathf.Cos(a) + up * Mathf.Sin(a), across = up * Mathf.Cos(a) - right * Mathf.Sin(a);
            float reach = BurstRadius * (.7f + .35f * Mathf.Abs(Mathf.Sin(a * 3f)));
            arc.Clear();
            for (int j = 0; j < 10; j++)
            {
                float u = j / 9f;
                float far = reach * out_ * Mathf.Lerp(Mathf.Clamp01(out_ - .45f), 1f, u);
                arc.Add(centre + along * far + across * (u * u * .3f * out_));
            }
            ribbon.Ribbon(arc, u => .3f * fade * Mathf.Sin(Mathf.PI * (.1f + .9f * u)), u => new Color(.05f + .55f * u, .45f + .45f * u, 1f, Mathf.Min(1f, fade * 1.5f)), view, 1.2f);
            foam.Ribbon(arc, u => .13f * fade * Mathf.Sin(Mathf.PI * (.1f + .9f * u)), u => new Color(.85f, .98f, 1f, fade * u), view, .9f);
            Vector3 drop = centre + along * (reach * 1.2f * out_) - up * (progress * progress * .5f);
            if (i % 2 == 0) splash.Sprite(drop, .16f + .14f * progress, new Color(.8f, .96f, 1f, fade), right, up);
            else Star(drop, .2f * fade + .05f, new Color(.9f, 1f, 1f, fade), progress * 5f, right, up);
        }
        foreach (var layer in layers) layer.Draw(age);
    }

    private void HidePicture()
    {
        if (layers == null) return;
        foreach (var layer in layers) layer.Hide();
    }

    protected override void OnImpact(PNImpact impact)
    {
        base.OnImpact(impact);
        HidePicture();
        if (impact.Kind != PNImpactKind.Target) return;
        hit = true; at = impact.Point; age = 0f;
    }

    public override float EndingDuration => hit ? BurstSeconds : 0f;

    protected override void OnEnding(float delta)
    {
        if (!hit) return;
        age += delta;
        float progress = Mathf.Clamp01(age / BurstSeconds);
        if (progress >= 1f) HidePicture();
        else Burst(progress);
    }

    protected override void Cleanup()
    {
        HidePicture();
        trail.Clear();
        hit = false;
        base.Cleanup();
    }

    public override void DisposePooledResources()
    {
        if (layers != null)
            foreach (var layer in layers) layer.Dispose();
        layers = null; ribbon = null; foam = null; soft = null; light = null; star = null; flare = null; splash = null;
        base.DisposePooledResources();
    }
}
#else
public sealed class PNGuraFangProjectile { }
#endif
