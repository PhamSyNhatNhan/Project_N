#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Somebody who lives in a room and walks about in it (Docs/Entity3DPlan.md E3, `-pn-run-flow-scenario=stroll --pn-content-test`): Orlo (or `-pn-stroll-who=boros`) in the shop for ten minutes of game time at four times the speed, with a player who comes,
//     buys, stands on it and goes away, and a monster that must not care.
// VI: Kẻ sống trong phòng và đi lại trong đó: Orlo ở phòng chợ mười phút giờ game, người chơi lại gần, mua đồ, đứng đè lên, đi xa; một con quái không được để ý tới nó.
public sealed partial class PNRunFlowPlayReview
{
    private static void PutPlayer(Vector3 place)
    { var body = Player.GetComponent<Rigidbody>(); place.y = Player.transform.position.y; Player.transform.position = place; body.position = place; body.linearVelocity = Vector3.zero; }
    private IEnumerator Stroll()
    {
        string who = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith("-pn-stroll-who=", StringComparison.Ordinal))?.Substring("-pn-stroll-who=".Length) ?? "orlo";
        var room = Game.Runs.Room; yield return Until("the room's people are there", () => room.Npcs.Count == 3, 20); if (failed) yield break;
        var orlo = room.Npcs.First(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:" + who); var stat = orlo.GetComponent<PNStat>(); var stroll = orlo.GetComponent<PNStrollBehavior>(); var friend = room.Npcs.Select(x => x.GetComponent<PNStrollBehavior>()).First(x => x != null && x != stroll); float apart = 99; var skill = orlo.GetComponent<PNEnemySkill>();
        var picture = orlo.GetComponent<PNVisualBody>().Picture as PNModelActor; var body = orlo.GetComponent<Rigidbody>(); var middle = new Vector3(16, 0, 16); float counter = (float)PNGridWorldController.Find(room.World).Placements.All.Max(x => x.Definition.Settings.Round == null ? 0 : x.Definition.Settings.Round.Radius), own = orlo.GetComponent<CapsuleCollider>().radius;
        Check(picture != null && !picture.Broken && !stat.HasHealth && orlo.gameObject.layer == PNLayers.Npc && orlo.GetComponent<PNEntityRole>().Entity == "project_n:npc", who + " is an npc with a body in 3D, without health, on the layer of its kind"); Check(counter > .5f, "the counter has a round body (" + counter + " m)");
        yield return Until("it has begun to live", () => stroll.Context != null, 10); if (failed) yield break; var home = stroll.Home; home.y = 0;
        PNStrollSettings settings = PNStrollSettings.Parse(EveRegistrySession.Current.Characters.Get(stat.CharacterId).Data);

        // A film for the one who looks at it: the player by the counter, then beside Orlo, then buying.
        string film = System.IO.Path.Combine(output, "film"); System.IO.Directory.CreateDirectory(film); PutPlayer(middle + new Vector3(-1.8f, 0, -.9f)); yield return Seconds(1f); int frame = 0, act = 0;
        for (float began = Time.realtimeSinceStartup, next = began; Time.realtimeSinceStartup - began < 15f;)
        {
            float t = Time.realtimeSinceStartup - began; if (Time.realtimeSinceStartup >= next) { next += .1f; ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(film, frame++.ToString("000") + ".png")); }
            if (act == 0 && t > 5) { act = 1; var beside = body.position + new Vector3(-.75f, 0, -.35f); PutPlayer(beside); }
            if (act == 1 && t > 9) { act = 2; PutPlayer(room.Thing("goods").transform.position + new Vector3(-.3f, 0, -.6f)); var hurt = Player.GetComponent<PNStat>(); hurt.SetCurrent(PNContentIds.Health, hurt.GetMax(PNContentIds.Health) * .5); }
            if (act == 2 && t > 10) { act = 3; Game.Sync.Send(room.Thing("goods").Target, PNInteractable.Command); }
            yield return null;
        }

