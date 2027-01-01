#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// Native (edit mode) check of Docs/GroundSurfacePlan.md GS1: every built-in map gives the same ground, terrain and solid cells per navigation cell. Writes one line per map to .utmp/ground_terrain_<time>.txt;
// the lines taken before GS1 are the reference (HANDOFF 2026-12-07).
public static class PNGroundTerrainChecks
{
    public static string Run()
    {
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs, null, EveGameRuntime.TestContentOn);
        EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "fixture:ground-baseline"));
        var lines = new List<string>();
        try
        {
            var session = EveRegistrySession.Context;
            var grounds = session.Registry.Get<PNGroundDefinition>().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToArray();
            var terrainOf = grounds.ToDictionary(x => x.Id.ToString(), x => x.Terrain.ToString());
            var known = session.Registry.Instances();
            var maps = new List<PNGridWorldDescriptor> { PNHallMaps.HallDescriptor(), PNHallMaps.LobbyDescriptor(), PNArenaMaps.Descriptor() };
            foreach (var id in new[] { PNRoundRoomMaps.RoomMapId, PNRoundRoomMaps.ShopMapId }) maps.Add(PNRoundRoomMaps.Descriptor(id));
            maps.Add(new PNGridWorldDescriptor(96, 64, .5f, PNGridIds.TestMazeMap.ToString(), 1));
            maps.Add(new PNGridWorldDescriptor(64, 64, .5f, PNGridIds.FlatMap.ToString(), 1));
            foreach (var descriptor in maps)
            {
                var data = new PNGridWorldData(descriptor, grounds.Select(x => x.Id.ToString()).ToArray());
                var entry = PNGridMaps.Find(session.Registry, descriptor.Map);
                if (entry != null)
                {
                    var restored = entry.Build(descriptor, data.Palette, grounds.Select(x => x.Walkable).ToArray(), s => EveId.TryParse(s, out var p) ? known.GetEffectiveKind<PNPlaceableDefinition>(p) : null, PNGridMapContent.From(session.Registry));
                    restored.ApplyAll(data, PNGridMapContent.From(session.Registry).Shape);
                }
                else PNGridTestMaps.Fill(data, descriptor.Map, descriptor.Seed);
                ulong hash = 1469598103934665603UL; var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
                for (int z = 0; z < data.Depth; z++) for (int x = 0; x < data.Width; x++)
                {
                    string g = data.GroundId(x, z), t = terrainOf[g];
                    string key = g + "|" + t + "|" + (data.IsSolid(x, z) ? 1 : 0);
                    foreach (char c in key) hash = (hash ^ c) * 1099511628211UL;
                    counts.TryGetValue(t, out int n); counts[t] = n + 1;
                }
                lines.Add(descriptor.Map + " " + data.Width + "x" + data.Depth + " hash " + hash.ToString("x16") + " terrains " + string.Join(",", counts.Select(kv => kv.Key + "=" + kv.Value)) + " solid " + data.SolidCount);
            }
        }
        finally { EveRegistrySession.End(); }
        File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), ".utmp", "ground_terrain_" + DateTime.Now.ToString("HHmmss") + ".txt"), lines);
        return string.Join("\n", lines);
    }
}
#endif
