using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EveEngine;

// EN: What just happened in a world, for those who live in it to react to (PNStrollSettings, `when: "moment"`): an id and nothing else. Told on the machine that decides (host or offline) and heard there only; what an NPC
//     does about it is a cast, which every machine sees. It keeps the last time of each id, so nothing has to be subscribed or cleaned up, and it goes away with its world. A mod may tell and hear ids of its own.
// VI: Chuyện vừa xảy ra trong một world để NPC phản ứng: chỉ là một id, chỉ có ở máy quyết định; việc NPC làm là một lần ra chiêu nên máy nào cũng thấy.
public static class PNWorldMoments
{
    // Somebody paid for something in a shop.
    public static readonly EveId Sale = EveId.Parse("project_n:moment.sale");
    private sealed class Told { public readonly Dictionary<EveId, int> Times = new Dictionary<EveId, int>(); }
    private static readonly ConditionalWeakTable<EveWorldContext, Told> worlds = new ConditionalWeakTable<EveWorldContext, Told>();
    public static void Tell(EveWorldContext world, EveId moment)
    { if (world == null || !moment.IsValid) return; var told = worlds.GetOrCreateValue(world).Times; told.TryGetValue(moment, out int n); told[moment] = unchecked(n + 1); }
    // How often it was told in this world: a listener remembers the number it last saw.
    public static int Times(EveWorldContext world, EveId moment) => world != null && worlds.TryGetValue(world, out var told) && told.Times.TryGetValue(moment, out int n) ? n : 0;
}
