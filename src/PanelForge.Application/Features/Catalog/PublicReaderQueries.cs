using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Chapters.Commands.SetChapterCover;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Queries.GetSeriesCover;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Catalog;

// Họp tuần 5: Reader đọc nội dung theo lịch phát hành. Chỉ chương Published đã đến giờ (PublishedAt <= now) mới đọc được;
// ngoài ra trả 404 như chương không tồn tại để không lộ nội dung đang sản xuất hay đã lên lịch.

/// <param name="ImageUrl">Đường dẫn tương đối tới ảnh trang; null nếu trang chưa có artwork.</param>
/// <param name="IsLocked">Trang nằm sau paywall: thuộc chương trả phí và không phải trang xem trước.</param>
/// <param name="IsUnlocked">Người xem đã có quyền xem trang; false thì <paramref name="ImageUrl"/> luôn null (server không lộ ảnh).
/// Mở bằng cách mua cả chương (không bán trang lẻ).</param>
/// <param name="IsPreview">Trang xem trước của chương trả phí (ai cũng xem được).</param>
public sealed record PublicPageDto(
    Guid Id,
    int PageNumber,
    string? ImageUrl,
    bool IsLocked = false,
    bool IsUnlocked = true,
    bool IsPreview = false);

/// <summary>Một bản ngôn ngữ đã phát hành của chương: giá mở khóa (chương trả phí) và người xem đã có quyền đọc chưa.</summary>
public sealed record PublicChapterLanguageDto(string Language, decimal PriceVnd, bool IsUnlocked);

/// <summary>Công đoạn có AI của bản đã phát hành hiển thị cho độc giả (chỉ mã và tên công đoạn, không lộ model/prompt/người).</summary>
public sealed record PublicAiStageDto(string Slug, string Name);

/// <param name="AiStages">Danh sách công đoạn có AI của bản đã phát hành; <c>null</c> = không rõ (FE ẩn nhãn), rỗng = đã xét và không có AI.</summary>
/// <param name="TranslationAiAssisted"><c>true</c> khi bản ngôn ngữ đang đọc dùng gợi ý dịch AI đã chấp nhận; <c>null</c> = không rõ.</summary>
public sealed record PublicChapterReadDto(
    Guid Id,
    Guid SeriesId,
    string SeriesTitle,
    ReadingDirection ReadingDirection,
    decimal ChapterNumber,
    string? Title,
    DateTime? PublishedAt,
    IReadOnlyList<PublicPageDto> Pages,
    string? CoverUrl = null,
    bool IsLocked = false,
    decimal PriceVnd = 0m,
    bool IsUnlocked = true,
    bool IsFree = true,
    string Language = ContentLanguages.Original,
    IReadOnlyList<PublicChapterLanguageDto>? Languages = null,
    ReaderLayout ReaderLayout = ReaderLayout.Paged,
    IReadOnlyList<PublicAiStageDto>? AiStages = null,
    bool? TranslationAiAssisted = null);

// ─── Chapter + danh sách trang ────────────────────────────────────────────────

/// <param name="Language">Bản ngôn ngữ muốn đọc (vi/en/ja); null = bản gốc.</param>
public sealed record GetPublicChapterQuery(Guid ChapterId, string? Language = null) : IRequest<Result<PublicChapterReadDto>>;

