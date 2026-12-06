#if UNITY_5_3_OR_NEWER
using UnityEngine;
using UnityEngine.UIElements;

// EN: The font of the pre-run menu screens (mode ring, map ring, setup and continue choices): Philosopher, the same face as the character screen, loaded once from Resources/PNFont. When the font is missing the element
//     keeps the panel's default, so a broken install still shows text. Locales that need another face will get it from the language's font profile (only "default" exists today).
// VI: Font của các màn trước khi vào run (vòng chế độ, vòng map, nút chọn): Philosopher như màn nhân vật. Thiếu font thì giữ font mặc định.
internal static class PNMenuFonts
{
    private static Font regular, bold; private static bool loaded;

    private static void Load()
    {
        if (loaded) return;
        regular = Resources.Load<Font>("PNFont/Philosopher-Regular"); bold = Resources.Load<Font>("PNFont/Philosopher-Bold"); loaded = true;
    }

    public static void Apply(VisualElement element, bool useBold)
    {
        Load();
        var font = useBold ? bold : regular;
        if (font != null) element.style.unityFontDefinition = FontDefinition.FromFont(font);
    }
}
#endif
