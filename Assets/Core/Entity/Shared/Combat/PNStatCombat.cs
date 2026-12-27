using System;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Local authoritative damage flow; hitboxes and actions call this shared entity API.
// VI: Luồng damage nội bộ có thẩm quyền; hitbox và action gọi API entity dùng chung này.
public partial class PNStat
{
    private PNAbilityCollection combatAbilities;
    private PNAbilityState iframeState;
    private static readonly PNAbilityDefinition iframeDefinition = new PNAbilitySettings {
        Id = "project_n:iframe", Kind = PNAbilityKind.State, Clock = PNAbilityClock.Game, ShowInUI = false
    }.Create();
    public virtual double DefaultIFrameDuration => .2d;
    public double IFrameRemaining => iframeState != null && iframeState.IsAttached && iframeState.IsActive
        ? iframeState.DurationRemaining.GetValueOrDefault() : 0d;
    public const double IFrameDamageMultiplier = .3d;

    private void InitializeCombatAbilities()
    {
        combatAbilities?.Dispose();
        combatAbilities = new PNAbilityCollection();
        iframeState = (PNAbilityState)combatAbilities.Define(iframeDefinition);
    }
    public void AdvanceCombatTime(double gameDelta)
    {
        PNAbilityDefinition.RequireSeconds(gameDelta, true);
        if (IsReady && EveRegistrySession.IsReady && (loadContext==null||loadContext.CanSimulate)) combatAbilities?.Advance(gameDelta);
    }
    protected virtual void Update() => AdvanceCombatTime(Time.deltaTime);

    public event Action<PNDamageResult> DamageReceived;
    public event Action<PNDamageResult> Died;
    // EN: Raised for each damaging hit on a living receiver, before the iframe is read. A subscriber (a Buff) that blocks the hit calls gate.Block(): the hit then applies nothing (no HP, Lorica,
    //     iframe, popup or event) and the attacker gets an ignored result. Subscribers run in subscription order and stop at the first block, so only one of them spends anything. A subscriber
    //     unsubscribes in its own cleanup; a faulty one is logged and counts as not blocking.
    // VI: Phát ra mỗi nhát gây sát thương lên người nhận còn sống, trước khi đọc iframe. Subscriber (Buff) chặn đòn gọi gate.Block(): nhát đó không áp dụng gì (HP, Lorica, iframe, popup, sự kiện) và bên
    //     đánh nhận kết quả ignored. Chạy theo thứ tự đăng ký, dừng ở lần chặn đầu tiên; subscriber tự hủy đăng ký khi dọn dẹp.
    public event Action<PNDamageGate> BeforeDamage;
    private readonly PNDamageGate damageGate = new PNDamageGate();
    // Damageable <=> the character declares a health resource. Without one the entity is never dead and ReceiveDamage applies nothing.
    public bool HasHealth { get; private set; }
    // "hits": every damaging hit outside iframe removes exactly 1 of the declared maximum Health (set from the character's body block).
    public PNDamageMode DamageMode { get; private set; }
    // "hidden": the world health bar is not shown even though the entity has Health (body.healthBar).
    public PNHealthBarMode HealthBar { get; private set; }
    // "ignored": the enemy Aggro rule never chooses this entity (body.aggro). The aggro stat is a separate weight.
    public PNAggroMode AggroMode { get; private set; }
    // Whether this entity has what a skill's `requires` asks for now (PNSkillMetadata.Requirements). Nobody has anything by default: a player or a boss given a Sidus skill never starts it.
    public virtual bool MeetsSkillRequirement(string requirement) => false;
    public virtual bool IsDead => HasHealth && GetCurrent(PNContentIds.Health) <= 0d;

    // EN: Capture outgoing bonuses once so delayed effects remain valid after the source unloads.
    // VI: Chụp bonus phía gây một lần để hiệu ứng trì hoãn vẫn dùng được sau khi nguồn unload.
    public virtual PNDamage CreateDamage(double amount, params EveId[] tags)
        => CreateDamage(amount, true, tags);

    private static readonly System.Random criticalRandom = new System.Random();
    // Roll only at the authoritative sender, once per immutable damage packet.
    protected virtual double NextCriticalRoll() => criticalRandom.NextDouble();

