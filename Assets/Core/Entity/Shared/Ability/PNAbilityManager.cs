using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using Newtonsoft.Json.Linq;

// EN: Entity load step and independent timer driver; disabling a skill does not disable this component.
// VI: Bước load entity và cập nhật timer riêng; tắt skill không tắt component này.
[DisallowMultipleComponent]
public class PNAbilityManager : MonoBehaviour, EveIEntityLoadStep
{
    [SerializeField] private List<PNAbilitySettings> initialAbilities = new List<PNAbilitySettings>();
#if UNITY_5_3_OR_NEWER
    [SerializeField] private TextAsset definitionsAsset;
#endif
    private IReadOnlyList<PNAbilityDefinition> configured;
    private PNAbilityCollection abilities;
    private EveTimeScale clock;
    private EveEntityLoadContext context;
    public virtual int LoadOrder => 0;
    public virtual IEnumerable<Type> Dependencies => Array.Empty<Type>();
    public bool IsReady => abilities != null && !abilities.IsDisposed && context != null && context.CanUse;
    public PNAbilityCollection Abilities => IsReady || abilities != null && context != null && context.AllowsModuleAccess ? abilities : throw new InvalidOperationException("Entity abilities are not published.");
    public IReadOnlyList<PNAbilitySettings> InitialAbilities => initialAbilities.AsReadOnly();
    public event Action<PNAbilityChange> Changed;
    // Engine-owned gate for a network owner's image. Prediction still advances by local gameplay delta.
    public Func<bool> ReplicaCanAdvance { get; set; }
    public Func<PNAbilityClockValues> ReplicaAuthorityDelta { get; set; }
#if UNITY_5_3_OR_NEWER
    private int reconciledFrame = -1;
#endif
    public void MarkReplicaReconciled()
    {
#if UNITY_5_3_OR_NEWER
        reconciledFrame = Time.frameCount;
#endif
    }
    public PNAbilityClockValues ClockRates
    {
        get
        {
            double globalRate = 1;
#if UNITY_5_3_OR_NEWER
            globalRate = Time.timeScale;
#endif
            double rate = IsReady && isActiveAndEnabled && gameObject.activeInHierarchy && context.CanSimulate ? globalRate : 0;
            bool has = clock != null && clock.isActiveAndEnabled;
            return new PNAbilityClockValues(rate, rate * (has ? clock.Scale : 1), rate * (has ? Math.Max(0, clock.RawScale) : 1));
        }
    }

    // EN: Code/JSON configuration is independent from skills. Runtime grants can be defined after load.
    // VI: Cấu hình code/JSON độc lập với skill; có thể khai báo trạng thái runtime sau load.
    public void Configure(IEnumerable<PNAbilityDefinition> definitions)
    {
        if (abilities != null) throw new InvalidOperationException("Unload before replacing initial ability definitions.");
        if (definitions == null) throw new ArgumentNullException(nameof(definitions));
        var copy = definitions.ToArray();
        if (copy.Any(d => d == null) || copy.Select(d => d.Id).Distinct().Count() != copy.Length)
            throw new ArgumentException("Initial ability IDs must be unique.", nameof(definitions));
        configured = Array.AsReadOnly(copy);
    }
    public void ConfigureJson(string json) => Configure(PNAbilityDefinition.Parse(json));
    public virtual void Load(EveEntityLoadContext context)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));
        if (abilities != null) throw new InvalidOperationException("Ability manager is already loaded.");
        IEnumerable<PNAbilityDefinition> definitions = configured ?? initialAbilities.Select(s => s.Create()).ToArray();
#if UNITY_5_3_OR_NEWER
        if (configured == null && definitionsAsset != null)
            definitions = definitions.Concat(PNAbilityDefinition.Parse(definitionsAsset.text));
