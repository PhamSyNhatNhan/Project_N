#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;
using Object = UnityEngine.Object;

// EN: The extra water of a strike of Gura's held chain, on top of the strike's own crescent (data `perform.chain {tier, up}`). Every cut: water around the trident. From the first milestone: a second, darker
//     crescent a beat behind on the opposite tilt (the two cross) and a bright cut mark on the floor. From the second: a third, flat deeper crescent, a second mark and a low ripple running out to the hit radius. The cut that reaches a milestone also
//     raises two rings at her feet, flashes the trident and shakes the view a little (her player only: the camera service decides). Everything ends inside 0.34 s, where the next cut may begin. Display only.
// VI: Nuoc them cua mot nhat trong chuoi giu-danh: moc cang cao cang nhieu lop; nhat cham moc co vong nuoc duoi chan, loe dinh ba, rung nhe.
internal sealed class PNGuraChainFx : IDisposable
{
    private const float Behind = .032f, MarkSeconds = .17f, RingSeconds = .3f;
    private readonly Transform owner;
    private readonly int tier;
    private readonly bool up;
    private readonly PNGuraSlashArc second, third;
    private readonly PNGuraWaterFx water;
    private readonly PNGuraAttackWeapon sheath;
    private bool shook;
    private IPNCameraHandle shake;
    private static readonly Func<float, float, float> Flat = (_, __) => 0f;

    public PNGuraChainFx(Transform owner, int tier, bool up)
    {
        this.owner = owner; this.tier = tier; this.up = up;
        water = new PNGuraWaterFx(owner, "Gura chain water");
        sheath = new PNGuraAttackWeapon(owner, "Gura chain trident water", true);
        if (tier >= 1) second = PNGuraSlashArc.Create(owner, false, 1f)?.Deepened();
        if (tier >= 2) third = PNGuraSlashArc.Create(owner, false, 1f)?.AsShadow(.9f).Deepened();
    }

    // `since` = Action age minus the hit age; `centre` / `aim` / `radius` / `angle` / `side` / `lift` are the strike's own crescent; `ground` is under the hit centre.
    public void Draw(float age, float since, Vector3 ground, Vector3 centre, Vector3 aim, float radius, float angle, float side, Func<float, float, float> lift,
        in PNGuraAttackWeapon.Pose blade, float bladeAlpha)
    {
        // The second blade leans the other way (never under the floor), the third lies level inside them.
        if (second != null)
        {
            var main = lift;
            second.Draw(centre + Vector3.up * .06f, aim, radius * .9f, 0f, angle * .96f, side, since - Behind, (s, r) => Mathf.Max(-.24f, .56f - main(s, r)));
        }
        third?.Draw(centre, aim, radius * .6f, 0f, angle * .9f, side, since - Behind * 2f, Flat);

        float flash = up ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.06f, .24f, age)) : 0f;
        float wrap = Mathf.Max(.4f + .15f * tier, flash);
        sheath.Draw(new PNGuraAttackWeapon.Pose(blade.Grip, blade.Axis, blade.Across, blade.Length * (1f + .12f * flash), blade.Width * (1.5f + .15f * tier + .9f * flash), blade.Bend), bladeAlpha * wrap);

        water.Begin();
        if (tier >= 1 && since >= 0f)
        {
            float fade = 1f - Mathf.SmoothStep(0f, 1f, since / MarkSeconds);
            Vector3 floor = ground + Vector3.up * .008f;
            water.SectorEdge(floor, aim, radius * .9f, angle, side, 1f, Flat, fade);
            if (tier >= 2)
            {
                water.SectorEdge(floor, aim, radius * .68f, angle * .92f, side, 1f, Flat, fade * .8f);
                float out_ = Mathf.Clamp01(since / MarkSeconds);
                water.Ripple(ground, radius * Mathf.Lerp(.35f, 1f, 1f - (1f - out_) * (1f - out_)), radius * .09f, (1f - out_) * .75f);
            }
        }
        if (up && age < RingSeconds)
        {
            float p = Mathf.Clamp01(age / RingSeconds), spread = 1f - (1f - p) * (1f - p);
            water.Ripple(ground, Mathf.Lerp(.25f, radius * .85f, spread), radius * (tier >= 2 ? .16f : .12f), 1f - p * p);
            float late = Mathf.Clamp01((age - .06f) / (RingSeconds - .06f));
            if (late > 0f) water.Ripple(ground + Vector3.up * .004f, Mathf.Lerp(.2f, radius * .55f, late), radius * .07f, (1f - late) * .9f);
        }
        water.Draw();

        if (up && !shook && since >= 0f && Application.isPlaying)
        {
            shook = true;
            shake = PNCameraServices.Current.RequestShake(owner.gameObject, "gura.chain_up",
                new PNShakeSpec(tier >= 2 ? .06f : .042f, 24f, .16f, .12f, 0f, PNShakeShape.Recoil, .68f, 1f, .1f, 6f, PNShakeFalloff.Quadratic));
        }
    }

    public void Hide()
    {
        second?.Hide(); third?.Hide(); water.Hide(); sheath.Hide();
        shake?.Dispose(); shake = null;
    }

    public void Dispose()
    {
        shake?.Dispose(); shake = null;
        second?.Dispose(); third?.Dispose(); water.Dispose(); sheath.Dispose();
    }
}
#endif