public sealed class GetPublicChapterQueryHandler : IRequestHandler<GetPublicChapterQuery, Result<PublicChapterReadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly ICurrentUserService _currentUser;

    public GetPublicChapterQueryHandler(IPanelForgeDbContext db, ICurrentUserService currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public static string PageImageUrl(Guid chapterId, Guid pageId, string language) =>
        language == ContentLanguages.Original
            ? $"/api/catalog/chapters/{chapterId}/pages/{pageId}/image"
            : $"/api/catalog/chapters/{chapterId}/pages/{pageId}/image?lang={language}";

    public async Task<Result<PublicChapterReadDto>> Handle(GetPublicChapterQuery q, CancellationToken ct)
    {
        var language = ContentLanguages.Normalize(q.Language);
        if (language is null)
            return Result<PublicChapterReadDto>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation);

        var now = DateTime.UtcNow;
        var chapter = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == q.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => new
            {
                c.Id, c.SeriesId, SeriesTitle = c.Series.Title, c.Series.ReadingDirection, c.Series.ReaderLayout,
                c.ChapterNumber, c.Title, c.PublishedAt, c.CoverImageSha256,
                c.Series.WorkspaceId
            })
            .FirstOrDefaultAsync(ct);
        if (chapter is null) return NotFound();

        var userId = _currentUser.UserId;
        var available = await ChapterReadAccess.AvailableLanguagesAsync(_db, chapter.Id, ct, now);
        if (!available.Contains(language))
            return Result<PublicChapterReadDto>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);

        // BR-33: loại/giá/N theo từng ấn bản ngôn ngữ; mua ngôn ngữ nào mở đúng ngôn ngữ đó.
        var languages = new List<PublicChapterLanguageDto>();
        foreach (var lang in available)
        {
            var langTerms = await ChapterReadAccess.EditionTermsAsync(_db, chapter.Id, lang, ct);
            var unlocked = await ChapterReadAccess.CanReadAsync(
                _db, userId, chapter.Id, chapter.WorkspaceId, langTerms.IsLocked, ct, lang);
            languages.Add(new PublicChapterLanguageDto(lang, langTerms.IsPaid ? langTerms.PriceVnd : 0m, unlocked));
        }

        // Ấn bản trả phí chưa mua: vẫn trả danh sách trang, nhưng chỉ N trang đầu có ảnh.
        var current = languages.First(l => l.Language == language);
        var terms = await ChapterReadAccess.EditionTermsAsync(_db, chapter.Id, language, ct);

        var hasImage = (await _db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == chapter.Id && _db.AssetReferences.Any(r => r.PageId == p.Id))
            .Select(p => p.Id).ToListAsync(ct)).ToHashSet();

        // Trang ngoài N trang đầu của ấn bản (chưa mua): không trả đường dẫn ảnh (ảnh cũng 403).
        var previews = await ChapterReadAccess.ResolvePreviewPagesAsync(_db, chapter.Id, language, ct);

        // Nhãn AI đọc theo đúng snapshot gắn trên ChapterEditions.CurrentSnapshotId (không đọc Marten trên API công khai).
        var snapshot = _db.ChapterEditions is null || _db.ChapterSnapshots is null
            ? null
            : await (
                from e in _db.ChapterEditions.AsNoTracking()
                where e.ChapterId == chapter.Id && e.LanguageCode == language && e.CurrentSnapshotId != null
                join s in _db.ChapterSnapshots.AsNoTracking() on e.CurrentSnapshotId equals s.Id
                select new { s.ManifestJson, s.CreatedAt }).FirstOrDefaultAsync(ct);

        IReadOnlyList<PublicAiStageDto>? aiStages = null;
        bool? translationAiAssisted = null;
        if (snapshot is not null)
        {
            SnapshotManifest? manifest = null;
            try { manifest = PanelForge.AI.Contracts.AiJson.Deserialize<SnapshotManifest>(snapshot.ManifestJson); }
            catch (JsonException) { }

            if (manifest?.AiStages is not null)
            {
                aiStages = manifest.AiStages.Select(s => new PublicAiStageDto(s.Slug, s.Name)).ToList();
                translationAiAssisted = manifest.TranslationAiAssisted;
            }
            else if (manifest is not null)
            {
                var legacy = await AiImageProvenanceRules.ResolveLegacySnapshotAiStagesAsync(
                    _db, manifest, snapshot.CreatedAt, ct);
                aiStages = legacy?.Select(s => new PublicAiStageDto(s.Slug, s.Name)).ToList();
                translationAiAssisted = null;
            }
        }
        else
        {
            var pageIds = previews.Select(p => p.PageId).ToList();
            var selected = await AiImageProvenanceRules.SelectStageArtworksAsync(
                _db, pageIds, AiImageProvenanceRules.StageArtworkScope.ApprovedOnly, ct);
            aiStages = selected
                .Where(x => x.HasAi)
                .GroupBy(x => x.PipelineStageId)
                .Select(g => g.First())
                .OrderBy(x => x.StageOrder)
                .Select(x => new PublicAiStageDto(x.StageSlug, x.StageName))
                .ToList();
            translationAiAssisted = null;
        }

        var dto = new PublicChapterReadDto(
            chapter.Id, chapter.SeriesId, chapter.SeriesTitle, chapter.ReadingDirection, chapter.ChapterNumber,
            chapter.Title, chapter.PublishedAt,
            previews.Select(p =>
            {
                var isPreview = terms.IsLocked && p.IsPreview;
                var isLocked = terms.IsLocked && !p.IsPreview;
                var unlocked = !isLocked || current.IsUnlocked;
                return new PublicPageDto(
                    p.PageId, p.PageNumber,
                    hasImage.Contains(p.PageId) && unlocked ? PageImageUrl(chapter.Id, p.PageId, language) : null,
                    IsLocked: isLocked,
                    IsUnlocked: unlocked,
                    IsPreview: isPreview);
            }).ToList(),
            GetPublicChapterCoverQueryHandler.CoverUrl(chapter.Id, chapter.CoverImageSha256),
            IsLocked: terms.IsLocked,
            PriceVnd: current.PriceVnd,
            IsUnlocked: current.IsUnlocked,
            IsFree: !terms.IsLocked,
            Language: language,
            Languages: languages,
            ReaderLayout: chapter.ReaderLayout,
            AiStages: aiStages,
            TranslationAiAssisted: translationAiAssisted);
        return Result<PublicChapterReadDto>.Success(dto);
    }

    private static Result<PublicChapterReadDto> NotFound() =>
        Result<PublicChapterReadDto>.Failure("Không tìm thấy chương đã phát hành.", ResultErrorCodes.NotFound);
}

