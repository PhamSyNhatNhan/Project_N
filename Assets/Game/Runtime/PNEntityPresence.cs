#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The presence of an entity in its world (Docs/EnemyEntranceExitPlan.md 3.2-3.5): the engine service that plays a character's body.entrance and body.exit as gameplay.
//     Phases: Arriving and Dormant (not targetable, cannot act, cannot be pushed), Waking (targetable and pushable, cannot act yet), Active (normal), Departing (dead: the exit plays,
//     then the entity is removed through the entity host). Only the authority decides the phase, on the entity's own clock; every other machine gets the phase, its numbers and how far
//     into it the host was through the sync state `project_n:presence`, and runs on from there (a late joiner sees the rest of a fall). The look (PNVisualBody, the VFX) reads Phase,
//     Elapsed and the timings; it never changes gameplay. Whoever writes an enemy only declares body.entrance / body.exit.
//     The factory gives this component to every character that declares an entrance or an exit and clears it when the entity goes back to its pool.
// VI: Sự có mặt của entity: chơi entrance / exit của character như gameplay. Chỉ authority quyết pha (theo đồng hồ entity); máy khác nhận pha qua sync state `project_n:presence`.
[DisallowMultipleComponent]
public sealed class PNEntityPresence : MonoBehaviour, EveIEntityLoadStep, EveIEntityCommitStep, IPNSyncEntityListener, IPNSyncStateSource, IPNSyncStateSink
{
    public static readonly EveId State = EveId.Parse("project_n:presence");
    public const int StateBytes = 512;
    // A body that has died is removed this long after its exit ends, so a client a little behind still draws the end of the exit.
    public const double RetireMargin = .25;
    // A client that has not had the host's image by then shows the body as present (the host's image may simply be late).
    public const double ImageWaitSeconds = 1.5;
    private static readonly EveId[] ArrivingLocks = { PNControlIds.Move, PNControlIds.Jump, PNControlIds.SkillAll, PNControlIds.VoluntaryMotion, PNControlIds.ForcedMotion, PNControlIds.FaceControl, PNControlIds.FaceSkill };
    private static readonly EveId[] WakingLocks = { PNControlIds.Move, PNControlIds.Jump, PNControlIds.SkillAll, PNControlIds.VoluntaryMotion, PNControlIds.FaceControl, PNControlIds.FaceSkill };

    // Set by Begin for this life of the entity.
    private bool configured, authority, useEntrance;
    private PNEntranceTiming entrance;
    private PNExitTiming exit;
    private EveId entranceId, exitId, entranceLook, exitLook;
    // Every configured presence (the looks draw them in one batch: PNPresenceLookSystem).
    private static readonly List<PNEntityPresence> live = new List<PNEntityPresence>();
    public static IReadOnlyList<PNEntityPresence> Live => live;
    // Runtime of one load.
    private EveEntityLoadContext context;
    private PNStat stat;
    private EveTimeScale clock;
    private PNControlLease lease;
    private PNPresencePhase phase;
    private double elapsed, waiting;
    private bool published, awaitingImage, retired;
    private PNSyncService sync;
    private PNSyncTarget target;
    private IDisposable syncLease;
    private ulong appliedRevision;

    public PNPresencePhase Phase => phase;
    // Seconds spent in the current phase.
    public double Elapsed => elapsed;
    // The entrance this entity plays (null when it came in without one) and its exit (null = the body stays after death).
    public PNEntranceTiming Entrance => useEntrance ? entrance : null;
    public PNExitTiming Exit => exit;
    // Which registered entrance / exit the character declared (picks the look; default when none).
    public EveId EntranceId => entranceId;
    public EveId ExitId => exitId;
    // The look that draws them (the definition's `Look`; its own id when none is named). PNPresenceLookSystem picks by these.
    public EveId EntranceLook => entranceLook;
    public EveId ExitLook => exitLook;
    // Length of the current phase (0 = it does not end by time: Active, or Departing without an exit).
    public double PhaseLength => phase == PNPresencePhase.Departing ? (exit?.Total ?? 0d) : Entrance?.Length(phase) ?? 0d;
    // Can be targeted and hit (Waking or Active, or dead in which case the dead rules apply).
    public bool Present => phase == PNPresencePhase.Waking || phase == PNPresencePhase.Active || phase == PNPresencePhase.Departing;
    // A client waiting for the host's first image of a body that may still be arriving.
    public bool AwaitingImage => awaitingImage;
    // Has an entrance or an exit in this life of the entity.
    public bool Configured => configured;

