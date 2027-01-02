using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;
using Newtonsoft.Json.Linq;

// EN: Opt-in review of the roguelite run on the real flow, in Play Mode or a Player started from the Hall (Docs/RogueliteFramePlan.md F3-F5):
//       solo start -> lobby -> first room (the lobby is gone, the player is rebuilt in the map world) -> the start switch is the only open object, out of range it does nothing, a peer
//       may not use it, the host in range does -> 3 s countdown -> wave 1 on the navigation mesh -> wave 2 after its delay -> room cleared (reward, kills, gates opened with the kind
//       of room behind each) -> player hurt to half health -> a gate -> a new room: a NEW entity with half health, the old room unloaded, and in a shop or rest room the heal works.
//     The player is walked to each object (the review moves its body) and uses it through the real command `project_n:interact`, the way the list does.
//     Start it with the flag `-pn-run-flow-review` (a Player) or `PNRunFlowPlayReview.Begin()` (Play Mode). Results: Debug log lines starting "RunFlow", <dir>/result.txt and PNG frames
//     when `-pn-run-flow-output=<dir>` is given, and the static `Result` / `Finished`. Not production code.
// VI: Review tùy chọn cho run roguelite trên luồng thật, dùng lệnh tương tác thật (công tắc, cổng, đài/cửa hàng hồi máu) và chụp khung hình.
public sealed partial class PNRunFlowPlayReview : MonoBehaviour
{
    public static string Result { get; private set; } = "";
    public static bool Finished { get; private set; }
    // null = the room-to-room walk; "defeat" = the last player falls; "victory" = clear the run and take the last gate.
    public static string Scenario;
    public static string OutputOverride;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
#if UNITY_EDITOR
        // Editor trigger file `.utmp/RunFlowTrigger.txt`: line 1 = output directory, line 2 = scenario (empty = room walk). The next Play Mode start runs it and deletes the file.
        var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "RunFlowTrigger.txt");
        if (File.Exists(trigger))
        {
            var rows = File.ReadAllLines(trigger); File.Delete(trigger);
            OutputOverride = rows.Length > 0 ? rows[0].Trim() : null; Scenario = rows.Length > 1 && rows[1].Trim().Length > 0 ? rows[1].Trim() : null;
            Begin(); return;
        }