    public virtual PNDamage CreateDamage(double amount, bool canCrit, params EveId[] tags)
    {
        var stats = RequireCombatReady();
        if (IsDead) throw new InvalidOperationException("A dead entity cannot create new damage.");
        if (double.IsNaN(amount) || double.IsInfinity(amount) || amount < 0d)
            throw new ArgumentOutOfRangeException(nameof(amount));
        if (tags == null) throw new ArgumentNullException(nameof(tags));
        var preparedTags = stats.PrepareDamageTags(tags);
        // Public virtual Calculate may retain or mutate its array in a mod override.
        double outgoing = Calculate(PNContentIds.Scale, amount, (EveId[])preparedTags.Values.Clone());
        double rate = stats.TryGetBase(PNContentIds.CritRate, out _) ? Evaluate(PNContentIds.CritRate) : 0d;
        double criticalDamage = stats.TryGetBase(PNContentIds.CritDamage, out _) ? Evaluate(PNContentIds.CritDamage) : 150d;
        double probability = Math.Max(0d, Math.Min(100d, rate)) / 100d;
        bool critical = false;
        if (canCrit && probability > 0d)
        {
            if (probability >= 1d) critical = true;
            else
            {
                double roll = NextCriticalRoll();
                if (double.IsNaN(roll) || double.IsInfinity(roll) || roll < 0d || roll >= 1d)
                    throw new InvalidOperationException("Critical roll must be in [0, 1).");
                critical = roll < probability;
            }
        }
        if (critical) outgoing *= criticalDamage / 100d;
        if (double.IsNaN(outgoing) || double.IsInfinity(outgoing) || outgoing < 0d)
            throw new OverflowException("Critical damage must be finite and nonnegative.");
        return new PNDamage(SessionId, EntityId, outgoing, preparedTags, null, canCrit, critical, rate, criticalDamage, stats.PenetrationModifiers);
    }

    public virtual PNDamage CreateDamage(double amount, bool canCrit, double? iframeDuration, params EveId[] tags)
    {
        if (iframeDuration.HasValue && (double.IsNaN(iframeDuration.Value) || double.IsInfinity(iframeDuration.Value)))
            throw new ArgumentOutOfRangeException(nameof(iframeDuration));
        return CreateDamage(amount, canCrit, tags).WithIFrameDuration(iframeDuration);
    }

