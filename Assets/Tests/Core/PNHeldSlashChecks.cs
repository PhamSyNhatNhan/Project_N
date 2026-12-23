#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// The slash of held weapons on the authority (Docs/SandboxControlsPlan.md 13, SC4): the practice sword's strike is drawn on its own hit sector, at the size and the pace the hit has, in the sandbox's colour,
// and nothing of it is left when the strike is over, is cut or is not a slash. Edit Mode, the shipped prefab, content and materials, no Mirror; the other machines are checked in the Player.
public static class PNHeldSlashChecks
{
    private const float Step = 1f / 60f;

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle stopped Edit Mode required.");
        int n = 0; void Check(bool ok, string what) { if (!ok) throw new Exception("Held slash check " + n + ": " + what); n++; }
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        EveRegistryHub Build(EveContentDocument[] from) => new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, from, null, EveGameRuntime.TestContentOn);
        EveContentDocument[] With(string old, string text) { var copy = docs.ToArray(); int at = Array.FindIndex(copy, x => x.Json.Contains("project_n:practice_blade_moveset") && x.Json.Contains(old)); var d = copy[at]; copy[at] = new EveContentDocument(d.Name, d.Json.Replace(old, text), d.ContentNamespace, d.IsMetadata, d.Dependencies, d.RequiresStage); return copy; }
        const string Hits = "\"hits\": [{\"at\": 0.12, \"value\": {\"amount\": 100, \"statId\": \"base:attack_power\"}}]";

        // ---- content
        var hub = Build(docs); Check(hub.Get<PNLookDefinition>().TryGet(PNHeldItemContent.SlashLook, out _) && hub.Get<PNLookDefinition>().TryGet(EveId.Parse("base:held_slash"), out _), "the slash is a registered look, with its base alias");
        var named = (string)((JObject)hub.Skills.Get(PNHeldItemContent.PracticeSlash).Data)["action"]["perform"]["look"]; Check(named == PNHeldItemContent.SlashLook.ToString(), "the practice sword names it in its data: " + named);
        var action = hub.Actions().Get(PNHeldItemContent.ComboStrikeAction); Check(!action.HasView && action.PresentationScaleTag == PNContentIds.MeleeScale, "the strike has no picture of its own, and tells the look its size");
        bool refused = false; try { Build(With("\"look\": \"project_n:held_slash\"", "\"look\": \"project_n:no_such_look\"")); } catch (Exception) { refused = true; } Check(refused, "a look nobody registered is refused when the content loads");
        Check(PNHeldSlash.Materials.Length == 3 && PNHeldSlash.Materials.All(m => m != null && m.shader.name == "AllIn1Vfx/AllIn1VfxURP" && AssetDatabase.GetAssetPath(m.mainTexture).StartsWith("Assets/Resources/PNVfx/HeldSlash/")), "its materials are the exported ones with their own textures");
        Check(PNSandboxEffectColour.Of(null) == Color.white, "the sandbox's effects are white");

        // ---- the strike of the sword
        Strike(hub, null, (body, skill, stat, press, frame, take) =>
        {
            MeshRenderer Slash() => body.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "PN held slash").SingleOrDefault();
            // How far the picture reaches on the ground, and the widest angle from the aim, over the part of it that is drawn.
            (float Reach, float Angle, Color Paint) Measure()
            {
                var renderer = Slash(); var mesh = renderer.GetComponent<MeshFilter>().sharedMesh; var points = mesh.vertices; var colours = mesh.colors; float reach = 0, angle = 0; var paint = Color.clear; var centre = body.transform.position;
                for (int i = 0; i < points.Length; i++) { var p = renderer.transform.TransformPoint(points[i]) - centre; p.y = 0; if (p.magnitude < .05f) continue; reach = Mathf.Max(reach, p.magnitude); angle = Mathf.Max(angle, Vector3.Angle(p, Vector3.right)); if (colours[i].a > .9f && i >= points.Length / 3) paint = colours[i]; }
                return (reach, angle, paint);
            }
            int drawn = PNHeldSlashLook.Drawn; Check(Slash() == null && press() && drawn == PNHeldSlashLook.Drawn, "nothing is drawn before the strike's first step");
            int shown = 0, first = -1, last = -1, frames = 0; float far = 0, wide = 0; Color paint = default;
            while (skill.CurrentInvocation != null) { frame(); frames++; var s = Slash(); if (s != null && s.enabled) { shown++; if (first < 0) first = frames; last = frames; var m = Measure(); far = Mathf.Max(far, m.Reach); wide = Mathf.Max(wide, m.Angle); if (m.Paint.a > 0) paint = m.Paint; } if (frames > 200) throw new Exception("The strike never ended."); }
            Check(PNHeldSlashLook.Drawn == drawn + 1, "one strike is drawn once"); Check(first >= 2 && first <= 5 && last >= 19 && last < frames && shown == last - first + 1, "it begins just before the hit at 0.12 s and is over before the strike is (0.4 s): frames " + first + " to " + last + " of " + frames);
            Check(Mathf.Abs(far - 1.7f) < .06f && Mathf.Abs(wide - 60f) < 1.5f, "it covers the hit's own sector, 1.7 m and 60 degrees to each side: " + far.ToString("F2") + " m, " + wide.ToString("F1"));
            Check(paint.r == paint.g && paint.g == paint.b && paint.r > .9f, "in white: " + paint); Check(Slash() == null && PNHeldSlashLook.LastReach == 1.7f, "nothing is left when the strike is over");
            // Size and pace.
            var source = EveId.Parse("test:slash"); stat.SetSource(source, new[] { new EveStatModifier(PNContentIds.MeleeScale, .5, 1) }); Check(press(), "a second strike"); far = 0; while (skill.CurrentInvocation != null) { frame(); var s = Slash(); if (s != null && s.enabled) far = Mathf.Max(far, Measure().Reach); }
            Check(Mathf.Abs(far - 2.55f) < .09f && Mathf.Abs(PNHeldSlashLook.LastReach - 2.55f) < .001f, "with half more melee size the picture is half bigger, like the hit: " + far.ToString("F2")); stat.RemoveSource(source);
            stat.SetSource(source, new[] { new EveStatModifier(PNContentIds.AttackSpeed, 100, 0) }); Check(press(), "a third"); shown = 0; int fast = 0; while (skill.CurrentInvocation != null) { frame(); fast++; var s = Slash(); if (s != null && s.enabled) shown++; }
            Check(fast < frames * .6f && shown > 5 && shown < (last - first + 1) * .65f, "at twice the attack speed the picture is twice as quick: " + shown + " of " + fast + " frames"); stat.RemoveSource(source);
            // Cut.
            Check(press(), "a fourth"); for (int i = 0; i < 8; i++) frame(); Check(Slash() != null && Slash().enabled, "in the middle it shows"); skill.CancelCast("test"); frame(); Check(Slash() == null, "a strike that is cut leaves nothing");
            // Another weapon whose data names no look.
            drawn = PNHeldSlashLook.Drawn; take("project_n:test_five_blade", "project_n:test_five_moveset"); Check(press(), "the other blade strikes"); while (skill.CurrentInvocation != null) { frame(); Check(Slash() == null, "a strike that names no look has none"); } Check(PNHeldSlashLook.Drawn == drawn, "and counts none");
        });

        // ---- a weapon with two hits, the second to the side and wider: one slash each, on the hit's own sector
        var two = Build(With(Hits, "\"hits\": [{\"at\": 0.1, \"value\": {\"amount\": 50, \"statId\": \"base:attack_power\"}}, {\"at\": 0.3, \"yawDegrees\": 90, \"radius\": 2.4, \"angle\": 60, \"value\": {\"amount\": 50, \"statId\": \"base:attack_power\"}}]"));
        Strike(two, null, (body, skill, stat, press, frame, take) =>
        {
            MeshRenderer[] Slashes() => body.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "PN held slash").ToArray(); Check(press(), "two hits"); bool early = false, late = false; Vector3 side = default; float reach = 0;
            while (skill.CurrentInvocation != null)
            {
                frame(); var s = Slashes(); if (s.Length != 2) continue; early |= s[0].enabled && !s[1].enabled; if (!s[1].enabled) continue; late = true; side = s[1].transform.forward; reach = Mathf.Max(reach, s[1].GetComponent<MeshFilter>().sharedMesh.vertices.Max(p => new Vector2(p.x, p.z).magnitude));
            }
            Check(early && late && Vector3.Angle(side, Vector3.back) < 1f && Mathf.Abs(reach - 2.4f) < .08f && Slashes().Length == 0, "each hit has its slash, turned and sized as the hit: " + side + " " + reach.ToString("F2"));
        });
        return "Held slash PASS " + n;
    }

    private delegate void Script(GameObject body, PNSandboxSkill skill, PNStat stat, Func<bool> press, Action frame, Action<string, string> take);
    // One sandbox player with the practice sword in its hand, aiming along +x.
    private static void Strike(EveRegistryHub hub, string character, Script script)
    {
        var advance = typeof(PNSkill).GetMethod("AdvanceBindings", BindingFlags.Instance | BindingFlags.NonPublic); var scene = EditorSceneManager.NewPreviewScene(); GameObject body = null;
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, Array.Empty<EveContentDocument>(), "test:held_slash"));
            body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Sandbox/Prefab/SandboxPlayer.prefab"), scene);
            body.SetActive(false); body.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(995291), EveId.Parse(character ?? "project_n:gura"), 0); body.GetComponent<EveEntityLoader>().Load(hub); body.SetActive(true);
            var skill = body.GetComponent<PNSandboxSkill>(); var abilities = body.GetComponent<PNAbilityManager>().Abilities; var hand = EveId.Parse("project_n:hand_1");
            void Take(string item, string set) { if (!skill.Take(EveId.Parse(item), null, hub.HeldMovesets().Get(EveId.Parse(set)), Array.Empty<EveStatModifier>())) throw new Exception("Not taken: " + item); }
            Take("project_n:practice_blade", "project_n:practice_blade_moveset"); skill.AimPoint = body.transform.position + Vector3.right * 2f;
            bool Press() { long before = skill.ActivationSerial; skill.RequestSlot(hand, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)); skill.RequestSlot(hand, new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap)); return skill.ActivationSerial == before + 1; }
            script(body, skill, body.GetComponent<PNStat>(), Press, () => { advance.Invoke(skill, new object[] { Step }); abilities.Advance(Step); }, Take);
        }
        finally
        {
            try { if (body != null) { body.GetComponent<EveEntityLoader>().Unload(); body.SetActive(false); } }
            finally { try { if (EveRegistrySession.State != EveSessionState.Stopped) EveRegistrySession.End(); } finally { EditorSceneManager.ClosePreviewScene(scene); } }
        }
    }
}
#endif
