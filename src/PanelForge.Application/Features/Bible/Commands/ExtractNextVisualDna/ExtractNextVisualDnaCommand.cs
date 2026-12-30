using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.ExtractNextVisualDna;

/// <summary>
/// TASK-452, chạy trong worker: lấy MỘT ảnh Concept chưa rút của Series đang bật AI sinh ảnh, nhờ Vision mô tả ngoại hình rồi lưu vào
/// <c>BibleEntryRevision.VisualDna</c>. Trả false khi không còn việc. Lỗi thì để trống, prompt sinh ảnh dùng Description như trước.
/// </summary>
public sealed record ExtractNextVisualDnaCommand : IRequest<bool>;

public sealed class ExtractNextVisualDnaCommandHandler(
    IPanelForgeDbContext db,
    IAssetStorage storage,
    IAiKeyProtector keyProtector,
    IAiUsageService usage,
    IAiClient ai,
    AiAgentSettings settings,
    ILogger<ExtractNextVisualDnaCommandHandler> logger) : IRequestHandler<ExtractNextVisualDnaCommand, bool>
{
    public const string Feature = "Bible.VisualDna";

    public async Task<bool> Handle(ExtractNextVisualDnaCommand cmd, CancellationToken ct)
    {
        var job = await (
            from r in db.BibleEntryRevisions.AsNoTracking()
            join e in db.BibleEntries.AsNoTracking() on r.BibleEntryId equals e.Id
            join b in db.SeriesBibles.AsNoTracking() on e.SeriesBibleId equals b.Id
            join s in db.Series.AsNoTracking() on b.SeriesId equals s.Id
            where r.CurrentConceptEventId != null && r.VisualDnaConceptEventId != r.CurrentConceptEventId
                && r.ConceptImageUrl != null && s.AiEnabled && s.AiImageLevel != AiImageLevel.Off
                && (e.Category == BibleEntryCategory.Character || e.Category == BibleEntryCategory.Location
                    || e.Category == BibleEntryCategory.Prop)
            orderby r.CreatedAt
            select new { r.Id, EventId = r.CurrentConceptEventId!.Value, Url = r.ConceptImageUrl!, e.Category, e.Name, SeriesId = s.Id, s.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (job is null) return false;

        // Nhận việc trước khi gọi AI: worker khác hoặc lần nộp ảnh chen ngang sẽ đụng xmin, nên một ảnh không bị gọi hai lần.
        // ponytail: hết quota / AI service tắt đúng lúc này cũng coi như đã rút; cần thì thêm nút "rút lại".
        // Phải xét lại "chưa ai nhận": worker khác có thể nhận xong ngay giữa câu tìm việc ở trên và câu đọc này, khi đó xmin không báo xung đột.
        var claimed = await db.BibleEntryRevisions.FirstOrDefaultAsync(r => r.Id == job.Id && r.CurrentConceptEventId == job.EventId
            && r.VisualDnaConceptEventId != job.EventId, ct);
        if (claimed is null) return true;
        claimed.ClaimVisualDna();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.DiscardChanges(); return true; }

        string? dna;
        try { dna = await ExtractAsync(job.WorkspaceId, job.SeriesId, job.Url, job.Category, job.Name, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Không rút được Visual DNA cho bản Bible {RevisionId}", job.Id);
            return true;
        }
        if (dna is null) return true;

        // Trong lúc chờ AI, Editor có thể vừa khoá Canon: đọc lại rồi ghi. Ảnh đã được nộp lại thì SetVisualDna bỏ kết quả này.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var entry = db.BibleEntryRevisions.Entry(claimed);
            await entry.ReloadAsync(ct);
            if (entry.State == EntityState.Detached || !claimed.SetVisualDna(job.EventId, dna)) return true;
            try { await db.SaveChangesAsync(ct); return true; }
            catch (DbUpdateConcurrencyException) { }
        }
        db.DiscardChanges();
        return true;
    }

    private async Task<string?> ExtractAsync(Guid workspaceId, Guid seriesId, string url, BibleEntryCategory category, string name, CancellationToken ct)
    {
        var bytes = await BibleImageReader.ReadAsync(db, storage, seriesId, url, ct);
        if (bytes is not { Length: > 0 } || AssetRules.DetectImageContentType(bytes) is not { } mime) return null;

        // Cùng cổng với mọi tính năng AI: Studio bật AI, còn quota, tính một lượt gọi
        if (!(await usage.CheckAvailabilityAsync(workspaceId, ct)).IsAvailable) return null;
        var route = await AiRoutes.ResolveAsync(db, keyProtector, AiCapability.Text, ct);
        if (!route.IsSuccess) return null;
        var reserved = settings.VisionReservedTokens;
        var reservedAt = DateTime.UtcNow;
        if (!(await usage.TryStartRequestAsync(workspaceId, reserved, ct)).IsAvailable) return null;

        var primary = route.Value!.Primary;
        VisualDnaResponse response;
        try
        {
            response = await ai.ExtractVisualDnaAsync(new VisualDnaRequest(primary.Provider, primary.TextModel, primary.ApiKey,
                category.ToString(), name, new ImageReference("concept", mime, Convert.ToBase64String(bytes)), AccountId: primary.AccountId,
                Fallback: route.Value.Fallback?.TextEndpoint()), ct);
        }
        catch
        {
            // Worker dừng giữa chừng: không có kết quả để chốt nên trả hết phần giữ chỗ
            await usage.ReleaseReservedTokensAsync(workspaceId, reserved, CancellationToken.None, reservedAt);
            throw;
        }
        var answered = route.Value.Answered(response.IsFallbackUsed);
        await usage.RecordAsync(new AiUsageEntry(workspaceId, Feature,
            response.Succeeded ? AiUsageStatus.Succeeded
                : response.ErrorCode is "AI_UNAVAILABLE" or "PROVIDER_UNAVAILABLE" ? AiUsageStatus.ProviderUnavailable : AiUsageStatus.Failed,
            Model: response.Model, PromptTokens: response.PromptTokens ?? 0, CompletionTokens: response.CompletionTokens ?? 0,
            ErrorMessage: response.ErrorMessage, DurationMs: (int)(response.CompletedAtUtc - response.StartedAtUtc).TotalMilliseconds,
            Provider: answered.Provider, CredentialId: answered.CredentialId, Capability: AiCapability.Text,
            IsFallback: answered.IsRouteFallback, ReservedTokens: reserved, ReservedAtUtc: reservedAt), CancellationToken.None);
        if (AiAlerts.PrimaryRejected(response.ErrorCode, answered.IsRouteFallback, response.PrimaryAuthFailed))
            await AiAlerts.PrimaryRejectedAsync(db, AiCapability.Text, ct);
        return response.Succeeded ? response.VisualDna : null;
    }
}