    // Authority only: each phase the entity enters (Waking is when it can be hit; a room puts the floor's Buffs on it then) and the end of its exit, just before it is removed
    // (where a reward will drop: the position is where the body lay).
    public event Action<PNEntityPresence, PNPresencePhase> PhaseChanged;
    public event Action<PNEntityPresence, Vector3> Departed;

    // ---- configuration (factory) ----
    // Called by the factory in Configure on every machine. A character with neither an entrance nor an exit gets nothing (an existing component from an earlier life is cleared).
    public static void Begin(GameObject root, EveRegistryHub registry, PNBodySettings body, PNEntityRequest request, bool authority)
    {
        var presence = root.GetComponent<PNEntityPresence>();
        if (body.Entrance == null && body.Exit == null) { presence?.Clear(); root.GetComponent<PNPresenceFallbackView>()?.Clear(); return; }
        presence = presence ?? root.AddComponent<PNEntityPresence>();
        presence.Clear();
        presence.configured = true; presence.authority = authority;
        if (body.Entrance != null) { presence.entrance = registry.Entrances().Get(body.Entrance.Id).Timing.With(body.Entrance.Overrides).With(authority ? request.EntranceOverrides : null); var definition = registry.Entrances().Get(body.Entrance.Id); presence.entranceId = definition.Id; presence.entranceLook = definition.Look; }
        if (body.Exit != null) { presence.exit = registry.Exits().Get(body.Exit.Id).Timing.With(body.Exit.Overrides); var definition = registry.Exits().Get(body.Exit.Id); presence.exitId = definition.Id; presence.exitLook = definition.Look; }
        if (!live.Contains(presence)) live.Add(presence);
        PNPresenceLookSystem.Ensure();
        // The host knows whether this spawn plays the entrance; a client learns it from the host's image and waits for it when the character has one.
        presence.useEntrance = authority && request.UseEntrance && presence.entrance != null;
        // The presence state reaches other machines through the sync layer (the session always has one in a game).
        var game = PNGameBootstrap.Runtime != null ? PNGameBootstrap.Runtime.GetComponent<PNGameSession>() : null;
        if (game != null && game.Sync != null && root.GetComponent<PNSyncEntity>() == null) root.AddComponent<PNSyncEntity>();
        // A body that is not a rig puppet shows its presence by switching its renderers (a puppet draws it itself).
        if (root.GetComponent<PNPresenceFallbackView>() == null) root.AddComponent<PNPresenceFallbackView>();
    }

#if UNITY_EDITOR
    // Edit Mode previews only (Assets/Tests/Core/PNStarPresencePreview): show a phase at a time without a session, so the look is drawn by the game's own views.
    public void ShowForPreview(PNEntranceTiming entranceTiming, PNExitTiming exitTiming, PNPresencePhase shown, double seconds)
    {
        configured = true; useEntrance = entranceTiming != null; entrance = entranceTiming; exit = exitTiming;
        phase = shown; elapsed = seconds; awaitingImage = false;
    }
#endif

    // Back to nothing (the entity goes back to its pool, or its next character has no entrance or exit).
    public void Clear()
    {
        ReleaseRuntime();
        configured = authority = useEntrance = false; entrance = null; exit = null; entranceId = exitId = entranceLook = exitLook = default;
        live.Remove(this);
    }

    private void ReleaseRuntime()
    {
        lease?.Dispose(); lease = null;
        if (stat != null) { stat.Died -= OnDied; stat.Absent = false; }
        stat = null; clock = null; context = null;
        phase = PNPresencePhase.Active; elapsed = waiting = 0; published = awaitingImage = retired = false;
        PhaseChanged = null; Departed = null;
    }

    // ---- load steps ----
    public int LoadOrder => 95;
    public IEnumerable<Type> Dependencies => Type.EmptyTypes;

