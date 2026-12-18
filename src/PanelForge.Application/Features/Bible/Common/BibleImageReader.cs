using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Domain.Entities.Bible;

namespace PanelForge.Application.Features.Bible.Common;

/// <summary>
/// Đọc byte ảnh tham chiếu (character sheet / concept) của mục Bible để gửi cho AI. MỘT nơi đọc cho mọi luồng AI dùng ảnh
/// (kiểm ảnh Vision, sinh ảnh panel), nên các luồng không lệch nhau. Nhận: data URL, URL kho Bible của ĐÚNG series
/// (<c>/api/series/{seriesId}/bible/assets/{sha}</c>, dạng mà UploadBibleReferenceImage trả về), hoặc URL chứa id Asset trong kho.
/// Không tải URL ngoài (tránh SSRF). Không đọc được → null.
/// </summary>
public static class BibleImageReader
{
    // Giới hạn kích thước data URL (~5 MB nhị phân ≈ ~6.8 MB base64) để tránh tràn RAM khi giải mã.
    public const int MaxDataUrlLength = 7_000_000;
    /// <summary>
    /// Bản hiệu lực của từng mục tại MỘT panel (BR-15, BIB-11, Q23): bản riêng của Panel (hồi tưởng) → bản Chapter đang gắn →
    /// bản đã khoá mới nhất; ảnh là concept của bản đó, chưa có thì ảnh cấp mục. Kiểm ảnh và sinh ảnh cùng gọi hàm này nên
    /// AI vẽ theo đúng ảnh mà Vision sẽ dùng để chấm. <paramref name="entries"/> phải đã Include(Revisions).
    /// </summary>
    public static async Task<Dictionary<Guid, (BibleEntryRevision? Revision, string? Url)>> PickSheetsAsync(
        IPanelForgeDbContext db, Guid panelId, Guid chapterId, IReadOnlyCollection<BibleEntry> entries, CancellationToken ct, bool requireCanon = false)
    {
        var ids = entries.Select(e => e.Id).ToList();
        var panelVariants = await db.PanelBibleVariants.AsNoTracking()
            .Where(v => v.PanelId == panelId && ids.Contains(v.BibleEntryId))
            .ToDictionaryAsync(v => v.BibleEntryId, v => v.RevisionId, ct);
        var chapterBindings = await db.ChapterBibleBindings.AsNoTracking()
            .Where(b => b.ChapterId == chapterId && ids.Contains(b.BibleEntryId) && b.BoundRevisionId != null)
            .ToDictionaryAsync(b => b.BibleEntryId, b => b.BoundRevisionId!.Value, ct);

        return entries.ToDictionary(e => e.Id, e =>
        {
            var effectiveId = panelVariants.TryGetValue(e.Id, out var variantId) ? variantId
                : chapterBindings.TryGetValue(e.Id, out var boundId) ? boundId : (Guid?)null;
            if (requireCanon)
            {
                var selected = effectiveId.HasValue ? e.Revisions.FirstOrDefault(r => r.Id == effectiveId)
                    : e.GetDefaultVariantRevision(canonOnly: true) ?? e.GetDefaultVariantRevision();
                return (selected, selected is { IsLocked: true } && !string.IsNullOrWhiteSpace(selected.ConceptImageUrl)
                    ? selected.ConceptImageUrl : null);
            }
            // Chưa gắn bản: dùng Canon của biến thể mặc định như AiSnapshotBuilder / ChapterCastInheritanceResolver (Q23),
            // không lấy bản khoá số lớn nhất của biến thể bất kỳ (vd "Lúc nhỏ") làm ảnh tham chiếu
            var revision = e.Revisions.FirstOrDefault(r => r.Id == effectiveId)
                ?? (e.GetDefaultVariantRevision(canonOnly: true) is { IsLocked: true } defaultCanon ? defaultCanon : null)
                ?? e.Revisions.Where(r => r.LockedAt != null).OrderByDescending(r => r.VersionNumber).FirstOrDefault();
            var url = string.IsNullOrWhiteSpace(revision?.ConceptImageUrl) ? e.ReferenceImageUrl : revision.ConceptImageUrl;
            return (revision, url);
        });
    }

    public static async Task<byte[]?> ReadAsync(
        IPanelForgeDbContext db, IAssetStorage storage, Guid seriesId, string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();

        if (url.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
        {
            if (url.Length > MaxDataUrlLength) return null;
            return url.IndexOf(',') is var i and >= 0 ? TryDecode(url[(i + 1)..]) : null;
        }

        var (inStore, sha) = UploadBibleReferenceImageCommandHandler.ParseStoreUrl(seriesId, url);
        if (inStore)
            return sha is null ? null : await ReadKeyAsync(storage, UploadBibleReferenceImageCommandHandler.StorageKey(seriesId, sha), ct);

        // URL kho Bible của series khác chứa id series (GUID) chứ không phải id Asset: không khớp Asset nào nên không đọc được.
        foreach (var part in url.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Guid.TryParse(part, out var assetId)) continue;
            // Chỉ Asset của cùng studio với series: id Asset lộ ra ở studio khác không được biến thành ảnh tham chiếu ở đây.
            var key = await db.Assets.AsNoTracking()
                .Where(a => a.Id == assetId && db.Series.Any(s => s.Id == seriesId && s.WorkspaceId == a.WorkspaceId))
                .Select(a => a.StorageKey).FirstOrDefaultAsync(ct);
            if (key is not null) return await ReadKeyAsync(storage, key, ct);
        }
        return null;
    }

    private static async Task<byte[]?> ReadKeyAsync(IAssetStorage storage, string key, CancellationToken ct)
    {
        await using var stream = await storage.OpenReadAsync(key, ct);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }

    private static byte[]? TryDecode(string b64)
    {
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
    }
}
