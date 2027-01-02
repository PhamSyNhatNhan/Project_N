#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: Draws the entrance and exit looks of every entity in the world (Docs/EnemyEntranceExitPlan.md P4/P5) in one batch per look, after the entities moved.
//     A look is picked by the `Look` of the registered entrance / exit the character declared (the definition's own id unless it names another look, so a mod's entrance can borrow one): theme Star (project_n:entrance.falling_star, project_n:exit.star_dust) draws the
//     falling star and the star dust (PNStarPresenceFx). An entrance or exit without a look here still plays: its phases, and the puppet's own dissolve / grey (PNVisualBody).
//     It reads only PNEntityPresence (phase, time in it, timings) on whatever machine it runs, so a client and a late joiner draw the same picture; it never touches gameplay.
//     At most MaxFallingStars stars fall at once (more land without their fall). One object for the whole application, made on the first presence in Play Mode.
// VI: Vẽ hình entrance / exit của mọi entity theo lô; theme Star = sao rơi + bụi sao. Chỉ đọc presence, không đụng gameplay.
[DefaultExecutionOrder(1000)]
public sealed class PNPresenceLookSystem : MonoBehaviour
{
    public const int MaxFallingStars = 12;
    // A lying puppet: how tall and how long the body is where the motes leave it.
    public const float LyingHeight = .35f, LyingLength = .9f;
    private static PNPresenceLookSystem instance;
    // How many entrances / exits the last frame drew (checks).
    public static int EntrancesDrawn { get; private set; }
    public static int ExitsDrawn { get; private set; }
    // Of the entrances, the stars still falling (never more than MaxFallingStars).
    public static int FallingDrawn { get; private set; }
    private PNStarPresenceFx star;
    private readonly List<PNEntityPresence> arriving = new List<PNEntityPresence>();

    public static void Ensure()
    {
        if (instance != null || !Application.isPlaying) return;
        var node = new GameObject("PN Presence Looks") { hideFlags = HideFlags.HideInHierarchy };
        DontDestroyOnLoad(node);
        instance = node.AddComponent<PNPresenceLookSystem>();
    }

    private void LateUpdate()
    {
        var live = PNEntityPresence.Live;
        var camera = PNCameraFacing.ResolveCamera(null, true);
        bool any = false;
        if (camera != null)
            for (int i = 0; i < live.Count; i++) { var p = live[i]; if (Drawn(p) && Looks(p)) { any = true; break; } }
        EntrancesDrawn = ExitsDrawn = FallingDrawn = 0;
        if (!any) { if (star != null) { star.Begin(); star.End(); } return; }
        if (star == null) { star = new PNStarPresenceFx(); star.Persist(); }
        star.Begin();
        arriving.Clear();
        for (int i = 0; i < live.Count; i++)
        {
            var p = live[i];
            if (!Drawn(p)) continue;
            var position = p.transform.position;
            if (p.Phase == PNPresencePhase.Departing)
            {
                if (p.Exit == null || p.ExitLook != PNPresenceIds.StarDust) continue;
                Size(p, out float height, out float length);
                star.Exit(camera, position, (float)p.Elapsed, p.Exit, Seed(p, position), height, length); ExitsDrawn++;
            }
            else if (p.Phase != PNPresencePhase.Active && p.Entrance != null && p.EntranceLook == PNPresenceIds.FallingStar)
            {
                bool falls = p.Phase != PNPresencePhase.Arriving || arriving.Count < MaxFallingStars;
                if (p.Phase == PNPresencePhase.Arriving) { if (!falls) continue; arriving.Add(p); FallingDrawn++; }
                star.Entrance(camera, position, p.Phase, (float)p.Elapsed, p.Entrance, Seed(p, position)); EntrancesDrawn++;
            }
        }
        star.End();
    }

    private static bool Drawn(PNEntityPresence p) => p != null && p.Configured && !p.AwaitingImage && p.isActiveAndEnabled;
    private static bool Looks(PNEntityPresence p) =>
        p.Phase == PNPresencePhase.Departing ? p.Exit != null && p.ExitLook == PNPresenceIds.StarDust
        : p.Phase != PNPresencePhase.Active && p.Entrance != null && p.EntranceLook == PNPresenceIds.FallingStar;

    // The same on every machine: from where the body is (it does not move while it arrives or lies dead).
    private static int Seed(PNEntityPresence p, Vector3 position) => Mathf.RoundToInt(position.x * 37f) * 73856093 ^ Mathf.RoundToInt(position.z * 37f) * 19349663;

    private static void Size(PNEntityPresence p, out float height, out float length)
    {
        var body = p.GetComponent<PNVisualBody>();
        if (body != null && body.Actor != null) { height = LyingHeight; length = LyingLength; return; }
        var capsule = p.GetComponent<CapsuleCollider>();
        height = capsule != null ? Mathf.Clamp(capsule.height, .2f, 3f) : 1f; length = capsule != null ? Mathf.Clamp(capsule.radius * 2f, .2f, 2f) : .5f;
    }

    private void OnDestroy() { star?.Dispose(); star = null; if (instance == this) instance = null; }
}
#endif
