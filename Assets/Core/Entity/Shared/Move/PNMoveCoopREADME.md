# Move replication (RulesVersion77 / Mod API6)

> P6 (2026-10-19): `MoveCodec`, `PNMoveHostConnection` and `PNMoveClientConnection` were removed, along with the `OwnerPoseReport` byte event. `PNMoveConnections.cs` is now `PNMoveHostWorld.cs` and `PNMoveReplication.cs` is `PNMoveTypedTransport.cs` (class names unchanged); `TrackTyped`/`ReceiveTyped` are now `Track`/`Receive`. Passages below describing the byte connections are historical; the Mirror adapter (`Assets/Coop/PNMoveAdapter.cs`) drives the typed seam.


## World integration (Rules79 / network6)

Every replicated actor belongs to a world incarnation and membership revision;
Move requests, reports, state and applied fences also carry the peer subscription.
Interest requires the loaded authenticated subscription and a granted actor batch.
Initial world input opens only after all initial actor baselines are applied and
the host confirms the matching fence. This transition is separate from room/grace
readiness, so a slow world load does not consume the transport interruption grace.

Each world owns a local physics scene; Core simulates once per fixed boundary after
PNMove producers. Existing P4 report cadence is preserved. World pause stops physics
and gameplay clocks while transport/cleanup continue. Actor holds also freeze raw
dynamic bodies without PNMove, restoring their velocity/constraints after each
held step. Ground sensing/cached queries use the world physics owner. Untracking
uses immutable binding identity even after loader invalidation. S5 production
transfer and S6 local presentation selection remain separate work.

## Current Mirror path (P4)

See `Docs/MirrorP4ImplementationPlan.md`, `Docs/MirrorP4S0Inventory.md` and the newest
HANDOFF entry for current verification status. Coop uses typed `MovePoseReport`,
`MoveMirror`, `MoveCorrection` and `MovePoseState` messages through `PNMoveWire`;
it does not send `MoveCodec` bytes. Core `PNMoveHostWorld.TrackTyped`/`ReceiveTyped`
share authoritative capture and acceptance with retained legacy facades. Public
old APIs remain for compatibility; legacy Track/Bind reject a typed-managed actor.

`PNMove.ConfigureNetworkMovement` assigns a binding-owned logical/physics hold.
Load acquires the physical hold before activation. Attach after activation while
held, then `StageMovementControl` or `StageObserverMovement`; initial state is only
applied at a fixed boundary. `MovementBaselineApplied`/`AppliedMovementControl` are
distinct from entity Ready. `SetMovementHeld` cannot bypass missing owner baseline;
`ReleaseNetworkMovement`/Unload release owned physics, callbacks and models.
`MovementReportPublished` is typed; managed mode does not encode the legacy byte
event. A held component gates producers/input while correction can still advance.

Mirror identity includes session/netId/entity/generation/binding nonce and a request
generation for rebind/resume. Reliable baseline/control/correction and unreliable
latest pose use semantic epoch/life/sequence fences; observers receive results,
not an enum of movement algorithms. Host-local and offline run once. Client movement
capability never grants gameplay CanMutate or Skill cast authority. Skill networking
is deferred until summon and projectile are complete.

Move joins Stat/Buff fixed grace targets using body-applied control revision. Receive
is not apply; void Mirror Send is local enqueue, not delivery ACK. Initial20Hz/100ms/
history64 and bounded profiles are correctness defaults, not performance claims.
Same-frame observer hide/show waits for cleanup to return reserved entity IDs before
new preparation; no forced generation substitution. The scheduler's optional
CanBegin predicate retains original deadline and allocation/cleanup ownership.

RegisterMotion remains one exclusive planar execution. New algorithms need their
own collision/clock/interruption behavior; the current wire carries resulting poses
without per-orbit/sin message kinds. Arbitrary additive/3D composition is not supplied.

## Retained legacy carrier and integration (historical Rules73)