    public void Load(EveEntityLoadContext value)
    {
        if (context != null) throw new InvalidOperationException("Presence already loaded.");
        context = value ?? throw new ArgumentNullException(nameof(value));
        stat = GetComponent<PNStat>(); clock = GetComponent<EveTimeScale>();
        phase = useEntrance ? PNPresencePhase.Arriving : PNPresencePhase.Active; elapsed = 0;
        // A client cannot know yet whether the host played the entrance: a character with one stays out of the world until the host's image says.
        awaitingImage = configured && !authority && entrance != null;
        ApplyAbsent();
    }

    public void CommitEntity(EveEntityLoadContext value) { ApplyAbsent(); }

    public void EntityPublished(EveEntityLoadContext value)
    {
        published = true;
        if (!configured || stat == null) return;
        if (authority) { stat.Died += OnDied; ApplyLocks(); }
    }

    public void Unload() { ReleaseRuntime(); }

    // ---- sync ----
    public EveId StateId => State;

    public void OnBound(PNSyncService service, PNSyncTarget value)
    {
        if (!configured) return;
        sync = service; target = value; appliedRevision = 0;
        if (service.IsAuthority) { syncLease = service.RegisterSource(target, this); service.MarkDirty(target, State); }
        else syncLease = service.RegisterSink(target, this);
    }

    public void OnUnbound()
    {
        syncLease?.Dispose(); syncLease = null; sync = null; target = default; appliedRevision = 0;
    }

    private void Publish()
    {
        if (sync == null || !sync.IsAuthority || sync.IsDisposed) return;
        sync.MarkDirty(target, State);
    }

    // { p: phase, e: seconds into it, h: host time then, ep: time epoch, n: [arriving, dormant, waking, greyLevel] or null, x: [grey, hold, vanish, greyLevel] or null }
    public JToken Capture()
    {
        var row = new JObject { ["p"] = (int)phase, ["e"] = elapsed };
        if (TrySample(out var now)) { row["h"] = now.Host; row["ep"] = now.Epoch.ToString("N"); }
        var e = Entrance;
        row["n"] = e == null ? null : new JArray(e.Arriving, e.Dormant, e.Waking, e.GreyLevel);
        row["x"] = exit == null ? null : new JArray(exit.Grey, exit.Hold, exit.Vanish, exit.GreyLevel);
        return row;
    }

    public void Apply(JToken value, ulong revision)
    {
        if (sync == null || sync.IsAuthority || revision <= appliedRevision) return;
        if (!(value is JObject row) || row.Count > 6) throw new FormatException("Presence image.");
        int p = Int(row["p"]);
        if (p < 0 || p > (int)PNPresencePhase.Departing) throw new FormatException("Presence phase.");
        double e = Number(row["e"]);
        if (e < 0 || e > PNPresenceLimits.MaxPhaseSeconds * 3) throw new FormatException("Presence elapsed.");
        PNEntranceTiming n = null; PNExitTiming x = null;
        if (row["n"] != null && row["n"].Type != JTokenType.Null)
        {
            var a = Numbers(row["n"]);
            n = new PNEntranceTiming(a[0], a[1], a[2], a[3]);
        }
        if (row["x"] != null && row["x"].Type != JTokenType.Null)
        {
            var a = Numbers(row["x"]);
            x = new PNExitTiming(a[0], a[1], a[2], a[3]);
        }
        // Project the image to now: it may be old (a late joiner gets the image written when the phase last changed).
        if (row["h"] != null && row["ep"]?.Type == JTokenType.String && Guid.TryParseExact((string)row["ep"], "N", out var epoch) && TrySample(out var now) && now.Ready && now.Epoch == epoch)
            e += Math.Max(0d, now.Host - Number(row["h"]));
        appliedRevision = revision;
        useEntrance = n != null; if (n != null) entrance = n;
        exit = x;
        awaitingImage = false;
        var next = (PNPresencePhase)p;
        // The client never moves back from Departing on its own death view.
        if (phase == PNPresencePhase.Departing && next != PNPresencePhase.Departing && stat != null && stat.IsDead) return;
        phase = next; elapsed = e;
        RunOn();
        ApplyAbsent();
    }

    private bool TrySample(out PNTimeSample sample)
    {
        sample = default;
        var session = context?.Session ?? sync?.Session;
        if (session == null || !session.IsActive) return false;
        try { sample = PNTimeService.For(session).Sample(); return sample.Ready; }
        catch (InvalidOperationException) { return false; }
    }