// ─── Ảnh bìa chương ───────────────────────────────────────────────────────────

/// <summary>Bìa chương cho Reader: cùng điều kiện phát hành với nội dung chương, ngoài ra 404.</summary>
public sealed record GetPublicChapterCoverQuery(Guid ChapterId) : IRequest<Result<SeriesCoverContent>>;

public sealed class GetPublicChapterCoverQueryHandler : IRequestHandler<GetPublicChapterCoverQuery, Result<SeriesCoverContent>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;

    public GetPublicChapterCoverQueryHandler(IPanelForgeDbContext db, IAssetStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    /// <summary>URL công khai; <c>v</c> đổi theo nội dung để cache không giữ bìa cũ.</summary>
    public static string? CoverUrl(Guid chapterId, string? sha256)
        => sha256 is null ? null : $"/api/catalog/chapters/{chapterId}/cover?v={sha256[..12]}";

    public async Task<Result<SeriesCoverContent>> Handle(GetPublicChapterCoverQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sha = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == q.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => c.CoverImageSha256).FirstOrDefaultAsync(ct);
        if (sha is null) return NotFound();

        await using var stream = await _storage.OpenReadAsync(SetChapterCoverCommandHandler.StorageKey(q.ChapterId, sha), ct);
        if (stream is null) return NotFound();

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var content = buffer.ToArray();
        return Result<SeriesCoverContent>.Success(
            new SeriesCoverContent(content, AssetRules.DetectImageContentType(content) ?? "application/octet-stream"));
    }

    private static Result<SeriesCoverContent> NotFound() =>
        Result<SeriesCoverContent>.Failure("Không tìm thấy bìa chương đã phát hành.", ResultErrorCodes.NotFound);
}

// ─── Ảnh bìa bộ truyện ───────────────────────────────────────────────────────

/// <summary>Bìa Series cho Reader: chỉ Series đã có ít nhất một chương Published đến giờ (như catalog), ngoài ra 404.</summary>
/// <param name="Language">GAP-03: bìa riêng của ngôn ngữ này nếu có, không có thì bìa gốc.</param>
public sealed record GetPublicSeriesCoverQuery(Guid SeriesId, string? Language = null) : IRequest<Result<SeriesCoverContent>>;