EveEngine.Movement contains pure protocol models and a bounded binary codec. PNMoveConnections binds them to
published Unity actors. Enrollment/transport remain explicit; adding PNMove to a scene does not create a network.
Host gameplay authority, Stat writes, Skill admission and damage stay authoritative. Client locomotion prediction
uses a separate capability. It never grants CanMutate. No production transport, Skill cast prediction, anti-cheat,
forced-motion mechanic, gameplay rollback or arbitrary new movement algorithm is supplied by this slice.

## Integration

After trusted compatibility/admission, construct ONE PNMoveHostWorld for the host session. Track published PNMove
actors with remoteOwned=true only for an admitted remote-owned player, false for host-driven actors. Create a
PNMoveHostConnection for each admitted peer. At a drained boundary after gameplay advancement, call world.Advance
with host monotonic seconds, then connection.Advance and Send. Dispatch authenticated upstream bytes to world.Receive.
Do not feed pose bytes through actor JSON/base64 or HandleCommand. Actors still use the existing lifecycle adapter.

On the client, AdmitHost(hostSession,compatibility,localOwnerId) must have completed. Construct PNMoveClientConnection
for that trusted host, Bind each exact published PNMove after actor Ready, and Unbind it at retirement. Feed bytes only
from that host connection into Receive. Call AdvanceObservers with an estimated HOST monotonic time (transport owns
clock mapping), and SendReports to the upstream transport. A replacement actor uses its actual EntityId/Generation;
never substitute a connection incarnation for entity generation. Disable/unload invalidates pending body writes and
execution tokens. Same-generation owner rebind needs a fresh matching requested baseline; observer rebind retains its
sequence/epoch floor and waits for a later full state. Dispose connections/world at session teardown.

Owner BootstrapRequest is retried until a matching full mirror/correction applies. The request ID is session-monotonic,
echoed by the host; the correction also supplies a report sequence floor. Repeated requests do not allocate a new epoch.
The owner stays kinematic until the compatible baseline applies at the next fixed boundary. Pre-Ready/unbound messages
are dropped, not queued without a bound. Newer mirrors are retained when an older correction arrives. Physics settings
owned by PNMove freeze are restored locally; network data never supplies arbitrary Rigidbody constraints/gravity flags.

A newer life revision fences pending older-life corrections. Dead owners hold their physics body, including in the air;
revive waits for its compatible new-life correction before releasing that hold. This does not freeze the entity clock or
raise client gameplay Died. Host Move disable/re-enable retains the model fences and emits one current baseline on resume;
it does not wait forever for a client component rebind that may never happen.

Send returns true only when transport accepts OWNERSHIP of a batch. A false return preserves an identical offered batch;
latest slots outside that batch may be replaced. Transport must authenticate the connection, bound accepted buffers and
honor its reliability contract; these classes are not a socket implementation. Periodic complete notices and bootstrap
retries additionally recover the deterministic loss fixture. World/connection enrollment is bounded at256 actors,
history64 states, codec8704 bytes, <=64 permission IDs, <=128 strict UTF8 bytes per ID. These are Move carrier limits,
not a change to gameplay/actor/Buff caps. Exceeding a limit is explicit; do not silently stop enrolling visible actors.

## State and ordering

Wire v1 kinds: PoseReport1, Mirror2, Correction3, PoseState4, BaselineRequest5. Fixed little-endian numbers; Guid is
.NET ToByteArray order. Identity includes host Guid + signed Int64 positive entity/generation. Coordinates are metres
(absolute <=1e6); physical linear velocity and separate unscaled recovery velocity/angular velocity <=1e5; finite
numbers only. Current facing is +/-X and grounded/rising/falling is a locomotion view, not a list of producers. A new
orientation or extension schema needs explicit versioning. uint counters use half-range ordering, zero reserved.

Host accepts only the authenticated owner and current session/entity/generation, newer report sequence, current epoch
and correction ID, and no future mirror revision. Current hard constraints beat the owner's old mirror. Freeze holds
pose and zero physical velocity; a walk lock preserves vertical physics and exempts only an actual permitted host motion
execution. No speed/distance anti-cheat is inferred. A starved remote-owned host body holds the last accepted state; it
does not integrate old velocity indefinitely. The initial remote dead-body policy is hold until a later life/baseline
transition. Host-driven actors retain existing gameplay physics. Stat publisher alone owns the shared lifeRevision.

