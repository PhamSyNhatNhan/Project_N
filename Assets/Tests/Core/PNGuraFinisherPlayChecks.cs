using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// Play Mode check of Gura's Burst finisher (attack beat 5, also the chain's last milestone): the rectangle, the held Burst timer and the Dash cut. Run `PNGuraFinisherPlayChecks.Begin()` with Gura and two
// training dummies in the scene; the result is logged ("Gura finisher check: PASS n" or the first failure). It moves the dummies and puts them back; Gura's Abilities are left as the cases leave them.
public sealed class PNGuraFinisherPlayChecks : MonoBehaviour
{
    // The hall platform spans x 10..22 (a body off it is put back), so she stands at its -x end and the strike runs along +x.
    private static readonly Vector2 Stand = new Vector2(10.15f, 16.25f);
    private PNGuraSkill skill; private PNStat near, far;
    private Vector3 nearHome, farHome, skillHome;
    private readonly List<float> nearHits = new List<float>(), farHits = new List<float>();
    private float pressed; private int checks; private string failure;

    public static string Begin()
    {
        var skill = FindAnyObjectByType<PNGuraSkill>();
        var dummies = FindObjectsByType<DummyStat>().Cast<PNStat>().ToArray();
        if (skill == null || !skill.IsReady || dummies.Length < 2) return "needs a loaded Gura and two dummies";
        var run = new GameObject("PN finisher check").AddComponent<PNGuraFinisherPlayChecks>();
        run.skill = skill; run.near = dummies[0]; run.far = dummies[1];
        run.StartCoroutine(run.Run());
        return "started";
    }

    // Review pictures: one beat 5 along +x, the main camera saved every 1/20 s of game time into `folder` (0000.png ...). `cancelAt` >= 0 presses Dash there.
    public static string Capture(string folder, float cancelAt = -1f)
    {
        var skill = FindAnyObjectByType<PNGuraSkill>();
        var dummies = FindObjectsByType<DummyStat>().Cast<PNStat>().ToArray();
        if (skill == null || !skill.IsReady || dummies.Length < 2) return "needs a loaded Gura and two dummies";
        var run = new GameObject("PN finisher capture").AddComponent<PNGuraFinisherCapture>();
        var check = run.gameObject.AddComponent<PNGuraFinisherPlayChecks>();
        check.skill = skill; check.near = dummies[0]; check.far = dummies[1];
        check.nearHome = check.near.transform.position; check.farHome = check.far.transform.position;
        run.Folder = folder;
        check.StartCoroutine(check.Shoot(run, cancelAt));
        return "started";
    }

    private IEnumerator Shoot(PNGuraFinisherCapture capture, float cancelAt)
    {
        System.IO.Directory.CreateDirectory(capture.Folder);
        yield return Ready(4, 8f, 1f);
        yield return new WaitForSeconds(1f);
        Place(near, 3f, -.8f); Place(far, 8f, 1f);
        int rate = Time.captureFramerate;
        Time.captureFramerate = 20;
        capture.Recording = true;
        for (int i = 0; i < 4; i++) yield return null;
        Attack();
        float from = Time.time;
        bool cut = false;
        while (Time.time - from < 3.3f)
        {
            if (!cut && cancelAt >= 0f && Time.time - from >= cancelAt) { cut = true; Dash(); }
            yield return null;
        }
        capture.Recording = false;
        Time.captureFramerate = rate;
        near.transform.position = nearHome; far.transform.position = farHome;
        Debug.Log("Gura finisher capture: " + capture.Frames + " frames in " + capture.Folder);
        Destroy(gameObject);
    }

    private void NearHit(PNDamageResult result) => nearHits.Add(Time.time - pressed);
    private void FarHit(PNDamageResult result)
    {
        farHits.Add(Time.time - pressed);
        Debug.Log("Gura finisher check: far hit at " + (Time.time - pressed).ToString("F2") + " s, from her " + (far.transform.position - skill.transform.position).ToString("F2"));
    }
    private void Check(bool ok, string what)
    {
        if (ok) { checks++; Debug.Log("Gura finisher check ok: " + what); }
        else if (failure == null) { failure = what; Debug.LogWarning("Gura finisher check failed: " + what); }
    }

