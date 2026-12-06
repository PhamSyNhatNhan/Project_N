#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: Frames of the presence look on a real puppet (Docs/EnemyEntranceExitPlan.md P3), in Edit Mode, with baked and live ink: full colour, grey and slumped while the strings come down (Dormant),
//     colour coming back while it is pulled up (Waking), grey after a Lorica break, and a death that greys then fades. The phases themselves are played by PNEntityPresence in the Player run flow;
//     here the puppet is driven the way the presence drives it. Disposable preview scene; nothing authored is changed.
// VI: Chụp khung hình con rối thật: xám khi gục, màu trở lại khi kéo dậy, xám khi Lorica vỡ, chết rồi mờ; cả mực baked và live.
public static partial class PNVisualEditorChecks
{
    public static string RunPresenceLook(string outputDirectory = "G:/ProjectN_Camera/PresenceLook")
    {
        if (EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play Mode first.");
        int checks = 0; var report = new List<string>(); var ink = PNVisualPaperSettings.Ink;
        string baseDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "StreamingAssets", "BaseContent"));
        PNVisualPacks.Clear(); PNVisualPacks.Set("project_n", baseDirectory);
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() },
            new[] { new EveContentDocument("visual", File.ReadAllText(Path.Combine(baseDirectory, "visual", "humanoid.json")), "project_n"), new EveContentDocument("starweaver", File.ReadAllText(Path.Combine(baseDirectory, "visual", "starweaver.json")), "project_n"),
                    new EveContentDocument("strings", File.ReadAllText(Path.Combine(baseDirectory, "visual", "strings.json")), "project_n") });
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/VisualTest/Prefab/VisualTest.prefab");
        try
        {
            foreach (var mode in new[] { PNInkMode.Baked, PNInkMode.LiveActors })
            {
                PNVisualPaperSettings.Ink = mode; PNVisualRuntime.Release();
                string tag = mode == PNInkMode.Baked ? "baked" : "live";
                Stage stage = null; GameObject instance = null;
                try
                {
                    stage = new Stage(); stage.Camera.orthographicSize = .5f; stage.Camera.transform.position = new Vector3(0f, .42f, -5f);
                    instance = UnityEngine.Object.Instantiate(prefab); SceneManager.MoveGameObjectToScene(instance, stage.Scene);
                    var body = instance.GetComponent<PNVisualBody>();
                    var character = new EveCharacterDefinition(EveId.Parse("project_n:starweaver_look"), new List<EveInitialStat>(), null, "", Newtonsoft.Json.Linq.JObject.Parse("{'body':{'visual':'project_n:starweaver','build':'short'}}"));
                    Require(body.Begin(character, hub), "the Starweaver puppet begins"); checks++;
                    var actor = body.Actor; var facing = actor.GetComponent<PNCameraFacingTarget>(); facing.ViewCamera = stage.Camera; facing.Align();
                    void Run(float seconds) { for (float t = 0; t < seconds; t += .05f) { actor.Tick(.05f); body.Feed(.05f); } facing.Align(); }
                    float Saturation(Texture2D image)
                    {
                        // Mean chroma of the pixels that are not background: a grey puppet has less.
                        var bg = stage.Camera.backgroundColor; double sum = 0; int n = 0;
                        foreach (var p in image.GetPixels32())
                        {
                            float r = p.r / 255f, g = p.g / 255f, b = p.b / 255f;
                            if (Mathf.Abs(r - bg.r) < .04f && Mathf.Abs(g - bg.g) < .04f && Mathf.Abs(b - bg.b) < .04f) continue;
                            sum += Mathf.Max(r, Mathf.Max(g, b)) - Mathf.Min(r, Mathf.Min(g, b)); n++;
                        }
                        return n > 0 ? (float)(sum / n) : 0f;
                    }
                    string Shot(string name) => Path.Combine(outputDirectory, tag + "_" + name + ".png");
                    Run(.5f); float full = Saturation(stage.Capture(Shot("1_active")));
                    // Dormant: grey, slumped, the strings coming down.
                    actor.SetGrey(.65f); body.StartEntrance(.6f); Run(.3f);
                    float grey = Saturation(stage.Capture(Shot("2_dormant_grey_strings")));
                    Require(grey < full * .6f, tag + ": the lifeless puppet is grey (chroma " + grey.ToString("0.000") + " vs " + full.ToString("0.000") + ")"); checks++;
                    // Waking: the colour comes back while the recover motion pulls it up.
                    Run(.35f); actor.SetGrey(.3f); Run(.2f); stage.Capture(Shot("3_waking"));
                    actor.SetGrey(0f); Run(1.2f); float back = Saturation(stage.Capture(Shot("4_active_again")));
                    Require(Mathf.Abs(back - full) < full * .25f, tag + ": the colour is back (chroma " + back.ToString("0.000") + ")"); checks++;
                    // A Lorica break greys it like a lost soul.
                    bool broken = true; body.BreakSource = () => broken; Run(.6f);
                    float lorica = Saturation(stage.Capture(Shot("5_lorica_broken")));
                    Require(lorica < full * .6f, tag + ": a Lorica break greys the puppet (chroma " + lorica.ToString("0.000") + ")"); checks++;
                    broken = false; Run(1.5f); body.BreakSource = null;
                    // Death (star_dust numbers): strings cut, grey, then faded half way, then gone.
                    actor.CutStrings(); actor.Play("dead"); actor.SetGrey(.65f); Run(.6f); stage.Capture(Shot("6_dead_grey"));
                    actor.SetFade(.5f); Run(.1f); int half = stage.Painted(); stage.Capture(Shot("7_dissolving"));
                    actor.SetFade(0f); Run(.1f); stage.Capture(null); int gone = stage.Painted();
                    Require(gone < 50, tag + ": a faded body leaves nothing on screen (" + gone + " pixels, " + half + " half way)"); checks++;
                    report.Add(tag + " chroma full " + full.ToString("0.000") + ", dormant " + grey.ToString("0.000") + ", lorica " + lorica.ToString("0.000") + ", back " + back.ToString("0.000"));
                    body.Clear();
                }
                finally
                {
                    if (instance != null) UnityEngine.Object.DestroyImmediate(instance);
                    if (stage != null) { stage.Dispose(); }
                }
            }
        }
        finally { PNVisualPaperSettings.Ink = ink; PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        return "PASS " + checks + " presence look checks; " + string.Join("; ", report) + "; frames in " + outputDirectory;
    }
}
#endif