Owner reports represent the previous COMPLETED physics step and intervening Update producers, AFTER any queued correction
and BEFORE this fixed step's locomotion/physics. Corrections apply before locomotion via PNMove's explicit hook. Pose,
physical velocity, facing, locomotion view and unscaled freeze recovery are applied coherently. A newer mirror controls
current hard constraints; no rollback to an older mirror. Simulation corrections snap; no owner visual-offset blend is
implemented. Observer position samples interpolate with100ms delay and hold at starvation; epoch changes cut history.
Observer rendering never extrapolates from physical velocity, which can be zero for position-driven motion.

## Producer boundary

No new Move registry. Existing Action/Operation factories and selected overrides remain. PNMotionAction on PNMove requires
BindMovementOwner BEFORE Start. All existing owners bind exact-instance callbacks: auxiliary PNSkillEffects, primary Eve
moveset and shared player Dash. An execution token owns exclusive PLANAR displacement; ordinary vertical physics continues.
The motion's lease suppresses walking; final motion displacement retains its capsule sweep. A competing exclusive motion
is rejected. New additive/vertical producers need a declared composition/collision implementation, not another mode enum.

Before invalidation calls the owner, the old token is fenced and removed. Callback failure cannot restore its write right;
fallback Dispose releases Action resources. Re-entry during the transition rejects a replacement, then clears the gate in
finally so a later execution can start. Teleport, death, rejected branch and authority corrections cancel through the
owner. Freeze pauses; ordinary constraint correction continues from corrected current pose if permission remains legal.
Exception (2026-12-01): a walk-lock constraint correction applying on the owner while a motion with a permission that lock
leaves legal is running is acknowledged without writing pose or velocity. The host sends it a round trip before the
owner receives it and only because it saw no motion yet, so its pose is the one from before the motion; snapping to it
cut the motion short. Hold (scale 0), death, teleport, rejected-branch and baseline corrections still apply.
A correction received but not yet applied (until the next fixed boundary) defers writes without removing the right to
move: `PNMove.MotionWriteDeferred` is true, a `PNBodyMotion` may be created, and reports `Waiting` while it cannot write.
A caller keeps its path open while waiting and catches up by its own clock; only a motion that neither writes nor waits is
lost. `PNComboStrikeAction`, the Starkeeper sweep and forced motion do this; `PNMotionAction` and trajectories already
hold their clock while they cannot write.
This initial motion cancels on permission revocation. Host PNMotionAction still advances authoritative Skill timing for
a remote owner, but never writes that body's pose. Skill owns costs, Dash lifecycle and refunds; Move never rolls them back.

RejectBranch/start-pose anchors exist only as reserved model APIs and tests. No cast/INTENT/anchor adapter is connected.
New enemy trajectories can publish the same result state, but still need their own registered execution/data, permissions,
clock, collision and lifecycle implementation. Orbit is an example, not an implemented feature.

## Failure and evidence

T2 timestamp contract (NetworkVersion25, Move wire schema2): all pose/control sampling stamps and host/owner model report stamps are unscaled seconds. Send cadence uses local unscaled seconds, independent of corrected presentation time. Observers read `PNTimeService.Sample().Presentation`; the common policy includes the additional `MoveInterpolationSeconds=.1` delay exactly once. It remains .1 real seconds at global scale0/.5/2; owner gameplay Advance, collision, prediction and correction permissions retain their existing semantics. The model holds its final pose when no later sample exists; no velocity extrapolation conversion is implied. `LastAcceptedTime` is report metadata, not a gameplay timeout/window.

Malformed upstream packets return Malformed and retain LastProtocolError; wrong identity/owner/stale/fenced packets cannot
write a body. Client malformed packets return false and retain LastError; later complete notices may recover. A host
sampling failure is isolated per actor in SamplingFailure(identity); it retains the last accepted state/mirror and refuses
reports while current constraints cannot be read. It does not skip gameplay ticks or fabricate a new life observer.
An owner apply failure does not acknowledge the correction. Teardown clears subscribers, queued work and owned settings.
Stale-input disconnect deadlines are session policy; not invented here.

