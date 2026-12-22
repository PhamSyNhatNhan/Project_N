#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// When Gura's Skill slot answers again after each of its two forms (Docs/AbilitySourcePlan.md 2.1): the slot is pressed every frame until it takes the press. Edit Mode, no Mirror, the authority.
// `Measure` only presses and looks, so the same lines can be taken from another version of the code and compared.
public static class PNGuraSkillCooldownChecks
{
    private const int Rate = 60;
    public static string Run()
    {
        int n = 0; void Check(bool ok, string what) { if (!ok) throw new Exception("Gura Skill cooldown check " + n + ": " + what); n++; }
        var rows = Measure();
        // form, reduction, seconds until the next press is taken (a press takes the frame the recovery ends in, or the one after it)
        foreach (var (form, percent, seconds) in rows)
        {
            double want = (form == "near" ? 8d : 5d) * (1d - percent / 100d);
            Check(seconds >= want - 1e-6 && seconds <= want + 2d / Rate, form + " form at " + percent + "% reduction answers again after " + seconds.ToString("0.000", CultureInfo.InvariantCulture) + " s, expected " + want.ToString("0.###", CultureInfo.InvariantCulture));
        }
        return "PASS " + n + " Gura Skill cooldown checks";
    }
    public static string Report() => string.Join("\n", Measure().Select(r => r.form + " " + r.percent + "% " + r.seconds.ToString("0.0000", CultureInfo.InvariantCulture)));

    private static List<(string form, double percent, double seconds)> Measure()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle stopped Edit Mode required.");
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
        var started = new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap); var released = new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap);
        var rows = new List<(string, double, double)>();
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:gura_skill_cooldown"));
            var managers = new GameObject("Gura cooldown managers"); SceneManager.MoveGameObjectToScene(managers, scene);
            managers.AddComponent<PNAreaManager>().Initialize(EveRegistrySession.Context);
            var projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(EveRegistrySession.Context, new PNProjectileProfile()); projectiles.ManualAdvance = true;
            managers.AddComponent<PNBlastManager>().Initialize(EveRegistrySession.Context);
            var gura = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"), scene);
            gura.SetActive(false); gura.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(995081), PNGuraContent.Character, 5);
            var skill = gura.GetComponent<PNGuraSkill>(); typeof(PNPlayerSkill).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(skill, null);
            gura.GetComponent<EveEntityLoader>().Load(hub); gura.SetActive(true);
            var stat = gura.GetComponent<PNStat>(); var cdr = EveId.Parse("test:gura_cdr");
            var foe = new GameObject("Gura cooldown target"); foe.SetActive(false); SceneManager.MoveGameObjectToScene(foe, scene); foe.layer = PNLayers.Enemy;
            foe.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(995082), EveId.Parse("project_n:dummy"), 0); foe.AddComponent<PNEnemyStat>(); foe.AddComponent<CapsuleCollider>().radius = .18f;
            foe.AddComponent<EveEntityLoader>().Load(hub); foe.SetActive(true);

            void Place(bool near) { foe.transform.position = new Vector3(near ? 1.5f : 5f, 0f, 0f); gura.transform.position = Vector3.zero; Physics.SyncTransforms(); }
            // The form the press took, or null when the slot did not answer.
            string Press()
            {
                int melees = GuraCastBehavior.Melees, throws = GuraCastBehavior.Throws;
                skill.RequestSlot(PNSkillSlots.Skill, started);
                string taken = GuraCastBehavior.Melees > melees ? "near" : GuraCastBehavior.Throws > throws ? "throw" : null;
                skill.CancelBindingExecution(); skill.RequestSlot(PNSkillSlots.Skill, released); return taken;
            }
            foreach (double percent in new[] { 0d, 20d, 50d })
            {
                stat.SetSource(cdr, percent == 0d ? Array.Empty<EveStatModifier>() : new[] { new EveStatModifier(PNContentIds.CooldownReduction, percent, 0) }); gura.GetComponent<PNAbilityManager>().Advance(0);
                // Each form after itself and after the other one: a form must not leave its seconds behind. The press that ends one wait is the cast that starts the next.
                var order = new[] { false, true, true, false, false, true };
                Place(order[0]); skill.Abilities.Advance(100d); string form = Press();
                for (int i = 0; i < order.Length; i++)
                {
                    if (form != (order[i] ? "near" : "throw")) throw new Exception("The Skill slot took '" + (form ?? "nothing") + "' for the " + (order[i] ? "near" : "throw") + " form.");
                    int frames = 0; Place(order[(i + 1) % order.Length]); string next;
                    do { skill.Abilities.Advance(1d / Rate); if (++frames > 20 * Rate) throw new Exception("The Skill slot never answered again."); } while ((next = Press()) == null);
                    rows.Add((form, percent, frames / (double)Rate)); form = next;
                }
            }
        }
        finally
        {
            try
            {
                foreach (var root in scene.GetRootGameObjects()) if (root != null) foreach (var loader in root.GetComponentsInChildren<EveEntityLoader>(true)) { try { loader.Unload(); } catch (Exception) { } }
                foreach (var root in scene.GetRootGameObjects()) if (root != null) root.SetActive(false);
            }
            finally { try { if (EveRegistrySession.State != EveSessionState.Stopped) EveRegistrySession.End(); } finally { EditorSceneManager.ClosePreviewScene(scene); } }
        }
        return rows;
    }
}
#endif