public sealed class GetPublicSeriesCoverQueryHandler : IRequestHandler<GetPublicSeriesCoverQuery, Result<SeriesCoverContent>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;

    public GetPublicSeriesCoverQueryHandler(IPanelForgeDbContext db, IAssetStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    /// <summary>URL công khai; <c>v</c> đổi theo nội dung để cache không giữ bìa cũ.</summary>
    public static string? CoverUrl(Guid seriesId, string? sha256)
        => sha256 is null ? null : $"/api/catalog/series/{seriesId}/cover?v={sha256[..12]}";

    /// <summary>GAP-03: URL bìa riêng của ngôn ngữ.</summary>
    public static string LocalizedCoverUrl(Guid seriesId, string language, string sha256)
        => $"/api/catalog/series/{seriesId}/cover?lang={language}&v={sha256[..12]}";

    public async Task<Result<SeriesCoverContent>> Handle(GetPublicSeriesCoverQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sha = await _db.Series.AsNoTracking()
            .Where(s => s.Id == q.SeriesId
                        && s.Chapters.Any(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now))
            .Select(s => s.CoverImageSha256).FirstOrDefaultAsync(ct);
        var language = string.IsNullOrWhiteSpace(q.Language) ? null : ContentLanguages.Normalize(q.Language);
        if (language is not null)
        {
            var published = await _db.Series.AsNoTracking().AnyAsync(s => s.Id == q.SeriesId
                && s.Chapters.Any(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now), ct);
            var localized = published
                ? await _db.SeriesLocalizations.AsNoTracking()
                    .Where(l => l.SeriesId == q.SeriesId && l.LanguageCode == language && !l.IsDeleted)
                    .Select(l => l.CoverImageSha256).FirstOrDefaultAsync(ct)
                : null;
            sha = localized ?? sha;
        }
        if (sha is null) return NotFound();

        await using var stream = await _storage.OpenReadAsync(SetSeriesCoverCommandHandler.StorageKey(q.SeriesId, sha), ct);
        if (stream is null) return NotFound();

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var content = buffer.ToArray();
        return Result<SeriesCoverContent>.Success(
            new SeriesCoverContent(content, AssetRules.DetectImageContentType(content) ?? "application/octet-stream"));
    }

    private static Result<SeriesCoverContent> NotFound() =>
        Result<SeriesCoverContent>.Failure("Không tìm thấy bìa bộ truyện đã phát hành.", ResultErrorCodes.NotFound);
}

// ─── Ảnh một trang ────────────────────────────────────────────────────────────

/// <summary>
/// Ảnh Reader thấy = trang hoàn chỉnh theo <see cref="FinalArtwork"/> (ảnh cả trang, hoặc ghép ảnh từng Panel vào khung)
/// kèm lớp chữ — cùng kết quả với xem thử và xuất file. Chương chỉ Published sau khi mọi việc Approved.
/// </summary>
/// <param name="Language">Bản ngôn ngữ (vi = ảnh Studio; en/ja = ảnh dịch Publisher upload); null = bản gốc.</param>
public sealed record GetPublicPageImageQuery(Guid ChapterId, Guid PageId, string? Language = null)
    : IRequest<Result<AssetDownloadDto>>;

