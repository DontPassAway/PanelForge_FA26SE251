using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Models;

public sealed record ChapterEditionDto(
    Guid Id,
    Guid ChapterId,
    string LanguageCode,
    EditionStatus Status,
    bool IsPaid,
    decimal PriceVnd,
    int FreePreviewPages,
    Guid? CurrentSnapshotId,
    Guid? TranslatorUserId,
    string? TranslatorName,
    DateTime? ApprovedAt,
    Guid? ApprovedById,
    string? ApprovedByName,
    DateTime? PublishedAt,
    long Version,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    // D4: Publisher đã chốt Free/Trả phí (Producer chỉ xem cấu hình)
    bool IsMonetizationConfigured = false,
    // BR-34: ấn bản dịch rẽ nhánh — false = Producer chưa mở (FE hiện "Chưa mở")
    bool IsOpened = false,
    DateTime? OpenedAt = null,
    Guid? AssigneeUserId = null,
    string? AssigneeName = null,
    Guid? BaseSnapshotId = null,
    bool IsSourceOutdated = false,
    string? LastReviewComment = null,
    // GAP-07: ấn bản là ngôn ngữ gốc của Series (phát hành cùng chương), FE khỏi gọi thêm /api/series/{id}
    bool IsOriginal = false,
    // GAP-01: đã hẹn giờ nhưng chưa lên Catalog (Status = Published, PublishedAt = null tới giờ hẹn)
    DateTime? ScheduledPublishAt = null,
    // GAP-03: tên chương ở ngôn ngữ ấn bản (null = dùng tên gốc)
    string? LocalizedTitle = null,
    bool? IsPricingConfigured = null,
    // Hạn nộp bản dịch Producer đặt khi giao (UTC)
    DateTime? DueDate = null,
    // IMP-6.1/6.2: bàn giao theo ấn bản và lần Publisher trả lại gần nhất
    bool IsHandedOver = false,
    DateTime? HandedOverAt = null,
    DateTime? SentBackAt = null,
    string? SendBackReason = null
);

/// <summary>GAP-01: body hẹn giờ ấn bản dịch. <see cref="PublishAt"/> phải ở tương lai (UTC).</summary>
public sealed record ScheduleEditionRequest(DateTime PublishAt);

/// <summary>Body tùy chọn của phát hành ấn bản: null/bỏ trống = phát hành ngay; thời điểm tương lai = hẹn giờ.</summary>
public sealed record PublishEditionRequest(DateTime? PublishAt);

/// <summary>Producer mở ấn bản dịch và giao cho một Letterer, Writer hoặc Artist của Series.</summary>
public sealed record OpenEditionRequest(Guid AssigneeUserId, DateTime? DueDate = null);

/// <summary>TASK-56.2: mở nhiều ấn bản dịch của một chương trong một lần, mỗi ngôn ngữ có người dịch và hạn riêng.</summary>
public sealed record OpenEditionsRequest(IReadOnlyList<PanelForge.Application.Features.Chapters.Commands.Editions.OpenEditionItem> Editions);

/// <summary>Producer đổi người làm ấn bản dịch (khi đang Draft). DueDate null = giữ hạn cũ.</summary>
public sealed record AssignEditionRequest(Guid AssigneeUserId, DateTime? DueDate = null);

/// <summary>Producer chia trang cho người dịch; AssigneeUserId null = trả trang về người phụ trách chính.</summary>
public sealed record AssignEditionPagesRequest(IReadOnlyList<Guid> PageIds, Guid? AssigneeUserId);

/// <summary>UHC-P6: giao lại bản dịch của người đã rời; <c>PageIds</c> null = cả ấn bản kèm các trang chưa duyệt của người đó.</summary>
public sealed record ReassignDepartedTranslatorRequest(Guid AssigneeUserId, IReadOnlyList<Guid>? PageIds = null);

/// <summary>Bóng chữ trên lớp bản dịch. <see cref="SourceElementId"/> null = bóng thêm mới ở bản dịch.</summary>
public sealed record TranslationElementDto(
    Guid ElementId, Guid? SourceElementId, string ElementType,
    double X, double Y, double Width, double Height, double Rotation, int ZIndex,
    string? Text, TextStyle? Style, Guid? ScriptLineId, string? SourceText,
    bool IsSourceChanged, string? OverflowAckReason, int Version,
    TranslationDisposition Disposition = TranslationDisposition.Pending,
    string? DispositionReason = null,
    TranslationProvider? ProviderUsed = null, bool? IsFallbackUsed = null, bool? IsHumanEdited = null,
    string? Gloss = null, double? GlossX = null, double? GlossY = null);

