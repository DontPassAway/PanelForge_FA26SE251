using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;

/// <summary>
/// ASG-05: người dùng có được nghe sự kiện realtime sản xuất của một chương không. Chỉ thành viên Series của chương
/// (BR-07, BR-23). Chương không tồn tại → false (không lộ chương có tồn tại hay không).
/// </summary>
public sealed record CanJoinChapterStreamQuery(Guid ChapterId, Guid UserId) : IRequest<bool>;

public sealed class CanJoinChapterStreamQueryHandler : IRequestHandler<CanJoinChapterStreamQuery, bool>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public CanJoinChapterStreamQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<bool> Handle(CanJoinChapterStreamQuery q, CancellationToken ct)
    {
        if (q.UserId == Guid.Empty) return false;

        var seriesId = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == q.ChapterId)
            .Select(c => (Guid?)c.SeriesId)
            .FirstOrDefaultAsync(ct);
        if (seriesId is null) return false;

        return await _auth.GetSeriesMemberRoleAsync(q.UserId, seriesId.Value, ct) is not null;
    }
}
