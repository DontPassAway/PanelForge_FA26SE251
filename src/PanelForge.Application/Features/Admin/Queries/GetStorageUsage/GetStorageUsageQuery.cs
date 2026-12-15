using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.Admin.Queries.GetStorageUsage;

public sealed record StorageUsageWorkspaceRowDto(
    Guid WorkspaceId,
    string WorkspaceName,
    long R2Bytes,
    long DbBytes,
    long OrphanBytes,
    long DiffBytes);

public sealed record StorageUsageDto(
    DateTime? MeasuredAtUtc,
    long TotalBytes,
    int ObjectCount,
    long OrphanBytes,
    long UnattributedBytes,
    string? LastError,
    bool IsRefreshing,
    IReadOnlyList<StorageUsageWorkspaceRowDto> Workspaces);

public sealed record GetStorageUsageQuery : IRequest<Result<StorageUsageDto>>;

public sealed class GetStorageUsageQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetStorageUsageQuery, Result<StorageUsageDto>>
{
    public async Task<Result<StorageUsageDto>> Handle(GetStorageUsageQuery request, CancellationToken ct)
    {
        var latest = await db.StorageUsageSnapshots.AsNoTracking()
            .OrderByDescending(s => s.MeasuredAtUtc)
            .FirstOrDefaultAsync(ct);

        if (latest is null)
        {
            return Result<StorageUsageDto>.Success(new StorageUsageDto(
                null, 0, 0, 0, 0, null, RefreshStorageUsageCommandHandler.IsRunning, []));
        }

        var rows = JsonSerializer.Deserialize<List<StorageUsageWorkspaceRowDto>>(latest.WorkspaceBreakdownJson) ?? [];
        return Result<StorageUsageDto>.Success(new StorageUsageDto(
            latest.MeasuredAtUtc,
            latest.TotalBytes,
            latest.ObjectCount,
            latest.OrphanBytes,
            latest.UnattributedBytes,
            latest.LastError,
            RefreshStorageUsageCommandHandler.IsRunning,
            rows));
    }
}

public sealed record RefreshStorageUsageCommand : IRequest<Result<StorageUsageDto>>;

public sealed class RefreshStorageUsageCommandHandler(IPanelForgeDbContext db, IAssetStorage storage)
    : IRequestHandler<RefreshStorageUsageCommand, Result<StorageUsageDto>>
{
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);
    public static bool IsRunning => RefreshGate.CurrentCount == 0;

    public async Task<Result<StorageUsageDto>> Handle(RefreshStorageUsageCommand command, CancellationToken ct)
    {
        if (!await RefreshGate.WaitAsync(0, ct))
            return Result<StorageUsageDto>.Failure("Đang đo dung lượng R2, vui lòng chờ hoàn tất.", ResultErrorCodes.Conflict);

        try
        {
            var scan = await StorageScan.RunAsync(db, storage, ct);
            var rows = scan.Workspaces.Select(w =>
            {
                var t = scan.Rows[w.Id];
                var r2Total = t.Computed + t.OrphanBytes;
                return new StorageUsageWorkspaceRowDto(
                    w.Id,
                    w.Name,
                    r2Total,
                    w.UsedStorageBytes,
                    t.OrphanBytes,
                    r2Total - w.UsedStorageBytes);
            }).OrderByDescending(r => r.R2Bytes).ToList();

            var now = DateTime.UtcNow;
            var orphanBytes = rows.Sum(r => r.OrphanBytes);
            var snapshot = StorageUsageSnapshot.Create(
                now,
                scan.ScannedBytes,
                scan.ScannedFiles,
                orphanBytes,
                scan.UnattributedBytes,
                JsonSerializer.Serialize(rows));

            db.StorageUsageSnapshots.Add(snapshot);
            await db.SaveChangesAsync(ct);

            return Result<StorageUsageDto>.Success(new StorageUsageDto(
                now, snapshot.TotalBytes, snapshot.ObjectCount, snapshot.OrphanBytes,
                snapshot.UnattributedBytes, null, false, rows));
        }
        catch (Exception ex)
        {
            var latest = await db.StorageUsageSnapshots
                .OrderByDescending(s => s.MeasuredAtUtc)
                .FirstOrDefaultAsync(ct);
            if (latest is not null)
            {
                latest.RecordError(ex.Message);
                await db.SaveChangesAsync(ct);
            }
            return Result<StorageUsageDto>.Failure($"Không đo được dung lượng R2: {ex.Message}");
        }
        finally
        {
            RefreshGate.Release();
        }
    }
}
