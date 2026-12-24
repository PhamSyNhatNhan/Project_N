#if UNITY_5_3_OR_NEWER
using System.Collections;
using EveEngine;
using UnityEngine;

// EN: Applies a changed ground sharpness, or a changed memory for pictures, to the grid worlds that are loaded. The Settings Save raises PNSettingsService.GroundDetailChanged (only allowed in the Title or the Hall): every view lets its
//     pictures and baker go, the shared looks are rebuilt at the new picture size in steps (the placeable pictures too, PL4b), and each view bakes its ring again. It happens behind the opaque Settings screen, so there is no loading cover.
//     With no grid world loaded there is nothing to do: the next one loads at the new size. Machine-local presentation: nothing is sent, mods are not involved.
// VI: Đổi độ nét nền hay bộ nhớ ảnh thì các thế giới ô đang mở vẽ lại nền: nhả ảnh, dựng lại ảnh vật liệu theo bước, rồi nướng lại.
public sealed class PNGroundDetailApply : MonoBehaviour
{
    private static PNGroundDetailApply running;
    public static bool Busy => running != null;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { PNSettingsService.GroundDetailChanged -= OnChanged; PNSettingsService.GroundDetailChanged += OnChanged; running = null; }
    private static void OnChanged() => Request();
    // Returns true when a rebuild was started.
    public static bool Request()
    {
        if (!Application.isPlaying || PNGroundView.Live.Count == 0 || !EveRegistrySession.IsReady) return false;
        if (running != null) { running.StopAllCoroutines(); Destroy(running.gameObject); }
        var owner = new GameObject("PN Ground Detail Apply") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(owner);
        running = owner.AddComponent<PNGroundDetailApply>();
        running.StartCoroutine(running.Rebuild(EveRegistrySession.Context.Registry));
        return true;
    }
    private IEnumerator Rebuild(EveRegistryHub registry)
    {
        float density = PNGroundView.Density;
        foreach (var view in PNGroundView.Live) view.Suspend();           // before the looks are released: a baker holds them
        while (PNGroundView.Live.Count > 0 && !PNGroundLooks.Prepare(registry, PNGroundLooks.PictureSizeFor(density), 8)) yield return null;
        // PL4b: the placeable pictures follow the same sharpness (Low keeps them at half the density); their views redraw when the new ones are ready (PNPlaceableLooks.Changed).
        if (PNPlaceableLooks.Ready) { PNPlaceableLooks.Invalidate(); while (!PNPlaceableLooks.Prepare(registry, 8)) yield return null; }
        var views = new System.Collections.Generic.List<PNGroundView>(PNGroundView.Live);
        foreach (var view in views)
        {
            if (view == null) continue;
            var focus = view.LastFocus;
            view.MemoryBudget = PNSettingsService.PictureBudget.GroundBytes; view.Resume(density);
            var prepare = view.Prepare(focus);
            while (view != null && prepare.MoveNext()) yield return null;
        }
        running = null; Destroy(gameObject);
    }
}
#endif
