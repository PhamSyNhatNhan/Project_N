#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: The floor of a world that is built only around those who need it (Docs/WorldNavigationPlan.md, step WN4). A large grid world has colliders near its players, not everywhere; whoever is about to be somewhere
//     else says so here first, and what is missing is built before the call returns. Engine services call it (the shared body sweep, a body that is put somewhere, a projectile's wall check, the physics step); a
//     character, skill, Action or mod never has to. In a world that is built whole nobody is registered and every call returns at once.
// VI: Sàn của world chỉ dựng quanh chỗ cần. Dịch vụ của engine gọi trước khi một thân tới nơi khác; mã nhân vật, chiêu, mod không phải gọi. World dựng cả thì mọi lời gọi về ngay.
public interface IPNWorldFloor
{
    // Everything a disc of `radius` metres touches on its way has its colliders when this returns.
    void Along(Vector3 from, Vector3 to, float radius);
    // The same for the chunk under a point and those around it: something is put there.
    void Around(Vector3 point);
    // Right before the world's physics step, with every entity of the world: the last chance to put a floor under a body.
    void BeforeStep(IReadOnlyList<EveEntityLoader> members, float delta);
}

public static class PNWorldFloor
{
    private static readonly Dictionary<Scene, IPNWorldFloor> floors = new Dictionary<Scene, IPNWorldFloor>();
    public static void Register(Scene scene, IPNWorldFloor floor)
    {
        if (!scene.IsValid() || floor == null) throw new ArgumentException("A world floor needs its physics scene.");
        floors[scene] = floor;
    }
    public static void Unregister(Scene scene, IPNWorldFloor floor) { if (floors.TryGetValue(scene, out var held) && ReferenceEquals(held, floor)) floors.Remove(scene); }
    public static IPNWorldFloor Find(Scene scene) => floors.Count != 0 && floors.TryGetValue(scene, out var floor) ? floor : null;

    public static void Along(Scene scene, Vector3 from, Vector3 to, float radius) { if (floors.Count != 0 && floors.TryGetValue(scene, out var floor)) floor.Along(from, to, radius); }
    public static void Around(Scene scene, Vector3 point) { if (floors.Count != 0 && floors.TryGetValue(scene, out var floor)) floor.Around(point); }
}
#endif