#endif
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-pn-run-flow-review") < 0) return;
        const string flag = "-pn-run-flow-scenario=";
        var named = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(flag, StringComparison.Ordinal));
        if (named != null) Scenario = named.Substring(flag.Length);
        Begin();
    }
    // `seed` replays a known run: seed 1 puts the shop behind the first gate, seed 35 the rest room.
    public static void Begin(ulong? seed = null)
    {
        if (FindAnyObjectByType<PNRunFlowPlayReview>() != null) return;
        Result = ""; Finished = false; PNGameFlow.DebugSeed = seed;
        var host = new GameObject("PNRunFlowPlayReview"); DontDestroyOnLoad(host); host.AddComponent<PNRunFlowPlayReview>();
    }

    private readonly List<string> lines = new List<string>();
    private bool failed;
    private int shot;
    private string output;
    private void Pass(string what) { lines.Add("PASS " + what); Debug.Log("RunFlow PASS " + what); }
    private void Fail(string what) { failed = true; lines.Add("FAIL " + what); Debug.LogError("RunFlow FAIL " + what); }
    private bool Check(bool value, string what) { if (value) Pass(what); else Fail(what); return value; }

    private IEnumerator Until(string what, Func<bool> condition, float seconds)
    {
        float end = Time.realtimeSinceStartup + seconds;
        while (!condition()) { if (Time.realtimeSinceStartup > end) { Fail("timeout: " + what); yield break; } yield return null; }
    }
    private static IEnumerator Seconds(float s) { float until = Time.realtimeSinceStartup + s; while (Time.realtimeSinceStartup < until) yield return null; }
    private IEnumerator Shot(string label)
    {
        yield return new WaitForEndOfFrame();
        var dir = output ?? Path.Combine(Application.temporaryCachePath, "RunFlow"); Directory.CreateDirectory(dir);
        var texture = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(dir, (shot++).ToString("00") + "_" + label + ".png"), texture.EncodeToPNG()); Destroy(texture);
        lines.Add("frame " + Path.Combine(dir, (shot - 1).ToString("00") + "_" + label + ".png"));
    }

    // A frame of what lies around `target`, seen from the game camera's angle and distance (the camera follows the player; the enemies arrive at least 4 m away).
    private IEnumerator ShotAt(string label, Vector3 target)
    {
        yield return new WaitForEndOfFrame();
        var main = PNCameraFacing.ResolveCamera(null, true); var player = Player;
        if (main == null || player == null) yield break;
        var node = new GameObject("RunFlow look camera"); var look = node.AddComponent<Camera>(); look.CopyFrom(main); look.enabled = false;
        node.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().SetRenderer(1);
        node.transform.SetPositionAndRotation(target + (main.transform.position - player.transform.position), main.transform.rotation);
        var rt = new RenderTexture(1280, 720, 24); look.targetTexture = rt; look.Render();
        RenderTexture.active = rt; var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); texture.Apply(); RenderTexture.active = null;
        var dir = output ?? Path.Combine(Application.temporaryCachePath, "RunFlow"); Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, (shot++).ToString("00") + "_" + label + ".png"); File.WriteAllBytes(path, texture.EncodeToPNG()); lines.Add("frame " + path);
        look.targetTexture = null; Destroy(texture); rt.Release(); Destroy(rt); Destroy(node);
    }

    private static PNGameSession Game => FindAnyObjectByType<PNGameSession>();
    private static EveEntityLoader Player => Game.Session.Entities.Snapshot().First(x => x.IsReady && PNEntityRoles.IsPlayer(x));
    private static int Worlds(string definition) => Game.Session.Worlds.Snapshot().Count(x => x.DefinitionId.ToString() == definition && x.State != EveWorldState.Unloading && x.State != EveWorldState.Disposed);
    // The room's objects exist only while they are needed: the thing of its start piece, the gates of its gate piece (none before the clear), and its own things by the point they stand at.
    private static PNInteractable StartItem(PNRoomDirector room) => room.PieceItems.Single();
    private static IReadOnlyList<PNInteractable> Gates(PNRoomDirector room) => room.StartAvailable ? Array.Empty<PNInteractable>() : room.PieceItems;
    private static PNInteractable[] Objects(PNRoomDirector room)
        => Game.Sync.ObjectsOf(room.World.InstanceId, room.World.Incarnation).Select(x => (x.Value as PNWorldObject)?.GetComponent<PNInteractable>()).Where(x => x != null).ToArray();

    // Put the player's body next to an object (the room's floor is flat, so a straight move is enough) and give the scene a moment to settle.
    private IEnumerator WalkTo(PNInteractable item, float side = 0f, float back = 1f)
    {
        var player = Player; var body = player.GetComponent<Rigidbody>();
        var target = item.AnchorPosition + new Vector3(side, 0, -back); target.y = player.transform.position.y;
        player.transform.position = target; if (body != null) { body.position = target; body.linearVelocity = Vector3.zero; }
        yield return Seconds(.4f);
    }

    private void Kill(PNRoomDirector room)
    {
        var source = PNCombatSource.Capture(Player.GetComponent<PNStat>());
        foreach (var enemy in room.Enemies.ToArray())
        {
            var stat = enemy.GetComponent<PNStat>();
            if (stat != null && !stat.IsDead) stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True));
        }
    }

    // Docs/EnemyEntranceExitPlan.md: an enemy can be hit once its entrance reaches Waking.
    private static bool AllPresent(PNRoomDirector room) => room.Enemies.All(e => { var s = e.GetComponent<PNStat>(); return s != null && (s.IsDead || !s.Absent); });

    private bool watchCover; private int uncoveredLobbyFrames;
    private void Update()
    {
        if (!watchCover || Game == null || Game.Session == null) return;
        if (Worlds("project_n:roguelite_lobby") == 0) return;
        var controller = PNTransitionController.Current;
        if (!PNTransitionHandoffHost.Covering && !(controller != null && controller.IsShowing)) uncoveredLobbyFrames++;
    }
    private IEnumerator Start()
    {
        output = OutputOverride ?? Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith("-pn-run-flow-output=", StringComparison.Ordinal))?.Substring("-pn-run-flow-output=".Length);
        // A review never touches the real saved run: it writes to its own folder, removed at the end.
        saveFolder = Path.Combine(Application.temporaryCachePath, "RunFlowSave_" + Guid.NewGuid().ToString("N"));
        saveStore = new PNRunSaveStore(saveFolder); PNRunSaveService.Use(saveStore);
        // Nor the real profile: a run that ends pays stella into the profile, so the review keeps its own (removed at the end).
        profileFolder = Path.Combine(Application.temporaryCachePath, "RunFlowProfile_" + Guid.NewGuid().ToString("N"));
        PNPlayerProfileService.Load(new PNProfileStore(profileFolder)); PNStellaService.ResetStatics(); PNPlayerProfileService.SetLastCharacter(Scenario == "body3d" ? "project_n:gura" : "project_n:eve");   // G13: the Hall player is made when the Hall world is ready (after this), so the fresh profile must name the character the checks expect
        yield return Until("the Hall is up", () => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy, 90);
        if (!failed && Scenario != "ui")
        {
            // G13: the Hall is a grid world and its training dummies are the fixed groups of the map.
            yield return Until("the Hall makes its training dummies", () => UnityEngine.Object.FindObjectsByType<PNStat>().Count(x => x.CharacterDefinitionId == "project_n:dummy") == 1 && UnityEngine.Object.FindObjectsByType<PNStat>().Count(x => x.CharacterDefinitionId == "project_n:dummy_lorica") == 1, 30);
            if (failed) { Finish(); yield break; }
            yield return Seconds(3.5f); yield return Shot("hall");
            { var view = PNCameraDirector.Current?.ViewCamera; var actor = PNLocalWorldContext.Current?.Actor; lines.Add("NOTE hall camera at " + (view == null ? "none" : view.transform.position + " rot " + view.transform.rotation.eulerAngles + " bg " + view.backgroundColor + " mask " + view.cullingMask) + "; actor at " + (actor == null ? "none" : actor.transform.position.ToString()) + "; viewed world " + (PNCameraDirector.Current?.ViewedWorld?.DefinitionId.ToString() ?? "none")); }   // the camera of the shell scene is the entry world's: the Hall is seen from the scene's own rig
            if (Scenario != null && (Scenario.StartsWith("trial", StringComparison.Ordinal) || Scenario == "starload")) PNGameFlow.NextRun = PNRunRequest.New(EveId.Parse("project_n:star_trial_run"));
            if (Scenario == "sidus") PNGameFlow.NextRun = PNRunRequest.New(EveId.Parse("project_n:test_star_sidus_run"));     // needs --pn-content-test
            if (Scenario == "orlo") PNGameFlow.NextRun = PNRunRequest.New(EveId.Parse("project_n:test_body3d_run"));         // the same: monsters whose body is in 3D
            if (Scenario == "stroll") PNGameFlow.NextRun = PNRunRequest.New(EveId.Parse("project_n:test_stroll_run"));       // the same: Orlo about the shop
            PNGameFlow.StartRoguelite(PNFlowMode.Offline); watchCover = true;
            yield return Until("the run is playing", () => EveRegistrySession.IsReady && Game != null && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && !PNGameFlow.Busy, 90);
        }
        watchCover = false;
        if (!failed && Scenario != "ui") Check(uncoveredLobbyFrames == 0, "a solo start never shows the lobby: the loading screen stays up until the first room (uncovered lobby frames: " + uncoveredLobbyFrames + ")");
        if (!failed && Scenario == "defeat") yield return Defeat();
        else if (!failed && Scenario == "victory") yield return Victory();
        else if (!failed && Scenario == "shadow") yield return Shadows();
        else if (!failed && (Scenario == "trial" || Scenario == "trial_fight")) yield return Trial(Scenario == "trial_fight");
        else if (!failed && Scenario == "sidus") yield return SidusTrial();
        else if (!failed && Scenario == "orlo") yield return SidusTrial("test_orlo_keeper");
        else if (!failed && Scenario == "stroll") yield return Stroll();
        else if (!failed && Scenario == "starload") yield return StarLoad();
        else if (!failed && Scenario == "body3d") yield return Bodies3D();
        else if (!failed && Scenario == "terrain") yield return Terrain();
        else if (!failed && Scenario == "bodies") yield return OtherBodies();
        else if (!failed && (Scenario == "gamepad" || Scenario == "touch")) yield return Devices(Scenario == "gamepad");
        else if (!failed && Scenario == "save") yield return Saving();
        else if (!failed && Scenario == "retire") yield return Retiring();
        else if (!failed && Scenario == "rogue") yield return RogueBuff();
        else if (!failed && (Scenario == "rogue_gamepad" || Scenario == "rogue_touch")) yield return RogueDevices(Scenario == "rogue_gamepad");
        else if (!failed && Scenario == "ui") yield return MenusDrawn();
        else if (!failed) yield return FirstRoom();
        if (!failed && Scenario == null) yield return SecondRoom();
        Finish();
    }

    private IEnumerator FirstRoom()
    {
        var runs = Game.Runs; var room = runs.Room;
        Check(PNGameFlow.Phase == PNFlowPhase.Run, "the flow reports the Run phase in a map world");
        Check(room.Definition.Id.ToString() == "project_n:room_star_combat_a" && room.Flow.Phase == PNRoomPhase.Waiting && room.StartAvailable, "the first room is the only room of floor 0 and waits for its switch");
        yield return Until("the lobby is gone", () => Worlds("project_n:roguelite_lobby") == 0, 20);
        Check(Worlds("project_n:map_round_room") == 1 && Player.LoadContext.Identity.World.DefinitionId.ToString() == "project_n:map_round_room", "one map world is loaded and the player stands in it");
        Check(Player.GetComponent<PNStat>().CharacterDefinitionId == "project_n:eve" && PNLocalWorldContext.Current.Actor == Player, "the player is the picked character and the local view follows it (character " + Player.GetComponent<PNStat>().CharacterDefinitionId + ", local actor " + (PNLocalWorldContext.Current.Actor == null ? "none" : PNLocalWorldContext.Current.Actor.name) + ", player " + Player.name + ")");

        // ---- the start switch is the only open object ----
        yield return new WaitForSeconds(.2f);
        var objects = Objects(room);
        Check(objects.Length == 1 && objects[0].Available && Gates(room).Count == 0, "the room holds one interactable, its start switch: no gate exists yet (" + objects.Length + ")");
        Check(PNGridWorldController.Find(room.World).Placements.All.Count(x => x.Definition.Settings.Interactable != null) == 1, "and one placed thing to use");
        var start = StartItem(room);
        Check(start.Definition.Settings.Permission == PNInteractionPermission.Host && start.UsesLeft == 1, "it is a host-only, once-only switch");
        Game.Sync.Send(start.Target, PNInteractable.Command);
        Check(room.Flow.Phase == PNRoomPhase.Waiting, "used from the player's spawn (out of range) it does nothing");
        yield return WalkTo(start);
        Game.Sync.ReceiveCommand(1, start.Target, PNInteractable.Command, null);
        Check(room.Flow.Phase == PNRoomPhase.Waiting, "a command from another peer (not the host) is refused");
        var player = Player; var scan = new PNInteractionScanner(); scan.Refresh(Game, player);
        Check(scan.Entries.Count == 1 && scan.Entries[0].Item == start && scan.Entries[0].Usable && scan.Selected == 0, "next to it the scanner lists exactly the switch, usable and selected");
        yield return Shot("switch_list");
        Check(scan.UseSelected(Game) && room.Flow.Phase == PNRoomPhase.Countdown && Math.Abs(room.Flow.CountdownRemaining - 3) < .6, "the host uses it: the 3 s countdown starts");
        yield return new WaitForSeconds(.3f);
        Check(start == null && Objects(room).Length == 0, "and the switch is gone: nothing to use is left in the room");
        yield return Shot("countdown");
        float pressed = Time.realtimeSinceStartup;
        yield return Until("wave 1 spawned", () => room.Flow.Phase == PNRoomPhase.Combat && room.Enemies.Count == 2, 20);
        Check(!failed && Time.realtimeSinceStartup - pressed > 2f && Time.realtimeSinceStartup - pressed < 6f, "wave 1 comes after the countdown, not before");
        if (failed) yield break;
        var lease = PNWorldNavigation.Find(room.World);
        Check(lease != null && room.Enemies.All(e => lease.TryProject(e.transform.position, .5f, out _)), "both enemies stand on the navigation mesh");
        Check(room.Enemies.All(e => e.LoadContext.Identity.World == room.World && e.GetComponent<PNStat>().CharacterDefinitionId == "project_n:starweaver"), "they are Starweavers in the room's world");
        // The entrance (falling_star): nothing targets them while the star falls and while they lie grey; Waking makes them targetable; the floor's Buffs wait for it.
        var first = room.Enemies.ToArray();
        Check(first.All(e => e.GetComponent<PNStat>().Absent && e.GetComponent<PNEntityPresence>() != null && e.GetComponent<PNEntityPresence>().Phase == PNPresencePhase.Arriving),
            "right after they are built the enemies are still arriving and cannot be targeted");
        Check(first.All(e => !e.GetComponent<PNControlManager>().State.IsAllowed(PNControlIds.Move) && !e.GetComponent<PNControlManager>().State.IsAllowed(PNControlIds.SkillAll)), "an arriving enemy cannot move or use a skill");
        var cands = new PNTargetCandidates(); cands.Refresh(Game.Session, room.World);
        bool listed = false; for (int i = 0; i < cands.Count; i++) if (first.Any(e => ReferenceEquals(e.GetComponent<PNStat>(), cands.RawItems[i].Stat)) && PNTargetCandidates.IsLive(cands.RawItems[i].Stat)) listed = true;
        Check(!listed, "the shared target list does not offer an arriving enemy as a live target");
        yield return null;
        Check(PNPresenceLookSystem.EntrancesDrawn >= first.Length, "the falling stars are drawn (" + PNPresenceLookSystem.EntrancesDrawn + ")");
        yield return Shot("combat_arriving");
        var spot = first[0].transform.position;
        yield return Seconds(.3f); yield return ShotAt("star_falling", spot);
        yield return Until("wave 1 lands", () => first[0].GetComponent<PNEntityPresence>().Phase == PNPresencePhase.Dormant, 10);
        yield return Seconds(.08f); yield return ShotAt("star_landing", spot);
        yield return Seconds(.25f); yield return ShotAt("star_lying", spot);
        yield return Until("wave 1 can be hit", () => AllPresent(room), 10);
        Check(!failed && first.All(e => { var p = e.GetComponent<PNEntityPresence>(); return p.Phase == PNPresencePhase.Waking || p.Phase == PNPresencePhase.Active; }), "they become targetable at Waking");
        yield return Until("wave 1 acts", () => first.All(e => e.GetComponent<PNEntityPresence>().Phase == PNPresencePhase.Active), 10);
        Check(!failed && first.All(e => e.GetComponent<PNControlManager>().State.IsAllowed(PNControlIds.Move)), "once active the presence locks are gone");
        yield return Shot("combat");
        Kill(room);
        yield return Until("wave 1 breaks into star dust", () => first.Any(e => { var p = e.GetComponent<PNEntityPresence>(); return p != null && p.Phase == PNPresencePhase.Departing && p.Exit != null && p.Elapsed > p.Exit.Grey + p.Exit.Hold + p.Exit.Vanish * .35; }), 10);
        Check(!failed && PNPresenceLookSystem.ExitsDrawn > 0, "the star dust is drawn (" + PNPresenceLookSystem.ExitsDrawn + ")");
        yield return ShotAt("star_dust", first[0].transform.position);
        yield return Until("wave 2 spawned", () => room.Flow.WaveIndex == 1 && room.Enemies.Any(e => e.GetComponent<PNStat>().CharacterDefinitionId == "project_n:starkeeper"), 20);
        Check(!failed && runs.State.Stats.Kills == 2, "wave 2 (a Starkeeper) follows once wave 1 is dead, 2 kills counted");
        Check(first.All(e => e.GetComponent<PNEntityPresence>() == null || e.GetComponent<PNEntityPresence>().Phase == PNPresencePhase.Departing || !room.Enemies.Contains(e)), "the dead of wave 1 play their exit");
        yield return Until("the dead of wave 1 are removed after their exit", () => first.All(e => !room.Enemies.Contains(e)), 8);
        Check(!failed && room.Enemies.Count == 1, "only the Starkeeper is left in the room's list");
        yield return Until("wave 2 can be hit", () => AllPresent(room), 10);
        Kill(room);
        yield return Until("room cleared", () => room.Flow.Phase == PNRoomPhase.Cleared, 20);
        yield return new WaitForSeconds(.3f);
        var exits = runs.Exits();
        Check(!failed && runs.State.Shards == 30 && runs.State.Stats.RoomsClearedTotal == 1 && runs.State.Stats.Kills == 3, "clearing pays 30, counts the room and 3 kills");
        Check(exits.Count == 2 && exits[0] != exits[1], "two different gates were drawn");
        var rogueNow = runs.Rogue;
        if (rogueNow != null && rogueNow.HasPendingOffer)
        {
            Check(Gates(room).Count == 0 && Objects(room).Length == 0, "there is no gate, and no start switch any more, while the offer of the cleared room waits");
            // The player stands where a gate is about to appear: it must neither push the body nor go elsewhere.
            var map = PNGridWorldController.Find(room.World); var gatePoint = map.Meta.Groups.Single(g => g.Name == room.Definition.Gate.At); var standing = Player.GetComponent<Rigidbody>();
            var under = new Vector3((gatePoint.X + .5f) * map.Data.CellSize - 1.25f, Player.transform.position.y, (gatePoint.Z + .5f) * map.Data.CellSize); Player.transform.position = under; standing.position = under; standing.linearVelocity = Vector3.zero;
            yield return Seconds(.4f); under = Player.transform.position;
            RogueCommand(new { op = "pick", index = 0 });
            yield return Until("the offer is picked", () => !rogueNow.HasPendingOffer, 5);
            yield return new WaitForSeconds(.3f);
            float pushed = (Player.transform.position - under).magnitude; Check(Gates(room).Count == 2 && (Gates(room)[0].AnchorPosition - under).magnitude < .8f && pushed < .05f, "a gate appears where the player stands and does not push the body (" + pushed.ToString("0.000") + " m)");
        }
        var gates = Gates(room);
        Check(gates.Count == 2 && Objects(room).Length == 2 && gates[0].Available && gates[1].Available && Mathf.Abs((gates[1].AnchorPosition - gates[0].AnchorPosition).x - 2f) < .01f && Mathf.Abs((gates[1].AnchorPosition + gates[0].AnchorPosition).x * .5f - PNRoundRoomMaps.Middle * PNRoundRoomMaps.CellSize) < .01f && Mathf.Abs((gates[1].AnchorPosition - gates[0].AnchorPosition).z) < .01f && gates[0].LabelKey == PNRoomInteractions.KindKey(runs.KindOf(exits[0])) && gates[1].LabelKey == PNRoomInteractions.KindKey(runs.KindOf(exits[1])), "exactly two gates appeared, 2 m apart and even about the middle of the floor, each saying the kind of room behind it");
        yield return WalkTo(gates[0]);
        scan.Refresh(Game, Player);
        Check(scan.Entries.Count == 1 && scan.Entries[0].Item == gates[0] && scan.Entries[0].Usable, "next to the first gate the list shows it");
        yield return Seconds(.4f);
        var kindIcon = Ui.HudRoot?.Q("interact-kind-icon");
        Check(kindIcon != null && kindIcon.resolvedStyle.backgroundImage.texture != null && kindIcon.resolvedStyle.width > 10, "the gate's row shows the icon of the kind of room behind it, not the star");
        yield return Shot("gate_list");
    }

    // ---- the saved run (Docs/RunSavePlan.md S4/S5) ----
    // Seed 1: first room (combat), clear it, hurt the player to half health, take a gate into the shop; the run is saved on entering each room; leave to the Hall (the save stays); continue it:
    // the same room, the same wallet and stats, the same health ratio (not full), the same gates behind the room (the random streams carry on); a lost run deletes the save.
    private string saveFolder, profileFolder;
    private PNRunSaveStore saveStore;

    // ---- the new menus, drawn (Docs/RunSavePlan.md S7): the map screen, the Continue / Sum up screen (playable and not), the summary of a summed-up run, the pause menu with Play again ----
    private PNRunSave SavedRun(string rulesVersion)
    {
        var hub = EveRegistrySession.Current; var run = hub.RogueliteRuns().Get(EveId.Parse("project_n:standard_run"));
        var planner = new PNRunPlanner(run, id => hub.RogueliteFloors().Get(id));
        var state = planner.Begin(Guid.NewGuid(), 7UL, new[] { new KeyValuePair<long, EveId>(0, EveId.Parse("project_n:eve")) }, owner => PNPlayerProfileService.PlayerId);
        state.Stats.AddKills(4); state.Stats.AddTime(95); state.Stats.AddCleared(PNRoomKind.Combat); state.AddShards(30, "room");
        return PNRunSave.Capture(state, rulesVersion, PNRunSaveService.ContentHash(), "roguelite", DateTime.UtcNow);
    }
    private IEnumerator MenusDrawn()
    {
        PNUiRuntime ui = null;
        yield return Until("the Hall UI is up", () => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && (ui = PNGameBootstrap.Runtime?.GetComponent<PNUiRuntime>()) != null && ui.MenuFlow != null, 90);
        if (failed) yield break;
        yield return Seconds(1f);
        var flow = ui.MenuFlow; var controller = new PNMenuController(ui);

        // ---- the map screen (no save) ----
        Check(controller.OpenHall(), "the Hall menu opens");
        yield return Until("the mode ring", () => flow.Current is PNModeScreen && !flow.IsBusy, 10);
        ((PNModeScreen)flow.Current).Pick();
        yield return Until("the setup screen", () => flow.Current is PNSetupScreen && !flow.IsBusy, 10);
        ((PNSetupScreen)flow.Current).Choose(0);
        yield return Until("the map screen", () => flow.Current is PNRunMapScreen && !flow.IsBusy, 10);
        if (failed) yield break;
        Check(flow.Current.Items.Count == 1, "with one map the map screen still shows it");
        yield return Seconds(.8f); yield return Shot("map");
        flow.RequestBack(); yield return Seconds(1.2f); flow.RequestBack(); yield return Seconds(1.2f); flow.RequestBack(); yield return Seconds(1f);
        Check(!flow.IsOpen, "back closes the menu");

        // ---- a saved run that can be continued ----
        saveStore.Save(SavedRun(EveGameRuntime.CurrentRulesVersion));
        controller.OpenHall(); yield return Until("the mode ring", () => flow.Current is PNModeScreen && !flow.IsBusy, 10);
        ((PNModeScreen)flow.Current).Pick(); yield return Until("the setup screen", () => flow.Current is PNSetupScreen && !flow.IsBusy, 10);
        ((PNSetupScreen)flow.Current).Choose(0); yield return Until("the resume screen", () => flow.Current is PNResumeScreen && !flow.IsBusy, 10);
        if (failed) yield break;
        Check(((PNResumeScreen)flow.Current).CanContinue, "a save made with this content can be continued");
        yield return Seconds(.8f); yield return Shot("resume");
        flow.RequestBack(); yield return Seconds(1.2f); flow.RequestBack(); yield return Seconds(1.2f); flow.RequestBack(); yield return Seconds(1f);

        // ---- a saved run of another game version: Continue is off, the reason is told ----
        saveStore.Save(SavedRun("project_n:1"));
        controller.OpenHall(); yield return Until("the mode ring", () => flow.Current is PNModeScreen && !flow.IsBusy, 10);
        ((PNModeScreen)flow.Current).Pick(); yield return Until("the setup screen", () => flow.Current is PNSetupScreen && !flow.IsBusy, 10);
        ((PNSetupScreen)flow.Current).Choose(0); yield return Until("the resume screen", () => flow.Current is PNResumeScreen && !flow.IsBusy, 10);
        if (failed) yield break;
        Check(!((PNResumeScreen)flow.Current).CanContinue, "a save of another version cannot be continued");
        yield return Seconds(.8f); yield return Shot("resume_error");

        // ---- sum up: the end screen shows the run as stopped, then the button dismisses it ----
        ((PNResumeScreen)flow.Current).SumUp();
        yield return Until("the end screen", () => EndShown(), 10);
        Check(EndShown() && saveStore.Load().Status == PNRunSaveStatus.Missing, "summing up shows the end screen and frees the slot");
        yield return Seconds(.6f); yield return Shot("retired");
        PNRunSummary.Clear(); yield return Seconds(.4f);
        Check(!EndShown(), "the summary is dismissed");

        // ---- Play again in the pause menu, inside a run that has a save ----
        PNGameFlow.NextRun = null; PNGameFlow.StartRoguelite(PNFlowMode.Offline);
        yield return Until("the run is playing", () => EveRegistrySession.IsReady && Game != null && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && !PNGameFlow.Busy, 90);
        if (failed) yield break;
        ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>(); yield return Seconds(.6f);
        ui.Pause.Open(); yield return Seconds(1.4f);
        var restart = ui.HudRoot.Q<Button>("pause-restart");
        Check(restart != null && restart.resolvedStyle.display == DisplayStyle.Flex, "the pause menu offers Play again inside a run that is saved");
        yield return Shot("pause_restart");
        ui.Pause.Close(); yield return Seconds(1f);
    }
    private IEnumerator Saving()
    {
        var runs = Game.Runs; string me = PNPlayerProfileService.PlayerId;
        var first = PNRunSaveService.Peek();
        Check(first.Status == PNRunSaveStatus.Loaded && first.Save.Room == runs.Room.Definition.Id && first.Save.Floor == 0 && first.Save.Options.Count == 0 && first.Save.Shards == 0, "entering the first room saves the run at its start");
        Check(first.Save.Seats.Count == 1 && first.Save.Seats[0].PlayerId == me && first.Save.Seats[0].Health == 1 && !first.Save.Seats[0].Dead && first.Save.Seats[0].Character.ToString() == "project_n:eve", "one seat, this person, full health, the picked character");
        var current = first.Save;
        var stale = PNRunSave.Parse(current.ToJson().Replace(current.RulesVersion, "project_n:1"), out _);
        var gone = PNRunSave.Parse(current.ToJson().Replace("\"definition\": \"project_n:standard_run\"", "\"definition\": \"project_n:gone\""), out _);
        var nobody = PNRunSave.Parse(current.ToJson().Replace("\"character\": \"project_n:eve\"", "\"character\": \"project_n:nobody\""), out _);
        var hub = EveRegistrySession.Current;
        Check(PNRunSaveService.Check(current, hub) == PNRunSaveProblem.None && PNRunSaveService.Check(stale, hub) == PNRunSaveProblem.Version && PNRunSaveService.Check(gone, hub) == PNRunSaveProblem.Definition && PNRunSaveService.Check(nobody, hub) == PNRunSaveProblem.Character,
            "a save is playable with the content now loaded; another rules version, a missing map and a missing character are told apart");

        yield return ClearRoom(runs.Room);
        if (failed) yield break;
        var sharedGold = EveId.Parse("project_n:sample_gold"); Check(Game.Shared != null && Game.Shared.Session.Set(sharedGold, new Newtonsoft.Json.Linq.JValue(7)) == PNSharedWrite.Applied, "a persistent session shared value is written in the first room");
        var stat = Player.GetComponent<PNStat>(); var source = PNCombatSource.Capture(stat);
        stat.ReceiveDamage(source.Snapshot.CreateDamage(stat.GetMax(PNContentIds.Health) / 2, false, 0, PNContentIds.True));
        double ratio = stat.GetCurrent(PNContentIds.Health) / stat.GetMax(PNContentIds.Health);
        var chosen = runs.Exits()[0]; var oldWorld = runs.Room.World; var gate = Gates(runs.Room)[0];
        yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
        yield return Until("the next room is playing", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != oldWorld && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        yield return Seconds(.4f);
        var second = PNRunSaveService.Peek().Save;
        Check(second != null && second.RunId == first.Save.RunId && second.Floor == 1 && second.Room == chosen && second.Options.Count == 0 && second.Shards == 30 && second.Kills == 3 && second.Cleared[PNRoomKind.Combat] == 1,
            "entering the second room saved it: the same run, one floor on, the room behind the gate, the wallet and stats of the first room, no gates drawn yet");
        Check(second != null && second.Shared.Count == 1 && (double)second.Shared["project_n:sample_gold"] == 7, "and the persistent shared value (a key that is not changed is not in the save)");
        Check(Math.Abs(second.Seats[0].Health - ratio) < .02, "and the health ratio the person carried (" + ratio.ToString("0.00") + ")");
        var exits = runs.Room.Definition.HasCombat ? null : runs.Exits().ToArray();
        Check(exits != null, "this seed puts a room without combat behind the first gate (its gates are drawn at once)");
        if (failed) yield break;

        // What the run holds with the second room entered (a room without combat is cleared at once, so it is already counted).
        long shardsHeld = runs.State.Shards; long killsHeld = runs.State.Stats.Kills; int roomsHeld = runs.State.Stats.RoomsClearedTotal; int combatHeld = runs.State.Stats.RoomsCleared(PNRoomKind.Combat), otherHeld = roomsHeld - combatHeld;
        // ---- leave: the save stays ----
        PNGameFlow.ReturnToHall();
        yield return Until("the Hall is up", () => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        var kept = PNRunSaveService.Peek();
        Check(kept.Status == PNRunSaveStatus.Loaded && kept.Save.RunId == first.Save.RunId && kept.Save.Floor == 1, "leaving to the Hall keeps the saved run");

        // ---- continue ----
        PNGameFlow.NextRun = PNRunRequest.Continue(kept.Save);
        PNGameFlow.StartRoguelite(PNFlowMode.Offline);
        yield return Until("the continued run is playing", () => EveRegistrySession.IsReady && Game != null && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && !PNGameFlow.Busy, 90);
        if (failed) yield break;
        runs = Game.Runs; yield return Seconds(.6f);
        Check(runs.State.RunId == first.Save.RunId && runs.Room.Definition.Id == chosen && runs.State.Floor == 1, "the continued run is the same run, in the room it was saved at");
        Check(Game.Shared.Session.Number(sharedGold) == 7, "the continued run has the persistent shared value back");
        Check(runs.State.Shards == shardsHeld && runs.State.Stats.Kills == killsHeld && runs.State.Stats.RoomsClearedTotal == roomsHeld && roomsHeld == 2 && runs.State.Stats.RoomsCleared(PNRoomKind.Combat) == combatHeld && otherHeld == 1, "with the wallet and stats the run held (30 shards, 3 kills, the combat room and this room, each counted once)");
        var back = Player.GetComponent<PNStat>();
        Check(Math.Abs(back.GetCurrent(PNContentIds.Health) / back.GetMax(PNContentIds.Health) - ratio) < .02 && back.CharacterDefinitionId == "project_n:eve", "the player has the saved health ratio, not the full health of the lobby body");
        Check(runs.Room.Flow.Phase == PNRoomPhase.Cleared && runs.Exits().SequenceEqual(exits), "the room is cleared again at once and draws the same gates as before: the random streams carried on");
        var again = PNRunSaveService.Peek().Save;
        Check(again != null && again.Floor == 1 && again.Room == chosen && again.RunId == first.Save.RunId, "the continued run is saved again on entering its room");

        // ---- Play again (the pause menu's button): the same path as Continue, from inside the run ----
        Check(PNGameFlow.CanRestartFromSave(), "Play again is offered inside a run with a playable save");
        var before = runs;
        Check(PNGameFlow.RestartFromSave(out var why), "Play again starts the saved run again (" + why + ")");
        yield return Seconds(1.5f);
        yield return Until("the run is playing again", () => EveRegistrySession.IsReady && Game != null && !ReferenceEquals(Game.Runs, before) && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && !PNGameFlow.Busy, 90);
        if (failed) yield break;
        runs = Game.Runs; yield return Seconds(.6f);
        Check(runs.State.RunId == first.Save.RunId && runs.Room.Definition.Id == chosen && runs.State.Floor == 1 && runs.State.Shards == shardsHeld, "Play again is the same run, in the same room, with the same wallet");
        var replayed = Player.GetComponent<PNStat>();
        Check(Math.Abs(replayed.GetCurrent(PNContentIds.Health) / replayed.GetMax(PNContentIds.Health) - ratio) < .02, "and the same health ratio");

        // ---- on to the last room, then a lost run deletes the save ----
        var shopRoom = runs.Room; var shopWorld = shopRoom.World; var onward = Gates(shopRoom)[0];
        yield return WalkTo(onward); Game.Sync.Send(onward.Target, PNInteractable.Command);
        yield return Until("the last room is playing", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != shopWorld && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        yield return Seconds(.4f);
        var third = PNRunSaveService.Peek().Save;
        Check(third != null && third.Floor == 2 && third.Room == runs.Room.Definition.Id && third.RunId == first.Save.RunId, "the continued run goes on and saves its next room");
        var hurt = Player.GetComponent<PNStat>();
        hurt.ReceiveDamage(PNCombatSource.Capture(hurt).Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True));
        yield return Until("the run ended", () => runs.Phase == PNRunPhase.Ended, 12);
        Check(!failed && runs.State.Result == PNRunResult.Defeat && PNRunSaveService.Peek().Status == PNRunSaveStatus.Missing, "a lost run deletes the saved run");
        yield return LeaveByButton();
    }

    private IEnumerator SecondRoom()
    {
        var runs = Game.Runs; var before = Player; long oldId = before.LoadContext.Identity.Id.Value;
        var stat = before.GetComponent<PNStat>(); var source = PNCombatSource.Capture(stat);
        stat.ReceiveDamage(source.Snapshot.CreateDamage(stat.GetMax(PNContentIds.Health) / 2, false, 0, PNContentIds.True));
        double ratio = stat.GetCurrent(PNContentIds.Health) / stat.GetMax(PNContentIds.Health);
        var ways = runs.Exits(); int way = 0; for (int i = 0; i < ways.Count; i++) if (runs.KindOf(ways[i]) == PNRoomKind.Rest) way = i;   // a rest room when there is one, so that it is looked at too
        var chosen = ways[way]; var oldWorld = runs.Room.World; var gate = Gates(runs.Room)[way];
        Game.Sync.Send(gate.Target, PNInteractable.Command);
        yield return Until("the next room is playing", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != oldWorld && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        var after = Player; var afterStat = after.GetComponent<PNStat>();
        Check(runs.Room.Definition.Id == chosen && runs.State.Floor == 1, "the gate leads to the room that was drawn behind it");
        Check(after.LoadContext.Identity.Id.Value != oldId && !ReferenceEquals(after, before), "the player was rebuilt: a new entity");
        Check(Math.Abs(afterStat.GetCurrent(PNContentIds.Health) / afterStat.GetMax(PNContentIds.Health) - ratio) < .02, "and it kept its health ratio (" + ratio.ToString("0.00") + ")");
        Check(PNLocalWorldContext.Current.Actor == after && after.LoadContext.Identity.World == runs.Room.World, "the local view follows the new player in the new world");
        yield return Until("the old room is unloaded", () => Worlds(PNRoundRoomMaps.RoomWorldId) + Worlds(PNRoundRoomMaps.ShopWorldId) == 1, 20);
        Check(!failed, "only the new room's world is left");
        yield return new WaitForSeconds(.3f);
        var room = runs.Room; var kind = room.Definition.Kind;
        var openGates = Gates(room).Count(g => g.Available);
        if (room.Definition.HasCombat) Check(openGates == 0, "a combat room has no gate until it is cleared");
        else Check(room.Flow.Phase == PNRoomPhase.Cleared && openGates == runs.Exits().Count, "a room without combat is cleared at once and its gates (" + openGates + ") are open");
        yield return Seconds(1.2f); yield return Shot("second_room");   // the loading cover is gone by then
        if (kind == PNRoomKind.Rest) yield return Fountain(room);
        else if (kind == PNRoomKind.Shop) yield return Shop(room);
    }

    // A rest room opens its fountain at once; it heals half of the maximum health, once.
    private IEnumerator Fountain(PNRoomDirector room)
    {
        var fountain = room.Thing("fountain");
        Check(fountain.Available && room.Flow.Phase == PNRoomPhase.Cleared, "a rest room is cleared at once and its fountain is open");
        yield return WalkTo(fountain);
        var stat = Player.GetComponent<PNStat>(); double before = stat.GetCurrent(PNContentIds.Health), max = stat.GetMax(PNContentIds.Health);
        Check(Game.Sync.Send(fountain.Target, PNInteractable.Command) && Math.Abs(stat.GetCurrent(PNContentIds.Health) - Math.Min(max, before + max * .5)) < 2, "the fountain heals half of the maximum health");
        Check(!fountain.Available && fountain.UsesLeft == 0, "and is spent");
    }

    // A shop room opens its heal; it costs the team wallet (30 from the cleared room) and heals fully; with no shards left the entry is dimmed.
    private IEnumerator Shop(PNRoomDirector room)
    {
        var shop = room.Thing("goods"); var runs = Game.Runs;
        Check(shop.Available && runs.State.Shards == 30, "a shop room opens its heal and the team holds 30");
        var hall = GameObject.FindObjectsByType<PNMapBackdropView>(FindObjectsSortMode.None).Where(x => x.name == "Backdrop").ToArray(); Check(hall.Length == 1 && hall[0].Shown && hall[0].transform.childCount == PNGridWorldController.Find(room.World).Meta.Backdrop.Pieces.Count + 1, "the shop's glass floor, wheels and moons are drawn: every piece of its backdrop and the sky");
        for (float until = Time.realtimeSinceStartup + 15; Time.realtimeSinceStartup < until && room.Npcs.Count < 3;) yield return null;
        var keeper = room.Npcs.FirstOrDefault(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:kronii"); var friend = room.Npcs.FirstOrDefault(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:orlo"); var middle = new Vector3(16, 0, 16); var snake = room.Npcs.FirstOrDefault(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:boros"); Check(snake != null && snake.GetComponent<PNVisualBody>().Picture is PNModelActor white && !white.Broken && snake.gameObject.layer == PNLayers.Npc, "Boros is about the shop too"); Check(room.Npcs.Count == 3 && friend != null && friend.GetComponent<PNVisualBody>().Picture is PNModelActor && !friend.GetComponent<PNStat>().HasHealth && friend.gameObject.layer == PNLayers.Npc, "Orlo is about the shop, an npc with a body in 3D"); Check(keeper != null && keeper.GetComponent<PNEntityRole>().Entity == "project_n:npc" && !keeper.GetComponent<PNStat>().HasHealth && !PNEntityRoles.IsPlayer(keeper) && room.Enemies.Count == 0, "Kronii keeps the shop as an entity: an npc without health, neither a player nor an enemy");
        var puppet = keeper.GetComponent<PNVisualBody>().Actor; var clock = puppet == null || puppet.Worn.Count != 1 ? Array.Empty<MeshRenderer>() : puppet.Worn[0].Root.GetComponentsInChildren<MeshRenderer>();
        Check(clock.Length == 4 && clock.All(x => x.enabled && x.sharedMaterial.shader.isSupported), "her clock is behind her"); Check(new Vector2(keeper.transform.position.x - middle.x, keeper.transform.position.z - middle.z).magnitude < .02f, "she is in the very middle of the room (" + keeper.transform.position + ")");
        var drawn = GameObject.FindObjectsByType<PNMapBackdropView>(FindObjectsSortMode.None).Where(x => x.name == "Pieces").ToArray(); for (float until = Time.realtimeSinceStartup + 5; Time.realtimeSinceStartup < until && !drawn.All(x => x.Shown);) yield return null; Check(drawn.Length == 2 && drawn.All(x => x.Shown), "the moon counter and the good on it are drawn");
        yield return Shot("shop_entry");
        yield return WalkTo(shop, 0, .6f);
        var stat = Player.GetComponent<PNStat>(); var scan = new PNInteractionScanner(); scan.Refresh(Game, Player);
        Check(scan.Entries.Count == 2 && scan.Entries[0].Usable && scan.Entries[0].Item == shop && scan.Entries[1].Item == room.Thing("counter"), "right beside the good it comes first, usable with the shards; opening the shop comes last");
        yield return WalkTo(shop, 0, .15f); yield return Seconds(.4f);   // into the counter: its round body pushes them out again
        float from = new Vector2(Player.transform.position.x - middle.x, Player.transform.position.z - middle.z + .1f).magnitude; Check(from > 1.3f, "the counter keeps the player out of its circle (" + from.ToString("F2") + " m from its middle)"); yield return Shot("shop_beside");
        Game.Sync.Send(shop.Target, PNInteractable.Command);
        Check(runs.State.Shards == 0 && Math.Abs(stat.GetCurrent(PNContentIds.Health) - stat.GetMax(PNContentIds.Health)) < 2, "paying 30 heals to full and empties the wallet");
        yield return Until("Orlo is glad of the sale", () => friend.GetComponent<PNStrollBehavior>().Doing == "project_n:orlo_joy", 8); yield return Until("and so is Boros", () => snake.GetComponent<PNStrollBehavior>().Doing == "project_n:boros_joy", 8); StartCoroutine(ShotAt("shop_joy", friend.transform.position));
        yield return new WaitForSeconds(.2f); scan.Refresh(Game, Player);
        Check(scan.Entries.Count == 2 && !scan.Entries[0].Usable, "with no shards left the entry is dimmed");
        yield return Shot("shop_dimmed");
        // Beside and behind the counter: drawn whole, or hidden by it, never cut across.
        foreach (var (place, name) in new[] { (new Vector3(17.45f, 0, 15.8f), "shop_side"), (new Vector3(15.3f, 0, 17.3f), "shop_behind") })
        { var self = Player.GetComponent<Rigidbody>(); var spot = new Vector3(place.x, Player.transform.position.y, place.z); Player.transform.position = spot; self.position = spot; self.linearVelocity = Vector3.zero; yield return Seconds(1f); yield return Shot(name); }
    }

    // ---- end of run (phase E) ----
    private static VisualElement EndRoot() => FindObjectsByType<UIDocument>(FindObjectsInactive.Include).Select(d => d.rootVisualElement?.Q("run-end")).FirstOrDefault(x => x != null);
    private static bool EndShown() { var root = EndRoot(); return root != null && root.resolvedStyle.display == DisplayStyle.Flex; }

    private bool keepOffer;   // the rogue scenarios look at the offer themselves; every other flow takes the first item so the gates open
    private IEnumerator ClearRoom(PNRoomDirector room)
    {
        if (room.Flow.Phase == PNRoomPhase.Waiting) { var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command); }
        float end = Time.realtimeSinceStartup + 90f;
        while (room.Flow.Phase != PNRoomPhase.Cleared && Time.realtimeSinceStartup < end) { Kill(room); yield return null; }
        if (room.Flow.Phase != PNRoomPhase.Cleared) Fail("timeout: room cleared");
        yield return Seconds(.3f);
        var pending = Game.Runs.Rogue;
        if (!keepOffer && pending != null && pending.HasPendingOffer) { RogueCommand(new { op = "pick", index = 0 }); yield return Until("the offer is picked", () => !pending.HasPendingOffer, 5); yield return Seconds(.3f); }
    }

    private IEnumerator Defeat()
    {
        var runs = Game.Runs; var room = runs.Room;
        var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command);
        yield return Until("combat", () => room.Flow.Phase == PNRoomPhase.Combat, 20);
        var stat = Player.GetComponent<PNStat>(); var source = PNCombatSource.Capture(stat);
        stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True));
        float fell = Time.realtimeSinceStartup;
        yield return Until("the room sees every player dead", () => room.Flow.Phase == PNRoomPhase.Defeated, 5);
        Check(Objects(room).Length == 0, "a fallen team leaves a room with nothing to use");
        Check(runs.Phase == PNRunPhase.Playing && runs.State.IsRunning && !EndShown(), "the last player fell: the run is not lost yet (the delay runs)");
        yield return Until("the run ended", () => runs.Phase == PNRunPhase.Ended, 8);
        Check(!failed && runs.State.Result == PNRunResult.Defeat && Time.realtimeSinceStartup - fell >= PNRunDirector.DefeatDelaySeconds - .25f, "after the delay the run is lost (failed=" + failed + ", result=" + runs.State.Result + ", elapsed=" + (Time.realtimeSinceStartup - fell).ToString("0.00") + ")");
        yield return Seconds(.4f);
        Check(EndShown(), "the end screen is shown");
        yield return Shot("end_defeat");
        yield return LeaveByButton();
    }

    // The ground shadow and the room border (G10a follow-up, G12): the room is edged by barriers of the void, not by drawn walls; the player's shadow stays under it away from the spawn cell and every enemy of the first wave has one.
    // Entrance and exit of a body that is not a rig puppet (Docs/EnemyEntranceExitPlan.md P5/P7): the Dummy (a sprite) comes in and dies like the puppets,
    // then twenty Starweavers arrive and die at once: at most MaxFallingStars stars fall together, the dust is drawn for every one, and the frame time is recorded.
    private IEnumerator OtherBodies()
    {
        var world = PNLocalWorldContext.Current.World; var player = Player; var origin = player.transform.position; int serial = 0;
        var made = new List<EveEntityLoader>();
        void Make(string character, Vector3 at)
        {
            var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = character, World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "review:bodies" + serial++, EntityKey = "", Position = at, UseEntrance = true };
            if (PNEntityHosts.For(Game.Session).TrySpawn(request, null, loader => made.Add(loader), error => { Debug.LogException(error); Fail("could not build " + character + ": " + error.Message); }) == null) Fail("the host refused " + character);
        }
        PNEntityPresence Presence(EveEntityLoader e) => e != null ? e.GetComponent<PNEntityPresence>() : null;
        void Slay(IEnumerable<EveEntityLoader> list)
        {
            var source = PNCombatSource.Capture(player.GetComponent<PNStat>());
            foreach (var e in list) { var stat = e != null ? e.GetComponent<PNStat>() : null; if (stat != null && !stat.IsDead) stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True)); }
        }
        // ---- the Dummy and the Sentinel (and a Starkeeper for the neighbours) ----
        Make("project_n:dummy", origin + new Vector3(-3f, 0, 3f)); Make("project_n:starkeeper", origin + new Vector3(3f, 0, 3f));   // the Sentinel has no body.prefab (a legacy test prefab): the factory cannot build it, so its entrance never plays
        yield return Until("two bodies are published", () => made.Count == 2 && made.All(e => Presence(e) != null), 20);
        if (failed) yield break;
        var dummy = made[0];
        var dummySprites = dummy.GetComponentsInChildren<SpriteRenderer>(true).Where(r => r.GetComponent<PNGroundShadow>() == null).ToArray();
        Check(made.All(e => Presence(e).Phase == PNPresencePhase.Arriving && e.GetComponent<PNStat>().Absent), "the Dummy and a Starkeeper start Arriving and untargetable");
        yield return null; yield return null;
        bool Hidden(EveEntityLoader e) => e.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponent<PNGroundShadow>() == null).All(r => !r.enabled || r is SpriteRenderer sr && sr.color.a <= .01f);
        Check(Presence(dummy).Phase != PNPresencePhase.Arriving || Hidden(dummy), "while the Dummy arrives nothing of its body is drawn");
        yield return Shot("bodies_arriving");
        yield return Until("the Dummy lies", () => Presence(dummy).Phase == PNPresencePhase.Dormant && Presence(dummy).Elapsed > .1, 10);
        float alpha = dummySprites.Length > 0 ? dummySprites.Max(r => r.color.a) : -1f;
        Check(dummySprites.Length > 0 && alpha > 0f && alpha < 1f, "the Dummy's sprite is fading in while it lies (alpha " + alpha.ToString("0.00") + ")");
        yield return Shot("bodies_lying");
        yield return Until("both act", () => made.All(e => Presence(e).Phase == PNPresencePhase.Active), 12);
        Check(!failed && dummySprites.All(r => r == null || r.color.a > .99f), "the Dummy is fully drawn once it acts (alpha " + (dummySprites.Length > 0 ? dummySprites.Min(r => r.color.a).ToString("0.00") : "?") + ")");
        yield return Shot("bodies_active");
        Slay(made);
        yield return Until("the Dummy's exit dissolves it", () => Presence(dummy) != null && Presence(dummy).Phase == PNPresencePhase.Departing && Presence(dummy).Elapsed > Presence(dummy).Exit.Grey + Presence(dummy).Exit.Hold + Presence(dummy).Exit.Vanish * .5, 10);
        float fading = dummySprites.Length > 0 ? dummySprites.Where(r => r != null).Select(r => r.color.a).DefaultIfEmpty(0f).Max() : -1f;
        Check(!failed && fading < .9f, "the Dummy fades out while it vanishes (alpha " + fading.ToString("0.00") + ")");
        yield return Shot("bodies_vanishing");
        yield return Until("the dead are removed", () => made.All(e => e == null || Presence(e) == null || !Presence(e).isActiveAndEnabled), 10);
        yield return Seconds(.3f);
        // ---- twenty at once ----
        { float baseline = 0f; int n = 0; float stop = Time.realtimeSinceStartup + 2f; yield return null; while (Time.realtimeSinceStartup < stop) { baseline += Time.unscaledDeltaTime; n++; yield return null; } lines.Add("NOTE no enemy: frame time mean " + (baseline / Mathf.Max(1, n) * 1000f).ToString("0.0") + " ms over " + n + " frames"); }
        made.Clear();
        for (int i = 0; i < 20; i++) { float a = i * (Mathf.PI * 2f / 20f); float r = i % 2 == 0 ? 3.2f : 4.8f; Make("project_n:starweaver", origin + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r)); }
        yield return Until("twenty bodies are published", () => made.Count == 20 && made.All(e => Presence(e) != null), 30);
        if (failed) yield break;
        int mostArriving = 0, mostStars = 0, mostDust = 0, mostFalling = 0; float worst = 0f, total = 0f; int frames = 0; bool shotFalling = false, shotDust = false;
        float until = Time.realtimeSinceStartup + 8f;
        while (Time.realtimeSinceStartup < until && made.Any(e => Presence(e) != null && Presence(e).Phase != PNPresencePhase.Active))
        {
            int arriving = made.Count(e => Presence(e) != null && Presence(e).Phase == PNPresencePhase.Arriving); mostArriving = Math.Max(mostArriving, arriving); mostStars = Math.Max(mostStars, PNPresenceLookSystem.EntrancesDrawn); mostFalling = Math.Max(mostFalling, PNPresenceLookSystem.FallingDrawn);
            worst = Mathf.Max(worst, Time.unscaledDeltaTime); total += Time.unscaledDeltaTime; frames++;
            if (!shotFalling && arriving > 6) { shotFalling = true; yield return Shot("twenty_falling"); }
            yield return null;
        }
        Check(mostArriving > PNPresenceLookSystem.MaxFallingStars, "more than the cap arrive together (" + mostArriving + ")");
        Check(mostFalling > 0 && mostFalling <= PNPresenceLookSystem.MaxFallingStars, "at most " + PNPresenceLookSystem.MaxFallingStars + " stars fall at once (most " + mostFalling + ", " + mostStars + " entrances drawn in a frame)");
        lines.Add("NOTE twenty arriving: frame time mean " + (frames > 0 ? (total / frames * 1000f).ToString("0.0") : "?") + " ms, worst " + (worst * 1000f).ToString("0.0") + " ms over " + frames + " frames");
        Slay(made); frames = 0; total = 0f; worst = 0f; until = Time.realtimeSinceStartup + 6f;
        while (Time.realtimeSinceStartup < until && made.Any(e => Presence(e) != null && Presence(e).isActiveAndEnabled))
        {
            mostDust = Math.Max(mostDust, PNPresenceLookSystem.ExitsDrawn); worst = Mathf.Max(worst, Time.unscaledDeltaTime); total += Time.unscaledDeltaTime; frames++;
            if (!shotDust && made.Count(e => Presence(e) != null && Presence(e).Phase == PNPresencePhase.Departing && Presence(e).Elapsed > Presence(e).Exit.Grey + Presence(e).Exit.Hold + Presence(e).Exit.Vanish * .4) >= 10) { shotDust = true; yield return Shot("twenty_dust"); }
            yield return null;
        }
        Check(mostDust >= 15, "the star dust is drawn for (nearly) every one of the twenty (most " + mostDust + " in a frame)");
        Check(made.All(e => e == null || Presence(e) == null || !Presence(e).isActiveAndEnabled), "all twenty are removed after their exit");
        lines.Add("NOTE twenty dying: frame time mean " + (frames > 0 ? (total / frames * 1000f).ToString("0.0") : "?") + " ms, worst " + (worst * 1000f).ToString("0.0") + " ms over " + frames + " frames");
    }

    private IEnumerator Shadows()
    {
        var runs = Game.Runs; var room = runs.Room; var host = FindAnyObjectByType<PNGridWorldHost>();
        Check(host != null && host.WallObjectCount == 0 && host.BarrierObjectCount > 0 && !host.ShowWalls, "the room has no solid cell but a ring of void: barriers on the void layer instead (" + (host != null ? host.BarrierObjectCount : 0) + " barrier objects, " + (host != null ? host.WallObjectCount : 0) + " wall objects)");
        Check(FindObjectsByType<MeshRenderer>().Where(r => r.gameObject.name.StartsWith("chunk")).All(r => r.sortingOrder < 0), "the floor chunks sort under every sprite, so a character inside a large chunk is not painted over");
        var player = Player; var shadow = player.GetComponentInChildren<PNGroundShadow>(true);
        Check(shadow != null && shadow.Visible, "the player has a ground shadow at its spawn cell");
        var body = player.GetComponent<Rigidbody>(); var away = player.transform.position + new Vector3(4f, 0, 4f);
        player.transform.position = away; if (body != null) { body.position = away; body.linearVelocity = Vector3.zero; }
        yield return Seconds(.3f);
        Check(shadow != null && shadow.Visible, "and still 4 m away from it (the old shadow needed the spawn cell's collider)");
        var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command);
        yield return Until("combat", () => room.Flow.Phase == PNRoomPhase.Combat, 20);
        yield return Until("the first wave stands in the room", () => room.Enemies.Any() && AllPresent(room), 20);
        yield return Seconds(.3f);
        var enemies = room.Enemies.ToArray();
        Check(enemies.Length > 0 && enemies.All(e => { var s = e.GetComponentInChildren<PNGroundShadow>(true); return s != null && s.Visible; }), "every enemy of the wave has a ground shadow (" + enemies.Length + " enemies)");
        yield return Shot("shadows");
        Kill(room);
    }

    // Terrains and locomotions (G12): the room's edge is a ring of void with barriers. A walker pushed at the edge stays on the floor; the same body with the air locomotion pushed crosses it, and when the push ends over the void the
    // fall rule puts it back on the floor without damage. A walker gets no locomotion change from anything but a push.
    private IEnumerator Terrain()
    {
        var player = Player; var body = player.GetComponent<Rigidbody>(); var traversal = player.GetComponent<PNTraversal>();
        var controller = PNGridWorldController.Find(player.GetComponent<EveEntityIdentity>().World);
        Check(traversal != null && controller != null && controller.Host != null, "the player has a traversal and its world is a grid world");
        if (failed) yield break;
        var host = controller.Host; float cell = controller.Data.CellSize, middle = PNRoundRoomMaps.Middle * cell, edge = middle + 8f;
        var stat = player.GetComponent<PNStat>(); double health = stat.GetCurrent(PNContentIds.Health);
        Check(traversal.Effective == PNTerrainIds.Ground && traversal.Own == PNTerrainIds.Ground && host.BarrierObjectCount > 0 && host.BarrierLayers.ContainsKey(PNTerrainIds.Void), "a player walks (ground) and the world has barrier objects on the void layer (" + host.BarrierObjectCount + ")");
        int voidLayer = host.BarrierLayers[PNTerrainIds.Void];
        Check((body.excludeLayers.value & (1 << voidLayer)) == 0, "a walker does not ignore the barrier layer of the void");
        yield return TeleportNearEdge(player, body, edge - 1.5f, middle);
        yield return PushEast(player, body, edge, middle, 1.4f);
        Check(player.transform.position.x > edge - 1.5f + .5f && player.transform.position.x < edge && traversal.Falls == 0, "a walker driven at the edge reaches it and stays on the floor (x=" + player.transform.position.x.ToString("0.00") + ", edge " + edge + ")");
        yield return Shot("terrain_walker");
        int handle = traversal.Push(PNTerrainIds.Air);
        Check(traversal.Effective == PNTerrainIds.Air && traversal.Own == PNTerrainIds.Ground && (body.excludeLayers.value & (1 << voidLayer)) != 0, "pushing air makes the player fly and ignore the void barrier; its own locomotion stays ground");
        yield return TeleportNearEdge(player, body, edge - 1.5f, middle);
        yield return PushEast(player, body, edge, middle, 1.4f);
        float crossed = player.transform.position.x;
        Check(crossed > edge + .3f && traversal.Falls == 0 && traversal.CanStandOn(PNTerrainIds.Void), "the same push as a flyer crosses the edge over the void without falling (x=" + crossed.ToString("0.00") + ")");
        yield return Shot("terrain_air");
        body.linearVelocity = Vector3.zero;
        traversal.Pop(handle);
        yield return Until("the fall rule puts the body back", () => traversal.Falls > 0, 3);
        yield return Seconds(.3f);
        Check(traversal.Effective == PNTerrainIds.Ground && player.transform.position.x < edge && traversal.Falls == 1, "when the push ends over the void the body is put back on the floor (x=" + player.transform.position.x.ToString("0.00") + ", falls " + traversal.Falls + ")");
        Check(Math.Abs(stat.GetCurrent(PNContentIds.Health) - health) < .001, "and the fall costs no health");
        Check((body.excludeLayers.value & (1 << voidLayer)) == 0, "the barrier is solid again once the push is off");
        int a = traversal.Push(PNTerrainIds.Air), b = traversal.Push(PNTerrainIds.Air);
        Check(traversal.PushCount == 2 && traversal.Pop(a) && traversal.Effective == PNTerrainIds.Air && traversal.Pop(b) && traversal.Effective == PNTerrainIds.Ground && !traversal.Pop(b), "pushes stack and each pops by its own handle");
    }

    private IEnumerator TeleportNearEdge(EveEntityLoader player, Rigidbody body, float x, float z)
    {
        var target = new Vector3(x, player.transform.position.y, z);
        var move = player.GetComponent<PNMove>();
        if (move != null) move.RelocateToPoint(new Vector2(x, z)); else { player.transform.position = target; body.position = target; }
        body.linearVelocity = Vector3.zero;
        yield return Seconds(.3f);
    }

    // Drives the body east with the engine's own move-to-point motion (a velocity the physics honours), 3 m past the edge, then waits for it to end.
    private IEnumerator PushEast(EveEntityLoader player, Rigidbody body, float edge, float z, float seconds)
    {
        var move = player.GetComponent<PNMove>(); float start = player.transform.position.x;
        move.MoveToXZ(new Vector2(edge + 3f, z), 6f, seconds);
        yield return Seconds(seconds + .2f);
        lines.Add("info push east: x " + start.ToString("0.00") + " -> " + player.transform.position.x.ToString("0.00"));
    }

    private IEnumerator Victory()
    {
        var runs = Game.Runs;
        for (int guard = 0; guard < 6 && !failed; guard++)
        {
            var room = runs.Room;
            yield return ClearRoom(room);
            if (failed) yield break;
            var gate = Gates(room).FirstOrDefault(g => g.Available);
            if (gate == null) { Fail("no open gate after " + room.Definition.Id); yield break; }
            bool last = runs.IsLastRoom; var old = room.World;
            yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
            if (last) break;
            yield return Until("the next room", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        }
        if (failed) yield break;
        Check(runs.Phase == PNRunPhase.Ended && runs.State.Result == PNRunResult.Victory, "the last gate wins the run");
        yield return Seconds(.4f);
        var s = runs.State.Stats;
        Check(EndShown() && s.RoomsClearedTotal == 3 && s.Kills > 0 && s.ShardsEarned >= 30 && s.Seconds > 0, "the end screen shows a summary (" + s.RoomsClearedTotal + " rooms, " + s.Kills + " kills, " + s.ShardsEarned + " shards)");
        yield return Shot("end_victory");
        // Stella (Docs/StellaPlan.md): this person was paid once for the run: three floors passed (the sample run has three, a floor is one room) + a tenth of the shards earned + a roll of at most 3 per floor.
        var definition = runs.State.Definition; var rule = Game.Session.Registry.RogueliteRuns().Get(definition).Stella;
        int expectedBase = (int)Math.Floor(10.0 * 3 + 0.1 * s.ShardsEarned);
        int balance = PNPlayerProfileService.Stella;
        Check(rule != null && balance >= expectedBase && balance <= expectedBase + 9 && balance == PNStella.Compute(rule, 3, s.ShardsEarned, runs.State.RunId, PNPlayerProfileService.PlayerId), "the victory paid this person's stella once (" + balance + ", base " + expectedBase + ")");
        Check(PNPlayerProfileService.Current.StellaRun == runs.State.RunId.ToString("N"), "the profile remembers the run it paid");
        var endRows = EndRoot().Query<Label>(className: "pn-end-label").ToList().Select(x => x.text).ToList();
        Check(endRows.Contains(PNLocalization.Text("project_n:run.end.stella")), "the end screen has a stella row");
        yield return Seconds(.6f);
        Check(PNPlayerProfileService.Stella == balance && PNStellaService.Settle(PNRunStateSyncs.Current()) == balance, "the screen redrawing does not pay the same run twice");
        yield return LeaveByButton();
    }

    // ---- the Star Trial run (2026-12-06): five floors, floor 4 offers the shop or a fight (`trial` takes the shop, `trial_fight` the fight) ----
    private IEnumerator Trial(bool fight)
    {
        var runs = Game.Runs; var rooms = Game.Session.Registry.RogueliteRooms(); var played = new List<string>();
        Check(runs.State.Definition.ToString() == "project_n:star_trial_run", "the run played is the Star Trial (" + runs.State.Definition + ")");
        var expectedKinds = new[] { PNRoomKind.Combat, PNRoomKind.Combat, PNRoomKind.Combat, fight ? PNRoomKind.Combat : PNRoomKind.Shop, PNRoomKind.Boss };
        for (int floor = 0; floor < 5 && !failed; floor++)
        {
            var room = runs.Room; var id = room.Definition.Id.ToString().Replace("project_n:room_", ""); played.Add(id);
            Check(runs.State.Floor == floor && room.Definition.Kind == expectedKinds[floor], "floor " + (floor + 1) + " plays " + id + " (" + room.Definition.Kind + ")");
            var expectedWorld = expectedKinds[floor] == PNRoomKind.Shop ? PNRoundRoomMaps.ShopWorldId : PNRoundRoomMaps.RoomWorldId;
            Check(room.World.DefinitionId.ToString() == expectedWorld && Player.LoadContext.Identity.World == room.World, "floor " + (floor + 1) + " is played on " + expectedWorld + " and the player stands in it");
            yield return Seconds(.3f);
            if (floor == 0 || floor == 2 || floor == 3 || floor == 4) { yield return Seconds(1f); yield return Shot("trial_floor" + (floor + 1)); }
            var seen = new HashSet<string>();
            if (room.Definition.HasCombat)
            {
                if (room.Flow.Phase == PNRoomPhase.Waiting) { var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command); }
                float end = Time.realtimeSinceStartup + 90f; bool shot = false;
                while (room.Flow.Phase != PNRoomPhase.Cleared && Time.realtimeSinceStartup < end)
                {
                    foreach (var enemy in room.Enemies.ToArray()) { var stat = enemy.GetComponent<PNStat>(); if (stat != null) seen.Add(stat.CharacterDefinitionId.Replace("project_n:", "")); }
                    // Floor 3 (the one with a Herald): let the first wave live for a moment so a frame shows the room with its Sidus crowns.
                    if (floor == 2 && !shot && seen.Contains("starherald")) { shot = true; yield return Seconds(2.5f); yield return Shot("trial_floor3_herald"); }
                    Kill(room); yield return null;
                }
                if (room.Flow.Phase != PNRoomPhase.Cleared) Fail("timeout: room cleared");
                yield return Seconds(.3f);
                var pending = runs.Rogue;
                if (pending != null && pending.HasPendingOffer) { RogueCommand(new { op = "pick", index = 0 }); yield return Until("the offer is picked", () => !pending.HasPendingOffer, 5); yield return Seconds(.3f); }
                lines.Add("NOTE floor " + (floor + 1) + " " + id + " spawned: " + string.Join(", ", seen.OrderBy(x => x)));
                Check(seen.Count > 0, "floor " + (floor + 1) + " spawned enemies");
                if (floor == 0) Check(seen.IsSubsetOf(new[] { "starweaver", "starkeeper" }), "floor 1 holds only the first monsters");
                if (floor == 2) Check(seen.Contains("starherald"), "floor 3, the hardest, has a Starherald");
                if (floor == 3) Check(!seen.Contains("starherald"), "the floor 4 fight is lighter: no Starherald");
                if (floor == 4) Check(seen.Contains("starforger"), "the last floor is the boss");
            }
            else
            {
                Check(room.Flow.Phase == PNRoomPhase.Cleared && room.Thing("goods").Available, "the shop is cleared at once and its heal is open");
                var shop = room.Thing("goods"); yield return WalkTo(shop, 0, .6f); long before = runs.State.Shards; Game.Sync.Send(shop.Target, PNInteractable.Command);
                Check(runs.State.Shards < before, "paying for the heal takes shards (" + before + " -> " + runs.State.Shards + ")");
                yield return Shot("trial_shop");
            }
            if (failed) yield break;
            var exits = runs.Exits(); bool last = runs.IsLastRoom; int pick = 0;
            if (floor == 2)
            {
                Check(exits.Count == 2 && exits.Any(x => rooms.Get(x).Kind == PNRoomKind.Shop) && exits.Any(x => rooms.Get(x).Kind == PNRoomKind.Combat), "behind floor 3 there are two gates: the shop and a fight");
                pick = Enumerable.Range(0, exits.Count).First(i => rooms.Get(exits[i]).Kind == (fight ? PNRoomKind.Combat : PNRoomKind.Shop));
            }
            else if (!last) Check(exits.Count == 1, "behind floor " + (floor + 1) + " one gate leads on");
            var gate = Gates(room)[pick];
            Check(gate.Available, "the gate is open");
            var old = room.World; yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
            if (last) break;
            yield return Until("the next room", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        }
        if (failed) yield break;
        lines.Add("NOTE rooms played: " + string.Join(" > ", played));
        Check(runs.Phase == PNRunPhase.Ended && runs.State.Result == PNRunResult.Victory, "the boss room's gate wins the run");
        yield return Seconds(.4f);
        var s = runs.State.Stats;
        Check(EndShown() && s.RoomsClearedTotal >= 4 && s.Kills > 0 && s.ShardsEarned >= 90 && s.ShardsEarned == 30 * (fight ? 4 : 3), "the end screen shows a summary: 30 shards for each combat room (" + s.RoomsClearedTotal + " rooms, " + s.Kills + " kills, " + s.ShardsEarned + " shards)");
        yield return Shot("trial_end");
        yield return LeaveByButton();
    }

    // ---- the blessed Star test run (Docs/StarSidusSkillsPlan.md): one room per Star, each with a Starherald. In every room they fight a very tough
    // player on their own AI until every Sidus skill was used.
    private IEnumerator SidusTrial(params string[] only)
    {
        var runs = Game.Runs; var kinds = new[] { "starkeeper", "starforger", "starchanter", "starweaver", "starreaper" }; if (only.Length > 0) kinds = only;
        for (int floor = 0; floor < kinds.Length && !failed; floor++)
        {
            var room = runs.Room; var seen = new List<string>(); bool last = runs.IsLastRoom;
            { var stat = PlayerStat; stat.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e7, 0) }); stat.SetCurrent(PNContentIds.Health, stat.GetMax(PNContentIds.Health)); }
            if (room.Flow.Phase == PNRoomPhase.Waiting) { var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command); }
            yield return Until("floor " + (floor + 1) + " fights", () => room.Flow.Phase == PNRoomPhase.Combat && room.Enemies.Count == 3, 20); if (failed) yield break;
            foreach (var enemy in room.Enemies) seen.Add(enemy.GetComponent<PNStat>().CharacterId.ToString().Replace("project_n:", ""));   // the one it was spawned as, not the one its prefab was made with
            Check(seen.Count(x => x == "starherald") == 1 && seen.Count(x => x == kinds[floor]) == 2, "floor " + (floor + 1) + " has a Starherald and two of " + kinds[floor] + " (" + string.Join(", ", seen) + ")");
            if (kinds[floor] == "test_orlo_keeper") StartCoroutine(SolidArrives(room));
            if (floor == 0) yield return WatchBlessed(room, kinds[0], new Dictionary<string, int> { ["starkeeper_star_sweep_sidus"] = 3, ["starkeeper_star_point_sidus"] = 2 }, new[]
            {
                ("starkeeper_star_sweep_sidus", .46f, "keeper_arc"), ("starkeeper_star_sweep_sidus", 1.0f, "keeper_sweep"), ("starkeeper_star_sweep_sidus", 1.21f, "keeper_thrust"), ("starkeeper_star_point_sidus", 1.75f, "keeper_point")
            });
            else if (floor == 1) yield return WatchBlessed(room, "starforger", new Dictionary<string, int> { ["starforger_slam_sidus"] = 2, ["starforger_strike_stars"] = 2, ["starforger_star_sidus"] = 1 }, new[]
            {
                ("starforger_slam_sidus", 1.62f, "forger_ring_1"), ("starforger_slam_sidus", 1.88f, "forger_hammer_1"), ("starforger_slam_sidus", 2.35f, "forger_step"), ("starforger_slam_sidus", 2.70f, "forger_hammer_2"), ("starforger_strike_stars", 1.40f, "forger_drawn_back"),
                ("starforger_strike_stars", 1.56f, "forger_struck_1"), ("starforger_strike_stars", 2.60f, "forger_struck_3"), ("starforger_star_sidus", 1.0f, "forger_star")
            });
            else if (floor == 2)
            {
                // Blessed it only heals somebody below half: one of the two is wounded again and again until both the heal and the jump after it were used.
                float hurtAt = 0f; yield return WatchBlessed(room, "starchanter", new Dictionary<string, int> { ["starchanter_boost_sidus"] = 2, ["starchanter_throw"] = 2, ["starchanter_combo"] = 2, ["starchanter_heal_sidus"] = 1, ["starchanter_leap"] = 1 }, new[]
                {
                    ("starchanter_boost_sidus", .40f, "chanter_boost"), ("starchanter_throw", .68f, "chanter_flying"), ("starchanter_throw", 1.15f, "chanter_standing"), ("starchanter_throw", 1.55f, "chanter_rung"), ("starchanter_combo", .56f, "chanter_blow_1"), ("starchanter_combo", 1.60f, "chanter_jump"),
                    ("starchanter_combo", 1.95f, "chanter_blow_3"), ("starchanter_heal_sidus", 1.75f, "chanter_gather"), ("starchanter_heal_sidus", 2.08f, "chanter_beat"), ("starchanter_heal_sidus", 2.38f, "chanter_burst"), ("starchanter_leap", .98f, "chanter_leap")
                }, 100f, (pair, casts) =>
                {
                    if (Time.realtimeSinceStartup < hurtAt || casts.ContainsKey("starchanter_leap") || !pair.Any(x => x != null && x.GetComponent<PNEnemyStat>().IsSidus)) return; hurtAt = Time.realtimeSinceStartup + 3f;
                    var hurt = pair.Last(x => x != null).GetComponent<PNStat>(); hurt.SetCurrent(PNContentIds.Health, hurt.GetMax(PNContentIds.Health) * .4);
                });
            }
            // The web snaps 4.3 to 4.9 s after it began, with its number of needles. The constellation is cast in both forms.
            else if (floor == 3) yield return WatchBlessed(room, "starweaver", new Dictionary<string, int> { ["starweaver_web"] = 3, ["starweaver_weave_sidus"] = 2 }, new[]
            {
                ("starweaver_web", 1.1f, "weaver_needles"), ("starweaver_web", 2.6f, "weaver_threads"), ("starweaver_web", 4.15f, "weaver_glow"), ("starweaver_web", 4.42f, "weaver_snap_a"), ("starweaver_web", 4.72f, "weaver_snap_b"), ("starweaver_web", 5.02f, "weaver_snap_c"),
                ("starweaver_weave_sidus", .78f, "weaver_volley")
            }, 100f, null, "starweaver_constellation");
            // One roll decides between the three forms of the scythe skill and one between the two reaps, so this takes longer.
            else yield return WatchBlessed(room, "starreaper", new Dictionary<string, int> { ["starreaper_ring"] = 2, ["starreaper_moon_cut"] = 1, ["starreaper_eclipse"] = 1, ["starreaper_rush"] = 1, ["starreaper_reap"] = 1, ["starreaper_grand_reap"] = 1 }, new[]
            {
                ("starreaper_ring", 1.0f, "reaper_ring"), ("starreaper_ring", 1.6f, "reaper_ring_shots"), ("starreaper_moon_cut", .95f, "reaper_moon_1"), ("starreaper_moon_cut", 1.95f, "reaper_moon_3"), ("starreaper_eclipse", .9f, "reaper_disc"), ("starreaper_eclipse", 1.56f, "reaper_cut"),
                ("starreaper_eclipse", 2.1f, "reaper_waning"), ("starreaper_rush", .6f, "reaper_gather"), ("starreaper_rush", 1.05f, "reaper_arrive"), ("starreaper_rush", 1.28f, "reaper_swing"), ("starreaper_reap", .95f, "reaper_sweep"), ("starreaper_grand_reap", .9f, "reaper_warn"), ("starreaper_grand_reap", 1.25f, "reaper_hook")
            }, 160f);
            if (!failed && kinds[floor] == "test_orlo_keeper") yield return SolidSuffers(room);
            if (failed) yield break;
            float end = Time.realtimeSinceStartup + 40f; while (room.Flow.Phase != PNRoomPhase.Cleared && Time.realtimeSinceStartup < end) { Kill(room); yield return null; }
            Check(room.Flow.Phase == PNRoomPhase.Cleared, "floor " + (floor + 1) + " is cleared"); if (failed) yield break;
            yield return Seconds(.3f); var gate = Gates(room)[0]; Check(gate.Available && (last || runs.Exits().Count == 1), "its one gate opens");
            var old = room.World; yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command); if (last) break;
            yield return Until("the next room", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        }
        if (failed) yield break;
        Check(runs.Phase == PNRunPhase.Ended && runs.State.Result == PNRunResult.Victory, "the last gate ends the test run");
        yield return Seconds(.4f); yield return LeaveByButton();
    }
    private IEnumerator WatchBlessed(PNRoomDirector room, string kind, Dictionary<string, int> need, (string Id, float After, string Name)[] pictures, float limit = 75f, System.Action<PNBehaviorSkill[], Dictionary<string, int>> each = null, string bothForms = null)
    {
        yield return Until("everyone has arrived", () => AllPresent(room), 15); if (failed) yield break;
        var keepers = room.Enemies.Where(x => x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:" + kind).Select(x => x.GetComponent<PNBehaviorSkill>()).ToArray(); var casts = new Dictionary<string, int>(); var last = new Dictionary<PNSkill, long>(); var wrong = new List<string>(); var shots = new HashSet<string>(); var due = new List<(float At, string Id, PNSkill Who)>(); var was = new Dictionary<PNSkill, bool>();
        var nav = PNWorldNavigation.Find(room.World); if (!Check(nav != null, "the room has navigation")) yield break;
        float began = Time.realtimeSinceStartup, moveAt = 0f; int side = 0; var home = Player.transform.position; var blessedFor = 0f; var gap = new Dictionary<PNSkill, float>(); float firstSidus = -1f, blessedAt = -1f;
        while (Time.realtimeSinceStartup - began < limit && !need.All(x => casts.TryGetValue(x.Key, out var had) && had >= x.Value))
        {
            each?.Invoke(keepers, casts);
            // The player stands now 1.1 m, now 2.8 m from one of them, so both the near and the far attack have their turn (a monster only sees 6 m).
            if (Time.realtimeSinceStartup > moveAt)
            {
                var by = keepers[side % keepers.Length].transform.position; float reach = side % 4 < 2 ? 2.8f : 1.1f;
                var spot = Enumerable.Range(0, 16).Select(i => by + Quaternion.AngleAxis(side * 40f + i * 22.5f, Vector3.up) * Vector3.back * reach).Where(x => nav.TryProject(x, .3f, out _)).Select(x => (Vector3?)x).FirstOrDefault(); side++;
                if (spot.HasValue) { moveAt = Time.realtimeSinceStartup + 3.6f; var to = spot.Value; to.y = home.y; Player.transform.position = to; var rb = Player.GetComponent<Rigidbody>(); if (rb != null) { rb.position = to; rb.linearVelocity = Vector3.zero; } }
            }
            foreach (var keeper in keepers)
            {
                if (keeper == null) continue; bool sidus = keeper.GetComponent<PNEnemyStat>().IsSidus; if (sidus) { blessedFor += Time.deltaTime; if (blessedAt < 0f) blessedAt = Time.realtimeSinceStartup; }
                if (keeper.Failure != null) { Fail("a " + kind + "'s behavior failed: " + keeper.Failure.Message); yield break; }
                if (keeper.CastCount != (last.TryGetValue(keeper, out var had) ? had : 0) && keeper.CurrentInvocation != null)
                {
                    last[keeper] = keeper.CastCount; var id = keeper.CurrentInvocation.SkillId.ToString().Replace("project_n:", ""); casts[id] = (casts.TryGetValue(id, out var n) ? n : 0) + 1;
                    // The blessing may come or go in the very frame of the cast, after the monster chose: only a caster that was the other kind a frame ago and still is counts as wrong.
                    bool before = was.TryGetValue(keeper, out var w) && w; bool form = need.ContainsKey(id); if (form && firstSidus < 0f) firstSidus = Time.realtimeSinceStartup;
                    if (before == sidus && form != sidus && id != bothForms) wrong.Add(id + (sidus ? " while Sidus" : " without Sidus"));
                    foreach (var picture in pictures) if (picture.Id == id && shots.Add(picture.Name)) due.Add((Time.realtimeSinceStartup + picture.After, picture.Name, keeper));
                    due.Sort((x, y) => x.At.CompareTo(y.At));
                }
                was[keeper] = sidus;
            }
            // Taken without stopping this loop, which has to see every cast in the frame it begins.
            if (due.Count != 0 && Time.realtimeSinceStartup >= due[0].At) { var shot = due[0]; due.RemoveAt(0); if (shot.Who != null) StartCoroutine(ShotAt("blessed_" + shot.Id, shot.Who.transform.position)); }
            yield return null;
        }
        Check(need.All(x => casts.TryGetValue(x.Key, out var had) && had >= x.Value), "a blessed " + kind + " uses every Sidus skill on its own (" + string.Join(", ", casts.Select(x => x.Key + " " + x.Value)) + " in " + (Time.realtimeSinceStartup - began).ToString("0") + " s)");
        Check(wrong.Count == 0, "and each cast matches whether its caster was Sidus when it began (" + string.Join("; ", wrong) + ")");
        lines.Add("NOTE blessed for " + blessedFor.ToString("0.0") + " s of two monsters' time; first Sidus cast " + (firstSidus - blessedAt).ToString("0.0") + " s after the first blessing; player lost " + (PlayerStat.GetMax(PNContentIds.Health) - PlayerStat.GetCurrent(PNContentIds.Health)).ToString("0"));
    }

    // "Sum up now" in the pause menu while a run is played (Docs/StellaPlan.md Q6): the first press asks, the second ends the run as retired; standing on the first floor it pays nothing.

    // ---- Roguelite Buff (Docs/RogueBuffPlan.md R5): the offer after a cleared room, the gates shut until it is picked, the host-only command, the shop, and that the effect starts on the next floor ----
    private static PNStat PlayerStat => Player.GetComponent<PNStat>();
    private static bool RogueCommand(object payload) { var sent = Game.Sync.Send(PNSyncTarget.Session, PNRogueCommandHandler.Command, JObject.FromObject(payload)); return sent; }
    // The stats an item's modifiers name, with their value now (before the item can have any effect).
    private static Dictionary<EveId, double> Values(IEnumerable<PNRogueItemDefinition> items, PNStat stat)
        => items.SelectMany(x => x.Modifiers).Select(m => m.Id).Distinct().ToDictionary(id => id, id => stat.Evaluate(id));
    // What a stat is worth with exactly these items: the group 1 percentages of all of them added, then the group 0 flats added (the sample items use nothing else).
    private static double Expected(double baseline, IEnumerable<PNRogueItemDefinition> items, EveId stat)
    {
        double percent = 0, flat = 0;
        foreach (var item in items) foreach (var m in item.Modifiers) if (m.Id == stat) { if (m.Group == 0) flat += m.Value; else percent += m.Value; }
        return baseline * (1 + percent) + flat;
    }

    private IEnumerator RogueBuff()
    {
        keepOffer = true;
        var runs = Game.Runs; var rogue = runs.Rogue; var state = runs.State; var hub = EveRegistrySession.Current;
        Check(rogue != null && rogue.Rules.Offer == 3 && rogue.Set.Count == 0, "the sample run has Roguelite Buff and the team owns nothing at the start");
        var manager = Player.GetComponent<PNRogueBuffManager>();
        Check(manager != null && manager.IsActive && manager.Runtime.Entries.Count == 0, "the player carries the manager and, with nothing owned, it builds nothing");

        // ---- floor 0: clear the room, the offer waits, the gates are shut ----
        var saved = PNRunSaveService.Peek().Save;   // written on entering the room, before anything was drawn
        yield return ClearRoom(runs.Room);
        if (failed) yield break;
        var offer = rogue.Offer.ToList();
        Check(offer.Count == 3 && offer.Select(x => x.Id).Distinct().Count() == 3, "clearing a room that offers items draws three different ones");
        var expectedOffer = PNRogueOffer.Draw(PNRogueOffer.Eligible(rogue.Catalog, new PNRogueSet(rogue.Catalog, new List<string>()), PNRogueRun.DefaultAllows), 3, new PNRunRandom(saved.Seed, saved.Streams));
        Check(string.Join(",", offer.Select(x => x.Id)) == string.Join(",", expectedOffer.Select(x => x.Id)), "the same three come out of the stream positions saved on entering the room (a continued run offers them again, nothing about them is saved)");
        Check(Gates(runs.Room).Count == 0, "while an offer waits there is no gate");
        var view = PNRogueStateSyncs.Current();
        yield return Until("the offer reaches the view", () => PNRogueStateSyncs.Current().HasOffer, 5);
        view = PNRogueStateSyncs.Current();
        Check(view.Active && view.Offer.SequenceEqual(offer.Select(x => x.Id.ToString())) && view.Set.Length == 0 && !view.HasShop, "every machine reads the offer from the synced block (ids only)");

        yield return Seconds(.6f); yield return Shot("rogue_offer");
        // only the host picks; nothing else does anything
        var command = hub.SyncCommands().Get(PNRogueCommandHandler.Command);
        new PNRogueCommandHandler().Execute(new PNSyncCommandContext(Game.Sync, Game.Session, 3, PNSyncTarget.Session, null, command, JObject.FromObject(new { op = "pick", index = 0 })));
        Check(rogue.HasPendingOffer && rogue.Set.Count == 0, "a pick sent by a player who is not the host is ignored");
        RogueCommand(new { op = "pick", index = 5 }); RogueCommand(new { op = "pick", index = -1 }); RogueCommand(new { op = "pick" }); RogueCommand(new { op = "dance" }); RogueCommand(new { op = "buy", index = 0 });
        yield return null;
        Check(rogue.HasPendingOffer && rogue.Set.Count == 0 && Gates(runs.Room).Count == 0, "a pick that is out of range, a missing index, an unknown operation and a purchase outside a shop change nothing");

        // pick the first Spark (one stat), else the first item; D6: the player on this floor does not change
        var chosen = offer.FirstOrDefault(x => x is PNRogueSparkDefinition) ?? offer[0]; int index = offer.IndexOf(chosen);
        var stat = PlayerStat; var before = Values(new[] { chosen }, stat);
        Check(RogueCommand(new { op = "pick", index }), "the host's pick is accepted");
        yield return Until("the pick is applied", () => !rogue.HasPendingOffer, 5);
        Check(rogue.Set.Ids.SequenceEqual(new[] { chosen.Id.ToString() }) && state.Loadout.SequenceEqual(new[] { chosen.Id.ToString() }), "the picked item is in the team's set (the run state's loadout)");
        Check(runs.Room.Flow.Phase == PNRoomPhase.Cleared && runs.Exits().Count > 0 && Gates(runs.Room).Count == runs.Exits().Count, "and the gates appear");
        Check(before.All(pair => Math.Abs(PlayerStat.Evaluate(pair.Key) - pair.Value) < 1e-9) && manager.Runtime.Entries.Count == 0, "the player of this floor is NOT changed: the effect starts with the next floor");
        yield return Until("the set reaches the view", () => PNRogueStateSyncs.Current().Set.Length == 1 && !PNRogueStateSyncs.Current().HasOffer, 5);
        Check(PNRogueStateSyncs.Current().Set[0] == chosen.Id.ToString(), "and every machine sees it in the synced set");
        var ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>();
        ui.Pause.Open(); yield return Seconds(1.4f);
        var stars = ui.HudRoot.Q<Button>("pause-stars");
        Check(stars != null && stars.resolvedStyle.display == DisplayStyle.Flex, "the pause menu offers the team's stars inside a run that has Roguelite Buff");
        if (stars != null) { using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = stars; stars.SendEvent(submit); } }
        yield return Seconds(.8f);
        Check(ui.HudRoot.Q("pn-rogue-list") != null, "the list of the team's items opens from it");
        yield return Shot("rogue_list");
        ui.Pause.Close(); yield return Seconds(.4f); ui.Pause.Close(); yield return Seconds(1.2f);
        Check(!ui.MenuOpen && ui.HudRoot.Q("pn-rogue-list") == null, "back closes the list and then the menu");
        RogueCommand(new { op = "pick", index = 0 }); yield return null;
        Check(rogue.Set.Count == 1, "a second pick with no offer does nothing");

        // ---- go to the shop behind a gate (seed 1 puts the shop behind the first gate) ----
        var options = runs.Exits().ToList(); int shopGate = options.FindIndex(x => runs.KindOf(x) == PNRoomKind.Shop);
        if (!Check(shopGate >= 0, "this seed puts a shop behind one of the gates (" + string.Join(",", options.Select(x => x.Path)) + ")")) yield break;
        var old = runs.Room.World; var gate = Gates(runs.Room)[shopGate];
        yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
        yield return Until("the shop room", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        if (failed) yield break;

        // ---- the new floor builds the player from the set ----
        stat = PlayerStat; manager = Player.GetComponent<PNRogueBuffManager>();
        Check(manager.IsActive && manager.Runtime.Entries.Count == 2 && manager.Runtime.Entries[0].Definition.Kind == PNRogueKind.Constellation && manager.Runtime.Entries[1].Definition.Id == chosen.Id, "the next floor builds the item (and its constellation) on the new player");
        Check(before.All(pair => Math.Abs(stat.Evaluate(pair.Key) - Expected(pair.Value, new[] { chosen }, pair.Key)) < 1e-9), "and its stats are in effect, exactly as the item says (" + string.Join(", ", before.Select(p => p.Key.Path + " " + p.Value.ToString("0.###") + " -> " + stat.Evaluate(p.Key).ToString("0.###"))) + ")");
        Check(runs.Rogue.Shop != null && runs.Rogue.Shop.Slots.Count == 4 && runs.Rogue.Shop.Slots.All(s => s.Item != null && !rogue.Set.Has(s.Item.Id)) && !runs.Rogue.ShopOpen, "a shop room has its four shelves, none of them an item the team owns, and the shop is closed");
        var shop = runs.Rogue.Shop; var shelves = shop.Slots.Select(x => x.Item.Id).ToList();
        var savedShop = PNRunSaveService.Peek().Save;
        var twin = new PNRunState(Guid.NewGuid(), state.Definition, savedShop.Seed, 0); twin.Loadout.AddRange(savedShop.Loadout);
        var refilled = new PNRogueShop(twin, rogue.Rules, rogue.Catalog, PNRogueRun.DefaultAllows);
        refilled.Fill(new PNRunRandom(savedShop.Seed, savedShop.Streams));
        Check(savedShop.Loadout.SequenceEqual(new[] { chosen.Id.ToString() }) && string.Join(",", shelves) == string.Join(",", refilled.Slots.Select(x => x.Item.Id)), "the shelves come out of the stream positions and the set saved on entering the room too (a continued run stocks the same shop)");
        yield return Until("the shop reaches the view", () => PNRogueStateSyncs.Current().HasShop, 5);
        Check(PNRogueStateSyncs.Current().ShelfItems.SequenceEqual(shelves.Select(x => x.ToString())) && PNRogueStateSyncs.Current().RerollPrice == 20, "every machine reads the shelves and the reroll price");

        // ---- the shop, through the command ----
        state.AddShards(500, "review");
        var item0 = shop.Slots[0].Item; int wallet = state.Shards; int earned = state.Stats.ShardsEarned;
        RogueCommand(new { op = "buy", index = 0 }); yield return null;
        Check(rogue.Set.Count == 1 && state.Shards == wallet, "buying with the shop closed does nothing");
        RogueCommand(new { op = "open" }); yield return Until("the shop opens", () => rogue.ShopOpen, 5);
        yield return Seconds(.6f); yield return Shot("rogue_shop");
        yield return Until("the shop opens in the view", () => PNRogueStateSyncs.Current().ShopOpen, 5);
        Check(PNRogueStateSyncs.Current().ShopOpen, "the host opens the shop and every machine sees it open");
        var valuesNow = Values(new[] { item0 }, PlayerStat);
        RogueCommand(new { op = "buy", index = 0 }); yield return Until("the purchase", () => rogue.Set.Has(item0.Id), 5);
        Check(state.Shards == wallet - item0.Price && shop.Slots[0].Sold && state.Stats.ShardsEarned == earned, "a purchase pays the price from the team wallet and marks the shelf");
        Check(valuesNow.All(pair => Math.Abs(PlayerStat.Evaluate(pair.Key) - pair.Value) < 1e-9), "and the player of this floor is not changed by it (the item starts with the next floor)");
        // sell the first item back (a Spark gives back half its price and no earned shards; a Lodestar cannot be sold)
        wallet = state.Shards;
        if (chosen is PNRogueSparkDefinition)
        {
            RogueCommand(new { op = "sell", id = chosen.Id.ToString() }); yield return Until("the sale", () => !rogue.Set.Has(chosen.Id), 5);
            Check(state.Shards == wallet + (int)Math.Floor(chosen.Price * 0.5) && state.Stats.ShardsEarned == earned, "selling a Spark gives back half its price and that is not shards earned");
        }
        else { RogueCommand(new { op = "sell", id = chosen.Id.ToString() }); yield return null; Check(rogue.Set.Has(chosen.Id), "a Lodestar cannot be sold"); }
        // reroll
        wallet = state.Shards; RogueCommand(new { op = "reroll" }); yield return Until("the reroll", () => shop.Rerolls == 1, 5);
        Check(state.Shards == wallet - 20 && shop.RerollPrice == 30 && shop.Slots[0].Sold, "a reroll costs 20, the next one 30, and keeps what was bought");
        // exchange a Lodestar (put one in the set directly for the test, then exchange it through the command)
        var lodestar = rogue.Catalog.Items.OfType<PNRogueLodestarDefinition>().First(x => !rogue.Set.Has(x.Id) && rogue.Set.WhyNotAdd(x.Id) == null && PNRogueRun.DefaultAllows(x.Availability));
        rogue.Set.Add(lodestar.Id); var target = shop.ExchangeTargets(lodestar.Id).First(); wallet = state.Shards;
        RogueCommand(new { op = "exchange", from = lodestar.Id.ToString(), to = target.Id.ToString() }); yield return Until("the exchange", () => rogue.Set.Has(target.Id), 5);
        Check(!rogue.Set.Has(lodestar.Id) && state.Shards == wallet - shop.ExchangeCost(target), "an exchange swaps the Lodestar for another of its constellation and pays half its price");
        RogueCommand(new { op = "close" }); yield return Until("the shop closes", () => !rogue.ShopOpen, 5);
        var finalSet = rogue.Set.Items.ToList();

        // ---- leave: the next floor is built from the set as it is now ----
        yield return ClearRoom(runs.Room);
        if (failed) yield break;
        var next = runs.Exits().ToList(); old = runs.Room.World; var exit = Gates(runs.Room).First(g => g.Available);
        yield return WalkTo(exit); Game.Sync.Send(exit.Target, PNInteractable.Command);
        yield return Until("the floor after the shop", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        stat = PlayerStat; manager = Player.GetComponent<PNRogueBuffManager>();
        var names = finalSet.Select(x => x.Id).OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList();
        Check(manager.IsActive && manager.Runtime.Entries.Where(x => x.Definition.Kind != PNRogueKind.Constellation).Select(x => x.Definition.Id).OrderBy(x => x.ToString(), StringComparer.Ordinal).SequenceEqual(names), "the next floor builds exactly the items the team holds then (the bought ones, not the sold one)");
        bool statsRight = true; var ids = finalSet.SelectMany(x => x.Modifiers).Select(m => m.Id).Distinct().ToList();
        foreach (var id in ids)
        {
            double baseline = stat.Set.TryGetBase(id, out var entry) ? entry.Value : 0d;
            if (Math.Abs(stat.Evaluate(id) - Expected(baseline, finalSet, id)) > 1e-9) { statsRight = false; Fail("stat " + id + " is " + stat.Evaluate(id) + ", expected " + Expected(baseline, finalSet, id)); }
        }
        Check(ids.Count > 0 && statsRight, "every stat the owned items name is the base value with those items added, no more (nothing from the sold item, nothing twice)");
        Check(manager.Runtime.Failures == 0, "no item failed to start");

        // ---- the HUD numbers: a sample item shows none, so an item is given some here and they must travel the `rogue_view` block and reach the HUD ----
        var entityView = Player.GetComponent<PNRogueEntityView>();
        Check(entityView != null && entityView.IsBound && entityView.Items.Count == 0, "the player carries the numbers block, bound to its entity, and nothing shows while no item has numbers");
        var shownEntry = manager.Runtime.Entries.First(x => x.Definition.Kind != PNRogueKind.Constellation);
        typeof(PNRogueLogic).GetProperty("Display").SetValue(shownEntry.Logic, new PNRogueDisplay(3, null, null, 12));
        yield return Until("the numbers reach the view", () => entityView.Items.Count == 1 && entityView.Items[0].Id == shownEntry.Definition.Id.ToString() && entityView.Items[0].Display.TopLeft == 3 && entityView.Items[0].Display.BottomRight == 12 && !entityView.Items[0].Display.TopRight.HasValue, 5);
        yield return Seconds(.6f);
        var hudRoot = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>().HudRoot.Q("rogue-hud");
        Check(hudRoot != null && hudRoot.resolvedStyle.display == DisplayStyle.Flex && hudRoot.Query<Label>(className: "pn-rogue-num").ToList().Select(x => x.text).OrderBy(x => x).SequenceEqual(new[] { "12", "3" }), "the HUD shows exactly the two numbers the item gave, once");
        yield return Shot("rogue_hud");
        typeof(PNRogueLogic).GetProperty("Display").SetValue(shownEntry.Logic, default(PNRogueDisplay));
        yield return Until("the numbers go away", () => entityView.Items.Count == 0, 5);
    }

    private IEnumerator Retiring()
    {
        var runs = Game.Runs; var ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>(); yield return Seconds(.6f);
        Check(PNGameFlow.CanRetireRun(), "alone, while the run is played, Sum up now is possible");
        ui.Pause.Open(); yield return Seconds(1.4f);
        var retire = ui.HudRoot.Q<Button>("pause-retire");
        Check(retire != null && retire.resolvedStyle.display == DisplayStyle.Flex, "the pause menu offers Sum up now inside a run");
        yield return Shot("pause_retire");
        if (retire == null) yield break;
        using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = retire; retire.SendEvent(submit); }
        yield return Seconds(.4f);
        Check(runs.Phase == PNRunPhase.Playing && runs.State.IsRunning && retire.text == PNLocalization.Text("project_n:run.sumup.confirm"), "the first press only asks: the run goes on and the button says so");
        yield return Shot("pause_retire_confirm");
        using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = retire; retire.SendEvent(submit); }
        yield return Until("the run ended", () => runs.Phase == PNRunPhase.Ended, 8);
        Check(!failed && runs.State.Result == PNRunResult.Retired, "the second press ends the run as retired");
        Check(saveStore.Load().Status == PNRunSaveStatus.Missing, "summing up frees the saved run");
        yield return Seconds(.6f);
        Check(EndShown(), "the end screen is shown for a retired run");
        var labels = EndRoot().Query<Label>(className: "pn-end-label").ToList().Select(x => x.text).ToList();
        Check(PNPlayerProfileService.Stella == 0 && !labels.Contains(PNLocalization.Text("project_n:run.end.stella")), "standing on the first floor pays no stella and shows no stella row");
        Check(PNStellaService.Settle(PNRunStateSyncs.Current()) == 0, "settling the same run again still gives nothing");
        yield return Shot("end_retired_in_run");
        yield return LeaveByButton();
        Check(!PNGameFlow.CanRetireRun(), "back in the Hall there is nothing to sum up");
    }

    private IEnumerator LeaveByButton()
    {
        var button = EndRoot()?.Q<Button>();
        if (button == null) { Fail("the end screen has a button"); yield break; }
        using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
        yield return Until("back in the Hall", () => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy, 60);
        Check(!failed && Game.Runs.Phase == PNRunPhase.None && !EndShown(), "the button leads back to the Hall and the end screen is gone");
    }

    // ---- gamepad and touch on the interaction list and the end button ----
    // The real devices are virtual ones fed through the Input System (a Gamepad / a Touchscreen), so the list's InputActions and the UI input module see what a pad or a finger would send.
    private Gamepad pad;
    private Touchscreen screen;
    private InputSettings oldSettings, settings;
    private static PNUiRuntime Ui => FindAnyObjectByType<PNUiRuntime>();
    private static VisualElement ListRoot() => Ui.HudRoot?.Q("interaction-list");
    private static List<VisualElement> Rows() { var root = ListRoot(); return root == null || root.resolvedStyle.display != DisplayStyle.Flex ? new List<VisualElement>() : root.Query<VisualElement>(className: "pn-interact-row").ToList(); }
    private static int SelectedRow() => Rows().FindIndex(x => x.ClassListContains("pn-interact-row-selected"));
    private static string RowText(VisualElement row) => row.Q<Label>(className: "pn-interact-label")?.text ?? "";

    private void PrepareInput()
    {
        oldSettings = InputSystem.settings; settings = Instantiate(oldSettings);
        if (oldSettings.hideFlags == HideFlags.HideAndDontSave) oldSettings.hideFlags = HideFlags.DontSave;
        InputSystem.settings = settings; settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
#if UNITY_EDITOR
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
#endif
    }

    private void CleanupInput()
    {
        PNRogueReviewSwitch.IgnoreFocus = false;
        if (pad != null) { InputSystem.RemoveDevice(pad); pad = null; }
        if (screen != null) { InputSystem.RemoveDevice(screen); screen = null; }
        if (settings != null) { if (oldSettings != null) InputSystem.settings = oldSettings; Destroy(settings); settings = null; }
        var ui = Ui; if (ui != null) { ui.ShowMobileControls = false; }
    }

    private IEnumerator Press(params GamepadButton[] buttons)
    {
        InputSystem.QueueStateEvent(pad, new GamepadState(buttons)); yield return Seconds(.12f);
        InputSystem.QueueStateEvent(pad, new GamepadState()); yield return Seconds(.18f);
    }

    private Vector2 ScreenOf(VisualElement element)
    {
        var p = element.worldBound.center; float scale = Screen.width / Ui.HudRoot.resolvedStyle.width;
        return new Vector2(p.x * scale, Screen.height - p.y * scale);
    }

    private IEnumerator Tap(VisualElement element)
    {
        var at = ScreenOf(element);
        InputSystem.QueueStateEvent(screen, new TouchState { touchId = 7, phase = UnityEngine.InputSystem.TouchPhase.Began, position = at }); yield return Seconds(.12f);
        InputSystem.QueueStateEvent(screen, new TouchState { touchId = 7, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = at }); yield return Seconds(.25f);
    }

    private IEnumerator WalkToPoint(Vector3 target)
    {
        var player = Player; var body = player.GetComponent<Rigidbody>(); target.y = player.transform.position.y;
        player.transform.position = target; if (body != null) { body.position = target; body.linearVelocity = Vector3.zero; }
        yield return Seconds(.5f);
    }

    // ---- Roguelite Buff views with a real pad / a real finger (Docs/RogueBuffPlan.md R7): the pick screen, the shop and the list of the team's items ----
    // Needs a focused application (the views read keys only then, like the interaction list), so it is meant for a Player: `RunDevices.ps1 -Scenario rogue_gamepad|rogue_touch` (seed 1: the shop is behind the first gate).
    private IEnumerator RogueDevices(bool gamepad)
    {
        string kind = gamepad ? "rogue gamepad" : "rogue touch", tag = gamepad ? "rogue_pad" : "rogue_touch";
        keepOffer = true; PNRogueReviewSwitch.IgnoreFocus = true;   // a Player started by a script often has no window focus; the Roguelite views would then ignore the pad
        var runs = Game.Runs; var rogue = runs.Rogue; var state = runs.State; var ui = Ui;
        PrepareInput();
        if (gamepad) pad = InputSystem.AddDevice<Gamepad>("PNRunReviewPad");
        else { ui.ShowMobileControls = true; screen = InputSystem.AddDevice<Touchscreen>("PNRunReviewTouch"); }
        yield return Seconds(.5f);
        lines.Add("info " + kind + ": focused=" + Application.isFocused + " screen=" + Screen.width + "x" + Screen.height);

        // ---- the pick screen ----
        yield return ClearRoom(runs.Room);
        if (failed) yield break;
        var offer = rogue.Offer.ToList();
        List<VisualElement> Tiles() => ui.HudRoot.Query<VisualElement>(className: "pn-rogue-tile").ToList();
        int SelectedTile() => Tiles().FindIndex(t => t.ClassListContains("pn-rogue-sel"));
        yield return Until("the pick screen shows three tiles", () => ui.HudRoot.Q("rogue-offer")?.resolvedStyle.display == DisplayStyle.Flex && Tiles().Count == 3, 10);
        Check(offer.Count == 3 && Tiles().Count == 3 && SelectedTile() == 0, kind + ": the pick screen shows the three items and the first is selected");
        yield return Shot(tag + "_offer");
        int chosen;
        if (gamepad)
        {
            yield return Press(GamepadButton.DpadRight); Check(SelectedTile() == 1, "rogue gamepad: right moves the selection to the second item");
            yield return Press(GamepadButton.DpadRight); yield return Press(GamepadButton.DpadRight); Check(SelectedTile() == 2, "rogue gamepad: right stops at the last item");
            yield return Press(GamepadButton.DpadLeft); Check(SelectedTile() == 1, "rogue gamepad: left moves back");
            Check(rogue.HasPendingOffer, "rogue gamepad: moving the selection picks nothing");
            chosen = 1; yield return Press(GamepadButton.South);
        }
        else { chosen = 2; yield return Tap(Tiles()[2]); }
        yield return Until("the pick is applied", () => !rogue.HasPendingOffer, 5);
        Check(rogue.Set.Ids.SequenceEqual(new[] { offer[chosen].Id.ToString() }), kind + ": " + (gamepad ? "the South button picks the selected item" : "a tap picks the tile that was touched"));
        yield return Seconds(.4f);
        Check(ui.HudRoot.Q("rogue-offer")?.resolvedStyle.display != DisplayStyle.Flex, kind + ": the pick screen goes away");

        // ---- the pause menu's list of the team's items ----
        ui.Pause.Open(); yield return Until("the pause menu is open", () => ui.Pause.IsOpen, 8); yield return Seconds(1.2f);
        var stars = ui.HudRoot.Q<Button>("pause-stars");
        Check(stars != null && stars.resolvedStyle.display == DisplayStyle.Flex, kind + ": the pause menu offers the stars");
        if (stars != null)
        {
            if (!gamepad) { var hit = stars.panel.Pick(stars.worldBound.center); lines.Add("info rogue touch: stars bounds=" + stars.worldBound + " pickingMode=" + stars.pickingMode + " opacity=" + stars.resolvedStyle.opacity + " under the finger=" + (hit == null ? "nothing" : (hit.name + "/" + hit.GetType().Name + "/" + string.Join(" ", hit.GetClasses()))) + " focused=" + Application.isFocused); }
            if (gamepad) { stars.Focus(); yield return Seconds(.2f); yield return Press(GamepadButton.South); } else yield return Tap(stars);
            yield return Seconds(.8f);
            Check(ui.HudRoot.Q("pn-rogue-list") != null, kind + ": " + (gamepad ? "the South button opens the list" : "a tap opens the list"));
            yield return Shot(tag + "_list");
            if (gamepad) yield return Press(GamepadButton.East); else { var back = ui.HudRoot.Q<Button>(className: "pn-rogue-list-back"); if (back != null) yield return Tap(back); }
            yield return Seconds(.8f);
            Check(ui.HudRoot.Q("pn-rogue-list") == null, kind + ": " + (gamepad ? "the East button" : "the back button") + " closes the list");
        }
        ui.Pause.Close(); yield return Seconds(.4f); if (ui.MenuOpen) ui.Pause.Close(); yield return Seconds(1.2f);
        Check(!ui.MenuOpen, kind + ": the menu is closed again");

        // ---- the shop ----
        var options = runs.Exits().ToList(); int shopGate = options.FindIndex(x => runs.KindOf(x) == PNRoomKind.Shop);
        if (!Check(shopGate >= 0, "this seed puts a shop behind one of the gates (" + string.Join(",", options.Select(x => x.Path)) + ")")) yield break;
        var old = runs.Room.World; var gate = Gates(runs.Room)[shopGate];
        yield return WalkTo(gate); Game.Sync.Send(gate.Target, PNInteractable.Command);
        yield return Until("the shop room", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != old && !PNGameFlow.Busy, 60);
        if (failed) yield break;
        state.AddShards(500, "review");
        var shopObject = runs.Room.Thing("counter"); yield return WalkTo(shopObject, 0, 1.9f); yield return Seconds(.4f);
        // The shop is opened by the host's command (what the shop row sends): the row itself needs the window focus and is covered by the interaction-list scenarios.
        RogueCommand(new { op = "open" });
        yield return Until("the shop opens", () => rogue.ShopOpen, 5);
        Check(rogue.ShopOpen, kind + ": the shop is open");
        List<VisualElement> Shelves() => ui.HudRoot.Query<VisualElement>(className: "pn-rogue-shelf").ToList();
        yield return Until("the shop is drawn", () => ui.HudRoot.Q("rogue-shop")?.resolvedStyle.display == DisplayStyle.Flex && Shelves().Count == 4, 10);
        yield return Seconds(.5f); yield return Shot(tag + "_shop");
        lines.Add("info " + kind + ": focused element = " + ((ui.HudRoot.panel?.focusController?.focusedElement as VisualElement) is VisualElement fe ? fe.name + "/" + fe.GetType().Name : "none"));
        lines.Add("info " + kind + ": after the shot: pauseOpen=" + ui.Pause.IsOpen + " menuOpen=" + ui.MenuOpen + " frame=" + Time.frameCount);
        var shop = rogue.Shop; int wallet = state.Shards; int price0 = shop.Slots[0].Item.Price, price1 = shop.Slots[1].Item.Price;
        lines.Add("info " + kind + ": before the shop input focused=" + Application.isFocused + " menuOpen=" + ui.MenuOpen + " shopOpen=" + rogue.ShopOpen + " wallet=" + wallet + " screen=" + Screen.width + "x" + Screen.height);
        if (gamepad)
        {
            Check(Shelves().FindIndex(x => x.ClassListContains("pn-rogue-sel")) == 0, "rogue gamepad: the first shelf is selected when the shop opens");
            yield return Press(GamepadButton.South); yield return Until("the first purchase", () => shop.Slots[0].Sold, 5);
            Check(shop.Slots[0].Sold && state.Shards == wallet - price0, "rogue gamepad: the South button buys the selected shelf for its price");
            yield return Press(GamepadButton.DpadDown); yield return Seconds(.3f);
            Check(Shelves().FindIndex(x => x.ClassListContains("pn-rogue-sel")) == 1, "rogue gamepad: down moves to the next shelf");
            yield return Press(GamepadButton.South); yield return Until("the second purchase", () => shop.Slots[1].Sold, 5);
            Check(shop.Slots[1].Sold && state.Shards == wallet - price0 - price1, "rogue gamepad: and buys that one");
            yield return Press(GamepadButton.East);
        }
        else
        {
            if (Shelves().Count < 2) { Fail("rogue touch: the shop shows fewer than two shelves"); yield break; }
            { var shelf = Shelves()[0]; var hit = shelf.panel.Pick(shelf.worldBound.center); var at = ScreenOf(shelf); lines.Add("info rogue touch: shelf 0 bounds=" + shelf.worldBound + " pickingMode=" + shelf.pickingMode + " finger at screen " + at + " (screen " + Screen.width + "x" + Screen.height + ", hud width " + ui.HudRoot.resolvedStyle.width + ") under the finger=" + (hit == null ? "nothing" : (hit.name + "/" + hit.GetType().Name + "/" + string.Join(" ", hit.GetClasses())))); }
            yield return Tap(Shelves()[0]); yield return Until("the first purchase", () => shop.Slots[0].Sold, 5);
            Check(shop.Slots[0].Sold && state.Shards == wallet - price0, "rogue touch: a tap on a shelf buys it for its price");
            yield return Tap(Shelves()[1]); yield return Until("the second purchase", () => shop.Slots[1].Sold, 5);
            Check(shop.Slots[1].Sold && state.Shards == wallet - price0 - price1, "rogue touch: and another shelf too");
            var close = ui.HudRoot.Q<Button>(className: "pn-rogue-close"); Check(close != null, "rogue touch: the shop has its close button");
            if (close != null) yield return Tap(close);
        }
        yield return Until("the shop closes", () => !rogue.ShopOpen, 5);
        if (rogue.ShopOpen || !shop.Slots[0].Sold)
        {
            // control: what the same commands do when the review sends them itself (separates a view that sends nothing from a host that refuses)
            lines.Add("info " + kind + ": the views sent " + PNRogueReviewSwitch.Sent + " commands, the last " + PNRogueReviewSwitch.Last + " (accepted by the sync layer: " + PNRogueReviewSwitch.LastAccepted + ")");
            string before = "sold0=" + shop.Slots[0].Sold + " shards=" + state.Shards + " open=" + rogue.ShopOpen + " set=" + string.Join(",", rogue.Set.Ids);
            bool sentBuy = RogueCommand(new { op = "buy", index = 0 }); yield return Seconds(.6f);
            lines.Add("info " + kind + ": control. before: " + before + " | after a direct buy command (sent=" + sentBuy + "): sold0=" + shop.Slots[0].Sold + " shards=" + state.Shards + " | shop slot 0 item=" + shop.Slots[0].Item?.Id + " price=" + shop.Slots[0].Item?.Price);
        }
        Check(!rogue.ShopOpen, kind + ": " + (gamepad ? "the East button" : "the close button") + " closes the shop");
        yield return Seconds(.5f);
        Check(ui.HudRoot.Q("rogue-shop")?.resolvedStyle.display != DisplayStyle.Flex, kind + ": the shop screen goes away");
    }

    private IEnumerator Devices(bool gamepad)
    {
        string kind = gamepad ? "gamepad" : "touch";
        var runs = Game.Runs; var room = runs.Room;
        PrepareInput();
        if (gamepad) pad = InputSystem.AddDevice<Gamepad>("PNRunReviewPad");
        else { Ui.ShowMobileControls = true; screen = InputSystem.AddDevice<Touchscreen>("PNRunReviewTouch"); }
        yield return Seconds(.5f);

        // ---- the start switch from the list ----
        var start = StartItem(room); yield return WalkTo(start); yield return Seconds(.3f);
        var rows = Rows();
        Check(rows.Count == 1 && RowText(rows[0]).Length > 0, kind + ": next to the switch the list shows one row with a label");
        var keyLabel = rows.Count > 0 ? rows[0].Q<Label>(className: "pn-interact-key")?.text : null;
        lines.Add("info " + kind + ": key label on the row = " + (keyLabel ?? "(none)"));
        yield return Shot(kind + "_list_start");
        if (gamepad) yield return Press(GamepadButton.RightStick); else if (rows.Count > 0) yield return Tap(rows[0]);
        Check(room.Flow.Phase == PNRoomPhase.Countdown, kind + ": " + (gamepad ? "the pressed right stick" : "a tap on the row") + " starts the countdown");
        if (failed) yield break;
        yield return ClearRoom(room);
        if (failed) yield break;

        // ---- two gates: move the selection, choose one ----
        var a = Gates(room)[0]; var b = Gates(room)[1];
        // The gates stand 2 m apart, so the list would show one at a time: this disposable review moves the second one beside the first so the list has two rows to move through.
        b.transform.position = a.transform.position + new Vector3(.9f, 0, 0);
        yield return WalkTo(a, .45f);
        yield return Seconds(.3f);
        rows = Rows();
        Check(rows.Count == 2, kind + ": between the two open gates the list shows two rows (" + rows.Count + ")");
        if (rows.Count != 2) { yield return Shot(kind + "_gates_fail"); yield break; }
        int first = SelectedRow(); string firstText = RowText(rows[first]);
        yield return Shot(kind + "_list_gates");
        var gateKey = rows[first].Q<Label>(className: "pn-interact-key")?.text;
        if (gamepad) Check(gateKey == "R3", "gamepad: once the pad was used the selected row names its button (R3), not the keyboard's key (" + (gateKey ?? "none") + ")");
        else Check(gateKey == null, "touch: no key label on a row (the row itself is the button)");
        int target = 1 - first;
        if (gamepad)
        {
            yield return Press(GamepadButton.DpadDown); int afterDown = SelectedRow();
            yield return Press(GamepadButton.DpadLeft); int afterLeft = SelectedRow();
            Check(afterDown == (first + 1) % 2 || afterDown == Mathf.Min(first + 1, 1), kind + ": D-pad down moves the selection (" + first + " -> " + afterDown + ")");
            Check(afterLeft == first, kind + ": D-pad left moves it back (" + afterDown + " -> " + afterLeft + ")");
            if (afterDown == first) { Fail(kind + ": no selection change to select the other row"); yield break; }
            yield return Press(GamepadButton.DpadDown);
        }
        var old = room.World; var chosenWorldBefore = old;
        if (gamepad) yield return Press(GamepadButton.RightStick); else { rows = Rows(); yield return Tap(rows[target]); }
        yield return Until("the next room (" + kind + ")", () => runs.Phase == PNRunPhase.Playing && runs.Room != null && runs.Room.World != chosenWorldBefore && !PNGameFlow.Busy, 60);
        Check(!failed && runs.State.Floor == 1, kind + ": the chosen gate led to the next room");
        if (failed) yield break;
        yield return Seconds(.5f);

        // ---- the end screen and its button ----
        var stat = Player.GetComponent<PNStat>(); var source = PNCombatSource.Capture(stat);
        if (runs.Room.Flow.Phase == PNRoomPhase.Waiting && runs.Room.Definition.HasCombat) { var s2 = StartItem(runs.Room); yield return WalkTo(s2); Game.Sync.Send(s2.Target, PNInteractable.Command); yield return Until("combat", () => runs.Room.Flow.Phase == PNRoomPhase.Combat, 20); }
        stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True));
        yield return Until("the run ended", () => runs.Phase == PNRunPhase.Ended, 15);
        yield return Seconds(.6f);
        Check(!failed && EndShown(), kind + ": the end screen is shown");
        if (failed) yield break;
        var button = EndRoot()?.Q<Button>();
        Check(button != null, kind + ": it has its button");
        if (button == null) yield break;
        if (gamepad)
        {
            Check(button.focusController?.focusedElement == button, "gamepad: the button has the focus when the screen appears");
            yield return Shot("gamepad_end");
            yield return Press(GamepadButton.South);
        }
        else { yield return Shot("touch_end"); yield return Tap(button); }
        yield return Until("back in the Hall (" + kind + ")", () => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy, 60);
        Check(!failed && Game.Runs.Phase == PNRunPhase.None && !EndShown(), kind + ": the end button led back to the Hall");
    }

    private void Finish()
    {
        CleanupInput();
        PNRunSaveService.ResetStatics(); PNPlayerProfileService.ResetStatics(); PNStellaService.ResetStatics();
        try { if (profileFolder != null && Directory.Exists(profileFolder)) Directory.Delete(profileFolder, true); } catch (IOException) { }
        try { if (saveFolder != null && Directory.Exists(saveFolder)) Directory.Delete(saveFolder, true); } catch (IOException) { }
        Result = (failed ? "FAIL" : "PASS") + " " + lines.Count(x => x.StartsWith("PASS")) + " passed" + Environment.NewLine + string.Join(Environment.NewLine, lines);
        Finished = true; Debug.Log("RunFlow " + (failed ? "FAILED" : "PASSED") + " (" + lines.Count + " lines)");
        if (!string.IsNullOrEmpty(output)) { Directory.CreateDirectory(output); File.WriteAllText(Path.Combine(output, "result.txt"), Result); }
        if (!Application.isEditor) Application.Quit(failed ? 1 : 0);
        Destroy(gameObject);
    }
}
