#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// EN: The entrance and exit of a body that is not a rig puppet (a prefab such as the Dummy or the Sentinel; Docs/EnemyEntranceExitPlan.md 3.3): it has no strings and no grey,
//     so its renderers are simply off while it arrives (and while a client waits for the host's image), on from Dormant, and off again when its exit has dissolved it half way.
//     A puppet (PNVisualBody with an actor) draws itself (dissolve, grey); what else the entity carries as its own renderers (a prop such as the Starweaver's floating needle)
//     follows the puppet the same way: off until the puppet is half put together, off again once it is half gone. The puppet, its strings and the ground shadow are not touched here.
// VI: Hình dự phòng cho thân không phải con rối, và cho vật đi kèm con rối (cây kim...): tắt khi chưa tới / thân chưa hiện nửa, tắt lại khi thân tan nửa.
[DisallowMultipleComponent]
public sealed class PNPresenceFallbackView : MonoBehaviour
{
    private PNEntityPresence presence;
    private PNVisualBody body;
    private PNGroundShadow shadow;
    private readonly List<Renderer> switchedOff = new List<Renderer>();
    private bool looked, hidden, suppressedShadow;
    // A body drawn by sprites fades in and out (alpha of each SpriteRenderer, its authored colour remembered); other renderers switch.
    public const float FadeInSeconds = .25f;
    private readonly List<SpriteRenderer> faded = new List<SpriteRenderer>(); private readonly List<Color> authored = new List<Color>();
    private bool fading;

    private void LateUpdate() => Refresh();
    public void Refresh()
    {
        RefreshHidden();
        FadeSprites();
    }

    // 0..1: how much of a non-puppet body shows (sprites only; the switch below still hides whole renderers while it is 0).
    private float Opacity()
    {
        if (presence == null || !presence.Configured || (body != null && body.Active)) return 1f;
        if (presence.AwaitingImage) return 0f;
        switch (presence.Phase)
        {
            case PNPresencePhase.Arriving: return 0f;
            case PNPresencePhase.Dormant: return Mathf.Clamp01((float)presence.Elapsed / FadeInSeconds);
            case PNPresencePhase.Departing:
                if (presence.Exit == null) return 1f;
                double gone = (presence.Elapsed - presence.Exit.Grey - presence.Exit.Hold) / Math.Max(.05, presence.Exit.Vanish);
                return Mathf.Clamp01(1f - (float)gone);
            default: return 1f;
        }
    }

    private void FadeSprites()
    {
        float opacity = Opacity();
        if (opacity >= 1f) { if (fading) RestoreSprites(); return; }
        if (!fading)
        {
            fading = true; faded.Clear(); authored.Clear();
            foreach (var sprite in GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (sprite.GetComponent<PNGroundShadow>() != null || body != null && body.Active) continue;
                faded.Add(sprite); authored.Add(sprite.color);
            }
        }
        for (int i = 0; i < faded.Count; i++) if (faded[i] != null) { var c = authored[i]; c.a *= opacity; faded[i].color = c; }
    }

    private void RestoreSprites()
    {
        for (int i = 0; i < faded.Count; i++) if (faded[i] != null) faded[i].color = authored[i];
        faded.Clear(); authored.Clear(); fading = false;
    }

    private void RefreshHidden()
    {
        if (!looked) { looked = true; presence = GetComponent<PNEntityPresence>(); body = GetComponent<PNVisualBody>(); shadow = GetComponentInChildren<PNGroundShadow>(true); }
        bool hide = false;
        bool puppet = body != null && body.Active;
        if (presence != null && presence.Configured)
        {
            var phase = presence.Phase;
            if (presence.AwaitingImage || phase == PNPresencePhase.Arriving) hide = true;
            else if (puppet && phase == PNPresencePhase.Dormant) hide = presence.Elapsed < PNVisualBody.AppearSeconds * .5;
            else if (phase == PNPresencePhase.Departing && presence.Exit != null) hide = presence.Elapsed >= presence.Exit.Grey + presence.Exit.Hold + presence.Exit.Vanish * (puppet ? .5 : 1);
        }
        if (hide == hidden) return;
        hidden = hide;
        if (hide)
        {
            var drawn = puppet ? body.Picture.transform : null;
            foreach (var renderer in GetComponentsInChildren<Renderer>())
            {
                if (renderer.GetComponent<PNGroundShadow>() != null || drawn != null && renderer.transform.IsChildOf(drawn)) continue;
                if (renderer.enabled) { renderer.enabled = false; switchedOff.Add(renderer); }
            }
            if (!puppet && shadow != null && !shadow.Suppressed) { shadow.Suppressed = true; suppressedShadow = true; }
        }
        else Restore();
    }

    private void Restore()
    {
        foreach (var renderer in switchedOff) if (renderer != null) renderer.enabled = true;
        switchedOff.Clear();
        if (shadow != null && suppressedShadow) shadow.Suppressed = false;
        suppressedShadow = false;
        hidden = false;
    }

    // The entity goes back to its pool (or its next life has no presence).
    public void Clear() { Restore(); RestoreSprites(); looked = false; presence = null; body = null; shadow = null; }

    private void OnDisable() { if (hidden) Restore(); RestoreSprites(); }
}
#endif