        // ---- ten minutes ----
        var seen = new Dictionary<string, int>(); string was = null; float nearest = 99, farthest = 0, still = 0, longest = 0, walked = 0; var last = body.position; var states = new SortedSet<string>(StringComparer.Ordinal); float game = 0, comes = 40; int visit = 0; bool dozed = false, greeted = false, glad = false, woke = false;
        PNEnemyNavigationRequest way = null, noted = null; int reports = 0; float asked = 0; var from = Vector3.zero; int told = 0;
        float speed = Time.timeScale; PutPlayer(middle + new Vector3(5.5f, 0, -3.5f));
        while (game < 600 && !failed)
        {
            Time.timeScale = speed * 4; yield return null; game += Time.deltaTime;
            if (skill.Failure != null) { Time.timeScale = speed; Fail("its behavior failed: " + skill.Failure.Message); yield break; }
            var at = body.position; var off = at - middle; off.y = 0; nearest = Mathf.Min(nearest, off.magnitude); var away = at - home; away.y = 0; farthest = Mathf.Max(farthest, away.magnitude); var step = at - last; step.y = 0; last = at; walked += step.magnitude;
            still = step.magnitude > .0005f ? 0 : still + Time.deltaTime; if (stroll.Doing == null) longest = Mathf.Max(longest, still); else still = 0; states.Add(picture.Animator.State); if (stroll.Walk == null && friend.Walk == null) { var gap = friend.transform.position - at; gap.y = 0; apart = Mathf.Min(apart, gap.magnitude); }
            var going = stroll.Walk; if (going != null && going != way) { way = going; asked = game; from = at; } else if (way != null && going == null) { if (way.Status != PNEnemyNavigationStatus.Arrived && told++ < 12) lines.Add("NOTE a walk ended " + way.Status + "/" + way.EndReason + " after " + (game - asked).ToString("0.0") + " s, from " + from + " to " + way.Goal + ", stands at " + at + ", doing " + stroll.Doing + " " + way.Diagnostic); way = null; }
            if (going != null && game - asked > 2.5f && still > 1.5f && noted != going && reports++ < 8)
            {
                noted = going; var move = orlo.GetComponent<PNEnemyMove>(); var to = going.Goal - at; to.y = 0; var shape = orlo.GetComponent<CapsuleCollider>().bounds; var scene = orlo.gameObject.scene.GetPhysicsScene(); var cast = new RaycastHit[16]; var about = new Collider[16];
                int n1 = scene.CapsuleCast(shape.center + Vector3.up * .05f, shape.center - Vector3.up * .05f, .095f, to.normalized, cast, .2f, ~0, QueryTriggerInteraction.Collide), n2 = scene.OverlapSphere(shape.center, .25f, about, ~0, QueryTriggerInteraction.Collide); var person = Player.transform.position - at; person.y = 0;
                lines.Add("NOTE standing on a walk: " + going.Status + ", at " + at.ToString("F4") + " to " + going.Goal.ToString("F3") + " (" + to.magnitude.ToString("F3") + " m), velocity " + body.linearVelocity.ToString("F4") + ", wants " + move.MoveDirection.ToString("F4") + " x " + move.CurrentMoveSpeed + ", asleep " + body.IsSleeping() + ", tries " + going.PathAttempts + ", player " + person.magnitude.ToString("F2") + " m, time " + Time.timeScale
                    + "; ahead " + string.Join(" ", cast.Take(n1).Select(x => x.collider.name + "/" + x.collider.gameObject.layer + "@" + x.distance.ToString("F3"))) + "; about " + string.Join(" ", about.Take(n2).Select(x => x.name + "/" + x.gameObject.layer)));
            }
            string doing = stroll.Doing; if (doing != was) { if (doing != null) { seen[doing] = (seen.TryGetValue(doing, out int n) ? n : 0) + 1; var label = doing.Replace("project_n:" + who + "_", "stroll_"); if (seen[doing] == 1) { Time.timeScale = speed; yield return Seconds(.5f); yield return Shot(label); } } else if (was != null && was.EndsWith("doze", StringComparison.Ordinal) && visit > 0) woke = true; was = doing; }
            dozed |= doing != null && doing.EndsWith("doze", StringComparison.Ordinal); greeted |= doing != null && doing.EndsWith("greet", StringComparison.Ordinal); glad |= doing != null && doing.EndsWith("joy", StringComparison.Ordinal);
            // Every 40 to 60 seconds the player comes over, buys something the first times, and goes away again.
            if (game > comes) { if (visit % 2 == 0) { var side = at - middle; side.y = 0; PutPlayer(middle + side.normalized * (side.magnitude + .7f < 6.5f ? side.magnitude + .7f : side.magnitude - .7f)); comes = game + 12; } else { PutPlayer(middle + new Vector3(5.5f, 0, at.z > middle.z ? -3.5f : 3.5f)); comes = game + 48; } if (visit == 4) { Time.timeScale = speed; yield return Until("it is awake and free", () => stroll.Doing == null, 20); var goods = room.Thing("goods"); PutPlayer(goods.transform.position + Vector3.back * .6f); var buyer = Player.GetComponent<PNStat>(); buyer.SetCurrent(PNContentIds.Health, buyer.GetMax(PNContentIds.Health) * .5); yield return Seconds(.3f); int money = Game.Runs.State.Shards;
                    Game.Sync.Send(goods.Target, PNInteractable.Command); Check(Game.Runs.State.Shards < money, "the player bought something (" + money + " -> " + Game.Runs.State.Shards + ")"); } visit++; }
        }
        Time.timeScale = speed; lines.Add("NOTE ten minutes: " + stroll.Walks + " walks, " + walked.ToString("0") + " m, " + stroll.Blocked + " did not arrive; " + string.Join(", ", seen.Select(x => x.Key + " " + x.Value)) + "; states " + string.Join(",", states));
        Check(stroll.Walks >= 40 && walked > 50, "it walks about for ten minutes (" + stroll.Walks + " walks, " + walked.ToString("0") + " m)"); Check(stroll.Blocked <= stroll.Walks / 20, "and arrives where it wants to (" + stroll.Blocked + " did not)"); Check(longest < settings.RestMost + 6, "it is never stuck (longest without a step or something to do: " + longest.ToString("0.0") + " s)");
        Check(apart > .25f, "the two who stroll never rest in each other (" + apart.ToString("0.00") + " m at the nearest)");
        Check(nearest > counter + own - .03f, "it never walks through the counter (" + nearest.ToString("0.00") + " m from its middle at the nearest)"); Check(farthest < settings.Radius + .6f, "nor farther from its place than it may (" + farthest.ToString("0.0") + " m)");
        Check(seen.Keys.Any(x => x.EndsWith("look", StringComparison.Ordinal)) && dozed && greeted && glad, "it looks round, dozes, greets a player and is glad of a sale"); Check(woke, "somebody coming wakes it"); Check(states.IsSupersetOf(new[] { "idle", "walk", "look", "doze", "greet", "joy" }), "and every one of them is drawn");

