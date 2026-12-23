using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EveEngine
{
    // EN: One content document with its `stage` and `show` read (Docs/ContentStagePlan.md 2.2, 3.2). The file states its stage once; an entry states it only when it differs. Entries are
    //     the objects of the top-level arrays: statDefinitions, characters and extensions.<pack>.<section>. Test entries of a pack whose test content is off are taken out here, so
    //     no parser and no content hash ever sees them.
    // VI: Một tài liệu nội dung đã đọc `stage` và `show`. Tệp khai một lần, từng mục chỉ khai khi khác. Mục thử của gói đang tắt nội dung thử bị gỡ ngay ở đây,
    //     nên không bộ đọc hay mã băm nào thấy chúng.
    internal sealed class EveStagedDocument
    {
        public const string StageField = "stage", ShowField = "show";
        // The document without the held back entries, its stage and show fields still in place; null when the whole file is held back.
        public JObject Content { get; private set; }
        public readonly List<(string Section, EveId Id, EveEntryMark Mark)> Marks = new List<(string, EveId, EveEntryMark)>();
        // Every part that may name other content: each kept entry, and what is left of the file around them.
        public readonly List<(string Owner, EveContentStage Stage, JToken Json)> Parts = new List<(string, EveContentStage, JToken)>();
        private readonly List<(EveId Id, EveContentStage Stage)> ids = new List<(EveId, EveContentStage)>();
        public IEnumerable<EveId> Ids(EveContentStage stage) => ids.Where(x => x.Stage == stage).Select(x => x.Id);
        public readonly List<(string Section, EveId Id)> HeldBack = new List<(string, EveId)>();

        public static EveStagedDocument Read(EveContentDocument document, EveTestPacks testPacks)
        {
            JToken json;
            using (var reader = new JsonTextReader(new StringReader(document.Json)) { DateParseHandling = DateParseHandling.None })
            {
                json = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new FormatException("Unexpected content after JSON document.");
            }
            var root = json as JObject ?? throw new FormatException("A content document is a JSON object.");
            var result = new EveStagedDocument();
            if (root[StageField] == null && document.RequiresStage)
                throw new FormatException("A pack file states its stage: \"stage\": \"release\" or \"stage\": \"test\" beside schemaVersion.");
            var fileStage = root[StageField] == null ? EveContentStage.Release : Stage(root[StageField], "The file");
            if (root[ShowField] != null) throw new FormatException("show belongs to one entry, not to a file.");
            bool allowed = testPacks.Allows(document.ContentNamespace);

            foreach (var (section, entries) in Sections(root))
                foreach (var entry in entries.OfType<JObject>().ToArray())
                {
                    if (entry[StageField] == null && entry[ShowField] == null && fileStage == EveContentStage.Release)
                    {
                        // An entry without a usable id is the parser's to refuse.
                        if (entry["id"]?.Type == JTokenType.String && EveId.TryParse(entry["id"].Value<string>(), out var plain)) result.ids.Add((plain, fileStage));
                        foreach (var skill in SkillIds(section, entry, false)) result.ids.Add((skill, fileStage));
                        result.Parts.Add((entry["id"]?.ToString() ?? section, fileStage, entry));
                        continue;
                    }
                    if (entry["id"]?.Type != JTokenType.String || !EveId.TryParse(entry["id"].Value<string>(), out var id))
                        throw new FormatException("An entry of '" + section + "' with a stage or show needs an id.");
                    var stage = entry[StageField] == null ? fileStage : Stage(entry[StageField], id.ToString());
                    if (fileStage == EveContentStage.Test && stage == EveContentStage.Release)
                        throw new FormatException(id + " is release content inside a test file; move it to a release file.");
                    var mark = new EveEntryMark(stage, Show(entry[ShowField], id));
                    // The skills declared inside a character or a held moveset live and go with it.
                    var skills = SkillIds(section, entry, true);
                    result.ids.Add((id, stage)); foreach (var skill in skills) result.ids.Add((skill, stage));
                    if (stage == EveContentStage.Test && !allowed)
                    {
                        result.HeldBack.Add((section, id));
                        foreach (var skill in skills) result.HeldBack.Add(("skills", skill));
                        entry.Remove();
                        continue;
                    }
                    result.Parts.Add((id.ToString(), stage, entry));
                    if (!mark.IsDefault) result.Marks.Add((section, id, mark));
                    if (stage == EveContentStage.Test) foreach (var skill in skills) result.Marks.Add(("skills", skill, new EveEntryMark(stage, null)));
                }
            // A held back file also takes its overrides with it.
            result.Content = fileStage == EveContentStage.Test && !allowed ? null : root;
            if (result.Content != null && root["overrides"] != null) result.Parts.Add(("overrides", fileStage, root["overrides"]));
            return result;
        }

        private static EveId[] SkillIds(string section, JObject entry, bool strict)
            => (section == "characters" || section == "heldMovesets") && entry["skill"] is JArray list
                ? list.OfType<JObject>().Where(x => x["id"]?.Type == JTokenType.String && (strict || EveId.TryParse(x["id"].Value<string>(), out _))).Select(x => EveId.Parse(x["id"].Value<string>())).ToArray()
                : Array.Empty<EveId>();

        // The document as the parsers know it: without the two fields.
        public JObject Plain()
        {
            var root = (JObject)Content.DeepClone();
            root.Remove(StageField);
            foreach (var (_, entries) in Sections(root))
                foreach (var entry in entries.OfType<JObject>()) { entry.Remove(StageField); entry.Remove(ShowField); }
            return root;
        }

        private static IEnumerable<(string Section, JArray Entries)> Sections(JObject root)
        {
            if (root["statDefinitions"] is JArray stats) yield return ("stats", stats);
            if (root["characters"] is JArray characters) yield return ("characters", characters);
            if (!(root["extensions"] is JObject extensions)) yield break;
            foreach (var pack in extensions.Properties())
                if (pack.Value is JObject sections)
                    foreach (var section in sections.Properties())
                        if (section.Value is JArray entries) yield return (section.Name, entries);
        }

        private static EveContentStage Stage(JToken token, string owner)
        {
            string text = token.Type == JTokenType.String ? token.Value<string>() : null;
            return text == "release" ? EveContentStage.Release : text == "test" ? EveContentStage.Test
                : throw new FormatException(owner + ": stage is \"release\" or \"test\".");
        }

        private static EveShow Show(JToken token, EveId owner)
        {
            if (token == null) return EveShow.Everywhere;
            if (token.Type == JTokenType.String && token.Value<string>() == "none") return EveShow.Nowhere;
            if (token is JArray list && list.Count > 0 && list.All(x => x.Type == JTokenType.String && EveId.TryParse(x.Value<string>(), out _)))
            {
                var ids = list.Select(x => EveId.Parse(x.Value<string>())).ToArray();
                if (ids.Distinct().Count() == ids.Length) return EveShow.In(ids);
            }
            throw new FormatException(owner + ": show is \"none\" or an array of distinct list ids; leave it out to show the entry in every list.");
        }
    }
}
