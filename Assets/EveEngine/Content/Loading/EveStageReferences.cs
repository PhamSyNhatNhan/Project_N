using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace EveEngine
{
    // EN: Released content may not name test content, and no pack may name another pack's test content (Docs/ContentStagePlan.md 2.4, layer 1). Every text and field name of the JSON
    //     documents is compared with the test ids, whether or not test content is loaded, so the mistake shows in the Editor and not only in the game people play. References made in
    //     code are found by building the content with test content off (layer 2) and by the lookup message (layer 3).
    // VI: Nội dung phát hành không được gọi đồ thử, và không gói nào được gọi đồ thử của gói khác. Mọi chữ và tên trường trong JSON được so với id đồ thử, dù đồ thử đang bật hay tắt,
    //     nên lỗi lộ ngay ở Editor. Tham chiếu từ mã do bước dựng thử bản phát hành và lời báo lúc tra bắt.
    internal static class EveStageReferences
    {
        public static void Check(EveRegistryHub hub, IReadOnlyList<(EveContentDocument Document, EveStagedDocument Staged)> documents)
        {
            // Public ids of JSON entries are bound only after loading; by convention they are base:<path> of the game's entry.
            var test = new Dictionary<string, EveId>(StringComparer.Ordinal); var release = new HashSet<string>(StringComparer.Ordinal);
            void Test(EveId id) { test[id.ToString()] = id; if (id.Namespace == hub.TestPacks.Game) test[new EveId("base", id.Path).ToString()] = id; }
            void Release(EveId id) { release.Add(id.ToString()); if (id.Namespace == hub.TestPacks.Game) release.Add(new EveId("base", id.Path).ToString()); }
            foreach (var registry in hub.Snapshot().Values)
            {
                var marks = registry.Marks.Where(x => x.Value.Stage == EveContentStage.Test).Select(x => x.Key).ToArray();
                var own = new HashSet<EveId>(marks);
                foreach (var id in marks) Test(id);
                foreach (var definition in registry.Definitions) if (!own.Contains(definition.Id)) Release(definition.Id);
                foreach (var (publicId, identity) in ((EveIUntypedRegistry)registry).PublicIds())
                    if (own.Contains(identity)) test[publicId.ToString()] = identity; else release.Add(publicId.ToString());
            }
            foreach (var (_, staged) in documents)
            {
                foreach (var id in staged.Ids(EveContentStage.Test)) Test(id);
                foreach (var id in staged.Ids(EveContentStage.Release)) Release(id);
            }
            // One id may name entries of several kinds; while one of them is released the text alone cannot say which is meant.
            foreach (var id in release) test.Remove(id);
            if (test.Count == 0) return;

            foreach (var (document, staged) in documents)
                foreach (var (owner, stage, json) in staged.Parts)
                {
                    string pack = document.ContentNamespace ?? hub.TestPacks.Game;
                    string found = Find(json, text => test.TryGetValue(text, out var id) && (stage == EveContentStage.Release || id.Namespace != pack));
                    if (found == null) continue;
                    throw new FormatException($"Content document '{document.Name}': {(stage == EveContentStage.Release ? "release" : "test")} content {owner} names {found}, " +
                        (test[found].Namespace != pack ? "test content of another pack." : "which is test content. Give the one a release stage or the other a test stage."));
                }
        }

        private static string Find(JToken json, Func<string, bool> forbidden)
        {
            if (json is JObject obj)
            {
                foreach (var property in obj.Properties())
                {
                    if (forbidden(property.Name)) return property.Name;
                    string inner = Find(property.Value, forbidden); if (inner != null) return inner;
                }
                return null;
            }
            if (json is JArray list) { foreach (var item in list) { string inner = Find(item, forbidden); if (inner != null) return inner; } return null; }
            return json.Type == JTokenType.String && forbidden(json.Value<string>()) ? json.Value<string>() : null;
        }
    }
}
