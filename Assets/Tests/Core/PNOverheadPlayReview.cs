#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using EveEngine;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The overhead views (health ring, Buff row) skip work when nothing changed. This review looks at what is on screen at the end of a frame, makes every skipped step happen again in the same frame and compares: place, size and
//     every inline style must come out the same. It rides on any review that plays with monsters: write an output directory into `.utmp/OverheadTrigger.txt` before Play Mode; `result.txt` and pictures there.
// VI: Thanh máu và hàng Buff trên đầu bỏ qua việc thừa khi không có gì đổi. Bài này đọc hình ở cuối khung, bắt làm lại mọi bước đã bỏ qua rồi so: chỗ, cỡ và mọi style phải y như cũ.
public sealed class PNOverheadPlayReview : MonoBehaviour
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private string output; private readonly List<string> lines = new List<string>(); private readonly HashSet<string> said = new HashSet<string>();
    private int frames, views, withBuffs, cameIntoSight, different; private bool finished;
    private static string Trigger => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "OverheadTrigger.txt");
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Begin()
    {
        if (!File.Exists(Trigger)) return;
        var directory = File.ReadAllText(Trigger).Trim(); File.Delete(Trigger); Directory.CreateDirectory(directory);
        var go = new GameObject("PN Overhead Review"); DontDestroyOnLoad(go); go.AddComponent<PNOverheadPlayReview>().output = directory;
    }
    private static object Get(object target, string field) => target.GetType().GetField(field, Any).GetValue(target);
    private static void Set(object target, string field, object value) => target.GetType().GetField(field, Any).SetValue(target, value);
    private static void Call(object target, string method, params object[] with) => target.GetType().GetMethod(method, Any).Invoke(target, with);
    private IEnumerator Start()
    {
        float real = Time.realtimeSinceStartup + 120; PNUiRuntime ui = null; IDictionary worlds = null;
        while (Time.realtimeSinceStartup < real) { ui = FindFirstObjectByType<PNUiRuntime>(); if (ui != null) { worlds = (IDictionary)Get(ui, "worlds"); if (worlds.Count >= 6) break; } yield return null; }
        if (worlds == null || worlds.Count < 6) { lines.Add("FAIL no crowd came"); Finish(); yield break; }
        var visible = new HashSet<object>(); double next = 0; int shots = 0; float end = Time.realtimeSinceStartup + 45;
        while (Time.realtimeSinceStartup < end && ui != null)
        {
            yield return new WaitForEndOfFrame(); if (ui == null) break; var camera = PNViewCamera.Current; if (camera == null) continue; frames++;
            // the picture is taken before anything is done again
            int buffed = worlds.Values.Cast<object>().Count(v => (bool)Get(v, "shown") && Get(v, "buffs") != null && ((IDictionary)Get(Get(v, "buffs"), "cards")).Count > 0);
            if (shots < 8 && buffed >= Math.Min(2, 8 - shots) && Time.realtimeSinceStartupAsDouble >= next) { next = Time.realtimeSinceStartupAsDouble + 3; var shot = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, "shot" + shots++ + ".png"), shot.EncodeToPNG()); Destroy(shot); }
            foreach (var view in worlds.Values.Cast<object>().ToArray())
            {
                bool shown = (bool)Get(view, "shown"); if (shown && visible.Add(view)) cameIntoSight++; if (!shown) { visible.Remove(view); }
                string before = Read(view); var buffs = Get(view, "buffs"); int cards = 0;
                if (buffs != null) foreach (var card in ((IDictionary)Get(buffs, "cards")).Values) { cards++; Set(card, "resting", false); }
                Set(view, "buffHeight", float.NaN); if (shown && buffs != null) { Call(buffs, "Animate"); float height = Math.Max(14, (float)buffs.GetType().GetProperty("Height", Any).GetValue(buffs) + (Get(view, "buffDocument") != null ? 4 : 18)); ((UIDocument)(Get(view, "buffDocument") ?? Get(view, "document"))).worldSpaceSize = new Vector2(PNBuffWidth(ui), height); }
                Call(view, "Place", camera); if (shown) Call(view, "Content", camera);
                views++; if (shown && cards > 0) withBuffs++; string after = Read(view); if (before == after) continue;
                different++; var a = before.Split('\n'); var b = after.Split('\n'); for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i] && said.Count < 30 && said.Add(a[i].Split('|')[0])) lines.Add("DIFF frame " + frames + ": " + a[i] + "  ->  " + b[i]);
                if (a.Length != b.Length && said.Add("length")) lines.Add("DIFF number of elements " + a.Length + " -> " + b.Length);
            }
        }
        Finish();
    }
    private static float PNBuffWidth(PNUiRuntime ui) => (float)Convert.ToDouble(typeof(PNUiRuntime).Assembly.GetType("PNBuffView").GetField("Width", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null));
    private static string Read(object view)
    {
        var text = new StringBuilder();
        foreach (var (thing, name) in new[] { ("obj", "document"), ("buffObj", "buffDocument") })
        {
            var go = (GameObject)Get(view, thing); if (go == null) continue; var t = go.transform; var document = (UIDocument)Get(view, name);
            text.Append(thing).Append('|').Append(t.position.ToString("F4")).Append(t.rotation.ToString("F4")).Append(t.localScale.ToString("F4")).Append(document.worldSpaceSize.ToString("F3")).Append('\n'); Tree(document.rootVisualElement, thing, text);
        }
        return text.ToString();
    }
    private static void Tree(VisualElement e, string path, StringBuilder text)
    {
        var s = e.style; path += "/" + (string.IsNullOrEmpty(e.name) ? e.GetType().Name : e.name);
        text.Append(path).Append('|').Append(s.display).Append(' ').Append(s.opacity).Append(' ').Append(s.left).Append(' ').Append(s.top).Append(' ').Append(s.width).Append(' ').Append(s.height).Append(' ').Append(s.translate).Append(' ').Append(s.scale).Append(' ').Append(s.color).Append(' ').Append(s.backgroundColor);
        if (e is TextElement label) text.Append(' ').Append(label.text); if (e is ProgressBar bar) text.Append(' ').Append(bar.value).Append('/').Append(bar.highValue); text.Append('\n');
        foreach (var child in e.hierarchy.Children()) Tree(child, path, text);
    }
    private void OnDestroy() => Finish();
    private void Finish()
    {
        if (finished) return; finished = true;
        lines.Add("NOTE " + frames + " frames, " + views + " views looked at, " + withBuffs + " with a Buff row in sight, " + cameIntoSight + " came into sight");
        lines.Add((different == 0 && withBuffs > 0 && views > 0 ? "PASS " : "FAIL ") + "every skipped step done again gives the same picture (" + different + " views different)"); lines.Add("RESULT " + (lines.Any(x => x.StartsWith("FAIL")) ? "FAIL" : "PASS"));
        try { File.WriteAllLines(Path.Combine(output, "result.txt"), lines); } catch (IOException error) { Debug.LogException(error); }
    }
}
#endif
