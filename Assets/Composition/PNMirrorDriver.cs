using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Mirror;
using kcp2k;
using ProjectN.Coop;
using UnityEngine;
namespace ProjectN.Composition
{
    public sealed class PNMirrorDriver : IPNNetworkSessionDriver, IPNRoomSessionDriver, IPNLobbyDriver, IPNPlayerDirectory
    {
        private PNNetworkManager manager;
        private bool releaseScheduled;
        private PNLanDiscovery discovery;
        private string lastFailure,lastFailureKey;
        public bool IsRunning=>IsRoomOpen;
        public bool IsRoomOpen=>manager!=null&&!manager.HasEnded;
        public bool IsPlaying=>manager!=null&&manager.IsPlaying;
        public bool CanBeginPlay=>manager!=null&&manager.CanBeginPlay;
        public string ModeId=>manager?.ModeId;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Register()=>PNGameBootstrap.RegisterNetworkDriver(new PNMirrorDriver());
        public void Begin(EveGameRuntime runtime,PNPlayConfig config)
        {
            OpenRoom(runtime,config);
            if(config.Role==EveSessionRole.Host)BeginPlay(config.ModeId);
        }
        public void OpenRoom(EveGameRuntime runtime,PNPlayConfig config)
        {
            if(manager!=null||runtime.IsReady)throw new InvalidOperationException("Close the previous room/play first.");
            lastFailure=lastFailureKey=null;
            var profile=config.Network.Snapshot();runtime.EnsureContentLoaded();
            var root=new GameObject("Project N Mirror Room");root.SetActive(false);
            manager=root.AddComponent<PNNetworkManager>();
            try
            {
                var fault=ReadDatagramSimulation();
                var transport=fault.HasValue?(KcpTransport)root.AddComponent<PNKcpFaultTransport>():root.AddComponent<KcpTransport>();
                if(transport is PNKcpFaultTransport f){f.DatagramLatencyMs=fault.Value.Latency;f.DatagramLossPercent=fault.Value.Loss;f.Seed=fault.Value.Seed;}
                transport.Timeout=profile.TransportTimeoutMs;transport.Port=profile.Port;
                var auth=root.AddComponent<PNNetworkAuthenticator>();auth.Manager=manager;
                Transport active=transport;
                // Test aid: --pn-sim-latency=<ms>[,<loss%>] wraps KCP in Mirror's latency simulation (off by default).
                if(TryReadSimulation(out var latency,out var loss,out var jitter))
                {
                    var simulation=root.AddComponent<LatencySimulation>();simulation.wrap=transport;simulation.latency=latency;simulation.jitter=jitter;simulation.unreliableLoss=loss;simulation.unreliableScramble=loss/2f;
                    active=simulation;Debug.LogWarning("Network latency simulation on: "+latency+" ms, "+loss+"% unreliable loss, jitter "+jitter+" seconds.");
                }
                manager.transport=active;manager.authenticator=auth;manager.autoCreatePlayer=false;
                manager.onlineScene="";manager.offlineScene="";manager.dontDestroyOnLoad=true;
                manager.maxConnections=profile.MaximumClients+1;manager.networkAddress=config.Address;
                manager.Runtime=runtime;manager.Profile=profile;manager.ModeId=config.ModeId;
                // The person this machine is, the map the host chose and, for a continued run, the only persons who may join (Docs/RunSavePlan.md 5.10).
                manager.LocalPlayerId=PNPlayerProfileService.PlayerId;
                var next=PNGameFlow.NextRun;manager.RunId=(next!=null?next.Run:PNGameFlow.DefaultRun).ToString();
                manager.ContinueSeats=next!=null&&next.IsContinue?next.Save.Seats.ToDictionary(x=>x.PlayerId,x=>x.Character.ToString()):null;
                manager.StartPlayRuntime=role=>
                {
                    runtime.BeginSession(role);
                    PNTimeService.Attach(EveRegistrySession.Context,new PNMirrorTimeline(manager,EveRegistrySession.Context,profile.MoveInterpolationSeconds));
                    var game=runtime.GetComponent<PNGameSession>();manager.Factory=game.Factory;manager.Scheduler=game.Scheduler;manager.Worlds=game.Worlds;
                    manager.Transfers=game.Transfers;manager.SyncProvider=()=>game.Sync;manager.ObjectSyncProvider=()=>game.ObjectSync;manager.ContainersProvider=()=>game.Containers;manager.DropsProvider=()=>game.Drops;
                    if(game.HurtClaims!=null)game.HurtClaims.SilentSeconds=manager.OwnerSilentSeconds;
                    game.Lifetimes.RestoredActor+=manager.PublishRestoredActor;
                };
                root.SetActive(true);
                if(config.Role==EveSessionRole.Host)manager.StartHost();else if(config.Role==EveSessionRole.Client)manager.StartClient();
                else throw new ArgumentException("Offline does not open a network room.");
                if(config.Role==EveSessionRole.Host)Discovery().BeginAdvertising(HostInfo);
            }
            catch{End();throw;}
        }
        public void BeginPlay(string modeId){if(manager==null)throw new InvalidOperationException("No room.");manager.BeginPlay(modeId);}
        public void EndPlay(){if(manager!=null)manager.EndRoomPlay();}
        public void CloseRoom()=>End();
        public void End()
        {
            if(manager==null)return;
            if(releaseScheduled)return;
            if(manager.LastFailure!=null){lastFailure=manager.LastFailure;lastFailureKey=manager.FailureKey;}discovery?.EndAdvertising();
            var closing=manager;closing.StopSession();
            if(closing.IsTeardownComplete)Release(closing);
            else{releaseScheduled=true;closing.TeardownCompleted+=()=>Release(closing);}
        }
        // IPNLobbyDriver: lobby state, admission lock and LAN discovery for the roguelite flow.
        public bool IsIdle=>manager==null&&!releaseScheduled;
        public string LastFailure=>manager?.LastFailure??lastFailure;
        // The key of whichever text LastFailure gives: the room's own, or the last one of a room that is gone.
        public string LastFailureKey=>manager?.LastFailure!=null?manager.FailureKey:lastFailureKey;
        public string RunId=>manager?.RunId;
        // IPNPlayerDirectory: who is who in the room (host side; a client knows only itself).
        public string PlayerIdOf(long owner)=>manager?.PlayerIdOf(owner);
        public long? OwnerOf(string playerId)=>manager?.OwnerOf(playerId);
        public PNLobbyInfo Lobby=>manager?.GetLobbyInfo();
        public void SetReady(bool ready)=>manager?.SetLobbyReady(ready);
        public void SetCharacter(string characterId)=>manager?.SetLobbyCharacter(characterId);
        public void LockAdmissions(bool locked)
        {
            if(manager==null)throw new InvalidOperationException("No room.");
            manager.SetAdmissionClosed(locked);
            if(locked)discovery?.EndAdvertising();
            else if(manager.IsPlaying&&NetworkServer.active)Discovery().BeginAdvertising(HostInfo);
        }
        public void MarkRunStarted()
        {
            if(manager==null)throw new InvalidOperationException("No room.");
            manager.MarkRunStarted();discovery?.EndAdvertising();
        }
        public void StartDiscovery()=>Discovery().BeginSearching();
        public void StopDiscovery()=>discovery?.EndSearching();
        public IReadOnlyList<PNLanRoomInfo> Rooms=>discovery!=null?discovery.Rooms():Array.Empty<PNLanRoomInfo>();
        public IReadOnlyList<string> LocalAddresses=>PNLanDiscovery.LocalAddresses();
        public int Port=>manager!=null?manager.Profile.Port:PNGameBootstrap.Config.Network.Port;
        private static (float Latency,float Loss,int Seed)? ReadDatagramSimulation()
        {
            var arg=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("--pn-sim-kcp=",StringComparison.Ordinal));if(arg==null)return null;
            var p=arg.Substring("--pn-sim-kcp=".Length).Split(',');var culture=System.Globalization.CultureInfo.InvariantCulture;
            if(p.Length!=3||!float.TryParse(p[0],System.Globalization.NumberStyles.Float,culture,out float latency)||!float.TryParse(p[1],System.Globalization.NumberStyles.Float,culture,out float loss)||!int.TryParse(p[2],out int seed)||float.IsNaN(latency)||float.IsInfinity(latency)||latency<0||latency>2000||float.IsNaN(loss)||float.IsInfinity(loss)||loss<0||loss>20)throw new ArgumentException("Expected --pn-sim-kcp=<latencyMs>,<lossPercent>,<seed>");
            return (latency,loss,seed);
        }
        private static bool TryReadSimulation(out float latency,out float loss,out float jitter)
        {
            latency=0;loss=0;jitter=.05f;
            foreach(var argument in Environment.GetCommandLineArgs())
            {
                if(!argument.StartsWith("--pn-sim-latency=",StringComparison.Ordinal))continue;
                var parts=argument.Substring("--pn-sim-latency=".Length).Split(',');
                if(!float.TryParse(parts[0],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out latency)||latency<0||latency>2000)return false;
                if(parts.Length>1&&!float.TryParse(parts[1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out loss))loss=0;
                if(parts.Length>2&&(!float.TryParse(parts[2],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out jitter)||float.IsNaN(jitter)||float.IsInfinity(jitter)||jitter<0||jitter>1))throw new ArgumentException("Invalid simulation jitter seconds");
                loss=Mathf.Clamp(loss,0f,20f);return true;
            }
            return false;
        }
        private PNLanDiscovery Discovery()
        {
            if(discovery!=null)return discovery;
            var root=new GameObject("Project N LAN discovery");UnityEngine.Object.DontDestroyOnLoad(root);
            discovery=root.AddComponent<PNLanDiscovery>();discovery.LocalInfo=LocalInfo;return discovery;
        }
        private PNLanResponse LocalInfo()
        {
            var runtime=PNGameBootstrap.Runtime;
            return new PNLanResponse{NetworkVersion=PNNetworkAuthenticator.NetworkVersion,Platform=PNNetworkAuthenticator.PlatformGroup,Digest=runtime!=null&&runtime.Content!=null&&runtime.Content.IsReady?PNLanDiscovery.Digest(runtime.Content.Compatibility):null};
        }
        private PNLanResponse HostInfo()
        {
            var info=LocalInfo();
            if(manager==null)return info;
            var lobby=manager.GetLobbyInfo();
            info.Name=SystemInfo.deviceName;info.Mode=manager.ModeId;info.Port=manager.Profile.Port;
            info.Players=lobby!=null?lobby.Peers.Count:1;info.Capacity=manager.Profile.MaximumClients+1;info.Locked=manager.AdmissionClosed;
            return info;
        }
        private void Release(PNNetworkManager closing)
        {
            if(manager!=closing)return;
            if(NetworkManager.singleton==closing)NetworkManager.ResetStatics();
            closing.gameObject.SetActive(false);UnityEngine.Object.Destroy(closing.gameObject);manager=null;releaseScheduled=false;
        }
    }
}
