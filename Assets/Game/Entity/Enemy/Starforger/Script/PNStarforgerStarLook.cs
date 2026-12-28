#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: What a summoned Starforger star looks like, on every machine. Where the star's behavior runs (PNStarforgerStarSummon, the authority) it is moved by it, with the star's own rhythm; on every other machine it goes by the
//     star's entity clock from the moment the star is there. The flash of a shot comes from the bolt itself, which every machine starts (PNStarforgerBoltProjectile), so nothing about the picture has to travel.
//     Only the 0.15 s of gathering light before a shot is missing where the behavior does not run: nobody told that machine that a shot is coming.
// VI: Hình của ngôi sao triệu hồi, có trên mọi máy. Máy chạy hành vi thì hành vi dẫn; máy khác tự chạy theo đồng hồ của ngôi sao. Chớp lúc bắn lấy từ chính viên đạn.
[DisallowMultipleComponent]
public sealed class PNStarforgerStarLook : MonoBehaviour
{
    private const float ForgeReach = 2.5f, ShotReach = .5f;
    private static readonly List<PNStarforgerStarLook> shown = new List<PNStarforgerStarLook>();
    // Since this machine started: stars drawn and shots flashed (evidence for the checks).
    public static int Drawn, Flashed;
    private PNStarforgerStarVisual visual; private PNBehaviorSkill runner; private EveEntityLoader loader; private EveTimeScale clock; private bool driven, running; private float age; private Vector3 position; private Vector3? shot;
    public bool Running => running;

    // By the star's behavior, from its first tick on.
    public void Drive(Vector3 at, Vector3 forge) { driven = true; Begin(at, forge); }
    public void Step(float seconds, float charge)
    {
        if (!running) return; age = seconds;
        if (shot.HasValue) { visual.Flash(shot.Value, age); shot = null; }
        visual.Advance(age, charge);
    }
    public void Render(Camera camera) { if (running) visual.Render(camera); }
    public void Clear() { shown.Remove(this); visual?.Dispose(); visual = null; driven = running = false; shot = null; age = 0f; }
    // A bolt left `from`: the star that hangs there flashes.
    public static void Shot(UnityEngine.SceneManagement.Scene scene, Vector3 from, Vector3 way)
    {
        PNStarforgerStarLook best = null; float near = ShotReach * ShotReach;
        foreach (var star in shown)
        {
            if (star == null || !star.running || star.gameObject.scene != scene) continue;
            var d = star.position - from; d.y = 0f; if (d.sqrMagnitude < near) { near = d.sqrMagnitude; best = star; }
        }
        if (best == null) return; best.shot = way; Flashed++;
    }

    private void Begin(Vector3 at, Vector3 forge)
    {
        if (visual == null) visual = new PNStarforgerStarVisual(transform, gameObject.layer);
        position = at; age = 0f; shot = null; visual.Begin(at, forge); if (!running) { running = true; shown.Add(this); Drawn++; }
    }
    private void Awake() { runner = GetComponent<PNBehaviorSkill>(); loader = GetComponent<EveEntityLoader>(); clock = GetComponent<EveTimeScale>(); }
    private void Update()
    {
        if (driven || loader == null || !loader.IsReady || runner != null && runner.CanExecuteBehavior) return;
        if (!running) { Begin(transform.position, Forge()); return; }
        Step(age + (clock != null && clock.isActiveAndEnabled ? clock.DeltaTime : Time.deltaTime), 0f);
    }
    // The star comes out of the forge of the Starforger that is making one beside it; one that hung here before this machine saw it just lights up.
    private Vector3 Forge()
    {
        var at = transform.position; var from = at + Vector3.up * .2f; float near = ForgeReach * ForgeReach;
        foreach (var maker in FindObjectsByType<PNStarforgerPresentation>())
        {
            if (!maker.IsForging || maker.gameObject.scene != gameObject.scene) continue;
            var d = maker.transform.position - at; d.y = 0f; if (d.sqrMagnitude < near) { near = d.sqrMagnitude; from = maker.ForgePosition; }
        }
        return from;
    }
    private void OnDisable() => Clear();
    private void OnDestroy() => Clear();
}
#endif
