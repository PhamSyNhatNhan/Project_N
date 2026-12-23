#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Gura's skill code ends her states from places that do not ask who owns the Abilities (L-rules: the engine service decides). Edit Mode, no Mirror:
// (1) the AUTHORITY retires the entity during the Burst Ultimate (despawn, session stop): the cast's cancel runs to its end and logs nothing;
// (2) the AUTHORITY follows cooldown reduction on her Skill and Ultimate (again after death), and kills her during a strike in the Burst: every Ability her moveset declares is back at its start and the Ultimate slot is the outside one; her views draw Burst stars from her Burst look, on and off with it;
// (3) the owner's CLIENT lets go of the held Dash after the guessed Dash has ended: nothing is written, nothing is logged, the coat waits for the authority's image.
public static class PNGuraAbilityAuthorityChecks
{
    private sealed class Wire : IPNSyncTransport
    {
        public readonly List<JObject> Sent = new List<JObject>();
        public void SendState(PNSyncTarget target, PNSyncStateDefinition state, ulong revision, JToken payload) { }
        public void SendCommand(PNSyncTarget target, PNSyncCommandDefinition command, JToken payload) { Sent.Add((JObject)payload); }
    }

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle stopped Edit Mode required.");
        int n = 0; void Check(bool ok, string what) { if (!ok) throw new Exception("Gura Ability authority check " + n + ": " + what); n++; }
        var errors = new List<string>();
        void Log(string message, string stack, LogType type) { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(message); }
        string Errors() => errors.Count == 0 ? "" : " (" + string.Join(" | ", errors) + ")";
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
        const long owner = 5; var target = PNSyncTarget.ForEntity(new EveEntityId(995071), 1);
        var dashStart = new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Repeat);
        var dashHold = new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Repeat);
        var dashRelease = new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Repeat);

        (EveEntityLoader loader, PNGuraSkill skill) Gura(Scene preview)
        {
            var managers = new GameObject("Gura check managers"); SceneManager.MoveGameObjectToScene(managers, preview);
            managers.AddComponent<PNAreaManager>().Initialize(EveRegistrySession.Context);
            var projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(EveRegistrySession.Context, new PNProjectileProfile()); projectiles.ManualAdvance = true;
            managers.AddComponent<PNBlastManager>().Initialize(EveRegistrySession.Context);
            var gura = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"), preview);
            gura.SetActive(false);
            var loader = gura.GetComponent<EveEntityLoader>();
            gura.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(995071), PNGuraContent.Character, owner);
            var skill = gura.GetComponent<PNGuraSkill>(); typeof(PNPlayerSkill).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(skill, null);
            loader.Load(hub); gura.SetActive(true); return (loader, skill);
        }
        void Cleanup(Scene preview)
        {
            try
            {
                foreach (var r in preview.GetRootGameObjects()) if (r != null) foreach (var l in r.GetComponentsInChildren<EveEntityLoader>(true)) { try { l.Unload(); } catch (Exception) { } }
                foreach (var r in preview.GetRootGameObjects()) if (r != null) r.SetActive(false);
            }
            finally { try { if (EveRegistrySession.State != EveSessionState.Stopped) EveRegistrySession.End(); } finally { EditorSceneManager.ClosePreviewScene(preview); } }
        }
        // Edit Mode runs no OnDisable: this is what `InvalidateAndHide` reaches in Play (the context is invalid first, then the object is switched off inside a module call).
        void Retire(EveEntityLoader loader, PNGuraSkill skill)
        {
            var context = loader.LoadContext; loader.InvalidateAndHide();
            using ((IDisposable)typeof(EveEntityLoadContext).GetMethod("EnterModule", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(context, null))
            {
                // Unity logs what a lifecycle callback throws; so does this.
                try { typeof(PNPlayerSkill).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(skill, null); }
                catch (TargetInvocationException error) { Debug.LogException(error.InnerException, skill); }
            }
        }

        var bindings = new JObject();
        var authorityScene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:gura_ability_authority"));
            var (loader, skill) = Gura(authorityScene);
            foreach (var slot in PNSkillSlots.Player) if (skill.Bindings.TryGet(slot, out var profile)) bindings[slot.ToString()] = profile.ToString();
            var abilities = skill.Abilities;
            abilities.GrantState(PNGuraContent.BurstState); abilities.GetCounter(PNGuraContent.FangStack).Add(3);
            Application.logMessageReceived += Log;
            try
            {
                skill.RequestSlot(PNSkillSlots.Ultimate, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Ultimate, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                Check(skill.CurrentInvocation != null && skill.ExecutingProfile == PNGuraContent.BurstUltimateProfile && errors.Count == 0, "the Burst Ultimate is casting (" + skill.ExecutingProfile + ")" + Errors());
                Retire(loader, skill);
                Check(errors.Count == 0, "retiring the entity during the Burst Ultimate logs nothing" + Errors());
                Check(skill.CurrentInvocation == null && !GuraResources.IsOn(abilities, PNGuraContent.BurstState) && abilities.GetCounter(PNGuraContent.FangStack).Current == 0,
                    "the cancelled Ultimate ran to its end: no cast, no Burst, no Fang");
                loader.Unload();
                Check(errors.Count == 0, "unloading it afterwards logs nothing" + Errors());
            }
            finally { Application.logMessageReceived -= Log; errors.Clear(); }
        }
        finally { Cleanup(authorityScene); }

        var deathScene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:gura_ability_death"));
            var (loader, skill) = Gura(deathScene);
            var stat = skill.GetComponent<PNStat>(); var abilities = skill.Abilities;
            EveId Ultimate() => skill.Bindings.TryGet(PNSkillSlots.Ultimate, out var profile) ? profile : default;
            var outside = Ultimate();
            var declared = PNAbilityDefinition.Parse(((JObject)hub.Skills.GetEffective(PNGuraContent.Moveset).Data)["skill"]["abilities"].ToString()).ToArray();
            // What is not back at its start.
            string[] Kept() => declared.Where(d => d.Kind == PNAbilityKind.State ? GuraResources.IsOn(abilities, d.Id)
                    : d.Kind == PNAbilityKind.Counter ? abilities.GetCounter(d.Id).Current != d.InitialAmount : abilities.GetCooldown(d.Id).Current != d.InitialAmount)
                .Select(d => d.Id.Path).ToArray();
            var manager = skill.GetComponent<PNAbilityManager>();
            double Period(EveId id) => abilities.GetCooldown(id).ActualCooldown;
            var reduced = new[] { (PNGuraContent.UltimateReady, 25d), (skill.DashSettings.RecoveryId, 7d) };
            bool Cut(double percent) => reduced.All(r => Math.Abs(Period(r.Item1) - r.Item2 * (1 - percent / 100d)) < 1e-9);
            var cdrSource = EveId.Parse("test:gura_cdr");
            Application.logMessageReceived += Log;
            try
            {
                // Cooldown reduction: the Abilities that declare `applyCooldownReduction` (Skill, Ultimate, Dash) follow the stat. The Skill's seconds are the form's, set at the cast (PNGuraSkillCooldownChecks).
                Check(Cut(0), "with no cooldown reduction her Ultimate and Dash keep 25 / 7 s");
                Check(declared.Where(d => d.Kind == PNAbilityKind.Cooldown).All(d => d.ApplyCooldownReduction) && !declared.Any(d => d.Id.Path == "gura_melee_ready"), "her two cooldowns declare the reduction and the near form has none of its own");
                stat.SetSource(cdrSource, new[] { new EveStatModifier(PNContentIds.CooldownReduction, 20d, 0) });
                manager.Advance(0);
                Check(Cut(20) && errors.Count == 0, "20% cooldown reduction makes them 20 / 5.6 s" + Errors());
                stat.SetSource(cdrSource, new[] { new EveStatModifier(PNContentIds.CooldownReduction, 50d, 0) });
                manager.Advance(0);
                Check(Cut(50), "a stat change is followed on the next frame (50%)");
                abilities.GetCooldown(PNGuraContent.SkillReady).SetCooldown(8);
                Check(Period(PNGuraContent.SkillReady) == 4, "8 s set at a cast count 4 s at 50%");
                Check(!skill.ShowsBurst && !PNGuraStarFx.InBurst(skill.transform), "outside the Burst her views draw no stars");
                abilities.GrantState(PNGuraContent.BurstState);
                // Her views ask the Burst look, not an object on her (the stars of her strikes, Skill and Dash; a projectile asks through its shooter).
                Check(skill.ShowsBurst && PNGuraStarFx.InBurst(skill.transform) && PNGuraStarFx.InBurst(skill.GetComponentInChildren<Renderer>(true)?.transform ?? skill.transform)
                    && PNGuraStarFx.InBurst(new EveEntityId(995071)), "in the Burst every view of hers asks and gets yes");
                skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                skill.RequestSlot(PNSkillSlots.Attack, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Tap));
                Check(skill.CurrentInvocation != null && Ultimate() == PNGuraContent.BurstUltimateProfile && errors.Count == 0, "a strike runs in the Burst, which holds the Ultimate slot" + Errors());
                foreach (var d in declared)
                    if (d.Kind == PNAbilityKind.State) abilities.GrantState(d.Id);
                    else if (d.Kind == PNAbilityKind.Counter) abilities.GetCounter(d.Id).SetAmount(d.InitialAmount == d.Maximum ? 0 : d.Maximum);
                    else if (abilities.GetCooldown(d.Id).Current == d.InitialAmount) abilities.GetCooldown(d.Id).TryConsume(1);
                skill.DashRecovery.TryConsume(1);
                Check(Kept().Length == declared.Length && errors.Count == 0, "every Ability of the moveset is away from its start (" + Kept().Length + " of " + declared.Length + ")" + Errors());
                stat.ReceiveDamage(stat.CreateDamage(1000000d, false, PNContentIds.True));
                Check(stat.IsDead && skill.CurrentInvocation == null && errors.Count == 0, "the killing hit ends the cast and logs nothing" + Errors());
                Check(Kept().Length == 0, "death takes every Ability of the moveset back to its start; kept: " + string.Join(", ", Kept()));
                Check(!skill.ShowsBurst && !PNGuraStarFx.InBurst(skill.transform), "the Burst look is off with the Burst, so no more stars");
                Check(Ultimate() == outside && skill.DashRecovery.Current == skill.DashRecovery.Maximum && !skill.HasLook(PNGuraCoatLooks.Id),
                    "the Ultimate slot is the outside one again (" + Ultimate() + "), the Dash charges are full and no coat is drawn");
                // Death rebuilt the cooldowns from their definitions, with the reduction the body has.
                Check(Cut(50) && errors.Count == 0, "after death the cooldown reduction still counts" + Errors());
                stat.SetSource(cdrSource, Array.Empty<EveStatModifier>());
                manager.Advance(0);
                Check(Cut(0), "taking the reduction away gives back 25 / 7 s");
                loader.Unload();
                Check(errors.Count == 0, "unloading the dead Gura logs nothing" + Errors());
            }
            finally { Application.logMessageReceived -= Log; errors.Clear(); }
        }
        finally { Cleanup(deathScene); }

        // The authority with her player on another machine: that machine was free and began the next strike. During the hits of the strike that still runs here the press waits for its end; in the recovery, which
        // her Attack cuts, it begins at once (a strike begun late here allows its own step back too late, and the player's body is put back).
        var remoteScene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:gura_remote_strikes"));
            PNAbilityOwnerFixture.Attach();
            var (loader, skill) = Gura(remoteScene); var service = new PNSyncService(hub, true, 0, EveRegistrySession.Context); var root = loader.gameObject;
            var view = root.AddComponent<PNSkillOwnerView>(); var remote = root.AddComponent<PNSkillRemoteInput>();
            service.RegisterObject(target, skill); view.OnBound(service, target); remote.OnBound(service, target);
            skill.Bindings.TryGet(PNSkillSlots.Attack, out var attack); long key = 0; var advance = typeof(PNSkill).GetMethod("AdvanceBindings", BindingFlags.Instance | BindingFlags.NonPublic);
            void Frames(int count) { for (int i = 0; i < count; i++) { advance.Invoke(skill, new object[] { .01f }); remote.Pump(.01); } }
            void Click()
            {
                foreach (var phase in new[] { PNSkillInputPhase.Started, PNSkillInputPhase.Canceled })
                {
                    var row = new JObject { ["k"] = ++key, ["s"] = PNSkillSlots.Attack.ToString(), ["p"] = (int)phase, ["i"] = (int)PNSkillInteraction.Tap, ["f"] = attack.ToString() };
                    if (phase == PNSkillInputPhase.Started) row["g"] = 1; service.ReceiveCommand(owner, target, PNSkillRemoteInput.Command, row);
                }
            }
            Click(); var first = skill.CurrentInvocation; Check(first != null && remote.QueuedCount == 0, "the first strike of the player's machine begins here");
            Frames(5); Check(!skill.CutsOwnCast(PNSkillSlots.Attack), "its hit is still to come"); Click();
            Check(ReferenceEquals(skill.CurrentInvocation, first) && remote.QueuedCount == 2, "so the next press waits"); Frames(25);
            var second = skill.CurrentInvocation; Check(second != null && !ReferenceEquals(second, first) && remote.QueuedCount == 0 && remote.Refusals.Count == 0, "and begins as soon as the strike may be cut");
            Frames(25); Check(ReferenceEquals(skill.CurrentInvocation, second) && skill.CutsOwnCast(PNSkillSlots.Attack), "the second strike is in its recovery"); Click();
            Check(!ReferenceEquals(skill.CurrentInvocation, second) && skill.CurrentInvocation != null && remote.QueuedCount == 0, "a press now begins the third at once");
            remote.OnUnbound(); view.OnUnbound(); service.Dispose();
        }
        finally { Cleanup(remoteScene); }

        var clientScene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Client, EveContentCompatibility.Create(hub, docs, "test:gura_ability_client"));
            PNAbilityOwnerFixture.Attach();
            typeof(EveSessionContext).GetMethod("AdmitLocalOwner", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(EveRegistrySession.Context, new object[] { owner });
            var (loader, skill) = Gura(clientScene);
            var wire = new Wire(); var service = new PNSyncService(hub, false, owner, EveRegistrySession.Context) { Transport = wire };
            var root = loader.gameObject; var view = root.AddComponent<PNSkillOwnerView>(); var remote = root.AddComponent<PNSkillRemoteInput>();
            service.RegisterObject(target, skill); view.OnBound(service, target); remote.OnBound(service, target);
            service.ReceiveState(target, PNSkillOwnerView.State, 2, 1, PNAbilityOwnerFixture.Image(view, new JObject { ["a"] = new JArray(), ["b"] = bindings }));
            var abilities = skill.Abilities;
            bool Coat() => GuraResources.IsOn(abilities, PNGuraContent.WaterCoat);
            Application.logMessageReceived += Log;
            try
            {
                skill.RequestSlot(PNSkillSlots.Dash, dashStart); skill.RequestSlot(PNSkillSlots.Dash, dashHold);
                Check(Coat() && skill.IsPredictingDash && errors.Count == 0, "the owner guesses the held Dash and its coat" + Errors());
                // The Dash is short against a held button: it is over (here cut, as no fixed step runs) while the button is still down.
                skill.TryInterrupt(PNControlIds.Dash);
                Check(Coat() && !skill.IsDashing && !abilities.IsPredicting && errors.Count == 0, "the guessed Dash ends and the coat stays, with no guess left open" + Errors());
                int sent = wire.Sent.Count;
                // Her stun clean-up hangs on the Control state, which only the authority writes: it cannot run here.
                bool stunRefused = false; try { skill.Controls.Acquire("gura client stun", new[] { PNControlIds.SkillAll }).Dispose(); } catch (InvalidOperationException) { stunRefused = true; }
                Check(stunRefused && Coat() && errors.Count == 0, "Control state is not written on a client, so no stun ends the coat there" + Errors());
                skill.RequestSlot(PNSkillSlots.Dash, dashRelease);
                Check(errors.Count == 0, "letting go of the held Dash logs nothing" + Errors());
                Check(wire.Sent.Count == sent + 1 && (int)wire.Sent[sent]["p"] == (int)PNSkillInputPhase.Canceled && Coat(), "the release goes to the authority; the coat stays until its image says otherwise");
                var coat = abilities.Find(PNGuraContent.WaterCoat).Cast<PNAbilityState>().Single(state => state.IsActive);
                Check(!coat.End() && coat.IsActive, "outside a guess a replica's End does nothing and says so");
                var scope = abilities.BeginPrediction();
                Check(coat.End() && !coat.IsActive, "inside a guess the End is written");
                scope.Rollback();
                Check(coat.IsActive, "and a refused guess takes it back");
            }
            finally { Application.logMessageReceived -= Log; errors.Clear(); }
            remote.OnUnbound(); view.OnUnbound(); service.Dispose();
        }
        finally { Cleanup(clientScene); }
        return "PASS " + n + " Gura Ability authority checks";
    }
}
#endif
