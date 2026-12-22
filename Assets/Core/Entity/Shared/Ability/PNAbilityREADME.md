# Entity Abilities

Current lifecycle (introduced at RulesVersion67 / Mod API6): initial passive definitions/CDR setup
may run in the loader's initialization scope. Manager.IsReady/Advance and cached
collection mutation require publication/authority afterward. A Prepared actor never
ticks or creates effects; invalidated context blocks stale handles before deferred
Unload. Owner Ability replication is carried by `project_n:skill_owner` schema2
(T4, NetworkVersion27 / RulesVersion169 / Mod API8); see below.

Abilities are passive entity-owned counters, timers and flags. They never execute
an action, spawn a GameObject, change stats/time scale, deal damage or implement
combo/input logic. Skills read/mutate these states and implement every gameplay
effect. Buff implementation is separate work. Presentation reads immutable
`PNAbilityDisplay` snapshots and never advances gameplay timers.

## Ownership and configuration

Add `PNAbilityManager` to an entity loaded through `EveEntityLoader`. New `PNSkill`
components require the manager and expose the same collection through `Abilities`.
Existing scene objects should be authored with the manager explicitly; this change
does not edit/save gameplay scenes or assign a cooldown to Eve's slash.

Configure Inspector `Initial Abilities`, an optional standalone JSON TextAsset,
or call `Configure` / `ConfigureJson` before loading. Code configuration replaces
Inspector/asset inputs. JSON asset entries extend Inspector entries; duplicate IDs
fail loading. Definitions are validated immutable copies, independent of the
skill/action envelope. `Define` adds a passive runtime definition after loading.

Selected character skill envelopes may additionally carry a skill.abilities JSON
array. The manager reads it from selected content before loading Skill, independently
of whether a skill component exists. These are entity definitions in a content
container; they do not execute skill behavior. Inspector character-ID fallbacks from
EveSkill/EveStat support older scene entities. These entries extend manager inputs;
duplicate IDs fail instead of silently overriding JSON. Eve's seven definitions are
authored this way in EveCharacter.json; its skill only reads and validates them.

There is no global Ability registry requirement: valid `EveId`s name states within
each entity collection. Two entities have independent values for the same ID.
`PNAbilityHandle` identifies a particular instance and collection. Use handles for
targeted mutation/removal; ID queries for State return a list and never choose an
arbitrary instance. Removal, transient retirement and unload invalidate handles
and prevent stale runtime references from mutating state.

Every JSON definition requires boolean `showInUI`; false hides the ID from the
world panel. Optional `iconPath` is a Resources-relative Sprite path without
extension (empty means placeholder); optional integer `displayOrder` defaults to
zero with ID tie-break. Inspector/code `PNAbilitySettings` expose these fields too.
These metadata fields do not give Ability any presentation behavior. See
`Assets/Game/UI/PNUIREADME.md` for rendering and ownership.

The two numbers of an icon each name a corner (`TopLeft`, `TopRight`, `BottomLeft`,
`BottomRight`; RulesVersion275 / Mod API12). `countdown` is written and read exactly
as a Buff's: `{ "slot": "BottomRight", "rounding": "Ceiling", "zero": "Hide" }`; an
explicit `null` shows no time. `amountSlot` places the charges of a Cooldown or the
amount of a Counter; a State has none. Left out, both keep the usual places: time
BottomRight, charges BottomLeft, counter TopRight. Two numbers in one corner fail
at load.

```json
[
  {
    "id": "project_n:step_charges", "kind": "Cooldown", "showInUI": true,
    "maximum": 3, "initialAmount": 3, "cooldown": 10,
    "recovery": "PerStack", "autoRecover": true, "clock": "Game",
    "applyCooldownReduction": true
  },
  {
    "id": "project_n:empowered_stacks", "kind": "Counter", "showInUI": true,
    "maximum": 3, "initialAmount": 0, "duration": 10,
    "lifetime": "PerGrant", "clock": "EntityWithoutMinimum"
  },
  {
    "id": "project_n:ultimate_state", "kind": "State", "showInUI": true,
    "duration": 5, "cooldown": 10, "cooldownStart": "OnEnd",
    "reapply": "Independent", "clock": "Game"
  }
]
```

Fields/enums are strict and case-sensitive. JSON requires `id` and `kind`; unknown
or duplicate fields/IDs and fields from other kinds fail validation. State has no
quantity; Counter has no automatic cooldown; Cooldown has no duration. Omitted
duration is permanent, explicit duration must be positive/finite. Cooldown zero
recovers immediately. Quantity is integral, maximum positive, initial amount
explicit (default zero) and bounded. Runtime times use double.

