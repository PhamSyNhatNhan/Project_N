#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// A shadow of the Starreaper as a summon (Docs/StrikeBlastPlan.md U1, Docs/StarSidusSkillsPlan.md 4.5): Tàn Ảnh's `project_n:starreaper_shadow` and the ring's `project_n:starreaper_ring_shadow`, one prefab. A copy of the
// Starreaper drawn as a rig puppet under a violet overlay, with no health and no collider. It casts one skill, the one its character's `shadow` block names (schema PNStarreaperCombatContent.ValidateShadowInput), and removes itself
// when that is over: the skill (PNStarreaperShadowAction) waits, shoots and dissolves, and its view draws the puppet on every machine.
// It is an entity of its own: a PNBehaviorSkill runs this behavior on the shadow's entity clock (a Buff that slows or stops the entity moves the whole shadow) and only the authority runs it. The damage is read from the shadow's
// own attack power, which it inherits from the Starreaper when it is made (PNSummonInherit). Its target rule is an ordinary entity's: Aggro within its own target layers, nearest.
// It is INDEPENDENT of its owner (KeepWhenOwnerGone is true): the owner's death or a Lorica break change nothing.
[DisallowMultipleComponent]
public sealed class PNStarreaperShadowSummon : PNEnemyBehavior, IPNSummonOwnerGone
{
    private PNSummon summon; private EveId skill; private bool started, cast, locked, dissolving; private float age;
    private PNStarreaperEchoVisual echo;
    public bool IsRunning => started && summon != null && summon.IsActive && !summon.IsRetiring;
    public bool Started => started;
    public bool Locked => locked;
    public bool IsDissolving => dissolving;
    public float Age => age;
    public int Shots { get; private set; }
    // The Starreaper that made it (its skill holds the side of the next shadow and the places of the ring); null when it is gone.
    public PNStarreaperSkill Maker { get; private set; }
    public EveEntityId OwnerId { get; private set; }
    public override IEnumerable<EveId> SkillIds => new[] { PNStarreaperCombatContent.EchoShot, PNStarreaperCombatContent.RingShot };
    public bool KeepWhenOwnerGone(PNSummonOwnerGone reason) => true;
    public void Release() => Reset();                            // what OnDisable / OnDestroy do; an Edit Mode fixture calls it itself (Edit Mode runs neither)
    protected override void OnDisable() { try { base.OnDisable(); } finally { Reset(); } }
    private void OnDestroy() => Reset();
    private void Reset()
    {
        echo?.Dispose(); echo = null; summon = null; Maker = null; OwnerId = default; started = cast = locked = dissolving = false; age = 0; Shots = 0;
    }
    public void RenderPreview(Camera camera) { echo?.Render(camera); }
    // The puppet its view draws (PNStarreaperShadowView), so an Edit Mode fixture can draw it to its own camera.
    internal void Shown(PNStarreaperEchoVisual visual) => echo = visual;
    public PNStarreaperEchoVisual Picture => echo;
    // Told by its Action.
    internal void TellLocked() => locked = true;
    internal void TellShot(int shots) => Shots = shots;
    internal void TellDissolving() => dissolving = true;

    // First tick of the runner: read the character's block and the owner's source. No owner source at all (unloaded before the shadow existed): nothing to shoot for, retire.
    public override void Enter()
    {
        summon = GetComponent<PNSummon>(); var stat = GetComponent<PNStat>(); var owner = summon != null ? summon.OwnerSource?.LoadedSource : null;
        if (summon == null || !summon.IsActive || summon.IsRetiring || owner == null || stat == null) { summon?.Retire(); return; }
        var block = Block(EveRegistrySession.Context.Registry, stat.CharacterId); skill = EveId.Parse(block["skill"].Value<string>());
        Maker = owner.GetComponent<PNStarreaperSkill>(); OwnerId = owner.EntityId; age = 0; Shots = 0; cast = locked = dissolving = false; started = true;
    }
    internal static JObject Block(EveRegistryHub registry, EveId character)
    {
        var block = (registry.Characters.Get(character).Data as JObject)?["shadow"] ?? throw new InvalidOperationException("Character " + character + " has no shadow block.");
        PNStarreaperCombatContent.ValidateShadowInput(block); return (JObject)block;
    }
    // One step of `seconds` of entity time (the runner calls it; a fixture calls PNBehaviorSkill.Advance).
    public override void Tick(float seconds)
    {
        if (!(seconds > 0f) || !started || summon == null || !summon.IsActive || summon.IsRetiring) return;
        age += seconds;
        if (Context.Owner.IsExecutingEnemyAction) return;
        if (cast) { summon.Retire(); return; }
        cast = Context.TryCast(skill, Vector3.right, PNEnemyActionExecution.AuxiliaryTimeline, out _, null, null, transform.position) == PNEnemyCastAdmission.Started;
    }
    public override void Exit(PNEnemyBehaviorExit reason) { }
}
#else
public sealed class PNStarreaperShadowSummon { }
#endif
