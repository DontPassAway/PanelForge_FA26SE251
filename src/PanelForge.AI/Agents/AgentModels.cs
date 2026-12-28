using System.Text;
using System.Text.RegularExpressions;
using PanelForge.AI.Contracts;

namespace PanelForge.AI.Agents;

// ── Output THÔ của model (dùng khoá L1/B1 và code, không dùng GUID) ───────────────
// Code của service đổi sang contract có GUID do ứng dụng cấp; model không bao giờ tự bịa ID.
public sealed record WriterOutput(List<WriterLine>? Lines, string? RevisionNotes);
public sealed record WriterRef(string? Code, string? NewName, string? Category, string? Text);
public sealed record WriterLine(
    string? Speaker, string? Dialogue, string? StageDirection,
    string? Kind = null, string? Text = null, string? NewSpeaker = null, string? Parenthetical = null, List<WriterRef>? Refs = null);

public sealed record ContinuityOutput(List<ContinuityOutFinding>? Findings, string? Summary);
public sealed record ContinuityOutFinding(
    string? Severity, string? Category, string? Description, List<string>? LineKeys,
    List<ContinuityOutEvidence>? Evidence, string? SuggestedFix);
public sealed record ContinuityOutEvidence(string? BibleKey, string? Quote);

public sealed record StoryboardOutput(List<StoryboardOutPage>? Pages, string? Notes);
public sealed record StoryboardOutPage(List<StoryboardOutPanel>? Panels);
public sealed record StoryboardOutPanel(Bbox? Bbox, string? Camera, string? Description, List<string>? Characters, List<string>? LineKeys);

public sealed record EditorOutput(string? Verdict, string? Summary, List<EditorOutItem>? Items, string? DraftRejectComment);
public sealed record EditorOutItem(string? Target, string? Severity, string? Comment, List<string>? LineKeys);

public sealed record ArtistOutput(List<ArtistOutPanel>? Panels, string? StyleSummary);
public sealed record ArtistOutPanel(string? PanelKey, string? Prompt, List<string>? ReferenceKeys, string? ConsistencyNotes);

public sealed record LettererOutput(List<LettererOutItem>? Suggestions, string? Summary);
public sealed record LettererOutItem(string? LineKey, string? SuggestedText, string? Reason);

public sealed record ProducerOutput(
    string? Headline, string? Summary, List<ProducerOutRisk>? Risks, List<ProducerOutRec>? Recommendations);
public sealed record ProducerOutRisk(string? Severity, string? Description, List<string>? SourceFactKeys);
public sealed record ProducerOutRec(string? Action, string? Rationale, List<string>? SourceFactKeys, string? SuggestedOwnerRole);

/// <summary>Khoá ngắn dùng trong prompt ↔ ID thật. Bible: B1..Bn theo thứ tự context; script: L{order}.</summary>
public sealed class KeyMaps
{
    public IReadOnlyDictionary<string, BibleEntryContext> Bible { get; }
    public IReadOnlyDictionary<string, BibleEntryContext> CharactersByCode { get; }

    public KeyMaps(AgentContext ctx)
    {
        Bible = ctx.Bible.Select((b, i) => (Key: $"B{i + 1}", Entry: b)).ToDictionary(x => x.Key, x => x.Entry);
        CharactersByCode = ctx.Bible
            .Where(b => b.Category == "Character")
            .DistinctBy(b => b.Code.ToUpperInvariant())
            .ToDictionary(b => b.Code.ToUpperInvariant(), b => b);
    }

