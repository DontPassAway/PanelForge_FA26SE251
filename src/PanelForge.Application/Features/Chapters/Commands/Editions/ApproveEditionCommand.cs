using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: Producer cho phép phát hành / nghiệm thu ấn bản ngôn ngữ dịch.
/// Điều kiện: ấn bản đã được Editor duyệt (EditorApproved), mọi trang dịch đều Approved và mọi trang bản gốc đã qua duyệt Final
/// (Kiên chốt 04/12). Không đòi chương ChapterApproved: bản dịch mở theo từng trang (chốt 02/12), nên ấn bản có thể nghiệm thu
/// trước khi Producer duyệt chương gốc (TASK-16.8).
/// Tạo Snapshot riêng của ấn bản lưu SHA-256.
/// </summary>
public sealed record ApproveEditionCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId
) : IRequest<Result<ChapterEditionDto>>;

public sealed class ApproveEditionCommandHandler
    : IRequestHandler<ApproveEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public ApproveEditionCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterEditionDto>> Handle(
        ApproveEditionCommand cmd, CancellationToken ct)
    {
        var chapter = await _db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Result<ChapterEditionDto>.Failure($"Chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Result<ChapterEditionDto>.Failure($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == cmd.ChapterId && e.LanguageCode == normLang, ct);

        if (edition is null)
            return Result<ChapterEditionDto>.Failure($"Ấn bản '{normLang}' của chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        if (edition.Status != EditionStatus.EditorApproved)
            return Result<ChapterEditionDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, chỉ có thể nghiệm thu khi Editor đã duyệt (EditorApproved) (BR-34).",
                ResultErrorCodes.Conflict);

        // AC #4: Producer không Approve Edition khi còn trang chưa Approved (trang không có review = chưa Approved -> 409)
        var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == cmd.ChapterId).Select(p => p.Id).ToListAsync(ct);
        if (pageIds.Count > 0)
        {
            var approvedPagesCount = await _db.PageTranslationReviews.CountAsync(r =>
                r.EditionId == edition.Id && pageIds.Contains(r.PageId) && r.Status == PageTranslationStatus.Approved, ct);

            if (approvedPagesCount < pageIds.Count)
            {
                return Result<ChapterEditionDto>.Failure(
                    $"Chưa thể nghiệm thu ấn bản: còn {pageIds.Count - approvedPagesCount} trang chưa được duyệt (Approved).",
                    ResultErrorCodes.Conflict);
            }
        }

        // Ảnh hoàn thiện của ấn bản là Ink/Color bản gốc: trang gốc phải qua duyệt Final trước.
        var finals = await EditionWorkGuard.BatchCheckPageGate2Async(_db, chapter, pageIds, ct);
        var notFinal = finals.Count(f => !f.Value);
        if (notFinal > 0)
            return Result<ChapterEditionDto>.Failure(
                $"Chưa thể nghiệm thu ấn bản: còn {notFinal} trang bản gốc chưa qua duyệt Final.", ResultErrorCodes.Conflict);

        // Tạo Snapshot cho ấn bản ngôn ngữ này
        var snapshot = await ChapterSnapshotBuilder.CreateAsync(_db, _pages, chapter, cmd.UserId, ct, normLang);
        _db.ChapterSnapshots.Add(snapshot);

        edition.Approve(snapshot.Id, cmd.UserId);

        var review = ChapterReview.Create(
            chapter.Id,
            ChapterReviewAction.ProducerApproved,
            cmd.UserId,
            chapter.VersionVector,
            $"Producer nghiệm thu ấn bản dịch [{normLang}]");
        _db.ChapterReviews.Add(review);

        await _db.SaveChangesAsync(ct);

        var approver = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == cmd.UserId, ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, edition.TranslatorUser?.FullName, approver?.FullName, originalLanguage: chapter.Series.OriginalLanguage));
    }
}
