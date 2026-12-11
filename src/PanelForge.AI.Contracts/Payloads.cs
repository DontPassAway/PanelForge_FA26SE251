namespace PanelForge.AI.Contracts;

// ── Supervisor (Gemini điều phối) ────────────────────────────────────────────
/// <summary>
/// Quyết định điều phối của Supervisor: gọi agent nào tiếp theo (hoặc StopForHuman / Finish).
/// AllowedActions do CODE tính (WorkflowRules) — Supervisor chỉ được chọn trong danh sách này.
/// </summary>
public sealed record SupervisorDecision(
    int SchemaVersion,
    Guid RunId,
    int Round,
    string Action,
    string Reason,
    string? Instruction,
    IReadOnlyList<string> AllowedActions,
    bool GuardrailOverridden);

// ── Writer ───────────────────────────────────────────────────────────────────
/// <summary>LineId do ứng dụng cấp (không phải model). Khi Accept, ScriptLine được tạo với đúng Id này.</summary>
/// <summary>Tham chiếu Series Bible trên dòng: mục có sẵn (BibleEntryId) hoặc mục nháp tạo khi Accept (NewName, NewCategory).</summary>
public sealed record ScriptDraftRef(string SurfaceText, Guid? BibleEntryId = null, string? NewName = null, string? NewCategory = null);

/// <param name="Kind">Action, Dialogue, Thought, Narration hoặc Sfx; null ở bản nháp cũ.</param>
/// <param name="SpeakerLabel">Tên người nói như trên trang script, có thể kèm sắc thái: "An (thì thầm)".</param>
public sealed record ScriptDraftLine(
    Guid LineId, int Order, Guid? SpeakerId, string? Dialogue, string? StageDirection,
    string? Kind = null, string? SpeakerLabel = null, IReadOnlyList<ScriptDraftRef>? Refs = null);

public sealed record ScriptDraft(
    int SchemaVersion,
    Guid RunId,
    Guid ChapterId,
    int Round,
    IReadOnlyList<ScriptDraftLine> Lines,
    IReadOnlyList<Guid> BibleRevisionIds,
    string? RevisionNotes);

// ── Continuity ───────────────────────────────────────────────────────────────
public sealed record BibleEvidence(Guid BibleEntryId, Guid BibleRevisionId, string Quote);

public sealed record ContinuityFinding(
    string FindingId,
    string Severity,
    string Category,
    string Description,
    IReadOnlyList<Guid> ScriptLineIds,
    IReadOnlyList<BibleEvidence> Evidence,
    string? SuggestedFix);

public sealed record ContinuityReport(
    int SchemaVersion,
    Guid RunId,
    int Round,
    IReadOnlyList<ContinuityFinding> Findings,
    string Summary)
{
    public bool HasBlockingFindings => Findings.Any(f => f.Severity == AiProtocol.SeverityBlocking);
}

// ── Storyboard ───────────────────────────────────────────────────────────────
public sealed record Bbox(double X, double Y, double W, double H);

/// <summary>Không có trường elements: Storyboard không tạo lettering trong demo.</summary>
public sealed record LayoutPanel(
    int PanelNumber,
    int ReadingOrder,
    Bbox Bbox,
    string CoordinateSpace,
    string Camera,
    string Description,
    IReadOnlyList<Guid> CharacterIds,
    IReadOnlyList<Guid> SourceScriptLineIds);

public sealed record LayoutPage(int PageNumber, IReadOnlyList<LayoutPanel> Panels);

public sealed record StoryboardLayout(
    int SchemaVersion,
    Guid RunId,
    Guid ChapterId,
    string ReadingDirection,
    IReadOnlyList<LayoutPage> Pages,
    string? Notes);

// ── Editor ───────────────────────────────────────────────────────────────────
public sealed record ChecklistItem(string Name, bool Passed, string Detail);

public sealed record ReviewItem(string Target, string Severity, string Comment, IReadOnlyList<Guid> ScriptLineIds);

/// <summary>Checklist do code gom; Verdict chỉ là khuyến nghị — người mới là bên quyết định.</summary>
public sealed record ReviewReport(
    int SchemaVersion,
    Guid RunId,
    string Verdict,
    string Summary,
    IReadOnlyList<ChecklistItem> Checklist,
    IReadOnlyList<ReviewItem> Items,
    string? DraftRejectComment);

// ── Artist ───────────────────────────────────────────────────────────────────
/// <summary>PanelId, PageNumber, PanelNumber, ReferenceIds do CODE điền/kiểm; model chỉ viết Prompt + ConsistencyNotes + chọn khoá tham chiếu.</summary>
public sealed record ArtistPanelPrompt(
    Guid PanelId,
    int PageNumber,
    int PanelNumber,
    string Prompt,
    IReadOnlyList<Guid> ReferenceIds,
    string? ConsistencyNotes);

/// <summary>Chỉ soạn prompt ảnh; không sinh ảnh. LayoutRevisionId = layout đã duyệt làm nền (kiểm stale khi Accept).</summary>
public sealed record ArtistPromptSet(
    int SchemaVersion,
    Guid RunId,
    Guid ChapterId,
    Guid LayoutRevisionId,
    IReadOnlyList<ArtistPanelPrompt> Panels,
    string? StyleSummary);
