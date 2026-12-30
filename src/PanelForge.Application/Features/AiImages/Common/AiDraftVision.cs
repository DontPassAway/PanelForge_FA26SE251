using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>So ảnh nháp AI với thiết kế của đúng các mục và bản Bible đã dùng để sinh. Dùng chung cho nút kiểm tay và tự kiểm (TASK-453).</summary>
internal static class AiDraftVision
{
    public const decimal Threshold = ConsistencyChecker.DefaultVisualSimilarityThreshold;
    /// <summary>Trần riêng cho Vision: mỗi mục là một lượt gọi AI nên giữ tối đa 3, tách khỏi trần sheet sinh ảnh (TASK-451).</summary>
    public const int MaxReferences = 3;
    /// <summary>Mức một lượt so ảnh khi Studio chưa có lịch sử (đo thật khoảng 3.500 token).</summary>
    public const long DefaultTokensPerCheck = 3500;
    private const int HistorySize = 10;

    /// <summary>Ước tính token tự kiểm một trang: số mục sẽ được so nhân mức trung bình các lượt gần nhất của Studio.</summary>
    public static async Task<long> EstimateTokensAsync(IPanelForgeDbContext db, Guid workspaceId, IReadOnlyList<PageSheet> sheets, CancellationToken ct)
    {
        // ponytail: mục có hai biến thể bị bỏ qua như CompareAsync; trang hơn 3 mục thì số này có thể cao hơn thực tế một lượt
        var checks = Math.Min(MaxReferences, sheets.GroupBy(s => s.Source.EntryId)
            .Count(g => g.Select(s => s.Source.RevisionId).OfType<Guid>().Distinct().Count() <= 1));
        if (checks == 0) return 0;
        var history = await db.AiUsageRecords.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.Feature == ConsistencyChecker.ImageCheckFeature
                        && r.Status == AiUsageStatus.Succeeded && r.TotalTokens > 0)
            .OrderByDescending(r => r.OccurredAtUtc).ThenByDescending(r => r.Id)
            .Take(HistorySize).Select(r => r.TotalTokens).ToListAsync(ct);
        return checks * (history.Count == 0 ? DefaultTokensPerCheck : (long)Math.Ceiling(history.Average(t => (decimal)t)));
    }

    /// <summary>Mỗi mục là một lượt gọi Vision. Kết quả được thêm dần vào <paramref name="results"/>, nên lỗi giữa chừng không mất phần đã chấm.</summary>
    public static async Task CompareAsync(IPanelForgeDbContext db, IAssetStorage storage, IImageConsistencyService vision,
        AiImageDraft draft, Guid chapterId, Guid userId, byte[] artwork, string artworkMime, List<ImageConsistencyResultDto> results,
        CancellationToken ct)
    {
        var entryIds = JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson) ?? [];
        var revisionIds = JsonSerializer.Deserialize<List<Guid>>(draft.BibleRevisionIdsJson) ?? [];
        var entries = await db.BibleEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Name, e.Category, e.ReferenceImageUrl }).ToListAsync(ct);
        var revisions = await db.BibleEntryRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id))
            .Select(r => new { r.BibleEntryId, r.VersionNumber, r.ConceptImageUrl }).ToListAsync(ct);
        var wholePage = draft.PanelId is null;

        // Giữ trần riêng cho Vision (tối đa 3 mục); vượt trần thì ưu tiên nhân vật
        foreach (var entry in entries.OrderBy(e => e.Category).ThenBy(e => entryIds.IndexOf(e.Id)).Take(MaxReferences))
        {
            var used = revisions.Where(r => r.BibleEntryId == entry.Id).ToList();
            // ponytail: một mục có hai biến thể trên cùng trang (đổi trang phục) thì so cả trang với một biến thể sẽ báo lệch oan, nên bỏ qua.
            // Muốn kiểm được thì cắt ảnh theo từng khung.
            if (wholePage && used.Count > 1) continue;
            var revision = used.FirstOrDefault();
            var url = string.IsNullOrWhiteSpace(revision?.ConceptImageUrl) ? entry.ReferenceImageUrl : revision.ConceptImageUrl;
            var sheet = await BibleImageReader.ReadAsync(db, storage, draft.SeriesId, url, ct);
            var sheetMime = sheet is { Length: > 0 } ? AssetRules.DetectImageContentType(sheet) : null;
            if (sheetMime is null) continue;
            results.Add(await vision.CompareImagesAsync(new ImageConsistencyInput(
                PanelId: draft.PanelId ?? Guid.Empty, RevisionRef: $"ai-draft:{draft.Id}", AssetReferenceId: null, WorkspaceId: draft.WorkspaceId,
                ChapterId: chapterId, CharacterName: entry.Name, CharacterId: entry.Id, CharacterVersion: revision?.VersionNumber ?? 1,
                CharacterSheetBytes: sheet!, CharacterSheetMimeType: sheetMime, ArtworkBytes: artwork, ArtworkMimeType: artworkMime,
                Threshold: Threshold, UserId: userId, IsLatestArtwork: false, Category: entry.Category, RecordFinding: false,
                Monochrome: AiImageDraftRules.MustBeMonochrome(draft.Kind, draft.Tool, draft.PromptTemplate), WholePage: wholePage), ct));
        }
    }

    public static async Task<byte[]?> ReadAsync(IAssetStorage storage, string storageKey, CancellationToken ct)
    {
        await using var stream = await storage.OpenReadAsync(storageKey, ct);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}
