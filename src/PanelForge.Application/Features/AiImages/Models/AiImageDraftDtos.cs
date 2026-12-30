using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Models;

/// <summary>
/// Nháp ảnh AI (job). <see cref="QueuePosition"/> chỉ có khi đang Queued (1 = chạy kế tiếp). Ảnh xem qua route /image:
/// ảnh tham khảo chỉ trả bản xem nhỏ, nháp để nộp trả PNG/JPEG/WebP gốc.
/// </summary>
public sealed record AiImageDraftDto(
    Guid Id,
    Guid SeriesId,
    Guid? ChapterId,               // null = nháp Model Sheet Bible (xem BibleEntryId)
    Guid? PageId,
    Guid? PanelId,
    Guid? PipelineStageId,
    AiImageTool Tool,
    AiImageDraftPurpose Purpose,
    bool BackgroundOnly,
    AiImageDraftStatus Status,
    Guid RequestedByUserId,
    string? Instruction,
    string Prompt,
    string PromptTemplate,
    string BibleRevisionIdsJson,
    string ReferenceEntryIdsJson,
    Guid? InputAssetReferenceId,
    Guid? ParentDraftId,
    string Provider,
    string Model,
    string? Sha256,
    string? ErrorCode,
    string? ErrorMessage,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    Guid? UsedAssetReferenceId,
    Guid? DecidedByUserId,
    DateTime? DecidedAt,
    int? QueuePosition,
    Guid? PreviousPanelAssetReferenceId = null,
    string EditablePrompt = "",      // phần prompt người dùng xem/sửa được
    string LockedConstraints = "",   // ràng buộc khoá, server luôn ghép ở cuối, không sửa được
    // TASK-425.31 "Dựa trên: Pencil v3 (hiện hành / đã cũ)": tên bước + số version của InputAssetReferenceId
    string? InputStageName = null,
    int? InputVersionNumber = null,
    bool? InputIsCurrent = null,  // false = "dựa trên bản cũ" (bước trước bị mở lại / duyệt lại), không Dùng được; null = không áp dụng
    bool? ContentChanged = null,  // true = "ảnh dựa trên nội dung cũ" (mô tả / nhân vật panel đã đổi); Dùng cần acceptOutdatedContent
    // TASK-425.34: seed chọn lúc tạo theo model dự kiến (null = model đó không nhận seed; nếu chạy sang model dự phòng không nhận seed thì
    // seed không được gửi). Cùng Seed + Model với nháp gốc = "Sinh lại" đã giữ seed
    int? Seed = null,
    // Plan 19 AIIMG-02: nháp Model Sheet cho mục Bible và bản Bible tạo ra khi Dùng
    Guid? BibleEntryId = null,
    Guid? UsedBibleRevisionId = null,
    AiImageDraftKind Kind = AiImageDraftKind.Panel,
    AiImageCheckResult? CheckResult = null,
    int? TriesUsed = null,
    int? TriesLimit = null,
    long? EstimatedTokens = null,
    bool CountsTowardTryLimit = false,
    Guid? BaseReferenceId = null,
    Guid? PatchPanelId = null,
    Guid? ChangeRequestId = null,
    // TASK-453: tự kiểm bằng Vision; lệch thì checkResult.warnings có mã VISION_MISMATCH. IsAutoFix = hệ thống tự vẽ lại từ parentDraftId
    AiImageSelfCheckStatus? SelfCheckStatus = null,
    bool IsAutoFix = false)
{
    public static AiImageDraftDto From(AiImageDraft d, int? queuePosition = null,
        AiImageDraftFreshness? freshness = null) => new(
        d.Id, d.SeriesId, d.ChapterId, d.PageId, d.PanelId, d.PipelineStageId, d.Tool, d.Purpose, d.BackgroundOnly, d.Status,
        d.RequestedByUserId, d.Instruction, d.Prompt, d.PromptTemplate, d.BibleRevisionIdsJson, d.ReferenceEntryIdsJson,
        d.InputAssetReferenceId, d.ParentDraftId, d.Provider, d.Model, d.Sha256, d.ErrorCode, d.ErrorMessage, d.CreatedAt,
        d.StartedAt, d.CompletedAt, d.UsedAssetReferenceId, d.DecidedByUserId, d.DecidedAt,
        d.Status == AiImageDraftStatus.Queued ? queuePosition : null, d.PreviousPanelAssetReferenceId,
        Split(d.Prompt).Editable, Split(d.Prompt).Locked,
        freshness?.InputStageName, freshness?.InputVersionNumber, freshness?.InputIsCurrent, freshness?.ContentChanged, d.Seed,
        d.BibleEntryId, d.UsedBibleRevisionId, d.Kind, d.CheckResult, CountsTowardTryLimit: d.CountsTowardTryLimit,
        BaseReferenceId: d.BaseReferenceId, PatchPanelId: d.PatchPanelId,
        ChangeRequestId: d.Kind == AiImageDraftKind.Patch
            ? PanelForge.Application.Features.AiImages.Common.PageDraftSnapshot.ReadChangeRequestId(d.GeometrySnapshotJson)
            : null,
        SelfCheckStatus: d.SelfCheckStatus, IsAutoFix: d.IsAutoFix);

    private static (string Editable, string Locked) Split(string prompt)
    {
        var i = prompt.IndexOf(PanelForge.Application.Features.AiImages.Common.AiImageDraftRules.LockedHeader, StringComparison.Ordinal);
        return i < 0 ? (prompt, "") : (prompt[..i].Trim(), prompt[i..].Trim());
    }
}

