using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// Producer chia trang của ấn bản dịch cho nhiều Letterer. <paramref name="AssigneeUserId"/> null = trả các trang về người
/// phụ trách chính của ấn bản. Trang đang chờ duyệt hoặc đã duyệt không đổi người; có trang như vậy thì không đổi trang nào.
/// </summary>
public sealed record AssignEditionPagesCommand(
    Guid ChapterId, string LanguageCode, IReadOnlyList<Guid> PageIds, Guid? AssigneeUserId, Guid UserId)
    : IRequest<Result<bool>>;

public sealed class AssignEditionPagesCommandHandler : IRequestHandler<AssignEditionPagesCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;

    public AssignEditionPagesCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<bool>> Handle(AssignEditionPagesCommand cmd, CancellationToken ct)
    {
        static Result<bool> Fail(string msg, string? code) => Result<bool>.Failure(msg, code);

        var pageIds = cmd.PageIds.Distinct().ToList();
        if (pageIds.Count == 0) return Fail("Chọn ít nhất một trang.", ResultErrorCodes.Validation);

        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
        if (!loaded.IsSuccess) return Fail(loaded.ErrorMessage!, loaded.ErrorCode);
        var ctx = loaded.Value!;
        var edition = ctx.Edition;

        if (!await EditionWorkGuard.IsSeriesProducerAsync(_db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct))
            return Fail("Chỉ Producer chia trang cho người dịch.", ResultErrorCodes.Forbidden);
        if (!edition.IsOpened || edition.Status is not (EditionStatus.Draft or EditionStatus.InReview))
            return Fail($"Chỉ chia trang khi ấn bản '{ctx.Language}' đã mở và chưa được Editor duyệt xong.", ResultErrorCodes.Conflict);
        if (cmd.AssigneeUserId is { } assignee
            && await EditionWorkGuard.AssigneeErrorAsync(_db, ctx, assignee, cmd.UserId, ct) is { } assigneeError)
            return Fail(assigneeError.Message, assigneeError.Code);

        var pages = await _db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == cmd.ChapterId && pageIds.Contains(p.Id))
            .Select(p => new { p.Id, p.PageNumber })
            .ToListAsync(ct);
        if (pages.Count != pageIds.Count)
            return Fail("Có trang không thuộc chương này.", ResultErrorCodes.Validation);
        var pageNumber = pages.ToDictionary(p => p.Id, p => p.PageNumber);

        var reviews = await _db.PageTranslationReviews
            .Where(r => r.EditionId == edition.Id && pageIds.Contains(r.PageId))
            .ToDictionaryAsync(r => r.PageId, ct);

        var locked = reviews.Values
            .Where(r => r.Status is PageTranslationStatus.Submitted or PageTranslationStatus.Approved)
            .Select(r => pageNumber[r.PageId]).OrderBy(n => n).ToList();
        if (locked.Count > 0)
            return Fail($"Trang {string.Join(", ", locked)} đang chờ duyệt hoặc đã duyệt, không đổi được người dịch.",
                ResultErrorCodes.Conflict);

        var movedFrom = new Dictionary<Guid, List<int>>();
        var movedTo = new List<int>();
        foreach (var pageId in pageIds)
        {
            if (!reviews.TryGetValue(pageId, out var review))
            {
                review = PageTranslationReview.Create(edition.Id, cmd.ChapterId, pageId, ctx.Language);
                _db.PageTranslationReviews.Add(review);
            }

            var before = review.AssigneeUserId ?? edition.AssigneeUserId;
            var after = cmd.AssigneeUserId ?? edition.AssigneeUserId;
            review.AssignTranslator(cmd.AssigneeUserId);
            if (before == after) continue;

            movedTo.Add(pageNumber[pageId]);
            if (before is { } previous)
            {
                if (!movedFrom.TryGetValue(previous, out var list)) movedFrom[previous] = list = [];
                list.Add(pageNumber[pageId]);
            }
        }

        var target = cmd.AssigneeUserId ?? edition.AssigneeUserId;
        if (movedTo.Count > 0 && target is { } targetUser)
            _db.Notifications.Add(PagesNotification(ctx, targetUser, NotificationType.AssignmentAssigned,
                $"Được giao dịch {Pages(movedTo)} bản {ctx.Language.ToUpperInvariant()}", movedTo));
        foreach (var (previous, numbers) in movedFrom)
            _db.Notifications.Add(PagesNotification(ctx, previous, NotificationType.AssignmentUnassigned,
                $"Không còn dịch {Pages(numbers)} bản {ctx.Language.ToUpperInvariant()}", numbers));

        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }

    private static string Pages(List<int> numbers) =>
        numbers.Count == 1 ? $"trang {numbers[0]}" : $"{numbers.Count} trang";

    private static Notification PagesNotification(
        EditionWorkContext ctx, Guid userId, NotificationType type, string title, List<int> numbers) =>
        Notification.Create(userId, type, title,
            $"Chương {ctx.Chapter.ChapterNumber} của \"{ctx.Chapter.Series.Title}\": trang {string.Join(", ", numbers.OrderBy(n => n))}.",
            chapterId: ctx.Chapter.Id);
}
