using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Queries.GetStudioPublishers;

public sealed record StudioPublisherDto(
    Guid UserId,
    string FullName,
    string Email,
    string? AvatarUrl,
    bool IsGranted,
    DateTime? GrantedAt);

/// <summary>
/// IMP-0.4: các tài khoản Publisher đang hoạt động trên nền tảng và trạng thái cấp quyền phát hành của Studio cho từng tài khoản.
/// Producer/Owner dùng danh sách này để cấp hoặc thu hồi.
/// </summary>
public sealed record GetStudioPublishersQuery(Guid WorkspaceId) : IRequest<Result<IReadOnlyList<StudioPublisherDto>>>;

public sealed class GetStudioPublishersQueryHandler
    : IRequestHandler<GetStudioPublishersQuery, Result<IReadOnlyList<StudioPublisherDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetStudioPublishersQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<StudioPublisherDto>>> Handle(GetStudioPublishersQuery q, CancellationToken ct)
    {
        var grants = await _db.StudioPublisherGrants.AsNoTracking()
            .Where(g => g.WorkspaceId == q.WorkspaceId && g.RevokedAt == null)
            .Select(g => new { g.PublisherUserId, g.GrantedAt })
            .ToDictionaryAsync(g => g.PublisherUserId, g => g.GrantedAt, ct);

        var publishers = await _db.Users.AsNoTracking()
            .Where(u => u.Role == SystemRole.Publisher && u.IsActive)
            .OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.Email, u.AvatarUrl })
            .ToListAsync(ct);

        var list = publishers
            .Select(u => new StudioPublisherDto(
                u.Id, u.FullName, u.Email, u.AvatarUrl,
                grants.ContainsKey(u.Id),
                grants.TryGetValue(u.Id, out var at) ? at : null))
            .OrderByDescending(p => p.IsGranted)
            .ThenBy(p => p.FullName)
            .ToList();

        return Result<IReadOnlyList<StudioPublisherDto>>.Success(list);
    }
}
