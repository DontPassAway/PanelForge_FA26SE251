using System.Text.Json;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

public sealed record AiImageCheckIssue(string Code, string Message, Guid? PanelId = null);

public sealed record AiImageCheckResult(
    IReadOnlyList<AiImageCheckIssue> BlockingErrors, IReadOnlyList<AiImageCheckIssue> Warnings);

/// <summary>
/// Nháp ảnh AI cho panel, trang, vùng vá hoặc Bible. Chỉ khi người bấm "Dùng" mới tạo
/// AssetReference mới có <c>SourceAiImageDraftId</c>. Prompt, template và Bible revision được chốt lúc tạo (truy vết, BR-10);
/// worker nền chỉ gọi provider và lưu ảnh. Bản ghi không xoá: Bỏ / Dùng là trạng thái cuối.
/// </summary>
public class AiImageDraft : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public Guid SeriesId { get; private set; }
    public AiImageDraftKind Kind { get; private set; }
    public string? GeometrySnapshotJson { get; private set; }
    public string? LayoutHash { get; private set; }
    public string? CanvasTransformJson { get; private set; }
    public string? CheckResultJson { get; private set; }
    public AiImageCheckResult? CheckResult => CheckResultJson is null ? null
        : JsonSerializer.Deserialize<AiImageCheckResult>(CheckResultJson, JsonSerializerOptions.Web);
    /// <summary>null = nháp không thuộc diện tự kiểm (vá khung, Model Sheet, ảnh tham khảo, chỉ nền, nháp cũ).</summary>
    public AiImageSelfCheckStatus? SelfCheckStatus { get; private set; }
    /// <summary>Nháp do hệ thống tự vẽ lại từ bản cha bị lệch; bản này không được tự vẽ lại lần nữa.</summary>
    public bool IsAutoFix { get; private set; }
    public Guid? BaseReferenceId { get; private set; }
    public Guid? PatchPanelId { get; private set; }
    public string InputSourceReferenceIdsJson { get; private set; } = "[]";
    public long ReservedTokens { get; private set; }
    public bool ReservationSettled { get; private set; } = true;
    public bool CountsTowardTryLimit { get; private set; }

    public Guid? ChapterId { get; private set; }
    public Guid? PageId { get; private set; }
    public Guid? PanelId { get; private set; }
    /// <summary>Mục Bible mà nháp Model Sheet sinh ảnh cho.</summary>
    public Guid? BibleEntryId { get; private set; }

    /// <summary>Chỉ có ở nháp panel.</summary>
    public (Guid Chapter, Guid Page, Guid Panel)? PanelTarget =>
        ChapterId is { } c && PageId is { } p && PanelId is { } n ? (c, p, n) : null;
    /// <summary>Bước đang làm khi tạo nháp; null = ảnh tham khảo (không gắn bước).</summary>
    public Guid? PipelineStageId { get; private set; }
    public AiImageTool Tool { get; private set; }
    public AiImageDraftPurpose Purpose { get; private set; }
    /// <summary>Chỉ vẽ nền (không nhân vật).</summary>
    public bool BackgroundOnly { get; private set; }
    public AiImageDraftStatus Status { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public string? Instruction { get; private set; }
    public string Prompt { get; private set; } = default!;
    /// <summary>Tên + phiên bản template ghép prompt (vd text-to-image@1).</summary>
    public string PromptTemplate { get; private set; } = default!;
    public string BibleRevisionIdsJson { get; private set; } = "[]";
    public string ReferenceEntryIdsJson { get; private set; } = "[]";
    /// <summary>Version đã duyệt của bước trước mà công cụ biến đổi (Lên nét / Tô phẳng) lấy làm đầu vào.</summary>
    public Guid? InputAssetReferenceId { get; private set; }
    /// <summary>Bản đã duyệt của panel liền trước gửi kèm làm tham chiếu (mục 12 bậc 8); null = không dùng.</summary>
    public Guid? PreviousPanelAssetReferenceId { get; private set; }
    /// <summary>
    /// Dấu vân tay dữ liệu panel lúc sinh (mô tả cảnh, nhân vật + bản Bible), TASK-425.31: khác hiện tại = "ảnh dựa trên nội dung cũ".
    /// null = nháp tạo trước khi có cột này (không so được).
    /// </summary>
    public string? ContentFingerprint { get; private set; }
    /// <summary>TASK-425.34: seed gửi cho model (chỉ model hỗ trợ). "Sinh lại kèm yêu cầu" cùng model giữ seed của nháp gốc.</summary>
    public int? Seed { get; private set; }
    /// <summary>Nháp gốc khi "Sinh lại kèm yêu cầu".</summary>
    public Guid? ParentDraftId { get; private set; }
    public string Provider { get; private set; } = default!;
    public string Model { get; private set; } = default!;
    public Guid? RunId { get; private set; }
    public Guid? AssetId { get; private set; }
    public string? Sha256 { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? ErrorMessage { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public Guid? UsedAssetReferenceId { get; private set; }
    /// <summary>Bản Bible (revision) tạo từ nháp Model Sheet khi Editor bấm "Dùng".</summary>
    public Guid? UsedBibleRevisionId { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    /// <summary>Concurrency token ánh xạ cột hệ thống <c>xmin</c> (BR-11): worker và người bấm cùng lúc → 409.</summary>
    public uint RowVersion { get; private set; }

    private AiImageDraft() { }

    public static AiImageDraft Create(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid pageId, Guid panelId, Guid? pipelineStageId,
        AiImageTool tool, AiImageDraftPurpose purpose, bool backgroundOnly, Guid requestedByUserId, string? instruction,
        string prompt, string promptTemplate, string bibleRevisionIdsJson, string referenceEntryIdsJson,
        Guid? inputAssetReferenceId, Guid? parentDraftId, string provider, string model, Guid? previousPanelAssetReferenceId = null,
        string? contentFingerprint = null, int? seed = null) =>
        CreateCore(workspaceId, seriesId, chapterId, pageId, panelId, pipelineStageId, tool, purpose, backgroundOnly,
            requestedByUserId, instruction, prompt, promptTemplate, bibleRevisionIdsJson, referenceEntryIdsJson,
            inputAssetReferenceId, parentDraftId, provider, model, previousPanelAssetReferenceId, contentFingerprint, seed);

    private static AiImageDraft CreateCore(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid pageId, Guid? panelId, Guid? pipelineStageId,
        AiImageTool tool, AiImageDraftPurpose purpose, bool backgroundOnly, Guid requestedByUserId, string? instruction,
        string prompt, string promptTemplate, string bibleRevisionIdsJson, string referenceEntryIdsJson,
        Guid? inputAssetReferenceId, Guid? parentDraftId, string provider, string model, Guid? previousPanelAssetReferenceId,
        string? contentFingerprint, int? seed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptTemplate);
        if (tool == AiImageTool.None) throw new ArgumentException("Nháp ảnh AI cần một công cụ.", nameof(tool));

        return new AiImageDraft
        {
            Kind = panelId.HasValue ? AiImageDraftKind.Panel : AiImageDraftKind.Page,
            WorkspaceId = workspaceId,
            SeriesId = seriesId,
            ChapterId = chapterId,
            PageId = pageId,
            PanelId = panelId,
            PipelineStageId = pipelineStageId,
            Tool = tool,
            Purpose = purpose,
            BackgroundOnly = backgroundOnly,
            Status = AiImageDraftStatus.Queued,
            RequestedByUserId = requestedByUserId,
            Instruction = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim(),
            Prompt = prompt,
            PromptTemplate = promptTemplate,
            BibleRevisionIdsJson = bibleRevisionIdsJson,
            ReferenceEntryIdsJson = referenceEntryIdsJson,
            InputAssetReferenceId = inputAssetReferenceId,
            PreviousPanelAssetReferenceId = previousPanelAssetReferenceId,
            ContentFingerprint = contentFingerprint,
            Seed = seed,
            ParentDraftId = parentDraftId,
            Provider = provider,
            Model = model
        };
    }

    public static AiImageDraft CreateForPage(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid pageId, Guid pipelineStageId, AiImageTool tool,
        Guid requestedByUserId, string? instruction, string prompt, string promptTemplate, string bibleRevisionIdsJson,
        string referenceEntryIdsJson, Guid? inputAssetReferenceId, Guid? parentDraftId, string provider, string model,
        string geometrySnapshotJson, string layoutHash, IReadOnlyList<Guid>? inputSourceReferenceIds = null,
        string? contentFingerprint = null, int? seed = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(chapterId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(pageId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(pipelineStageId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(geometrySnapshotJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutHash);
        var draft = CreateCore(workspaceId, seriesId, chapterId, pageId, null, pipelineStageId, tool,
            AiImageDraftPurpose.Draft, false, requestedByUserId, instruction, prompt, promptTemplate, bibleRevisionIdsJson,
            referenceEntryIdsJson, inputAssetReferenceId, parentDraftId, provider, model, null, contentFingerprint, seed);
        draft.GeometrySnapshotJson = geometrySnapshotJson;
        draft.LayoutHash = layoutHash;
        draft.InputSourceReferenceIdsJson = JsonSerializer.Serialize(inputSourceReferenceIds ?? []);
        draft.CountsTowardTryLimit = true;
        return draft;
    }

    public static AiImageDraft CreateForPatch(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid pageId, Guid pipelineStageId, Guid baseReferenceId,
        Guid patchPanelId, AiImageTool tool, Guid requestedByUserId, string? instruction, string prompt,
        string promptTemplate, string bibleRevisionIdsJson, string referenceEntryIdsJson, Guid? inputAssetReferenceId,
        Guid? parentDraftId, string provider, string model, string geometrySnapshotJson, string layoutHash,
        IReadOnlyList<Guid>? inputSourceReferenceIds = null, string? contentFingerprint = null, int? seed = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(baseReferenceId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(patchPanelId, Guid.Empty);
        var draft = CreateForPage(workspaceId, seriesId, chapterId, pageId, pipelineStageId, tool, requestedByUserId,
            instruction, prompt, promptTemplate, bibleRevisionIdsJson, referenceEntryIdsJson, inputAssetReferenceId,
            parentDraftId, provider, model, geometrySnapshotJson, layoutHash, inputSourceReferenceIds, contentFingerprint, seed);
        draft.Kind = AiImageDraftKind.Patch;
        draft.BaseReferenceId = baseReferenceId;
        draft.PatchPanelId = patchPanelId;
        return draft;
    }

    /// <summary>
    /// Nháp Model Sheet cho mục Bible (Plan 19 AIIMG-02, Q45): chỉ Editor sinh; không gắn Chapter / Page / Panel / bước nên không có
    /// AiWorkflowRun (run bắt buộc gắn Chapter). Truy vết nằm ở chính nháp (prompt, template, model, SHA) và bản Bible tạo khi Dùng.
    /// </summary>
    public static AiImageDraft CreateForBibleEntry(
        Guid workspaceId, Guid seriesId, Guid bibleEntryId, Guid requestedByUserId, string? instruction,
        string prompt, string promptTemplate, string bibleRevisionIdsJson, string referenceEntryIdsJson, Guid? parentDraftId,
        string provider, string model, int? seed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptTemplate);
        return new AiImageDraft
        {
            WorkspaceId = workspaceId,
            SeriesId = seriesId,
            BibleEntryId = bibleEntryId,
            Kind = AiImageDraftKind.Bible,
            Tool = AiImageTool.TextToImage,
            Purpose = AiImageDraftPurpose.Draft,
            Status = AiImageDraftStatus.Queued,
            RequestedByUserId = requestedByUserId,
            Instruction = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim(),
            Prompt = prompt,
            PromptTemplate = promptTemplate,
            BibleRevisionIdsJson = bibleRevisionIdsJson,
            ReferenceEntryIdsJson = referenceEntryIdsJson,
            ParentDraftId = parentDraftId,
            Seed = seed,
            Provider = provider,
            Model = model
        };
    }

    public bool IsFinished => Status is AiImageDraftStatus.Ready or AiImageDraftStatus.Failed
        or AiImageDraftStatus.Used or AiImageDraftStatus.Discarded;

    /// <param name="runId">null với nháp Model Sheet Bible (không có run).</param>
    public void Start(Guid? runId)
    {
        if (Status != AiImageDraftStatus.Queued) throw new InvalidOperationException($"Nháp đang ở {Status}, không chạy được.");
        Status = AiImageDraftStatus.Running;
        RunId = runId;
        StartedAt = DateTime.UtcNow;
    }

    public void HoldReservation(long tokens)
    {
        if (Status is not (AiImageDraftStatus.Queued or AiImageDraftStatus.Running))
            throw new InvalidOperationException($"Nháp đang ở {Status}, không giữ chỗ token được.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokens);
        if (ReservedTokens != 0) throw new InvalidOperationException("Nháp đã giữ chỗ token.");
        ReservedTokens = tokens;
        ReservationSettled = false;
    }

    public long TakeReservation()
    {
        if (ReservationSettled) return 0;
        ReservationSettled = true;
        return ReservedTokens;
    }

    public void ExcludeFromTryLimit() => CountsTowardTryLimit = false;

    public void CountReturnedImage() => CountsTowardTryLimit = true;

    public void MarkReady(Guid assetId, string sha256, string provider, string model,
        AiImageCheckResult? checkResult = null, string? canvasTransformJson = null)
    {
        if (Status != AiImageDraftStatus.Running) throw new InvalidOperationException($"Nháp đang ở {Status}.");
        CheckResultJson = checkResult is null ? null : JsonSerializer.Serialize(checkResult, JsonSerializerOptions.Web);
        CanvasTransformJson = canvasTransformJson;
        Status = AiImageDraftStatus.Ready;
        AssetId = assetId;
        Sha256 = sha256;
        Provider = provider;
        Model = model;
        CompletedAt = DateTime.UtcNow;
        if (Kind is AiImageDraftKind.Page or AiImageDraftKind.Panel && Purpose == AiImageDraftPurpose.Draft && !BackgroundOnly
            && ReferenceEntryIdsJson != "[]" && checkResult is not { BlockingErrors.Count: > 0 })
            SelfCheckStatus = AiImageSelfCheckStatus.Pending;
    }

    public void MarkAutoFix() => IsAutoFix = true;

    public void BeginSelfCheck()
    {
        if (Status != AiImageDraftStatus.Ready || SelfCheckStatus != AiImageSelfCheckStatus.Pending)
            throw new InvalidOperationException("Nháp không chờ tự kiểm.");
        SelfCheckStatus = AiImageSelfCheckStatus.Checking;
    }

    /// <summary>Chỉ thêm cảnh báo, không chặn "Dùng": người duyệt vẫn quyết định.</summary>
    public void CompleteSelfCheck(AiImageSelfCheckStatus status, IReadOnlyList<AiImageCheckIssue> warnings)
    {
        if (SelfCheckStatus != AiImageSelfCheckStatus.Checking) throw new InvalidOperationException("Nháp không đang tự kiểm.");
        SelfCheckStatus = status;
        if (warnings.Count == 0) return;
        var current = CheckResult ?? new([], []);
        CheckResultJson = JsonSerializer.Serialize(current with { Warnings = [.. current.Warnings, .. warnings] }, JsonSerializerOptions.Web);
    }

    // Người dùng quyết định trước khi tới lượt kiểm: không kiểm nữa
    private void SkipPendingSelfCheck()
    {
        if (SelfCheckStatus == AiImageSelfCheckStatus.Pending) SelfCheckStatus = AiImageSelfCheckStatus.Skipped;
    }

    public void MarkFailed(string errorCode, string? message)
    {
        if (Status is not (AiImageDraftStatus.Queued or AiImageDraftStatus.Running))
            throw new InvalidOperationException($"Nháp đang ở {Status}.");
        Status = AiImageDraftStatus.Failed;
        ErrorCode = errorCode;
        ErrorMessage = message;
        CompletedAt = DateTime.UtcNow;
    }

    public void MarkUsedForBible(Guid bibleRevisionId, Guid userId)
    {
        if (BibleEntryId is null) throw new InvalidOperationException("Nháp panel không áp vào Bible được.");
        if (Status != AiImageDraftStatus.Ready) throw new InvalidOperationException($"Nháp đang ở {Status}, không dùng được.");
        Status = AiImageDraftStatus.Used;
        UsedBibleRevisionId = bibleRevisionId;
        DecidedByUserId = userId;
        DecidedAt = DateTime.UtcNow;
    }

    public void MarkUsed(Guid assetReferenceId, Guid userId)
    {
        if (Status != AiImageDraftStatus.Ready) throw new InvalidOperationException($"Nháp đang ở {Status}, không dùng được.");
        if (CheckResult is { BlockingErrors.Count: > 0 }) throw new InvalidOperationException("Nháp có lỗi chặn.");
        SkipPendingSelfCheck();
        Status = AiImageDraftStatus.Used;
        UsedAssetReferenceId = assetReferenceId;
        DecidedByUserId = userId;
        DecidedAt = DateTime.UtcNow;
    }

    /// <summary>Nháp chờ duyệt bị bỏ quên quá hạn: hệ thống tự bỏ (TASK-425.30). DecidedByUserId để null = không phải người bỏ.</summary>
    public void Expire()
    {
        if (Status != AiImageDraftStatus.Ready) throw new InvalidOperationException($"Nháp đang ở {Status}, không tự bỏ được.");
        Status = AiImageDraftStatus.Discarded;
        DecidedAt = DateTime.UtcNow;
    }

    /// <summary>Bỏ nháp chờ duyệt, hoặc huỷ job còn trong hàng đợi.</summary>
    public void Discard(Guid userId)
    {
        if (Status is not (AiImageDraftStatus.Ready or AiImageDraftStatus.Queued or AiImageDraftStatus.Failed))
            throw new InvalidOperationException($"Nháp đang ở {Status}, không bỏ được.");
        if (Status == AiImageDraftStatus.Queued) ExcludeFromTryLimit();
        SkipPendingSelfCheck();
        Status = AiImageDraftStatus.Discarded;
        DecidedByUserId = userId;
        DecidedAt = DateTime.UtcNow;
    }
}