    private PNAbilityState Burst => skill.Abilities.Find(PNGuraContent.BurstState).OfType<PNAbilityState>().First();
    private void Place(PNStat dummy, float forward, float side)
    {
        var at = skill.transform.position + new Vector3(forward, 0f, side);
        at.y = dummy == near ? nearHome.y : farHome.y;
        dummy.transform.position = at;
        var body = dummy.GetComponent<Rigidbody>(); if (body != null) { body.position = at; if (!body.isKinematic) body.linearVelocity = Vector3.zero; }
        Physics.SyncTransforms();
    }
    private bool Press(PNSkillInteraction interaction, EveId slot, PNSkillInputPhase phase) => skill.RequestSlot(slot, new PNSkillInputEvent(phase, interaction));
    private void Dash()
    {
        Press(PNSkillInteraction.Tap, PNSkillSlots.Dash, PNSkillInputPhase.Started);
        Press(PNSkillInteraction.Tap, PNSkillSlots.Dash, PNSkillInputPhase.Performed);
        Press(PNSkillInteraction.Tap, PNSkillSlots.Dash, PNSkillInputPhase.Canceled);
    }
    private IEnumerator Idle()
    {
        float until = Time.time + 8f;
        while ((skill.CurrentInvocation != null || skill.IsDashing) && Time.time < until) yield return null;
        Check(skill.CurrentInvocation == null && !skill.IsDashing, "Gura is free again");
        yield return new WaitForSeconds(1.2f);
    }
    // The next press: beat `step` (0-based) of the combo, aimed along +x at the near dummy 2 m away.
    private IEnumerator Ready(int step, float farForward, float farSide)
    {
        yield return Idle();
        skill.GetComponent<PNMove>().RelocateToPoint(Stand);
        var abilities = skill.Abilities;
        abilities.GrantState(PNGuraContent.BurstState);
        GuraResources.End(abilities, PNGuraContent.NextFour);
        abilities.GetCounter(PNGuraContent.ComboStep).SetAmount(step);
        abilities.GrantState(PNGuraContent.ComboWindow);
        Place(near, 2f, 0f); Place(far, farForward, farSide);
        yield return new WaitForSeconds(.2f);
        Place(near, 2f, 0f); Place(far, farForward, farSide);
        nearHits.Clear(); farHits.Clear(); pressed = Time.time;
    }
    private void Attack() => Press(PNSkillInteraction.Tap, PNSkillSlots.Attack, PNSkillInputPhase.Started);