## Cooldown

`TryConsume()` costs exactly one charge. `PerStack` starts recovery when below
maximum, recovers one per period and keeps progress when consumed again.
`AllAtOnce` starts only at zero and restores full capacity. Large elapsed steps
recover all crossed periods and preserve surplus. Zero cooldown restores without
waiting for a frame. Missing initial charges follow the same eligibility rules.

`AddCharges` returns the actual accepted quantity; a partial grant keeps running
progress, reaching full stops/clears the timer. `SetMaximum` clamps quantity and
stops recovery when full. `SetAutoRecovery(false)` stops/clears recovery; enabling
starts a new eligible cycle. No automatic recovery means gameplay supplies charges.

`SetCooldown` and `SetReduction(flat, percent)` affect NEXT periods, never rewrite
the running period. Actual cooldown = max(0, base*(1-min(100,percent)/100)-flat), with
validated nonnegative flat and finite signed percent. Negative percent lengthens
cooldown; 100+ produces zero. Overflow is rejected before changing parameters.
`RestartRecovery` explicitly restarts
using the current parameters. State also supports `SetReduction` and `ActualCooldown`;
`RestartCooldown` explicitly replaces its current cooldown without changing duration.
`ResetToFull` restores current capacity; `Reset`
restores definition quantity/capacity/parameters and notifies observers.

`applyCooldownReduction: true` on a Cooldown or a State makes its cooldown follow the
entity's `project_n:cooldown_reduction` stat (RulesVersion275). It is the only place
that says so: skills, characters and held items write no code and no list for it, and
an Ability that does not declare it is never reduced. The authority's manager reads
the stat in `Advance` and before a skill activates (`SyncCooldownReduction`), writes
only when the number changed, and other machines receive it with the Ability. A new
or reset instance starts with the reduction the entity has. A State's duration and a
Counter are never reduced; a Counter refuses the field.

`SetCooldown` right before `TryConsume` gives one use its own seconds. Gura's Skill
does this for its two forms (5 or 8 s on the one `gura_skill_ready`).

`Cooldown.ReduceRemaining(seconds)` is distinct from parameter reduction: it advances
the CURRENT recovery by a finite nonnegative number of seconds, completing it when
appropriate. PerStack can retain surplus into further periods. It does not change
the configured cooldown or reduction and does nothing when no recovery is active.
Skill owns any gameplay trigger (e.g. Eve Attack hit -1s, Skill activation -2s Ulti).

## One cooldown per item copy (`scope`)

`scope` on a Cooldown takes the Buff's two words (RulesVersion276 / Mod API13 /
NetworkVersion60, `Docs/AbilitySourcePlan.md` 2.3). `Target`, the default: the entity
has one, whatever brings it. `Source`: one per item copy, so five equal weapons each
have their own shot. A State or a Counter refuses `Source`, and a `Source` Cooldown
starts full (`initialAmount` equals `maximum`). A copy is named by a text of up to 64
characters; the empty text is the entity's own.

One copy at a time is in use, and only that one is the Ability: `GetCooldown(id)`,
`Instances`, the icon and the skill's code see it alone. Nothing in hand: no copy is
in use and `GetCooldown` fails. The others are in `PutAwayCopies`; they go on
recovering, follow cooldown reduction and holds, send no `Changed` notice, and are
forgotten once full. There is no limit on their number. A swap is told as `Removed`
then `Created`, with `Source` in the snapshots. `Reset(id)` and `ResetAll` reset every
copy. A checkpoint carries them all (one record per definition).

A skill never chooses the copy. The binding layer does (`PNSkillOverrideRequest`
`source`, see PNSkillBindingREADME); `UseCopy` / `PutAwayCopy` are its calls and need
the authority.

Network: the owner's image has the copy in use only, still one row per Ability; the
row's optional 15th column is its source, because two equal weapons are otherwise the
same to the owner. The owner's machine puts the copy it had away and keeps counting
it by itself, including a shot it guessed and the host accepted. That count is for
display: a shot the host cast with another copy than the owner guessed with is
corrected when the copy is in hand again.

## Counter

`Add(amount, optionalDuration)` returns the accepted clamped quantity; excess is
discarded and cannot produce phantom expiry groups. `TryConsume(amount)` permits
positive arbitrary costs (one by default). It never automatically refills.

`Shared`: first positive quantity starts one duration, and later additions preserve
that deadline. An optional duration passed with a later shared addition does not
rewrite the existing deadline. `PerGrant`: every accepted addition creates a group
with its own duration; consumption takes earliest expiry first, permanent groups
last, and ties follow grant order. All groups/snapshots exposed to callers are
immutable copies. Group IDs are not reused after reset.

