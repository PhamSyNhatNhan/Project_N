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
    // `--pn-stroll-coop` (Docs/Entity3DPlan.md, E3; needs --pn-content-test): Orlo walks about in a room of three machines. Each writes where it saw it and what it was doing by the clock of the computer they share; the clients compare
    // theirs with the host's. Client2 draws nothing until Orlo has slept a while, so it meets an activity already under way.
    public sealed partial class PNSkillPlayChecks
    {
        private struct StrollSample { public double At; public Vector2 Place; public string State; public float Time; }
        private static EveEntityLoader Stroller() => EveRegistrySession.IsReady && PNLocalWorldContext.Current != null ? EveRegistrySession.Context.Entities.Snapshot(PNLocalWorldContext.Current.World).FirstOrDefault(x => x.IsReady && x.GetComponent<PNEntityRole>()?.Entity == "project_n:npc") : null;
        private static StrollSample Look(EveEntityLoader orlo)
        {
            // Orlo has no running motion: the name `run` draws its walk, and a guest meets that name for a frame now and then (the speed between two snapshots).
            var p = orlo.transform.position; var model = orlo.GetComponent<PNVisualBody>().Picture as PNModelActor;
            return new StrollSample { At = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds, Place = new Vector2(p.x, p.z), State = model == null ? "none" : model.Animator.State == "run" ? "walk" : model.Animator.State, Time = model == null ? 0 : model.Animator.Time };
        }
        private static string Line(StrollSample s) => FormattableString.Invariant($"{s.At:R};{s.Place.x:R};{s.Place.y:R};{s.State};{s.Time:R}");
        private static StrollSample Read(string line) { var p = line.Split(';'); var c = CultureInfo.InvariantCulture; return new StrollSample { At = double.Parse(p[0], c), Place = new Vector2(float.Parse(p[1], c), float.Parse(p[2], c)), State = p[3], Time = float.Parse(p[4], c) }; }
        private static void Put(PNPlayerMove player, Vector3 place) { var body = player.GetComponent<Rigidbody>(); place.y = player.transform.position.y; player.transform.position = place; body.position = place; body.linearVelocity = Vector3.zero; }

        private IEnumerator StrollCoop(bool host, PNNetworkManager manager)
        {
            if (host)
            {
                yield return Wait(() => Has("client1-lobby") && Has("client2-lobby"), "client lobbies"); if (failed) yield break; yield return Wait(() => manager.CanBeginPlay, "begin play"); if (failed) yield break;
                try { PNGameBootstrap.BeginPlay("roguelite"); } catch (Exception e) { Fail(e); yield break; }
                yield return Wait(() => manager.IsPlaying && Players().Length >= 3, "three players in play"); if (failed) yield break; yield return Wait(() => Has("client1-ready") && Has("client2-ready"), "clients ready"); if (failed) yield break;
                try { var runs = PNGameBootstrap.Runtime.GetComponent<PNGameSession>().Runs; if (!runs.Begin(PNGameFlow.DefaultRun, PNLocalWorldContext.Current.World, 12345UL, out var why)) throw new Exception("run did not begin: " + why); } catch (Exception e) { Fail(e); yield break; }
                yield return Wait(() => PNGameBootstrap.Runtime.GetComponent<PNGameSession>().Runs.Phase == PNRunPhase.Playing, "the run to play"); if (failed) yield break; Mark("stroll-room");
            }
            else
            {
                yield return Wait(() => Has("host-lobby"), "host lobby"); if (failed) yield break; yield return Wait(() => manager.IsPlaying && manager.ClientInputReady && manager.Worlds.DefaultWorld != null && manager.ClientWorldReady(manager.Worlds.DefaultWorld.InstanceId), "client world ready"); if (failed) yield break;
                Mark(name + "-ready"); yield return Wait(() => Has("stroll-room"), "the room"); if (failed) yield break;
            }
            // Everybody stands at the lower rim of the room, out of its sight.
            PNPlayerMove mine = null; yield return Wait(() => (mine = Players().FirstOrDefault(p => p.GetComponent<EveEntityIdentity>()?.OwnerId == manager.RoomOwner)) != null, "the own player"); if (failed) yield break;
            yield return new WaitForSecondsRealtime(1f); Put(mine, new Vector3(16 + (host ? 0 : name == "client1" ? -1.2f : 1.2f), 0, 9.3f)); Mark(name + "-aside");
            if (host)
            {
                yield return Wait(() => Has("client1-aside") && Has("client2-aside"), "everybody aside"); if (failed) yield break; yield return new WaitForSecondsRealtime(1f);
                try
                {
                    var world = PNLocalWorldContext.Current.World; var request = new PNEntityRequest { Entity = "project_n:npc", Template = "project_n:npc", Character = "project_n:orlo", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "stroll", EntityKey = "", Position = new Vector3(16, mine.transform.position.y, 20.5f) };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused Orlo");
                }
                catch (Exception e) { Fail(e); yield break; }
            }
            EveEntityLoader orlo = null; yield return Wait(() => (orlo = Stroller()) != null && orlo.GetComponent<PNVisualBody>().Picture is PNModelActor, "Orlo"); if (failed) yield break;
            bool late = name == "client2"; var skill = orlo.GetComponent<PNSkill>(); if (late) skill.SetObservedActionPresentation(false);
            var samples = new List<StrollSample>(); double began = Time.realtimeSinceStartupAsDouble, slept = -1; bool came = false, drawnLate = false; StrollSample first = default;
            while (Time.realtimeSinceStartupAsDouble - began < 100 && !Has("host-observed"))
            {
                double now = Time.realtimeSinceStartupAsDouble; var look = Look(orlo);
                if (host)
                {
                    if (look.State == "doze" && slept < 0) slept = now; if (slept > 0 && now - slept > 7 && !Has("late-go")) Mark("late-go");
                    if (!came && slept > 0 && now - slept > 14) { came = true; Put(mine, new Vector3(look.Place.x, 0, look.Place.y - 1f)); } if (came && now - slept > 50) { Mark("stroll-ending"); break; }
                }
                else if (late && !drawnLate) { if (Has("late-go")) { drawnLate = true; skill.SetObservedActionPresentation(true); yield return null; yield return null; yield return null; first = Look(orlo); samples.Clear(); } }
                samples.Add(look); yield return null;
            }
            string file = Path.Combine(folder, name + "-stroll.csv");
            if (host)
            {
                yield return new WaitForSecondsRealtime(1.5f); File.WriteAllLines(file, samples.Select(Line)); Mark("host-observed"); File.WriteAllText(Path.Combine(folder, "host-did.txt"), string.Join(", ", orlo.GetComponent<PNStrollBehavior>().Walks));
                try { Check(slept > 0 && came, "on the host it fell asleep when left alone"); Check(samples.Any(x => x.State == "greet"), "and greeted the player who came"); Check(samples.Any(x => x.State == "walk"), "and walked"); } catch (Exception e) { Fail(e); yield break; }
                yield return Wait(() => Has("client1-reported") && Has("client2-reported"), "clients reported"); if (failed) yield break; try { PNGameBootstrap.EndPlay(); } catch (Exception e) { Fail(e); yield break; }
                yield return new WaitForSecondsRealtime(1f); File.WriteAllText(Path.Combine(folder, name + ".txt"), "PASS " + checks + " host states " + string.Join(",", samples.Select(x => x.State).Distinct())); Application.Quit(); yield break;
            }
            yield return Wait(() => Has("host-observed"), "host done"); if (failed) yield break; File.WriteAllLines(file, samples.Select(Line)); string told = "";
            try
            {
                var real = File.ReadAllLines(Path.Combine(folder, "host-stroll.csv")).Select(Read).ToArray(); double end = real[real.Length - 1].At, start = real[0].At + 1.2; int all = 0, near = 0, same = 0, moments = 0, inStep = 0, from = 0; float worst = 0;
                var delay = new List<double>();
                foreach (var s in samples)
                {
                    if (s.At < start || s.At > end) continue; while (from < real.Length && real[from].At < s.At - 1.2) from++; float best = 99; bool state = false, step = false; bool played = s.State == "greet" || s.State == "look" || s.State == "joy";
                    for (int i = from; i < real.Length && real[i].At <= s.At + .1; i++) { float d = Vector2.Distance(real[i].Place, s.Place); if (d < best) best = d; if (real[i].State == s.State) { state = true; if (s.At - real[i].At < .7 && Mathf.Abs(real[i].Time - s.Time) < .12f) step = true; } }
                    all++; if (best < .08f) near++; worst = Mathf.Max(worst, best); if (state) same++; if (played) { moments++; if (step) inStep++; }
                }
                var hostStates = real.Where(x => x.At > start && x.At < end - 1).Select(x => x.State).Distinct().ToArray(); var mineStates = samples.Select(x => x.State).Distinct().ToArray();
                told = " compared " + all + ", same place " + near + " (worst " + worst.ToString("0.000") + " m), same doing " + same + ", motions in step " + inStep + "/" + moments + ", states " + string.Join(",", mineStates) + (late ? ", first drawn " + first.State + " at " + first.Time.ToString("0.00") : "") + ", view failures " + skill.ActionViewFailures; Debug.Log("[stroll] " + name + told);
                Check(all > 300, "enough moments were compared (" + all + ")"); Check(near >= all * .99, "it stands where the host has it"); Check(same >= all * .98, "and does what it does there"); Check(moments > 20 && inStep >= moments * .9, "at the same point of the motion");
                if (!late) Check(hostStates.All(x => mineStates.Contains(x)), "every state was seen (" + string.Join(",", hostStates) + ")"); else Check(drawnLate && first.State == "doze", "who comes late finds it asleep");
                Check(skill.ActionViewFailures == 0 && !((PNModelActor)orlo.GetComponent<PNVisualBody>().Picture).Broken, "no view failed");
            }
            catch (Exception e) { Debug.Log("[stroll] " + told); Fail(new Exception(e.Message + told)); yield break; }
            Mark(name + "-reported"); File.WriteAllText(Path.Combine(folder, name + ".txt"), "PASS " + checks + told); yield return new WaitForSecondsRealtime(2f); Application.Quit();
        }
    }
}