#endif
        // EN: Entity-owned definitions authored in selected character skill envelopes.
        // VI: Định nghĩa thuộc entity được khai báo trong dữ liệu nhân vật đã chọn.
        var content = new List<PNAbilityDefinition>();
        var characterId = context.Identity.CharacterId;
        if (!characterId.IsValid)
        {
            // EN: Legacy scene entities use the same Inspector fallback as EveSkill/EveStat.
            // VI: Entity trong scene cũ dùng ID dự phòng từ Inspector như EveSkill/EveStat.
            string fallback = GetComponent<EveSkill>()?.CharacterDefinitionId;
            if (string.IsNullOrWhiteSpace(fallback)) fallback = GetComponent<EveStat>()?.CharacterDefinitionId;
            if (!string.IsNullOrWhiteSpace(fallback)) characterId = EveId.Parse(fallback);
        }
        var selectedSkills=new List<EveId>();
        // A body that does not use its character's skills (a sandbox body) has none of their Abilities either.
        var skill=GetComponent<PNSkill>();
        if(characterId.IsValid&&(skill==null||skill.UsesCharacterSkills))selectedSkills.AddRange(context.Registry.Characters.Get(characterId).SkillIds);
        if(skill!=null)selectedSkills.AddRange(skill.StandingSkillIds(context.Registry));
        foreach(var skillId in selectedSkills.Select(context.Registry.Skills.ResolveIdentity).Distinct())
        {
            var payload=context.Registry.Skills.GetEffective(skillId).Data as JObject;
            var entries=(payload?["skill"] as JObject)?["abilities"];
            if(entries!=null)content.AddRange(PNAbilityDefinition.Parse(entries.ToString()));
        }
        definitions = definitions.Concat(content);
        // A module call may write: loading, and also retiring (the context is invalid first, then skills are switched off and unloaded), so a cancel's clean-up runs to its end on a collection about to be dropped.
        abilities = new PNAbilityCollection(definitions, () => context.CanMutate || context.AllowsModuleAccess, () => !context.Session.HasAuthority);
        this.context = context; clock = GetComponent<EveTimeScale>();
        abilities.Changed += ForwardChange;
        abilities.ObserverFailed += ReportObserver;
    }
    protected virtual void Update()
    {
        if (IsReady && context.CanMutate) Advance(Time.deltaTime);
        else if (IsReady && isActiveAndEnabled && context.CanExecute && (ReplicaCanAdvance == null || ReplicaCanAdvance()))
        {
            bool reconciled = false;
#if UNITY_5_3_OR_NEWER
            reconciled = reconciledFrame == Time.frameCount;
#endif
            AdvanceReplica(Time.deltaTime, reconciled);
        }
    }
    public void Advance(double gameDeltaTime)
    {
        PNAbilityDefinition.RequireSeconds(gameDeltaTime, true);
        if (!IsReady) throw new InvalidOperationException("Cannot advance unloaded entity abilities.");
        if (!isActiveAndEnabled || !gameObject.activeInHierarchy) return;
        if(!context.CanSimulate)return;
        SyncCooldownReduction();
        bool hasClock = clock != null && clock.isActiveAndEnabled;
        abilities.Advance(gameDeltaTime, hasClock ? clock.Scale : 1, hasClock ? clock.RawScale : 1);
    }
    // EN: The Abilities that declare `applyCooldownReduction` follow the body's stat (Docs/AbilitySourcePlan.md 2.4): every step, and before a cast that may spend one. Only the authority; reading a stat is
    // all the Abilities ever do with it.
    // VI: Ability có khai `applyCooldownReduction` đi theo chỉ số của thân: mỗi bước, và trước một chiêu có thể tiêu nó. Chỉ máy chủ.
    public void SyncCooldownReduction()
    {
        if (abilities == null || !abilities.FollowsCooldownReduction || context == null || !context.CanMutate) return;
        if (stats == null) stats = GetComponent<PNStat>();
        if (stats != null && stats.IsInitialized) abilities.SetCooldownReduction(stats.Evaluate(PNContentIds.CooldownReduction));
    }
    private PNStat stats;
    // A machine without authority ticks the values it was told (the owner's client; see PNAbilityCollection.ApplyReplica).
    private void AdvanceReplica(double gameDeltaTime, bool reconciled = false)
    {
        bool hasClock = clock != null && clock.isActiveAndEnabled;
        if (reconciled) abilities.AdvanceReplica(gameDeltaTime, hasClock ? clock.Scale : 1, hasClock ? clock.RawScale : 1, default(PNAbilityClockValues));
        else if (ReplicaAuthorityDelta != null) abilities.AdvanceReplica(gameDeltaTime, hasClock ? clock.Scale : 1, hasClock ? clock.RawScale : 1, ReplicaAuthorityDelta());
        else abilities.AdvanceReplica(gameDeltaTime, hasClock ? clock.Scale : 1, hasClock ? clock.RawScale : 1);
    }
    private void ReportObserver(Exception error) => Debug.LogException(error, this);
    private void ForwardChange(PNAbilityChange change)
    {
        var listeners = Changed; if (listeners == null) return;
        foreach (Action<PNAbilityChange> listener in listeners.GetInvocationList())
            try { listener(change); } catch (Exception error) { ReportObserver(error); }
    }
    // EN: Death policies are explicit calls by entity/skill logic. No HP/death subscription here.
    // VI: Logic entity/skill chủ động quyết định khi chết; không theo dõi HP/death tại đây.
    public virtual void Unload()
    {
        abilities?.Dispose(); abilities = null; context = null; clock = null; stats = null; Changed = null; ReplicaCanAdvance = null; ReplicaAuthorityDelta = null;
    }
    protected virtual void OnDestroy() => Unload();
}
