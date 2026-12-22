using System;
using System.Collections.Generic;
using EveEngine;

// EN: The shared "use an item" cast of every player (Docs/ItemFoundationPlan.md 3.8, IT4), built like the shared Dash: a built-in skill id with its own admission (control permissions, alive), a use time on the
//     entity's clock, and the normal cast lifecycle, so a dash, another cast, a stun, death, disable or a world change cuts it. It knows nothing about items: the caller gives the use time and what happens
//     when it completes. The completion gets a live action context of this skill (operations that need a living skill work). Runs only where gameplay is decided; a client asks the host with a command.
// VI: Cast "dùng vật phẩm" chung của mọi người chơi, dựng giống Lướt: có kiểm quyền, thời gian dùng theo đồng hồ của thực thể, bị cắt như mọi cast. Không biết gì về vật phẩm. Chỉ chạy ở máy quyết định.
public partial class PNPlayerSkill
{
    public static readonly EveId ItemUseSkillId = EveId.Parse("project_n:player_use_item");
    public override IEnumerable<EveId> BuiltInSkillIds => new[] { ItemUseSkillId };
    public override IEnumerable<Type> Dependencies => new[] { typeof(PNAbilityManager), typeof(PNStat), typeof(PNControlManager) };
    private Func<PNSkillActionContext, bool> itemUseComplete;
    private Action<bool> itemUseEnded;
    private PNCastTrack itemUseTrack;
    private float itemUseLeft, itemUseTime;
    public bool IsUsingItem => itemUseComplete != null;
    // 0..1 of the running use.
    public float ItemUseProgress => !IsUsingItem ? 0f : itemUseTime <= 0f ? 1f : 1f - Math.Max(0f, itemUseLeft) / itemUseTime;

    // `complete` runs when the use time has passed and says whether the use took effect; `ended` runs exactly once (true = it took effect), also when the use is cut.
    // A use never cuts a running cast: it is refused while one runs.
    public bool TryUseItem(float seconds, Func<PNSkillActionContext, bool> complete, Action<bool> ended = null)
    {
        if (complete == null) throw new ArgumentNullException(nameof(complete));
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!HasGameplayAuthority || !isActiveAndEnabled || !IsReady || IsUsingItem || BuiltInSkillBusy || CurrentInvocation != null) return false;
        if (!CanActivateSkill(ItemUseSkillId)) return false;
        BeginActivation(ItemUseSkillId);
        itemUseComplete = complete; itemUseEnded = ended; itemUseTime = itemUseLeft = seconds;
        itemUseTrack = CurrentInvocation.Track(reason => EndItemUse(false, false));
        if (seconds <= 0f) FinishItemUse();
        return true;
    }
    public void CancelItemUse() { if (IsUsingItem) EndItemUse(false, true); }

    private void AdvanceItemUse(float delta)
    {
        if (!IsUsingItem) return;
        var stat = GetComponent<PNStat>();
        if (stat == null || !stat.IsReady || stat.IsDead || !Controls.IsAllowed(PNControlIds.SkillAll)) { CancelItemUse(); return; }
        itemUseLeft -= delta;
        if (itemUseLeft <= 0f) FinishItemUse();
    }
    private void FinishItemUse()
    {
        var complete = itemUseComplete; var cast = CurrentInvocation; bool done = false;
        try
        {
            var self = GetComponent<PNStat>();
            CommitActivation(new[] { self });
            if (cast != null && cast.ActivationContext != null) done = complete(cast.ActivationContext);
        }
        catch (Exception error) { UnityEngine.Debug.LogException(error, this); }
        // The cast may already be gone (what the item did cut it).
        if (IsUsingItem && ReferenceEquals(CurrentInvocation, cast)) EndItemUse(done, true);
    }
    // `endCast` false: the cast is already ending and told us.
    private void EndItemUse(bool done, bool endCast)
    {
        var ended = itemUseEnded; var track = itemUseTrack;
        itemUseComplete = null; itemUseEnded = null; itemUseTrack = null; itemUseLeft = itemUseTime = 0f;
        try { if (endCast) { track?.Release(); EndActivation(!done); } }
        finally { ended?.Invoke(done); }
    }
}
