using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.AiImages.Queries.GetChapterAiReview;

namespace PanelForge.Application.Features.AiImages.Queries.GetSeriesAiProgress;

/// <summary>Bảng tiến độ ảnh AI theo chương của Series (màn "AI sinh ảnh" của Producer, Q45).</summary>
public sealed record GetSeriesAiProgressQuery(Guid SeriesId, Guid UserId) : IRequest<Result<IReadOnlyList<AiChapterProgressDto>>>;

public sealed class GetSeriesAiProgressQueryHandler : IRequestHandler<GetSeriesAiProgressQuery, Result<IReadOnlyList<AiChapterProgressDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetSeriesAiProgressQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<AiChapterProgressDto>>> Handle(GetSeriesAiProgressQuery q, CancellationToken ct)
    {
        if (!await _db.Series.AsNoTracking().AnyAsync(s => s.Id == q.SeriesId, ct))
            return AiRunHelpers.Fail<IReadOnlyList<AiChapterProgressDto>>("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (!await AiPageReviewAccess.CanViewAsync(_db, _auth, q.UserId, q.SeriesId, ct))
            return AiRunHelpers.Fail<IReadOnlyList<AiChapterProgressDto>>("Chỉ Producer và Editor xem được tiến độ ảnh AI.", ResultErrorCodes.Forbidden);

        var pages = (await AiPageReviewRules.EvaluateAsync(_db, q.SeriesId, null, ct)).ToLookup(p => p.ChapterId);
        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == q.SeriesId)
            .OrderBy(c => c.ChapterNumber).Select(c => new { c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus }).ToListAsync(ct);
        var submissions = await AiChapterSubmissionRules.EvaluateAsync(_db, chapters.Select(c => c.Id).ToList(), ct);
        return Result<IReadOnlyList<AiChapterProgressDto>>.Success(chapters.Select(c =>
        {
            var p = pages[c.Id].ToList();
            var sub = submissions[c.Id];
            return new AiChapterProgressDto(c.Id, c.ChapterNumber, c.Title, c.Status, p.Count, p.Sum(x => x.PanelsTotal),
                p.Sum(x => x.PanelsChosen), p.Count(x => x.State == AiPageState.AwaitingReview),
                p.Count(x => x.State == AiPageState.ChangesRequested), p.Count(x => x.State == AiPageState.Approved),
                sub.State, sub.SubmittedAt, c.ScriptStatus);
        }).ToList());
    }
}
