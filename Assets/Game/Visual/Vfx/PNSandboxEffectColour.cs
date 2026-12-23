#if UNITY_5_3_OR_NEWER
using UnityEngine;

// EN: The colour of every sandbox effect (user, 2026-12-23): white, for all of them. Colours will be decided by a system of their own later; until then a sandbox effect asks here and nothing else (no weapon,
//     item, skill data or mod names a colour), so that system has one place to replace.
// VI: Màu của mọi hiệu ứng sandbox: trắng. Sau này một hệ màu riêng quyết định; tới lúc đó hiệu ứng nào cũng hỏi ở đây, không vũ khí hay dữ liệu nào tự khai màu.
public static class PNSandboxEffectColour
{
    public static Color Of(PNSkill source) => Color.white;
}
#endif
