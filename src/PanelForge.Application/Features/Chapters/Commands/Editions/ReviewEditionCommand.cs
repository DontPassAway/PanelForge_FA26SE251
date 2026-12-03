using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: Editor thẩm định bản dịch của ấn bản ngôn ngữ.
/// Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch (TranslatorUserId).
/// IMP-8.5: yêu cầu sửa phải chỉ ra từng bóng cần sửa, mỗi bóng một nhận xét; chỉ trang có bóng bị chỉ ra mới trả sửa.
/// </summary>
public sealed record ReviewEditionCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId,
    ReviewEditionAction Action,
    string? Comment = null,
    IReadOnlyList<EditionBalloonRequestItem>? Balloons = null
) : IRequest<Result<ChapterEditionDto>>;

public sealed class ReviewEditionCommandHandler
    : IRequestHandler<ReviewEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public ReviewEditionCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterEditionDto>> Handle(
        ReviewEditionCommand cmd, CancellationToken ct)
    {
        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Result<ChapterEditionDto>.Failure($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == cmd.ChapterId && e.LanguageCode == normLang, ct);

        if (edition is null)
            return Result<ChapterEditionDto>.Failure($"Ấn bản '{normLang}' của chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        if (edition.Status != EditionStatus.InReview)
            return Result<ChapterEditionDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, chỉ có thể thẩm định khi ở trạng thái InReview.",
                ResultErrorCodes.Conflict);

        // Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch
        if (edition.TranslatorUserId == cmd.UserId || edition.AssigneeUserId == cmd.UserId
            || await _db.PageTranslationReviews.AnyAsync(r => r.EditionId == edition.Id && r.AssigneeUserId == cmd.UserId, ct))
            return Result<ChapterEditionDto>.Failure(
                "Quy tắc 4 mắt (BR-06): Editor thẩm định bản dịch phải khác với người dịch.",
                ResultErrorCodes.Forbidden);

        var pageIds = await _db.Pages.Where(p => p.ChapterId == cmd.ChapterId).Select(p => p.Id).ToListAsync(ct);
        var existingReviews = await _db.PageTranslationReviews
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        if (cmd.Action == ReviewEditionAction.Approve)
        {
            foreach (var pageId in pageIds)
            {
                if (!existingReviews.TryGetValue(pageId, out var review))
                    continue; // Luồng cũ Approve không đánh Approved trang chưa từng nộp/chưa qua Gate 2 (để nguyên trạng thái)

                if (review.Status == PageTranslationStatus.Submitted)
                {
                    review.Review(PageTranslationStatus.Approved, cmd.UserId, "Editor approved whole edition");
                }
            }

            // Chỉ gọi edition.ReviewApprove() (lên EditorApproved) khi 100% trang Approved;
            // còn trang chưa duyệt thì chỉ duyệt các trang Submitted, ấn bản giữ InReview.
            var allPagesApproved = pageIds.Count > 0 && pageIds.All(pid =>
                existingReviews.TryGetValue(pid, out var r) && r.Status == PageTranslationStatus.Approved);

            if (allPagesApproved)
            {
                edition.ReviewApprove();
            }
        }
        else if (cmd.Action == ReviewEditionAction.RequestChange)
        {
            var requests = await BuildBalloonRequestsAsync(cmd, edition, normLang, pageIds, existingReviews, ct);
            if (!requests.IsSuccess)
                return Result<ChapterEditionDto>.Failure(requests.ErrorMessage!, requests.ErrorCode);

            var overall = string.IsNullOrWhiteSpace(cmd.Comment) ? null : cmd.Comment.Trim();
            foreach (var pageGroup in requests.Value!.GroupBy(r => r.PageId))
            {
                var note = overall ?? string.Join("\n", pageGroup.Select(r => r.Comment));
                existingReviews[pageGroup.Key].Review(PageTranslationStatus.ReworkRequired, cmd.UserId, note);
            }

            _db.EditionBalloonChangeRequests.AddRange(requests.Value!);

            // Nhận xét lưu trên ấn bản (người được giao thấy ở màn dịch); ấn bản dịch không gắn ô lưới nên không tạo ChangeRequest.
            edition.ReviewReject(overall ?? $"{requests.Value!.Count} bóng cần sửa.");
        }
        else
        {
            return Result<ChapterEditionDto>.Failure("Hành động thẩm định không hợp lệ.", ResultErrorCodes.Validation);
        }

        await _db.SaveChangesAsync(ct);
        var originalLanguage = await ChapterEditionMapping.OriginalLanguageAsync(_db, cmd.ChapterId, ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, edition.TranslatorUser?.FullName, originalLanguage: originalLanguage));
    }

    /// <summary>
    /// Kiểm tra từng bóng Editor chỉ ra: thuộc trang của chương, trang đang chờ duyệt ở ấn bản này,
    /// đúng một id (bóng lớp dịch, hoặc bóng gốc chưa có bản dịch), có nhận xét và không trùng.
    /// </summary>
    private async Task<Result<List<EditionBalloonChangeRequest>>> BuildBalloonRequestsAsync(
        ReviewEditionCommand cmd, ChapterEdition edition, string lang, List<Guid> chapterPageIds,
        Dictionary<Guid, PageTranslationReview> reviews, CancellationToken ct)
    {
        static Result<List<EditionBalloonChangeRequest>> Invalid(string msg) =>
            Result<List<EditionBalloonChangeRequest>>.Failure(msg, ResultErrorCodes.Validation);

        var items = cmd.Balloons ?? [];
        if (items.Count == 0)
            return Invalid("Yêu cầu sửa bản dịch phải chọn ít nhất một bóng cần sửa.");

        foreach (var item in items)
        {
            if (item.ElementId.HasValue == item.SourceElementId.HasValue)
                return Invalid("Mỗi bóng cần sửa phải có đúng một trong elementId (bóng bản dịch) hoặc sourceElementId (bóng gốc chưa dịch).");
            if (string.IsNullOrWhiteSpace(item.Comment))
                return Invalid("Mỗi bóng cần sửa phải có nhận xét riêng.");
            if (!chapterPageIds.Contains(item.PageId))
                return Invalid($"Trang {item.PageId} không thuộc chương này.");
        }

        if (items.GroupBy(i => (i.PageId, i.ElementId, i.SourceElementId)).Any(g => g.Count() > 1))
            return Invalid("Một bóng chỉ được chọn một lần trong yêu cầu sửa.");

        var targetPages = items.Select(i => i.PageId).Distinct().ToList();
        foreach (var pageId in targetPages)
        {
            if (!reviews.TryGetValue(pageId, out var review) || review.Status != PageTranslationStatus.Submitted)
                return Result<List<EditionBalloonChangeRequest>>.Failure(
                    "Chỉ yêu cầu sửa được bóng trên trang đang chờ duyệt (Submitted).", ResultErrorCodes.Conflict);
        }

        var pageAggs = await _pages.GetManyAsync(targetPages, ct);
        var result = new List<EditionBalloonChangeRequest>();
        foreach (var item in items)
        {
            if (!pageAggs.TryGetValue(item.PageId, out var page) || page.IsDeleted)
                return Invalid($"Không đọc được dữ liệu trang {item.PageId}.");

            var sources = page.Elements.Values
                .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
                .Select(e => e.ElementId).ToHashSet();
            var layer = page.ActiveTranslationLayer(lang);

            if (item.ElementId is { } elementId)
            {
                // Trang chưa có lớp riêng thì lớp ảo dùng id bóng gốc làm id bóng bản dịch.
                var onLayer = layer.Count > 0 ? layer.Any(e => e.ElementId == elementId) : sources.Contains(elementId);
                if (!onLayer)
                    return Invalid($"Bóng {elementId} không thuộc lớp bản dịch '{lang}' của trang.");
            }
            else
            {
                var sourceId = item.SourceElementId!.Value;
                if (!sources.Contains(sourceId))
                    return Invalid($"Bóng gốc {sourceId} không thuộc trang.");
                if (layer.Any(e => e.SourceElementId == sourceId))
                    return Invalid($"Bóng gốc {sourceId} đã có bản dịch; hãy chọn bóng trên lớp bản dịch.");
            }

            result.Add(EditionBalloonChangeRequest.Create(
                edition.Id, cmd.ChapterId, item.PageId, lang, item.ElementId, item.SourceElementId, item.Comment!, cmd.UserId));
        }

        return Result<List<EditionBalloonChangeRequest>>.Success(result);
    }
}
