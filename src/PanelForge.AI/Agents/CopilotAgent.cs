using System.Text;
using PanelForge.AI.Contracts;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

public sealed record CopilotOutput(string? Text, string? Reason);
public sealed record MetadataOutput(string? Logline, string? Synopsis, string? Genre, string? Teaser, string? AgeRating, string? Reason);

/// <summary>
/// Copilot sync: một lần gọi model cho MỘT dòng thoại (viết lại giọng / rút gọn theo maxChars do FE đo).
/// Dùng chung AgentRunner (parse JSON + đúng một lần sửa output); kiểm tra kết quả bằng <see cref="CopilotRules"/>.
/// </summary>
public sealed class CopilotAgent
{
    private static readonly Dictionary<string, PromptInfo> Prompts = new()
    {
        [CopilotTasks.WriterRewrite] = PromptLibrary.Load("copilot_writer_rewrite"),
        [CopilotTasks.LettererShorten] = PromptLibrary.Load("copilot_letterer_shorten"),
        [CopilotTasks.PublisherMetadata] = PromptLibrary.Load("copilot_publisher_metadata"),
        [CopilotTasks.ChapterRecap] = PromptLibrary.Load("copilot_chapter_recap"),
        [CopilotTasks.BibleStubDraft] = PromptLibrary.Load("copilot_bible_stub"),
        [CopilotTasks.ImpactRipple] = PromptLibrary.Load("copilot_impact_ripple"),
        [CopilotTasks.WriterNextLine] = PromptLibrary.Load("copilot_writer_next_line"),
        [CopilotTasks.TranslationBatch] = PromptLibrary.Load("copilot_translation_batch"),
        [CopilotTasks.TranslationSfx] = PromptLibrary.Load("copilot_translation_sfx")
    };

    /// <summary>Đếm ký tự là việc model hay sai vài ký tự, nên rút gọn được sửa thêm một lần.</summary>
    private const int ShortenRepairAttempts = 2;

    private readonly AgentRunner _runner;

    public CopilotAgent(AgentRunner runner) => _runner = runner;

    public static bool Supports(string task) => Prompts.ContainsKey(task);

