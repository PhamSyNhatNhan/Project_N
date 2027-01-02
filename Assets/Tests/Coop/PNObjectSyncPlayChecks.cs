using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // SpawnedObjectSyncPlan O3 over the real wire (flag --pn-object-sync, character Eve 2): client1 summons its pet, the host puts enemies near it, the pet shoots.
    // Client2 (and client1) must see the host's projectiles as copies through the object channel, and see the pet at the same size and near its owner (PNMove + summon_scale).
    public static class PNObjectSyncPlayChecks
    {
        public static bool Enabled => Environment.GetCommandLineArgs().Contains("--pn-object-sync") || O4 || Refuse || NoGuess || O6 || SharedScenario || Enemy || Melee || Quiet || O5 || O5b || Load || Hits || Dodge || DodgeBlast || DodgeMelee || DodgeSidus || DodgeOrlo || DodgeSidusForger || DodgeSidusChanter || DodgeSidusWeaver || DodgeSidusReaper || DodgeSlam || DodgePoint || DodgeDash || Grace || BindingChange || WorldChange || MeleeMany || Strike || StrikeAll || Crown || PresenceScenario || Slow || TraitScenario || MultiStrike || Push;
        private static bool Dodge => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodge");
        // V2 variant of the dodge fixture: the host drops a cylinder blast where it sees the player (plan 4.4c); the machine of the player decides whether it hurt him.
        // O7 (--pn-object-sync-strike): the host spawns a Starkeeper next to the players and its AI sweeps them; every other machine must replay the sweep from the enemy's `skill_cast` block.
        // G8c (--pn-object-sync-strikeall): one of every enemy next to the players; each Action the host publishes must be replayed on the others, none dropped, whatever context it needs.
        // Time check (--pn-object-sync-slow): the host slows a Starkeeper's own clock (as a slow area would) 15 s in; every machine records how long its copy of each sweep ran against how long the stream listed the run.
        private static bool Slow => Environment.GetCommandLineArgs().Contains("--pn-object-sync-slow");
        private static bool StrikeAll => Environment.GetCommandLineArgs().Contains("--pn-object-sync-strikeall");
        // Sidus crown (--pn-object-sync-crown, Docs/BuffLookPlan.md): the host spawns a Starherald with two neighbours; every machine must draw the crown from its Buff replica, reserve the room
        // over the head, and after the host dispels Sidus draw the shatter and return the room.
        private static bool Crown => Environment.GetCommandLineArgs().Contains("--pn-object-sync-crown");
        // Entrance / exit over the wire (Docs/EnemyEntranceExitPlan.md P6): the host spawns two Starweavers with their falling-star entrance, every machine must see them arrive, drawn, then
        // act, and after the host kills them see the star dust and the removal.
        private static bool PresenceScenario => Environment.GetCommandLineArgs().Contains("--pn-object-sync-presence");
        private static bool Strike => Environment.GetCommandLineArgs().Contains("--pn-object-sync-strike");
        private static bool DodgeBlast => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgeblast");
        private static bool DodgeMelee => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgemelee");
        // --pn-object-sync-dodgesidus (Docs/StarSidusSkillsPlan.md, SS1): the melee dodge with a Starkeeper the host keeps blessed: its thrust and its second lunge are judged on the player's machine and drawn on all.
        // --pn-object-sync-dodgeorlo (Docs/Entity3DPlan.md, E2; needs --pn-content-test): the same monster with a body in 3D: each machine writes which states it showed and where it looked.
        private static bool DodgeOrlo => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgeorlo");
        private static bool DodgeSidus => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgesidus");
        // --pn-object-sync-dodgesidusforger (SS2): the same with a blessed Starforger: its two extra hammers are judged on the player's machine, its struck stars are projectiles every machine flies itself.
        private static bool DodgeSidusForger => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgesidusforger");
        // --pn-object-sync-dodgesiduschanter (SS3): the same with a blessed Starchanter: its three blows are judged on the player's machine, its jump and the place where its thrown fork rings must be the host's.
        private static bool DodgeSidusChanter => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgesiduschanter");
        // --pn-object-sync-dodgesidusweaver (SS4): the same with a blessed Starweaver, which has no melee blow: its needles (projectiles) and its threads (strip blasts) are judged on the player's machine, every thread must lie where the
        // host's lies and snap with it, and a needle's contact must be drawn at the person it struck.
        private static bool DodgeSidusWeaver => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgesidusweaver");
        // --pn-object-sync-dodgesidusreaper (SS5): the same with a blessed Starreaper: its sweeps are judged on the player's machine; where it hung over the disc it cut and where its rush ended must be the host's places with the body there,
        // and every machine must draw its flying blades and the shadows of its ring.
        private static bool DodgeSidusReaper => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgesidusreaper");
        // Added to one of the above: from second 40 on the guests have little health left, so each dies of a claimed blow (the count of claims has to hold for that one too).
        private static bool Lethal => Environment.GetCommandLineArgs().Contains("--pn-object-sync-lethal");
        private static bool DodgeSlam => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgeslam");
        private static bool DodgePoint => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgepoint");
        private static bool DodgeDash => Environment.GetCommandLineArgs().Contains("--pn-object-sync-dodgedash");
        private static bool Grace => Environment.GetCommandLineArgs().Contains("--pn-object-sync-grace");
        // --pn-object-sync-binding / --pn-object-sync-world (G9c): the host changes client1's skill binding / moves client1 to another world while its Ultimate is running; the cast must end with the change.
        private static bool BindingChange => Environment.GetCommandLineArgs().Contains("--pn-object-sync-binding");
        private static bool SharedScenario => Environment.GetCommandLineArgs().Contains("--pn-object-sync-shared");
        private static bool WorldChange => Environment.GetCommandLineArgs().Contains("--pn-object-sync-world");
        // --pn-object-sync-late: the melee fixture with 30 slashes; the host tallies the Dealt reports no receiver took because the hitbox had already ended (late) against those a live hitbox refused (plan 4.4d, "late Dealt").
        private static bool MeleeMany => Environment.GetCommandLineArgs().Contains("--pn-object-sync-late");
        private static bool Load => Environment.GetCommandLineArgs().Contains("--pn-object-sync-load");
        private static bool Hits => Environment.GetCommandLineArgs().Contains("--pn-object-sync-hits");
        private static bool O5 => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o5");
        private static bool O5b => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o5b");
        // IL scenarios (clone-only builds, Docs/InstanceLifecyclePlan.md): --pn-object-sync-trait (client1 dashes twice with a clone-patched Eve whose dash field carries the solizeitastronhringur trait)
        // and --pn-object-sync-multistrike (the host makes three multi-strike blasts on client1's player).
        private static bool TraitScenario => Environment.GetCommandLineArgs().Contains("--pn-object-sync-trait");
        private static bool MultiStrike => Environment.GetCommandLineArgs().Contains("--pn-object-sync-multistrike");
        // --pn-object-sync-push (Docs/BodyMotionPlan.md M4): the host pushes client1 player three times (one lift, one with two parallel commands); every machine reads how far the body moved, the host counts how often its safety net had to act.
        private static bool Push => Environment.GetCommandLineArgs().Contains("--pn-object-sync-push");
        // O4 (character Eve): client1 casts Skill (three homing projectiles) near enemies; the shooter must see a guess before any answer and no second copy, the host must take the shooter's reports, client2 sees copies.
        private static bool O4 => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o4");
        // --pn-object-sync-o4r: the host refuses the shooter's cast (a Control lock the client did not know yet): the guess must go and nothing must show or hurt anywhere.
        private static bool Refuse => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o4r");
        // --pn-object-sync-o4n: the shooter's machine does not guess (hook): the host's real projectiles hit the enemies themselves and the shooter sees ordinary copies.
        private static bool NoGuess => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o4n");
        // --pn-object-sync-o6: late observers and the queue: a fresh baseline of living objects, a flood that overflows the host's queue, and the bytes the channel cost.
        // --pn-object-sync-enemy: the host fires the enemy and summon projectile definitions at client1's entity; every observer must show each one as a copy, tell OnImpact once per projectile, and draw the Starforger contact burst.
        private static bool Enemy => Environment.GetCommandLineArgs().Contains("--pn-object-sync-enemy");
        private static bool Capture => Environment.GetCommandLineArgs().Contains("--pn-capture-burst");
        // --pn-object-sync-melee: client1's Eve slashes enemies the host put next to her; the host tells each hit as Real, client1 as Guess, client2 (not the shooter) as Copy through the combat channel (plan 4.4b item 1).
        private static bool Melee => Environment.GetCommandLineArgs().Contains("--pn-object-sync-melee");
        // --pn-object-sync-quiet: nobody fights for 15 s; every machine tallies the combat events it is told (kind / target layer / source) to find what the background traffic is. Measurement only, it never fails on counts.
        private static bool Quiet => Environment.GetCommandLineArgs().Contains("--pn-object-sync-quiet");
        private static bool O6 => Environment.GetCommandLineArgs().Contains("--pn-object-sync-o6");
        private static IEnumerator Wait(Func<bool> ready, string label, double seconds = 60, Func<string> detail = null)
        { double until = Time.realtimeSinceStartupAsDouble + seconds; while (!ready()) { if (Time.realtimeSinceStartupAsDouble > until) throw new TimeoutException(label + (detail != null ? " [" + detail() + "]" : "")); yield return null; } }

        public static IEnumerator Run(string folder, string name, PNPlayerMove e1)
        {
            PNReportOvershoot.Enabled = true; PNReportOvershoot.Clear();
            Exception failure = null; var log = new System.Text.StringBuilder();
            var stack = new System.Collections.Generic.Stack<IEnumerator>(); stack.Push(Body(folder, name, e1, log));
            while (stack.Count > 0)
            {
                var e = stack.Peek(); bool next = false;
                try { next = e.MoveNext(); } catch (Exception x) { failure = x; }
                if (failure != null) break;
                if (!next) { stack.Pop(); continue; }
                if (e.Current is IEnumerator child) { stack.Push(child); continue; }
                yield return e.Current;
            }
            File.WriteAllText(Path.Combine(folder, name + ".txt"), (failure == null ? "PASS " : "FAIL ") + "O3 object sync fixture " + log + (failure == null ? "" : " " + failure));
            if (failure != null) Debug.LogException(failure);
            Application.Quit(failure == null ? 0 : 1);
        }

        private static void Mark(string folder, string value) { var path = Path.Combine(folder, value); File.WriteAllText(path + ".pending", "ok"); File.Move(path + ".pending", path); }

        private static IEnumerator Body(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var scene = e1.gameObject.scene;
            var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, scene);
            if (projectiles.Session == null) throw new Exception("no projectile manager");
            if (O4 || Refuse || NoGuess) { yield return O4Body(folder, name, e1, log); yield break; }
            if (Enemy) { yield return EnemyBody(folder, name, e1, log); yield break; }
            if (Melee || MeleeMany) { yield return MeleeBody(folder, name, e1, log); yield break; }
            if (O5) { yield return O5Body(folder, name, e1, log); yield break; }
            if (O5b) { yield return O5bBody(folder, name, e1, log); yield break; }
            if (TraitScenario) { yield return TraitBody(folder, name, e1, log); yield break; }
            if (MultiStrike) { yield return MultiStrikeBody(folder, name, e1, log); yield break; }
            if (Push) { yield return PushBody(folder, name, e1, log); yield break; }
            if (Load) { yield return LoadBody(folder, name, e1, log); yield break; }
            if (Hits) { yield return HitsBody(folder, name, e1, log); yield break; }
            if (Dodge || DodgeBlast) { yield return DodgeBody(folder, name, e1, log); yield break; }
            if (DodgeMelee) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starkeeper", "tarkeeper"); yield break; }
            if (DodgeOrlo) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:test_orlo_keeper", "tarkeeper", true, false, true); yield break; }
            if (DodgeSidus) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starkeeper", "tarkeeper", true, false, true); yield break; }
            if (DodgeSidusForger) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starforger", "tarforger", false, false, true); yield break; }
            if (DodgeSidusChanter) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starchanter", "tarchanter", false, false, true); yield break; }
            if (DodgeSidusWeaver) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starweaver", "tarweaver", false, false, true); yield break; }
            if (DodgeSidusReaper) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starreaper", "tarreaper", false, false, true); yield break; }
            if (DodgeSlam) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starforger", "tarforger"); yield break; }
            if (DodgePoint) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starkeeper", "tarkeeper", true); yield break; }
            if (DodgeDash) { yield return DodgeMeleeBody(folder, name, e1, log, "project_n:starkeeper", "tarkeeper", true, true); yield break; }
            if (Grace) { yield return GraceBody(folder, name, e1, log); yield break; }
            if (BindingChange) { yield return BindingBody(folder, name, e1, log); yield break; }
            if (WorldChange) { yield return WorldBody(folder, name, e1, log); yield break; }
            if (SharedScenario) { yield return SharedBody(folder, name, e1, log); yield break; }
            if (Strike) { yield return StrikeBody(folder, name, e1, log); yield break; }
            if (Slow) { yield return SlowBody(folder, name, e1, log); yield break; }
            if (StrikeAll) { yield return StrikeAllBody(folder, name, e1, log); yield break; }
            if (Crown) { yield return CrownBody(folder, name, e1, log); yield break; }
            if (PresenceScenario) { yield return PresenceBody(folder, name, e1, log); yield break; }
            if (Quiet) { yield return QuietBody(folder, name, e1, log); yield break; }
            if (O6) { yield return O6Body(folder, name, e1, log); yield break; }
            var petSkill = e1.GetComponent<PNEve2Skill>();
            if (petSkill == null) throw new Exception("this fixture needs Eve 2 (--pn-skill-character=project_n:eve_2)");
            var summoner = e1.GetComponent<EveEntityIdentity>().Id;
            if (host)
            {
                // summon_scale x2 on the owner (host side stats), so the pet is made at double size and the clients must give their copy the same size.
                e1.GetComponent<PNStat>().SetSource(EveId.Parse("test:o3_summon_scale"), new[] { new EveStatModifier(PNContentIds.SummonScale, 1d, 1, PNContentIds.Scale) });
                Mark(folder, "host-scaled");
            }
            if (name == "client1")
            {
                yield return Wait(() => Has("host-scaled"), "host scaled");
                var abilities = e1.GetComponent<PNAbilityManager>().Abilities;
                int Charges() { foreach (var item in abilities.CaptureReplica()) if (item.Id == PNSummonGameplayContent.Eve2PetReady) return item.Amount; return -1; }
                var remote = e1.GetComponent<PNSkillRemoteInput>();
                yield return Wait(() => Charges() >= 1 && remote != null && remote.IsBound && petSkill.CanInput, "client1 pet ready");
                yield return new WaitForSecondsRealtime(2f);
                petSkill.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                petSkill.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
                Mark(folder, "client1-petcast");
            }
            if (host)
            {
                yield return Wait(() => Has("client1-petcast"), "client1 pet cast");
                yield return Wait(() => PNSummons.Count(summoner, "eve2_pet") >= 1, "the host summoned the pet");
                var world = PNLocalWorldContext.Current.World;
                for (int i = 0; i < 2; i++)
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:enemy" + i, EntityKey = "", Position = e1.transform.position + new Vector3(i == 0 ? 1.2f : -1.2f, 0, -0.6f) };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused an enemy");
                }
                Mark(folder, "host-enemies");
            }
            yield return Wait(() => Has("host-enemies"), "enemies");

            // Observe for a while: peak copies in the projectile manager, the pet's size and distance to its owner.
            int copies = 0, lastReplicas = 0, peakReplicas = 0, peakActive = 0; float peakDistance = 0, minDistance = float.MaxValue; Vector3 petScale = Vector3.zero; bool petSeen = false;
            double until = Time.realtimeSinceStartupAsDouble + 12;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                { int now = projectiles.ReplicaCount; if (now > lastReplicas) copies += now - lastReplicas; lastReplicas = now; } peakReplicas = Math.Max(peakReplicas, projectiles.ReplicaCount); peakActive = Math.Max(peakActive, projectiles.ActiveCount);
                var pet = UnityEngine.Object.FindObjectsByType<PNPetShooterBehavior>().FirstOrDefault(x => x.isActiveAndEnabled);
                if (pet != null) { petSeen = true; petScale = pet.transform.lossyScale; float d = Vector3.Distance(pet.transform.position, e1.transform.position); peakDistance = Math.Max(peakDistance, d); minDistance = Math.Min(minDistance, d); }
                yield return null;
            }
            log.Append(name + ": peakReplicas=" + peakReplicas + " copies=" + copies + " peakActive=" + peakActive + " petSeen=" + petSeen + " petScale=" + petScale + " dist=" + minDistance + ".." + peakDistance + "; ");
            if (host) File.WriteAllText(Path.Combine(folder, "host.petscale"), petScale.x.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            if (host) { if (Mathf.Abs(petScale.x - 2f) > .05f) throw new Exception("the host pet is not doubled " + log); if (peakActive < 1) throw new Exception("the pet shot nothing on the host (peakActive 0) " + log); Mark(folder, "host-observed"); }
            yield return Wait(() => Has("host-observed"), "host observed");
            if (!host)
            {
                if (peakReplicas < 1) throw new Exception("this client never saw a projectile copy " + log);
                if (!petSeen) throw new Exception("this client never saw the pet " + log);
                float hostScale = float.Parse(File.ReadAllText(Path.Combine(folder, "host.petscale")), System.Globalization.CultureInfo.InvariantCulture);
                if (Mathf.Abs(hostScale - petScale.x) > 1e-3f * Mathf.Max(1f, hostScale)) throw new Exception("the pet size differs: host " + hostScale + " here " + petScale.x + " " + log);
                if (peakDistance > 30f) throw new Exception("the pet strayed far from its owner (" + peakDistance + ") " + log);
            }
        }

        private static IEnumerator O4Body(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, e1.gameObject.scene);
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("O4 fixture needs Eve (--pn-skill-character=project_n:eve)");
            double Health() { double sum = 0; foreach (var stat in UnityEngine.Object.FindObjectsByType<PNStat>()) if (stat.gameObject.layer == PNLayers.Enemy && stat.IsReady) sum += stat.GetCurrent(PNContentIds.Health); return sum; }
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                foreach (var offset in new[] { new Vector3(3f, 0, 0), new Vector3(-3f, 0, 2f) })
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:o4enemy" + offset.x, EntityKey = "", Position = e1.transform.position + offset };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused an enemy");
                }
                yield return Wait(() => Health() > 0, "enemies exist");
                File.WriteAllText(Path.Combine(folder, "host.health0"), Health().ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                Mark(folder, "host-enemies");
            }
            yield return Wait(() => Has("host-enemies"), "enemies");
            yield return new WaitForSecondsRealtime(1.5f); // enemies replicate to the clients
            // Every machine reacts to hits on the enemies through the hurt signal (the engine adds no reaction of its own): the phases it is told are counted.
            int early = 0, confirmed = 0, matched = 0, cancelled = 0; double applied = 0;
            foreach (var stat in UnityEngine.Object.FindObjectsByType<PNStat>())
                if (stat.gameObject.layer == PNLayers.Enemy && stat.IsReady)
                    PNHurtSignal.For(stat).Hurt += info =>
                    {
                        if (info.Phase == PNHurtPhase.Early) early++; else if (info.Phase == PNHurtPhase.Cancelled) cancelled++;
                        else { confirmed++; if (info.MatchedEarly) matched++; applied += info.Event.Applied; }
                    };
            int delivered0 = PNCombatEvents.Delivered, published0 = PNCombatEvents.Published;
            int peakAny = 0, peakReplicas = 0; bool guessBeforeAck = false; long sent = 0;
            var held = new System.Collections.Generic.List<IDisposable>();
            if (host && Refuse)
            {
                // (e1 is client1's entity on every machine.) Its skills are locked on the host before the cast; the shooter's machine is told to guess regardless, so the host refuses a cast that was guessed.
                if (e1.GetComponent<PNControlManager>() is PNControlManager controls && controls.IsReady) held.Add(controls.State.Acquire("o4 refuse", new[] { PNControlIds.SkillAll }));
                if (held.Count == 0) throw new Exception("the host could not lock client1's skills");
                Mark(folder, "host-locked");
            }
            if (Refuse && name != "host") yield return Wait(() => Has("host-locked"), "host locked");
            if (name == "client1")
            {
                yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy && eve.SkillRecovery.Current >= 1, "Eve ready for Skill");
                yield return new WaitForSecondsRealtime(1f);
                if (NoGuess) remote.GuessEnabled = false;
                if (Refuse) { yield return new WaitForSecondsRealtime(1f); remote.IgnorePause = true; }
                eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
                sent = remote.LastSentKey; Mark(folder, "client1-cast");
            }
            yield return Wait(() => Has("client1-cast"), "client1 cast");
            double until = Time.realtimeSinceStartupAsDouble + 8;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                int active = projectiles.Snapshot().Count; peakAny = Math.Max(peakAny, active); peakReplicas = Math.Max(peakReplicas, projectiles.ReplicaCount);
                if (name == "client1" && active > 0 && remote.AckedKey < sent) guessBeforeAck = true;
                yield return null;
            }
            foreach (var lease in held) lease.Dispose();
            yield return new WaitForSecondsRealtime((float)PNCombatEvents.EarlyHoldSeconds + .5f);
            var combatManager = (PNNetworkManager)NetworkManager.singleton;
            log.Append(name + " combat: early=" + early + " confirmed=" + confirmed + " matched=" + matched + " cancelled=" + cancelled + " applied=" + applied + " delivered=" + (PNCombatEvents.Delivered - delivered0) + " published=" + (PNCombatEvents.Published - published0) + " pending=" + PNCombatEvents.PendingEarly + (host ? " bytes=" + combatManager.CombatBytesSent + " events=" + combatManager.CombatEventsSent + " packets=" + combatManager.CombatPacketsSent + " dropped=" + combatManager.CombatDropped : "") + "; ");
            if (PNCombatEvents.PendingEarly != 0) throw new Exception("an early hit is still waiting after its hold " + log);
            if (early != matched + cancelled) throw new Exception("an early hit was neither matched nor cancelled " + log);
            if (host && !Refuse && (confirmed < 1 || PNCombatEvents.Published - published0 < 1 || combatManager.CombatEventsSent < 1 || combatManager.CombatDropped != 0)) throw new Exception("the host published no combat event or lost one " + log);
            if (!host && !Refuse && confirmed < 1) throw new Exception("this client was told no confirmed hit " + log);
            if (Refuse && !host && confirmed != 0) throw new Exception("a refused cast hurt something that was told here " + log);
            if (name == "client1" && !Refuse && !NoGuess && (early < 1 || matched < 1)) throw new Exception("the shooter was told no early hit, or none was matched to the host's event " + log);
            if ((name == "client2" || NoGuess && name == "client1") && early != 0) throw new Exception("this machine guessed nothing but was told an early hit " + log);
            log.Append(name + ": peak=" + peakAny + (name == "client1" ? " adopted=" + projectiles.Adoptions + " turns=" + projectiles.AdoptTurns + " targetChanges=" + projectiles.AdoptTargetChanges + " factorFixes=" + projectiles.AdoptFactorFixes : "") + " replicas=" + peakReplicas + " guessBeforeAck=" + guessBeforeAck + " hitsApplied=" + remote.HitsApplied + " hitsRejected=" + remote.HitsRejected + " predicted=" + remote.PredictedCount + " rolledBack=" + remote.RolledBackCount + " refusals=" + string.Join(";", remote.Refusals.Select(x => x.Key + ":" + x.Reason)) + " acked=" + remote.AckedKey + " sent=" + sent + " health=" + Health() + (host ? " objectBytes=" + ((PNNetworkManager)NetworkManager.singleton).ObjectBytesSent + " records=" + ((PNNetworkManager)NetworkManager.singleton).ObjectRecordsSent + " packets=" + ((PNNetworkManager)NetworkManager.singleton).ObjectPacketsSent : "") + "; ");
            if (host)
            {
                double before = double.Parse(File.ReadAllText(Path.Combine(folder, "host.health0")), System.Globalization.CultureInfo.InvariantCulture);
                if (Refuse)
                {
                    if (remote.HitsApplied != 0 || !(Health() >= before)) throw new Exception("the refused cast still hurt an enemy " + log);
                }
                else
                {
                    if (NoGuess ? remote.HitsApplied != 0 : remote.HitsApplied < 1) throw new Exception((NoGuess ? "a hit was reported although the shooter did not guess " : "the host took no reported hit ") + log);
                    if (!(Health() < before)) throw new Exception("the enemies lost no health " + log);
                }
                Mark(folder, "host-observed");
            }
            yield return Wait(() => Has("host-observed"), "host observed");
            if (name == "client1")
            {
                if (Refuse)
                {
                    if (!guessBeforeAck) throw new Exception("(the refuse scenario needs the guess first) " + log);
                    if (remote.RolledBackCount < 1) throw new Exception("the refused guess was not rolled back " + log);
                    if (projectiles.Snapshot().Count != 0) throw new Exception("the refused cast left a projectile on the shooter's machine " + log);
                }
                else if (NoGuess)
                {
                    if (guessBeforeAck || remote.PredictedCount != 0) throw new Exception("the shooter guessed although the hook was off " + log);
                    if (peakReplicas < 1) throw new Exception("the shooter saw no copy of the real projectiles " + log);
                }
                else
                {
                    if (!guessBeforeAck) throw new Exception("the shooter saw no projectile before the host answered " + log);
                    if (peakAny > 3) throw new Exception("the shooter saw more than the three projectiles of the volley (a second copy?) " + log);
                }
            }
            if (name == "client2")
            {
                if (Refuse && peakReplicas != 0) throw new Exception("client2 saw a projectile of a refused cast " + log);
                if (!Refuse && peakReplicas < 1) throw new Exception("client2 saw no copy " + log);
            }
        }

        // Plan 4.4b part 1 on the real wire: the host fires each enemy / summon projectile definition at client1's entity. Every projectile ends in exactly one impact (hit, wall or life end); the host tells it as a Real
        // impact, each client as a Copy impact, and a client that never drew the Starforger contact burst for a Starforger bolt fails the run. (The host fires them itself so the count is exact; the enemies' own AI is not needed.)
        private static IEnumerator EnemyBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, e1.gameObject.scene);
            var scene = e1.gameObject.scene;
            var ids = new[] { "project_n:starforger_bolt", "project_n:starweaver_bolt", "project_n:starreaper_arrow", "project_n:starreaper_echo_arrow" };
            const int each = 3; int launched = ids.Length * each;
            int starforgerBolts = each;
            var seen = new System.Collections.Generic.HashSet<PNStarforgerBoltImpact>(); int peakReplicas = 0, shots = 0;
            int real0 = projectiles.ImpactsReal, copy0 = projectiles.ImpactsCopy;
            if (host)
            {
                yield return new WaitForSecondsRealtime(3f);
                var source = PNCombatSource.Capture(e1.GetComponent<PNStat>()); var layers = PNTargetLayers.Of(PNLayers.Player);
                var body = e1.GetComponentInChildren<Collider>(); var target = body != null ? body.bounds.center : e1.transform.position + Vector3.up; log.Append("aim=" + target + " feet=" + e1.transform.position + " layer=" + e1.gameObject.layer + " collider=" + (body != null) + "; ");
                foreach (var definition in ids)
                    for (int i = 0; i < each; i++)
                    {
                        var launch = new PNProjectileLaunch(EveId.Parse(definition), null, source, layers);
                        var receipt = projectiles.Create(launch, new PNProjectileSpawn(scene, target + new Vector3(2.5f + .8f * i, 0, 0), Vector3.left));
                        if (receipt.Status != PNProjectileStatus.Created) throw new Exception("the host could not make " + definition + " (" + receipt.Status + ")");
                    }
                Mark(folder, "enemy-fired");
            }
            yield return Wait(() => Has("enemy-fired"), "enemy fired");
            double until = Time.realtimeSinceStartupAsDouble + 8;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                peakReplicas = Math.Max(peakReplicas, projectiles.ReplicaCount);
                bool fresh = false; foreach (var burst in UnityEngine.Object.FindObjectsByType<PNStarforgerBoltImpact>()) fresh |= seen.Add(burst);
                if (fresh && Capture && !host && shots < 4)
                {
                    // --pn-capture-burst: a frame of this client's own window just after a burst began, for the user to review the look (the window must be visible, not batchmode).
                    yield return new WaitForSecondsRealtime(.12f); yield return new WaitForEndOfFrame();
                    var texture = ScreenCapture.CaptureScreenshotAsTexture();
                    if (texture != null) { File.WriteAllBytes(Path.Combine(folder, "burst-" + name + "-" + (++shots) + ".png"), texture.EncodeToPNG()); UnityEngine.Object.Destroy(texture); }
                }
                yield return null;
            }
            int real = projectiles.ImpactsReal - real0, copy = projectiles.ImpactsCopy - copy0;
            log.Append(name + ": launched=" + launched + " real=" + real + " copy=" + copy + " peakReplicas=" + peakReplicas + " bursts=" + seen.Count + " kinds(target/wall/expired/cancelled)=" + projectiles.ImpactsOfKind(PNImpactKind.Target) + "/" + projectiles.ImpactsOfKind(PNImpactKind.Wall) + "/" + projectiles.ImpactsOfKind(PNImpactKind.Expired) + "/" + projectiles.ImpactsOfKind(PNImpactKind.Cancelled) + "; ");
            if (host) { if (real < launched) throw new Exception("the host told " + real + " impacts for " + launched + " projectiles (a piercing one tells each hit) " + log); Mark(folder, "enemy-host-done"); }
            yield return Wait(() => Has("enemy-host-done"), "host done");
            if (!host)
            {
                if (peakReplicas < launched / 2) throw new Exception("this client saw too few copies (" + peakReplicas + ") " + log);
                if (copy != launched) throw new Exception("this client told " + copy + " impacts for " + launched + " projectiles " + log);
                if (seen.Count < starforgerBolts) throw new Exception("this client drew " + seen.Count + " Starforger contact bursts for " + starforgerBolts + " bolts " + log);
                if (projectiles.ReplicaCount != 0) throw new Exception("copies are left over (" + projectiles.ReplicaCount + ") " + log);
            }
        }

        // Tally of every combat event this process was told since it started (measurement of the traffic before any scenario begins).
        private static readonly System.Collections.Generic.SortedDictionary<string, int> StartupTally = new System.Collections.Generic.SortedDictionary<string, int>();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void TraceStartup()
        {
            if (!Environment.GetCommandLineArgs().Contains("--pn-object-sync-o6")) return;
            PNCombatEvents.Observed += (e, m) =>
            {
                string layer = "?"; if (EveRegistrySession.IsReady && EveRegistrySession.Context.Entities.TryGet(new EveEntityId(e.TargetId), out var loader) && loader != null) layer = LayerMask.LayerToName(loader.gameObject.layer) + "/" + loader.gameObject.name;
                var k = e.Kind + " target=" + layer + " source=" + (e.SourceId == 0 ? "none" : "yes") + " applied=" + (e.Applied > 0 ? ">0" : "0") + " before=" + e.HealthBefore + " after=" + e.HealthAfter + " key=" + (e.HitKey == null ? "none" : "yes") + " t=" + (int)Time.realtimeSinceStartup;
                StartupTally[k] = (StartupTally.TryGetValue(k, out var n) ? n : 0) + 1;
            };
        }

        private static IEnumerator MeleeBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("the melee fixture needs Eve (--pn-skill-character=project_n:eve)");
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                foreach (var offset in new[] { new Vector3(1.2f, 0, 0), new Vector3(-1.2f, 0, 0) })
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:melee" + offset.x, EntityKey = "", Position = e1.transform.position + offset };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused an enemy");
                }
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNStat>().Any(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady), "enemies exist");
                Mark(folder, "host-enemies");
            }
            yield return Wait(() => Has("host-enemies"), "enemies");
            yield return new WaitForSecondsRealtime(1.5f);
            int real = 0, guess = 0, copy = 0; var keys = new System.Collections.Generic.HashSet<string>();
            eve.ActionImpact += impact => { if (impact.Origin == PNActionImpactOrigin.Real) real++; else if (impact.Origin == PNActionImpactOrigin.Guess) guess++; else copy++; keys.Add(impact.CastKey + ":" + impact.ActionOrdinal + ":" + impact.HitIndex + ":" + impact.TargetId); };
            if (name == "client1")
            {
                yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy, "Eve ready");
                yield return new WaitForSecondsRealtime(1f);
                for (int i = 0; i < (MeleeMany ? 30 : 3); i++)
                {
                    eve.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
                    long sent = remote.LastSentKey;
                    yield return Wait(() => remote.AckedKey >= sent && !eve.IsBusy, "the host answered the slash");
                    yield return new WaitForSecondsRealtime(.6f);
                }
                Mark(folder, "client1-cast");
            }
            yield return Wait(() => Has("client1-cast"), "client1 cast");
            yield return new WaitForSecondsRealtime(3f);
            int dApplied = 0, dRejected = 0, dLate = 0, dRefused = 0; foreach (var input in UnityEngine.Object.FindObjectsByType<PNSkillRemoteInput>()) { dApplied += input.HitsApplied; dRejected += input.HitsRejected; dLate += input.DealtLate; dRefused += input.DealtRefused; }
            log.Append(name + ": real=" + real + " guess=" + guess + " copy=" + copy + " keys=" + keys.Count + (host ? " dealt(applied/rejected/late/refusedAlive)=" + dApplied + "/" + dRejected + "/" + dLate + "/" + dRefused : "") + "; ");
            if (host)
            {
                File.WriteAllText(Path.Combine(folder, "host.real"), keys.Count.ToString());
                if (real < 1 || guess != 0 || copy != 0) throw new Exception("the host must tell Real impacts only " + log);
                Mark(folder, "host-counted");
            }
            yield return Wait(() => Has("host-counted"), "host counted");
            int hostKeys = int.Parse(File.ReadAllText(Path.Combine(folder, "host.real")));
            if (name == "client1" && (guess < 1 || real != 0 || copy != 0)) throw new Exception("the shooter must tell its own Guess impacts only " + log);
            if (name == "client2" && (copy != hostKeys || real != 0 || guess != 0 || copy < 1)) throw new Exception("client2 must tell one Copy for each hit the host told (" + hostKeys + ") " + log);
        }

        // O5 over the real wire (--pn-object-sync-o5, character Eve): client1 dashes (Eve's time field is an area) while the host's Starweaver casts its blasts. Every machine other than the authority must show the area and the blasts as copies,
        // the dasher's own guess must be taken over by the record (one area, not two), a copy deals nothing, and the offset between a copy's detonation and the first Damage event told afterwards is logged (measurement).
        private static IEnumerator O5Body(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("the O5 fixture needs Eve (--pn-skill-character=project_n:eve)");
            var scene = e1.gameObject.scene;
            var areas = PNAreaManager.Resolve(EveRegistrySession.Context, scene); var blasts = PNBlastManager.Resolve(EveRegistrySession.Context, scene);
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = Environment.GetCommandLineArgs().Contains("--pn-object-sync-reaper") ? "project_n:starreaper" : "project_n:starweaver", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:o5weaver", EntityKey = "", Position = e1.transform.position + new Vector3(4f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the Starweaver");
                Mark(folder, "host-enemy");
            }
            yield return Wait(() => Has("host-enemy"), "the Starweaver");
            var damageTimes = new System.Collections.Generic.List<double>(); var detonations = new System.Collections.Generic.List<double>();
            Action<PNCombatEvent, bool> onEvent = (combatEvent, matched) => { if (combatEvent.Kind == PNCombatEventKind.Damage) damageTimes.Add(Time.realtimeSinceStartupAsDouble); };
            PNCombatEvents.Observed += onEvent;
            int peakAreaCopies = 0, peakBlastCopies = 0, peakAreaActive = 0, peakBlastActive = 0, lastDetonated = blasts.ReplicasDetonated;
            try
            {
                if (name == "client1")
                {
                    yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy, "Eve ready");
                    yield return new WaitForSecondsRealtime(1.5f);
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
                    Mark(folder, "client1-dash");
                }
                double until = Time.realtimeSinceStartupAsDouble + 45;
                while (Time.realtimeSinceStartupAsDouble < until)
                {
                    peakAreaCopies = Math.Max(peakAreaCopies, areas.ReplicaCount); peakBlastCopies = Math.Max(peakBlastCopies, blasts.ReplicaCount);
                    peakAreaActive = Math.Max(peakAreaActive, areas.ActiveCount); peakBlastActive = Math.Max(peakBlastActive, blasts.ActiveCount);
                    if (blasts.ReplicasDetonated > lastDetonated) { lastDetonated = blasts.ReplicasDetonated; detonations.Add(Time.realtimeSinceStartupAsDouble); }
                    yield return null;
                }
            }
            finally { PNCombatEvents.Observed -= onEvent; }
            var offsets = new System.Collections.Generic.List<string>();
            foreach (var detonation in detonations) { double hit = damageTimes.FirstOrDefault(x => x >= detonation - .5 && x <= detonation + 3); offsets.Add(hit > 0 ? ((hit - detonation) * 1000).ToString("F0") + "ms" : "none"); }
            log.Append(name + ": areaCopies=" + peakAreaCopies + " blastCopies=" + peakBlastCopies + " areaActive=" + peakAreaActive + " blastActive=" + peakBlastActive + " detonated=" + blasts.ReplicasDetonated + " adoptions=" + areas.Adoptions + " detToDamage=[" + string.Join(",", offsets) + "] objectRecords=" + ((PNNetworkManager)NetworkManager.singleton).ObjectRecordsSent + " objectBytes=" + ((PNNetworkManager)NetworkManager.singleton).ObjectBytesSent + "; ");
            if (host)
            {
                if (peakAreaCopies != 0 || peakBlastCopies != 0) throw new Exception("the authority must build no copies " + log);
                if (peakBlastActive < 1) throw new Exception("the Starweaver cast no blast on the host in 45 s " + log);
                Mark(folder, "host-observed");
            }
            yield return Wait(() => Has("host-observed"), "host observed");
            if (name == "client1" && (areas.Adoptions < 1 || peakAreaCopies != 1)) throw new Exception("the dasher's guess must be taken over by the record: one area copy and one adoption " + log);
            if (name == "client2" && peakAreaCopies < 1) throw new Exception("client2 never saw the dash field " + log);
            if (name != "host" && (peakBlastCopies < 1 || blasts.ReplicasDetonated < 1)) throw new Exception("this client never saw a blast copy detonate " + log);
        }

        // O5 blast guess over the real wire (--pn-object-sync-o5b, character Eve, CLONE-ONLY build where Eve's dash also creates a 1 s blast at its end): client1 dashes, so it draws a guess blast at cast time that the host's record must take over
        // (one blast on client1, no copy on the host), client2 shows a copy, and the offsets between a drawn detonation and the first Damage event told afterwards are logged on both (measurement of "guess starts one trip early").
        private static IEnumerator O5bBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("the O5b fixture needs Eve (--pn-skill-character=project_n:eve)");
            var scene = e1.gameObject.scene; var blasts = PNBlastManager.Resolve(EveRegistrySession.Context, scene);
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                foreach (var offset in new[] { new Vector3(2f, 0, 0), new Vector3(-2f, 0, 0), new Vector3(0, 0, 2f), new Vector3(0, 0, -2f) })
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:o5b" + offset.x + "_" + offset.z, EntityKey = "", Position = e1.transform.position + offset };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused a dummy");
                }
                Mark(folder, "host-enemy");
            }
            yield return Wait(() => Has("host-enemy"), "the dummies");
            var damageTimes = new System.Collections.Generic.List<double>(); var detonations = new System.Collections.Generic.List<double>();
            Action<PNCombatEvent, bool> onEvent = (combatEvent, matched) => { if (combatEvent.Kind == PNCombatEventKind.Damage) damageTimes.Add(Time.realtimeSinceStartupAsDouble); };
            PNCombatEvents.Observed += onEvent;
            int peakCopies = 0, peakActive = 0, peakGuess = 0, lastDetonated = blasts.ReplicasDetonated;
            try
            {
                if (name == "client1")
                {
                    yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy, "Eve ready");
                    yield return new WaitForSecondsRealtime(1.5f);
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
                }
                double until = Time.realtimeSinceStartupAsDouble + 12;
                while (Time.realtimeSinceStartupAsDouble < until)
                {
                    peakCopies = Math.Max(peakCopies, blasts.ReplicaCount); peakActive = Math.Max(peakActive, blasts.ActiveCount); peakGuess = Math.Max(peakGuess, blasts.GuessCount);
                    if (blasts.ReplicasDetonated > lastDetonated) { lastDetonated = blasts.ReplicasDetonated; detonations.Add(Time.realtimeSinceStartupAsDouble); }
                    yield return null;
                }
            }
            finally { PNCombatEvents.Observed -= onEvent; }
            var offsets = new System.Collections.Generic.List<string>();
            foreach (var detonation in detonations) { double hit = damageTimes.FirstOrDefault(x => x >= detonation - .5 && x <= detonation + 3); offsets.Add(hit > 0 ? ((hit - detonation) * 1000).ToString("F0") + "ms" : "none"); }
            log.Append(name + ": copies=" + peakCopies + " active=" + peakActive + " guess=" + peakGuess + " detonated=" + blasts.ReplicasDetonated + " adoptions=" + blasts.Adoptions + " damageEvents=" + damageTimes.Count + " detToDamage=[" + string.Join(",", offsets) + "]; ");
            if (host) { if (peakCopies != 0 || peakGuess != 0) throw new Exception("the authority must build no copies or guesses " + log); Mark(folder, "host-observed"); }
            yield return Wait(() => Has("host-observed"), "host observed");
            if (name == "client1" && (blasts.Adoptions != 1 || peakGuess != 1 || peakActive != 1)) throw new Exception("the dasher's guess blast must be taken over by the record: one blast, one adoption " + log);
            if (name == "client2" && (peakCopies != 1 || blasts.ReplicasDetonated != 1)) throw new Exception("client2 must show exactly one blast copy and see it detonate " + log);
        }

        // IL1b over the real wire (--pn-object-sync-trait, character Eve, CLONE-ONLY build where Eve's dash field is `project_n:tide_field_test`, a time-scale area carrying `project_n:solizeitastronhringur`):
        // client1 dashes, then dashes again 4 s later. The second field ends the first with Replaced on the host. Every machine must end with exactly one field (the first lives 15 s, so only the trait could end it),
        // must have seen the first play an Ending (borrowed > running), the host must never show two running fields, and client1's guesses must both be taken over by the record.
        private static IEnumerator TraitBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("the trait fixture needs Eve (--pn-skill-character=project_n:eve)");
            var areas = PNAreaManager.Resolve(EveRegistrySession.Context, e1.gameObject.scene);
            void Dash()
            {
                eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                eve.RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap));
            }
            int runningAfterSecond = -1, peakRunning = 0, peakBorrowed = 0, endingFrames = 0, peakGuess = 0, adoptionsAtSecond = -1, copiesAtSecond = -1; bool second = false; string lastState = ""; var timeline = new System.Text.StringBuilder();
            if (name == "client1")
            {
                yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy, "Eve ready");
                yield return new WaitForSecondsRealtime(1.5f);
                Dash(); Mark(folder, "client1-dash1");
            }
            yield return Wait(() => Has("client1-dash1"), "the first dash");
            double secondAt = Time.realtimeSinceStartupAsDouble + 4.0, until = Time.realtimeSinceStartupAsDouble + 13.0;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                if (name == "client1" && !second && Time.realtimeSinceStartupAsDouble >= secondAt && !eve.IsBusy) { second = true; adoptionsAtSecond = areas.Adoptions; copiesAtSecond = areas.ReplicaCount; Dash(); Mark(folder, "client1-dash2"); }
                peakGuess = Math.Max(peakGuess, areas.GuessCount);
                if (runningAfterSecond < 0 && Has("client1-dash2") && Time.realtimeSinceStartupAsDouble >= secondAt + 0.9) runningAfterSecond = areas.ActiveCount;
                { var state = areas.ActiveCount + "/" + areas.BorrowedCount + "/g" + areas.GuessCount + "/a" + areas.Adoptions + "/c" + areas.ReplicaCount; if (state != lastState) { lastState = state; timeline.Append((Time.realtimeSinceStartupAsDouble - (secondAt - 4.0)).ToString("F2") + "s " + state + " | "); } }
                int running = areas.ActiveCount, borrowed = areas.BorrowedCount;
                peakRunning = Math.Max(peakRunning, running); peakBorrowed = Math.Max(peakBorrowed, borrowed);
                if (borrowed > running) endingFrames++;
                yield return null;
            }
            int finalRunning = areas.ActiveCount, finalBorrowed = areas.BorrowedCount;
            log.Append(name + ": peakRunning=" + peakRunning + " peakBorrowed=" + peakBorrowed + " endingFrames=" + endingFrames + " finalRunning=" + finalRunning + " finalBorrowed=" + finalBorrowed + " adoptions=" + areas.Adoptions + " (before the second dash " + adoptionsAtSecond + ") copies=" + areas.ReplicaCount + " (before the second dash " + copiesAtSecond + ") peakGuess=" + peakGuess + " timeline(running/borrowed/guess/adopted/copies)=" + timeline + "; ");
            if (!Has("client1-dash2")) throw new Exception("client1 never made the second dash " + log);
            if (peakRunning < 1) throw new Exception("this machine never showed a field " + log);
            if (host && peakRunning > 1) throw new Exception("the authority showed two running fields at once " + log);
            if (peakRunning > 2) throw new Exception("more than two fields ran at once " + log);
            if (endingFrames < 1) throw new Exception("this machine never saw the first field play its Ending " + log);
            if (finalRunning != 1 || finalBorrowed != 1) throw new Exception("this machine must end with exactly one field (running " + finalRunning + ", borrowed " + finalBorrowed + ") " + log);
            // 0.7 s after the second dash the first field has finished its Ending (0.3 s) and no orphan guess may be left drawing next to the record's copy (an orphan lives 1 s): exactly one running field on every machine.
            if (runningAfterSecond != 1) throw new Exception("0.7 s after the second dash this machine must show exactly one field (it shows " + runningAfterSecond + ") " + log);
        }

        // IL2 over the real wire (--pn-object-sync-multistrike, CLONE-ONLY build that registers `project_n:strikes_play_test`, see PNStrikesPlayProbe): the host makes three of these blasts where the players stand (they spawn together, all inside the cylinder, and stand still).
        // Each blast strikes twice while it runs and once in OnEnd (the aftershock): the host must apply 9 claims and refuse none, client1 sends 9 and is told 9 damage events, and every machine counts the same nine strikes.
        // M4 forced motion over the real wire (--pn-object-sync-push). The host finds client1's player (its RemoteOwnerHost body), publishes its id, then decides three pushes on it. Every machine reads the body's position before
        // and after each push (client1 reads its own predicted pose, the others the pose they were sent); a push is right when the body moved by about the displacement on every machine.
        private static IEnumerator PushBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (name != "host") { yield return Wait(() => remote != null && remote.IsBound, "the player's input bound"); yield return new WaitForSecondsRealtime(1f); }
            PNMove subject = null; int relocations = 0;
            if (host)
            {
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNPlayerMove>().Any(x => x.NetworkRole == PNMoveNetworkRole.RemoteOwnerHost && x.NetworkUsable), "client players on the host");
                subject = UnityEngine.Object.FindObjectsByType<PNPlayerMove>().First(x => x.NetworkRole == PNMoveNetworkRole.RemoteOwnerHost && x.NetworkUsable);
                PNForcedMotion.Of(subject).Relocated += p => relocations++;
                Mark(folder, "subject-" + subject.GetComponent<EveEntityIdentity>().Id.Value);
            }
            yield return Wait(() => Directory.GetFiles(folder, "subject-*").Length > 0, "the subject");
            long subjectId = long.Parse(Path.GetFileName(Directory.GetFiles(folder, "subject-*")[0]).Substring("subject-".Length));
            yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNMove>().Any(x => x.GetComponent<EveEntityIdentity>().Id.Value == subjectId && x.NetworkUsable), "the subject body on this machine");
            subject = UnityEngine.Object.FindObjectsByType<PNMove>().First(x => x.GetComponent<EveEntityIdentity>().Id.Value == subjectId);
            if (name != "host") Mark(folder, "push-" + name + "-ready");
            if (host) { yield return Wait(() => Has("push-client1-ready") && Has("push-client2-ready"), "the clients ready"); yield return new WaitForSecondsRealtime(1f); Mark(folder, "push-start"); }
            yield return Wait(() => Has("push-start"), "push start");
            var view = subject.GetComponent<PNForcedMotionView>();
            var expected = new[] { new Vector3(4, 0, 0), new Vector3(3, 0, 0), new Vector3(-2, 0, 2) };
            var seen = new Vector3[3];
            for (int i = 0; i < 3; i++)
            {
                var before = subject.Body.position;
                if (host)
                {
                    var layer = PNForcedMotion.Of(subject);
                    if (i == 0) layer.Issue(new Vector3(4, 0, 0), 1f, 0f);
                    else if (i == 1) layer.Issue(new Vector3(3, 0, 0), 1f, 1.5f);
                    else { layer.Issue(new Vector3(0, 0, 2), 1f, 0f); layer.Issue(new Vector3(-2, 0, 0), 1.2f, 0f); }
                    Mark(folder, "push-" + i + "-sent");
                }
                yield return Wait(() => Has("push-" + i + "-sent"), "push " + i + " sent");
                if (!host) before = subject.Body.position;
                yield return new WaitForSecondsRealtime(3.2f);
                if (host) Mark(folder, "push-" + i + "-done");
                yield return Wait(() => Has("push-" + i + "-done"), "push " + i + " done");
                var after = subject.Body.position; var delta = after - before; delta.y = 0; seen[i] = delta;
                log.Append(name + ": push " + i + " moved " + delta.ToString("F2") + " (wanted " + expected[i] + ") y=" + after.y.ToString("F2") + "; ");
                yield return new WaitForSecondsRealtime(.5f);
            }
            if (host) log.Append("host safety net relocations=" + relocations + "; ");
            if (view != null) log.Append(name + " view{" + view.Diagnostics + "} layer.dropped=" + PNForcedMotion.Of(subject).Dropped + "; ");
            for (int i = 0; i < 3; i++)
                if ((seen[i] - expected[i]).magnitude > 1.0f) throw new Exception(name + ": push " + i + " moved " + seen[i] + " but " + expected[i] + " was decided " + log);
            if (host && relocations != 0) throw new Exception("the host's safety net had to move the body " + relocations + " times: the owner's machine did not run the push " + log);
            bool ownsSubject = !host && subject.GetComponent<EveEntityIdentity>().OwnerId == EveRegistrySession.Context.LocalOwnerId;
            if (ownsSubject && (view == null || view.AppliedCount != 4)) throw new Exception(name + " owns the pushed player and must have started the four commands the host decided " + log);
            if (!host && !ownsSubject && (view == null || view.AppliedCount != 0 || view.ApplyCalls != 0)) throw new Exception(name + " does not own the pushed player and must never receive its forced motion state " + log);
            Mark(folder, "push-" + name + "-ok");
            yield return Wait(() => Has("push-host-ok") && Has("push-client1-ok") && Has("push-client2-ok"), "every machine finished");
        }

        private static IEnumerator MultiStrikeBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var scene = e1.gameObject.scene; var blasts = PNBlastManager.Resolve(EveRegistrySession.Context, scene); var remote = e1.GetComponent<PNSkillRemoteInput>();
            PNStat enemy = null; PNStrikesPlayBlast.ResetCounters();
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:multistrike", EntityKey = "", Position = e1.transform.position + new Vector3(30f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the source enemy");
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNStat>().Any(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady), "the source enemy");
                enemy = UnityEngine.Object.FindObjectsByType<PNStat>().First(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady);
                Mark(folder, "host-enemy");
            }
            yield return Wait(() => Has("host-enemy"), "the source enemy");
            if (name != "host") { yield return Wait(() => remote != null && remote.IsBound, "the player's input bound"); yield return new WaitForSecondsRealtime(1f); if (name == "client1") Mark(folder, "strikes-armed"); }
            yield return Wait(() => Has("strikes-armed"), "the clients armed");
            int damageOnPlayer = 0; long playerId = e1.GetComponent<EveEntityIdentity>().Id.Value;
            Action<PNCombatEvent, bool> onEvent = (combatEvent, matched) => { if (combatEvent.Kind == PNCombatEventKind.Damage && combatEvent.TargetId == playerId) damageOnPlayer++; };
            PNCombatEvents.Observed += onEvent;
            try
            {
                double start = Time.realtimeSinceStartupAsDouble; int made = 0;
                while (Time.realtimeSinceStartupAsDouble < start + 14)
                {
                    if (host && made < 3 && Time.realtimeSinceStartupAsDouble >= start + 1 + made * 3.5)
                    {
                        var source = PNCombatSource.Capture(enemy);
                        var receipt = blasts.Create(new PNBlastCreateRequest(PNStrikesPlayBlast.Id, new Newtonsoft.Json.Linq.JObject(), source, scene, e1.transform.position, enemy, PNBlastDependency.Independent));
                        if (receipt.Status != PNBlastStatus.Created) throw new Exception("the host's blast was " + receipt.Status);
                        made++;
                    }
                    yield return null;
                }
            }
            finally { PNCombatEvents.Observed -= onEvent; }
            var book = blasts.ClaimBook;
            string claims = " claims(accepted/refused/sent)=" + book.Accepted + "/" + book.Refused + "/" + book.Sent + " refusals{" + string.Join(",", book.Refusals.Select(x => x.Key + "x" + x.Value)) + "}";
            log.Append(name + ": starts=" + PNStrikesPlayBlast.Starts + " strikes=" + PNStrikesPlayBlast.Strikes + " ends=" + PNStrikesPlayBlast.Ends + " endingSteps=" + PNStrikesPlayBlast.EndingSteps + " damageOnPlayer=" + damageOnPlayer + claims + " borrowed=" + blasts.BorrowedCount + " timing(strike@age,copy/real,realtime)=" + PNStrikesPlayBlast.Timing + "; ");
            if (PNStrikesPlayBlast.Starts != 3) throw new Exception("this machine must have run three blasts " + log);
            if (PNStrikesPlayBlast.Strikes != 9) throw new Exception("this machine must have counted nine strikes (3 blasts x 2 + 1 aftershock) " + log);
            if (PNStrikesPlayBlast.Ends != 3) throw new Exception("this machine must have told three ends " + log);
            if (blasts.BorrowedCount != 0) throw new Exception("blasts leaked " + log);
            if (host && (book.Accepted != 18 || book.Refused != 0)) throw new Exception("the host must apply nine claims for each of its two clients (all players stand in the cylinder) and refuse none " + log);
            if (!host && (book.Sent != 9 || damageOnPlayer != 9)) throw new Exception("this client must send nine claims for its own player and be told nine damage events " + log);
        }

        // O6 load (--pn-object-sync-load): the host keeps 100 long-lived homing projectiles flying toward enemies far away (so they curve and the audit has something to correct) and the run reports what the object channel cost:
        // bytes, records and packets per second on the host, the audit's copy error and corrections, overflows, and how many copies each client held at its peak. (Measurement; the checks are only "nothing was lost": no overflow, the clients saw nearly all.)
        // What the datagram fault transport (--pn-sim-kcp) dropped on this machine, so a loss run can show the loss was real.
        private static string FaultText() { var fault = UnityEngine.Object.FindFirstObjectByType<ProjectN.Composition.PNKcpFaultTransport>(); return fault == null ? " fault=off" : " dropped=" + fault.DroppedDatagrams + "/" + fault.AttemptedDatagrams + " datagrams"; }
        // Step 1 of the V4 tolerance work: on the host, every damage event a player whose OWN machine decides his hits took must be one claim the host applied for him (PNSkillRemoteInput.ClaimsApplied), and the other way round.
        // A difference means the host swept (or hurt) a player it had handed to his machine. Returns the per-player rows for the log; throws on a mismatch or when no decided player was hurt at all.
        // The claims each player's machine got applied, read the moment the damage observer is detached (a claim that lands later has no event counted, so reading late would show a false gap).
        private static System.Collections.Generic.List<(long id, int claims, bool decided)> SnapshotClaims()
        {
            var list = new System.Collections.Generic.List<(long, int, bool)>(); var book = PNHurtClaimBooks.Find(EveRegistrySession.Context); var policy = book?.Policy;      // a claim that waited for its ticket counts too (a copy's blast may go off a frame before the real one)
            foreach (var input in UnityEngine.Object.FindObjectsByType<PNSkillRemoteInput>())
            {
                var stat = input.GetComponent<PNStat>(); var identity = input.GetComponent<EveEntityIdentity>(); if (stat == null || identity == null) continue;
                list.Add((identity.Id.Value, input.ClaimsApplied + (book != null && book.HeldApplied.TryGetValue(identity.Id.Value, out var waited) ? waited : 0), policy != null && policy.ClaimsDecide(stat)));
            }
            return list;
        }
        private static string ReconcileClaims(System.Collections.Generic.Dictionary<long, int> damage, System.Collections.Generic.List<(long id, int claims, bool decided)> claims, System.Text.StringBuilder log)
        {
            var rows = new System.Text.StringBuilder(); int decidedHurt = 0;
            foreach (var (id, applied, decided) in claims)
            {
                damage.TryGetValue(id, out int hurt);
                rows.Append(" p" + id + (decided ? "*" : "") + "(damage/claims)=" + hurt + "/" + applied);
                if (!decided) continue;
                if (hurt > 0) decidedHurt++;
                if (hurt != applied) throw new Exception("the host hurt player " + id + " " + hurt + " times but applied " + applied + " of his claims (a decided player was swept by the host, or a claim hurt twice)" + rows + " " + log);
            }
            if (decidedHurt < 1) throw new Exception("no player whose own machine decides was hurt, so the reconciliation proves nothing" + rows + " " + log);
            return " reconcile{" + rows.ToString().Trim() + "}";
        }

        private static IEnumerator LoadBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; const int total = 100;
            var scene = e1.gameObject.scene; var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, scene);
            var manager = (PNNetworkManager)NetworkManager.singleton;
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                for (int i = 0; i < 4; i++)
                {
                    float angle = i * Mathf.PI * .5f; var offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * 12f;
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:load" + i, EntityKey = "", Position = e1.transform.position + offset };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused an enemy");
                }
                Mark(folder, "host-enemy");
            }
            yield return Wait(() => Has("host-enemy"), "the far enemies");
            yield return new WaitForSecondsRealtime(3f);
            int peakReplicas = 0, peakAny = 0; var handles = new System.Collections.Generic.List<PNProjectileHandle>(); var spawnAt = new System.Collections.Generic.List<Vector3>();
            long bytes0 = manager.ObjectBytesSent; int records0 = manager.ObjectRecordsSent, packets0 = manager.ObjectPacketsSent, overflows0 = manager.ObjectOverflows;
            int checks0 = projectiles.AuditChecks, corrections0 = projectiles.AuditCorrections; double window = 0;
            if (host)
            {
                var source = PNCombatSource.Capture(e1.GetComponent<PNStat>()); var layers = PNTargetLayers.Of(PNLayers.Enemy); var id = EveId.Parse("base:eve_skill_homing");
                double started = Time.realtimeSinceStartupAsDouble;
                for (int burst = 0; burst < 10; burst++)
                {
                    for (int i = 0; i < total / 10; i++)
                    {
                        float angle = (burst * 10 + i) * 2.399963f; var direction = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                        var launch = new PNProjectileLaunch(id, new Newtonsoft.Json.Linq.JObject(), source, layers, null, null, .02d, 1d, 30d);
                        var receipt = projectiles.Create(launch, new PNProjectileSpawn(scene, e1.transform.position + direction * 1.5f + Vector3.up * .5f, direction));
                        if (receipt.Status != PNProjectileStatus.Created) throw new Exception("the host could not make projectile " + (burst * 10 + i) + " (" + receipt.Status + ")");
                        handles.Add(receipt.Handle); spawnAt.Add(e1.transform.position + direction * 1.5f + Vector3.up * .5f);
                    }
                    yield return new WaitForSecondsRealtime(.5f);
                }
                Mark(folder, "load-made");
            }
            yield return Wait(() => Has("load-made"), "the load made", 90);
            double until = Time.realtimeSinceStartupAsDouble + 12; double begin = Time.realtimeSinceStartupAsDouble;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                peakReplicas = Math.Max(peakReplicas, projectiles.ReplicaCount); peakAny = Math.Max(peakAny, projectiles.Snapshot().Count);
                yield return null;
            }
            window = Time.realtimeSinceStartupAsDouble - begin;
            int alive = host ? handles.Count(x => x.IsAlive) : projectiles.Snapshot().Count;
            float travelled = 0; int moving = 0;
            if (host) for (int i = 0; i < handles.Count; i++) { var shot = projectiles.Get(handles[i]); if (shot != null && shot.IsRunning) { float d = (shot.Position - spawnAt[i]).magnitude; travelled += d; if (d > .5f) moving++; } }
            if (host)
            {
                double span = 5d + window; // the launch took 5 s, then the 12 s window
                log.Append("host: made=" + handles.Count + " aliveAfterWindow=" + alive + " moving=" + moving + " meanTravel=" + (alive > 0 ? (travelled / alive).ToString("F1") : "-") + " objectBytes=" + (manager.ObjectBytesSent - bytes0) + " (" + ((manager.ObjectBytesSent - bytes0) / span).ToString("F0") + " B/s) records=" + (manager.ObjectRecordsSent - records0) + " packets=" + (manager.ObjectPacketsSent - packets0)
                    + " overflows=" + (manager.ObjectOverflows - overflows0) + " audits=" + (projectiles.AuditChecks - checks0) + " corrections=" + (projectiles.AuditCorrections - corrections0) + " meanError=" + (projectiles.AuditChecks > checks0 ? (projectiles.AuditErrorSum / projectiles.AuditChecks).ToString("F3") : "-") + " maxError=" + projectiles.AuditMaxError.ToString("F2") + FaultText() + "; ");
                File.WriteAllText(Path.Combine(folder, "host.alive"), peakAny.ToString());
                Mark(folder, "host-observed");
            }
            yield return Wait(() => Has("host-observed"), "host observed");
            if (!host) log.Append(name + ": peakCopies=" + peakReplicas + " aliveAfterWindow=" + alive + " baselinesApplied=" + manager.ObjectBaselinesApplied + FaultText() + "; ");
            if (host && handles.Count != total) throw new Exception("the host made fewer than " + total + " " + log);
            if (host && manager.ObjectOverflows - overflows0 != 0) throw new Exception("the object queue overflowed under the load " + log);
            if (!host) { int hostPeak = int.Parse(File.ReadAllText(Path.Combine(folder, "host.alive"))); if (peakReplicas < hostPeak * .9) throw new Exception("this client saw only " + peakReplicas + " of the host's " + hostPeak + " projectiles " + log); }
        }

        // O6 hits (--pn-object-sync-hits, character Eve): client1 casts Eve's Skill again and again beside two enemies for 30 s. The host counts the hits it applied and the hits it refused, client1 counts how many early phases
        // the host matched or cancelled; the log shows the refused rate. (Measurement; the checks are only "every early hit was matched or cancelled" and "the host applied some".)
        private static IEnumerator HitsBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var eve = e1.GetComponent<EveCharacterSkill>(); var remote = e1.GetComponent<PNSkillRemoteInput>();
            if (eve == null) throw new Exception("the hits fixture needs Eve (--pn-skill-character=project_n:eve)");
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                foreach (var offset in new[] { new Vector3(3f, 0, 0), new Vector3(-3f, 0, 2f) })
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:hits" + offset.x, EntityKey = "", Position = e1.transform.position + offset };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused an enemy");
                }
                Mark(folder, "host-enemies");
            }
            yield return Wait(() => Has("host-enemies"), "enemies");
            yield return new WaitForSecondsRealtime(1.5f);
            int early = 0, confirmed = 0, matched = 0, cancelled = 0;
            foreach (var stat in UnityEngine.Object.FindObjectsByType<PNStat>())
                if (stat.gameObject.layer == PNLayers.Enemy && stat.IsReady)
                    PNHurtSignal.For(stat).Hurt += info => { if (info.Phase == PNHurtPhase.Early) early++; else if (info.Phase == PNHurtPhase.Cancelled) cancelled++; else { confirmed++; if (info.MatchedEarly) matched++; } };
            int casts = 0;
            if (name == "client1") yield return Wait(() => remote != null && remote.IsBound && !eve.IsBusy, "Eve ready");
            double until = Time.realtimeSinceStartupAsDouble + 30;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                if (name == "client1" && !eve.IsBusy && eve.SkillRecovery.Current >= 1)
                {
                    eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                    eve.RequestSlot(PNSkillSlots.Skill, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); casts++;
                }
                yield return null;
            }
            yield return new WaitForSecondsRealtime((float)PNCombatEvents.EarlyHoldSeconds + .5f);
            int applied = remote.HitsApplied, rejected = remote.HitsRejected; var manager = (PNNetworkManager)NetworkManager.singleton;
            log.Append(name + ": casts=" + casts + " early=" + early + " matched=" + matched + " cancelled=" + cancelled + " confirmed=" + confirmed + " hitsApplied=" + applied + " hitsRejected=" + rejected + " refusedRate=" + (applied + rejected > 0 ? (100d * rejected / (applied + rejected)).ToString("F1") + "%" : "-") + " refusals=" + string.Join(";", remote.Refusals.Select(x => x.Reason).GroupBy(x => x).Select(g => g.Key + "x" + g.Count())) + (host ? " combatBytes=" + manager.CombatBytesSent + " combatEvents=" + manager.CombatEventsSent + " dropped=" + manager.CombatDropped : "") + FaultText() + "; ");
            if (PNCombatEvents.PendingEarly != 0) throw new Exception("an early hit is still waiting after its hold " + log);
            if (early != matched + cancelled) throw new Exception("an early hit was neither matched nor cancelled " + log);
            if (host) { if (applied < 1) throw new Exception("the host applied no reported hit in 30 s " + log); Mark(folder, "host-observed"); }
            yield return Wait(() => Has("host-observed"), "host observed");
        }

        // O6 dodge (--pn-object-sync-dodge): the host (the enemy AI's stand-in) fires enemy bolts at client1's player, which keeps walking a square. The host decides every hit from its own view of the player (plan 4.4b part 2, way A);
        // client1 notes per shot whether the copy it sees ever overlapped its own player's body. The log gives the shots the host hit although client1 saw a dodge (the number the plan wants) and the reverse. (Measurement; the checks are
        // only "the host fired every shot, was told and counted each one, and client1 moved".)
        private static IEnumerator DodgeBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; const int shots = 20; const string definition = "project_n:starweaver_bolt";
            var scene = e1.gameObject.scene; var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, scene);
            long playerId = e1.GetComponent<EveEntityIdentity>().Id.Value;
            var body = e1.GetComponentInChildren<Collider>(); if (body == null) throw new Exception("the player has no collider");
            int current = -1; var hostHit = new bool[shots]; var toldHit = new bool[shots]; var sawOverlap = new bool[shots]; var closest = new float[shots]; for (int i = 0; i < shots; i++) closest[i] = float.MaxValue;
            var damageBy = new System.Collections.Generic.Dictionary<long, int>();
            var kinds = new System.Collections.Generic.SortedDictionary<string, int>(); int target0 = projectiles.ImpactsOfKind(PNImpactKind.Target), wall0 = projectiles.ImpactsOfKind(PNImpactKind.Wall), expired0 = projectiles.ImpactsOfKind(PNImpactKind.Expired);
            // Which shots ended on somebody here, and for which shots this machine sent a claim: a shot takes one hit, so a claim for one that already hit somebody else is rightly refused, any other refusal is a lost hit (SS3).
            var spent = new bool[shots]; var claimedShot = new bool[shots]; int targetsSeen = target0; long claimsSeen = projectiles.ClaimsSent;
            Action<PNCombatEvent, bool> onEvent = (combatEvent, matched) => { if (combatEvent.Kind == PNCombatEventKind.Damage || combatEvent.Kind == PNCombatEventKind.Blocked) damageBy[combatEvent.TargetId] = (damageBy.TryGetValue(combatEvent.TargetId, out var dn) ? dn : 0) + 1; { string layer = "?"; if (EveRegistrySession.Context.Entities.TryGet(new EveEntityId(combatEvent.TargetId), out var loader) && loader != null) layer = LayerMask.LayerToName(loader.gameObject.layer); var k = (combatEvent.TargetId == playerId ? "self/" : "other/") + layer + "/" + combatEvent.Kind + (combatEvent.Applied > 0 ? ">0" : "=0"); kinds[k] = (kinds.TryGetValue(k, out var n) ? n : 0) + 1; } if (combatEvent.Kind == PNCombatEventKind.Damage && combatEvent.TargetId == playerId && current >= 0) { if (host) hostHit[current] = true; toldHit[current] = true; } };
            PNCombatEvents.Observed += onEvent;
            UnityEngine.InputSystem.Keyboard keyboard = null; Vector3 start = e1.transform.position, low = start, high = start;
            PNStat shooter = null;
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:dodgeshooter", EntityKey = "", Position = e1.transform.position + new Vector3(30f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the shooter");
                yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNStat>().Any(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady), "the shooter exists");
                shooter = UnityEngine.Object.FindObjectsByType<PNStat>().First(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady);
            }
            try
            {
                yield return new WaitForSecondsRealtime(3f);
                if (name == "client1") keyboard = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
                var keys = new[] { UnityEngine.InputSystem.Key.D, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.W, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.A, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.S, UnityEngine.InputSystem.Key.None };
                double nextShot = Time.realtimeSinceStartupAsDouble + .5, nextKey = 0; int keyIndex = 0, fired = 0;
                double until = nextShot + shots * 1.5 + 3;
                while (Time.realtimeSinceStartupAsDouble < until)
                {
                    double now = Time.realtimeSinceStartupAsDouble;
                    var position = e1.transform.position; low = Vector3.Min(low, position); high = Vector3.Max(high, position);
                    if (name == "client1" && now >= nextKey) { UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState(keys[keyIndex++ % keys.Length])); nextKey = now + .45; }
                    if (host && fired < shots && now >= nextShot)
                    {
                        current = fired; var source = PNCombatSource.Capture(shooter); var target = body.bounds.center;
                        var launch = new PNProjectileLaunch(EveId.Parse(definition), null, source, PNTargetLayers.Of(PNLayers.Player), source.Snapshot.PrepareDamage(1d, false, null, EveId.Parse("base:magic")));
                        if (DodgeBlast)
                        {
                            var blasts = PNBlastManager.Resolve(EveRegistrySession.Context, scene);
                            var input = Newtonsoft.Json.Linq.JObject.Parse("{'delay':0.4,'tail':0.4,'radius':2.0,'height':2.0,'value':{'amount':1},'canCrit':false,'tags':['base:magic']}");
                            var made = blasts.Create(new PNBlastCreateRequest(PNBlastGameplayContent.Cylinder, input, source, scene, new Vector3(target.x, target.y - 0.5f, target.z), shooter, PNBlastDependency.Independent));
                            if (made.Status != PNBlastStatus.Created) throw new Exception("the host could not drop blast " + fired + " (" + made.Status + ")");
                        }
                        else
                        {
                        var receipt = projectiles.Create(launch, new PNProjectileSpawn(scene, target + new Vector3(3.5f, 0, 0), Vector3.left));
                        if (receipt.Status != PNProjectileStatus.Created) throw new Exception("the host could not fire shot " + fired + " (" + receipt.Status + ")");
                        }
                        Mark(folder, "shot-" + fired); fired++; nextShot += 1.5;
                    }
                    if (host && current >= 0) foreach (var snapshot in projectiles.Snapshot()) if (snapshot.IsRunning && snapshot.DefinitionId.ToString() == definition) closest[current] = Math.Min(closest[current], (snapshot.Position - body.bounds.center).magnitude);
                    if (!host)
                    {
                        for (int i = shots - 1; i >= 0; i--) if (Has("shot-" + i)) { current = i; break; }
                        if (current >= 0) foreach (var snapshot in projectiles.Snapshot()) if (snapshot.IsRunning && snapshot.DefinitionId.ToString() == definition) closest[current] = Math.Min(closest[current], (snapshot.Position - body.bounds.center).magnitude);
                        if (current >= 0)
                        {
                            var box = body.bounds; foreach (var snapshot in projectiles.Snapshot()) if (snapshot.IsRunning && snapshot.DefinitionId.ToString() == definition && new Bounds(snapshot.Position, snapshot.HalfExtents * 2f).Intersects(box)) sawOverlap[current] = true;
                        }
                    }
                    int targetsNow = projectiles.ImpactsOfKind(PNImpactKind.Target); long claimsNow = projectiles.ClaimsSent;
                    if (current >= 0) { if (targetsNow > targetsSeen) spent[current] = true; if (claimsNow > claimsSeen) claimedShot[current] = true; }
                    targetsSeen = targetsNow; claimsSeen = claimsNow;
                    yield return null;
                }
                if (keyboard != null) UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState());
            }
            finally { PNCombatEvents.Observed -= onEvent; if (keyboard != null) UnityEngine.InputSystem.InputSystem.RemoveDevice(keyboard); }
            var claimsAtEnd = SnapshotClaims();
            string Bits(bool[] values) => new string(values.Select(x => x ? '1' : '0').ToArray());
            if (!host) { File.WriteAllText(Path.Combine(folder, name + ".claimed"), Bits(claimedShot)); Mark(folder, name + "-claimed"); }
            if (host) { File.WriteAllText(Path.Combine(folder, "host.dodge"), Bits(hostHit)); Mark(folder, "host-observed"); }
            yield return Wait(() => Has("host-observed"), "host observed");
            var hostBits = File.ReadAllText(Path.Combine(folder, "host.dodge")).Select(x => x == '1').ToArray();
            int hits = hostBits.Count(x => x), told = toldHit.Count(x => x);
            string claims = " claims(accepted/refused/sent)=" + projectiles.ClaimsAccepted + "/" + projectiles.ClaimsRefused + "/" + projectiles.ClaimsSent + " refusals{" + string.Join(",", projectiles.ClaimRefusals.Select(x => x.Key + "x" + x.Value)) + "}";
            string spread = claims + " impacts(target/wall/expired)=" + (projectiles.ImpactsOfKind(PNImpactKind.Target) - target0) + "/" + (projectiles.ImpactsOfKind(PNImpactKind.Wall) - wall0) + "/" + (projectiles.ImpactsOfKind(PNImpactKind.Expired) - expired0) + " eventsOnPlayer={" + string.Join(",", kinds.Select(x => x.Key + "x" + x.Value)) + "} walked=" + (high - low).ToString("F1") + " closest=" + string.Join(",", closest.Select(x => x == float.MaxValue ? "-" : x.ToString("F1")));
            if (name == "client1")
            {
                int saw = sawOverlap.Count(x => x); int dodgedButHit = 0, sawButMissed = 0; for (int i = 0; i < shots; i++) { if (hostBits[i] && !sawOverlap[i]) dodgedButHit++; if (!hostBits[i] && sawOverlap[i]) sawButMissed++; }
                log.Append("client1: shots=" + shots + " hostHit=" + hits + " toldHit=" + told + " sawOverlap=" + saw + " hitButSawDodge=" + dodgedButHit + " (" + (hits > 0 ? (100d * dodgedButHit / hits).ToString("F0") : "-") + "% of the host's hits) sawHitButHostMissed=" + sawButMissed + " hostBits=" + string.Concat(hostBits.Select(x => x ? '1' : '0')) + " sawBits=" + Bits(sawOverlap) + spread + FaultText() + "; ");
            }
            else log.Append(name + ": hostHit=" + hits + " toldHit=" + told + spread + "; ");
            if (host && !Has("shot-" + (shots - 1))) throw new Exception("the host did not fire every shot " + log);
            if (name == "client1" && (high - low).magnitude < .5f) throw new Exception("client1 did not move " + log);
            if (!host && told != hits) throw new Exception("this machine was told " + told + " hits but the host applied " + hits + " " + log);
            if (host && !DodgeBlast)
            {
                yield return Wait(() => Has("client1-claimed") && Has("client2-claimed"), "the guests' claims are listed");
                int onSpent = 0, onEnded = 0; string text = "";
                foreach (var guest in new[] { "client1", "client2" })
                {
                    var bits = File.ReadAllText(Path.Combine(folder, guest + ".claimed")); text += " " + guest + "=" + bits;
                    for (int i = 0; i < shots && i < bits.Length; i++) if (bits[i] == '1') { if (spent[i]) onSpent++; else onEnded++; }
                }
                int gone = projectiles.ClaimRefusals.TryGetValue("gone", out var refusedGone) ? refusedGone : 0;
                log.Append("shots that hit somebody=" + Bits(spent) + " claimed:" + text + " (claims for a shot that hit somebody=" + onSpent + ", for one that hit nobody here=" + onEnded + ", accepted=" + projectiles.ClaimsAccepted + ", refused gone=" + gone + "); ");
                // Every shot has one hit: of the claims for the shots that hit somebody only the ones that made the hit are accepted; a claim for a shot that ended on its own must be accepted.
                if (projectiles.ClaimsAccepted < onEnded || gone > onSpent) throw new Exception("a claim for a shot that hit nobody was refused " + log);
                log.Append(ReconcileClaims(damageBy, claimsAtEnd, log) + "; ");
            }
            if (host) log.Append(PNReportOvershoot.Summary() + "; ");
        }


        // G9 review (--pn-object-sync-grace): what the host does with a cast that is RUNNING when its player's machine goes quiet. client1 starts an Ultimate (I) next to a dummy, then 0.6 s after its own guess of the cast began, then reports the app paused
        // (`NotifyApplicationPause(true)`, which the host answers with `Interrupt(peer)`: the input gate closes and the grace window opens). The host watches client1's entity: when the cast started, when the gate closed,
        // when the cast ended. Measurement: the log says whether the cast ended with the interruption (plan N12: "cancel the cast when grace starts") or ran on. G9a: the check requires the cast to end with the gate (within 0.25 s).
        private static IEnumerator GraceBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; var manager = (PNNetworkManager)NetworkManager.singleton;
            var skill = e1.GetComponent<PNSkill>(); var loader = e1.GetComponent<EveEntityLoader>();
            if (!host) Mark(folder, name + "-grace-ready");
            if (host)
            {
                yield return Wait(() => Has("client1-grace-ready") && Has("client2-grace-ready"), "the clients are ready");
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy_lorica", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:grace", EntityKey = "", Position = e1.transform.position + new Vector3(3f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the dummy");
                // The Ultimate starts only with its recovery full: the host (the authority of client1's entity) fills it.
                (skill as EveCharacterSkill)?.UltimateRecovery.ResetToFull();
                Mark(folder, "grace-go");
            }
            yield return Wait(() => Has("grace-go"), "the dummy is spawned");
            yield return new WaitForSecondsRealtime(3f);
            // The press is guessed here only when this machine's own copy of the Ultimate recovery is full (the host filled it; the value travels to the owner).
            var eveSkill = skill as EveCharacterSkill;
            if (name == "client1" && eveSkill != null) yield return Wait(() => eveSkill.UltimateRecovery.Current >= 1 && !eveSkill.IsBusy, "the Ultimate is charged on client1");
            UnityEngine.InputSystem.Keyboard keyboard = null;
            double started = -1, gateAt = -1, endedAt = -1; string phase = "";
            try
            {
                double t0 = Time.realtimeSinceStartupAsDouble, guessAt = -1; bool pressed = false, paused = false, resumed = false, down = false; double nextTap = 0; int taps = 0;
                if (name == "client1") keyboard = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
                while (Time.realtimeSinceStartupAsDouble - t0 < 14)
                {
                    double now = Time.realtimeSinceStartupAsDouble - t0;
                    if (name == "client1")
                    {
                        // The Ultimate tap goes straight to the skill (as PNSkillPlayChecks does): a synthetic key press is sometimes lost, and this check is about what the host does with a running cast.
                        if (!pressed && now > .2 && eveSkill != null) { var slot = PNSkillSlots.Ultimate; eveSkill.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)); eveSkill.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap)); eveSkill.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); pressed = true; taps++; }
                        // Pause as soon as this machine's own guess of the cast is running (so the host's copy has it too) or after 0.8 s at the latest.
                        if (pressed && guessAt < 0 && skill.CurrentInvocation != null) guessAt = now;
                        if (pressed && !paused && (guessAt >= 0 && now > guessAt + .6 || now > 4.0)) { manager.NotifyApplicationPause(true); paused = true; phase = "paused@" + now.ToString("F2") + (skill is EveCharacterSkill dx ? " [ult=" + dx.UltimateRecovery.Current.ToString("F2") + " busy=" + dx.IsBusy + " dash=" + dx.IsDashing + " voluntary=" + dx.Controls.IsAllowed(PNControlIds.VoluntaryMotion) + " decision=" + dx.LastControlDecision + " taps=" + taps + "]" : ""); }
                        if (paused && !resumed && now > 8) { manager.NotifyApplicationPause(false); resumed = true; }
                    }
                    if (host)
                    {
                        bool running = skill.CurrentInvocation != null; bool blocked = e1.GetComponent<PNNetworkInputGate>()?.Blocked == true;
                        if (running && started < 0) started = now;
                        if (blocked && gateAt < 0) gateAt = now;
                        if (started >= 0 && !running && endedAt < 0) endedAt = now;
                    }
                    yield return null;
                }
            }
            finally { if (keyboard != null) UnityEngine.InputSystem.InputSystem.RemoveDevice(keyboard); if (name == "client1") manager.NotifyApplicationPause(false); }
            if (host)
            {
                string text = "started=" + started.ToString("F2") + " gate=" + gateAt.ToString("F2") + " ended=" + endedAt.ToString("F2") + " gateToEnd=" + (endedAt >= 0 && gateAt >= 0 ? (endedAt - gateAt).ToString("F2") : "-") + " cancelAtGrace=" + (started >= 0 && gateAt >= 0 && endedAt >= 0 && endedAt - gateAt < .25 ? "yes" : "no");
                File.WriteAllText(Path.Combine(folder, "host.grace"), text); Mark(folder, "host-grace-done");
            }
            yield return Wait(() => Has("host-grace-done"), "host finished");
            log.Append(name + ": " + phase + " " + File.ReadAllText(Path.Combine(folder, "host.grace")) + "; ");
            if (host && started < 0) throw new Exception("the host never saw client1's cast start (the Ultimate did not run) " + log);
            // G9a: the host ends the running cast when the grace window opens (the gate closes), not seconds later.
            if (host && !(gateAt >= 0 && endedAt >= 0 && endedAt - gateAt < .25)) throw new Exception("the cast was not cancelled when grace began (gate " + gateAt.ToString("F2") + ", ended " + endedAt.ToString("F2") + ") " + log);
        }

        // G9c, binding change (--pn-object-sync-binding): client1 starts an Ultimate; 0.4 s after the host sees it run, the host overrides client1's Ultimate slot with another profile and the transition CancelCurrent
        // (what a Buff that rebinds a slot does). The running cast must end with the change (not seconds later), and the entity must cast again after the override is released.
        private static IEnumerator BindingBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; var skill = e1.GetComponent<PNSkill>(); var eve = skill as EveCharacterSkill;
            if (!host) Mark(folder, name + "-bind-ready");
            if (host) { yield return Wait(() => Has("client1-bind-ready") && Has("client2-bind-ready"), "the clients are ready"); eve?.UltimateRecovery.ResetToFull(); Mark(folder, "bind-go"); }
            yield return Wait(() => Has("bind-go"), "go");
            yield return new WaitForSecondsRealtime(3f);
            if (name == "client1" && eve != null) yield return Wait(() => eve.UltimateRecovery.Current >= 1 && !eve.IsBusy, "the Ultimate is charged on client1");
            double started = -1, changedAt = -1, endedAt = -1, nextOkAt = -1; PNSkillBindingLease lease = null; bool tapped = false, tappedAttack = false;
            double t0 = Time.realtimeSinceStartupAsDouble;
            void Tap(EveId slot) { eve.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)); eve.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap)); eve.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); }
            double releasedAt = -1; PNSkillBindingReceipt receipt = null; string receiptAt = "";
            try
            {
                while (Time.realtimeSinceStartupAsDouble - t0 < 14)
                {
                    double now = Time.realtimeSinceStartupAsDouble - t0;
                    if (name == "client1" && eve != null)
                    {
                        if (!tapped && now > .2) { Tap(PNSkillSlots.Ultimate); tapped = true; }
                        if (!tappedAttack && Has("bind-released")) { Tap(PNSkillSlots.Attack); tappedAttack = true; }
                    }
                    if (host)
                    {
                        bool running = skill.CurrentInvocation != null;
                        if (running && started < 0) started = now;
                        if (started >= 0 && changedAt < 0 && now > started + .4)
                        {
                            var request = new PNSkillOverrideRequest(new[] { new System.Collections.Generic.KeyValuePair<EveId, EveId>(PNSkillSlots.Ultimate, PNGameSkillBindings.EveProfile(PNSkillSlots.Dash)) }, 0, PNSkillTransition.CancelCurrent, PNSkillTransition.FinishCurrent);
                            receipt = skill.Bindings.AcquireOverride("g9c", request); lease = receipt.Lease; changedAt = now;
                        }
                        if (receipt != null && receiptAt == "" && now > changedAt + .3) receiptAt = receipt.Status + (receipt.Error != null ? ":" + receipt.Error.Message : "") + " active=" + lease?.IsActive;
                        if (changedAt >= 0 && endedAt < 0 && !running) endedAt = now;
                        if (endedAt >= 0 && releasedAt < 0 && now > endedAt + .5) { lease?.Dispose(); lease = null; releasedAt = now; Mark(folder, "bind-released"); }
                        if (releasedAt >= 0 && nextOkAt < 0 && skill.CurrentInvocation != null) nextOkAt = now;
                        if (nextOkAt >= 0 && now > nextOkAt + .5) break;
                    }
                    if (!host && Has("host-bind-done")) break;
                    yield return null;
                }
            }
            finally { try { lease?.Dispose(); } catch (Exception) { } }
            if (host)
            {
                string text = "started=" + started.ToString("F2") + " changed=" + changedAt.ToString("F2") + " ended=" + endedAt.ToString("F2") + " changeToEnd=" + (endedAt >= 0 && changedAt >= 0 ? (endedAt - changedAt).ToString("F2") : "-") + " castAgain=" + (nextOkAt >= 0 ? "yes" : "no") + " receipt=" + receiptAt;
                File.WriteAllText(Path.Combine(folder, "host.bind"), text); Mark(folder, "host-bind-done");
            }
            yield return Wait(() => Has("host-bind-done"), "host finished");
            log.Append(name + ": " + File.ReadAllText(Path.Combine(folder, "host.bind")) + "; ");
            if (host && started < 0) throw new Exception("the host never saw client1's cast start " + log);
            if (host && !(changedAt >= 0 && endedAt >= 0 && endedAt - changedAt < .25)) throw new Exception("the cast did not end with the binding change (changed " + changedAt.ToString("F2") + ", ended " + endedAt.ToString("F2") + ") " + log);
            if (host && nextOkAt < 0) throw new Exception("client1 could not cast again after the override was released " + log);
        }

        // G9c, world change (--pn-object-sync-world): the host makes a second room world, then client1 starts an Ultimate; 0.4 s after the host sees it run, the host moves client1 there (the same transfer the run director uses for a room change,
        // replacement actor). The running cast must end with the transfer, the transfer completes, and client1's new entity casts again.
        private static IEnumerator WorldBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; var manager = (PNNetworkManager)NetworkManager.singleton;
            var skill = e1.GetComponent<PNSkill>(); var eve = skill as EveCharacterSkill; long owner = e1.GetComponent<EveEntityIdentity>().OwnerId;
            if (!host) Mark(folder, name + "-world-ready");
            PNGameSession game = null; EveWorldContext dest = null; string slotId = null; PNWorldTransferReceipt transfer = null;
            if (host)
            {
                yield return Wait(() => Has("client1-world-ready") && Has("client2-world-ready"), "the clients are ready");
                game = PNGameBootstrap.Runtime.GetComponent<PNGameSession>(); var room = game.Runs.Room ?? throw new Exception("the run has no room");
                dest = game.Worlds.Create(room.Definition.World, Guid.Empty, 1, PNRunFeatures.Of(game.Runs.Definition).Ids);
                yield return Wait(() => dest.CanExecute, "the second room world loads", 90);
                slotId = game.Worlds.Get(dest).Slots.First(x => x.Roots.Any(r => r != null && r.GetComponentsInChildren<PNPlayerSpawnPoint>(true).Any(p => p.SpawnEntry == "player"))).Id;
                eve?.UltimateRecovery.ResetToFull(); Mark(folder, "world-go");
            }
            yield return Wait(() => Has("world-go"), "go");
            yield return new WaitForSecondsRealtime(3f);
            if (name == "client1" && eve != null) yield return Wait(() => eve.UltimateRecovery.Current >= 1 && !eve.IsBusy, "the Ultimate is charged on client1");
            double started = -1, requestAt = -1, endedAt = -1, doneAt = -1, nextOkAt = -1; bool tapped = false; double lastAttackTap = -10; EveWorldContext movedTo = null;
            double t0 = Time.realtimeSinceStartupAsDouble;
            void Tap(EveCharacterSkill who, EveId slot) { who.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)); who.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap)); who.RequestSlot(slot, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); }
            PNPlayerMove Mine() => UnityEngine.Object.FindObjectsByType<PNPlayerMove>().FirstOrDefault(x => !ReferenceEquals(x, e1) && x.GetComponent<EveEntityIdentity>()?.OwnerId == owner && x.GetComponent<PNSkill>() != null && x.GetComponent<PNSkill>().IsReady);
            PNPlayerMove hostMoved = null;
            while (Time.realtimeSinceStartupAsDouble - t0 < 45)
            {
                double now = Time.realtimeSinceStartupAsDouble - t0;
                if (name == "client1" && eve != null && !tapped && now > .2) { Tap(eve, PNSkillSlots.Ultimate); tapped = true; }
                if (host)
                {
                    if (transfer == null)
                    {
                        bool running = skill.CurrentInvocation != null;
                        if (running && started < 0) started = now;
                        if (started >= 0 && now > started + .4)
                        {
                            transfer = game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { e1.GetComponent<EveEntityLoader>() }, dest, slotId, "player", PNRunDirector.PlayerRole,
                                characters: new System.Collections.Generic.Dictionary<long, string> { { owner, "project_n:eve" } }));
                            requestAt = now;
                        }
                    }
                    else
                    {
                        if (endedAt < 0 && skill.CurrentInvocation == null) endedAt = now;
                        if (doneAt < 0 && transfer.IsTerminal && !transfer.CleanupPending) { doneAt = now; Mark(folder, "world-done"); }
                        if (doneAt >= 0 && hostMoved == null) hostMoved = Mine();
                        if (hostMoved != null && nextOkAt < 0 && Has("world-attack") && hostMoved.GetComponent<PNSkill>().CurrentInvocation != null) { nextOkAt = now; Mark(folder, "world-cast-ok"); }
                        if (nextOkAt >= 0 || doneAt >= 0 && transfer.State != PNWorldTransferState.Completed) break;
                    }
                }
                // The new entity: tap Attack every 1.5 s until the host has seen a cast on it (a tap right after the transfer can reach an entity that is not wired yet).
                if (name == "client1" && Has("world-done") && !Has("world-cast-ok") && now > lastAttackTap + 1.5)
                {
                    var mine = Mine();
                    if (mine != null && manager.ClientInputReady && mine.GetComponent<PNSkill>().InputForwarder != null && mine.GetComponent<EveCharacterSkill>() is EveCharacterSkill again) { Tap(again, PNSkillSlots.Attack); lastAttackTap = now; if (!Has("world-attack")) Mark(folder, "world-attack"); }
                }
                if (!host && Has("host-world-done")) break;
                yield return null;
            }
            if (host)
            {
                movedTo = hostMoved?.GetComponent<EveEntityIdentity>()?.World;
                string text = "started=" + started.ToString("F2") + " request=" + requestAt.ToString("F2") + " ended=" + endedAt.ToString("F2") + " requestToEnd=" + (endedAt >= 0 && requestAt >= 0 ? (endedAt - requestAt).ToString("F2") : "-") + " transfer=" + transfer?.State + " movedToDest=" + (movedTo != null && ReferenceEquals(movedTo, dest)) + " castAgain=" + (nextOkAt >= 0 ? "yes" : "no");
                File.WriteAllText(Path.Combine(folder, "host.world"), text); Mark(folder, "host-world-done");
            }
            yield return Wait(() => Has("host-world-done"), "host finished");
            log.Append(name + ": " + File.ReadAllText(Path.Combine(folder, "host.world")) + "; ");
            if (!host) yield break;
            if (started < 0) throw new Exception("the host never saw client1's cast start " + log);
            if (transfer == null || transfer.State != PNWorldTransferState.Completed) throw new Exception("the transfer did not complete (" + transfer?.State + ": " + transfer?.Error + ") " + log);
            if (!(requestAt >= 0 && endedAt >= 0 && endedAt - requestAt < 2.0 && endedAt - started < 4.5)) throw new Exception("the cast did not end with the world change (request " + requestAt.ToString("F2") + ", ended " + endedAt.ToString("F2") + ") " + log);
            if (movedTo == null || !ReferenceEquals(movedTo, dest)) throw new Exception("client1's entity is not in the new world " + log);
            if (nextOkAt < 0) throw new Exception("client1's new entity did not cast again " + log);
        }

        // G5, shared value store over the real wire (--pn-object-sync-shared, run with -LateClient): the host writes a session key and two keys of the room world; client1 must read all of them, then client2, which joins
        // only after the values were written, must read them from the baseline it is sent on joining. Then the host moves client1 to a second world: client1 must read the session key still, but the world keys of the
        // new world (not the room's 3/true), and client2, which stayed in the room, must not be touched by what the host writes in the second world.
        private static IEnumerator SharedBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; long owner = e1.GetComponent<EveEntityIdentity>().OwnerId;
            EveId gate = EveId.Parse("project_n:sample_gate"), wave = EveId.Parse("project_n:sample_wave"), gold = EveId.Parse("project_n:sample_gold"), phase = EveId.Parse("project_n:sample_phase");
            EveWorldContext room = e1.GetComponent<EveEntityIdentity>().World;
            bool Seen(EveWorldContext world, double goldValue, string phaseValue, double waveValue, bool gateValue)
            {
                var values = PNSharedValues.Find(EveRegistrySession.Context); if (values == null || world == null) return false;
                try { return ((double)values.Read(gold, null)) == goldValue && ((string)values.Read(phase, null)) == phaseValue && ((double)values.Read(wave, world)) == waveValue && ((bool)values.Read(gate, world)) == gateValue; }
                catch (Exception) { return false; }
            }
            string Describe(EveWorldContext world)
            {
                var values = PNSharedValues.Find(EveRegistrySession.Context); if (values == null || world == null) return "no store";
                try { return "gold=" + values.Read(gold, null) + " phase=" + values.Read(phase, null) + " wave=" + values.Read(wave, world) + " gate=" + values.Read(gate, world); } catch (Exception error) { return "unreadable: " + error.Message; }
            }
            PNPlayerMove Mine() => UnityEngine.Object.FindObjectsByType<PNPlayerMove>().FirstOrDefault(x => !ReferenceEquals(x, e1) && x.GetComponent<EveEntityIdentity>()?.OwnerId == owner && x.GetComponent<PNSkill>() != null && x.GetComponent<PNSkill>().IsReady);
            if (room == null) throw new Exception("the player is in no world");
            if (host)
            {
                yield return Wait(() => Has("client1-shared-ready"), "client1 is ready");
                var values = PNSharedValues.Find(EveRegistrySession.Context) ?? throw new Exception("the host has no shared value store");
                if (values.Write(gold, new Newtonsoft.Json.Linq.JValue(40), null) != PNSharedWrite.Applied || values.Write(phase, new Newtonsoft.Json.Linq.JValue("two"), null) != PNSharedWrite.Applied
                    || values.Write(wave, new Newtonsoft.Json.Linq.JValue(3), room) != PNSharedWrite.Applied || values.Write(gate, new Newtonsoft.Json.Linq.JValue(true), room) != PNSharedWrite.Applied) throw new Exception("the host's writes were refused");
                Mark(folder, "shared-written");
                yield return Wait(() => Has("client1-shared-ok"), "client1 reads the host's values");
                Mark(folder, "late-go");
                yield return Wait(() => Has("client2-shared-ok"), "client2 (joined late) reads the host's values", 90);
                var game = PNGameBootstrap.Runtime.GetComponent<PNGameSession>(); var runRoom = game.Runs.Room ?? throw new Exception("the run has no room");
                var dest = game.Worlds.Create(runRoom.Definition.World, Guid.Empty, 1, PNRunFeatures.Of(game.Runs.Definition).Ids);
                yield return Wait(() => dest.CanExecute, "the second world loads", 90);
                string slotId = game.Worlds.Get(dest).Slots.First(x => x.Roots.Any(r => r != null && r.GetComponentsInChildren<PNPlayerSpawnPoint>(true).Any(p => p.SpawnEntry == "player"))).Id;
                if (values.WorldStore(dest) == null || ((double)values.Read(wave, dest)) != 0 || ((bool)values.Read(gate, dest))) throw new Exception("the second world did not start from the initial values: " + Describe(dest));
                if (values.Write(wave, new Newtonsoft.Json.Linq.JValue(5), dest) != PNSharedWrite.Applied) throw new Exception("the host's write in the second world was refused");
                var transfer = game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { e1.GetComponent<EveEntityLoader>() }, dest, slotId, "player", PNRunDirector.PlayerRole,
                    characters: new System.Collections.Generic.Dictionary<long, string> { { owner, "project_n:eve" } }));
                yield return Wait(() => transfer.IsTerminal && !transfer.CleanupPending, "client1's transfer ends", 60);
                if (transfer.State != PNWorldTransferState.Completed) throw new Exception("the transfer did not complete (" + transfer.State + ": " + transfer.Error + ")");
                if (!Seen(room, 40, "two", 3, true)) throw new Exception("the room's values changed when the host wrote in the second world: " + Describe(room));
                Mark(folder, "shared-dest-written");
                yield return Wait(() => Has("client1-shared-moved") && Has("client2-shared-still"), "client1 reads the second world and client2 keeps the room", 60);
                log.Append("host: room " + Describe(room) + ", second world " + Describe(dest) + "; ");
                Mark(folder, "shared-done");
            }
            else if (name == "client1")
            {
                Mark(folder, "client1-shared-ready");
                yield return Wait(() => Has("shared-written"), "the host wrote");
                double t0 = Time.realtimeSinceStartupAsDouble;
                yield return Wait(() => Seen(room, 40, "two", 3, true), "client1 sees the host's values", 20, () => Describe(room));
                double readIn = Time.realtimeSinceStartupAsDouble - t0;
                Mark(folder, "client1-shared-ok");
                yield return Wait(() => Has("shared-dest-written"), "the host moved client1 and wrote", 90);
                PNPlayerMove mine = null; yield return Wait(() => (mine = Mine()) != null, "client1's new entity exists", 30);
                var moved = mine.GetComponent<EveEntityIdentity>().World; if (ReferenceEquals(moved, room)) throw new Exception("client1 is still in the room world");
                yield return Wait(() => Seen(moved, 40, "two", 5, false), "client1 sees the second world's values (and not the room's)", 20, () => Describe(moved));
                Mark(folder, "client1-shared-moved");
                log.Append("client1: " + Describe(moved) + " (" + readIn.ToString("F2") + " s to read the first write); ");
                yield return Wait(() => Has("shared-done"), "the host is done", 30);
            }
            else
            {
                Mark(folder, "client2-shared-ready");
                yield return Wait(() => Seen(room, 40, "two", 3, true), "client2 (late) reads the values written before it joined", 30, () => Describe(room));
                Mark(folder, "client2-shared-ok");
                yield return Wait(() => Has("shared-dest-written"), "the host wrote in the second world", 90);
                yield return new WaitForSecondsRealtime(2f);
                if (!Seen(room, 40, "two", 3, true)) throw new Exception("client2's room changed after the host wrote in another world: " + Describe(room));
                Mark(folder, "client2-shared-still");
                log.Append("client2: " + Describe(room) + "; ");
                yield return Wait(() => Has("shared-done"), "the host is done", 30);
            }
        }

        // V4b/V4c melee dodge (--pn-object-sync-dodgemelee: Starkeeper sweeps, --pn-object-sync-dodgeslam: Starforger slam): the host spawns the monster next to the players and its AI attacks them while client1's player keeps walking a square.
        // The machine of a player decides his melee hits (door + ticket). Evidence: every machine is told the same hits the host applied, the host took melee claims (counted apart from projectile claims: the Starforger's stars also shoot),
        // and the melee claims the host judged never exceed what the clients sent. All machines start together (the host spawns once every client is ready), so none misses a hit by joining late.
        private static IEnumerator DodgeMeleeBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log, string character, string hint, bool needContact = false, bool dash = false, bool blessed = false)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; double seconds = needContact ? 70 : blessed ? character.EndsWith("starreaper") ? 90 : 60 : 40;
            long playerId = e1.GetComponent<EveEntityIdentity>().Id.Value;
            var walkSpeeds = new System.Collections.Generic.List<float>(); var dashSpeeds = new System.Collections.Generic.List<float>(); int dashesPressed = 0, dashesStarted = 0;
            var everyHit = new List<(double At, long Target)>(); var guestIds = new HashSet<long>();
            int told = 0; float toldAmount = 0f; var damageBy = new System.Collections.Generic.Dictionary<long, int>(); var trace = new System.Text.StringBuilder(); var appliedBy = new System.Collections.Generic.Dictionary<long, int>(); var hitStamps = new System.Collections.Generic.List<double>();
            Action<PNCombatEvent, bool> onEvent = (combatEvent, matched) => { if (combatEvent.Kind == PNCombatEventKind.Damage && combatEvent.Applied > 0) appliedBy[combatEvent.TargetId] = (appliedBy.TryGetValue(combatEvent.TargetId, out var an) ? an : 0) + 1; if (combatEvent.Kind == PNCombatEventKind.Damage || combatEvent.Kind == PNCombatEventKind.Blocked) trace.Append(" ").Append(DateTime.UtcNow.ToString("ss.fff")).Append(combatEvent.Kind == PNCombatEventKind.Damage ? "D" : "B").Append(combatEvent.TargetId).Append("a").Append(combatEvent.Applied.ToString("F0")); if (combatEvent.Kind == PNCombatEventKind.Damage || combatEvent.Kind == PNCombatEventKind.Blocked) damageBy[combatEvent.TargetId] = (damageBy.TryGetValue(combatEvent.TargetId, out var dn) ? dn : 0) + 1; if (combatEvent.Kind == PNCombatEventKind.Damage && combatEvent.TargetId == playerId && combatEvent.Applied > 0) { told++; toldAmount += (float)combatEvent.Applied; hitStamps.Add((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds); } if (combatEvent.Kind == PNCombatEventKind.Damage && combatEvent.Applied > 0) everyHit.Add(((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds, combatEvent.TargetId)); };
            PNCombatEvents.Observed += onEvent;
            int sent0 = PNMeleeDoorClaims.SentTotal, contact0 = PNMeleeDoorClaims.ContactSentTotal; int tried0 = PNMeleeDoorClaims.ContactDoorsTried, opened0 = PNMeleeDoorClaims.ContactDoorsOpened, watched0 = PNMeleeDoorClaims.ContactWatchesStarted;
            UnityEngine.InputSystem.Keyboard keyboard = null; Vector3 start = e1.transform.position, low = start, high = start;
            try
            {
                if (name == "client1") File.WriteAllText(Path.Combine(folder, "client1.id"), playerId.ToString());
                if (!host) Mark(folder, name + "-melee-ready");
                if (host)
                {
                    yield return Wait(() => Has("client1-melee-ready") && Has("client2-melee-ready"), "the clients are ready");
                    var world = PNLocalWorldContext.Current.World;
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = character, World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:dodgemelee", EntityKey = "", Position = e1.transform.position + new Vector3(4f, 0, 0) };
                    long spawnedId = 0;
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, loader => spawnedId = loader.GetComponent<EveEntityIdentity>().Id.Value, error => Debug.LogException(error)) == null) throw new Exception("the host refused the monster");
                    yield return Wait(() => spawnedId != 0, "the monster is published"); File.WriteAllText(Path.Combine(folder, "monster.id"), spawnedId.ToString());
                    Mark(folder, "monster-spawned");
                }
                yield return Wait(() => Has("monster-spawned"), "the monster is spawned");
                // By its id, never by its name: the players come from a world with a Starkeeper of its own, and with a delay a guest still has that copy for a moment (it was watched instead, six runs out of six at 120 ms).
                long monsterId = long.Parse(File.ReadAllText(Path.Combine(folder, "monster.id")));
                PNSkill Spawned() => UnityEngine.Object.FindObjectsByType<PNSkill>().FirstOrDefault(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady && x.GetComponent<EveEntityIdentity>().Id.Value == monsterId);
                yield return Wait(() => Spawned() != null, "the monster exists");
                if (name == "client1") keyboard = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
                var keys = new[] { UnityEngine.InputSystem.Key.D, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.W, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.A, UnityEngine.InputSystem.Key.None, UnityEngine.InputSystem.Key.S, UnityEngine.InputSystem.Key.None };
                PNSkill monster = dash || needContact || blessed ? Spawned() : null;
                UnityEngine.InputSystem.Key Pursue() { var d = monster.transform.position - e1.transform.position; d.y = 0; if (d.magnitude < 1.8f) d = -d; return Mathf.Abs(d.x) >= Mathf.Abs(d.z) ? (d.x > 0 ? UnityEngine.InputSystem.Key.D : UnityEngine.InputSystem.Key.A) : (d.z > 0 ? UnityEngine.InputSystem.Key.W : UnityEngine.InputSystem.Key.S); }
                // The skills only a blessed monster has: each guest must have drawn every one of them.
                var blessedSkills = character.EndsWith("starforger") ? new[] { "starforger_slam_sidus", "starforger_strike_stars", "starforger_star_sidus" } : character.EndsWith("starchanter") ? new[] { "starchanter_boost_sidus", "starchanter_throw", "starchanter_combo", "starchanter_heal_sidus", "starchanter_leap" } : character.EndsWith("starweaver") ? new[] { "starweaver_weave_sidus", "starweaver_web" } : character.EndsWith("starreaper") ? new[] { "starreaper_ring", "starreaper_moon_cut", "starreaper_eclipse", "starreaper_rush", "starreaper_reap", "starreaper_grand_reap" } : new[] { "starkeeper_star_sweep_sidus", "starkeeper_star_point_sidus" };
                // The Starforger's last hammer jumps to a new place: every machine writes where it drew that blow (the second bed of cracks of one slam), how far its copy of the body then stood from it and how high it had jumped.
                bool forger = blessed && character.EndsWith("starforger"); var beds = new HashSet<int>(); double lastBed = -9; float floorY = 0f, peak = 0f; var blows = new List<string>();
                // The Starchanter: where its jump came down here and where its thrown fork rang, from the floor warnings each machine draws.
                bool chanter = blessed && character.EndsWith("starchanter"); var forks = new List<string>(); var standing = new HashSet<PNStarchanterForkBlast>(); var thrown = new HashSet<long>(); Vector3 jumpTo = default; double jumpSince = -1, nextHurt = 0, nextFork = 0;
                // The Starweaver: every thread here (both ends, when it was laid, when it snapped) and how far each needle's contact was drawn from the nearest player.
                bool weaver = blessed && character.EndsWith("starweaver"); var threadsSeen = new List<double[]>(); var laid = new Dictionary<PNStarweaverWebThread, double[]>(); var contacts = new HashSet<PNStarweaverNeedleImpact>(); float contactOff = 0f; int struck = 0;
                // The Starreaper: where the disc was cut (with the body over it, and how high) and where the line of its rush ends, both a moment before they strike (a blast that struck no longer counts as running); its flying blades; the shadows drawn here.
                bool reaper = blessed && character.EndsWith("starreaper"); var trails = new List<string>(); var struckBlasts = new HashSet<PNTimedBlast>(); var blades = new HashSet<long>(); var chosen = new HashSet<string>(); int shadows0 = PNStarreaperShadowView.Drawn, lit0 = PNStarWeaponLight.Lit, stars0 = PNStarforgerStarLook.Drawn, flashes0 = PNStarforgerStarLook.Flashed; double nextScythe = 0;
                string Line(params double[] values) => string.Join(",", new[] { (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds }.Concat(values).Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                var ingots = new HashSet<long>(); double nextIngot = 0; var casts = new List<string>(); long castSeen = 0;
                double nextBless = 0, nextPlace = 0; PNEntityRole[] guests = null;
                // A lunge needs a target 1.5 m away or more, and only a guest judges a contact door. Left alone the monster stands over whoever it met first (often the host's own player) and only sweeps, so this
                // scenario used to pass by luck: the host's player leaves, and before each lunge the host puts the monster 2 to 4 m from both guests. What it then does is its own decision.
                if ((needContact || blessed) && host && !dash)
                {
                    var own = PNLocalWorldContext.Current.Actor; var lease = PNWorldNavigation.Find(own.LoadContext.Identity.World); guests = UnityEngine.Object.FindObjectsByType<PNEntityRole>().Where(x => PNEntityRoles.IsPlayer(x.GetComponent<EveEntityLoader>()) && x.gameObject != own.gameObject).ToArray();
                    var spots = Enumerable.Range(0, 24).Select(i => start + Quaternion.AngleAxis(i * 15f, Vector3.up) * Vector3.forward * 9f).Where(x => lease != null && lease.TryProject(x, .3f, out _)).ToArray();
                    foreach (var guest in guests) guestIds.Add(guest.GetComponent<EveEntityIdentity>().Id.Value);
                    if (reaper) foreach (var guest in guests) { var tough = guest.GetComponent<PNStat>(); tough.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); tough.SetCurrent(PNContentIds.Health, tough.GetMax(PNContentIds.Health)); }      // it would kill both within a minute
                    if (spots.Length == 0) throw new Exception("no room for the host's player away from the guests"); own.transform.position = spots[0]; var ownBody = own.GetComponent<Rigidbody>(); if (ownBody != null) ownBody.position = spots[0]; log.Append(" guests=" + guests.Length + "; ");
                }
                // What a guest's own machine saw of each lunge: how far the copy of the monster stood from this player, frame by frame, from the moment the contact door was watched.
                var lunges = new System.Text.StringBuilder(); int seenWatches = PNMeleeDoorClaims.ContactWatchesStarted; double lungeAt = -1; int lungeCount = 0;
                var watch = new System.Text.StringBuilder(); double nextWatch = 0; string watchedState = "";
                // A body in 3D: the states it showed here, and how often it looked along its own path while it walked.
                var solidStates = new SortedSet<string>(StringComparer.Ordinal); int solidSteps = 0, solidAlong = 0; float solidFor = 0; var solidAt = Vector3.zero;
                bool weakened = false; double longestSilence = 0; var claimPolicy = PNHurtClaimBooks.Find(EveRegistrySession.Context)?.Policy as PNHurtClaimPolicy; var guestStats = guests?.Select(x => x.GetComponent<PNStat>()).ToArray();
                int placed = 0; float Planar(Vector3 a, Vector3 b) { a.y = b.y; return Vector3.Distance(a, b); }
                double until = Time.realtimeSinceStartupAsDouble + seconds, nextKey = 0; int keyIndex = 0; double nextDash = until - seconds + 4, dashOff = 0, lastT = Time.realtimeSinceStartupAsDouble; Vector3 lastPos = e1.transform.position; int dashes = 0, dashesDone = 0; bool wasDashing = false; var lastKey = UnityEngine.InputSystem.Key.None; var dashSkill = e1.GetComponent<PNRogueliteSkill>();
                while (Time.realtimeSinceStartupAsDouble < until)
                {
                    double now = Time.realtimeSinceStartupAsDouble; var position = e1.transform.position; low = Vector3.Min(low, position); high = Vector3.Max(high, position);
                    if (DodgeOrlo && monster != null && monster.GetComponent<PNVisualBody>().Picture is PNModelActor solid && !solid.Broken)
                    {
                        solidStates.Add(solid.Animator.State); solidFor = solid.Animator.State == "walk" || solid.Animator.State == "run" ? solidFor + Time.deltaTime : 0; var step = solid.transform.position - solidAt; step.y = 0; /* every 5 cm of a walk, once it has had time to turn: a step a frame counts only the long frames of a quick machine */ if (solidFor < .35f) solidAt = solid.transform.position; else if (step.magnitude > .05f) { solidAt = solid.transform.position; solidSteps++; if (Vector3.Dot(-solid.transform.GetChild(0).forward, step.normalized) > .5f) solidAlong++; }
                    }
                    if (host && guestStats != null)
                    {   // how long a guest's machine was silent (past PNHurtClaimLimits.SilenceSeconds the host decides his hits itself), and the killing blow
                        foreach (var guest in guestStats) if (guest != null && claimPolicy?.SilentSeconds != null) longestSilence = Math.Max(longestSilence, claimPolicy.SilentSeconds(guest.GetComponent<EveEntityLoader>().LoadContext.Identity.OwnerId));
                        if (Lethal && !weakened && now > until - seconds + 40) { weakened = true; foreach (var guest in guestStats) if (guest != null && !guest.IsDead) guest.SetCurrent(PNContentIds.Health, 60); }
                    }
                    if (needContact && now >= nextWatch)
                    {   // whether this machine still has the monster it began with, and whether its action stream still runs: a line each time that changes
                        nextWatch = now + .25; var stream = (PNNetworkManager)NetworkManager.singleton; var copies = UnityEngine.Object.FindObjectsByType<PNSkill>(FindObjectsInactive.Include).Where(x => x.gameObject.layer == PNLayers.Enemy && x.name.ToLowerInvariant().Contains(hint)).ToArray();
                        string state = (monster == null ? "GONE " : "") + string.Join("+", copies.Select(x => x.GetEntityId().GetHashCode() + (x.gameObject.activeInHierarchy ? "" : "(off)") + (x.IsReady ? "" : "(not ready)") + (x.CanUseObservedActionPresentation ? "" : "(no pictures)"))) + " bound=" + stream.ActionPreparedBindings + " again=" + stream.ActionRecoveries;
                        if (state != watchedState) { watchedState = state; watch.Append(" | " + DateTime.UtcNow.ToString("mm:ss.f") + " " + state + " seq=" + stream.ActionAppliedSequence + " drawn=" + copies.Sum(x => x.ViewedBySkill.Values.Sum()) + " run=" + copies.Sum(x => x.ActionRunsPublished) + (copies.Length > 0 ? " at " + copies[0].transform.position.ToString("F1") : "")); }
                    }
                    if (needContact && !host && monster != null)
                    {
                        var ownPlayer = PNLocalWorldContext.Current.Actor.transform;
                        if (PNMeleeDoorClaims.ContactWatchesStarted != seenWatches) { seenWatches = PNMeleeDoorClaims.ContactWatchesStarted; lungeAt = now; if (++lungeCount <= 6) lunges.Append(" | sent " + (PNMeleeDoorClaims.ContactSentTotal - contact0)); }
                        if (lungeAt >= 0 && now - lungeAt < .6 && lungeCount <= 6) lunges.Append(" " + (now - lungeAt).ToString("0.00") + ":" + Planar(monster.transform.position, ownPlayer.position).ToString("0.00"));
                    }
                    if (guests != null && monster is PNBehaviorSkill free && !free.IsExecutingEnemyAction && now >= nextPlace)
                    {
                        var lease = PNWorldNavigation.Find(monster.GetComponent<EveEntityIdentity>().World); var middle = guests.Aggregate(Vector3.zero, (sum, x) => sum + x.transform.position) / guests.Length;
                        var place = Enumerable.Range(0, 48).Select(i => middle + Quaternion.AngleAxis(i * 45f + placed * 90f, Vector3.up) * Vector3.forward * (2f + i / 8 * .4f)).Where(x => guests.All(g => Planar(g.transform.position, x) > 1.9f && Planar(g.transform.position, x) < 4.2f) && lease.TryProject(x, .3f, out _)).Select(x => (Vector3?)x).FirstOrDefault();
                        if (place.HasValue) { nextPlace = now + 7.6; placed++; var at = place.Value; at.y = monster.transform.position.y; monster.transform.position = at; monster.GetComponent<Rigidbody>().position = at; }
                    }
                    if (blessed && host && monster != null && now >= nextBless) { nextBless = now + 8; var own = monster.GetComponent<PNStat>(); monster.GetComponent<PNBuffManager>().Buffs.Apply(new PNBuffApplyRequest(EveId.Parse("project_n:sidus_star"), PNCombatSource.Capture(own))); }
                    if (blessed && host && monster is PNBehaviorSkill chooser && chooser.CastCount != castSeen && chooser.CurrentInvocation != null)
                    {   // what the monster chose, when, and how far its nearest player stood
                        castSeen = chooser.CastCount; var near = UnityEngine.Object.FindObjectsByType<PNEntityRole>().Where(x => PNEntityRoles.IsPlayer(x.GetComponent<EveEntityLoader>())).Select(x => Planar(x.transform.position, monster.transform.position)).DefaultIfEmpty(-1f).Min();
                        casts.Add((now - until + seconds).ToString("0.0") + "s " + chooser.CurrentInvocation.SkillId.ToString().Split(':')[1] + (monster.GetComponent<PNEnemyStat>().IsSidus ? "" : " (not Sidus)") + " " + near.ToString("0.0") + "m");
                    }
                    if (forger && monster != null)
                    {
                        peak = Mathf.Max(peak, monster.transform.position.y - floorY);
                        foreach (var root in monster.gameObject.scene.GetRootGameObjects())
                        {
                            if (root.name != "Starforger ground cracks" || !beds.Add(root.GetHashCode())) continue;
                            if (now - lastBed > 1.2) { lastBed = now; floorY = monster.transform.position.y; peak = 0f; continue; }
                            lastBed = -9; var at = root.transform.position;
                            blows.Add(string.Join(",", new[] { (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds, at.x, at.z, Planar(at, monster.transform.position), peak }.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
                        }
                    }
                    if (chanter && monster != null)
                    {
                        if (host && now >= nextHurt && monster.GetComponent<PNEnemyStat>().IsSidus) { nextHurt = now + 16.5; var own = monster.GetComponent<PNStat>(); own.SetCurrent(PNContentIds.Health, own.GetMax(PNContentIds.Health) * .4); }          // so it has somebody to heal: itself
                        var warned = monster.GetComponent<PNStarchanterPresentation>()?.Warned; if (warned.HasValue) { if (jumpSince < 0) { jumpSince = now; floorY = monster.transform.position.y; peak = 0f; } jumpTo = warned.Value.Centre; }
                        if (jumpSince >= 0) { peak = Mathf.Max(peak, monster.transform.position.y - floorY); if (!warned.HasValue) { if (now - jumpSince > .5) blows.Add(Line(jumpTo.x, jumpTo.z, Planar(jumpTo, monster.transform.position), peak)); jumpSince = -1; } }
                        if (now >= nextFork)
                        {
                            nextFork = now + .05; foreach (var ring in Resources.FindObjectsOfTypeAll<PNStarchanterForkBlast>()) { bool stands = ring.Visual != null && ring.Visual.Standing; if (stands && standing.Add(ring) && ring.Visual.Warned.HasValue) { var at = ring.Visual.Warned.Value.Centre; forks.Add(Line(at.x, at.z, 0, 9)); } else if (!stands) standing.Remove(ring); }
                            foreach (var shot in Resources.FindObjectsOfTypeAll<PNStarchanterForkProjectile>()) if (shot.IsRunning) thrown.Add(shot.Handle.InstanceId);
                        }
                    }
                    if (reaper && monster != null)
                    {
                        // One roll decides between the three forms and one between the two reaps: until each was used once, the host lets those that are still missing recover at once.
                        if (host && monster is PNBehaviorSkill roller)
                        {
                            if (roller.CurrentInvocation != null) chosen.Add(roller.CurrentInvocation.SkillId.ToString().Split(':')[1]); bool forms = chosen.Contains("starreaper_moon_cut") && chosen.Contains("starreaper_eclipse") && chosen.Contains("starreaper_rush"), reaps = chosen.Contains("starreaper_reap") && chosen.Contains("starreaper_grand_reap");
                            if (!roller.IsExecutingEnemyAction && (!forms || !reaps)) foreach (var ready in monster.GetComponent<PNAbilityManager>().Abilities.Instances.OfType<PNAbilityCooldown>()) { string of = ready.Id.ToString(); if (ready.Current == 0 && (!forms ? of.EndsWith("starreaper_moon_cut_ready") : of.EndsWith("reap_ready"))) ready.ResetToFull(); }
                        }
                        var own = monster.transform.position; if (!Resources.FindObjectsOfTypeAll<PNStarreaperEclipseBlast>().Any(x => x.IsRunning && x.Visual != null && x.Visual.Running)) { floorY = own.y; peak = 0f; } else peak = Mathf.Max(peak, own.y - floorY);
                        if (now >= nextScythe)
                        {
                            nextScythe = now + .02;
                            foreach (var disc in Resources.FindObjectsOfTypeAll<PNStarreaperEclipseBlast>()) { if (!disc.IsRunning || disc.ProgressSeconds < 1.35f) struckBlasts.Remove(disc); else if (struckBlasts.Add(disc)) blows.Add(Line(disc.Center.x, disc.Center.z, Planar(disc.Center, own), peak)); }
                            foreach (var trail in Resources.FindObjectsOfTypeAll<PNStarreaperTrailBlast>()) { if (!trail.IsRunning || trail.Visual == null || trail.ProgressSeconds < .3f) struckBlasts.Remove(trail); else if (struckBlasts.Add(trail)) trails.Add(Line(trail.Visual.To.x, trail.Visual.To.z, Planar(trail.Visual.To, own), 9)); }
                            foreach (var blade in Resources.FindObjectsOfTypeAll<PNStarreaperCrescentProjectile>()) if (blade.IsRunning) blades.Add(blade.Handle.InstanceId);
                        }
                    }
                    if (weaver)
                    {
                        double stamp = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
                        foreach (var thread in Resources.FindObjectsOfTypeAll<PNStarweaverWebThread>())
                        {
                            if (thread.Visual == null || !thread.Visual.Shown) { laid.Remove(thread); continue; }
                            var line = thread.Visual.Line;      // the blasts are pooled: another line is another thread
                            if (!laid.TryGetValue(thread, out var seen) || seen[1] != line.From.x || seen[2] != line.From.z) { laid[thread] = seen = new[] { stamp, line.From.x, line.From.z, line.To.x, line.To.z, 0d }; threadsSeen.Add(seen); }
                            if (seen[5] == 0d && thread.Visual.Snapped) seen[5] = stamp;
                        }
                        foreach (var contact in UnityEngine.Object.FindObjectsByType<PNStarweaverNeedleImpact>())
                        {
                            if (!contacts.Add(contact) || contact.Wall) continue; struck++;
                            contactOff = Mathf.Max(contactOff, UnityEngine.Object.FindObjectsByType<PNEntityRole>().Where(x => PNEntityRoles.IsPlayer(x.GetComponent<EveEntityLoader>())).Select(x => Planar(x.transform.position, contact.Point)).DefaultIfEmpty(99f).Min());
                        }
                    }
                    if (blessed && now >= nextIngot) { nextIngot = now + .05; foreach (var picture in UnityEngine.Object.FindObjectsByType<PNStarforgerIngotVisual>()) { var shot = picture.GetComponentInParent<PNStarforgerIngotProjectile>(); if (shot != null && shot.IsRunning) ingots.Add(shot.Handle.InstanceId); } }     // by its picture: a projectile's root is DontSave, which FindObjects skips
                    if (dash) { bool dashingNow = dashSkill != null && dashSkill.IsDashing; if (dashingNow && !wasDashing) dashesDone++; wasDashing = dashingNow; }
                    if (dash && now - lastT >= .25) { var step = e1.transform.position - lastPos; step.y = 0; float speed = (float)(step.magnitude / (now - lastT)); (now < until - seconds + 4 ? walkSpeeds : dashSpeeds).Add(speed); lastPos = e1.transform.position; lastT = now; }
                    if (name == "client1" && now >= nextKey) { UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState(lastKey = monster != null ? Pursue() : keys[keyIndex++ % keys.Length])); nextKey = now + .6; }
                    if (dash && name == "client1" && dashOff > 0 && now >= dashOff) { UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState(lastKey)); dashOff = 0; }
                    if (dash && name == "client1" && now >= nextDash) { UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState(lastKey, UnityEngine.InputSystem.Key.K)); dashOff = now + .1; nextDash = now + 1.2; dashes++; }
                    yield return null;
                }
                dashesPressed = dashes; dashesStarted = dashesDone;
                if (host) log.Append("longest silence of a guest=" + longestSilence.ToString("0.00") + "s of " + PNHurtClaimLimits.SilenceSeconds + "; guests dead at the end=" + (guestStats?.Count(x => x != null && x.IsDead) ?? 0) + "; all claims rejected=" + string.Join("+", UnityEngine.Object.FindObjectsByType<PNSkillRemoteInput>().Select(x => x.ClaimsRejected)) + " refusals{" + string.Join(",", (PNHurtClaimBooks.Find(EveRegistrySession.Context)?.Refusals ?? new System.Collections.Generic.Dictionary<string, int>()).Select(x => x.Key + "x" + x.Value)) + "}; ");
                if (host) log.Append("claims that waited and hurt=" + string.Join("+", (PNHurtClaimBooks.Find(EveRegistrySession.Context)?.HeldApplied ?? new System.Collections.Generic.Dictionary<long, int>()).Select(x => "p" + x.Key + ":" + x.Value)) + "; ");
                else log.Append(name + " own player dead here=" + (PNVitals.TryRead(PNLocalWorldContext.Current.Actor.GetComponent<PNStat>(), PNContentIds.Health, out _, out _, out var gone) ? gone.ToString() : "unknown") + "; ");
                if (needContact) log.Append(name + " watched the monster[" + watch + "]; ");
                if (needContact && !host) log.Append(name + " saw lunges[" + lunges + "]; ");
                if (blessed)
                {
                    var viewed = monster.ViewedBySkill; log.Append(name + " blessed views[" + string.Join(",", viewed.Select(x => x.Key + "=" + x.Value)) + "] published=" + monster.ActionRunsPublished + " viewFailures=" + monster.ActionViewFailures + (host ? " casts[" + string.Join(", ", casts) + "]" : "") + "; ");
                    if (DodgeOrlo)
                    {
                        log.Append(name + " blessed views of a body in 3D: states[" + string.Join(",", solidStates) + "] along its path " + solidAlong + " of " + solidSteps + " steps; ");
                        if (!solidStates.Contains("idle") || !solidStates.Contains("walk") || solidSteps < 10 || solidAlong < solidSteps * .7f) throw new Exception("the 3D body stands, walks and looks along its way " + log);
                    }
                    if (!host) foreach (var id in blessedSkills) if (!viewed.Any(x => x.Key.EndsWith(id) && x.Value > 0)) throw new Exception("this machine never drew " + id + " " + log);
                    if (forger) File.WriteAllText(Path.Combine(folder, name + ".blows"), string.Join(";", blows));
                    if (chanter) { File.WriteAllText(Path.Combine(folder, name + ".blows"), string.Join(";", blows)); File.WriteAllText(Path.Combine(folder, name + ".forks"), string.Join(";", forks)); log.Append(name + " forks flown/rung here=" + thrown.Count + "/" + forks.Count + "; "); if (thrown.Count < 1) throw new Exception("this machine saw " + thrown.Count + " thrown forks " + log); }
                    if (reaper)
                    {
                        File.WriteAllText(Path.Combine(folder, name + ".blows"), string.Join(";", blows)); File.WriteAllText(Path.Combine(folder, name + ".trails"), string.Join(";", trails)); int shadows = PNStarreaperShadowView.Drawn - shadows0;
                        log.Append(name + " flying blades/shadows here=" + blades.Count + "/" + shadows + "; "); if (blades.Count < 3 || shadows < 3) throw new Exception("this machine drew " + blades.Count + " flying blades and " + shadows + " shadows " + log);
                    }
                    if (character.EndsWith("starkeeper") || character.EndsWith("starforger") || character.EndsWith("starweaver")) { int lit = PNStarWeaponLight.Lit - lit0; log.Append(name + " weapon shone=" + lit + "; "); if (blessed && lit < 1) throw new Exception("the weapon never shone on this machine " + log); }
                    if (character.EndsWith("starforger")) { int hung = PNStarforgerStarLook.Drawn - stars0, flashed = PNStarforgerStarLook.Flashed - flashes0; log.Append(name + " struck stars flown here=" + ingots.Count + ", hanging stars drawn=" + hung + ", their shots flashed=" + flashed + "; "); if (blessed && (hung < 1 || flashed < 1)) throw new Exception("this machine drew " + hung + " hanging stars and " + flashed + " of their shots " + log); if (ingots.Count < 3) throw new Exception("this machine saw " + ingots.Count + " struck stars " + log); }
                    if (weaver)
                    {
                        File.WriteAllText(Path.Combine(folder, name + ".threads"), string.Join(";", threadsSeen.Select(x => string.Join(",", x.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))))));
                        log.Append(name + " needle contacts here=" + struck + " on players, " + (contacts.Count - struck) + " on walls, farthest from a player=" + contactOff.ToString("0.00") + "m; ");
                        if (struck < 1) throw new Exception("this machine drew no needle striking a player " + log); if (contactOff > 1.2f) throw new Exception("a needle's contact was drawn away from everybody " + log);
                    }
                    if (monster.ActionViewFailures != 0) throw new Exception("a picture failed " + log);
                }
                if (keyboard != null) UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard, new UnityEngine.InputSystem.LowLevel.KeyboardState());
            }
            finally { PNCombatEvents.Observed -= onEvent; if (keyboard != null) UnityEngine.InputSystem.InputSystem.RemoveDevice(keyboard); }
            var claimsAtEnd = SnapshotClaims();
            string endStamp = DateTime.UtcNow.ToString("ss.fff");
            double endAt = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
            yield return new WaitForSecondsRealtime(2f);
            int sent = PNMeleeDoorClaims.SentTotal - sent0, contactSent = PNMeleeDoorClaims.ContactSentTotal - contact0; int applied = 0, rejected = 0;
            foreach (var input in UnityEngine.Object.FindObjectsByType<PNSkillRemoteInput>()) { applied += input.MeleeClaimsApplied; rejected += input.MeleeClaimsRejected; }
            File.WriteAllText(Path.Combine(folder, name + ".stamps"), endAt.ToString("R") + ";" + string.Join(",", hitStamps.Select(x => x.ToString("R"))));
            File.WriteAllText(Path.Combine(folder, name + ".melee"), told + "," + sent + "," + applied + "," + rejected + "," + contactSent + "," + (PNMeleeDoorClaims.ContactDoorsTried - tried0) + "," + (PNMeleeDoorClaims.ContactDoorsOpened - opened0) + "," + (PNMeleeDoorClaims.ContactWatchesStarted - watched0)); Mark(folder, name + "-melee-done");
            yield return Wait(() => Has("host-melee-done") && Has("client1-melee-done") && Has("client2-melee-done"), "every machine finished");
            int[] Read(string who) => File.ReadAllText(Path.Combine(folder, who + ".melee")).Split(',').Select(int.Parse).ToArray();
            var h = Read("host"); var c1 = Read("client1"); var c2 = Read("client2");
            int hostTold = h[0], clientSent = c1[1] + c2[1], hostApplied = h[2], hostRejected = h[3], contactClaims = c1[4] + c2[4];
            log.Append(name + ": hostHit=" + hostTold + " toldHere=" + told + " toldAmount=" + toldAmount.ToString("F1") + " meleeClaims(sent c1/c2)=" + c1[1] + "/" + c2[1] + " host(applied/rejected)=" + hostApplied + "/" + hostRejected + " contactLungeClaims=" + contactClaims + " lunge(host tried/opened; watched c1/c2)=" + h[5] + "/" + h[6] + "; " + c1[7] + "/" + c2[7] + " walked=" + (high - low).ToString("F1") + FaultText() + "; ");
            float walkMedian = walkSpeeds.Count == 0 ? 0f : walkSpeeds.OrderBy(x => x).ElementAt(walkSpeeds.Count / 2), dashP90 = dashSpeeds.Count == 0 ? 0f : dashSpeeds.OrderBy(x => x).ElementAt((int)(dashSpeeds.Count * .9));
            if (dash) log.Append(" dash(pressed/started)=" + dashesPressed + "/" + dashesStarted + ";");
            log.Append(" trace[" + trace + " end=" + endStamp + "] ");
            if (dash && name == "client1" && (dashesPressed < 5 || dashesStarted < 3)) throw new Exception("client1 did not really dash " + log);
            // What this machine drew against the host's own: the same place, and for a jump the body there and high enough.
            void Compare(string file, string what)
            {
                double[][] Blows(string who) => File.ReadAllText(Path.Combine(folder, who + file)).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
                var made = Blows("host"); var drawn = Blows(name); int matched = 0; double worstPlace = 0, worstBody = 0, lowest = 99;
                foreach (var blow in drawn)
                {
                    var truth = made.Where(x => Math.Abs(x[0] - blow[0]) < 1.0).OrderBy(x => Math.Abs(x[0] - blow[0])).FirstOrDefault(); if (truth == null) continue;
                    matched++; worstPlace = Math.Max(worstPlace, Math.Sqrt((truth[1] - blow[1]) * (truth[1] - blow[1]) + (truth[2] - blow[2]) * (truth[2] - blow[2]))); worstBody = Math.Max(worstBody, blow[3]); lowest = Math.Min(lowest, blow[4]);
                }
                log.Append(name + " " + what + " host/here/matched=" + made.Length + "/" + drawn.Length + "/" + matched + " worst place off=" + worstPlace.ToString("0.000") + "m body from the blow=" + worstBody.ToString("0.00") + "m lowest jump=" + lowest.ToString("0.00") + "m; ");
                if (matched < 1) throw new Exception("this machine drew none of the host's " + what + " " + log);
                if (worstPlace > .05) throw new Exception("one of the " + what + " fell somewhere else here " + log);
                if (worstBody > .6 || lowest < .6) throw new Exception("the body did not jump to one of the " + what + " here " + log);
            }
            if (blessed && character.EndsWith("starforger")) Compare(".blows", "last hammers");
            if (blessed && character.EndsWith("starchanter")) { Compare(".blows", "jumps"); Compare(".forks", "ringing forks"); }
            if (blessed && character.EndsWith("starreaper")) { Compare(".blows", "cut discs"); Compare(".trails", "rushes"); }
            bool web = blessed && character.EndsWith("starweaver");
            if (web)
            {
                double[][] Threads(string who) => File.ReadAllText(Path.Combine(folder, who + ".threads")).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
                var made = Threads("host"); var here = Threads(name); int matched = 0, snapped = 0; double worst = 0, late = 0, lateSnap = 0;
                foreach (var thread in here)
                {
                    var truth = made.Where(x => Math.Abs(x[0] - thread[0]) < 1.0).OrderBy(x => Enumerable.Range(1, 4).Sum(i => Math.Abs(x[i] - thread[i]))).FirstOrDefault(); if (truth == null) continue;
                    matched++; worst = Math.Max(worst, Enumerable.Range(1, 4).Max(i => Math.Abs(truth[i] - thread[i]))); late = Math.Max(late, Math.Abs(thread[0] - truth[0]));
                    if (truth[5] > 0 && thread[5] > 0) { snapped++; lateSnap = Math.Max(lateSnap, Math.Abs(thread[5] - truth[5])); }
                }
                log.Append(name + " threads host/here/matched/snapped=" + made.Length + "/" + here.Length + "/" + matched + "/" + snapped + " worst end off=" + worst.ToString("0.000") + "m laid apart=" + late.ToString("0.00") + "s snapped apart=" + lateSnap.ToString("0.00") + "s; ");
                if (matched < 6 || snapped < 6) throw new Exception("this machine saw too few of the host's threads " + log);
                if (matched < here.Length || worst > .05) throw new Exception("a thread lies somewhere else here " + log);
                if (lateSnap > .4) throw new Exception("a thread snapped at another moment here " + log);
                if (host)
                {
// The one book of claims counts every kind together, so what hurt a guest is told apart by its moment: with a snap, or while needles were flying.
                    var onGuests = everyHit.Where(x => guestIds.Contains(x.Target)).ToArray(); bool Snap(double at) => made.Any(x => x[5] > 0 && at > x[5] - .1 && at < x[5] + .6);
                    int byThreads = onGuests.Count(x => Snap(x.At)), byNeedles = onGuests.Count(x => !Snap(x.At) && made.Any(m => x.At > m[0] && x.At < m[0] + 2.1));
                    log.Append("hits on the guests: with a snap=" + byThreads + " while needles flew=" + byNeedles + " of " + onGuests.Length + "; "); if (byThreads < 1 || byNeedles < 1) throw new Exception("the guests were not hurt by both the needles and the threads " + log);
                }
            }
            if (hostTold < 1 && !dash && !needContact) throw new Exception("the monster never hurt the player in " + seconds + " s " + log);
            if (hostApplied < 1 && !web) throw new Exception("the host took no melee claim " + log);
            if (needContact && contactClaims < 1) throw new Exception("no player claimed a lunge (contact door) in " + seconds + " s " + log);
            if (hostApplied + hostRejected > clientSent) throw new Exception("the host judged more melee claims than the clients sent " + log);
            // `e1` is client1's player on EVERY machine (PNSkillPlayChecks hands each machine the same two entities), so all three count the hits on that one player. The machines stop watching at slightly different moments
            // and an event needs a trip to arrive, so the comparison uses time stamps (one PC, one clock): every hit the host made on him up to 1 s before the earliest stop must have been heard here by that stop, and this
            // machine has heard of no hit the host did not make.
            double[] Stamps(string who, out double end) { var parts = File.ReadAllText(Path.Combine(folder, who + ".stamps")).Split(';'); end = double.Parse(parts[0]); return parts[1].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(double.Parse).ToArray(); }
            var hostStamps = Stamps("host", out var hostEnd); Stamps("client1", out var end1); Stamps("client2", out var end2); var mine = Stamps(name, out _);
            double stop = Math.Min(hostEnd, Math.Min(end1, end2)), cut = stop - 1.0;
            int hostMade = hostStamps.Count(x => x <= cut), heardHere = mine.Count(x => x <= stop), hostByStop = hostStamps.Count(x => x <= stop);
            log.Append(" hits(host made by cut/heard here by stop/host by stop)=" + hostMade + "/" + heardHere + "/" + hostByStop + "; ");
            if (heardHere < hostMade) throw new Exception("this machine heard of " + heardHere + " hits but the host had made " + hostMade + " by the time every machine was still watching " + log);
            if (heardHere > hostByStop) throw new Exception("this machine heard of " + heardHere + " hits but the host made only " + hostByStop + " " + log);
            if (host) log.Append(ReconcileClaims(damageBy, claimsAtEnd, log) + "; ");
            if (host) log.Append(PNReportOvershoot.Summary() + "; ");
            if (host && dash) log.Append(" dasher" + PNReportOvershoot.Summary(long.Parse(File.ReadAllText(Path.Combine(folder, "client1.id")))) + "; ");
            if (name == "client1" && (high - low).magnitude < .5f) throw new Exception("client1 did not move " + log);
        }

        // O7: the enemy's own AI casts; the host counts the Actions it announced, each other machine counts the ones it replayed on ITS copy of that enemy (and the cast channel's bytes are logged for the budget).
        private static IEnumerator StrikeBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; int announced = 0; PNSkill watched = null;
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starkeeper", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:strike", EntityKey = "", Position = e1.transform.position + new Vector3(5f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the Starkeeper");
            }
            yield return Wait(() => UnityEngine.Object.FindObjectsByType<PNSkill>().Any(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady && x.name.Contains("tarkeeper")), "the Starkeeper exists");
            watched = UnityEngine.Object.FindObjectsByType<PNSkill>().First(x => x.gameObject.layer == PNLayers.Enemy && x.IsReady && x.name.Contains("tarkeeper"));
            long publishedBefore = watched.ActionRunsPublished; // the runs go through the Action stream
            var manager = (PNNetworkManager)NetworkManager.singleton;
            int played = 0, viewPlayed = 0, widest = 0; double until = Time.realtimeSinceStartupAsDouble + 25;
            var seenByKeeper = new Dictionary<int, int>(); var viewedAll = new HashSet<string>();
            try
            {
                while (Time.realtimeSinceStartupAsDouble < until)
                {
                    foreach (var keeper in UnityEngine.Object.FindObjectsByType<PNSkill>()) if (keeper != null && keeper.gameObject.layer == PNLayers.Enemy && keeper.name.Contains("tarkeeper")) { seenByKeeper[keeper.GetEntityId().GetHashCode()] = keeper.ViewedBySkill.Values.Sum(); foreach (var k in keeper.ViewedKeys) viewedAll.Add(k); }
                    played = seenByKeeper.Values.Sum();
                    if (watched != null && host) announced = Math.Max(announced, (int)(watched.ActionRunsPublished - publishedBefore));
                    yield return null;
                }
            }
            finally { }
            if (host) { File.WriteAllText(Path.Combine(folder, "host.announced"), announced.ToString()); Mark(folder, "host-strikes"); }
            yield return Wait(() => Has("host-strikes"), "host strikes");
            int hostCasts = int.Parse(File.ReadAllText(Path.Combine(folder, "host.announced")));
            log.Append(name + ": starkeeperSweeps(host announced)=" + hostCasts + " replayedHere=" + played + " dropped=" + viewPlayed + " instances=" + seenByKeeper.Count + " viewed=[" + string.Join(",", viewedAll) + "]; ");
            if (hostCasts < 1) throw new Exception("the Starkeeper never swept " + log);
            if (!host && played < 1) throw new Exception("this machine replayed no strike although the host announced " + hostCasts + " " + log);
        }

        private static IEnumerator SlowBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starkeeper", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:slow", EntityKey = "", Position = e1.transform.position + new Vector3(4f, 0, 0) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the Starkeeper");
            }
            double begin = Time.realtimeSinceStartupAsDouble, until = begin + 50; bool slowed = false; float hostScale = 1f;
            double actionStart = -1, streamStart = -1; bool actionOpen = false, streamOpen = false; bool slowAtStart = false; float scaleAtStart = 1f;
            var rows = new List<string>(); var leftovers = new HashSet<int>(); bool first = true;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                double t = Time.realtimeSinceStartupAsDouble - begin;
                PNSkill keeper = null;
                foreach (var skill in UnityEngine.Object.FindObjectsByType<PNSkill>())
                {
                    if (skill == null || skill.gameObject.layer != PNLayers.Enemy || !skill.name.Contains("tarkeeper")) continue;
                    if (first) leftovers.Add(skill.GetHashCode());
                    if (!leftovers.Contains(skill.GetHashCode())) keeper = skill;
                }
                first = false;
                if (host && !slowed && t > 15 && keeper != null)
                {
                    var clock = keeper.GetComponent<EveEngine.EveTimeScale>();
                    if (clock != null) { clock.AddTimedModifier(EveId.Parse("test:slow"), EveEngine.EveTimeModifierKind.Scale, -0.8f, 60f); slowed = true; File.WriteAllText(Path.Combine(folder, "slow-on"), t.ToString("0.0")); }
                }
                if (keeper != null)
                {
                    var clock = keeper.GetComponent<EveEngine.EveTimeScale>(); float scale = clock != null ? clock.Scale : -1f; if (host) hostScale = scale;
                    bool action = keeper.ObservedViewCount > 0, stream = keeper.ObservedViewCount > 0;
                    if (!host)
                    {
                        if (action && !actionOpen) { actionOpen = true; actionStart = t; slowAtStart = Has("slow-on"); scaleAtStart = scale; }
                        if (stream && !streamOpen) { streamOpen = true; streamStart = t; }
                        if (!action && actionOpen) { actionOpen = false; rows.Add((slowAtStart ? "SLOW" : "norm") + " action=" + (t - actionStart).ToString("0.00") + "s"); actionStart = -1; }
                        if (!stream && streamOpen) { streamOpen = false; rows.Add((slowAtStart ? "SLOW" : "norm") + " streamListed=" + (t - streamStart).ToString("0.00") + "s localScale=" + scaleAtStart.ToString("0.00")); }
                    }
                }
                yield return null;
            }
            if (host) { File.WriteAllText(Path.Combine(folder, "host.slow"), "hostScale=" + hostScale.ToString("0.00") + " slowed=" + slowed); Mark(folder, "host-slow"); }
            yield return Wait(() => Has("host-slow"), "host slow");
            log.Append(name + " slow: " + File.ReadAllText(Path.Combine(folder, "host.slow")) + " rows[" + string.Join(" | ", rows) + "]; ");
            if (host && !slowed) throw new Exception("the host never slowed the Starkeeper " + log);
            if (!host && rows.Count == 0) throw new Exception("this machine saw no sweep " + log);
        }

        private static IEnumerator StrikeAllBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var characters = new[] { "project_n:starkeeper", "project_n:starforger", "project_n:starreaper", "project_n:starweaver", "project_n:starchanter", "project_n:starherald" };
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                for (int i = 0; i < characters.Length; i++)
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = characters[i], World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:strikeall" + i, EntityKey = "", Position = e1.transform.position + new Vector3((characters[i] == "project_n:starreaper" ? 1.2f : 4f + (i % 3) * 1.5f), 0, (i / 3 - 0.5f) * 3f) };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused " + characters[i]);
                }
            }
            var published = new Dictionary<(int, string), int>(); var replayed = new Dictionary<(int, string), int>(); var dropped = new Dictionary<(int, string), int>();
            var manager = (PNNetworkManager)NetworkManager.singleton; long packets0 = manager.ActionPacketsSent, bytes0 = manager.ActionBytesSent;
            var shotsFolder = Path.Combine(folder, "shots"); if (!host) Directory.CreateDirectory(shotsFolder);
            var shotCounts = new Dictionary<string, int>(); var shotSeen = new Dictionary<(int, string), int>(); var shotDue = new List<(double due, PNSkill skill, string id)>();
            var names = new SortedSet<string>(); var hurt = new HashSet<int>(); var instances = new Dictionary<int, string>(); var leftovers = new HashSet<int>(); bool firstFrameDone = false; var bytesSeen = new Dictionary<(int, string), long>(); var rowsSeen = new Dictionary<(int, string), int>(); var trace = new Dictionary<int, double[]>(); var traceInfo = new Dictionary<int, string>(); double nextPull = 0; bool pulled = false;
            double until = Time.realtimeSinceStartupAsDouble + 40;
            while (Time.realtimeSinceStartupAsDouble < until)
            {
                for (int d = shotDue.Count - 1; d >= 0; d--)
                {
                    if (Time.realtimeSinceStartupAsDouble < shotDue[d].due) continue;
                    var due = shotDue[d]; shotDue.RemoveAt(d);
                    if (due.skill == null) continue;
                    shotCounts.TryGetValue(due.id, out int taken); if (taken >= 2) continue; shotCounts[due.id] = taken + 1;
                    Texture2D texture = null;
                    try { texture = ShotFrame(due.skill.transform, e1.transform); File.WriteAllBytes(Path.Combine(shotsFolder, name + "_" + due.skill.name.Replace("(Clone)", "").Replace(' ', '_') + "_" + due.id.Replace("project_n:", "") + "_" + (taken + 1) + ".png"), texture.EncodeToPNG()); }
                    catch (Exception e) { log.Append("shot failed " + e.Message + "; "); }
                    finally { if (texture != null) UnityEngine.Object.Destroy(texture); }
                }
                foreach (var skill in UnityEngine.Object.FindObjectsByType<PNSkill>())
                {
                    if (skill == null || skill.gameObject.layer != PNLayers.Enemy) continue;
                    int id = skill.GetHashCode();
                    if (!firstFrameDone) leftovers.Add(id); // enemies of an earlier phase that are still listed in the first frame: not this scenario's
                    if (leftovers.Contains(id)) continue;
                    names.Add(skill.name.Replace("(Clone)", ""));
                    if (host && skill.ActionPublication != null) { foreach (var pair in skill.ActionPublication.EmittedBytes) bytesSeen[(id, pair.Key)] = Math.Max(bytesSeen.TryGetValue((id, pair.Key), out long bb) ? bb : 0, pair.Value); foreach (var pair in skill.ActionPublication.EmittedRows) rowsSeen[(id, pair.Key)] = Math.Max(rowsSeen.TryGetValue((id, pair.Key), out int rr) ? rr : 0, pair.Value); }
                    if (host && skill.name.Contains("tarreaper") && Time.realtimeSinceStartupAsDouble > nextPull) { pulled = true; skill.transform.position = e1.transform.position + new Vector3(1f, 0f, 0f); }
                    double nowT = Time.realtimeSinceStartupAsDouble - (until - 40);
                    if (!trace.TryGetValue(id, out var life)) { var ni = skill.GetComponentInParent<NetworkIdentity>(); life = new[] { nowT, nowT }; trace[id] = life; traceInfo[id] = skill.name.Replace("(Clone)", "") + " net=" + (ni != null ? ni.netId.ToString() : "none") + " root=" + skill.transform.root.name + " pos=" + skill.transform.position.ToString("0.0") + " born=" + nowT.ToString("0.00") + " comps=" + string.Join("+", skill.GetComponents<Component>().Select(c => c.GetType().Name).Where(c => c.StartsWith("PNEnemy") || c.Contains("Identity") || c.Contains("Loader")).Take(6)); }
                    life[1] = nowT;
                    instances[id] = skill.name.Replace("(Clone)", "") + "@" + nowT.ToString("0") + "s";
                    if (host && skill.name.Contains("tarchanter") && hurt.Add(id)) { var stat = skill.GetComponent<PNStat>(); if (stat != null) stat.SetCurrent(PNContentIds.Health, stat.GetMax(PNContentIds.Health) * .5d); }
                    if (!host) foreach (var pair in skill.ViewedBySkill) { shotSeen.TryGetValue((id, pair.Key), out int before); if (pair.Value > before) { shotSeen[(id, pair.Key)] = pair.Value; shotDue.Add((Time.realtimeSinceStartupAsDouble + .2d, skill, pair.Key)); } }
                    foreach (var pair in skill.PublishedBySkill) published[(id, pair.Key)] = pair.Value;
                    foreach (var pair in skill.ViewedBySkill) replayed[(id, pair.Key)] = pair.Value;     // PV6: a run drawn by its view counts as seen
                }
                firstFrameDone = true;
                if (pulled) { pulled = false; nextPull = Time.realtimeSinceStartupAsDouble + 3d; }
                yield return null;
            }
            Dictionary<string, int> Sum(Dictionary<(int, string), int> table) { var total = new Dictionary<string, int>(); foreach (var pair in table) { total.TryGetValue(pair.Key.Item2, out int n); total[pair.Key.Item2] = n + pair.Value; } return total; }
            string Show(Dictionary<string, int> table) => string.Join(",", table.OrderBy(x => x.Key).Select(x => x.Key.Replace("project_n:", "") + "=" + x.Value));
            var hostTable = Sum(published);
            var publishedKeys = new List<string>(); var replayedKeys = new List<string>();
            foreach (var skill in UnityEngine.Object.FindObjectsByType<PNSkill>()) { if (skill == null || skill.gameObject.layer != PNLayers.Enemy) continue; publishedKeys.AddRange(skill.PublishedKeys); replayedKeys.AddRange(skill.ViewedKeys); }
            if (host)
            {
                var byData = new SortedDictionary<string, long>(); var rowsByData = new SortedDictionary<string, int>();
                foreach (var pair in bytesSeen) { byData.TryGetValue(pair.Key.Item2, out long v); byData[pair.Key.Item2] = v + pair.Value; }
                foreach (var pair in rowsSeen) { rowsByData.TryGetValue(pair.Key.Item2, out int v); rowsByData[pair.Key.Item2] = v + pair.Value; }
                log.Append("rowBytes{" + string.Join(",", byData.Select(x => x.Key.Replace("project_n:", "") + "=" + x.Value + "B/" + rowsByData[x.Key] + "r")) + "}; ");
            }
            if (host) { File.WriteAllText(Path.Combine(folder, "host.published"), Show(hostTable)); File.WriteAllLines(Path.Combine(folder, "host.keys"), publishedKeys); Mark(folder, "host-strikes-all"); }
            yield return Wait(() => Has("host-strikes-all"), "host strikes");
            var seen = Sum(replayed); var lost = Sum(dropped);
            log.Append(name + ": published{" + File.ReadAllText(Path.Combine(folder, "host.published")) + "} replayed{" + Show(seen) + "} dropped{" + Show(lost) + "}; ");
            log.Append(name + " actionStream: packets=" + (manager.ActionPacketsSent - packets0) + " bytes~=" + (manager.ActionBytesSent - bytes0) + " over 40 s; enemiesSeen=" + string.Join("/", names) + "; ");
            if (!host)
            {
                var hostKeys = File.ReadAllLines(Path.Combine(folder, "host.keys")); var mine = new HashSet<string>(replayedKeys);
                var missing = hostKeys.Where(k => !mine.Contains(k)).ToList();
                log.Append(name + " lives=" + string.Join(" | ", trace.OrderBy(t => t.Value[0]).Select(t => traceInfo[t.Key] + " seen " + t.Value[0].ToString("0.00") + ".." + t.Value[1].ToString("0.00"))) + "; ");
                log.Append(name + " instances(last seen s)=" + string.Join("|", instances.Select(x => x.Value + "#" + replayed.Where(r => r.Key.Item1 == x.Key).Sum(r => r.Value))) + "; seenKeys=" + string.Join(",", UnityEngine.Object.FindObjectsByType<PNSkill>().Where(k => k != null && k.gameObject.layer == PNLayers.Enemy).SelectMany(k => k.ViewedKeys).Where(k => k.EndsWith("star_sweep")).Take(40)) + "; ");
                log.Append(name + " keys: host=" + hostKeys.Length + " replayedHere=" + replayedKeys.Count + " missing=[" + string.Join(",", missing) + "] extra=" + replayedKeys.Count(k => !hostKeys.Contains(k)) + "; ");
            }
            if (hostTable.Count == 0 && host) throw new Exception("no enemy published an Action " + log);
            if (!host && lost.Count > 0) throw new Exception("this machine dropped replays " + log);
            if (!host && seen.Count == 0) throw new Exception("this machine replayed nothing " + log);
        }

        private static IEnumerator CrownBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; var sidusId = EveId.Parse("project_n:sidus_star");
            var characters = new[] { "project_n:starherald", "project_n:starchanter", "project_n:starkeeper" };
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                for (int i = 0; i < characters.Length; i++)
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = characters[i], World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:crown" + i, EntityKey = "", Position = e1.transform.position + new Vector3(5f + i * 1.5f, 0, (i - 1) * 1.5f) };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused " + characters[i]);
                }
            }
            MeshRenderer[] Crowns() => UnityEngine.Object.FindObjectsByType<MeshRenderer>().Where(r => r != null && r.name == "Sidus crown" && r.enabled).ToArray();
            PNEnemyStat[] Roomed() => UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Where(x => PNOverheadSpace.HeightOf(x.gameObject) > 0).ToArray();
            int Endings() => UnityEngine.Object.FindObjectsByType<MeshRenderer>().Count(r => r != null && r.name == "Sidus crown ending" && r.enabled);
            // The size of the blessed (body_scale +20%): every machine glides its own copy, capsule and picture; the sizes seen on the way are kept to show that it did not jump.
            var seenSizes = new System.Collections.Generic.HashSet<int>(); float tallest = 1f;
            void WatchSizes() { foreach (var x in UnityEngine.Object.FindObjectsByType<PNEnemyStat>()) { float s = PNBodyScale.Of(x); tallest = Mathf.Max(tallest, s); if (s > 1.01f && s < 1.19f) seenSizes.Add(Mathf.RoundToInt(s * 1000)); } }
            // With --pn-content-test the entry world is the test arena, which has a Starherald and blessed monsters of its own: with latency a guest still holds them when the run already plays. Wait until they are gone.
            yield return Wait(() =>
            {
                var here = e1.GetComponent<EveEntityIdentity>().World; var all = UnityEngine.Object.FindObjectsByType<PNEnemyStat>();
                return all.Length == characters.Length && all.All(x => x.GetComponent<EveEntityIdentity>().World == here);
            }, "only the three monsters of this scenario", 20, () => UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Length + " monsters");
            yield return Wait(() => { WatchSizes(); return Crowns().Length >= 2; }, "two crowns", 40, () => "crowns=" + Crowns().Length + " roomed=" + Roomed().Length);
            for (double grown = Time.realtimeSinceStartupAsDouble + 1; Time.realtimeSinceStartupAsDouble < grown;) { WatchSizes(); yield return null; }
            var roomed = Roomed(); int crowns = Crowns().Length;
            log.Append(name + " crowns=" + crowns + " roomed=" + string.Join("/", roomed.Select(x => x.CharacterDefinitionId.ToString().Replace("project_n:", "") + "@" + PNOverheadSpace.HeightOf(x.gameObject).ToString("0.00"))) + " gpu=" + SystemInfo.graphicsDeviceType + "; ");
            if (crowns != roomed.Length || roomed.Any(x => Math.Abs(PNOverheadSpace.HeightOf(x.gameObject) - PNSidusCrownTimeline.Reserve) > 1e-4f)) throw new Exception("each crown reserves its room " + log);
            if (roomed.Any(x => x.CharacterDefinitionId.ToString() == "project_n:starherald")) throw new Exception("the Starherald wears a crown " + log);
            string Sizes(System.Collections.Generic.IEnumerable<PNEnemyStat> of) => string.Join("/", of.Where(x => x != null).Select(x => x.CharacterDefinitionId.ToString().Replace("project_n:", "") + ":" + PNBodyScale.Of(x).ToString("0.000")));
            // A body at `size`: the shown factor, the puppet about its feet and the capsule against the build's own.
            bool Sized(Component x, float size)
            {
                var actor = x.GetComponent<PNVisualBody>()?.Actor; var capsule = x.GetComponent<CapsuleCollider>();
                return Mathf.Abs(PNBodyScale.Of(x) - size) < 2e-3f && x.transform.localScale == Vector3.one && (actor == null || Mathf.Abs(actor.transform.localScale.x - size) < 2e-3f && Mathf.Abs(capsule.height - Mathf.Max(actor.CapsuleHeight, actor.CapsuleRadius * 2f) * size) < 2e-3f);
            }
            log.Append("sizes " + Sizes(UnityEngine.Object.FindObjectsByType<PNEnemyStat>()) + " on the way " + seenSizes.Count + " tallest " + tallest.ToString("0.000") + "; ");
            if (roomed.Any(x => !Sized(x, 1.2f)) || UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Any(x => x.CharacterDefinitionId.ToString() == "project_n:starherald" && !Sized(x, 1f))) throw new Exception("the blessed are 1.2 times their size and the Starherald is not " + log);
            if (seenSizes.Count < 3 || tallest > 1.25f) throw new Exception("they grow into it " + log);
            var shots = Path.Combine(folder, "shots"); Directory.CreateDirectory(shots);
            Texture2D texture = null;
            try { texture = ShotFrame(roomed[0].transform, e1.transform); File.WriteAllBytes(Path.Combine(shots, name + "_crown.png"), texture.EncodeToPNG()); }
            catch (Exception e) { log.Append("shot failed " + e.Message + "; "); }
            finally { if (texture != null) UnityEngine.Object.Destroy(texture); }
            Mark(folder, name + "-crown");
            // ---- a player and a summon take the same tag (nothing in the game gives it to them yet): the host puts it on client1's body and on a body in the summon role ----
            var size = EveId.Parse("test:body_size"); PNStat Summoned() => UnityEngine.Object.FindObjectsByType<PNStat>().FirstOrDefault(x => x.GetComponent<PNEntityRole>()?.Entity == "project_n:summon");
            PNPlayerStat Mine() => e1.GetComponent<PNPlayerStat>(); PNStat summoned = null;
            if (host)
            {
                yield return Wait(() => Has("client1-crown") && Has("client2-crown"), "every machine drew the crowns");
                var world = PNLocalWorldContext.Current.World;
                var asked = new PNEntityRequest { Entity = "project_n:summon", Template = "project_n:summon", Character = "project_n:starkeeper", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:sized", EntityKey = "", Position = e1.transform.position + new Vector3(-4f, 0, 2f) };
                if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(asked, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the summon");
                yield return Wait(() => Summoned() != null && Summoned().IsReady, "the summon", 20); summoned = Summoned();
                Mine().SetSource(size, new[] { new EveStatModifier(PNContentIds.BodyScale, .3, 1) }); summoned.SetSource(size, new[] { new EveStatModifier(PNContentIds.BodyScale, .5, 1) });
            }
            yield return Wait(() => (summoned = Summoned()) != null && Sized(summoned, 1.5f) && Sized(e1, 1.3f), "client1 at 1.3 and the summon at 1.5", 30, () => "client1=" + PNBodyScale.Of(e1).ToString("0.000") + " summon=" + (summoned != null ? PNBodyScale.Of(summoned).ToString("0.000") : "none"));
            float feet = e1.GetComponent<CapsuleCollider>().bounds.min.y; Mark(folder, name + "-sized");
            if (host) { yield return Wait(() => Has("client1-sized") && Has("client2-sized"), "every machine sized them"); Mine().RemoveSource(size); summoned.RemoveSource(size); }
            yield return Wait(() => Sized(e1, 1f) && Sized(summoned, 1f), "both back to their own size", 30);
            float back = e1.GetComponent<CapsuleCollider>().bounds.min.y; log.Append("client1 1.3 and summon 1.5 and back, feet moved " + (back - feet).ToString("0.0000") + "; ");
            if (Mathf.Abs(back - feet) > .02f) throw new Exception("a player that grows keeps its feet on the ground " + log);
            Mark(folder, name + "-unsized");
            if (host)
            {
                yield return Wait(() => Has("client1-unsized") && Has("client2-unsized"), "every machine gave the sizes back");
                foreach (var stat in UnityEngine.Object.FindObjectsByType<PNEnemyStat>()) stat.GetComponent<PNBuffManager>()?.Buffs.RemoveMatching(x => x.Id == sidusId, PNBuffEndReason.Dispelled);
                Mark(folder, "host-dispel");
            }
            else yield return Wait(() => Has("host-dispel"), "host dispel");
            var watched = roomed.Where(x => x != null).ToArray(); int mostEndings = 0; double until = Time.realtimeSinceStartupAsDouble + 3; bool shot = false; double firstEnding = -1;
            while (Time.realtimeSinceStartupAsDouble < until && (watched.Any(x => x != null && PNOverheadSpace.HeightOf(x.gameObject) > 0) || mostEndings == 0 || !shot && firstEnding >= 0))
            {
                int n = Endings(); mostEndings = Math.Max(mostEndings, n);
                if (n > 0 && firstEnding < 0) firstEnding = Time.realtimeSinceStartupAsDouble;
                if (firstEnding >= 0 && Time.realtimeSinceStartupAsDouble - firstEnding >= .1 && !shot) { shot = true; /* 0.1 s in: the first frame of the shatter draws almost nothing */ try { texture = ShotFrame(watched[0].transform, e1.transform); File.WriteAllBytes(Path.Combine(shots, name + "_shatter.png"), texture.EncodeToPNG()); } catch (Exception e) { log.Append("shot failed " + e.Message + "; "); } finally { if (texture != null) UnityEngine.Object.Destroy(texture); texture = null; } }
                yield return null;
            }
            bool gpu = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
            log.Append(name + " after dispel: endings=" + mostEndings + " roomLeft=" + watched.Count(x => x != null && PNOverheadSpace.HeightOf(x.gameObject) > 0) + "; ");
            if (watched.Any(x => x != null && PNOverheadSpace.HeightOf(x.gameObject) > 0)) throw new Exception("the room is returned after the dispel " + log);
            if (gpu && mostEndings == 0) throw new Exception("the dispel draws the shatter " + log);
            yield return Wait(() => watched.All(x => x == null || Sized(x, 1f)), "the dispelled are back to their own size", 5, () => Sizes(watched));
            log.Append("sizes after the dispel " + Sizes(watched) + "; ");
            Mark(folder, name + "-done");
            yield return Wait(() => Has("host-done") && Has("client1-done") && Has("client2-done"), "all done");
        }

        private static IEnumerator PresenceBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host"; bool gpu = SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
            if (host)
            {
                var world = PNLocalWorldContext.Current.World;
                for (int i = 0; i < 2; i++)
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starweaver", World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "objectsync:presence" + i, EntityKey = "", Position = e1.transform.position + new Vector3(5f + i * 2f, 0, (i - .5f) * 2f), UseEntrance = true };
                    if (PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)) == null) throw new Exception("the host refused the Starweaver");
                }
            }
            PNEntityPresence[] Mine() => PNEntityPresence.Live.Where(p => p != null && p.Configured && p.GetComponent<PNStat>() != null && p.GetComponent<PNStat>().CharacterDefinitionId == "project_n:starweaver").ToArray();
            var phases = new HashSet<PNPresencePhase>(); int mostEntrances = 0, mostExits = 0; bool sawAwait = false, targetableEarly = false;
            // A presence is listed from its Begin, before Load gives it its first phase (the default reads Active): count a phase only once the body is loaded and (on a client) the image has come.
            var left = new HashSet<PNEntityPresence>();
            bool Settled(PNEntityPresence p) => p.GetComponent<PNStat>() != null && p.GetComponent<EveEntityLoader>() != null && p.GetComponent<EveEntityLoader>().IsReady && !p.AwaitingImage;
            void Watch()
            {
                foreach (var p in Mine()) { sawAwait |= p.AwaitingImage; if (!Settled(p)) continue; phases.Add(p.Phase); if (p.Phase != PNPresencePhase.Active) left.Add(p); var stat = p.GetComponent<PNStat>(); if (p.Phase == PNPresencePhase.Arriving && !p.AwaitingImage && !stat.Absent && p.Entrance != null) targetableEarly = true; }
                mostEntrances = Math.Max(mostEntrances, PNPresenceLookSystem.EntrancesDrawn); mostExits = Math.Max(mostExits, PNPresenceLookSystem.ExitsDrawn);
            }
            double until = Time.realtimeSinceStartupAsDouble + 40;
            while (Mine().Length < 2 && Time.realtimeSinceStartupAsDouble < until) { Watch(); yield return null; }
            if (Mine().Length < 2) throw new Exception("two Starweavers with a presence exist " + log);
            // Arrival: until every one acts. A late machine may see it start in Waking, never as an untargetable Active.
            until = Time.realtimeSinceStartupAsDouble + 20;
            while (Mine().Any(p => !left.Contains(p) || p.Phase != PNPresencePhase.Active || p.AwaitingImage) && Time.realtimeSinceStartupAsDouble < until) { Watch(); yield return null; }
            if (Mine().Any(p => p.Phase != PNPresencePhase.Active || !left.Contains(p))) throw new Exception("every Starweaver ends up Active here " + log);
            log.Append(name + " arrival phases=" + string.Join("/", phases.OrderBy(x => x)) + " awaitedImage=" + sawAwait + " stars drawn=" + mostEntrances + "; ");
            if (targetableEarly) throw new Exception("an arriving body was targetable here " + log);
            if (phases.Count == 0 || phases.All(x => x == PNPresencePhase.Active)) throw new Exception("this machine never saw an entrance phase " + log);
            if (gpu && mostEntrances == 0 && phases.Contains(PNPresencePhase.Arriving)) throw new Exception("the falling star is drawn here " + log);
            Mark(folder, name + "-arrived");
            if (host)
            {
                yield return Wait(() => Has("client1-arrived") && Has("client2-arrived"), "every machine saw the arrival");
                foreach (var p in Mine()) { var hurt = p.GetComponent<PNStat>(); hurt.ReceiveDamage(PNCombatSource.Capture(hurt).Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True)); }
                Mark(folder, "host-killed");
            }
            else yield return Wait(() => Has("host-killed"), "host killed the Starweavers");
            var watched = Mine(); phases.Clear(); until = Time.realtimeSinceStartupAsDouble + 12;
            while (Time.realtimeSinceStartupAsDouble < until && (watched.Any(p => p != null && p.isActiveAndEnabled && p.Configured) || mostExits == 0)) { Watch(); yield return null; }
            log.Append(name + " exit phases=" + string.Join("/", phases.OrderBy(x => x)) + " dust drawn=" + mostExits + " left=" + watched.Count(p => p != null && p.isActiveAndEnabled && p.Configured) + "; ");
            if (watched.Any(p => p != null && p.isActiveAndEnabled && p.Configured)) throw new Exception("the dead Starweavers are removed here after their exit " + log);
            if (!phases.Contains(PNPresencePhase.Departing)) throw new Exception("this machine saw the exit play " + log);
            if (gpu && mostExits == 0) throw new Exception("the star dust is drawn here " + log);
            Mark(folder, name + "-done");
            yield return Wait(() => Has("host-done") && Has("client1-done") && Has("client2-done"), "all done");
        }

        // The game camera's picture of one enemy rendered into a texture (the window may be hidden).
        private static Texture2D ShotFrame(Transform subject, Transform focus)
        {
            var cam = Camera.main; if (cam == null) cam = Camera.allCameras.Where(c => c.enabled).OrderByDescending(c => c.depth).FirstOrDefault();
            if (cam == null) throw new Exception("no camera");
            var rt = RenderTexture.GetTemporary(960, 540, 24); var previous = cam.targetTexture; var active = RenderTexture.active; var home = cam.transform.position;
            var shift = subject.position - focus.position; shift.y = 0; cam.transform.position = home + shift; cam.transform.position += cam.transform.forward * Vector3.Distance(cam.transform.position, subject.position) * .6f;
            try
            {
                cam.targetTexture = rt; cam.Render(); RenderTexture.active = rt;
                var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); texture.Apply(); return texture;
            }
            finally { cam.transform.position = home; cam.targetTexture = previous; RenderTexture.active = active; RenderTexture.ReleaseTemporary(rt); }
        }

        private static IEnumerator QuietBody(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            var tally = new System.Collections.Generic.SortedDictionary<string, int>(); var manager = (PNNetworkManager)NetworkManager.singleton;
            Action<PNCombatEvent, bool> count = (e, m) =>
            {
                string layer = "?"; if (EveRegistrySession.Context.Entities.TryGet(new EveEntityId(e.TargetId), out var loader) && loader != null) layer = LayerMask.LayerToName(loader.gameObject.layer) + "/" + loader.gameObject.name;
                var k = e.Kind + " target=" + layer + " source=" + (e.SourceId == 0 ? "none" : "yes") + " applied=" + (e.Applied > 0 ? ">0" : "0") + " tags=" + string.Join("+", e.Tags ?? new string[0]);
                tally[k] = (tally.TryGetValue(k, out var n) ? n : 0) + 1;
            };
            PNCombatEvents.Observed += count; int sent0 = manager.CombatEventsSent, bytes0 = (int)manager.CombatBytesSent;
            yield return new WaitForSecondsRealtime(15f);
            PNCombatEvents.Observed -= count;
            int total = 0; foreach (var pair in tally) total += pair.Value;
            log.Append(name + " quiet: told=" + total + " sent=" + (manager.CombatEventsSent - sent0) + " bytes=" + (manager.CombatBytesSent - bytes0) + " {" + string.Join(" | ", tally.Select(x => x.Key + " x" + x.Value)) + "}; ");
        }

        // O6 on the real wire: the host makes long-lived projectiles, every observer gets a fresh baseline of them, then a flood overflows the host's queue and every observer must still end with the same living set.
        private static IEnumerator O6Body(string folder, string name, PNPlayerMove e1, System.Text.StringBuilder log)
        {
            bool Has(string value) => File.Exists(Path.Combine(folder, value));
            bool host = name == "host";
            var projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, e1.gameObject.scene);
            var manager = (PNNetworkManager)NetworkManager.singleton;
            const int living = 5;
            var handles = new System.Collections.Generic.List<PNProjectileHandle>();
            var scene = e1.gameObject.scene; double madeAt = 0;
            var o6Tally = new System.Collections.Generic.SortedDictionary<string, int>();
            Action<PNCombatEvent, bool> o6Count = (e, m) =>
            {
                string layer = "?"; if (EveRegistrySession.Context.Entities.TryGet(new EveEntityId(e.TargetId), out var loader) && loader != null) layer = LayerMask.LayerToName(loader.gameObject.layer) + "/" + loader.gameObject.name;
                var k = e.Kind + " target=" + layer + " source=" + (e.SourceId == 0 ? "none" : "yes") + " applied=" + (e.Applied > 0 ? ">0" : "0") + " key=" + (e.HitKey == null ? "none" : "yes");
                o6Tally[k] = (o6Tally.TryGetValue(k, out var n) ? n : 0) + 1;
            };
            PNCombatEvents.Observed += o6Count;
            if (host)
            {
                yield return new WaitForSecondsRealtime(2f);
                var source = PNCombatSource.Capture(e1.GetComponent<PNStat>()); var layers = PNTargetLayers.Of(PNLayers.Enemy); var id = EveId.Parse("base:eve_skill_homing");
                for (int i = 0; i < living; i++)
                {
                    var launch = new PNProjectileLaunch(id, new Newtonsoft.Json.Linq.JObject(), source, layers, null, null, .02d, 1d, 30d);
                    var receipt = projectiles.Create(launch, new PNProjectileSpawn(scene, e1.transform.position + new Vector3(0, 0, .3f * i), Vector3.right));
                    if (receipt.Status != PNProjectileStatus.Created) throw new Exception("the host could not make a long-lived projectile (" + receipt.Status + ")");
                    handles.Add(receipt.Handle);
                }
                yield return new WaitForSecondsRealtime(1f);
                if (handles.Count(x => x.IsAlive) != living) throw new Exception("the long-lived projectiles did not live (" + handles.Count(x => x.IsAlive) + " of " + living + ", active " + projectiles.ActiveCount + ")");
                madeAt = Time.realtimeSinceStartupAsDouble; Mark(folder, "o6-made");
            }
            yield return Wait(() => Has("o6-made"), "o6 made");
            if (!host) yield return Wait(() => projectiles.ReplicaCount == living, "this client sees the living set", 20, () => "replicas " + projectiles.ReplicaCount + " snapshot " + projectiles.Snapshot().Count + " baselinesApplied " + manager.ObjectBaselinesApplied);
            if (!host) Mark(folder, name + "-seen");
            int applied0 = manager.ObjectBaselinesApplied, sent0 = manager.ObjectBaselinesSent; long bytes0 = manager.ObjectBytesSent; int records0 = manager.ObjectRecordsSent;
            if (host)
            {
                yield return Wait(() => Has("client1-seen") && Has("client2-seen"), "both clients saw the set");
                applied0 = manager.ObjectBaselinesApplied; sent0 = manager.ObjectBaselinesSent; bytes0 = manager.ObjectBytesSent; records0 = manager.ObjectRecordsSent;
                manager.RebaselineObjects();
                yield return new WaitForSecondsRealtime(3f);
                if (manager.ObjectBaselinesSent < sent0 + 2) throw new Exception("the host sent no fresh baseline to the observers (" + manager.ObjectBaselinesSent + " vs " + sent0 + ")");
                Mark(folder, "o6-rebaselined");
            }
            yield return Wait(() => Has("o6-rebaselined"), "rebaselined");
            if (!host)
            {
                yield return Wait(() => manager.ObjectBaselinesApplied > applied0, "this client applied the fresh baseline");
                if (projectiles.ReplicaCount != living || projectiles.Snapshot().Count != living) throw new Exception("after the fresh baseline this client has " + projectiles.ReplicaCount + " copies / " + projectiles.Snapshot().Count + " projectiles, not " + living);
            }
            // The flood: waves of short-lived projectiles, far more records than the queue holds; the host answers with a baseline and no observer may end with a stray or a missing copy.
            int overflows0 = manager.ObjectOverflows, made = 0;
            if (host)
            {
                var source = PNCombatSource.Capture(e1.GetComponent<PNStat>()); var layers = PNTargetLayers.Of(PNLayers.Enemy); var id = EveId.Parse("base:eve_skill_homing");
                for (int wave = 0; wave < 4; wave++)
                {
                    for (int i = 0; i < 800; i++)
                    {
                        var launch = new PNProjectileLaunch(id, new Newtonsoft.Json.Linq.JObject(), source, layers, null, null, 1d, 1d, .01d);
                        var receipt = projectiles.Create(launch, new PNProjectileSpawn(scene, e1.transform.position + new Vector3(0, 1f, 3f), Vector3.forward));
                        if (receipt.Status == PNProjectileStatus.Created) made++;
                    }
                    yield return null; yield return null; yield return null;
                }
                yield return new WaitForSecondsRealtime(6f);
                if (handles.Count(x => x.IsAlive) != living) throw new Exception("the long-lived projectiles ended on the host before the flood was over (" + handles.Count(x => x.IsAlive) + " of " + living + ", " + (Time.realtimeSinceStartupAsDouble - madeAt) + " s after they were made); the scenario ran too long");
                if (manager.ObjectOverflows <= overflows0) throw new Exception("the flood of " + made + " projectiles never overflowed the queue (queued " + manager.ObjectRecordsQueued + ")");
                Mark(folder, "o6-flooded");
            }
            yield return Wait(() => Has("o6-flooded"), "flooded");
            yield return new WaitForSecondsRealtime(1f);
            if (!host && (projectiles.ReplicaCount != living || projectiles.Snapshot().Count != living)) throw new Exception("after the flood this client has " + projectiles.ReplicaCount + " copies / " + projectiles.Snapshot().Count + " projectiles, not " + living);
            PNCombatEvents.Observed -= o6Count; log.Append(name + " o6 combat tally: {" + string.Join(" | ", o6Tally.Select(x => x.Key + " x" + x.Value)) + "} startup={" + string.Join(" | ", StartupTally.Select(x => x.Key + " x" + x.Value)) + "} sent=" + manager.CombatEventsSent + "; ");
            log.Append(name + ": made=" + made + " overflows=" + (manager.ObjectOverflows - overflows0) + " baselinesSent=" + manager.ObjectBaselinesSent + " baselinesApplied=" + manager.ObjectBaselinesApplied + " bytes=" + (manager.ObjectBytesSent - bytes0) + " records=" + (manager.ObjectRecordsSent - records0) + " packets=" + manager.ObjectPacketsSent + "; ");
            if (host) { foreach (var handle in handles) handle.End(); Mark(folder, "o6-ended"); }
            yield return Wait(() => Has("o6-ended"), "o6 ended");
            if (!host) yield return Wait(() => projectiles.ReplicaCount == 0, "the copies end with the real ones", 15);
        }
    }
}
