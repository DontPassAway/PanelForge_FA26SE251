using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Queries.GetEditionReadiness;

/// <summary>
/// BR-34: trang nào của chương đã dịch được. Điều kiện không phụ thuộc ngôn ngữ (Editor duyệt Pencil của trang
/// và Letterer bản gốc đã nộp trang), nên Producer xem được trước khi mở ấn bản dịch.
/// </summary>
public sealed record GetEditionReadinessQuery(Guid ChapterId) : IRequest<Result<EditionReadinessDto>>;

/// <param name="LockReason">null = dịch được; <c>waitingForPencil</c> hoặc <c>waitingForOriginalLetter</c>.</param>
/// <param name="AwaitingStageName">Tên công đoạn của Series mà trang đang chờ (Pencil hoặc Letter), để thẻ việc hiện "Chờ …".</param>
public sealed record EditionPageReadinessDto(Guid PageId, int PageNumber, string? LockReason, string? AwaitingStageName);

public sealed record EditionReadinessDto(Guid ChapterId, IReadOnlyList<EditionPageReadinessDto> Pages);

public sealed class GetEditionReadinessQueryHandler
    : IRequestHandler<GetEditionReadinessQuery, Result<EditionReadinessDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetEditionReadinessQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<EditionReadinessDto>> Handle(GetEditionReadinessQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().Include(c => c.Series)
            .FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<EditionReadinessDto>.Failure($"Chương {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var pages = await _db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == chapter.Id && !p.IsDeleted)
            .OrderBy(p => p.PageNumber)
            .Select(p => new { p.Id, p.PageNumber })
            .ToListAsync(ct);

        var locks = await EditionWorkGuard.PageTranslationLocksAsync(_db, chapter, pages.Select(p => p.Id).ToList(), ct);

        // Cùng cách chọn công đoạn với PageTranslationLocksAsync: Pencil (hoặc công đoạn Artist đầu) và công đoạn Letterer đầu.
        var stages = (await TaskGrid.Common.TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct))
            .Where(s => s.IsEnabled).OrderBy(s => s.StageOrder).ToList();
        var pencilName = (stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Artist
                && string.Equals(s.Slug, "pencil", StringComparison.OrdinalIgnoreCase))
            ?? stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Artist))?.Name;
        var letterName = stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Letterer)?.Name;
        string? StageFor(string? reason) => reason switch
        {
            "waitingForPencil" => pencilName,
            "waitingForOriginalLetter" => letterName,
            _ => null,
        };

        return Result<EditionReadinessDto>.Success(new EditionReadinessDto(
            chapter.Id,
            pages.Select(p =>
            {
                var reason = locks.GetValueOrDefault(p.Id);
                return new EditionPageReadinessDto(p.Id, p.PageNumber, reason, StageFor(reason));
            }).ToList()));
    }
}
