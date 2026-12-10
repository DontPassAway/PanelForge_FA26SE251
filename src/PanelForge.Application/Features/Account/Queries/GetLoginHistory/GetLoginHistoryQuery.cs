using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Auth.Common;

namespace PanelForge.Application.Features.Account.Queries.GetLoginHistory;

/// <summary>GET /api/account/login-history — các lần đăng nhập của chính tài khoản, mới nhất trước.</summary>
/// <param name="Success">Null = cả thành công lẫn thất bại.</param>
/// <param name="From">UTC, bao gồm.</param>
/// <param name="To">UTC, không bao gồm.</param>
public sealed record GetLoginHistoryQuery(
    Guid UserId, int Page = 1, int PageSize = 20, bool? Success = null, DateTime? From = null, DateTime? To = null)
    : IRequest<Result<PagedResult<LoginHistoryEntryDto>>>;

/// <summary>Method và thông tin thiết bị là null với các lần đăng nhập trước khi hệ thống ghi dữ liệu này.</summary>
public sealed record LoginHistoryEntryDto(
    Guid Id,
    DateTime OccurredAt,
    bool Success,
    LoginMethod? Method,
    LoginFailureReason? FailureReason,
    string? DeviceType,
    string? Browser,
    string? OperatingSystem,
    string? IpAddress);

public sealed class GetLoginHistoryQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetLoginHistoryQuery, Result<PagedResult<LoginHistoryEntryDto>>>
{
    private static readonly string[] Successes = [SecurityAudit.Login];
    private static readonly string[] Failures = [SecurityAudit.LoginFailed, SecurityAudit.TwoFactorFailed];

    public async Task<Result<PagedResult<LoginHistoryEntryDto>>> Handle(GetLoginHistoryQuery request, CancellationToken ct)
    {
        var from = AsUtc(request.From);
        var to = AsUtc(request.To);
        if (from >= to)
            return Result<PagedResult<LoginHistoryEntryDto>>.Failure("Khoảng thời gian không hợp lệ: 'from' phải nhỏ hơn 'to'.");

        var page = Math.Clamp(request.Page, 1, 10_000);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var actions = request.Success switch
        {
            true => Successes,
            false => Failures,
            null => [.. Successes, .. Failures]
        };

        var query = db.AuditLogs.AsNoTracking().Where(a => a.UserId == request.UserId && actions.Contains(a.Action));
        if (from is not null) query = query.Where(a => a.TimestampUtc >= from);
        if (to is not null) query = query.Where(a => a.TimestampUtc < to);

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id)
            .Skip(PaginationGuard.SafeSkip(page, pageSize)).Take(pageSize)
            .Select(a => new { a.Id, a.TimestampUtc, a.Action, a.ChangesJson, a.IpAddress })
            .ToListAsync(ct);

        var items = rows.Select(a =>
        {
            var data = SecurityAudit.ReadData(a.ChangesJson);
            return new LoginHistoryEntryDto(
                a.Id, a.TimestampUtc, a.Action == SecurityAudit.Login, data.Method, data.Reason,
                data.DeviceType, data.Browser, data.OperatingSystem, a.IpAddress);
        }).ToList();

        return Result<PagedResult<LoginHistoryEntryDto>>.Success(new PagedResult<LoginHistoryEntryDto>(
            items, total, page, pageSize, (int)Math.Ceiling(total / (double)pageSize)));
    }

    // Query string có "Z" hoặc offset được ASP.NET đổi sang giờ máy chủ (Kind Local); không có thì coi là UTC
    private static DateTime? AsUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        { } other => DateTime.SpecifyKind(other, DateTimeKind.Utc)
    };
}
