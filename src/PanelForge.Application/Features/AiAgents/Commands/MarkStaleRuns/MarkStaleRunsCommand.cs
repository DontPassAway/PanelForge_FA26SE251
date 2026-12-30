using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Commands.MarkStaleRuns;

/// <summary>
/// Cơ chế xác định cho run dở khi AI service chết/khởi động lại: run Queued/Running không có hoạt động quá
/// RunStaleAfterSeconds → Interrupted. Không có resume: người dùng chạy lại workflow (các step đã lưu vẫn xem được).
/// </summary>
public sealed record MarkStaleRunsCommand : IRequest<int>;

public sealed class MarkStaleRunsCommandHandler : IRequestHandler<MarkStaleRunsCommand, int>
{
    private readonly IPanelForgeDbContext _db;
    private readonly AiAgentSettings _settings;
    private readonly IAiStreamPublisher? _streamPublisher;

    public MarkStaleRunsCommandHandler(IPanelForgeDbContext db, AiAgentSettings settings, IAiStreamPublisher? streamPublisher = null)
    {
        _db = db;
        _settings = settings;
        _streamPublisher = streamPublisher;
    }

    public async Task<int> Handle(MarkStaleRunsCommand request, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-_settings.RunStaleAfterSeconds);
        var stale = await _db.AiWorkflowRuns
            .Where(r => (r.Status == AiRunStatus.Queued || r.Status == AiRunStatus.Running) && r.LastActivityAtUtc < cutoff)
            .ToListAsync(ct);
        foreach (var run in stale)
            run.MarkInterrupted($"AI service không còn báo hoạt động quá {_settings.RunStaleAfterSeconds}s (đã dừng hoặc khởi động lại). Chạy lại workflow.");

        // OPS-03: trả token đã giữ chỗ mà run chưa kịp chốt, trong cùng lần lưu (xung đột xmin → lần quét sau làm lại).
        var held = stale.Where(r => r.ReservedTokens > 0).ToList();
        if (held.Count > 0)
        {
            var workspaceIds = held.Select(r => r.WorkspaceId).Distinct().ToList();
            var configs = await _db.WorkspaceAiConfigs.Where(c => workspaceIds.Contains(c.WorkspaceId)).ToListAsync(ct);
            // Studio dùng kho token chung: phần giữ chỗ cũng nằm ở kho của chủ Studio (2026-12-09)
            var owners = await _db.StudioWorkspaces.AsNoTracking().Where(w => workspaceIds.Contains(w.Id))
                .Select(w => new { w.Id, w.OwnerId }).ToDictionaryAsync(w => w.Id, w => w.OwnerId, ct);
            var ownerIds = owners.Values.Distinct().ToList();
            var pools = await _db.StudioResourcePools.Where(p => ownerIds.Contains(p.OwnerId) && !p.IsDeleted).ToListAsync(ct);
            foreach (var run in held)
            {
                var tokens = run.TakeReservation();
                var config = configs.FirstOrDefault(c => c.WorkspaceId == run.WorkspaceId);
                // Giữ chỗ của tháng trước đã mất khi bộ đếm tháng về 0, trả tiếp là trừ nhầm vào tháng này
                if (config is not null && (config.IsPrepaidTokenBudget || AiMonth.IsSameMonth(run.CreatedAt, DateTime.UtcNow)))
                    config.SettleReservedTokens(tokens, 0);
                if (config is { IsPrepaidTokenBudget: true } && owners.TryGetValue(run.WorkspaceId, out var ownerId))
                    pools.FirstOrDefault(p => p.OwnerId == ownerId)?.SettleTokens(tokens, 0);
            }
        }
        if (stale.Count > 0)
        {
            await _db.SaveChangesAsync(ct);
            if (_streamPublisher is not null)
            {
                foreach (var run in stale)
                {
                    try
                    {
                        await _streamPublisher.PublishRunStatusChangedAsync(run.Id, run.Status.ToString(), run.ErrorCode, run.ErrorMessage, ct);
                    }
                    catch
                    {
                        // Không để lỗi broadcast làm hỏng tác vụ dọn run treo
                    }
                }
            }
        }
        return stale.Count;
    }
}