        // ---- nobody is in anybody's way ----
        yield return Until("it stands", () => stroll.Doing == null && body.linearVelocity.magnitude < .05f, 20); var stood = body.position; PutPlayer(stood); yield return Seconds(.4f); var moved = Player.transform.position - stood; moved.y = 0; Check(moved.magnitude < .03f, "a player stands in its place without being pushed (" + moved.magnitude.ToString("0.000") + " m)"); yield return Shot("stroll_same_place");
        PutPlayer(middle + new Vector3(5.5f, 0, 3.5f)); EveEntityLoader foe = null; var at2 = body.position + new Vector3(.8f, 0, 0);
        PNEntityHosts.For(Game.Session).TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy", World = room.World, WorldIncarnation = room.World.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "stroll", EntityKey = "", Position = at2 }, null, x => foe = x, error => Debug.LogException(error));
        yield return Until("a monster stands beside it", () => foe != null && foe.IsReady, 15); if (failed) yield break; var enemy = foe.GetComponent<PNStat>();
        Check(!PNTargetSelector.IsAggroEligible(stat) && !PNTargetLayers.Of(PNLayers.Player, PNLayers.Enemy).Contains(orlo.gameObject.layer) && orlo.GetComponent<PNIProjectileHitVolume>() == null, "no monster picks it, no blow or projectile can name its layer");
        var hits = new Collider[16]; int count = orlo.gameObject.scene.GetPhysicsScene().OverlapSphere(body.position, .5f, hits, 1 << PNLayers.Player | 1 << PNLayers.Enemy | 1 << PNLayers.Projectile, QueryTriggerInteraction.Collide); Check(hits.Take(count).All(x => !x.transform.IsChildOf(orlo.transform)), "a blow round it does not find it");
        if (enemy != null) PNEntityHosts.For(Game.Session).Retire(foe);
        // ---- the saved run, opened again in the shop: it begins at its first place, whatever it was doing ----
        Time.timeScale = speed * 4; yield return Until("it is away from where it began", () => { var d = body.position - home; d.y = 0; return d.magnitude > 1.2f; }, 60); Time.timeScale = speed; if (failed) yield break;
        var gone = orlo.gameObject; var before = Game.Runs; Check(PNGameFlow.RestartFromSave(out var why), "the run saved in the shop can be opened again (" + why + ")");
        yield return Until("the run is open again in the shop", () => EveRegistrySession.IsReady && Game != null && !ReferenceEquals(Game.Runs, before) && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && Game.Runs.Room.Npcs.Count == 3, 90); if (failed) yield break;
        room = Game.Runs.Room; orlo = room.Npcs.First(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:" + who); var again = orlo.transform.position - home; again.y = 0; Check(gone == null && again.magnitude < .1f, "and it stands where it first stood (" + again.magnitude.ToString("0.00") + " m off), only once");
        yield return Until("the loading screen is gone", () => !PNGameFlow.Busy, 30); var leaving = orlo.gameObject;
        yield return Until("the gate stands", () => Gates(room).Count > 0 && Gates(room)[0].Available, 15); if (failed) yield break; var gate = Gates(room)[0]; yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
        yield return Until("the run ends", () => Game.Runs.Phase == PNRunPhase.Ended, 30); if (failed) yield break; yield return Seconds(.4f);
        yield return LeaveByButton(); Check(leaving == null || !leaving.activeInHierarchy, "leaving the room takes it away"); Check(FindObjectsByType<PNModelActor>(FindObjectsSortMode.None).Length == 0, "and its picture with it");
    }
}
#endif
