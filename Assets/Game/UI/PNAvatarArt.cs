#if UNITY_5_3_OR_NEWER
using System;
using System.Runtime.CompilerServices;
using EveEngine;
using UnityEngine;

// EN: Round avatars (HUD, lobby rows, end screen, character strip) share one look (user 2026-12-06): the portrait sits on a disc of the
//     character's own accent colour washed toward white, so a portrait with a transparent background never shows the world through it.
//     A character with no `playable` block, or no character yet, gets the panel grey. The white default glyph (star / silhouette) uses the same disc.
// VI: Avatar tròn dùng chung một nền: màu nhấn của nhân vật pha trắng; chưa có nhân vật thì xám bảng. Ảnh nền trong suốt không lộ thế giới.
public static class PNAvatarArt
{
    // How far the accent moves toward white: light enough for the UI's light palette, dark enough that a white glyph still reads on it.
    public const float Wash = .55f;
    // The shared panel grey (`pn-panel-surface`), for an avatar without a character or without an accent.
    public static readonly Color Neutral = new Color(184 / 255f, 192 / 255f, 196 / 255f, 1f);

    private sealed class Box { public Color Value; }
    private static readonly ConditionalWeakTable<EveCharacterDefinition, Box> cache = new ConditionalWeakTable<EveCharacterDefinition, Box>();

    public static Color Background(int[] accentRgb)
    {
        if (accentRgb == null || accentRgb.Length != 3) return Neutral;
        return Color.Lerp(new Color(accentRgb[0] / 255f, accentRgb[1] / 255f, accentRgb[2] / 255f, 1f), Color.white, Wash);
    }

    public static Color Background(PNPlayableSettings playable) => playable == null ? Neutral : Background(playable.AccentRgb);

    // Parsed once per definition (the HUD asks every frame).
    public static Color Background(EveCharacterDefinition definition)
    {
        if (definition == null) return Neutral;
        if (cache.TryGetValue(definition, out var box)) return box.Value;
        Color value;
        try { value = Background(PNPlayableSettings.Parse(definition.Data)); }
        catch (FormatException) { value = Neutral; }
        cache.Add(definition, new Box { Value = value });
        return value;
    }
}
#endif