    private IEnumerator Run()
    {
        nearHome = near.transform.position; farHome = far.transform.position; skillHome = skill.transform.position;
        near.DamageReceived += NearHit; far.DamageReceived += FarHit;
        try
        {
            // A: the whole strike, with a target far along the rectangle.
            yield return Ready(4, 9f, 1f);
            double before = Burst.DurationRemaining.Value; Attack();
            Check(skill.CurrentInvocation != null, "beat 5 starts");
            yield return new WaitForSeconds(1.7f);
            Check(nearHits.Count == 0 && farHits.Count == 0, "nothing is hit before the slam");
            Check(Math.Abs(before - Burst.DurationRemaining.Value) < .05 && Burst.HeldParts == PNAbilityHoldParts.Duration, "the Burst timer stands still while she charges (" + (before - Burst.DurationRemaining.Value).ToString("F3") + " s)");
            yield return new WaitForSeconds(.5f);
            Check(nearHits.Count == 1 && farHits.Count == 1, "near and 9 m are hit once (" + nearHits.Count + "/" + farHits.Count + ")");
            Check(nearHits.Count == 1 && Mathf.Abs(nearHits[0] - 1.85f) < .12f, "the slam lands at 1.85 s (" + (nearHits.Count == 1 ? nearHits[0].ToString("F2") : "-") + ")");
            Check(skill.CurrentInvocation != null, "still in the strike at 2.2 s");
            yield return new WaitForSeconds(.4f);
            Check(skill.CurrentInvocation == null, "the strike has ended by 2.6 s");
            double after = Burst.DurationRemaining.Value; yield return new WaitForSeconds(.5f);
            Check(Burst.HeldParts == PNAbilityHoldParts.None && after - Burst.DurationRemaining.Value > .4, "the Burst timer runs again");

            // A2: beside the 3 m rectangle.
            yield return Ready(4, 9f, 2.6f);
            Attack(); yield return new WaitForSeconds(2.2f);
            Check(nearHits.Count == 1 && farHits.Count == 0, "2.6 m to the side is missed (" + farHits.Count + ")");

            // B: a Dash during the charge takes the strike back.
            yield return Ready(4, 9f, 0f);
            Attack(); yield return new WaitForSeconds(.6f);
            int cancels = GuraAttackBehavior.Cancels;
            Dash();
            Check(GuraAttackBehavior.Cancels == cancels + 1 && skill.IsDashing, "a Dash at 0.6 s cuts the strike");
            Check(Burst.HeldParts == PNAbilityHoldParts.None, "the cut strike lets go of the Burst timer");
            yield return new WaitForSeconds(1.8f);
            Check(nearHits.Count == 0 && farHits.Count == 0, "the cut strike never lands");

            // C: past the mark the Dash is refused.
            yield return Ready(4, 9f, 0f);
            Attack(); yield return new WaitForSeconds(1.65f);
            cancels = GuraAttackBehavior.Cancels; int charges = skill.DashRecovery.Current;
            Dash();
            Check(GuraAttackBehavior.Cancels == cancels && !skill.IsDashing && skill.DashRecovery.Current == charges, "a Dash at 1.65 s is refused");
            yield return new WaitForSeconds(.5f);
            Check(nearHits.Count == 1 && farHits.Count == 1, "the refused Dash leaves the slam");

            // D: other beats still refuse the Dash.
            yield return Ready(0, 9f, 0f);
            Attack(); yield return new WaitForSeconds(.05f);
            cancels = GuraAttackBehavior.Cancels; Dash();
            Check(GuraAttackBehavior.Cancels == cancels && !skill.IsDashing, "beat 1 is not cut by a Dash");

            // F: with nothing near, beat 5 aims at an enemy 5.8 m away (its own aimReach); beat 1 does not look that far.
            yield return Ready(4, 5f, 3f);
            Place(near, 11f, 0f); int none = GuraAttackBehavior.NoTarget; Attack();
            yield return new WaitForSeconds(2.2f);
            Check(GuraAttackBehavior.NoTarget == none && farHits.Count == 1 && nearHits.Count == 0, "beat 5 turns to the enemy 5.8 m away (" + farHits.Count + "/" + nearHits.Count + ")");
            yield return Ready(0, 5f, 3f);
            Place(near, 11f, 0f); none = GuraAttackBehavior.NoTarget; Attack();
            Check(GuraAttackBehavior.NoTarget == none + 1, "beat 1 finds nobody at that distance");

            // E: the chain's last milestone is the same strike, not paced by attack speed, grown by the chain's melee_scale.
            yield return Ready(0, 11.7f, 2f);
            var abilities = skill.Abilities;
            abilities.GetCounter(PNGuraContent.WaveStack).SetAmount(5);
            abilities.GetCounter(PNGuraContent.ChainCount).SetAmount(17);
            abilities.GrantState(PNGuraContent.ChainState); abilities.GrantState(PNGuraContent.Chain6); abilities.GrantState(PNGuraContent.Chain12);
            yield return null; Place(near, 2f, 0f); Place(far, 11.7f, 2f);
            var stat = skill.GetComponent<PNStat>();
            Debug.Log("Gura finisher check: attack_speed " + stat.Evaluate(PNContentIds.AttackSpeed) + " melee_scale " + stat.Evaluate(PNContentIds.MeleeScale));
            nearHits.Clear(); farHits.Clear(); pressed = Time.time; before = Burst.DurationRemaining.Value;
            Press(PNSkillInteraction.Repeat, PNSkillSlots.Attack, PNSkillInputPhase.Started);
            Press(PNSkillInteraction.Repeat, PNSkillSlots.Attack, PNSkillInputPhase.Performed);
            Press(PNSkillInteraction.Repeat, PNSkillSlots.Attack, PNSkillInputPhase.Canceled);
            Check(abilities.GetCounter(PNGuraContent.ChainCount).Current == 0, "the press was the chain's 18th");
            yield return new WaitForSeconds(1.5f);
            Check(nearHits.Count == 0, "the milestone finisher is not sped up");
            Check(Math.Abs(before - Burst.DurationRemaining.Value) < .05, "it holds the Burst timer too");
            yield return new WaitForSeconds(.7f);
            Check(nearHits.Count == 1 && Mathf.Abs(nearHits[0] - 1.85f) < .12f, "it lands at 1.85 s (" + (nearHits.Count == 1 ? nearHits[0].ToString("F2") : "-") + ")");
            Check(farHits.Count == 1, "its rectangle reaches 11.7 m out and 2 m aside (" + farHits.Count + ")");
            yield return Idle();
        }
        finally
        {
            near.DamageReceived -= NearHit; far.DamageReceived -= FarHit;
            near.transform.position = nearHome; far.transform.position = farHome; skill.GetComponent<PNMove>().RelocateToPoint(new Vector2(skillHome.x, skillHome.z));
        }
        Debug.Log(failure == null ? "Gura finisher check: PASS " + checks : "Gura finisher check: FAIL " + failure + " (" + checks + " ok)");
        Destroy(gameObject);
    }
}

// Saves the main camera after everything has moved it.
[DefaultExecutionOrder(32000)]
public sealed class PNGuraFinisherCapture : MonoBehaviour
{
    public string Folder; public bool Recording; public int Frames;
    private const int Width = 960, Height = 540;
    private RenderTexture target; private Texture2D picture;

    private void LateUpdate()
    {
        var camera = Camera.main;
        if (!Recording || camera == null) return;
        if (target == null) { target = new RenderTexture(Width, Height, 24); picture = new Texture2D(Width, Height, TextureFormat.RGB24, false); }
        var before = camera.targetTexture; var active = RenderTexture.active;
        camera.targetTexture = target; camera.Render();
        RenderTexture.active = target; picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); picture.Apply();
        camera.targetTexture = before; RenderTexture.active = active;
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Folder, (Frames++).ToString("D4") + ".png"), picture.EncodeToPNG());
    }

    private void OnDestroy()
    {
        if (target != null) { target.Release(); Destroy(target); }
        if (picture != null) Destroy(picture);
    }
}