Evidence and limits: .utmp/Step6/Move/Report.md, Execution.md, NativeOut, IPC*, smoke/golden/mutation artifacts.
Standalone substitutes do not establish physics. Clone-only PNMoveReplicationEditorChecks manually steps an EMPTY default
physics scene and MUST NOT run on an authored scene. Play review uses a disposable test scene. Loopback Player fixture
uses known pre-created actors and tests the actual Move adapters, not production actor admission or two-machine gameplay.

G12b: `MoveMirror.Locomotion` (EveId string, "" = none; NetworkVersion 19) carries the host's effective locomotion to the owning client. `PNTraversal.Push` is gameplay-authority only; a client owner applies it with `MirrorLocomotion`; observers get poses only and need no locomotion.

## Body motion service and forced motion (Docs/BodyMotionPlan.md, RulesVersion 180, NetworkVersion 48)

One service moves a body for an Action: `PNBodyMotion` (`PNMotionMotor` renamed). It knows the machine's ROLE for the body: a body this machine writes (Local, or the predicted `Owner`) gets a motor; the host's view of a client's player (`RemoteOwnerHost`) and an observer only run the clock (`PNBodyMotion.ShowsOnly`) and the Action reads no position. It also owns the exclusive `RegisterMotion` registration, the physics lease (gravity off for a vertical path, a zero vertical speed on release) and the capsule sweep `PNBodyMotion.Clip` (contact skin, "moving away" rule, actor policy). `PNSkillPlanarMotion` (PNMotionAction: Dash, Eve) and `PNAgentTrajectoryAction` (curves, orbits, `Hop`) both stand on it; the statement above that a motion is "planar" holds for the planar path only: the trajectory path moves y too (a real Hop for players, H0).

Multi-frame behaviors also run on the owner's machine as a guess (H1): `PNSkillBindingRuntime.IsPredictedBindingRunning/AdvancePredictedBindings`, called from the non-authority `Update` of `PNSkill` and `PNPlayerSkill`; `RollbackPredictedCast` cancels the behavior through its own `Cancel`.

Forced motion (knockback, pull, lift) is a separate LAYER of the same body, `PNForcedMotion`: commands (displacement, duration, optional height) that run in parallel and add per frame, a fixed curve of the elapsed time (so a late start by `age` ends at the same point), stopped by walls and not by actor bodies (players and enemies never collide). The host decides: the Operation `project_n:forced_motion` (kind push/pull/direction, `distance`, `duration`, `height`, `crowdControl`) takes a factor from the `crowd_control` tag (see `PNStatCalculationREADME.md`; factor 0 = not moved, the factor multiplies distance, duration and height) and calls `PNForcedMotion.Issue`. A Local body moves at once. A client's player: the host runs only the clock and publishes the command through the owner-only Entity state `project_n:forced_motion` (`PNForcedMotionView`, part of the `skill_owner_player` entity module); the owner's machine starts it at its age (`PNOwnerImageAge`) and writes the pose, which reaches the host and the others through the ordinary Move channel. Safety net: if, from the push until `OwnerGraceSeconds` after its end, the owner was never seen a quarter of the way from where it stood, it did not run the push: the host puts the body where all pushes that ran together lead (walls stop it) with `RelocateToPoint` (a `Teleport` correction). It leaves alone an owner that was pushed and walked back, pushes that cancel each other out, and a dead body. `RelocateToPoint` on the host's copy of a client's body works since 2026-12-25: the owner is told the new place, reports from before it are refused, planar velocity is cleared, the fall goes on, motions end on both machines. Before that it sent the owner its old place, so the net never moved anybody. While any command runs the body is taken from its voluntary motion (`PNMove.CancelMotions`, each told through its own callback), `VoluntaryMotion` is leased (on the authority) and `RegisterMotion` refuses a new voluntary motion; permission `ForcedMotion` stays allowed. Unknown at the time of writing: a client's dash and a push at the same instant (the dash guess is rolled back by the host's lease); verified on real machines: push, lift and two parallel commands on a client's player at ordinary network, 120 ms and `--pn-sim-kcp=60,1,7`.
