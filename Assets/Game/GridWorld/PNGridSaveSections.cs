#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What other systems keep inside a grid world's save (Docs/ItemFoundationPlan.md IT2b: the containers that live in the world). A section has a name ("<namespace>:<name>"), writes its part of a
//     world when the world is saved (main thread), and reads it back when the world is restored. The grid save service asks each section of the play; a section of a removed mod is kept as read
//     and written back. A section that fails to read is logged and its data kept, so nothing is lost.
// VI: Phần dữ liệu mà hệ thống khác gửi kèm bản lưu world lưới (nơi chứa của world). Mỗi phần có tên, ghi lúc lưu, đọc lúc khôi phục; phần lạ được giữ nguyên.
public interface IPNGridSaveSection
{
    string Name { get; }
    // Changes whenever what Write would give for this world changes (the save is then dirty).
    long Signature(EveWorldContext world);
    // Null = nothing to keep for this world.
    JObject Write(EveWorldContext world);
    void Read(EveWorldContext world, JObject data);
}

public static class PNGridSaveSections
{
    private static readonly Dictionary<EveSessionContext, List<IPNGridSaveSection>> sections = new Dictionary<EveSessionContext, List<IPNGridSaveSection>>();
    public static IReadOnlyList<IPNGridSaveSection> Of(EveSessionContext session) => session != null && sections.TryGetValue(session, out var list) ? list : (IReadOnlyList<IPNGridSaveSection>)Array.Empty<IPNGridSaveSection>();
    public static void Add(EveSessionContext session, IPNGridSaveSection section)
    {
        if (session == null || section == null) throw new ArgumentNullException(session == null ? nameof(session) : nameof(section));
        if (!sections.TryGetValue(session, out var list)) sections[session] = list = new List<IPNGridSaveSection>();
        if (list.Exists(x => x.Name == section.Name)) throw new InvalidOperationException("Save section " + section.Name + " is already there.");
        list.Add(section);
    }
    public static void Remove(EveSessionContext session, IPNGridSaveSection section)
    {
        if (session == null || !sections.TryGetValue(session, out var list)) return;
        list.Remove(section); if (list.Count == 0) sections.Remove(session);
    }
}
#endif
