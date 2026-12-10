using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Application.Features.Auth.Common;

namespace PanelForge.Application.Features.Account.Queries.GetSecurityActivities;

/// <summary>GET /api/account/security-activities — hoạt động bảo mật của chính tài khoản, mới nhất trước.</summary>
public sealed record GetSecurityActivitiesQuery(Guid UserId, int Page = 1, int PageSize = 20)
    : IRequest<Result<PagedResult<SecurityActivityDto>>>;

/// <summary>Không trả IP và danh tính khi người khác thực hiện (Admin, Producer).</summary>
public sealed record SecurityActivityDto(
    Guid Id,
    AccountSecurityEventType EventType,
    DateTime OccurredAt,
    bool Success,
    string? DeviceType,
    string? Browser,
    string? OperatingSystem,
    string? IpAddress);

public sealed class GetSecurityActivitiesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetSecurityActivitiesQuery, Result<PagedResult<SecurityActivityDto>>>
{
    public async Task<Result<PagedResult<SecurityActivityDto>>> Handle(GetSecurityActivitiesQuery request, CancellationToken ct)
    {
        var page = Math.Clamp(request.Page, 1, 10_000);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var query = db.AuditLogs.AsNoTracking().Where(AccountSecurityEvents.OfAccount(request.UserId));

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id)
            .Skip(PaginationGuard.SafeSkip(page, pageSize)).Take(pageSize)
            .Select(a => new { a.Id, a.TimestampUtc, a.Action, a.ChangesJson, a.IpAddress, a.UserId })
            .ToListAsync(ct);

        var items = rows.Select(a =>
        {
            var type = AccountSecurityEvents.TypeOf(a.Action);
            // Audit sửa hồ sơ dùng ChangesJson để ghi giá trị cũ/mới, không phải thông tin thiết bị
            var data = type == AccountSecurityEventType.ProfileUpdated ? new SecurityEventData() : SecurityAudit.ReadData(a.ChangesJson);
            return new SecurityActivityDto(
                a.Id, type, a.TimestampUtc, type != AccountSecurityEventType.LoginFailed,
                data.DeviceType, data.Browser, data.OperatingSystem,
                a.UserId == request.UserId ? a.IpAddress : null);
        }).ToList();

        return Result<PagedResult<SecurityActivityDto>>.Success(new PagedResult<SecurityActivityDto>(
            items, total, page, pageSize, (int)Math.Ceiling(total / (double)pageSize)));
    }
}
