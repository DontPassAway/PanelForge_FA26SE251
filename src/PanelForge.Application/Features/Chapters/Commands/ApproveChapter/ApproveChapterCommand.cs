using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.ApproveChapter;

/// <summary>
/// Họp tuần 5 / CF5 bước 1–2 (UC-20, BR-12): Producer duyệt bản hoàn chỉnh. Chapter InProduction → ChapterApproved, sẵn sàng bàn giao cho Publisher.
/// Kèm theo: tạo ChapterSnapshot (CF4 / 4.1).
/// Điều kiện: có ít nhất một Page, mọi việc giao đã Approved, không còn yêu cầu sửa Open/Resolved, không còn lỗi nhất quán Blocking đang mở. Từ đây việc/tiến độ bị khoá (BR-12).
/// </summary>
// Transaction: để khoá chương của lượt kiểm nhất quán giữ tới khi duyệt xong (ITransactionalCommand)
public sealed record ApproveChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<ChapterReviewDto>>, ITransactionalCommand;

public sealed class ApproveChapterCommandHandler : IRequestHandler<ApproveChapterCommand, Result<ChapterReviewDto>>
{
    private readonly IPanelForgeDbContext _db;

    private readonly IPageRepository _pages;

    public ApproveChapterCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterReviewDto>> Handle(ApproveChapterCommand cmd, CancellationToken ct)
    {
        var loaded = await ChapterReviewRules.LoadAsync(_db, cmd.ChapterId, ChapterStatus.InProduction, ct);
        if (!loaded.IsSuccess)
            return Result<ChapterReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, workspaceId) = loaded.Value;

        // CF3/BR-12: kiểm nhất quán script bằng code ngay lúc duyệt, để cổng không cho qua chương chưa từng được kiểm
        // hoặc có finding đã cũ so với script hiện tại. Kiểm ảnh (Vision, tốn quota) vẫn do Editor chủ động chạy.
        var check = await RunConsistencyCheckCommandHandler.RunAsync(_db, new RunConsistencyCheckCommand(chapter.Id, cmd.UserId), ct);
        if (!check.IsSuccess)
            return Result<ChapterReviewDto>.Failure(check.ErrorMessage!, check.ErrorCode);

        // Cùng bộ luật với GET /api/chapters/{id}/lock-gate (ChapterLockGate): chặn ở điều kiện Blocking đầu tiên
        var blocker = (await ChapterLockGate.EvaluateAsync(_db, chapter, ct)).FirstOrDefault(i => i.Blocking);
        if (blocker is not null)
            return Result<ChapterReviewDto>.Failure(blocker.Message, ResultErrorCodes.Conflict);

        chapter.Approve();
        chapter.UpdatedBy = cmd.UserId.ToString();

        // CF4 / 4.1: manifest bất biến của bản vừa duyệt, lưu cùng SaveChanges với Approve (BR-18);
        // duyệt lại sau khi mở lại tạo snapshot mới, bản cũ giữ nguyên (BR-01)
        var snapshot = await ChapterSnapshotBuilder.CreateAsync(_db, _pages, chapter, cmd.UserId, ct);
        _db.ChapterSnapshots.Add(snapshot);

        // BR-34: Ấn bản ngôn ngữ gốc chuyển sang Approved (tham chiếu snapshot cấp Chương)
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == chapter.SeriesId, ct);
        var origLang = series?.OriginalLanguage ?? ContentLanguages.Original;
        var origEdition = await _db.ChapterEditions.FirstOrDefaultAsync(e => e.ChapterId == chapter.Id && e.LanguageCode == origLang, ct);
        if (origEdition is null)
        {
            origEdition = ChapterEdition.Create(chapter.Id, origLang, EditionStatus.Approved);
            origEdition.Approve(snapshot.Id, cmd.UserId);
            _db.ChapterEditions.Add(origEdition);
        }
        else
        {
            origEdition.Approve(snapshot.Id, cmd.UserId);
        }

        var review = ChapterReview.Create(chapter.Id, ChapterReviewAction.ProducerApproved, cmd.UserId, chapter.VersionVector);
        _db.ChapterReviews.Add(review);

        var systemPublisherIds = await _db.Users.AsNoTracking()
            .Where(u => u.Role == SystemRole.Publisher && u.IsActive && u.Id != cmd.UserId) // User không lưu IsDeleted (Ignore trong UserConfiguration)
            .Select(u => u.Id)
            .ToListAsync(ct);
        var workspacePublisherIds = await ChapterReviewRules.MemberIdsAsync(_db, workspaceId, WorkspaceRole.Publisher, cmd.UserId, ct);
        var allPublishers = systemPublisherIds.Union(workspacePublisherIds).Distinct();

        foreach (var publisherId in allPublishers)
            _db.Notifications.Add(ChapterReviewRules.Notify(
                publisherId, NotificationType.ChapterReadyForPublication, "Có chương chờ duyệt xuất bản", chapter));

        await _db.SaveChangesAsync(ct);
        return Result<ChapterReviewDto>.Success(ChapterReviewDto.From(review));
    }
}
