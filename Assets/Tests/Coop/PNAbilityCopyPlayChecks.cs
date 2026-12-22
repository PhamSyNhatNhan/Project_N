using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // Opt-in real peers (--pn-ability-copy with --pn-content-test, Docs/AbilitySourcePlan.md AB2): host, owner client1 (its entity is the subject), observer client2. The host puts copies of one test weapon
    // (`PNTestCopyShotBehavior`: one shot, 12 s) in the subject's hand by a binding override that names the copy, the way the held item will.
    //  A: client1 fires copy a and the host swaps to b while the cast still runs: the cast keeps a; b arrives full; a goes on counting on both. B: b is fired at once, a comes back with its own time.
    //  C: a guess the host declines. D: a swap that may overtake the press: whatever the order, the copy in hand ends as the host has it. E: nothing in hand; every copy recovers and none is left on either side.
    public static class PNAbilityCopyPlayChecks
    {
        public static bool Enabled => Environment.GetCommandLineArgs().Contains("--pn-ability-copy");
        private static string Summary = "";

        public static IEnumerator Run(string folder, string peer, PNPlayerMove subject)
        {
            var stack = new Stack<IEnumerator>(); stack.Push(Measure(folder, peer, subject)); Exception failure = null;
            while (stack.Count > 0)
            {
                var current = stack.Peek(); bool next;
                try { next = current.MoveNext(); } catch (Exception e) { failure = e; break; }
                if (!next) { stack.Pop(); continue; }
                if (current.Current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current.Current;
            }
            File.WriteAllText(Path.Combine(folder, peer + ".txt"), failure == null ? "PASS AB2 copies " + Summary : "FAIL AB2 " + Summary + failure);
            if (failure != null) { Debug.LogException(failure); File.WriteAllText(Path.Combine(folder, "copies-failed"), peer); }
            Application.Quit(failure == null ? 0 : 1);
        }

        private static IEnumerator Measure(string folder, string peer, PNPlayerMove subject)
        {
            bool host = NetworkServer.active, owner = peer == "client1"; int checks = 0;
            var abilities = subject.GetComponent<PNAbilityManager>().Abilities; var view = subject.GetComponent<PNSkillOwnerView>(); var skill = subject.GetComponent<PNSkill>(); var remote = subject.GetComponent<PNSkillRemoteInput>();
            var ready = PNTestCopyShotBehavior.Ready;
            string P(string name) => Path.Combine(folder, name);
            void Mark(string name, string text = "ok") { File.WriteAllText(P(name + ".pending"), text); File.Move(P(name + ".pending"), P(name)); }
            bool Has(string name) => File.Exists(P(name));
            double[] Numbers(string name) => File.ReadAllText(P(name)).Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            void Check(bool ok, string what) { if (!ok) throw new Exception(what + " | " + State()); checks++; Debug.Log("SKILL PASS " + peer + " AB2 " + what); }
            // Instances, not Find: the owner knows the Ability only once it follows the host to the profile.
            PNAbilityCooldown Now() => (PNAbilityCooldown)abilities.Instances.FirstOrDefault(x => x.Id == ready);
            PNAbilityCooldown Away(string source) => (PNAbilityCooldown)abilities.PutAwayCopies.FirstOrDefault(x => x.Source == source);
            string One(PNAbility x) => x.Source + ":" + x.Amount + "/" + ((PNAbilityCooldown)x).CooldownRemaining.ToString("F2");
            string State() => "hand=" + (Now() == null ? "-" : One(Now())) + " away=" + string.Join(",", abilities.PutAwayCopies.Select(One)) + " casting=" + (skill.CurrentInvocation != null) + " pending=" + remote.PendingPredictions + " rolled=" + remote.RolledBackCount;
            double HostNow() => host ? PNTimeService.For(EveRegistrySession.Context).Sample().Local : PNTimeService.For(EveRegistrySession.Context).Sample().Host;
            string Stamp(double value) => HostNow().ToString("R", CultureInfo.InvariantCulture) + " " + value.ToString("R", CultureInfo.InvariantCulture);
            IEnumerator Wait(Func<bool> condition, string name, double seconds = 30)
            { double end = Time.realtimeSinceStartupAsDouble + seconds; while (!condition()) { if (Time.realtimeSinceStartupAsDouble > end) throw new TimeoutException("AB2 " + name + " | " + State()); if (File.Exists(P("copies-failed"))) throw new Exception("another peer failed while waiting for " + name); yield return null; } }
            bool Hand(string source, int amount) => Now() != null && Now().Source == source && Now().Current == amount;
            bool Settled() => remote.PendingPredictions == 0 && skill.CurrentInvocation == null;
            bool Press()
            {
                bool started = skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); return started;
            }
            // How far this machine's count is from the host's, both read at one host time.
            double Off(string file, PNAbilityCooldown mine) { var at = Numbers(file); return mine.CooldownRemaining - (at[1] - (HostNow() - at[0])); }
            PNSkillBindingLease lease = null;
            void Take(string source)
            {
                lease?.Dispose(); lease = null; if (source == null) return;
                var receipt = skill.Bindings.AcquireOverride("ab2", new PNSkillOverrideRequest(new[] { new KeyValuePair<EveId, EveId>(PNSkillSlots.Attack, PNTestCopyShotBehavior.Profile) }, source: source));
                if (receipt.Status == PNSkillBindingReceiptStatus.Failed) throw receipt.Error ?? new Exception("AB2 override refused"); lease = receipt.Lease;
            }

            Mark(peer + "-copies"); yield return Wait(() => Has("host-copies") && Has("client1-copies") && Has("client2-copies"), "everyone");
            if (!host && !owner)
            {
                yield return Wait(() => Has("copies-complete"), "the run", 150);
                Check(view.AppliedCount == 0 && abilities.PutAwayCopies.Count == 0, "the observer was told nothing of client1's copies"); Summary = checks + " (observer)"; yield break;
            }
            yield return Wait(() => skill.CurrentInvocation == null, "idle");

            // A
            if (host) { Take("a"); Check(Hand("a", 1), "copy a in hand"); Mark("a-taken"); }
            if (owner)
            {
                yield return Wait(() => Has("a-taken") && Hand("a", 1) && view.Bindings.TryGetValue(PNSkillSlots.Attack, out var p) && p == PNTestCopyShotBehavior.Profile, "client1 has copy a in hand");
                int predicted = remote.PredictedCount; Check(Press() && Hand("a", 0) && remote.PredictedCount == predicted + 1, "client1's press spends a's shot at once"); Mark("a-pressed");
                bool stained = false; yield return Wait(() => { if (Now() != null && Now().Source == "b" && Now().Current == 0) stained = true; return Hand("b", 1) && Has("a-swapped"); }, "client1 has copy b, full");
                yield return Wait(Settled, "the guess is answered"); Check(!stained && remote.RolledBackCount == 0 && Hand("b", 1), "b was never seen without its shot, and nothing was taken back");
                Check(Away("a") != null, "client1 keeps counting a"); double off = Off("a-swapped", Away("a")); Check(Math.Abs(off) < .35, "in step with the host (" + off.ToString("F3") + " s apart)"); Summary += "a apart " + off.ToString("F3") + "; ";
                Mark("a-done");
            }
            if (host)
            {
                yield return Wait(() => Hand("a", 0), "the host casts a's shot"); Take("b");
                Check(skill.CurrentInvocation != null && Hand("a", 0), "swapped while the cast runs: the cast keeps a"); yield return Wait(() => Hand("b", 1), "b after the cast");
                Check(Away("a") != null && skill.CurrentInvocation == null, "then b is in hand, a put away"); Mark("a-swapped", Stamp(Away("a").CooldownRemaining)); yield return Wait(() => Has("a-done"), "A");
            }

            // B
            if (owner)
            {
                Check(Press() && Hand("b", 0), "b fires while a still recovers"); Mark("b-pressed"); yield return Wait(Settled, "b's guess is answered"); Check(remote.RolledBackCount == 0, "b's shot stood"); Mark("b-settled");
                yield return Wait(() => Has("a-back") && Now() != null && Now().Source == "a", "a is back"); double off = Off("a-back", Now()); Check(Now().Current == 0 && Math.Abs(off) < .35, "a comes back with its own time (" + off.ToString("F3") + " s apart)");
                int shots = PNTestCopyShotBehavior.Shots, rolled = remote.RolledBackCount; Press(); Check(PNTestCopyShotBehavior.Shots == shots && skill.CurrentInvocation == null, "a cannot fire yet"); 
                // The files between the peers are faster than the network: without this the host could swap first and cast the late press with the next copy.
                long sent = remote.LastSentKey; yield return Wait(() => Settled() && remote.AckedKey >= sent, "the empty press is answered"); Mark("b-done");
            }
            if (host)
            {
                yield return Wait(() => Has("b-settled") && Hand("b", 0) && skill.CurrentInvocation == null, "the host casts b's shot"); Take("a"); Check(Now().Source == "a" && Now().Current == 0 && Away("b") != null, "a back in hand, b put away"); Mark("a-back", Stamp(Now().CooldownRemaining));
                yield return Wait(() => Has("b-done"), "B"); Check(PNTestCopyShotBehavior.Shots == 2, "two shots so far (" + PNTestCopyShotBehavior.Shots + ")");
            }

            // C
            if (host) { Take("c"); Mark("c-taken"); yield return Wait(() => Has("c-imaged"), "client1's image"); Check(Now().TryConsume(), "the host spends c's shot behind client1's back"); Mark("c-drained"); yield return Wait(() => Has("c-done"), "C"); }
            if (owner)
            {
                yield return Wait(() => Has("c-taken") && Hand("c", 1), "copy c"); var image = abilities.CaptureReplica().ToList(); Mark("c-imaged"); yield return Wait(() => Has("c-drained") && Hand("c", 0), "c drained");
                int rolled = remote.RolledBackCount; abilities.ApplyReplica(image); Check(Hand("c", 1) && Press() && Hand("c", 0), "client1 guesses on a stale image"); yield return Wait(() => remote.RolledBackCount > rolled && Settled(), "the host declines");
                yield return Wait(() => Hand("c", 0), "the host's count is back"); Check(remote.Refusals.Any(r => r.Reason == "declined"), "the declined shot of c is taken back"); Mark("c-done");
            }

            // D
            if (host)
            {
                Take("d"); Mark("d-taken"); yield return Wait(() => Has("d-pressed"), "client1 presses with d"); Take("e"); int before = 2;
                yield return Wait(() => PNTestCopyShotBehavior.Shots > before && skill.CurrentInvocation == null && Now().Source == "e", "the press is cast");
                bool withE = Now().Current == 0; Check(withE != (Away("d") != null), "exactly one copy paid (" + (withE ? "e: the swap came first" : "d: the press came first") + ")"); Summary += withE ? "swap first; " : "press first; ";
                Mark("d-cast", Now().Current.ToString()); yield return Wait(() => Has("e-seen"), "client1 sees e"); Take("d"); Mark("d-back", Now().Current.ToString()); yield return Wait(() => Has("d-done"), "D");
            }
            if (owner)
            {
                yield return Wait(() => Has("d-taken") && Hand("d", 1), "copy d"); Check(Press() && Hand("d", 0), "client1 fires d"); Mark("d-pressed");
                yield return Wait(() => Has("d-cast") && Settled() && Hand("e", (int)Numbers("d-cast")[0]), "e as the host has it"); Mark("e-seen");
                yield return Wait(() => Has("d-back") && Hand("d", (int)Numbers("d-back")[0]), "d as the host has it"); Check(remote.PendingPredictions == 0, "both copies agree whatever came first"); Mark("d-done");
            }

            // E
            if (host)
            {
                Take(null); Check(Now() == null && abilities.PutAwayCopies.Count >= 2, "nothing in hand: the fired copies wait (" + abilities.PutAwayCopies.Count + ")"); Mark("e-empty");
                for (int i = 0; i < 40; i++) { Take("x" + i % 3); yield return null; } Take(null);
                yield return Wait(() => abilities.PutAwayCopies.Count == 0, "every copy recovers"); Check(Now() == null && abilities.Instances.All(x => x.Id != ready), "none is left on the host after 40 more swaps"); Mark("e-recovered"); yield return Wait(() => Has("e-done"), "E"); Mark("copies-complete");
            }
            if (owner)
            {
                yield return Wait(() => Has("e-recovered") && Now() == null, "nothing in client1's hand"); yield return Wait(() => abilities.PutAwayCopies.Count == 0, "client1's copies recover too", 3);
                Check(view.Bindings.TryGetValue(PNSkillSlots.Attack, out var own) && own != PNTestCopyShotBehavior.Profile, "her own attack is back"); Mark("e-done");
            }
            Summary = checks + " " + Summary;
        }
    }
}
