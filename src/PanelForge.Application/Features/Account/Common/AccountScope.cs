using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Account.Common;

/// <param name="Role">Chủ sở hữu luôn là Producer (BR-22).</param>
/// <param name="JoinedAt">Null với chủ sở hữu không có bản ghi thành viên.</param>
internal sealed record AccountStudio(Guid Id, string Name, bool IsOwner, WorkspaceRole Role, DateTime? JoinedAt)
{
    /// <summary>Xem và điều phối mọi Series của Studio.</summary>
    public bool IsManager => IsOwner || Role == WorkspaceRole.Producer;
}

/// <summary>Phạm vi Studio / Series mà một tài khoản được xem, cùng quy tắc với WorkspaceAuthorizationService và GetSeriesList.</summary>
internal sealed record AccountScope(IReadOnlyList<AccountStudio> Studios)
{
    public static async Task<AccountScope> LoadAsync(IPanelForgeDbContext db, Guid userId, CancellationToken ct)
    {
        // BR-07: Administrator không có vai trò và không xem nội dung của bất kỳ Studio nào
        if (await db.Users.AnyAsync(u => u.Id == userId && u.Role == SystemRole.Admin, ct))
            return new AccountScope([]);

        var rows = await db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.OwnerId == userId || w.Members.Any(m => m.UserId == userId && m.Status == WorkspaceMemberStatus.Active))
            .OrderBy(w => w.Name)
            .Select(w => new
            {
                w.Id,
                w.Name,
                IsOwner = w.OwnerId == userId,
                Member = w.Members.Where(m => m.UserId == userId && m.Status == WorkspaceMemberStatus.Active)
                    .Select(m => new { m.Role, m.JoinedAt }).FirstOrDefault()
            })
            .ToListAsync(ct);

        return new AccountScope(rows
            .Select(r => new AccountStudio(r.Id, r.Name, r.IsOwner,
                r.IsOwner ? WorkspaceRole.Producer : r.Member!.Role, r.Member?.JoinedAt))
            .ToList());
    }

    /// <summary>Producer thấy mọi Series của Studio mình; vai trò khác chỉ thấy Series được phân công.</summary>
    public IQueryable<Domain.Entities.Content.Series> VisibleSeries(IPanelForgeDbContext db, Guid userId)
    {
        var managed = Studios.Where(s => s.IsManager).Select(s => s.Id).ToList();
        var all = Studios.Select(s => s.Id).ToList();
        return db.Series.AsNoTracking().Where(s =>
            managed.Contains(s.WorkspaceId)
            || (all.Contains(s.WorkspaceId) && db.SeriesWorkSlots.Any(w => w.SeriesId == s.Id && w.UserId == userId)));
    }
}
