using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Admin.Queries.GetAdminStudioRevenue;

public sealed record AdminStudioRevenueLanguageDto(string Language, int UnlockCount, decimal RevenueVnd);

public sealed record AdminStudioRevenueRowDto(
    Guid WorkspaceId,
    string WorkspaceName,
    Guid OwnerId,
    string OwnerName,
    string OwnerEmail,
    int UnlockCount,
    decimal RevenueVnd,
    IReadOnlyList<AdminStudioRevenueLanguageDto> ByLanguage);

public sealed record AdminStudioRevenueResponseDto(
    string Month,
    int TotalUnlocks,
    decimal TotalRevenueVnd,
    IReadOnlyList<AdminStudioRevenueRowDto> Studios);

public sealed record GetAdminStudioRevenueQuery(string? Month = null, Guid? OwnerId = null)
    : IRequest<Result<AdminStudioRevenueResponseDto>>;

public sealed class GetAdminStudioRevenueQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAdminStudioRevenueQuery, Result<AdminStudioRevenueResponseDto>>
{
    public async Task<Result<AdminStudioRevenueResponseDto>> Handle(GetAdminStudioRevenueQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(q.Month))
        {
            if (!DateOnly.TryParseExact(q.Month.Trim() + "-01", "yyyy-MM-dd", out var parsed))
                return Result<AdminStudioRevenueResponseDto>.Failure("Định dạng tháng không hợp lệ (yyyy-MM).", ResultErrorCodes.Validation);
            monthStart = parsed.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        }
        var monthEnd = monthStart.AddMonths(1);

        var workspacesQuery = db.StudioWorkspaces.AsNoTracking().Where(w => !w.IsDeleted);
        if (q.OwnerId is { } ownerId)
            workspacesQuery = workspacesQuery.Where(w => w.OwnerId == ownerId);

        var workspaces = await workspacesQuery
            .Select(w => new { w.Id, w.Name, w.OwnerId, OwnerName = w.Owner.FullName, OwnerEmail = w.Owner.Email })
            .ToListAsync(ct);
        var wsMap = workspaces.ToDictionary(w => w.Id);

        var txRows = await db.PaymentTransactions.AsNoTracking()
            .Where(t => !t.IsDeleted
                && t.Status == PaymentTransactionStatus.Approved
                && t.Type == PaymentTransactionType.ChapterUnlock
                && t.WorkspaceId != null
                && (t.ConfirmedAt ?? t.CreatedAt) >= monthStart
                && (t.ConfirmedAt ?? t.CreatedAt) < monthEnd)
            .Select(t => new { WorkspaceId = t.WorkspaceId!.Value, t.Language, t.AmountVnd })
            .ToListAsync(ct);

        var rows = txRows
            .Where(t => wsMap.ContainsKey(t.WorkspaceId))
            .GroupBy(t => t.WorkspaceId)
            .Select(g =>
            {
                var ws = wsMap[g.Key];
                var byLang = g
                    .GroupBy(x => ContentLanguages.Normalize(x.Language) ?? ContentLanguages.Original)
                    .Select(lg => new AdminStudioRevenueLanguageDto(lg.Key, lg.Count(), lg.Sum(x => x.AmountVnd)))
                    .OrderByDescending(x => x.RevenueVnd)
                    .ToList();
                return new AdminStudioRevenueRowDto(
                    ws.Id,
                    ws.Name,
                    ws.OwnerId,
                    ws.OwnerName,
                    ws.OwnerEmail,
                    g.Count(),
                    g.Sum(x => x.AmountVnd),
                    byLang);
            })
            .OrderByDescending(r => r.RevenueVnd)
            .ThenBy(r => r.WorkspaceName)
            .ToList();

        return Result<AdminStudioRevenueResponseDto>.Success(new AdminStudioRevenueResponseDto(
            Month: monthStart.ToString("yyyy-MM"),
            TotalUnlocks: rows.Sum(r => r.UnlockCount),
            TotalRevenueVnd: rows.Sum(r => r.RevenueVnd),
            Studios: rows));
    }
}

public sealed record ExportAdminStudioRevenueResult(byte[] Content, string FileName);

public sealed record ExportAdminStudioRevenueQuery(string? Month = null, Guid? OwnerId = null)
    : IRequest<Result<ExportAdminStudioRevenueResult>>;

public sealed class ExportAdminStudioRevenueQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<ExportAdminStudioRevenueQuery, Result<ExportAdminStudioRevenueResult>>
{
    public async Task<Result<ExportAdminStudioRevenueResult>> Handle(ExportAdminStudioRevenueQuery q, CancellationToken ct)
    {
        var data = await new GetAdminStudioRevenueQueryHandler(db).Handle(new GetAdminStudioRevenueQuery(q.Month, q.OwnerId), ct);
        if (!data.IsSuccess)
            return Result<ExportAdminStudioRevenueResult>.Failure(data.ErrorMessage!, data.ErrorCode);

        var dto = data.Value!;
        var sb = new StringBuilder();
        sb.AppendLine("Month,WorkspaceId,WorkspaceName,OwnerName,OwnerEmail,UnlockCount,RevenueVnd,ViVnd,EnVnd,JaVnd");
        foreach (var r in dto.Studios)
        {
            decimal Lang(string code) => r.ByLanguage.FirstOrDefault(l => l.Language == code)?.RevenueVnd ?? 0m;
            sb.AppendLine(string.Join(",",
                dto.Month,
                r.WorkspaceId,
                Csv(r.WorkspaceName),
                Csv(r.OwnerName),
                Csv(r.OwnerEmail),
                r.UnlockCount,
                r.RevenueVnd.ToString("0"),
                Lang("vi").ToString("0"),
                Lang("en").ToString("0"),
                Lang("ja").ToString("0")));
        }

        var bom = Encoding.UTF8.GetPreamble();
        var bytes = bom.Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return Result<ExportAdminStudioRevenueResult>.Success(
            new ExportAdminStudioRevenueResult(bytes, $"studio-revenue-{dto.Month}.csv"));
    }

    private static string Csv(string value)
    {
        var safe = value.StartsWith('=') || value.StartsWith('+') || value.StartsWith('-') || value.StartsWith('@')
            ? "'" + value
            : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}