Addition/consumption never refresh existing deadlines, even at full quantity.
`RefreshDuration(seconds, optionalGrantId)` explicitly refreshes all/current group
deadlines. Consuming the last quantity removes its timer. Expiry removes ONLY the
remaining quantity and reports `Expired`, never `Used`. `SetAmount`, `SetMaximum`,
`Clear` and `Reset` have distinct reconfiguration/reset notifications.

```csharp
var stacks = skill.Abilities.GetCounter(EveId.Parse("project_n:empowered_stacks"));
stacks.Add(3); // three stacks lasting ten seconds, no automatic refill
if (stacks.TryConsume())
{
    // The SKILL chooses how to empower its attack. The Ability has no effect hook.
}
```

## State

`IsActive` is a flag, not casting readiness. `CanActivate` requires inactive AND
cooldown complete. `TryActivate`, `End`, `TryConsume`, `RefreshDuration` and
`ExtendDuration` have explicit separate meanings. Consumption requires active and
cost one; it ends the flag. Initial active states initialize their timer correctly.
Optional cooldown can start on activation or on end (expiry, consumption or early
explicit end). Completing cooldown never activates a flag. A still-active duration
prevents activation even if cooldown already finished. Same-tick duration-to-cooldown
surplus is preserved. Parameters change next cycles; `RestartCooldown` is explicit.

`GrantState` applies the configured reapply policy:

- `Keep`: leave the active instance unchanged.
- `Refresh`: replace remaining duration with the supplied/default duration.
- `Extend`: add the supplied/default positive duration to remaining timed duration.
- `Independent`: create an additional active instance with its own handle/timers.

Refresh/Extend require a meaningful timed duration and do not restart cooldown.
An inactive named instance must complete cooldown before another activation.
The first named instance remains reusable when inactive. Independent additional
instances retire automatically once inactive AND cooldown complete; handle is
invalidated. Untimed instances require explicit End/Remove. `CreateInstance`
explicitly creates a retained State instance; use a handle if several coexist.

## Holds (Docs/AbilityHoldPlan.md, RulesVersion205 / NetworkVersion49)

A hold stops chosen clock parts of some instances until its handle is released:
`Hold(handle, parts, source)`, `Hold(ids, parts, source)` (1-32 known ids),
`Hold(clocks, parts, source)` and `HoldAll(parts, source)`. Ids, Clocks and All also
cover instances created after the hold began. Parts (`PNAbilityHoldParts`): State
`Duration` and `Cooldown`, Cooldown `Recovery`, Counter `Expiry`; a part that does not
fit an instance's kind is ignored for it, an empty set is refused. Several holds on a
part add up: it runs again when the last one is released. At most 64 live holds per
collection. `source` names the holder (diagnostics only).

