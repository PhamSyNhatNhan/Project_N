#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The refusals channel (Docs/PlaceablePlan.md 3.13, PL5). Every player body in a world with `project_n:item_use` carries this component (entity module `project_n:refusals_player`). The host
//     writes the player's PNRefusalLog through PNRefusals.Report and sends it as the owner-only Entity state `project_n:refusals`; the owner's machine applies it. The host and an offline play read
//     the same log locally. Nobody who writes an item, a placeable, a recipe or a skill calls anything: the engine services that refuse a player's command (using items, placing, crafting,
//     forging) report it. A refusal while the person has no body (dead, travelling) is dropped: the command did nothing either.
// VI: Kênh báo từ chối: thân người chơi mang sổ từ chối; máy chủ ghi và chỉ gửi người chủ; máy chủ và chơi một mình đọc tại chỗ. Dịch vụ engine báo, người viết nội dung không gọi gì.
[DisallowMultipleComponent]
public sealed class PNRefusalView : MonoBehaviour, IPNSyncEntityListener, IPNSyncStateSource, IPNSyncStateSink
{
    public static readonly EveId State = EveId.Parse("project_n:refusals");
    public const int StateBytes = PNRefusalLog.StateBytes;
    private PNSyncService sync;
    private PNSyncTarget target;
    private readonly List<IDisposable> leases = new List<IDisposable>();
    public PNRefusalLog Log { get; } = new PNRefusalLog();
    public bool IsBound { get; private set; }
    public EveId StateId => State;

    public void OnBound(PNSyncService service, PNSyncTarget value)
    {
        sync = service; target = value; IsBound = true;
        if (service.IsAuthority) leases.Add(service.RegisterSource(value, this));
        leases.Add(service.RegisterSink(value, this));
    }
    public void OnUnbound()
    {
        foreach (var lease in leases) lease.Dispose();
        leases.Clear(); IsBound = false; sync = null;
    }

    // Host: one more refusal for this player.
    public void Add(string source, string code, params string[] args)
    {
        Log.Add(source, code, args);
        if (IsBound && sync != null && sync.IsAuthority) sync.MarkDirty(target, State);
    }

    public JToken Capture() => Log.Capture();
    public void Apply(JToken value, ulong revision) { if (sync == null || sync.IsAuthority) return; Log.Apply(value); }
}

// EN: The host's entry point: the refusal of a command sent by `owner` goes to that person's body in any world of the session. Offline and on the host it lands in the same log the screen reads.
// VI: Cửa vào ở máy chủ: lần từ chối lệnh của `owner` vào thân người đó ở bất kỳ world nào.
public static class PNRefusals
{
    public static readonly EveId ItemUseSource = EveId.Parse("project_n:item_use"), CraftSource = EveId.Parse("project_n:craft"), ForgeSource = EveId.Parse("project_n:forge");
    // Evidence for checks: refusals reported, and those dropped because the person had no body with the channel.
    public static int Reported { get; private set; }
    public static int Dropped { get; private set; }

    public static void Report(EveSessionContext session, long owner, EveId source, string code, params string[] args)
    {
        if (session == null || !session.HasAuthority || string.IsNullOrEmpty(code)) return;
        PNRefusalView view = null;
        foreach (var loader in session.Entities.Snapshot())
            if (loader != null && loader.IsReady && PNEntityRoles.IsPlayer(loader) && loader.LoadContext.Identity.OwnerId == owner && (view = loader.GetComponent<PNRefusalView>()) != null) break;
        if (view == null) { Dropped++; return; }
        view.Add(source.ToString(), code, args); Reported++;
    }

    // The local player's log (the owner's copy on a client, the real one on the host and offline), or null.
    public static PNRefusalLog Of(EveEntityLoader body) => body == null ? null : body.GetComponent<PNRefusalView>()?.Log;
}
#endif
