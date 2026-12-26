using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// BR-34 (REL-05, REL-08): bản đã nghiệm thu của một ấn bản dịch, dùng chung cho xuất file và link xem thử. Hai nơi này lưu id
/// snapshot lúc tạo nên về sau ấn bản mở lại hay nghiệm thu lần nữa cũng không đổi nội dung đã chụp.
/// </summary>
internal static class EditionSnapshot
{
    /// <summary>Snapshot hiện hành của ấn bản <paramref name="languageCode"/>. Null = bản gốc (bỏ trống hoặc "vi").</summary>
    public static async Task<Result<ChapterSnapshot?>> ResolveAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, CancellationToken ct)
    {
        static Result<ChapterSnapshot?> Fail(string m, string c) => Result<ChapterSnapshot?>.Failure(m, c);

        var language = ContentLanguages.Normalize(languageCode);
        if (language is null) return Fail($"Mã ngôn ngữ '{languageCode}' không hợp lệ.", ResultErrorCodes.Validation);
        if (language == ContentLanguages.Original) return Result<ChapterSnapshot?>.Success(null);

        var edition = await db.ChapterEditions.AsNoTracking()
            .FirstOrDefaultAsync(e => e.ChapterId == chapterId && e.LanguageCode == language, ct);
        if (edition is null) return Fail($"Chương chưa có ấn bản '{language}'.", ResultErrorCodes.NotFound);
        if (edition.Status is not (EditionStatus.Approved or EditionStatus.Published))
            return Fail($"Ấn bản '{language}' đang ở trạng thái {edition.Status}, chỉ dùng được khi đã nghiệm thu hoặc phát hành.",
                ResultErrorCodes.Conflict);

        var snapshot = await db.ChapterSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == edition.CurrentSnapshotId, ct);
        if (snapshot is null) return Fail($"Ấn bản '{language}' chưa có bản nghiệm thu (snapshot).", ResultErrorCodes.Conflict);
        if (AiContentValidator.Sha256(snapshot.ManifestJson) != snapshot.ManifestHash)
            return Fail($"Manifest của ấn bản '{language}' không khớp hash đã lưu, không dùng được.", ResultErrorCodes.Conflict);
        return Result<ChapterSnapshot?>.Success(snapshot);
    }

    /// <summary>Ngôn ngữ theo id snapshot, để hiện trong danh sách bản xuất và link xem thử.</summary>
    public static async Task<Dictionary<Guid, string>> LanguagesAsync(
        IPanelForgeDbContext db, IEnumerable<Guid?> snapshotIds, CancellationToken ct)
    {
        var ids = snapshotIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.ChapterSnapshots.AsNoTracking().Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.LanguageCode, ct);
    }

    /// <summary>Artwork tạo nên một trang trong snapshot: ảnh cả trang, hoặc ảnh từng Panel.</summary>
    public static IReadOnlyList<Guid> ArtworkIds(SnapshotPage page) => page.ArtworkReferenceId is { } whole
        ? [whole]
        : page.PanelArtworks?.Select(a => a.ArtworkReferenceId).ToList() ?? [];

    /// <summary>Dựng ảnh trang đúng artwork, khung, version canvas và lớp dịch đã ghim trong <paramref name="snapshot"/>.</summary>
    public static async Task<ExportPageImage?> BuildPageAsync(
        IPanelForgeDbContext db, IAssetStorage storage, IPageRepository pages, IPageLetteringCompositor compositor,
        ChapterSnapshot snapshot, SnapshotManifest manifest, Guid pageId, CancellationToken ct)
    {
        var page = manifest.Pages.FirstOrDefault(p => p.PageId == pageId);
        if (page is null) return null;
        // -1 (trang chưa có event lúc nghiệm thu) để null: PageImageBuilder lấy theo trang đã ghim, tức không vẽ chữ
        return await PageImageBuilder.BuildAsync(db, storage, pages, compositor, pageId, ArtworkIds(page), ct,
            snapshot.LanguageCode, page.CanvasStreamVersion >= 0 ? page.CanvasStreamVersion : null,
            pinned: page, pinnedManifest: manifest, pinnedSnapshotCreatedAtUtc: snapshot.CreatedAt);
    }

    public static SnapshotManifest ReadManifest(ChapterSnapshot snapshot) =>
        AiJson.Deserialize<SnapshotManifest>(snapshot.ManifestJson)
        ?? throw new InvalidOperationException("Manifest của bản nghiệm thu rỗng.");
}
