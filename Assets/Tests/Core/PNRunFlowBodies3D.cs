#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: 3D bodies in a real Player (Docs/Entity3DPlan.md E1): `-pn-run-flow-scenario=body3d`. Orlo walks round Gura in the first room (pictures), then the cost in turn of: no body, three, twenty-four, one that fills about a quarter of the screen.
//     Each is measured twice with an empty stretch before it, so a slow drift of the machine shows. The bodies are only pictures here: entities get them in E2.
// VI: Thân 3D trên bản thật: Orlo đi quanh Gura (chụp ảnh), rồi đo lần lượt không có, 3 con, 24 con, và một con chiếm khoảng một phần tư màn hình.
public sealed partial class PNRunFlowPlayReview
{
    private IEnumerator Bodies3D()
    {
        var hub = EveRegistrySession.Current; var player = Player; var floor = player.GetComponent<CapsuleCollider>().bounds.min.y; var centre = player.transform.position; centre.y = floor; var made = new List<PNModelActor>();
        var orlo = hub.Get<PNVisualModelDefinition>().Get(EveId.Parse("project_n:orlo")); Check(PNBodyModels.Count == 2, "the loading screen read the 3D bodies (" + PNBodyModels.LoadMilliseconds.ToString("0.0") + " ms)");
        PNModelActor Body(PNVisualModelDefinition d, Vector3 at) { var a = new GameObject("3D body").AddComponent<PNModelActor>(); a.transform.position = at; a.Bind(d, hub); made.Add(a); return a; }
        void Clear() { foreach (var a in made) if (a != null) Destroy(a.gameObject); made.Clear(); }
        var body = Body(orlo, centre + Vector3.right * .6f); Check(!body.Broken, "Orlo stands in the room"); yield return Seconds(.5f); yield return Shot("idle");
        body.Play("walk"); float t = 0, shown = 0; var was = body.transform.position; while (t < 7f)
        {
            yield return null; t += Time.deltaTime; float a = Mathf.PI / 2 - 2 * Mathf.PI * t / 7f; var at = centre + new Vector3(Mathf.Sin(a) * .6f, 0, Mathf.Cos(a) * .42f); body.transform.position = at; body.Face(at - was); was = at;
            if (t > shown) { shown += 1.16f; yield return Shot("walk"); }
        }
        body.transform.position = centre + new Vector3(.45f, 0, -.12f); body.Face(Vector3.back); body.Play("greet", true); yield return Seconds(.55f); yield return Shot("greet"); body.Play("doze"); yield return Seconds(1.5f); yield return Shot("doze"); Clear();

        QualitySettings.vSyncCount = 0; Application.targetFrameRate = Application.isMobilePlatform ? 120 : -1;
        lines.Add("LOAD machine: " + SystemInfo.processorType + ", " + SystemInfo.graphicsDeviceName + ", " + Screen.width + " x " + Screen.height + ", quality " + QualitySettings.names[QualitySettings.GetQualityLevel()] + ", development build " + Debug.isDebugBuild);
        var timing = new FrameTiming[1]; void Take(LoadPart part)
        {
            part.Frame.Add(Time.unscaledDeltaTime * 1000d); FrameTimingManager.CaptureFrameTimings(); if (FrameTimingManager.GetLatestTimings(1, timing) == 0) return;
            double main = timing[0].cpuMainThreadFrameTime - timing[0].cpuMainThreadPresentWaitTime; if (main > 0 && main < 1000) part.Main.Add(main); if (timing[0].gpuFrameTime > 0 && timing[0].gpuFrameTime < 1000) part.Card.Add(timing[0].gpuFrameTime);
        }
        var large = new PNVisualModelDefinition(EveId.Parse("project_n:test_orlo_large"), "", orlo.Model, 3.1f, 3f, 1.2f, orlo.Ink, orlo.Outline, orlo.Lean, orlo.Turn, orlo.Anchor, orlo.States.ToDictionary(x => x.Key, x => x.Value), orlo.Sockets.ToDictionary(x => x.Key, x => x.Value));
        var scenes = new (string Name, Action Make)[] { ("none", () => { }), ("3 small", () => { for (int i = 0; i < 3; i++) Body(orlo, centre + new Vector3(i * .5f - .5f, 0, -.5f)).Play("walk"); }), ("24 small", () => { for (int i = 0; i < 24; i++) Body(orlo, centre + new Vector3(i % 8 * .45f - 1.6f, 0, i / 8 * .5f - .9f)).Play("walk"); }), ("one large", () => Body(large, centre + Vector3.back * 1.2f).Play("walk")) };
        var parts = scenes.ToDictionary(x => x.Name, x => new LoadPart()); for (int round = 0; round < 2; round++) foreach (var scene in scenes)
        {
            Clear(); yield return null; scene.Make(); foreach (var a in made) a.Face(Vector3.back + Vector3.right * .4f, true); yield return Seconds(.8f); float end = Time.realtimeSinceStartup + 5f; while (Time.realtimeSinceStartup < end) { yield return null; Take(parts[scene.Name]); }
            if (round == 0) { yield return Shot("load_" + scene.Name.Replace(' ', '_')); yield return null; }
        }
        Clear(); foreach (var scene in scenes) Report(scene.Name, parts[scene.Name]); Check(parts.Values.All(x => x.Frame.Count > 30), "every scene was measured");
    }