public sealed class GetPublicPageImageQueryHandler : IRequestHandler<GetPublicPageImageQuery, Result<AssetDownloadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IPageRepository _pages;
    private readonly IPageLetteringCompositor _compositor;
    private readonly ICurrentUserService _currentUser;

    public GetPublicPageImageQueryHandler(
        IPanelForgeDbContext db,
        IAssetStorage storage,
        IPageRepository pages,
        IPageLetteringCompositor compositor,
        ICurrentUserService currentUser)
    {
        _db = db;
        _storage = storage;
        _pages = pages;
        _compositor = compositor;
        _currentUser = currentUser;
    }

    public async Task<Result<AssetDownloadDto>> Handle(GetPublicPageImageQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var chapter = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == q.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => new { c.Id, c.Series.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (chapter is null) return NotFound();

        // D9b: ngôn ngữ chưa phát hành → 404 EDITION_NOT_PUBLISHED, không tự rơi về ngôn ngữ gốc.
        var language = ContentLanguages.Normalize(q.Language);
        if (language is null)
            return Result<AssetDownloadDto>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);
        var available = await ChapterReadAccess.AvailableLanguagesAsync(_db, chapter.Id, ct, now);
        if (!available.Contains(language))
            return Result<AssetDownloadDto>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);

        var pageExists = await _db.Pages.AsNoTracking().AnyAsync(p => p.Id == q.PageId && p.ChapterId == q.ChapterId, ct);
        if (!pageExists) return NotFound();
        if (!await ChapterReadAccess.CanViewPageAsync(
                _db, _currentUser.UserId, chapter.Id, q.PageId, chapter.WorkspaceId, language, ct))
            return Result<AssetDownloadDto>.Failure(ChapterReadAccess.LockedPageMessage, ResultErrorCodes.Forbidden);

        var image = await LoadImageAsync(_db, _storage, _pages, _compositor, q.ChapterId, q.PageId, language, ct);
        return image is null ? NotFound() : Result<AssetDownloadDto>.Success(image);
    }

    /// <summary>
    /// BR-34: Ảnh một trang theo ngôn ngữ: dựng qua PageImageBuilder với lớp lettering tương ứng. Null nếu chưa có ảnh.
    /// </summary>
    public static async Task<AssetDownloadDto?> LoadImageAsync(
        IPanelForgeDbContext db, IAssetStorage storage, IPageRepository pages, IPageLetteringCompositor compositor,
        Guid chapterId, Guid pageId, string language, CancellationToken ct)
    {
        // BR-34: ấn bản có snapshot → dựng đúng artwork + lớp chữ đã nghiệm thu; ấn bản đã phát hành giữ snapshot cũ
        // kể cả khi chương/ấn bản bị mở lại để sửa. Manifest hỏng để nổi lỗi (fail-closed), không rơi về dữ liệu đang sửa.
        var snapshot = db.ChapterEditions is null || db.ChapterSnapshots is null
            ? null
            : await (
                from e in db.ChapterEditions.AsNoTracking()
                where e.ChapterId == chapterId && e.LanguageCode == language && e.CurrentSnapshotId != null
                join s in db.ChapterSnapshots.AsNoTracking() on e.CurrentSnapshotId equals s.Id
                select new { s.ManifestJson, s.CreatedAt }).FirstOrDefaultAsync(ct);
        var manifest = snapshot is null
            ? null
            : PanelForge.AI.Contracts.AiJson.Deserialize<SnapshotManifest>(snapshot.ManifestJson);
        var snapPage = manifest?.Pages.FirstOrDefault(p => p.PageId == pageId);

        List<Guid> refIds;
        long? canvasVersion = null;
        if (snapPage is not null)
        {
            refIds = snapPage.ArtworkReferenceId is { } whole
                ? [whole]
                : snapPage.PanelArtworks?.Select(a => a.ArtworkReferenceId).ToList() ?? [];
            canvasVersion = snapPage.CanvasStreamVersion;
        }
        else
        {
            var artwork = (await FinalArtwork.SelectAsync(db, chapterId, ct, pageId)).FirstOrDefault();
            if (artwork is null) return null;
            refIds = artwork.AssetReferenceIds.ToList();
        }
        if (refIds.Count == 0) return null;

        var image = await PageImageBuilder.BuildAsync(
            db, storage, pages, compositor, pageId, refIds, ct, language, canvasVersion,
            pinned: snapPage, pinnedManifest: manifest, pinnedSnapshotCreatedAtUtc: snapshot?.CreatedAt);
        return image is null
            ? null
            : new AssetDownloadDto(new MemoryStream(image.Content), image.ContentType, $"trang-{image.PageNumber}-{language}.png");
    }

    private static Result<AssetDownloadDto> NotFound() =>
        Result<AssetDownloadDto>.Failure("Không tìm thấy ảnh trang đã phát hành.", ResultErrorCodes.NotFound);
}
