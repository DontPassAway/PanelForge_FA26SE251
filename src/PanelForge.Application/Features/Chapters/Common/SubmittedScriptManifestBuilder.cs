using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Một phiên bản Bible chương đang dùng: cấp chương (<see cref="PanelId"/> null) hoặc biến thể của một Panel.</summary>
public sealed record ManifestBibleItem(Guid BibleEntryId, string EntryName, Guid? PanelId, Guid RevisionId);

/// <summary>Mục Bible đổi phiên bản giữa lúc gửi duyệt và Gate 1 (null = không có ở phía đó).</summary>
public sealed record ManifestBibleChange(Guid BibleEntryId, string EntryName, Guid? PanelId, Guid? SubmittedRevisionId, Guid? CurrentRevisionId);

/// <summary>Chi tiết 409 Gate 1 khi chuỗi kế thừa Bible đã đổi sau lúc gửi duyệt (D2).</summary>
public sealed record ScriptManifestOutdatedDto(Guid ScriptVersionId, IReadOnlyList<ManifestBibleChange> Changes);

/// <summary>
/// D2: dựng / so <see cref="SubmittedScriptManifest"/>. Đọc cả bản ghi đang theo dõi chưa lưu (<c>Local</c>) vì cast vừa được
/// tính lại trong cùng request (ChapterCastService.RecomputeAsync), giống cách ChapterCastGate đọc.
/// </summary>
internal static class SubmittedScriptManifestBuilder
{
    public static async Task<IReadOnlyList<ManifestBibleItem>> ResolveAsync(
        IPanelForgeDbContext db, Guid chapterId, CancellationToken ct)
    {
        var dbBindings = await db.ChapterBibleBindings.AsNoTracking().Where(b => b.ChapterId == chapterId)
            .Select(b => new { b.BibleEntryId, b.BoundRevisionId }).ToListAsync(ct);
        var bindings = Live(db.ChapterBibleBindings).Where(b => b.ChapterId == chapterId)
            .Select(b => new { b.BibleEntryId, b.BoundRevisionId })
            .Concat(dbBindings).DistinctBy(b => b.BibleEntryId)
            .Where(b => b.BoundRevisionId != null).ToList();

        var pageIds = await db.Pages.AsNoTracking().Where(p => p.ChapterId == chapterId).Select(p => p.Id).ToListAsync(ct);
        var panelIds = (await db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId)).Select(p => p.Id)
            .ToListAsync(ct)).ToHashSet();
        var dbVariants = await db.PanelBibleVariants.AsNoTracking()
            .Where(v => v.PanelId.HasValue && panelIds.Contains(v.PanelId.Value))
            .Select(v => new { v.PanelId, v.BibleEntryId, v.RevisionId }).ToListAsync(ct);
        var variants = Live(db.PanelBibleVariants).Where(v => v.PanelId is { } p && panelIds.Contains(p))
            .Select(v => new { v.PanelId, v.BibleEntryId, v.RevisionId })
            .Concat(dbVariants).DistinctBy(v => (v.PanelId, v.BibleEntryId)).ToList();

        var entryIds = bindings.Select(b => b.BibleEntryId).Concat(variants.Select(v => v.BibleEntryId)).Distinct().ToList();
        var names = Live(db.BibleEntries).Where(e => entryIds.Contains(e.Id)).Select(e => new { e.Id, e.Name })
            .Concat(await db.BibleEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id))
                .Select(e => new { e.Id, e.Name }).ToListAsync(ct))
            .DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.Name);

        return bindings.Select(b => new ManifestBibleItem(b.BibleEntryId, names.GetValueOrDefault(b.BibleEntryId) ?? "", null, b.BoundRevisionId!.Value))
            .Concat(variants.Select(v => new ManifestBibleItem(v.BibleEntryId, names.GetValueOrDefault(v.BibleEntryId) ?? "", v.PanelId, v.RevisionId)))
            .OrderBy(i => i.BibleEntryId).ThenBy(i => i.PanelId ?? Guid.Empty).ToList();
    }

    /// <summary>Băm chỉ các Id (mục, Panel, phiên bản) theo thứ tự ổn định: đổi tên hiển thị không làm lệch manifest.</summary>
    public static string Hash(IEnumerable<ManifestBibleItem> items) =>
        AiContentValidator.Sha256(string.Join('\n', items
            .OrderBy(i => i.BibleEntryId).ThenBy(i => i.PanelId ?? Guid.Empty)
            .Select(i => $"{i.BibleEntryId}|{i.PanelId}|{i.RevisionId}")));

    public static async Task<SubmittedScriptManifest> CreateAsync(
        IPanelForgeDbContext db, Guid chapterId, ScriptVersion version, Guid userId, CancellationToken ct)
    {
        var items = await ResolveAsync(db, chapterId, ct);
        return SubmittedScriptManifest.Create(chapterId, version.Id, version.ContentHash, userId,
            AiJson.Serialize(items), Hash(items));
    }

    public static IReadOnlyList<ManifestBibleItem> Read(SubmittedScriptManifest manifest) =>
        AiJson.Deserialize<List<ManifestBibleItem>>(manifest.BibleManifestJson) ?? [];

    /// <summary>Các mục khác nhau giữa manifest lúc gửi và hiện tại (thêm, bớt, đổi phiên bản).</summary>
    public static IReadOnlyList<ManifestBibleChange> Diff(
        IReadOnlyList<ManifestBibleItem> submitted, IReadOnlyList<ManifestBibleItem> current)
    {
        var before = submitted.ToDictionary(i => (i.BibleEntryId, i.PanelId));
        var after = current.ToDictionary(i => (i.BibleEntryId, i.PanelId));
        return before.Keys.Union(after.Keys)
            .Select(k => (Key: k, Before: before.GetValueOrDefault(k), After: after.GetValueOrDefault(k)))
            .Where(x => x.Before?.RevisionId != x.After?.RevisionId)
            .Select(x => new ManifestBibleChange(x.Key.BibleEntryId, x.After?.EntryName ?? x.Before?.EntryName ?? "",
                x.Key.PanelId, x.Before?.RevisionId, x.After?.RevisionId))
            .OrderBy(c => c.EntryName).ThenBy(c => c.PanelId ?? Guid.Empty).ToList();
    }

    /// <summary>
    /// Các thay đổi chặn Gate 1: phiên bản Editor đã đọc bị đổi hoặc gỡ, hoặc mục đã có lúc gửi nay thêm biến thể Panel.
    /// Mục chưa có phiên bản nào lúc gửi (nhân vật mới chỉ có tên, gửi duyệt không chặn theo Bible) nay có bản đầu tiên
    /// thì không chặn: Editor chưa đọc bản thiết kế nào của mục đó để mà lệch (Kiên chốt 2026-12-11, D2).
    /// </summary>
    public static IReadOnlyList<ManifestBibleChange> OutdatedChanges(
        IReadOnlyList<ManifestBibleItem> submitted, IReadOnlyList<ManifestBibleItem> current)
    {
        var entriesAtSubmit = submitted.Select(i => i.BibleEntryId).ToHashSet();
        return Diff(submitted, current)
            .Where(c => c.SubmittedRevisionId is not null || entriesAtSubmit.Contains(c.BibleEntryId))
            .ToList();
    }

    /// <summary>
    /// D2 / <c>MANIFEST_IN_SYNC</c>: thay đổi chặn giữa manifest lúc gửi bản <paramref name="scriptVersionId"/> và chuỗi kế thừa
    /// hiện hành. Gọi sau khi cast đã tính lại (ChapterCastGate.EvaluateStartAsync). Lần gửi trước khi có manifest: rỗng.
    /// Gate 1 và Kho kịch bản dùng chung để hai nơi không lệch nhau.
    /// </summary>
    public static async Task<IReadOnlyList<ManifestBibleChange>> OutdatedSinceSubmitAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid scriptVersionId, CancellationToken ct)
    {
        var manifest = await db.SubmittedScriptManifests.AsNoTracking()
            .Where(m => m.ChapterId == chapterId && m.ScriptVersionId == scriptVersionId)
            .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        if (manifest is null) return [];

        var current = await ResolveAsync(db, chapterId, ct);
        return Hash(current) == manifest.ManifestHash ? [] : OutdatedChanges(Read(manifest), current);
    }

    // Local null khi DbSet là mock trong test (Add đã ghi thẳng vào nguồn truy vấn)
    private static IEnumerable<T> Live<T>(DbSet<T> set) where T : class => (IEnumerable<T>?)set.Local ?? [];
}