    private static int Int(JToken t) { if (t?.Type != JTokenType.Integer) throw new FormatException("Presence integer."); return (int)t; }
    private static double Number(JToken t)
    {
        if (t == null || t.Type != JTokenType.Float && t.Type != JTokenType.Integer) throw new FormatException("Presence number.");
        double v = (double)t; if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException("Presence number."); return v;
    }
    private static double[] Numbers(JToken t)
    {
        if (!(t is JArray a) || a.Count != 4) throw new FormatException("Presence timing.");
        var v = new double[4]; for (int i = 0; i < 4; i++) v[i] = Number(a[i]); return v;
    }

    // ---- time ----
    private void Update()
    {
        if (!configured || context == null) return;
        if (awaitingImage)
        {
            waiting += Time.unscaledDeltaTime;
            if (waiting >= ImageWaitSeconds) { awaitingImage = false; ApplyAbsent(); }
            return;
        }
        // A client sees the death through the replicated stat before the host's Departing image arrives.
        if (!authority && stat != null && stat.IsDead && phase != PNPresencePhase.Departing && exit != null) { phase = PNPresencePhase.Departing; elapsed = 0; ApplyAbsent(); }
        if (!published) return;
        float dt = clock != null ? clock.DeltaTime : (float)context.GameplayDelta(Time.deltaTime);
        if (dt <= 0f) return;
        elapsed += dt;
        RunOn();
    }

    // Advances through the phases the elapsed time has passed (the entrance phases; a client also plays the exit to its end without removing anything).
    private void RunOn()
    {
        while (true)
        {
            if (phase == PNPresencePhase.Arriving || phase == PNPresencePhase.Dormant || phase == PNPresencePhase.Waking)
            {
                double length = entrance?.Length(phase) ?? 0d;
                if (elapsed < length) return;
                elapsed -= length;
                Enter(phase == PNPresencePhase.Arriving ? PNPresencePhase.Dormant : phase == PNPresencePhase.Dormant ? PNPresencePhase.Waking : PNPresencePhase.Active);
                continue;
            }
            if (phase == PNPresencePhase.Departing && exit != null && authority && !retired && elapsed >= exit.Total + RetireMargin) Retire();
            return;
        }
    }

    private void Enter(PNPresencePhase next)
    {
        phase = next;
        ApplyAbsent();
        if (!authority) return;
        ApplyLocks();
        Publish();
        try { PhaseChanged?.Invoke(this, next); } catch (Exception error) { Debug.LogException(error, this); }
    }

    private void OnDied(PNDamageResult result)
    {
        if (!authority || phase == PNPresencePhase.Departing || exit == null) return;
        elapsed = 0;
        Enter(PNPresencePhase.Departing);
    }

    private void Retire()
    {
        retired = true;
        var position = transform.position;
        try { Departed?.Invoke(this, position); } catch (Exception error) { Debug.LogException(error, this); }
        var host = context != null ? PNEntityHosts.Find(context.Session) : null;
        var loader = GetComponent<EveEntityLoader>();
        // An entity not built through the host (one placed in a scene) cannot be removed by it: it stays, its look already gone.
        if (host != null && loader != null) host.Retire(loader);
    }

    // ---- gameplay of the phase ----
    private void ApplyAbsent()
    {
        if (stat == null) return;
        stat.Absent = configured && (awaitingImage || phase == PNPresencePhase.Arriving || phase == PNPresencePhase.Dormant);
    }

    private void ApplyLocks()
    {
        if (!authority || !published) return;
        EveId[] locks = phase == PNPresencePhase.Arriving || phase == PNPresencePhase.Dormant ? ArrivingLocks : phase == PNPresencePhase.Waking ? WakingLocks : null;
        var previous = lease; lease = null;
        if (locks != null)
        {
            var controls = GetComponent<PNControlManager>();
            if (controls != null) lease = controls.State.Acquire("presence:" + phase.ToString().ToLowerInvariant(), locks);
        }
        previous?.Dispose();
    }

    private void OnDestroy() { ReleaseRuntime(); OnUnbound(); live.Remove(this); }
}
#endif