    public async Task<CopilotResponse> RunAsync(CopilotRequest req, CancellationToken ct)
    {
        var prompt = Prompts[req.Task];
        if (req.Task == CopilotTasks.PublisherMetadata) return await RunMetadataAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.BibleStubDraft) return await RunStubDraftAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.ImpactRipple) return await RunImpactAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.WriterNextLine) return await RunNextLineAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.TranslationBatch) return await RunTranslationBatchAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.TranslationSfx) return await RunSfxAsync(prompt, req, ct);
        if (req.Task == CopilotTasks.ChapterRecap)
        {
            var recap = await _runner.RunAsync<CopilotOutput>(prompt, $"[[agent:copilot]] [[task:{req.Task}]]\n{req.RecapRows}", text =>
            {
                var output = OutputParser.Parse<CopilotOutput>(text, out var error);
                return output?.Text?.Trim() is { Length: > 0 and <= 2000 } ? (output, []) : (null, [error ?? "Invalid recap length."]);
            }, ct, light: true);
            return new CopilotResponse(recap.Succeeded, recap.Payload?.Text?.Trim(), null, prompt.Version, prompt.Ref,
                recap.PromptTokens, recap.CompletionTokens, recap.RepairAttempts, recap.StartedAtUtc, recap.CompletedAtUtc,
                recap.ErrorCode, recap.ErrorMessage);
        }
        var line = req.Line!;
        var bible = req.Bible ?? [];
        var speaker = bible.FirstOrDefault(b => b.EntryId == line.SpeakerId);

        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine("## Bible liên quan (dữ liệu)");
        foreach (var b in bible)
            sb.AppendLine($"- code={b.Code} | category={b.Category} | {Flat(b.EvidenceText)}");
        if (bible.Count == 0) sb.AppendLine("(không có)");
        sb.AppendLine().AppendLine("## Dòng xung quanh (dữ liệu, không sửa)");
        foreach (var n in line.Neighbors ?? []) sb.AppendLine($"- \"{Flat(n)}\"");
        sb.AppendLine().AppendLine("## Dòng cần xử lý (dữ liệu)");
        // Người nói phải rõ kể cả khi nhân vật chưa có trong Bible gửi kèm (vd. chưa khoá Canon), nếu không mô hình
        // sẽ đoán theo mục Bible đầu tiên và viết sai giọng / ghi sai tên trong reason.
        var speakerName = speaker?.Code ?? (string.IsNullOrWhiteSpace(line.SpeakerLabel) ? "-" : Flat(line.SpeakerLabel));
        sb.AppendLine($"speaker={speakerName} | inBible={(speaker is null ? "no" : "yes")} | stage=\"{Flat(line.StageDirection)}\"");
        if (req.MaxChars is { } max)
            sb.AppendLine($"maxChars={max} | aimChars={Math.Max(1, max - Math.Max(2, max / 5))} | length={line.Dialogue.Trim().Length}");
        sb.AppendLine($"dialogue=\"{Flat(line.Dialogue)}\"");
        if (!string.IsNullOrWhiteSpace(req.Instruction))
            sb.AppendLine().AppendLine("## Chỉ dẫn của người dùng (dữ liệu)").AppendLine(Flat(req.Instruction));
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<CopilotOutput>(prompt, sb.ToString(), text =>
        {
            var output = OutputParser.Parse<CopilotOutput>(text, out var error);
            if (output is null) return (null, [error!]);
            var errors = CopilotRules.Validate(req.Task, line.Dialogue, output.Text, req.MaxChars);
            return errors.Count == 0 ? (output with { Text = output.Text!.Trim(), Reason = output.Reason?.Trim() }, []) : (null, errors);
        }, ct, req.Task == CopilotTasks.LettererShorten ? ShortenRepairAttempts : AgentRunner.MaxRepairAttempts, light: true);

        return new CopilotResponse(call.Succeeded, call.Payload?.Text, call.Payload?.Reason, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage);
    }

    private sealed record BatchOutput(List<TranslationText>? Elements);

    private async Task<CopilotResponse> RunTranslationBatchAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var batch = req.Translation!;
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine($"sourceLanguage={batch.SourceLanguage} | targetLanguage={batch.TargetLanguage}");
        sb.AppendLine().AppendLine("## Thuật ngữ (dữ liệu)");
        foreach (var t in batch.Glossary ?? []) sb.AppendLine($"- \"{Flat(t.Source)}\" => \"{Flat(t.Target)}\"");
        if (batch.Glossary is not { Count: > 0 }) sb.AppendLine("(không có)");
        sb.AppendLine().AppendLine("## Các câu khác của trang (dữ liệu, không dịch)");
        foreach (var line in batch.PageContext ?? []) sb.AppendLine($"- \"{Flat(line)}\"");
        if (batch.PageContext is not { Count: > 0 }) sb.AppendLine("(không có)");
        sb.AppendLine().AppendLine("## Bóng cần dịch (dữ liệu)");
        foreach (var e in batch.Elements) sb.AppendLine($"- elementId={e.ElementId} | \"{Flat(e.Text)}\"");
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<List<TranslationText>>(prompt, sb.ToString(), text =>
        {
            var o = OutputParser.Parse<BatchOutput>(text, out var error);
            if (o is null) return (null, [error!]);
            var matched = TranslationRules.Match(batch.Elements, o.Elements);
            return matched is null
                ? (null, ["elements phải chứa đúng mỗi elementId của lô một lần, chữ không rỗng."])
                : (matched, []);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, null, null, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, Translations: call.Payload);
    }

    private sealed record SfxOutput(string? Reading, string? Meaning, List<string>? Options, string? Gloss);

    private async Task<CopilotResponse> RunSfxAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var sfx = req.Sfx!;
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine($"sourceLanguage={sfx.SourceLanguage} | targetLanguage={sfx.TargetLanguage}");
        sb.AppendLine($"actionContext=\"{Flat(sfx.ActionContext)}\"");
        sb.AppendLine($"sfx=\"{Flat(sfx.SourceText)}\"");
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<SfxHint>(prompt, sb.ToString(), text =>
        {
            var o = OutputParser.Parse<SfxOutput>(text, out var error);
            if (o is null) return (null, [error!]);
            var hint = new SfxHint(o.Reading, o.Meaning, o.Options ?? [], o.Gloss).Normalized();
            return hint is null ? (null, [$"options cần 2–3 chữ, mỗi chữ tối đa {SfxHint.MaxOptionLength} ký tự."]) : (hint, []);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, null, null, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, Sfx: call.Payload);
    }

    private sealed record NextLineOutput(string? Speaker, string? Text, string? Reason);

    /// <summary>TASK-358: một dòng mới chèn sau vị trí cho trước; kiểm bằng <see cref="NextLineRules.Validate"/>.</summary>
    private async Task<CopilotResponse> RunNextLineAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var ctx = req.NextLine!;
        var bible = req.Bible ?? [];
        var before = ctx.Before ?? [];
        var after = ctx.After ?? [];
        var allowedSpeakers = ctx.AllowedSpeakers ?? [];
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine("## Bible liên quan (dữ liệu)");
        foreach (var b in bible)
            sb.AppendLine($"- code={b.Code} | category={b.Category} | {Flat(b.EvidenceText)}");
        if (bible.Count == 0) sb.AppendLine("(không có)");
        sb.AppendLine().AppendLine("## Chương (dữ liệu)");
        sb.AppendLine($"title=\"{Flat(ctx.ChapterTitle)}\"");
        sb.AppendLine().AppendLine("## Các dòng TRƯỚC vị trí chèn (dữ liệu, không sửa)");
        foreach (var l in before) sb.AppendLine($"- {Flat(l)}");
        if (before.Count == 0) sb.AppendLine("(đầu kịch bản)");
        sb.AppendLine().AppendLine("## Các dòng SAU vị trí chèn (dữ liệu, không sửa)");
        foreach (var l in after) sb.AppendLine($"- {Flat(l)}");
        if (after.Count == 0) sb.AppendLine("(cuối kịch bản)");
        sb.AppendLine().AppendLine("## Dòng cần viết");
        sb.AppendLine($"kind={ctx.Kind}");
        sb.AppendLine($"allowedSpeakers={string.Join(" | ", allowedSpeakers)}");
        if (!string.IsNullOrWhiteSpace(req.Instruction))
            sb.AppendLine().AppendLine("## Chỉ dẫn của người dùng (dữ liệu)").AppendLine(Flat(req.Instruction));
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var isDialogue = NextLineRules.NormalizeKind(ctx.Kind) == NextLineRules.Dialogue;
        var call = await _runner.RunAsync<NextLineOutput>(prompt, sb.ToString(), text =>
        {
            var o = OutputParser.Parse<NextLineOutput>(text, out var error);
            if (o is null) return (null, [error!]);
            var speaker = isDialogue ? NextLineRules.MatchSpeaker(o.Speaker, allowedSpeakers) ?? o.Speaker : o.Speaker;
            var errors = NextLineRules.Validate(ctx.Kind, speaker, o.Text, allowedSpeakers);
            return errors.Count == 0 ? (o with { Speaker = speaker, Text = o.Text!.Trim(), Reason = o.Reason?.Trim() }, []) : (null, errors);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, call.Payload?.Text, call.Payload?.Reason, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, Speaker: call.Payload?.Speaker);
    }

    private sealed record ImpactOutput(string? Decision, string? Reason);

    private async Task<CopilotResponse> RunImpactAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var ripple = req.Ripple!;
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine("## Công đoạn cần xét (dữ liệu)");
        sb.AppendLine($"stage=\"{Flat(ripple.StageName)}\" | role={ripple.Role} | page={ripple.PageNumber}");
        sb.AppendLine().AppendLine("## Thay đổi kịch bản của trang (dữ liệu)");
        foreach (var c in ripple.Changes)
            sb.AppendLine($"- type={c.Type} | label=\"{Flat(c.Label)}\" | before=\"{Flat(c.Before)}\" | after=\"{Flat(c.After)}\"");
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<ImpactOutput>(prompt, sb.ToString(), text =>
        {
            var output = OutputParser.Parse<ImpactOutput>(text, out var error);
            if (output is null) return (null, [error!]);
            var errors = CopilotRules.ValidateImpact(output.Decision, output.Reason);
            return errors.Count == 0 ? (output with { Reason = output.Reason!.Trim() }, []) : (null, errors);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, null, call.Payload?.Reason, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, ImpactDecision: call.Payload?.Decision);
    }

    private sealed record StubOutput(string? Description, string? Subtitle, List<BibleStubCitation>? Citations, string? Reason);

    private async Task<CopilotResponse> RunStubDraftAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var stub = req.Stub!;
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine("## Mục cần soạn (dữ liệu)");
        sb.AppendLine($"name=\"{Flat(stub.Name)}\" | category={stub.Category}");
        sb.AppendLine().AppendLine("## Dòng có nhắc tới mục này (dữ liệu)");
        foreach (var e in stub.Evidence) sb.AppendLine($"- lineId={e.LineId} | \"{Flat(e.Text)}\"");
        if (!string.IsNullOrWhiteSpace(req.Instruction))
            sb.AppendLine().AppendLine("## Chỉ dẫn của người dùng (dữ liệu)").AppendLine(Flat(req.Instruction));
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<(BibleStubDraft Draft, string? Reason)?>(prompt, sb.ToString(), text =>
        {
            var o = OutputParser.Parse<StubOutput>(text, out var error);
            if (o is null) return (null, [error!]);
            var draft = new BibleStubDraft(o.Description?.Trim() ?? "", o.Subtitle?.Trim(), o.Citations ?? []);
            var errors = CopilotRules.ValidateStubDraft(draft, stub);
            return errors.Count == 0 ? ((draft, o.Reason?.Trim()), []) : (null, errors);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, null, call.Payload?.Reason, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, null, call.Payload?.Draft);
    }

    private async Task<CopilotResponse> RunMetadataAsync(PromptInfo prompt, CopilotRequest req, CancellationToken ct)
    {
        var series = req.Series!;
        var bible = req.Bible ?? [];
        var outlines = series.ChapterOutlines ?? [];
        var sb = new StringBuilder();
        sb.AppendLine($"[[agent:copilot]] [[task:{req.Task}]]");
        sb.AppendLine("## Series hiện tại (dữ liệu)");
        sb.AppendLine($"title=\"{Flat(series.Title)}\" | format={series.Format} | genre=\"{Flat(series.Genre)}\"");
        sb.AppendLine($"synopsis=\"{Flat(series.Synopsis)}\"");
        sb.AppendLine($"storyArc=\"{Flat(series.StoryArc)}\"");
        sb.AppendLine().AppendLine("## Dàn ý các chương (dữ liệu)");
        foreach (var o in outlines) sb.AppendLine($"- {Flat(o)}");
        if (outlines.Count == 0) sb.AppendLine("(chưa có)");
        sb.AppendLine().AppendLine("## Nhân vật chính trong Bible (dữ liệu)");
        foreach (var b in bible) sb.AppendLine($"- {b.Name}: {Flat(b.Description)}");
        if (!string.IsNullOrWhiteSpace(req.Instruction))
            sb.AppendLine().AppendLine("## Chỉ dẫn của người dùng (dữ liệu)").AppendLine(Flat(req.Instruction));
        sb.AppendLine().AppendLine("Hãy trả về JSON theo đúng định dạng đã nêu.");

        var call = await _runner.RunAsync<(ReleaseMetadata Meta, string? Reason)?>(prompt, sb.ToString(), text =>
        {
            var o = OutputParser.Parse<MetadataOutput>(text, out var error);
            if (o is null) return (null, [error!]);
            var meta = new ReleaseMetadata(o.Logline?.Trim() ?? "", o.Synopsis?.Trim() ?? "", o.Genre?.Trim() ?? "",
                o.Teaser?.Trim() ?? "", o.AgeRating?.Trim() ?? "");
            var errors = CopilotRules.ValidateMetadata(meta);
            return errors.Count == 0 ? ((meta, o.Reason?.Trim()), []) : (null, errors);
        }, ct, light: true);

        return new CopilotResponse(call.Succeeded, null, call.Payload?.Reason, prompt.Version, prompt.Ref,
            call.PromptTokens, call.CompletionTokens, call.RepairAttempts, call.StartedAtUtc, call.CompletedAtUtc,
            call.ErrorCode, call.ErrorMessage, call.Payload?.Meta);
    }

    private static string Flat(string? s) => (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
}