    public virtual PNDamageResult SendDamage(PNStat target, double amount, params EveId[] tags)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        target.RequireCombatReady();
        return target.ReceiveDamage(CreateDamage(amount, tags));
    }

    // EN: Validate and calculate before mutation; rejected hits cannot partially change health.
    // VI: Kiểm tra và tính trước khi sửa; hit bị từ chối không làm đổi một phần HP.
    public virtual PNDamageResult ReceiveDamage(PNDamage damage)
    {
        using (EveHotPathMetrics.Measure("combat.receive"))
        {
        var stats = RequireCombatReady();
        if (damage == null) throw new ArgumentNullException(nameof(damage));
        if (damage.SessionId != SessionId) throw new ArgumentException("Damage belongs to another session.", nameof(damage));
        if (!HasHealth) return new PNDamageResult(damage, EntityId, 0d, 0d, 0d, ignored: true);
        if (BeforeDamage != null && damage.Amount > 0d && GetCurrent(PNContentIds.Health) > 0d && BlockedByListener(damage))
        {
            var blocked = new PNDamageResult(damage, EntityId, 0d, 0d, 0d, ignored: true);
#if UNITY_5_3_OR_NEWER
            PublishCombatEvent(blocked, PNCombatEventKind.Blocked);
#endif
            return blocked;
        }
        var damageType = stats.ResolveDamageType(damage.Tags);
        double iframeBefore = IFrameRemaining;
        double duration = damage.IFrameDuration ?? DefaultIFrameDuration;
        double iframeAfter = iframeBefore > 0d ? Math.Max(0d, iframeBefore - duration) : Math.Abs(duration);
        if (double.IsNaN(iframeAfter) || double.IsInfinity(iframeAfter))
            throw new OverflowException("IFrame time must remain finite.");
        double multiplier = iframeBefore > 0d ? IFrameDamageMultiplier : 1d;
        var tagArray = damage.Tags.ToArray();
        double calculated;
        // Hit counting skips DEF, Mitigation, critical and the absorption hook: a damaging hit outside iframe is exactly 1, inside iframe 0.
        if (DamageMode == PNDamageMode.Hits) calculated = damage.Amount > 0d && iframeBefore <= 0d ? 1d : 0d;
        else { calculated = CalculateDamage(damage.Amount, damage.Penetration, tagArray); calculated *= multiplier; }
        if (double.IsNaN(calculated) || double.IsInfinity(calculated) || calculated < 0d)
            throw new InvalidOperationException("Incoming damage must be finite and nonnegative.");
        double before = GetCurrent(PNContentIds.Health);
        var absorption = default(PNDamageAbsorption);
        double healthLoss = before == 0d || DamageMode == PNDamageMode.Hits ? calculated : AbsorbDamage(damage, damageType, calculated, out absorption);
        if (double.IsNaN(healthLoss) || healthLoss < 0d || healthLoss > calculated + 1e-9) throw new InvalidOperationException("Absorbed damage must leave a finite health loss between 0 and the incoming amount.");
        double after = Math.Max(0d, before - healthLoss);
        var result = new PNDamageResult(damage, EntityId, calculated, before, after,
            multiplier, iframeBefore, before == 0d ? iframeBefore : iframeAfter, duration, absorption);
        if (before == 0d) return result;
        SetCurrent(PNContentIds.Health, after);
        CommitAbsorption(result, absorption);
        if (iframeAfter == 0d) iframeState.End();
        else if (iframeState.IsActive) iframeState.RefreshDuration(iframeAfter);
        else iframeState.TryActivate(iframeAfter);
#if UNITY_5_3_OR_NEWER
        // Spawn before observers can destroy the receiver. Presentation cannot roll back HP.
        try { using (EveHotPathMetrics.Measure("combat.damage-popup")) ShowDamagePopup(result); } catch (Exception error) { Debug.LogException(error, this); }
#endif
        NotifyCombat(OnDamageReceived, result);
#if UNITY_5_3_OR_NEWER
        PublishCombatEvent(result, PNCombatEventKind.Damage);
#endif
        if (result.Killed) NotifyCombat(OnDied, result);
        return result;
    
        }
    }

    // EN: Hook between the final incoming amount (after DEF, Mitigation and iframe) and the health commit. Returns the health loss, which defaults
    //     to the whole amount. It must only calculate: a rejected hit cannot change anything. CommitAbsorption applies `absorption` after health.
    // VI: Điểm móc giữa số sát thương cuối (sau DEF, Mitigation, iframe) và lúc ghi HP; trả số HP bị trừ (mặc định là toàn bộ). Chỉ tính toán,
    //     không đổi trạng thái; CommitAbsorption áp phần hấp thụ sau khi ghi HP.
    protected virtual double AbsorbDamage(PNDamage damage, PNDamageTypeDefinition damageType, double calculated, out PNDamageAbsorption absorption)
    { absorption = default; return calculated; }
    protected virtual void CommitAbsorption(PNDamageResult result, PNDamageAbsorption absorption) { }

    protected virtual void OnDamageReceived(PNDamageResult result) => NotifyCombat(DamageReceived, result);
    protected virtual void OnDied(PNDamageResult result) => NotifyCombat(Died, result);

    private EveEntityLoader combatLoader;
    private PNStatSet RequireCombatReady()
    {
        if (!IsReady || !(Set is PNStatSet stats) || !EveRegistrySession.IsReady)
            throw new InvalidOperationException("Combat effects require initialized game stats in an active session.");
        var session = EveRegistrySession.Context;
        if (!session.HasAuthority) throw new InvalidOperationException("Only offline or host authority can apply combat effects.");
        var loader = combatLoader; if (loader == null) combatLoader = loader = GetComponent<EveEntityLoader>();
        if (loader == null || !loader.IsReady || loader.LoadContext?.CanSimulate!=true || loader.SessionId != SessionId ||
            !ReferenceEquals(stats.Registry, session.Registry) ||
            !session.Entities.TryGetPublishedPresence(EntityId, loader.Generation, out var registered) || !ReferenceEquals(loader, registered))
            throw new InvalidOperationException("Combat effects require a Ready entity bound to the current registry and session.");
        return stats;
    }

    // EN: Observers run after the HP commit; observer failure must not invite a duplicate damage retry.
    // VI: Observer chạy sau khi ghi HP; lỗi observer không được gây thử lại damage trùng.
    private bool BlockedByListener(PNDamage damage)
    {
        using (EveHotPathMetrics.Measure("combat.before-damage"))
        {
            damageGate.Begin(damage);
            try
            {
                foreach (Action<PNDamageGate> listener in BeforeDamage.GetInvocationList())
                {
                    if (damageGate.Blocked) break;
                    try { listener(damageGate); } catch (Exception error) { Debug.LogException(error, this); }
                }
                return damageGate.Blocked;
            }
            finally { damageGate.End(); }
        }
    }

    private void NotifyCombat(Action<PNDamageResult> listeners, PNDamageResult result)
    {
        using (EveHotPathMetrics.Measure("combat.notify"))
        {
        if (listeners == null) return;
        foreach (Action<PNDamageResult> listener in listeners.GetInvocationList())
            try { listener(result); } catch (Exception error) { Debug.LogException(error, this); }
        }
    }

    private void ClearCombatListeners()
    {
        capturedCombatSet = null; capturedCombatSource = null;
        combatAbilities?.Dispose(); combatAbilities = null; iframeState = null;
        DamageReceived = null;
        BeforeDamage = null;
        Died = null;
        HealReceived = null;
    }
}