/// <summary>Body tạo nháp. Purpose Draft = nháp để nộp ở bước đang làm; Reference = ảnh tham khảo (chỉ xem).</summary>
/// <param name="EditedPrompt">Phần prompt đã sửa (lấy từ editablePrompt của /preview); null = server tự ghép. Ràng buộc khoá luôn được ghép thêm.</param>
/// <param name="UsePreviousPanel">Gửi kèm bản đã duyệt của panel liền trước làm tham chiếu; chỉ khi cùng trang và gắn cùng địa điểm trong Bible.</param>
public sealed record CreateAiImageDraftRequest(
    AiImageDraftPurpose Purpose = AiImageDraftPurpose.Draft, bool BackgroundOnly = false, string? Instruction = null,
    string? EditedPrompt = null, bool UsePreviousPanel = false, bool DiscardOldest = false,
    // Chỉ với purpose Reference: ảnh màu hoàn chỉnh để xem; mặc định ảnh theo chất liệu của bước đang làm
    bool Finished = false);

/// <summary>"Tải cả trang" (TASK-425.35): các nháp đã chọn trên một trang, mỗi panel một nháp, tối đa 30.</summary>
public sealed record DownloadAiImageDraftPageRequest(IReadOnlyList<Guid> DraftIds);

/// <summary>Sinh nhiều khung một lượt (TASK-425.15): mỗi panel một job, kiểm quyền riêng từng panel.</summary>
public sealed record CreateAiImageDraftBatchRequest(
    IReadOnlyList<Guid> PanelIds, AiImageDraftPurpose Purpose = AiImageDraftPurpose.Draft, bool BackgroundOnly = false,
    string? Instruction = null, bool UsePreviousPanel = false, bool DiscardOldest = false)
{
    public const int MaxPanels = 6;
}

/// <summary>Kết quả từng panel của lượt sinh nhiều khung: Draft khi xếp hàng được, ngược lại ErrorCode + Error.</summary>
public sealed record AiImageDraftBatchItemDto(Guid PanelId, AiImageDraftDto? Draft, string? ErrorCode, string? Error);

/// <summary>Body "Sinh lại kèm yêu cầu".</summary>
/// <summary>"Dựa trên: Pencil v3 (hiện hành / đã cũ)" và cờ nội dung cũ của một nháp, tính lúc đọc (TASK-425.31).</summary>
public sealed record AiImageDraftFreshness(string? InputStageName, int? InputVersionNumber, bool? InputIsCurrent, bool? ContentChanged);

/// <summary>AcceptOutdatedContent: người duyệt đồng ý dùng nháp "dựa trên nội dung cũ" (TASK-425.31).</summary>
public sealed record UseAiImageDraftRequest(bool AcceptOutdatedContent = false);

/// <summary>DiscardOldest: đồng ý bỏ bản chờ duyệt cũ nhất khi panel đã đủ 3 nháp (TASK-425.30).</summary>
/// <summary>
/// Body "Sinh lại". <c>EditedPrompt</c>: phần prompt sửa tay (như tạo nháp). <c>UseParentAsReference</c>: gửi ảnh nháp gốc làm tham chiếu
/// (Plan 19 §6.8, chỉ nháp panel đã có ảnh; nhà cung cấp không nhận ảnh đầu vào thì bỏ qua). Hai trường không áp cho nháp Model Sheet.
/// </summary>
public sealed record RegenerateAiImageDraftRequest(string? Instruction = null, bool DiscardOldest = false, string? EditedPrompt = null,
    bool UseParentAsReference = false);

/// <summary>Body tạo nháp Model Sheet cho mục Bible (Plan 19 AIIMG-02). Instruction = mô tả thêm của Artist (góc nhìn, trang phục...).</summary>
public sealed record CreateBibleAiImageDraftRequest(string? Instruction = null, Guid? ParentDraftId = null, Guid? TargetRevisionId = null);

/// <summary>Body "Dùng" nháp Model Sheet: nộp ảnh làm Concept cho bản Bible hiện hành (Editor khác khoá Canon, BR-06).</summary>
public sealed record UseBibleAiImageDraftRequest(int? ExpectedVersionNumber = null, string? Note = null, Guid? TargetRevisionId = null);

public sealed record CreateAiPageDraftRequest(Guid StageId, string? Instruction = null);
public sealed record CreateAiPatchDraftRequest(Guid ChangeRequestId, Guid PanelId);
public sealed record AiPageBlock(string Code, string Message, IReadOnlyList<Guid>? PanelIds = null,
    Guid? EntryId = null, Guid? RevisionId = null, string? EntryName = null, string? VariantName = null,
    IReadOnlyList<string>? Terms = null);
/// <summary>
/// EstimatedTokens chỉ tính bước vẽ. SelfCheckTokens: phần AI so ảnh với Bible sau khi vẽ (0 nếu không kiểm).
/// MayAutoRedraw: ảnh lệch thiết kế thì AI tự vẽ lại 1 lần, tốn thêm lượt và token (TASK-525).
/// </summary>
public sealed record AiPageEstimateDto(long EstimatedTokens, long ReservedTokens, long? RemainingTokens,
    int TriesUsed, int TriesLimit, IReadOnlyList<AiPageBlock> Reasons, long SelfCheckTokens = 0, bool MayAutoRedraw = false)
{
    public bool CanGenerate => Reasons.Count == 0;
    public IEnumerable<AiPageBlock> MissingVariants => Reasons.Where(r => r.Code == PanelForge.Application.Common.ResultErrorCodes.AiSheetMissing);
    public IEnumerable<Guid> InvalidPanelIds => Reasons.SelectMany(r => r.PanelIds ?? []).Distinct();
}
