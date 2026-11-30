using System.Text;
using PanelForge.AI.Contracts;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

/// <summary>Viết script cho một Scene từ brief + Bible snapshot; ở lượt sửa nhận bản nháp trước + finding chặn của Continuity.</summary>
public sealed class WriterAgent
{
    public static readonly PromptInfo Prompt = PromptLibrary.Load("writer");

    private readonly AgentRunner _runner;

    public WriterAgent(AgentRunner runner) => _runner = runner;

    public async Task<(AgentCall<ScriptDraft> Call, string InputJson)> RunAsync(
        AgentContext ctx, KeyMaps keys, int round, ScriptDraft? previous, ContinuityReport? previousFindings, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:writer]] [[round:{round}]] [[direction:{ctx.ReadingDirection}]]");
        sb.AppendLine("## Brief (dữ liệu)").AppendLine(ctx.Brief).AppendLine();
        sb.AppendLine("## Scene").AppendLine($"{ctx.SceneHeading} — {ctx.SceneSummary}").AppendLine();
        if (!string.IsNullOrWhiteSpace(ctx.SeriesStoryArc))
            sb.AppendLine("## Story arc của Series (dữ liệu)").AppendLine(ctx.SeriesStoryArc).AppendLine();
        if (!string.IsNullOrWhiteSpace(ctx.ChapterOutline))
            sb.AppendLine($"## Outline chương {ctx.ChapterNumber} (dữ liệu)").AppendLine(ctx.ChapterOutline).AppendLine();
        sb.AppendLine($"## Bible hiệu lực tại chương {ctx.ChapterNumber} (dữ liệu)").AppendLine(PromptText.BibleBlock(ctx, keys)).AppendLine();
        sb.AppendLine("## Script có sẵn trong scene (dữ liệu)").AppendLine(PromptText.BaselineBlock(ctx, keys)).AppendLine();
        if (ctx.AppendScript)
            sb.AppendLine("## Chế độ viết nối")
                .AppendLine("Chỉ viết các dòng MỚI nối tiếp ngay sau dòng cuối của script có sẵn. Không lặp lại, không viết lại, không sửa dòng cũ; mảng lines chỉ chứa dòng mới, order bắt đầu từ 1.")
                .AppendLine();

        object? findingsInput = null;
        if (previous is not null && previousFindings is not null)
        {
            var blocking = previousFindings.Findings.Where(f => f.Severity == AiProtocol.SeverityBlocking).ToList();
            sb.AppendLine($"## Bản nháp trước (lượt {previous.Round})").AppendLine(PromptText.ScriptBlock(previous, keys)).AppendLine();
            sb.AppendLine("## Finding Blocking của Continuity cần xử lý");
            var lineKeysById = previous.Lines.ToDictionary(l => l.LineId, l => $"L{l.Order}");
            foreach (var f in blocking)
                sb.AppendLine($"- dòng [{string.Join(",", f.ScriptLineIds.Select(i => lineKeysById[i]))}]: {f.Description} | gợi ý: {f.SuggestedFix}");
            findingsInput = blocking;
        }
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var inputJson = AiJson.Serialize(new
        {
            round,
            brief = ctx.Brief,
            readingDirection = ctx.ReadingDirection,
            bible = keys.Bible.Select(kv => new { key = kv.Key, entryId = kv.Value.EntryId, revisionId = kv.Value.RevisionId, code = kv.Value.Code }),
            baselineScript = ctx.BaselineScript,
            previousDraft = previous,
            blockingFindings = findingsInput
        });

        var call = await _runner.RunAsync<ScriptDraft>(Prompt, sb.ToString(), text => Parse(text, ctx, keys, round), ct, lowReasoning: true);
        return (call, inputJson);
    }

    private static string? Clean(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.Trim().Equals("null", StringComparison.OrdinalIgnoreCase) ? null : s.Trim();

    /// <summary>Đoán loại mục Bible từ tiền tố mã model tự đặt (CHR_/LOC_/PROP_...); null nếu không đoán được.</summary>
    private static string? CategoryFromCode(string? code)
    {
        var c = code?.ToUpperInvariant() ?? "";
        if (c.StartsWith("CHR") || c.StartsWith("CHAR")) return "Character";
        if (c.StartsWith("LOC") || c.StartsWith("PLACE")) return "Location";
        if (c.StartsWith("PROP") || c.StartsWith("ITEM") || c.StartsWith("OBJ")) return "Prop";
        return null;
    }

    private static (ScriptDraft?, IReadOnlyList<string>) Parse(string text, AgentContext ctx, KeyMaps keys, int round)
    {
        var model = OutputParser.Parse<WriterOutput>(text, out var error);
        if (model is null) return (null, [error!]);
        if (model.Lines is null or { Count: 0 }) return (null, ["Thiếu mảng lines."]);

        var unknownSpeakers = new Dictionary<string, List<int>>();
        var lines = new List<ScriptDraftLine>();
        for (var i = 0; i < model.Lines.Count; i++)
        {
            var l = model.Lines[i];
            Guid? speaker = null;
            if (!string.IsNullOrWhiteSpace(l.Speaker) && !l.Speaker.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                var code = l.Speaker.Trim().ToUpperInvariant();
                if (keys.CharactersByCode.TryGetValue(code, out var c)) speaker = c.EntryId;
                else if (keys.CharactersByCode.Values.FirstOrDefault(ch => ch.Name.Equals(l.Speaker.Trim(), StringComparison.OrdinalIgnoreCase)) is { } byName) speaker = byName.EntryId;
                else if (unknownSpeakers.TryGetValue(code, out var at)) at.Add(i + 1);
                else unknownSpeakers[code] = [i + 1];
            }
            var kind = Clean(l.Kind);
            var lineText = Clean(l.Text);
            var spoken = kind is "Dialogue" or "Thought";
            var dialogue = kind is null ? Clean(l.Dialogue) : spoken ? lineText : null;
            var stage = kind is null ? Clean(l.StageDirection) : spoken ? null : lineText;
            var effectiveKind = kind ?? (dialogue is null ? "Action" : "Dialogue");
            var name = speaker is null ? Clean(l.NewSpeaker) : keys.CharactersByCode.Values.First(c => c.EntryId == speaker).Name;
            var label = effectiveKind == "Action" || name is null ? null
                : Clean(l.Parenthetical) is { } tone ? $"{name} ({tone})" : name;
            var refs = new List<ScriptDraftRef>();
            var refText = stage ?? dialogue ?? "";
            foreach (var r in l.Refs ?? [])
            {
                // Như Backend (ScriptBibleRefs): thẻ có cụm chữ không nằm trong dòng (vd model gắn tên cho đại từ "cậu")
                // thì bỏ thẻ, không làm hỏng cả bản nháp; thẻ chỉ để tô sáng, không phải nội dung script.
                var surface = r.Text?.Trim();
                if (string.IsNullOrEmpty(surface) || !refText.Contains(surface, StringComparison.OrdinalIgnoreCase)) continue;
                var code = Clean(r.Code);
                var entry = code is null ? null : ctx.Bible.FirstOrDefault(b => b.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
                if (entry is not null)
                {
                    // Script chỉ gắn thẻ Nhân vật/Địa điểm/Đạo cụ; mục khác (Thuật ngữ, Luật...) thì bỏ thẻ, giữ nội dung dòng
                    if (entry.Category is not ("Character" or "Location" or "Prop")) continue;
                    refs.Add(new ScriptDraftRef(surface, entry.EntryId));
                    continue;
                }
                // Mã không có trong Bible (model tự đặt, vd LOC_GATE): coi như mục mới cần định nghĩa thay vì huỷ cả bản nháp.
                // Không đoán được loại thì bỏ thẻ — thẻ chỉ để tô sáng, nội dung dòng vẫn giữ nguyên.
                var category = Clean(r.Category) ?? CategoryFromCode(code);
                if (category is "Character" or "Location" or "Prop")
                    refs.Add(new ScriptDraftRef(surface, null, Clean(r.NewName) ?? surface, category));
            }
            // LineId do ứng dụng cấp, không phải model
            lines.Add(new ScriptDraftLine(Guid.NewGuid(), i + 1, speaker, dialogue, stage, kind, label, refs.Count > 0 ? refs : null));
        }
        if (unknownSpeakers.Count > 0)
        {
            // Lỗi này cũng được gửi lại cho model ở lượt sửa, nên kèm danh sách code hợp lệ.
            var allowed = keys.CharactersByCode.Count == 0
                ? "chưa có nhân vật nào được khoá hồ sơ"
                : "chỉ được dùng " + string.Join(", ", keys.CharactersByCode.Values.Select(c => c.Code));
            return (null, unknownSpeakers.Select(kv =>
                $"Speaker '{kv.Key}' (dòng {string.Join(", ", kv.Value)}) không nằm trong danh sách nhân vật AI được dùng ({allowed}). " +
                "Nhân vật phải có hồ sơ đã được Editor khoá canon thì AI mới dùng được.").ToList());
        }


        var draft = new ScriptDraft(AiProtocol.SchemaVersion, ctx.RunId, ctx.SceneId, round, lines,
            ctx.BibleRevisionIds, model.RevisionNotes);
        var validation = ContentRules.ValidateScript(
            draft, ctx.RunId, ctx.SceneId,
            keys.CharactersByCode.Values.Select(c => c.EntryId).ToHashSet(), ctx.BibleRevisionIds.ToHashSet());
        return validation.Count == 0 ? (draft, []) : (null, validation);
    }
}