/// <summary>Bóng chữ của bản gốc (chỉ đọc) để làm bảng dịch.</summary>
public sealed record TranslationSourceElementDto(
    Guid ElementId, string ElementType, double X, double Y, double Width, double Height, double Rotation, int ZIndex,
    string? Text, TextStyle? Style, Guid? ScriptLineId, Guid? SpeakerId);

public sealed record TranslationWorkspacePageDto(
    Guid PageId, int PageNumber, int WidthPx, int HeightPx,
    IReadOnlyList<TranslationSourceElementDto> SourceElements,
    IReadOnlyList<TranslationElementDto> Elements,
    IReadOnlyList<PanelForge.Application.Features.CanvasElements.Common.ElementWarningDto> Warnings,
    IReadOnlyList<Guid> UntranslatedSourceElementIds,
    bool CanEdit = false,
    string? EditLockReason = null,
    IReadOnlyList<EditionBalloonChangeRequestDto>? BalloonRequests = null);

/// <summary>Dữ liệu cho màn dịch tối giản / màn thẩm định: ấn bản + từng trang (bóng gốc, lớp bản dịch, cảnh báo).</summary>
public sealed record TranslationWorkspaceDto(
    ChapterEditionDto Edition, string OriginalLanguage, bool CanEdit,
    IReadOnlyList<TranslationWorkspacePageDto> Pages);

/// <summary>
/// Body thêm/sửa bóng trên lớp bản dịch (gửi đủ trạng thái). ExpectedVersion: BR-11 khi sửa bóng có sẵn.
/// Gloss (chỉ SFX giữ gốc, ≤ 40 ký tự): null = giữ chú thích cũ, "" = xoá; GlossX/GlossY px trang, null = ngay dưới SFX.
/// </summary>
public sealed record UpsertTranslationElementRequest(
    string ElementType, double X, double Y, double Width, double Height, double Rotation, int ZIndex,
    string? Text, TextStyle? Style, string? OverflowAckReason, int? ExpectedVersion = null,
    TranslationDisposition? Disposition = null, string? DispositionReason = null, string? AcceptanceToken = null,
    string? Gloss = null, double? GlossX = null, double? GlossY = null);

public sealed record AutoTranslateRequest(Guid PageId, Guid RequestId, IReadOnlyList<Guid>? ElementIds = null);

/// <summary>Một ấn bản dịch được giao cho người đang đăng nhập.</summary>
public sealed record EditionTaskDto(
    Guid EditionId, Guid ChapterId, decimal ChapterNumber, string? ChapterTitle,
    Guid SeriesId, string SeriesTitle, Guid WorkspaceId, string LanguageCode, string OriginalLanguage,
    EditionStatus Status, DateTime? OpenedAt, bool IsSourceOutdated, string? LastReviewComment, int PageCount,
    bool IsLead = true, IReadOnlyList<int>? MyPageNumbers = null, DateTime? DueDate = null);

/// <summary>
/// Editor thẩm định ấn bản dịch. RequestChange (IMP-8.5): bắt buộc ít nhất một bóng trong <see cref="Balloons"/>,
/// mỗi bóng một nhận xét; <see cref="Comment"/> là nhận xét chung tuỳ chọn.
/// </summary>
public sealed record ReviewEditionRequest(
    ReviewEditionAction Action,
    string? Comment = null,
    IReadOnlyList<EditionBalloonRequestItem>? Balloons = null
);

/// <summary>
/// Một bóng Editor yêu cầu sửa: đúng một trong <see cref="ElementId"/> (bóng lớp bản dịch)
/// hoặc <see cref="SourceElementId"/> (bóng gốc chưa có bản dịch).
/// </summary>
public sealed record EditionBalloonRequestItem(Guid PageId, Guid? ElementId, Guid? SourceElementId, string? Comment);

/// <summary>Yêu cầu sửa theo bóng còn mở, hiện trên màn dịch để người dịch tìm và sửa.</summary>
public sealed record EditionBalloonChangeRequestDto(
    Guid Id, Guid PageId, Guid? ElementId, Guid? SourceElementId, string Comment,
    Guid RequestedByUserId, string? RequestedByName, DateTime RequestedAt);

public enum ReviewEditionAction
{
    Approve = 1,
    RequestChange = 2
}

/// <summary>Publisher trả lại ấn bản đã bàn giao; lý do bắt buộc.</summary>
public sealed record SendBackEditionRequest(string? Reason);

public sealed record ReopenEditionRequest(
    string Reason
);

public static class ChapterEditionMapping
{
    /// <summary>Ngôn ngữ gốc của Series chứa chương (mặc định <see cref="ContentLanguages.Original"/>).</summary>
    public static async Task<string> OriginalLanguageAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        await db.Chapters.AsNoTracking()
            .Where(c => c.Id == chapterId)
            .Select(c => c.Series.OriginalLanguage)
            .FirstOrDefaultAsync(ct) ?? ContentLanguages.Original;

