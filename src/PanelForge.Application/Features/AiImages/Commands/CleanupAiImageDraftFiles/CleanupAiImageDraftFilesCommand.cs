using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CleanupAiImageDraftFiles;

/// <summary>
/// Dọn file ảnh của nháp AI đã bỏ / lỗi quá <see cref="AiAgentSettings.ImageDraftRetentionDays"/> ngày (KE_HOACH_AI_SINH_ANH mục 10
/// "vòng đời bản nháp", TASK-425.23). Asset dùng chung theo hash (BR-13), nên chỉ xoá khi không còn chỗ nào dùng: không AssetReference
/// (version artwork, cũng là khoá ngoại Restrict), không nháp nào khác cùng hash còn sống hoặc mới bỏ trong thời hạn, không đề xuất
/// thumbnail AI nào mang hash đó. Bản ghi ai_image_drafts giữ nguyên (truy vết); xem ảnh của nháp đã dọn trả 404.
/// Trả số file đã xoá. Mỗi lần chạy tối đa <see cref="BatchSize"/> Asset.
/// </summary>
public sealed record CleanupAiImageDraftFilesCommand(DateTime? NowUtc = null) : IRequest<int>
{
    public const int BatchSize = 100;
}

public sealed class CleanupAiImageDraftFilesCommandHandler : IRequestHandler<CleanupAiImageDraftFilesCommand, int>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly AiAgentSettings _settings;
    private readonly ILogger<CleanupAiImageDraftFilesCommandHandler> _logger;

    public CleanupAiImageDraftFilesCommandHandler(IPanelForgeDbContext db, IAssetStorage storage, AiAgentSettings settings,
        ILogger<CleanupAiImageDraftFilesCommandHandler> logger)
    {
        _db = db;
        _storage = storage;
        _settings = settings;
        _logger = logger;
    }

    public async Task<int> Handle(CleanupAiImageDraftFilesCommand cmd, CancellationToken ct)
    {
        if (_settings.ImageDraftRetentionDays <= 0) return 0;
        var now = cmd.NowUtc ?? DateTime.UtcNow;
        var cutoff = now.AddDays(-_settings.ImageDraftRetentionDays);

        // Nháp "hết hạn": đã bỏ / lỗi trước mốc cắt; nháp gắn chương chỉ dọn sau khi chương đã phát hành
        // (và đã qua thời điểm hẹn phát hành nếu có). Nháp Model Sheet (ChapterId == null) giữ luật cũ.
        var expiredAssetIds = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.AssetId != null
                        && (d.Status == AiImageDraftStatus.Discarded || d.Status == AiImageDraftStatus.Failed)
                        && (d.DecidedAt ?? d.CompletedAt ?? d.CreatedAt) < cutoff
                        && (d.ChapterId == null || _db.Chapters.Any(c =>
                            c.Id == d.ChapterId
                            && c.Status == ChapterStatus.HandedOffAndPublished
                            && (c.PublishedAt == null || c.PublishedAt <= now))))
            .Select(d => d.AssetId!.Value).Distinct().Take(CleanupAiImageDraftFilesCommand.BatchSize).ToListAsync(ct);
        if (expiredAssetIds.Count == 0) return 0;

        var assets = await _db.Assets.Where(a => expiredAssetIds.Contains(a.Id)).ToListAsync(ct);
        var deletable = new List<PanelForge.Domain.Entities.Assets.Asset>();
        foreach (var asset in assets)
        {
            if (await _db.AssetReferences.AsNoTracking().AnyAsync(r => r.AssetId == asset.Id, ct)) continue;
            // Mọi nháp khác cùng hash còn sống, mới bỏ, hoặc thuộc chương chưa phát hành giữ file lại
            if (await _db.AiImageDrafts.AsNoTracking().AnyAsync(d =>
                    d.WorkspaceId == asset.WorkspaceId && d.Sha256 == asset.Sha256
                    && !((d.Status == AiImageDraftStatus.Discarded || d.Status == AiImageDraftStatus.Failed)
                         && (d.DecidedAt ?? d.CompletedAt ?? d.CreatedAt) < cutoff
                         && (d.ChapterId == null || _db.Chapters.Any(c =>
                             c.Id == d.ChapterId
                             && c.Status == ChapterStatus.HandedOffAndPublished
                             && (c.PublishedAt == null || c.PublishedAt <= now)))), ct)) continue;
            // Thumbnail AI (RunThumbnail) ghi asset trong payload JSON của đề xuất, không có cột riêng.
            // ponytail: so chuỗi trên PayloadJson; thêm cột AssetId cho AiSuggestion nếu bảng lớn
            if (await _db.AiSuggestions.AsNoTracking().AnyAsync(s => s.PayloadJson.Contains(asset.Sha256), ct)) continue;
            deletable.Add(asset);
        }
        if (deletable.Count == 0) return 0;

        var workspaceIds = deletable.Select(a => a.WorkspaceId).Distinct().ToList();
        var workspaces = await _db.StudioWorkspaces.Where(w => workspaceIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);
        foreach (var asset in deletable)
        {
            workspaces.GetValueOrDefault(asset.WorkspaceId)?.ReleaseStorage(asset.SizeBytes);
            _db.Assets.Remove(asset);
        }
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Vừa có version mới trỏ tới một Asset (khoá ngoại Restrict) hoặc quota Workspace vừa đổi: bỏ lượt này, chạy lại chu kỳ sau
            _logger.LogWarning(ex, "Dọn ảnh nháp AI: bỏ lượt vì dữ liệu vừa đổi.");
            return 0;
        }

        // Xoá file SAU khi DB đã bỏ Asset: lỗi ở đây chỉ để lại file mồ côi (vô hại, Admin dọn được qua OPS-22).
        // Khoá theo nội dung: nếu ngay lúc này có Asset mới cùng hash (cùng khoá) thì giữ file
        var deleted = 0;
        foreach (var asset in deletable)
        {
            if (await _db.Assets.AsNoTracking().AnyAsync(a => a.StorageKey == asset.StorageKey, ct)) continue;
            try
            {
                await _storage.DeleteAsync(asset.StorageKey, ct);
                deleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Dọn ảnh nháp AI: không xoá được file {StorageKey}; để lại file mồ côi.", asset.StorageKey);
            }
        }
        return deleted;
    }
}