    // A monster with a 3D body in a real fight (E2, `-pn-run-flow-scenario=orlo --pn-content-test`): its entrance, then a blow, its armour broken, its size, its death. The fight between is WatchBlessed.
    private IEnumerator SolidArrives(PNRoomDirector room)
    {
        for (int i = 0; i < 4 && !failed; i++) { var one = room.Enemies.FirstOrDefault(x => x != null && x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:test_orlo_keeper"); if (one != null) StartCoroutine(ShotAt("solid_arrives_" + i, one.transform.position)); yield return Seconds(.45f); }
    }
    private IEnumerator SolidSuffers(PNRoomDirector room)
    {
        var all = room.Enemies.Where(x => x != null && x.GetComponent<PNStat>().CharacterId.ToString() == "project_n:test_orlo_keeper").ToArray(); var body = all[0].GetComponent<PNVisualBody>(); var model = body.Picture as PNModelActor; var stat = all[0].GetComponent<PNEnemyStat>(); var source = PNCombatSource.Capture(Player.GetComponent<PNStat>());
        if (!Check(model != null && body.Actor == null && !model.Broken && all.All(x => x.GetComponent<PNVisualBody>().Picture is PNModelActor), "both monsters have a body in 3D")) yield break;
        Check(PNBodyModels.Count >= 2, "the loading screen read every 3D body"); Check(Mathf.Abs(model.transform.position.y - model.GroundY) < .12f, "it stands on the floor (" + model.transform.position.y + " over " + model.GroundY + ")");
        void Strike(double amount, EveId kind) => stat.ReceiveDamage(source.Snapshot.CreateDamage(amount, false, 0, kind)); bool hurt = false; double was = stat.GetCurrent(PNContentIds.Health);
        for (int i = 0; i < 12 && !hurt; i++) { Strike(40, PNContentIds.True); for (float t = 0; t < .5f && !hurt; t += Time.unscaledDeltaTime) { hurt = model.Animator.State == "hurt"; yield return null; } } if (hurt) { yield return Seconds(.06f); StartCoroutine(ShotAt("solid_hurt", all[0].transform.position)); }
        Check(hurt && stat.GetCurrent(PNContentIds.Health) < was, "a blow shows on it"); stat.SetSource(EveId.Parse("test:large"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); stat.SetCurrent(PNContentIds.Health, 1e6);
        float end = Time.realtimeSinceStartup + 12f; while (!body.LoricaBroken && Time.realtimeSinceStartup < end) { Strike(400, PNContentIds.Physical); yield return Seconds(.12f); }
        if (Check(body.LoricaBroken, "its armour breaks")) { StartCoroutine(ShotAt("solid_glass", all[0].transform.position)); yield return Seconds(.12f); StartCoroutine(ShotAt("solid_glass_2", all[0].transform.position)); yield return Seconds(.7f); StartCoroutine(ShotAt("solid_broken", all[0].transform.position)); Check(model.Animator.State == "stun" && model.Grey > .1f, "it is stunned and grey (" + model.Animator.State + ", " + model.Grey + ")"); }
        end = Time.realtimeSinceStartup + 20f; while (body.LoricaBroken && Time.realtimeSinceStartup < end) yield return null; yield return Seconds(.5f); Check(!body.LoricaBroken && model.Animator.State != "stun" && model.Grey < .05f, "and recovers (" + model.Animator.State + ")");
        Strike(1e12, PNContentIds.True); yield return Seconds(.25f); StartCoroutine(ShotAt("solid_dies", model.transform.position)); yield return Seconds(.35f); if (model != null) StartCoroutine(ShotAt("solid_dies_2", model.transform.position)); yield return Seconds(3f); Check(model == null, "its death leaves nothing behind"); Check(body == null || !body.Active, "and the entity is gone");
    }
}
#endif