    /// <summary>
    /// Tìm mục Bible theo khoá ngắn (B3) hoặc mã thật (PRP-DAY-DO): model hay chép mã thật vì cả hai cùng nằm trên một dòng prompt.
    /// Mã trùng ở nhiều mục là mơ hồ nên không nhận.
    /// </summary>
    public BibleEntryContext? FindBible(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var k = key.Trim();
        if (Bible.TryGetValue(k.ToUpperInvariant(), out var byKey)) return byKey;
        var byCode = Bible.Values.Where(b => string.Equals(b.Code, k, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return byCode.Count == 1 ? byCode[0] : null;
    }

    public static Dictionary<string, Guid> LineKeys(ScriptDraft draft) =>
        draft.Lines.ToDictionary(l => $"L{l.Order}", l => l.LineId);

    public string? CodeOf(Guid? speakerId) =>
        speakerId is null ? null : CharactersByCode.Values.FirstOrDefault(c => c.EntryId == speakerId)?.Code;
}

/// <summary>Dựng các khối văn bản đưa vào prompt (định dạng cố định: Mock fixture cũng đọc lại định dạng này).</summary>
public static class PromptText
{
    public static string BibleBlock(AgentContext ctx, KeyMaps keys)
    {
        var sb = new StringBuilder();
        foreach (var (key, b) in keys.Bible)
        {
            // Một dòng mỗi mục: bớt nhãn/xuống dòng lặp lại cho mọi agent dùng Bible
            sb.Append($"[{key}] code={b.Code} | category={b.Category} | name={b.Name} | description: {Flat(b.Description)}");
            if (!string.IsNullOrWhiteSpace(b.Details)) sb.Append($" | details: {Flat(b.Details)}");
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Bỏ nhãn của <see cref="BibleBlock"/> mà model chép lẫn vào trích dẫn ("Tên | category=.. | description: nội dung"),
    /// và nhãn của bản rút gọn trong ContextMemoryCache ("[B1] Tên (@mã): nội dung | Ràng buộc: chi tiết").
    /// Phần còn lại vẫn phải qua kiểm tra nguyên văn trong ContentRules.
    /// </summary>
    public static string StripBibleLabels(string? quote)
    {
        var text = Regex.Replace(quote ?? "", @"^(?:[^|]*\|)*?\s*description:\s*|^[^|]*?\(@[^)|]*\):\s*|^\s*\|?\s*(?:details|Ràng buộc):\s*", "");
        return Regex.Replace(text, @"\s*\|\s*(?:details|Ràng buộc):\s*", " ").Trim();
    }

    public static string ScriptBlock(ScriptDraft draft, KeyMaps keys)
    {
        var sb = new StringBuilder();
        foreach (var l in draft.Lines.OrderBy(l => l.Order))
            sb.AppendLine($"[L{l.Order}] speaker={keys.CodeOf(l.SpeakerId) ?? "-"} | dialogue=\"{Flat(l.Dialogue)}\" | stage=\"{Flat(l.StageDirection)}\""
                + (l.Kind is null ? "" : $" | kind={l.Kind} | label=\"{Flat(l.SpeakerLabel)}\""));
        return sb.ToString().TrimEnd();
    }

    /// <summary>Script có sẵn của chương coi như bản nháp lượt 0 — đầu vào của Continuity/Storyboard/Editor khi workflow không có Writer.</summary>
    public static ScriptDraft BaselineDraft(AgentContext ctx) =>
        new(AiProtocol.SchemaVersion, ctx.RunId, ctx.ChapterId, 0,
            ctx.BaselineScript.OrderBy(l => l.Order)
                .Select(l => new ScriptDraftLine(l.LineId, l.Order, l.SpeakerId, l.Dialogue, l.StageDirection)).ToList(),
            ctx.Bible.Select(b => b.RevisionId).ToList(), null);

    public static string BaselineBlock(AgentContext ctx, KeyMaps keys)
    {
        if (ctx.BaselineScript.Count == 0) return "(Chương chưa có script)";
        var sb = new StringBuilder();
        foreach (var l in ctx.BaselineScript.OrderBy(l => l.Order))
            sb.AppendLine($"[L{l.Order}] speaker={keys.CodeOf(l.SpeakerId) ?? "-"} | dialogue=\"{Flat(l.Dialogue)}\" | stage=\"{Flat(l.StageDirection)}\"");
        return sb.ToString().TrimEnd();
    }

    private static string Flat(string? s) => (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
}