using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Account.Queries.GetAccountRoles;

/// <summary>
/// GET /api/account/roles — vai trò thật của tài khoản ở từng cấp: hệ thống, Studio và Series (spec D10: Writer / Artist /
/// Letterer / Editor được gán theo Series). Hệ thống phân quyền theo vai trò, không có danh sách quyền riêng để trả về.
/// </summary>
public sealed record GetAccountRolesQuery(Guid UserId) : IRequest<Result<AccountRolesDto>>;

public sealed record AccountRolesDto(string SystemRole, bool CanCreateStudio, IReadOnlyList<AccountWorkspaceRoleDto> Workspaces);

/// <param name="Role">Vai trò cấp Studio: Producer | Member (dữ liệu cũ có thể còn vai trò chuyên môn).</param>
/// <param name="JoinedAt">Null với chủ sở hữu không có bản ghi thành viên.</param>
public sealed record AccountWorkspaceRoleDto(
    Guid WorkspaceId, string WorkspaceName, bool IsOwner, WorkspaceRole Role, DateTime? JoinedAt,
    IReadOnlyList<AccountSeriesRoleDto> SeriesRoles);

public sealed record AccountSeriesRoleDto(Guid SeriesId, string SeriesTitle, WorkspaceRole Role);

public sealed class GetAccountRolesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAccountRolesQuery, Result<AccountRolesDto>>
{
    public async Task<Result<AccountRolesDto>> Handle(GetAccountRolesQuery query, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == query.UserId)
            .Select(u => new { u.Role, u.CanCreateStudio }).FirstOrDefaultAsync(ct);
        if (user is null)
            return Result<AccountRolesDto>.Failure("Người dùng không tồn tại.", ResultErrorCodes.NotFound);

        var scope = await AccountScope.LoadAsync(db, query.UserId, ct);
        var studioIds = scope.Studios.Select(s => s.Id).ToList();
        var seriesRoles = (await db.SeriesMembers.AsNoTracking()
                .Where(m => m.UserId == query.UserId && !m.IsDeleted && studioIds.Contains(m.Series.WorkspaceId))
                .OrderBy(m => m.Series.Title)
                .Select(m => new { m.Series.WorkspaceId, m.SeriesId, m.Series.Title, m.Role })
                .ToListAsync(ct))
            .ToLookup(m => m.WorkspaceId, m => new AccountSeriesRoleDto(m.SeriesId, m.Title, m.Role));

        return Result<AccountRolesDto>.Success(new AccountRolesDto(
            user.Role.ToString(),
            user.CanCreateStudio,
            scope.Studios.Select(s => new AccountWorkspaceRoleDto(
                s.Id, s.Name, s.IsOwner, s.Role, s.JoinedAt, seriesRoles[s.Id].ToList())).ToList()));
    }
}
