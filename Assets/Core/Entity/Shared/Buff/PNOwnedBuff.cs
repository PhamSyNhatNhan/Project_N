using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// What an Operation that grants Buffs reports (base:apply_buff and its replacements).
public interface IPNBuffGrantOperation
{
    // One receipt per target; none when it did nothing because the cast runs in a guess or a replay (`Skipped`).
    System.Collections.Generic.IReadOnlyList<PNBuffReceipt> Results { get; }
    bool Skipped { get; }
}

// Exact owned receipt, including cleanup requested while Apply is still Pending. A skill's state Buffs (`stateEffects.buffs`, `StartStateBuff`) use it: Eve, Gura and the movesets of held items (PNSandboxSkill).
public sealed class PNOwnedBuff : IDisposable
{
    private readonly PNBuffCollection collection;
    private readonly EveId id;
    private readonly PNBuffReceipt receipt;
    private bool disposed;
    // The grant was skipped (a guess or a replay holds no Buffs): there is no receipt, no Snapshot, nothing to remove.
    private bool skipped;
    public PNOwnedBuff(PNSkillActionContext context, EveId id)
    {
        this.id = id; collection = context.Skill.GetComponent<PNBuffManager>().Buffs; receipt = Apply(context);
    }
    private PNBuffReceipt Apply(PNSkillActionContext context)
    {
        var target = context.Skill.GetComponent<PNStat>();
        var execution = new PNSkillActionContext(context.Skill, context.SkillId, context.Data, context.Registry, new[] { target }, context.Direction, context.Invocation, false, context.Position);
        using (var operation = context.Registry.Operations().Get(EveId.Parse("base:apply_buff")).Create())
        {
            if (!(operation is IPNBuffGrantOperation apply)) throw new InvalidOperationException("A state Buff grant requires the apply receipt contract.");
            operation.Execute(execution, new JObject { ["buffId"] = id.ToString() });
            if (apply.Skipped) { skipped = true; return default; }
            if (apply.Results.Count != 1) throw new InvalidOperationException("A state Buff grant must report one target receipt.");
            return apply.Results[0];
        }
    }
    public PNBuffSnapshot Snapshot => !skipped && !disposed && !collection.IsDisposed && receipt.Handle.IsAlive ? collection.Get(receipt.Handle) : null;
    public bool IsPending => !skipped && !disposed && receipt.Status == PNBuffStatus.Pending;
    public void Reapply(PNSkillActionContext context) { if (!skipped && !disposed && !collection.IsDisposed) Apply(context); }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (skipped) return;
        collection.Coordinator.Submit(() =>
        {
            if (!collection.IsDisposed && receipt.Handle.IsAlive && EveRegistrySession.IsReady && EveRegistrySession.Context.HasAuthority && EveRegistrySession.Context.SessionId == collection.SessionId)
                collection.Remove(receipt.Handle, PNBuffEndReason.Bypass, true);
        });
    }
}
