#if UNITY_5_3_OR_NEWER
using UnityEngine;

// Hands the finished path searches of a play to whoever asked, once per frame (PNWorldNavigation).
[DisallowMultipleComponent]
public sealed class PNNavigationPump : MonoBehaviour
{
    internal PNWorldNavigation Owner;
    private void Update() => Owner?.Pump();
}
#endif
