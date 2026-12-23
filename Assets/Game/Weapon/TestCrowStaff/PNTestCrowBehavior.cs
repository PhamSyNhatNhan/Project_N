#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: Checks only (stage `test`): the crow of the crow staff. It flies beside its owner, each crow in its own place, and every `interval` seconds shoots its one skill (PNTestCrowStaff.Peck) at the nearest target
//     in reach. Its numbers are the `pet` block of its character. Runs on the machine with authority, on the crow's own clock (PNBehaviorSkill).
// VI: Chỉ để kiểm: con quạ của gậy gọi quạ. Bay cạnh chủ, mỗi con một chỗ, cứ `interval` giây bắn một phát vào mục tiêu gần nhất. Chỉ máy có quyền chạy.
[DisallowMultipleComponent]
public sealed class PNTestCrowBehavior : PNEnemyBehavior
{
    // Metres between two crows of one owner.
    private const float Apart = .55f;
    private PNPetSettings settings; private PNSummon summon; private PNStat stat; private PNMove move; private Rigidbody body; private PNTargetRule rule;
    private double wait;
    public int Shots { get; private set; }
    public override IEnumerable<EveId> SkillIds => new[] { PNTestCrowStaff.Peck };

    public override void Enter()
    {
        summon = GetComponent<PNSummon>(); stat = GetComponent<PNStat>(); move = GetComponent<PNMove>(); body = GetComponent<Rigidbody>();
        settings = PNPetSettings.Read(EveRegistrySession.Context.Registry.Characters.Get(stat.CharacterId)) ?? throw new InvalidOperationException("Character " + stat.CharacterId + " has no pet block.");
        rule = PNTargetRules.For(stat); wait = settings.Interval; Shots = 0;
    }
    public override void Exit(PNEnemyBehaviorExit reason) { }
    protected override void OnDisable() { try { base.OnDisable(); } finally { settings = null; summon = null; stat = null; move = null; body = null; Shots = 0; } }
    private bool Flying => settings != null && summon != null && summon.IsActive && !summon.IsRetiring;

    public override void Tick(float delta)
    {
        if (delta <= 0f || !Flying) return;
        // Called just before the staff was put away, made just after: the staff's Exit could not see it yet.
        var hand = summon.OwnerSource?.LoadedSource != null ? summon.OwnerSource.LoadedSource.GetComponent<PNSandboxSkill>() : null;
        if (hand != null && hand.Hold?.Moveset.Id != PNTestCrowStaff.Moveset) { summon.Retire(); return; }
        wait -= delta; if (wait > 0d) return;
        wait = .1d;
        var target = PNTargetSelector.Select(PNProjectileManager.Resolve(EveRegistrySession.Context, gameObject.scene).Targets.Acquire(GetComponent<EveEntityIdentity>().World), new PNTargetQuery
        { Origin = transform.position, Range = (float)settings.SearchRadius, LayerMask = stat.TargetLayers.Mask, Rule = rule, Exclude = stat.EntityId, Planar = true });
        if (target == null || !Context.Owner.CanExecuteBehavior) return;
        var toward = target.transform.position - transform.position; toward.y = 0f;
        if (Context.TryCast(PNTestCrowStaff.Peck, toward.sqrMagnitude > 1e-8f ? toward.normalized : Vector3.forward, PNEnemyActionExecution.Instant, out _, new[] { target }, null, transform.position) != PNEnemyCastAdmission.Started) return;
        Shots++; wait = settings.Interval;
    }

    private void FixedUpdate()
    {
        float delta = Time.fixedDeltaTime;
        if (delta <= 0f || !Flying || body == null || body.isKinematic || move == null || !move.IsReady || !EveRegistrySession.IsReady || !EveRegistrySession.Context.HasAuthority) return;
        var owner = summon.OwnerSource?.LoadedSource;
        if (owner == null) { move.SetMoveDirection(Vector2.zero); body.linearVelocity = Vector3.zero; return; }
        // In the order they were called: right, left, further right.
        int place = 0; foreach (var other in PNSummons.Of(summon.Summoner)) if (other != summon && other.Group == summon.Group && !other.IsRetiring && other.Sequence < summon.Sequence) place++;
        float side = place % 2 == 0 ? 1f : -1f, away = Mathf.Abs((float)settings.Offset[0]) + place / 2 * Apart;
        var to = owner.transform.position + new Vector3(side * away, (float)settings.Offset[1], (float)settings.Offset[2]) - body.position;
        var clock = GetComponent<EveTimeScale>(); float factor = clock != null && clock.isActiveAndEnabled ? clock.Scale : 1f;
        // PNMove puts the entity clock on the planar part itself; the height is a velocity of the body.
        float rate = Mathf.Min((float)settings.FollowRate, 1f / (delta * Mathf.Max(factor, 1e-3f))), speed = move.CurrentMoveSpeed;
        move.SetMoveDirection(speed > 1e-4f ? Vector2.ClampMagnitude(new Vector2(to.x, to.z) * rate / speed, 1f) : Vector2.zero);
        var velocity = body.linearVelocity; body.linearVelocity = new Vector3(velocity.x, to.y * rate * factor, velocity.z);
    }
}
#endif
