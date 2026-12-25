using System.Linq;
using UnityEngine.InputSystem;

// EN: A review that plays with devices of its own switches the real mouse, keyboards and pads off meanwhile, so whoever sits at the machine does not play along. The input system keeps a device switched off
//     through a domain reload and after leaving Play Mode, for as long as the Editor runs: a review cut short (scripts compiled while it played) left the Editor without mouse and keyboard, and nothing in the
//     game could be clicked. So the Editor remembers that a review did it, and gives everything back as soon as it is in Edit Mode again, whatever became of the review.
// VI: Bài kiểm dùng thiết bị giả thì tắt chuột, bàn phím, tay cầm thật. Hệ nhập phím giữ trạng thái tắt cả khi nạp lại mã hay thoát Play, nên bài bị cắt ngang làm Editor mất chuột và bàn phím.
//     Vì vậy Editor nhớ việc này và trả lại mọi thứ ngay khi về Edit Mode, bất kể bài kiểm ra sao.
internal static class PNReviewInput
{
    private const string Key = "PNReviewInput.Silenced";

    public static void Silence()
    {
#if UNITY_EDITOR
        UnityEditor.SessionState.SetBool(Key, true);
#endif
        // The stick and buttons on a phone's screen play through a gamepad that is no real one: it stays on.
        foreach (var device in InputSystem.devices.Where(x => x is Mouse || x is Keyboard || x is Gamepad && x.native).ToList()) if (device.enabled) InputSystem.DisableDevice(device);
    }

    public static void Restore()
    {
        foreach (var device in InputSystem.devices.Where(x => x.native && !x.enabled).ToList()) InputSystem.EnableDevice(device);
#if UNITY_EDITOR
        UnityEditor.SessionState.EraseBool(Key);
#endif
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    private static void Watch()
    {
        UnityEditor.EditorApplication.playModeStateChanged += state => { if (state == UnityEditor.PlayModeStateChange.EnteredEditMode) GiveBack(); };
        UnityEditor.EditorApplication.delayCall += GiveBack;
    }

    // In Edit Mode no review plays any more, so a made-up device is a leftover: a second keyboard would stay the current one, and the real keys would do nothing in the next Play Mode.
    private static void GiveBack()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return;
        foreach (var device in InputSystem.devices.Where(x => !x.native && !x.remote).ToList()) InputSystem.RemoveDevice(device);
        if (UnityEditor.SessionState.GetBool(Key, false)) Restore();
    }
#endif
}