A held part takes no time from Advance (whatever its clock); `ClockValues` still move.
A hold never blocks an explicit change (End, consume, Refresh/Extend, ReduceRemaining,
Reset), never keeps an instance alive and never re-enables `SetAutoRecovery(false)`.
With nothing held, State still moves same-step surplus into an OnEnd cooldown.
Changes are told as `Held` / `Released` (the snapshot's `HeldParts`);
`PNAbility.HeldParts` and `PNAbilityDisplay.HeldParts` are reads for the HUD.

`PNAbilityHold.Dispose` never throws (cleanup paths), also while the authority may not
mutate for a moment; disposing twice or after unload is harmless. Unload ends every
hold. Checkpoints store no holds; live holds keep covering what they cover.

Network: the authority holds for real. Each owner image row (`skill_owner` image `v` 3,
`v` 4 since NetworkVersion50, `v` 5 since NetworkVersion60; 14th column) carries the parts the authority holds; the owner's projection and its
ticking between images skip them. A hold made on the owner's replica is a guess
(`IsGuess`), allowed only inside a guessed cast (an open prediction scope) and bound to
that cast's layer. It adds to the image until the authority answers: an image whose
cast watermark includes the cast settles it (from then on the image alone decides,
even if the holder still runs), a refusal discards it together with the span it
covered. Its holder still disposes it; that is harmless afterwards. A layer with a live
guess is kept until the answer. While a prediction is composed, the truth ages less
the spans guesses covered (ended guesses are kept until an image is newer than their
end). After the authority releases, the owner's copy can stand still for about half a
round trip longer, until the next image. Observers receive no owner image. Writes that a guess makes
to an instance it also holds age without that hold until the next image.

Data: the registered Operation `project_n:hold_ability` (`base:` alias) holds while it
runs and releases on Cancel/Dispose; payload `{target: Ids|Clocks|All, ids, clocks,
parts}` (see `PNHoldAbilityOperation`). An Observed replay holds nothing.

## Clocks, lifecycle and notifications

Every definition selects one source (default `Game`):

- `Game`: `Time.deltaTime`, including global game pause, ignoring entity scale.
- `Entity`: game delta times final `EveTimeScale.Scale`, including its minimum.
- `EntityWithoutMinimum`: game delta times max(0, `RawScale`), ignoring entity minimum.

Thus player minimum 1/raw scale 0 leaves Game/Entity timers running while the raw
clock stops. Missing/disabled clock uses scale 1. Modifier expiry itself stays owned
by `EveTimeScale`; Ability never creates/removes a time modifier. Manager advances
independently of skill/action Update. Inputs/products must be finite, elapsed time
nonnegative. A zero local delta preserves state.

Disable skill/input: keep ticking manager. Disable whole entity (or manager): retain
state and pause; reenabling resumes with no catchup. Death: no automatic HP/death
subscription; entity/skill logic chooses retention, reset (`ResetAll`) or removal
(`Remove`/`ClearInstances`). Reset operates on retained instances; after explicit
removal, recreate a known definition with `CreateInstance` if needed. Unload/destroy:
dispose runtime and observers. A new load restores definitions and a new handle
scope. Session end makes manager inaccessible until unload/reload.

Retiring: a module call may write, both while loading and while an entity is retired
(`InvalidateAndHide` and `Unload` invalidate the context first, then switch skills off
or unload them inside a module call). A cast cancelled there can run its Ability
clean-up to the end, with the normal change notices, on a collection about to be
dropped. Outside a module call a retired entity still refuses.

Ending a state on a replica: where a write would be refused because this machine is a
replica with no guess open, `PNAbilityState.End()` returns false and writes nothing;
the authority's image ends the state. Skill code that cleans up when a button is let
go needs no network branch. Inside a guess the end is written and can be rolled back.
Every other write still refuses there, and a held authority still refuses `End()`.

The manager passes a stable replica-role delegate independently of its mutation
permission. A paused/held authority is still authority: it cannot ApplyReplica,
AdvanceReplica or BeginPrediction just because CanMutate temporarily became false.
The original two-argument PNAbilityCollection constructor remains available;
the three-argument overload supplies this stable role for engine managers.

## Owner image and prediction clocks (T4)

Character/skill/Action authors continue to use passive Ability APIs. Network mode,
image reconciliation and undo live in the services, with no new author flags.
The authority's existing Advance and order are unchanged. ClockValues records the
actual accumulated Game/Entity/raw budgets from that driver, with the manager's
own zero origin and holds; it is not the world or Buff manager clock.

PNSkillOwnerView schema2 captures rows, slot bindings, admitted epoch, exact world/
incarnation/entity/generation, unscaled capture stamp, three clock values/rates,
last cast key and ACK/refusals together before enqueue. Rows include runtime base
cooldown/reductions/autoRecover, transient state and each counter grant's identity,
quantity and expiry. A current-period remaining alone cannot predict later charge
periods or independent counter expiries. PNAbilityReplicaWire validates typed bounded
rows; the whole block remains4096B, max256 rows and256 grants in total. Unknown
definition IDs still require local declarations and are ignored as before; this is
not an arbitrary runtime-definition replication protocol.

At reconciliation, PNOwnerImageAge selects Host estimate/uncertainty (maximum age2s),
never observer Presentation. Three owned AbilityGame/AbilityEntity/AbilityRaw keys
prepare coherent baselines in shared history; ReadAt(Host) maps elapsed once.
Projection is passive arithmetic before Applying/Applied callbacks and overlay
composition. Counter/gauge/untimed state do not acquire invented elapsed effects.
ApplyAuthorityReplica synchronizes known instance shape and invalidates removed
handles; legacy ApplyReplica remains a partial-row write API. Capture indexes refer
to the creation-order instances of an ID, not a network-global instance handle.

Between images, authority state uses local unscaled frame delta times captured
authority rates. Prediction writes age by local gameplay Game/Entity/raw budgets.
The collection keeps these budgets separately; it never differences raw host-now
estimates to advance gameplay. In a frame already reconciled to now, manager
advances local prediction budgets but skips authority-image elapsed, so neither
double advancement nor a lost prediction frame occurs. Engine-owned
ReplicaCanAdvance/ReplicaAuthorityDelta delegates are cleared on unbind/unload.

PNAbilityPredictionScope keeps bounded successful passive writes over a separate
authority image. A newer image replaces that truth and recomposes outstanding
writes; refusal removes only its own layer, preserving other guesses. Rollback,
including PNAbilityPrediction, uses accumulated selected clocks, not Stopwatch.
End/Dispose stops recording while retaining undo until image acceptance/rollback;
collection unload clears every layer. Limits:64 scopes and512 writes per scope.
CaptureOverlay/Rebase remain compatible hooks; ApplyReplica now performs atomic
composition, so callers must not reapply another copy of the same elapsed.

The image's cast watermark settles included writes. Since NetworkVersion50 the image
(`v` 4) also carries `x`, the cast the authority is still running (0: none). Such an
image holds only what that cast had done at capture, so the owner keeps the writes of
its guess that the image does not hold: per Ability, in the order written, a write
stays while the image (plus the earlier kept writes) still shows the quantity and
active flag the write started from; any other write is dropped (timers are not
compared). The first image in which the authority no longer runs the cast wins as a
whole. `ApplyAuthorityReplica(items, capturedCastKey, runningCastKey = 0)`; 0 keeps
the older behaviour. Casts that write the authority only through effects that outlive
them are not covered. The owner also times out only casts the authority never began
(3 s after the release, 10 s with no release, which is what a tap sends); a begun cast
ends by itself, by a refusal or by pause. An independent cast-result ACK
alone cannot retire the overlay before its image. A coherent image after a release
also cancels extra predicted Repeat strokes the authority never ran. Refusal/pause
can stop a guess immediately. Both result paths carry a monotonic logic sequence,
because pause/refusal can change at the same ACK; an older image cannot undo that
newer fast result. The standalone result block keeps schema1 with this additive
field; current sources always publish it. Input/result watermarks remain monotonic
through rebind. The image also supplies the received-input high-water mark (`h`),
so a new client shell starts its next input above retained cast keys; an old image
cannot mistake that new guess for an already included cast. Binding a forwarder
refreshes InputActions even if the view was ready before it bound. Source resends on result/rate changes and at most.5s
between idle refresh opportunities; unsent sync images may still coalesce.

Unready sources hold the image/owner Skill forwarding. Age outside the bounded
window requests `project_n:skill_owner_baseline`, authenticated for this owner/life.
Readiness changes refresh InputActions once; ordinary image refreshes do not cancel
a held Repeat. A silent owner-image stream also requests recovery after2s.
Requests coalesce and retry at.5s; PNTimeService.RemainingRecoverySeconds reads the
transport's IPNTimeRecoveryBudget: actual scheduler timeout, selected mode grace and
remaining original interruption grace. Do not recreate this from the default config.
The deadline starts once and is never extended by retries/invalid images.
A valid coherent image restores readiness; timeout fails the connection. Observers
receive no owner image and must not start an owner recovery timer. Use the session's
admitted LocalOwnerId for that decision, not the sync service's command sender default0.
Unbind removes three history keys, pending payload and manager delegates.

Evidence and limits: `Docs/NetworkTimeT4Report.md`; standalone PNAbilityTimeTests,
native EveSkillOwnerStateChecks / prediction / chain checks, and opt-in actual peers
`--pn-ability-time`. Asymmetric host-now accuracy, Action alignment and load performance
remain separate acceptance work. This timer contract does not change HUD layout.

`Changed` is post-commit notification only. Immutable before/after snapshots,
reason and actual `Quantity` distinguish Used/Added/Recovered/Expired/Reset/etc.
Creation/removal are explicit notifications; created instances are attached and
queryable before observers run. `Before` is null on creation; `After` is null on removal.
For zero cooldown `Used.Quantity=1` even if immediate recovery leaves net quantity
unchanged. No cancellation/before-effect hooks. Time/group updates finish before
dispatch; observer-driven new states start after that update and do not retroactively
consume its elapsed time. Observer failures are isolated (manager logs them).
Recursive clock advancement from observers is rejected.

`TryConsume(IEnumerable<PNAbilityCost>)` validates distinct handles and all costs
before committing any consumption, then publishes notifications. Skill chooses the
commit point and cancellation policy. This helper neither creates nor performs actions.

## Verification

`Tests/EveEngine/PNAbilityTests.cs` exercises actual Core runtime with standalone
Unity test substitutes. Run `Tests/EveEngine/EveRunSmokeTests.ps1` for regression.
`PNAbilityEditorChecks.Run()` verifies real Unity component/load/disable/reload and
clock behavior in a disposable preview scene outside Play Mode. It preserves the
active scene and never saves/reloads it. UI rendering and a player build are outside
these checks. The original foundation milestone was RulesVersion23 / Mod API2;
current T4 compatibility is RulesVersion169 / NetworkVersion27 / Mod API8.
