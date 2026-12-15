using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: A real Player review of the slanted shadow of a RIGGED puppet (Docs/PlaceablePlan.md 10.13 and 10.24). The Hall and the first room only hold flat bodies (Eve, Dummy), so this puts a rigged
//     puppet (the Starweaver prop, like the Editor review) beside the player in the Hall and again in the first room of a solo run, checks its PNGroundShadow shows the slanted shadow alone (and
//     the soft ellipse comes back when puppet shadows are off) and saves frames from the game's own camera. Active only with `--pn-puppetshadow-review=<folder> --pn-auto-start=hall`; windowed.
//     Nothing here judges the picture: the frames are what is looked at.
// VI: Kiểm bằng Player thật bóng nghiêng của con rối CÓ LƯỚI: đặt Starweaver cạnh nhân vật ở Hall rồi ở phòng đầu của một lần chơi một mình, chụp khung hình bằng camera của game.
public sealed class PNPuppetShadowPlayReview : MonoBehaviour
{
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>();
    private static readonly List<string> errors = new List<string>();
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private void Say(string text) { log.Add(text); Debug.Log("PuppetShadowReview " + text); }
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-puppetshadow-review=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-puppetshadow-review=") == null) return;
        var go = new GameObject("PNPuppetShadowPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNPuppetShadowPlayReview>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-puppetshadow-review="); Directory.CreateDirectory(folder); Application.runInBackground = true;
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log));
        Application.Quit(fails == 0 ? 0 : 1);
    }

    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        Say("TIMEOUT waiting for " + what);
    }

    private IEnumerator Shot(string name)
    {
        yield return new WaitForSeconds(.4f); yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
        yield return new WaitForSeconds(.6f);
    }

    private IEnumerator Puppet(string where)
    {
        var actor = PNLocalWorldContext.Current?.Actor;
        Verdict(where + ": the local actor is known", actor != null);
        if (actor == null) yield break;
        var puppetObject = new GameObject("Review Puppet " + where);
        puppetObject.transform.position = actor.transform.position + new Vector3(1.7f, 0, .2f);
        SceneManager.MoveGameObjectToScene(puppetObject, actor.gameObject.scene);   // the ground ray goes through the world's own physics scene, like a spawned body's
        var prop = puppetObject.AddComponent<PNVisualProp>();
        try { prop.Build(EveRegistrySession.Context.Registry); } catch (Exception error) { Verdict(where + ": the rigged puppet is built", false, error.Message); Destroy(puppetObject); yield break; }
        Verdict(where + ": the rigged puppet is built", prop.Actor != null);
        var ground = PNGroundShadow.Ensure(puppetObject, null);
        for (int i = 0; i < 20; i++) yield return null;
        var own = actor.GetComponentInChildren<PNGroundShadow>(true);
        Verdict(where + ": the rigged puppet's shadow is the slanted shadow alone", ground != null && ground.Visible && ground.Slanted && !ground.GetComponent<SpriteRenderer>().enabled,
            ground == null ? "no shadow" : "visible " + ground.Visible + " slanted " + ground.Slanted);
        // the profile's character decides: a rigged one (Gura) is slanted like the review puppet, a flat one (Eve) keeps the soft ellipse; both must show a shadow
        Verdict(where + ": the player's own shadow is shown", own != null && own.Visible, own == null ? "none" : "visible " + own.Visible + " slanted " + own.Slanted);
        yield return Shot(where + "_puppet_slanted");
        PNDrawnShadows.Puppets = false; yield return null; yield return null;
        Verdict(where + ": with puppet shadows off the soft ellipse comes back", ground != null && ground.Visible && !ground.Slanted && ground.GetComponent<SpriteRenderer>().enabled);
        yield return Shot(where + "_puppet_ellipse");
        PNDrawnShadows.Puppets = true; yield return null;
        Destroy(puppetObject);
    }

    private IEnumerator Run()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady && PNLocalWorldContext.Current?.Actor != null, 120);
        yield return new WaitForSeconds(3f);
        yield return Puppet("hall");
        PNGameFlow.StartRoguelite(PNFlowMode.Offline);
        yield return Wait("the run is playing", () => EveRegistrySession.IsReady && Game != null && Game.Runs.Phase == PNRunPhase.Playing && Game.Runs.Room != null && !PNGameFlow.Busy, 120);
        yield return new WaitForSeconds(2f);
        yield return Puppet("room");
    }
}
