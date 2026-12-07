#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: Marks an enemy that drops loot when it dies (Docs/SandboxPlan.md G6, Docs/ItemFoundationPlan.md IT3). Attached by the entity module `project_n:loot_enemy` to enemies of a world that has the feature
//     `project_n:loot`. When the enemy dies on the host, the drop service rolls its `body.loot` table (`PNEntityRole.Loot`) where it fell, for the player who dealt the killing hit. Only a world that keeps
//     drops (feature `project_n:item_drops`) gets anything: a roguelite room has `project_n:loot` but no drops (plan decision 0.4).
// VI: Đánh dấu quái rơi đồ khi chết; dịch vụ đồ rơi lăn bảng `body.loot` ở chỗ nó ngã. Chỉ world có `project_n:item_drops` mới có đồ.
public sealed class PNLootSource : MonoBehaviour
{
    private PNStat stat;
    private void OnEnable()
    {
        stat = GetComponent<PNStat>();
        if (stat != null) stat.Died += OnDied;
    }
    private void OnDisable()
    {
        if (stat != null) stat.Died -= OnDied;
        stat = null;
    }
    private void OnDied(PNDamageResult result)
    {
        if (!EveRegistrySession.IsReady) return;
        var service = PNDropService.Of(EveRegistrySession.Context);
        var loader = GetComponent<EveEntityLoader>();
        if (service == null || loader == null) return;
        try { service.EnemyDied(loader, transform.position, result.Damage.SourceId); }
        catch (System.Exception error) { Debug.LogException(error, this); }
    }
}
#endif
