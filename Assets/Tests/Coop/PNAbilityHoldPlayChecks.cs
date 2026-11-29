using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using Mirror;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // Opt-in real peers (--pn-ability-hold, Docs/AbilityHoldPlan.md H4): host, owner client1 (its entity is the subject) and observer client2. A passive test State (30 s, Game clock) is declared on the subject.
    //  A: the host holds its duration for 3 s; the owner's copy must stand still and run again after the release.
    //  B: the owner guesses a hold (as a predicted cast would) and the host holds a moment later (as the authority's cast would); the owner's copy may drop once (the round trip), then stands still; both let go.
    //  C: the owner guesses a hold the host never confirms, then takes it back (a refused cast); the owner's copy must end where the host's is.
    public static class PNAbilityHoldPlayChecks
    {
        public static bool Enabled => Environment.GetCommandLineArgs().Contains("--pn-ability-hold");
        private static readonly EveId StateId = EveId.Parse("test:h4_state"), Source = EveId.Parse("test:h4_hold");

        public static IEnumerator Run(string folder, string peer, PNPlayerMove subject)
        {
            // Nested waits run here (not as Unity coroutines) so a failure inside one is caught and reported.
            var stack = new System.Collections.Generic.Stack<IEnumerator>(); stack.Push(Measure(folder, peer, subject)); Exception failure = null;
            while (stack.Count > 0)
            {
                var current = stack.Peek(); bool next;
                try { next = current.MoveNext(); } catch (Exception e) { failure = e; break; }
                if (!next) { stack.Pop(); continue; }
                if (current.Current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current.Current;
            }
            File.WriteAllText(Path.Combine(folder, peer + ".txt"), failure == null ? "PASS H4 Ability hold " + Summary : "FAIL H4 " + failure);
            if (failure != null) Debug.LogException(failure);
            Application.Quit(failure == null ? 0 : 1);
        }
        private static string Summary = "";

        private static IEnumerator Measure(string folder, string peer, PNPlayerMove subject)
        {
            bool host = NetworkServer.active, owner = peer == "client1";
            var abilities = subject.GetComponent<PNAbilityManager>().Abilities; var view = subject.GetComponent<PNSkillOwnerView>();
            string P(string name) => Path.Combine(folder, name);
            void Mark(string name) => File.WriteAllText(P(name), "ok");
            bool Has(string name) => File.Exists(P(name));
            IEnumerator Wait(Func<bool> condition, string name, double seconds = 40)
            {
                double end = Time.realtimeSinceStartupAsDouble + seconds;
                while (!condition()) { if (Time.realtimeSinceStartupAsDouble > end) throw new TimeoutException("H4 " + name); yield return null; }
            }
            IEnumerator Pause(double seconds) { double end = Time.realtimeSinceStartupAsDouble + seconds; while (Time.realtimeSinceStartupAsDouble < end) yield return null; }
            var definition = new PNAbilitySettings { Id = StateId.ToString(), Kind = PNAbilityKind.State, HasDuration = true, Duration = 30, Clock = PNAbilityClock.Game }.Create();
            if (host) abilities.Define(definition);
            else if (owner) typeof(PNAbilityCollection).GetMethod("DefineBindingAbility", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(abilities, new object[] { definition });
            Mark(peer + "-hold-ready");
            yield return Wait(() => Has("host-hold-ready") && Has("client1-hold-ready") && Has("client2-hold-ready"), "declarations");
            if (!owner && !host)
            {
                // The observer: no owner image of client1 may arrive here.
                yield return Wait(() => Has("hold-complete"), "the run", 120);
                if (view.AppliedCount != 0 || view.AppliedRevision != 0) throw new Exception("H4 owner image leaked to the observer");
                Summary = "(observer)"; yield break;
            }
            // The owner's copy exists once an image carries the State's row (an image captured before the host declared it removes the local copy until then).
            PNAbilityState State() => abilities.IsDisposed ? null : (PNAbilityState)abilities.Find(StateId).FirstOrDefault();
            PNAbilityHoldParts Held() => State()?.HeldParts ?? PNAbilityHoldParts.None;
            double Remaining() { var s = State(); return s != null && s.IsActive && s.DurationRemaining.HasValue ? s.DurationRemaining.Value : -1; }
            double HostNow() => host ? PNTimeService.For(EveRegistrySession.Context).Sample().Local : PNTimeService.For(EveRegistrySession.Context).Sample().Host;
            using (var csv = new StreamWriter(P(peer + "-hold.csv")))
            {
                csv.WriteLine("phase,host,remaining,held");
                string phase = "start";
                void Row() => csv.WriteLine(phase + "," + HostNow().ToString("R", CultureInfo.InvariantCulture) + "," + Remaining().ToString("R", CultureInfo.InvariantCulture) + "," + (int)Held());
                IEnumerator Record(double seconds) { double end = Time.realtimeSinceStartupAsDouble + seconds; while (Time.realtimeSinceStartupAsDouble < end) { Row(); yield return null; } }

                if (host) { State().TryActivate(); view.Resync(); Mark("hold-on"); }
                yield return Wait(() => Has("hold-on"), "state on");
                if (owner) yield return Wait(() => view.Prepared && Remaining() > 0, "owner sees the state");
                phase = "warm"; yield return Record(1.5);

                // A: the authority holds.
                if (host) { var hold = abilities.Hold(new[] { StateId }, PNAbilityHoldParts.Duration, Source); Mark("a-held"); phase = "a-held"; yield return Record(3); hold.Dispose(); Mark("a-released"); phase = "a-after"; yield return Record(2.5); Mark("a-done"); }
                else
                {
                    yield return Wait(() => Has("a-held"), "A start"); phase = "a-held"; yield return Record(1);
                    double at = Remaining(); yield return Record(1.8); double still = at - Remaining();
                    if (Math.Abs(still) > .05 || (Held() & PNAbilityHoldParts.Duration) == 0) throw new Exception("H4 A: the owner's copy ran " + still.ToString("F3") + " s during the authority's hold (held=" + Held() + ")");
                    yield return Wait(() => Has("a-released"), "A release"); phase = "a-after"; yield return Record(1);
                    double t0 = HostNow(), r0 = Remaining(); yield return Record(1.2); double slope = (r0 - Remaining()) / (HostNow() - t0);
                    if (Math.Abs(slope - 1) > .15) throw new Exception("H4 A: after the release the owner's copy runs at " + slope.ToString("F3"));
                    Summary += "A still=" + still.ToString("F3") + " slope=" + slope.ToString("F3") + "; ";
                    yield return Wait(() => Has("a-done"), "A done");
                }

                // B: the owner guesses, the authority confirms.
                if (owner)
                {
                    phase = "b-guess"; double before = Remaining(), began = HostNow();
                    // A guess is made inside a guessed cast (a scope with no cast key: the host's images never settle it, its holder releases it).
                    var cast = abilities.BeginPrediction(); var guess = abilities.Hold(new[] { StateId }, PNAbilityHoldParts.Duration, Source); cast.End();
                    if (!guess.IsGuess) throw new Exception("H4 B: the owner's hold is not a guess");
                    Mark("b-guessed"); yield return Record(3);
                    double drop = before - Remaining();
                    if (drop < -.01 || drop > .35) throw new Exception("H4 B: the owner's copy dropped " + drop.ToString("F3") + " s while guessed and confirmed");
                    guess.Dispose(); Mark("b-guess-released");
                    yield return Wait(() => Has("b-released"), "B host release"); phase = "b-after"; yield return Record(1.2);
                    double t0 = HostNow(), r0 = Remaining(); yield return Record(1.2); double slope = (r0 - Remaining()) / (HostNow() - t0);
                    if (Math.Abs(slope - 1) > .15) throw new Exception("H4 B: after both released the owner's copy runs at " + slope.ToString("F3"));
                    Summary += "B drop=" + drop.ToString("F3") + " slope=" + slope.ToString("F3") + " (guessed " + (HostNow() - began).ToString("F1") + " s); ";
                    Mark("b-done");
                }
                if (host)
                {
                    yield return Wait(() => Has("b-guessed"), "B guess");
                    var hold = abilities.Hold(new[] { StateId }, PNAbilityHoldParts.Duration, Source); phase = "b-held";
                    yield return Wait(() => Has("b-guess-released"), "B owner release", 30);
                    // The authority's cast ends a moment after the owner's guess.
                    yield return Pause(.1); hold.Dispose(); Mark("b-released"); phase = "b-after";
                    yield return Wait(() => Has("b-done"), "B done", 30);
                }

                // C: a guess the authority never confirms, taken back.
                if (owner)
                {
                    phase = "c-guess"; double before = Remaining(), began = HostNow();
                    var scope = abilities.BeginPrediction();
                    var guess = abilities.Hold(new[] { StateId }, PNAbilityHoldParts.Duration, Source); scope.End();
                    yield return Record(1.5); guess.Dispose(); scope.Rollback();
                    phase = "c-after"; yield return Record(1.5);
                    double expected = before - (HostNow() - began), off = Remaining() - expected;
                    if (Math.Abs(off) > .25) throw new Exception("H4 C: after a refused guess the owner's copy is " + off.ToString("F3") + " s off the authority");
                    Summary += "C off=" + off.ToString("F3");
                    Mark("c-done");
                }
                if (host) yield return Wait(() => Has("c-done"), "C done", 30);
                csv.Flush();
                if (host) { if (abilities.Holds.Count != 0) throw new Exception("H4 the host kept a hold"); Mark("hold-complete"); Summary = "(host)"; }
                else yield return Wait(() => Has("hold-complete"), "complete");
            }
        }
    }
}
