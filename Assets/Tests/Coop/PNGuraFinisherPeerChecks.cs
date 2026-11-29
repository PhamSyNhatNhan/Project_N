using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // Opt-in real peers (--pn-gura-finisher with --pn-skill-character=project_n:gura): client1's Gura is the subject. The host puts her in Burst at combo beat 5; client1 presses.
    //  A: the whole strike: the owner guesses it, its copy of the Burst timer stands still, nothing is taken back, and afterwards it matches the host.
    //  B: a Dash 0.6 s in: both machines take the strike back and dash. C: a Dash just before the 1.5 s mark: the same (the host allows the way here).
    public static class PNGuraFinisherPeerChecks
    {
        public static bool Enabled => Environment.GetCommandLineArgs().Contains("--pn-gura-finisher");
        private static string summary = "";

        public static IEnumerator Run(string folder, string peer, PNPlayerMove subject)
        {
            var stack = new System.Collections.Generic.Stack<IEnumerator>(); stack.Push(Measure(folder, peer, subject)); Exception failure = null;
            while (stack.Count > 0)
            {
                var current = stack.Peek(); bool next;
                try { next = current.MoveNext(); } catch (Exception e) { failure = e; break; }
                if (!next) { stack.Pop(); continue; }
                if (current.Current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current.Current;
            }
            File.WriteAllText(Path.Combine(folder, peer + ".txt"), failure == null ? "PASS Gura finisher " + summary : "FAIL Gura finisher " + failure);
            if (failure != null) Debug.LogException(failure);
            Application.Quit(failure == null ? 0 : 1);
        }

        private static IEnumerator Measure(string folder, string peer, PNPlayerMove subject)
        {
            bool host = NetworkServer.active, owner = peer == "client1";
            string P(string name) => Path.Combine(folder, name);
            void Mark(string name, string text = "ok") { File.WriteAllText(P(name + ".tmp"), text); File.Move(P(name + ".tmp"), P(name)); }
            bool Has(string name) => File.Exists(P(name));
            IEnumerator Wait(Func<bool> condition, string name, double seconds = 40)
            {
                double end = Time.realtimeSinceStartupAsDouble + seconds;
                while (!condition()) { if (Time.realtimeSinceStartupAsDouble > end) throw new TimeoutException("Gura finisher: " + name); yield return null; }
            }
            IEnumerator Pause(double seconds) { double end = Time.realtimeSinceStartupAsDouble + seconds; while (Time.realtimeSinceStartupAsDouble < end) yield return null; }
            if (!host && !owner) { yield return Wait(() => Has("finisher-complete"), "the run", 150); summary = "(observer)"; yield break; }

            var skill = subject.GetComponent<PNGuraSkill>();
            if (skill == null) throw new Exception("client1 is not Gura");
            var abilities = subject.GetComponent<PNAbilityManager>().Abilities; var view = subject.GetComponent<PNSkillOwnerView>();
            var remote = subject.GetComponent<PNSkillRemoteInput>();
            PNAbilityState Burst() => abilities.IsDisposed ? null : abilities.Find(PNGuraContent.BurstState).OfType<PNAbilityState>().FirstOrDefault();
            double Left() { var s = Burst(); return s != null && s.IsActive && s.DurationRemaining.HasValue ? s.DurationRemaining.Value : -1; }
            bool Held() => (Burst()?.HeldParts ?? PNAbilityHoldParts.None) == PNAbilityHoldParts.Duration;
            double HostNow() => host ? PNTimeService.For(EveRegistrySession.Context).Sample().Local : PNTimeService.For(EveRegistrySession.Context).Sample().Host;
            bool BeatFive() => Left() > 0 && abilities.GetCounter(PNGuraContent.ComboStep).Current == 4 && GuraResources.IsOn(abilities, PNGuraContent.ComboWindow);
            void Attack()
            {
                skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
            }
            void Dash()
            {
                skill.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
            }
            yield return Pause(2);

            foreach (var test in new[] { (name: "A", dashAt: 0.0), (name: "B", dashAt: 0.6), (name: "C", dashAt: 1.42) })
            {
                string id = "finisher-" + test.name;
                if (host)
                {
                    yield return Wait(() => skill.CurrentInvocation == null && !skill.IsDashing, test.name + " host free");
                    int casts = GuraAttackBehavior.Casts, cancels = GuraAttackBehavior.Cancels;
                    // Into Burst, waiting for beat 5; the window is kept open until the owner's press arrives.
                    abilities.GrantState(PNGuraContent.BurstState);
                    abilities.GetCounter(PNGuraContent.ComboStep).SetAmount(4);
                    double until = Time.realtimeSinceStartupAsDouble + 30;
                    while (GuraAttackBehavior.Casts == casts) { if (Time.realtimeSinceStartupAsDouble > until) throw new TimeoutException("Gura finisher: " + test.name + " no cast arrived"); abilities.GrantState(PNGuraContent.ComboWindow); yield return null; }
                    if (!Held()) throw new Exception(test.name + ": the host does not hold the Burst timer");
                    double at = Left(), began = HostNow();
                    yield return Wait(() => skill.CurrentInvocation == null, test.name + " host strike ends", 10);
                    yield return Wait(() => !skill.IsDashing, test.name + " host dash ends", 10);
                    double ran = HostNow() - began; int cut = GuraAttackBehavior.Cancels - cancels;
                    if (cut != (test.dashAt > 0 ? 1 : 0)) throw new Exception(test.name + ": the host cancelled " + cut + " strikes");
                    if (Held()) throw new Exception(test.name + ": the host kept the hold");
                    if (Math.Abs(at - Left()) > .1 + (test.dashAt > 0 ? ran : 0)) throw new Exception(test.name + ": the host's timer ran " + (at - Left()).ToString("F3"));
                    yield return Pause(1);
                    Mark(id + "-host", Left().ToString("R", CultureInfo.InvariantCulture) + " " + HostNow().ToString("R", CultureInfo.InvariantCulture));
                    summary += test.name + " cut=" + cut + " ran=" + ran.ToString("F2") + "; ";
                    yield return Wait(() => Has(id + "-owner"), test.name + " owner done");
                }
                else
                {
                    yield return Wait(() => skill.CurrentInvocation == null && !skill.IsDashing && remote.PendingPredictions == 0 && view.Prepared && BeatFive(), test.name + " owner ready at beat 5");
                    int guessed = remote.PredictedCount, rolled = remote.RolledBackCount; long sent;
                    double before = Left(); Attack(); sent = remote.LastSentKey; double pressed = Time.realtimeSinceStartupAsDouble;
                    if (remote.PredictedCount != guessed + 1 || skill.CurrentInvocation == null) throw new Exception(test.name + ": the owner did not guess the strike");
                    if (!Held()) throw new Exception(test.name + ": the owner's guess does not hold the Burst timer");
                    if (test.dashAt > 0)
                    {
                        while (Time.realtimeSinceStartupAsDouble - pressed < test.dashAt) yield return null;
                        double atDash = Left(); Dash(); sent = remote.LastSentKey;
                        if (!skill.IsDashing) throw new Exception(test.name + ": the owner's Dash did not cut the strike");
                        summary += test.name + " drop=" + (before - atDash).ToString("F3") + " ";
                    }
                    else
                    {
                        while (Time.realtimeSinceStartupAsDouble - pressed < .5) yield return null;
                        double early = Left();
                        while (Time.realtimeSinceStartupAsDouble - pressed < 2.0) yield return null;
                        if (Math.Abs(early - Left()) > .06 || before - Left() > .35) throw new Exception(test.name + ": the owner's timer ran while charging (" + (before - early).ToString("F3") + " then " + (early - Left()).ToString("F3") + ")");
                        summary += test.name + " drop=" + (before - early).ToString("F3") + " still=" + (early - Left()).ToString("F3") + " ";
                    }
                    yield return Wait(() => skill.CurrentInvocation == null && !skill.IsDashing && remote.AckedKey >= sent && remote.PendingPredictions == 0, test.name + " the host answered", 15);
                    yield return Wait(() => Has(id + "-host"), test.name + " host done");
                    yield return Pause(.3);
                    if (remote.RolledBackCount != rolled) throw new Exception(test.name + ": " + (remote.RolledBackCount - rolled) + " guesses were taken back");
                    if (Held()) throw new Exception(test.name + ": the owner kept a hold");
                    var parts = File.ReadAllText(P(id + "-host")).Split(' ');
                    double expected = double.Parse(parts[0], CultureInfo.InvariantCulture) - (HostNow() - double.Parse(parts[1], CultureInfo.InvariantCulture)), off = Left() - expected;
                    if (Math.Abs(off) > .35) throw new Exception(test.name + ": the owner's timer is " + off.ToString("F3") + " s off the host");
                    summary += "off=" + off.ToString("F3") + "; ";
                    Mark(id + "-owner");
                    // Dash charges come back before the next case.
                    yield return Pause(test.dashAt > 0 ? 1.5 : 0);
                }
            }
            if (host) Mark("finisher-complete");
            else yield return Wait(() => Has("finisher-complete"), "complete");
        }
    }
}
