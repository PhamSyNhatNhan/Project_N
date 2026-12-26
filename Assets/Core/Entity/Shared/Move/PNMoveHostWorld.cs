using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EveEngine;
using EveEngine.Movement;

// One authoritative movement world shared by all peers. Transport supplies authenticated sender IDs.
// Enrollment is explicit; no gameplay entity enrolls itself.
public sealed class PNMoveHostWorld : IDisposable
{
    internal sealed class Actor
    {
        internal PNMove Move;
        internal MoveHostModel Model;
        internal bool Remote;
        internal Action Relocation;
        internal Exception Failure;
        // The components a reading asks, and what the last whole reading was made from (`Read`): while none of it changed the mirror stands and nothing is built.
        internal PNStatReplication Life;
        internal PNControlManager Controls;
        internal EveTimeScale Clock;
        internal EveStat Stats;
        internal IPNLocomotionSource Ground;
        internal MoveMirror Read;
        internal PNControlState Control;
        internal int ControlVersion;
        internal EveId Locomotion;
        internal bool BaseMove, BaseJump, BaseFlip;
    }
    private static readonly EveId[] MoveSpeed={EveBuiltInContentModule.MoveSpeed}, JumpSpeed={EveBuiltInContentModule.JumpSpeed};
    private readonly List<KeyValuePair<MoveIdentity,Actor>> walk=new List<KeyValuePair<MoveIdentity,Actor>>();
    // Every control permission once, by its selected identity: a sealed registry never gets another.
    private EveId[] permissionIds;
    private sealed class Constraints : IMoveConstraints
    {
        private readonly PNMove move;
        internal Constraints(PNMove move) { this.move=move; }
        public bool Accept(MovementState previous,MovementState next,MoveMirror mirror,uint known)
        {
            if(mirror.Dead || mirror.Scale==0)return previous.Position.Near(next.Position,.002f) && next.Velocity.Near(default,.002f);
            if((mirror.Rights&MoveRights.Walk)==0 && !move.HasLegalNetworkMotion(mirror))
                return Math.Abs(previous.Position.X-next.Position.X)<.02f && Math.Abs(previous.Position.Z-next.Position.Z)<.02f && Math.Abs(next.Velocity.X)<.02f && Math.Abs(next.Velocity.Z)<.02f;
            return true; // Friends PvE: not speed/teleport anti-cheat. Skill legality belongs to host execution owners.
        }
    }
    private readonly EveSessionContext session;
    internal readonly Dictionary<MoveIdentity,Actor> Actors=new Dictionary<MoveIdentity,Actor>();
    public bool IsActive => !disposed && session.IsActive;
    public int TrackedCount=>Actors.Count;
    private bool disposed;
    public Exception SamplingFailure(MoveIdentity id) => Actors.TryGetValue(id,out var actor)?actor.Failure:null;
    private double lastSample=-1;
    private readonly int capacity;
    public PNMoveHostWorld(EveSessionContext session)
        :this(session,256){}
    public PNMoveHostWorld(EveSessionContext session,int capacity)
    {
        if(session==null || !session.IsActive || session.Role!=EveSessionRole.Host)throw new InvalidOperationException("Active host required.");
        if(capacity<1||capacity>4096)throw new ArgumentOutOfRangeException(nameof(capacity));this.capacity=capacity;
        this.session=session; session.Stopping+=Dispose;
    }
    public void Track(PNMove move,bool remoteOwned)
    {
        if(!IsActive || move==null || !move.NetworkUsable || move.GetComponent<EveEntityLoader>()?.LoadContext?.Session!=session)throw new InvalidOperationException("Published same-session Move required.");
        var identity=move.NetworkIdentity(session.SessionId);var entity=move.GetComponent<EveEntityIdentity>();
        if(Actors.ContainsKey(identity) || Actors.Count>=capacity || remoteOwned && (entity.OwnerId<=0 || !session.Admission.IsPeerAdmitted(entity.OwnerId)))throw new InvalidOperationException("Move enrollment/owner/capacity.");
        var actor=new Actor{Move=move,Remote=remoteOwned};
        actor.Life=move.GetComponent<PNStatReplication>();actor.Controls=move.GetComponent<PNControlManager>();actor.Clock=move.GetComponent<EveTimeScale>();actor.Stats=move.GetComponent<EveStat>();actor.Ground=move.GetComponent<IPNLocomotionSource>();
        var mirror=ReadMirror(actor,1);
        actor.Model=new MoveHostModel(identity,entity.OwnerId,mirror,move.ReadMovementState(),move.ReadMovementRecovery(),new Constraints(move)){Ready=true};
        Actors.Add(identity,actor);
        actor.Relocation=()=>Relocated(actor);
        move.PoseRelocated+=actor.Relocation;
        if(remoteOwned)move.BindRemoteOwnerHost(actor.Model);
    }
    // The world put the body somewhere (EveMove.RelocateToPoint, or a teleport of a body this host moves). A client's body has no pose of its own here: the host keeps the one its owner reported last, so the new
    // place is read from the body itself. The owner gets it as a Teleport correction and reports from before it are refused; like on a local body the planar velocity is cleared, the fall goes on, motions end.
    private static void Relocated(Actor actor)
    {
        var move=actor.Move;var model=actor.Model;
        if(!actor.Remote){model.Correct(move.ReadMovementState(),move.ReadMovementRecovery(),MoveCorrectionReason.Teleport);return;}
        var old=model.State;var held=model.LastCorrection.Recovery;float scale=model.Mirror.Scale;
        var state=new MovementState(PNMove.Vector(move.Body.position),new MoveVector(0,old.Velocity.Y,0),old.Facing,old.Grounded,old.VerticalView);
        var recovery=new MoveRecovery(new MoveVector(0,scale>0?old.Velocity.Y/scale:held.ResumeVelocity.Y,0),held.ResumeAngularVelocity,scale>0?!old.Grounded && old.VerticalView==1:held.AwaitingGroundDeparture);
        var correction=model.Correct(state,recovery,MoveCorrectionReason.Teleport);
        if(move.NetworkUsable)move.ApplyHostRelocation(correction,model.Mirror);
    }
    private MoveMirror ReadMirror(Actor actor,uint revision)
    {
        var move=actor.Move;var stat=actor.Life;
        if(stat==null || !stat.CanCaptureReplication)throw new InvalidOperationException("Move needs committed shared Stat life.");
        // The shared typed Stat source owns lifeRevision; no legacy encoding is needed to refresh it.
        var life=stat.CaptureState();
        var control=actor.Controls.State;var stats=actor.Stats;int version=control.Version;
        MoveRights rights=MoveRights.None;
        if(move.BaseCanMove && control.IsAllowed(PNControlIds.Move))rights|=MoveRights.Walk;
        if(move.BaseCanJump && control.IsAllowed(PNControlIds.Jump))rights|=MoveRights.Jump;
        if(move.BaseCanFlip && control.IsAllowed(PNControlIds.FaceControl))rights|=MoveRights.FaceControl;
        if(move.BaseCanFlip && control.IsAllowed(PNControlIds.FaceSkill))rights|=MoveRights.FaceSkill;
        // Carry effective permission IDs, not a closed enum of movement algorithms.
        if(permissionIds==null){var all=session.Registry.ControlPermissions();permissionIds=all.Snapshot().Keys.Select(all.ResolveIdentity).Distinct().ToArray();}
        var permissions=permissionIds.Where(control.IsAllowed).Select(id=>id.ToString());
        ReadClock(actor,out float scale,out float raw);var locomotion=actor.Ground?.Locomotion;
        var mirror=new MoveMirror(move.NetworkIdentity(session.SessionId),revision,life.LifeRevision,life.Dead,rights,
            (float)stats.Evaluate(MoveSpeed),(float)stats.Evaluate(JumpSpeed),scale,raw,permissions,locomotion?.Id.ToString());
        actor.Control=control;actor.ControlVersion=version;actor.Locomotion=locomotion?.Id ?? default;actor.BaseMove=move.BaseCanMove;actor.BaseJump=move.BaseCanJump;actor.BaseFlip=move.BaseCanFlip;
        return mirror;
    }
    private static void ReadClock(Actor actor,out float scale,out float raw)
    {
        var clock=actor.Clock;bool runs=clock!=null && clock.isActiveAndEnabled;
        scale=PNWorldGameplay.CanExecute(actor.Move)?(runs?clock.Scale:1):0;raw=runs?clock.RawScale:1;
    }
    // Asked for every body in every frame. Whether a whole reading would give the mirror the model already holds, from the same sources, without building one (it lists every permission as text and reads every resource).
    private bool Unchanged(Actor actor)
    {
        var held=actor.Model.Mirror;var move=actor.Move;if(!ReferenceEquals(held,actor.Read) || !ReferenceEquals(actor.Controls.State,actor.Control) || actor.Control.Version!=actor.ControlVersion)return false;
        if(!actor.Life.CanCaptureReplication || !actor.Life.TryReadLife(out long life,out bool dead) || life!=held.LifeRevision || dead!=held.Dead)return false;
        if(move.BaseCanMove!=actor.BaseMove || move.BaseCanJump!=actor.BaseJump || move.BaseCanFlip!=actor.BaseFlip || (actor.Ground?.Locomotion?.Id ?? default)!=actor.Locomotion)return false;
        ReadClock(actor,out float scale,out float raw);
        return scale==held.Scale && raw==held.RawScale && (float)actor.Stats.Evaluate(MoveSpeed)==held.MoveSpeed && (float)actor.Stats.Evaluate(JumpSpeed)==held.JumpSpeed && move.NetworkIdentity(session.SessionId).Equals(held.Identity);
    }
    public void Untrack(MoveIdentity id)
    {
        if(!Actors.TryGetValue(id,out var actor))return;
        Actors.Remove(id);actor.Move.PoseRelocated-=actor.Relocation;actor.Move.DetachNetwork();actor.Model.Dispose();
    }
    public MoveReportResult Receive(MoveMessage message,long authenticatedSender,double hostTime)
    {
        if(!IsActive || !session.Admission.IsPeerAdmitted(authenticatedSender))return MoveReportResult.WrongOwner;
        if(!(message is MovePoseReport) && !(message is MoveBaselineRequest))return MoveReportResult.Malformed;
        if(!Actors.TryGetValue(message.Identity,out var actor) || !actor.Remote)return MoveReportResult.WrongIdentity;
        if(!actor.Move.NetworkUsable || actor.Move.HostMovement!=actor.Model)return MoveReportResult.NotReady;
        if(actor.Life==null || !actor.Life.CanCaptureReplication)return MoveReportResult.NotReady;
        try { Refresh(actor);actor.Failure=null; }
        catch(Exception error) { actor.Failure=error;return MoveReportResult.NotReady; }
        if(message is MoveBaselineRequest request)return actor.Model.RequestBaseline(request,authenticatedSender)?MoveReportResult.Accepted:MoveReportResult.Stale;
        var report=(MovePoseReport)message;
        if(!PNWorldGameplay.CanExecute(actor.Move))return MoveReportResult.NotReady;
        var result=actor.Model.Receive(report,authenticatedSender,hostTime);
        if(result==MoveReportResult.Accepted || result==MoveReportResult.Constraint)actor.Move.ApplyAcceptedHostPose();
        return result;
    }
    private void Refresh(Actor actor)
    {
        if(Unchanged(actor))return;
        var old=actor.Model.Mirror;var next=ReadMirror(actor,MoveOrder.Next(old.Revision));
        bool changed=actor.Model.SetMirror(next);actor.Read=actor.Model.Mirror;if(!changed)return;
        if(!actor.Remote)return;
        bool life=next.LifeRevision!=old.LifeRevision;
        bool hold=next.Dead || next.Scale==0;
        bool walkLock=(next.Rights&MoveRights.Walk)==0 && !actor.Move.HasLegalNetworkMotion(next);
        if(hold || walkLock || life)
        {
            var state=actor.Model.State;
            var recovery=old.Scale>0 ? new MoveRecovery(new MoveVector(state.Velocity.X/old.Scale,state.Velocity.Y/old.Scale,state.Velocity.Z/old.Scale),default) : actor.Model.LastCorrection.Recovery;
            if(next.Dead)recovery=default;
            var velocity=hold?default:new MoveVector(0,state.Velocity.Y,0);
            var corrected=state.WithVelocity(velocity);
            var correction=actor.Model.Correct(corrected,recovery,life?MoveCorrectionReason.Death:MoveCorrectionReason.Constraint);
            actor.Move.NotifyMotionCorrection(correction,next);
            actor.Move.ApplyAcceptedHostPose();
        }
    }
    // Caller runs at a drained mutation boundary after producer/physics advancement, in host seconds.
    public bool Advance(double hostTime)
    {
        if(!IsActive)return false;
        if(double.IsNaN(hostTime) || double.IsInfinity(hostTime) || hostTime<0 || hostTime<lastSample)throw new ArgumentOutOfRangeException(nameof(hostTime));
        walk.Clear();foreach(var pair in Actors)walk.Add(pair);
        for(int i=0;i<walk.Count;i++)
        {
            var pair=walk[i];
            var actor=pair.Value;
            if(!actor.Move.NetworkLifetimeActive) { Untrack(pair.Key);continue; }
            if(!actor.Move.NetworkUsable) { actor.Model.Ready=false;continue; }
            bool resume=actor.Remote && !actor.Model.Ready;
            uint correctionBefore=actor.Model.LastCorrection.Id;
            if(actor.Remote && actor.Move.HostMovement!=actor.Model)actor.Move.BindRemoteOwnerHost(actor.Model);
            if(!actor.Remote && !actor.Model.Ready)
            { actor.Model.Ready=true;actor.Model.Correct(actor.Move.ReadMovementState(),actor.Move.ReadMovementRecovery(),MoveCorrectionReason.Baseline); }
            if(actor.Life==null || !actor.Life.CanCaptureReplication)continue;
            try
            {
                Refresh(actor);
                if(resume)
                {
                    if(actor.Model.LastCorrection.Id==correctionBefore)actor.Model.Rebaseline();
                    else actor.Model.Ready=true;
                    actor.Move.ApplyAcceptedHostPose();
                }
                if(!actor.Remote)actor.Model.ObserveHostState(actor.Move.ReadMovementState());actor.Failure=null;
            }
            catch(Exception error) { actor.Failure=error; }
        }
        walk.Clear();if(lastSample>=0 && hostTime-lastSample<.05)return false;lastSample=hostTime;
        return true;
    }
    public MoveCorrection Relocate(MoveIdentity id,MovementState state,MoveRecovery recovery)
    {
        if(!IsActive || !Actors.TryGetValue(id,out var actor))throw new InvalidOperationException();
        var correction=actor.Model.Correct(state,recovery,MoveCorrectionReason.Teleport);
        actor.Move.ApplyHostRelocation(correction,actor.Model.Mirror);return correction;
    }
    public MoveHostModel TypedModel(MoveIdentity identity)=>Actors.TryGetValue(identity,out var actor)?actor.Model:null;
    public void Dispose()
    {
        if(disposed)return;disposed=true;session.Stopping-=Dispose;
        foreach(var id in Actors.Keys.ToArray())Untrack(id);
    }
}
