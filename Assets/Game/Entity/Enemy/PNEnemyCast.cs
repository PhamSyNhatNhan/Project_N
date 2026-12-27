#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// What the Actions of the Star monsters share: who they aim at, where the owner looks, how far a step or a jump goes, which tags a spawned damage carries, and which Buffs are control.
internal static class PNEnemyCast
{
    public static PNStat Target(PNSkillActionContext c) { if (c.Targets == null) return null; foreach (var t in c.Targets) if (t != null && t.IsReady && !t.IsDead) return t; return null; }
    public static Vector3 Planar(Vector3 v) { v.y = 0; return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.zero; }
    public static Vector3 Aim(PNSkillActionContext c, PNStat target)
    {
        var d = target != null ? Planar(target.transform.position - c.Skill.transform.position) : Vector3.zero;
        return d.sqrMagnitude > 0f ? d : Planar(c.Direction ?? Vector3.forward);
    }
    public static void Face(PNSkillActionContext c, PNVisualBody body, Vector3 direction)
    {
        if (direction.sqrMagnitude < 1e-8f) return;
        c.Skill.GetComponent<PNEnemyMove>()?.TryFaceSkill(new Vector2(direction.x, direction.z));
        var actor = body != null ? body.Actor : null;
        if (actor != null) { var camera = PNViewCamera.Current; actor.SetFacingLeft(Vector3.Dot(direction, camera != null ? camera.transform.right : Vector3.right) < 0); }
    }
    // How far a jump toward `direction` goes: to the target, at most `range`, never into a wall.
    public static float JumpLength(Component owner, Vector3 direction, float toTarget, float range)
    {
        float free = Mathf.Min(toTarget, range) + .3f;
        if (owner.gameObject.scene.GetPhysicsScene().Raycast(owner.transform.position + Vector3.up * .2f, direction, out RaycastHit wall, free, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore)) free = wall.distance;
        return PNStarforgerPlanner.JumpDistance(toTarget, range, free);
    }
    public static JArray Tags(PNSkillActionContext c, JToken registered) => new JArray(c.EffectiveTags().Concat(PNSkillEffect.Ids(registered)).Select(x => x.ToString()).Distinct());
    // Every registered Buff that locks control permissions (a stun: the Lorica break and every profile of the control template). Taken from the payloads, so a control Buff added later is covered.
    public static EveId[] ControlBuffIds(EveRegistryHub hub)
    {
        var ids = new List<EveId>();
        foreach (var pair in hub.Buffs().Snapshot()) if (pair.Value.Payload is JObject o && o["permissionIds"] != null) ids.Add(pair.Key);
        return ids.ToArray();
    }
}
#endif