    public static ChapterEditionDto ToDto(
        ChapterEdition e, string? translatorName = null, string? approvedByName = null, string? assigneeName = null,
        string? originalLanguage = null, DateTime? utcNow = null, int? pageCount = null)
    {
        var scheduled = e.IsScheduledAt(utcNow ?? DateTime.UtcNow);
        return new(
            Id: e.Id,
            ChapterId: e.ChapterId,
            LanguageCode: e.LanguageCode,
            Status: e.Status,
            IsPaid: e.IsPaid,
            PriceVnd: e.PriceVnd,
            FreePreviewPages: e.FreePreviewPages,
            CurrentSnapshotId: e.CurrentSnapshotId,
            TranslatorUserId: e.TranslatorUserId,
            TranslatorName: translatorName ?? e.TranslatorUser?.FullName,
            ApprovedAt: e.ApprovedAt,
            ApprovedById: e.ApprovedById,
            ApprovedByName: approvedByName,
            PublishedAt: scheduled ? null : e.PublishedAt,
            Version: e.Version,
            CreatedAt: e.CreatedAt,
            UpdatedAt: e.UpdatedAt,
            IsMonetizationConfigured: e.IsMonetizationConfigured,
            IsOpened: e.IsOpened,
            OpenedAt: e.OpenedAt,
            AssigneeUserId: e.AssigneeUserId,
            AssigneeName: assigneeName ?? e.AssigneeUser?.FullName,
            BaseSnapshotId: e.BaseSnapshotId,
            IsSourceOutdated: e.IsSourceOutdated,
            LastReviewComment: e.LastReviewComment,
            IsOriginal: originalLanguage is not null && e.LanguageCode == ContentLanguages.Normalize(originalLanguage),
            ScheduledPublishAt: scheduled ? e.PublishedAt : null,
            LocalizedTitle: e.LocalizedTitle,
            IsPricingConfigured: pageCount is { } pages ? EditionMonetizationGate.PricingIssue(e, pages) is null : null,
            DueDate: e.DueDate,
            IsHandedOver: e.IsHandedOver,
            HandedOverAt: e.HandedOverAt,
            SentBackAt: e.SentBackAt,
            SendBackReason: e.SendBackReason
        );
    }
}

public enum PageTranslationReviewAction
{
    Approve = 1,
    ReworkRequired = 2
}

/// <summary>Editor thẩm định một trang dịch. ReworkRequired (IMP-8.5): bắt buộc bóng trong <see cref="Balloons"/>; Note tuỳ chọn.</summary>
public sealed record ReviewPageTranslationRequest(
    PageTranslationReviewAction Action,
    string? Note = null,
    IReadOnlyList<EditionBalloonRequestItem>? Balloons = null
);

public sealed record PageTranslationReviewDto(
    Guid Id,
    Guid EditionId,
    Guid ChapterId,
    Guid PageId,
    string LanguageCode,
    PageTranslationStatus Status,
    Guid? SubmittedByUserId,
    string? SubmittedByName,
    DateTime? SubmittedAt,
    Guid? ReviewedByUserId,
    string? ReviewedByName,
    DateTime? ReviewedAt,
    string? ReviewNote
);

public sealed record PageTranslationStatusDto(
    Guid PageId,
    int PageNumber,
    PageTranslationStatus Status,
    Guid? SubmittedByUserId,
    string? SubmittedByName,
    DateTime? SubmittedAt,
    Guid? ReviewedByUserId,
    string? ReviewedByName,
    DateTime? ReviewedAt,
    string? ReviewNote,
    int TranslatedBalloons,
    int TotalBalloons,
    bool IsGate2Approved,
    bool HasStaleBalloons,
    bool HasHardOverflow,
    Guid? AssigneeUserId = null,
    string? AssigneeName = null,
    bool IsLeadAssignee = true,
    bool HasMissingDialogueBalloons = false
);

public static class PageTranslationReviewMapping
{
    public static PageTranslationReviewDto ToDto(
        PageTranslationReview r, string? submittedByName = null, string? reviewedByName = null) =>
        new(
            Id: r.Id,
            EditionId: r.EditionId,
            ChapterId: r.ChapterId,
            PageId: r.PageId,
            LanguageCode: r.LanguageCode,
            Status: r.Status,
            SubmittedByUserId: r.SubmittedByUserId,
            SubmittedByName: submittedByName ?? r.SubmittedByUser?.FullName,
            SubmittedAt: r.SubmittedAt,
            ReviewedByUserId: r.ReviewedByUserId,
            ReviewedByName: reviewedByName ?? r.ReviewedByUser?.FullName,
            ReviewedAt: r.ReviewedAt,
            ReviewNote: r.ReviewNote
        );
}
