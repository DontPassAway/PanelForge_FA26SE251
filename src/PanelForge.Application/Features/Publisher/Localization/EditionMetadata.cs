using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Publisher.Localization;

// GAP-03 (REL-12, BR-34): metadata bản địa hóa của một Language Edition — tên / giới thiệu bộ truyện và tên từng chương.
// Một Canonical Series, không nhân bản Series; ngôn ngữ chưa bản địa hóa dùng lại bản gốc (fallback).

// ─── DTOs ─────────────────────────────────────────────────────────────────────

/// <param name="LocalizedTitle">Tên chương ở ngôn ngữ này; null = Reader thấy <paramref name="OriginalTitle"/>.</param>
public sealed record EditionChapterTitleDto(
    Guid ChapterId, decimal ChapterNumber, string? OriginalTitle, string? LocalizedTitle);

/// <param name="IsLocalized">Đã có tên/giới thiệu riêng cho ngôn ngữ này.</param>
/// <param name="Title">Tên Reader thấy ở ngôn ngữ này (đã fallback về bản gốc).</param>
public sealed record SeriesEditionMetadataDto(
    Guid SeriesId,
    string Language,
    bool IsOriginal,
    bool IsLocalized,
    string Title,
    string? Synopsis,
    string OriginalTitle,
    string? OriginalSynopsis,
    DateTime? UpdatedAt,
    string? CoverUrl,
    IReadOnlyList<EditionChapterTitleDto> Chapters);

/// <param name="ChapterId">Chương thuộc bộ truyện; ấn bản ngôn ngữ phải đã tồn tại.</param>
/// <param name="Title">Rỗng = bỏ tên bản địa hóa, quay về tên gốc.</param>
public sealed record EditionChapterTitleInput(Guid ChapterId, string? Title);

/// <param name="Chapters">Tùy chọn: chỉ các chương được gửi mới đổi tên.</param>
public sealed record SetSeriesEditionMetadataRequest(
    string Title, string? Synopsis, IReadOnlyList<EditionChapterTitleInput>? Chapters = null);

// ─── Đọc dùng chung (Publisher + Catalog) ────────────────────────────────────

public static class EditionLocalization
{
    /// <summary>Tên / giới thiệu bộ truyện theo ngôn ngữ cho nhiều Series (một truy vấn); thiếu = không có bản địa hóa.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (string Title, string? Synopsis, string? CoverSha)>> SeriesTextAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> seriesIds, string language, CancellationToken ct) =>
        await db.SeriesLocalizations.AsNoTracking()
            .Where(l => seriesIds.Contains(l.SeriesId) && l.LanguageCode == language && !l.IsDeleted)
            .ToDictionaryAsync(l => l.SeriesId, l => (l.Title, l.Synopsis, l.CoverImageSha256), ct);

    /// <summary>Tên chương bản địa hóa của ngôn ngữ cho nhiều chương.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> ChapterTitlesAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> chapterIds, string language, CancellationToken ct) =>
        await db.ChapterEditions.AsNoTracking()
            .Where(e => chapterIds.Contains(e.ChapterId) && e.LanguageCode == language && !e.IsDeleted
                        && e.LocalizedTitle != null)
            .ToDictionaryAsync(e => e.ChapterId, e => e.LocalizedTitle!, ct);

    internal static async Task<Result<SeriesEditionMetadataDto>> ReadAsync(
        IPanelForgeDbContext db, Guid seriesId, string language, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking()
            .Where(s => s.Id == seriesId)
            .Select(s => new { s.Id, s.Title, s.Synopsis, s.OriginalLanguage })
            .FirstOrDefaultAsync(ct);
        if (series is null)
            return Result<SeriesEditionMetadataDto>.Failure("Không tìm thấy bộ truyện.", ResultErrorCodes.NotFound);

        var isOriginal = language == (ContentLanguages.Normalize(series.OriginalLanguage) ?? ContentLanguages.Original);
        var loc = isOriginal
            ? null
            : await db.SeriesLocalizations.AsNoTracking()
                .FirstOrDefaultAsync(l => l.SeriesId == seriesId && l.LanguageCode == language && !l.IsDeleted, ct);

        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.SeriesId == seriesId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => new
            {
                c.Id, c.ChapterNumber, c.Title,
                Localized = c.Editions
                    .Where(e => e.LanguageCode == language && !e.IsDeleted)
                    .Select(e => e.LocalizedTitle)
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        return Result<SeriesEditionMetadataDto>.Success(new SeriesEditionMetadataDto(
            series.Id, language, isOriginal, loc is not null,
            loc?.Title ?? series.Title,
            loc is null ? series.Synopsis : loc.Synopsis,
            series.Title, series.Synopsis,
            loc?.UpdatedAt ?? loc?.CreatedAt,
            loc?.CoverImageSha256 is { } sha
                ? PanelForge.Application.Features.Catalog.GetPublicSeriesCoverQueryHandler.LocalizedCoverUrl(series.Id, language, sha)
                : null,
            chapters.Select(c => new EditionChapterTitleDto(
                c.Id, c.ChapterNumber, c.Title, isOriginal ? null : c.Localized)).ToList()));
    }
}

// ─── Query ────────────────────────────────────────────────────────────────────

/// <summary>GET metadata bản địa hóa của một ấn bản ngôn ngữ (Publisher).</summary>
public sealed record GetSeriesEditionMetadataQuery(Guid SeriesId, string Language)
    : IRequest<Result<SeriesEditionMetadataDto>>;

public sealed class GetSeriesEditionMetadataQueryHandler
    : IRequestHandler<GetSeriesEditionMetadataQuery, Result<SeriesEditionMetadataDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetSeriesEditionMetadataQueryHandler(IPanelForgeDbContext db) => _db = db;

    public Task<Result<SeriesEditionMetadataDto>> Handle(GetSeriesEditionMetadataQuery q, CancellationToken ct)
    {
        var language = ContentLanguages.Normalize(q.Language);
        return language is null
            ? Task.FromResult(Result<SeriesEditionMetadataDto>.Failure(
                $"Ngôn ngữ '{q.Language}' không được hỗ trợ.", ResultErrorCodes.Validation))
            : EditionLocalization.ReadAsync(_db, q.SeriesId, language, ct);
    }
}

// ─── Command ──────────────────────────────────────────────────────────────────

/// <summary>
/// GAP-03: Publisher đặt tên / giới thiệu bộ truyện và (tùy chọn) tên chương cho một ấn bản dịch. Ngôn ngữ phải thuộc
/// ngôn ngữ phát hành và khác ngôn ngữ gốc (bản gốc sửa ở thông tin bộ truyện / chương). Ghi Audit.
/// </summary>
public sealed record SetSeriesEditionMetadataCommand(
    Guid SeriesId, string Language, string Title, string? Synopsis,
    IReadOnlyList<EditionChapterTitleInput>? Chapters, Guid UserId)
    : IRequest<Result<SeriesEditionMetadataDto>>;

public sealed class SetSeriesEditionMetadataCommandHandler
    : IRequestHandler<SetSeriesEditionMetadataCommand, Result<SeriesEditionMetadataDto>>
{
    public const string AuditAction = "SET_EDITION_METADATA";

    private readonly IPanelForgeDbContext _db;

    public SetSeriesEditionMetadataCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<SeriesEditionMetadataDto>> Handle(SetSeriesEditionMetadataCommand cmd, CancellationToken ct)
    {
        var language = ContentLanguages.Normalize(cmd.Language);
        if (language is null)
            return Invalid($"Ngôn ngữ '{cmd.Language}' không được hỗ trợ.");

        var series = await _db.Series.AsNoTracking()
            .Where(s => s.Id == cmd.SeriesId)
            .Select(s => new { s.Id, s.WorkspaceId, s.OriginalLanguage, s.ReleaseLanguages })
            .FirstOrDefaultAsync(ct);
        if (series is null)
            return Result<SeriesEditionMetadataDto>.Failure("Không tìm thấy bộ truyện.", ResultErrorCodes.NotFound);

        if (language == (ContentLanguages.Normalize(series.OriginalLanguage) ?? ContentLanguages.Original))
            return Invalid("Tên và giới thiệu ngôn ngữ gốc sửa ở thông tin bộ truyện, không qua ấn bản dịch.");
        if (!series.ReleaseLanguages.Contains(language))
            return Invalid($"Ngôn ngữ '{language}' không nằm trong ngôn ngữ phát hành của bộ truyện.");

        var title = cmd.Title?.Trim();
        var synopsis = string.IsNullOrWhiteSpace(cmd.Synopsis) ? null : cmd.Synopsis.Trim();
        if (string.IsNullOrEmpty(title))
            return Invalid("Tên bộ truyện bản dịch là bắt buộc.");
        if (title.Length > SeriesLocalization.MaxTitleLength)
            return Invalid($"Tên bộ truyện tối đa {SeriesLocalization.MaxTitleLength} ký tự.");
        if (synopsis is not null && synopsis.Length > SeriesLocalization.MaxSynopsisLength)
            return Invalid($"Giới thiệu tối đa {SeriesLocalization.MaxSynopsisLength} ký tự.");

        var chapterInputs = (cmd.Chapters ?? []).ToList();
        if (chapterInputs.Select(c => c.ChapterId).Distinct().Count() != chapterInputs.Count)
            return Invalid("Mỗi chương chỉ được gửi một lần.");
        if (chapterInputs.FirstOrDefault(c => c.Title?.Trim().Length > ChapterEdition.MaxLocalizedTitleLength) is { } tooLong)
            return Invalid($"Tên chương {tooLong.ChapterId} tối đa {ChapterEdition.MaxLocalizedTitleLength} ký tự.");

        var chapterIds = chapterInputs.Select(c => c.ChapterId).ToList();
        var editions = chapterIds.Count == 0
            ? []
            : await _db.ChapterEditions
                .Where(e => chapterIds.Contains(e.ChapterId) && e.LanguageCode == language && !e.IsDeleted
                            && e.Chapter.SeriesId == series.Id)
                .ToListAsync(ct);
        var missing = chapterIds.Except(editions.Select(e => e.ChapterId)).ToList();
        if (missing.Count > 0)
            return Invalid($"Chương chưa có ấn bản '{language}' trong bộ truyện này: {string.Join(", ", missing)}.");

        var loc = await _db.SeriesLocalizations.IgnoreQueryFilters()
            .FirstOrDefaultAsync(l => l.SeriesId == series.Id && l.LanguageCode == language, ct);
        var before = loc is null ? null : new { title = loc.Title, synopsis = loc.Synopsis };
        if (loc is null)
        {
            loc = SeriesLocalization.Create(series.Id, language, title, synopsis);
            loc.CreatedBy = cmd.UserId.ToString();
            _db.SeriesLocalizations.Add(loc);
        }
        else
        {
            if (loc.IsDeleted) loc.IsDeleted = false;
            loc.Update(title, synopsis);
            loc.UpdatedBy = cmd.UserId.ToString();
        }

        var chapterChanges = new List<object>();
        foreach (var input in chapterInputs)
        {
            var edition = editions.Single(e => e.ChapterId == input.ChapterId);
            var newTitle = string.IsNullOrWhiteSpace(input.Title) ? null : input.Title.Trim();
            if (edition.LocalizedTitle == newTitle) continue;
            chapterChanges.Add(new { chapterId = edition.ChapterId, from = edition.LocalizedTitle, to = newTitle });
            edition.SetLocalizedTitle(newTitle);
        }

        _db.AuditLogs.Add(AuditLog.Create(
            action: AuditAction,
            entityName: nameof(SeriesLocalization),
            entityId: loc.Id.ToString(),
            workspaceId: series.WorkspaceId,
            userId: cmd.UserId,
            changesJson: JsonSerializer.Serialize(new
            {
                language,
                from = before,
                to = new { title, synopsis },
                chapters = chapterChanges
            }),
            details: $"Bản địa hóa [{language}]: \"{title}\""
                     + (chapterChanges.Count > 0 ? $", {chapterChanges.Count} tên chương" : "")));

        await _db.SaveChangesAsync(ct);
        return await EditionLocalization.ReadAsync(_db, series.Id, language, ct);
    }

    private static Result<SeriesEditionMetadataDto> Invalid(string message) =>
        Result<SeriesEditionMetadataDto>.Failure(message, ResultErrorCodes.Validation);
}

// ─── Command: bìa riêng theo ngôn ngữ ─────────────────────────────────────────

/// <summary>
/// GAP-03: Publisher đặt (hoặc xoá với <see cref="Content"/> = null) ảnh bìa riêng cho ấn bản dịch. Cần đặt tên bản dịch
/// trước (dòng <c>series_localizations</c> đã có). Ảnh lưu theo SHA-256 như bìa gốc, tính vào dung lượng Studio.
/// </summary>
public sealed record SetSeriesEditionCoverCommand(Guid SeriesId, string Language, Guid UserId, byte[]? Content)
    : IRequest<Result<SeriesEditionMetadataDto>>;

public sealed class SetSeriesEditionCoverCommandHandler
    : IRequestHandler<SetSeriesEditionCoverCommand, Result<SeriesEditionMetadataDto>>
{
    public const string AuditAction = "SET_EDITION_COVER";

    private readonly IPanelForgeDbContext _db;
    private readonly PanelForge.Application.Common.Interfaces.Services.IAssetStorage _storage;

    public SetSeriesEditionCoverCommandHandler(
        IPanelForgeDbContext db, PanelForge.Application.Common.Interfaces.Services.IAssetStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<Result<SeriesEditionMetadataDto>> Handle(SetSeriesEditionCoverCommand cmd, CancellationToken ct)
    {
        var language = ContentLanguages.Normalize(cmd.Language);
        if (language is null)
            return Invalid($"Ngôn ngữ '{cmd.Language}' không được hỗ trợ.");

        var series = await _db.Series.AsNoTracking()
            .Where(s => s.Id == cmd.SeriesId)
            .Select(s => new { s.Id, s.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (series is null)
            return Result<SeriesEditionMetadataDto>.Failure("Không tìm thấy bộ truyện.", ResultErrorCodes.NotFound);

        var loc = await _db.SeriesLocalizations
            .FirstOrDefaultAsync(l => l.SeriesId == series.Id && l.LanguageCode == language, ct);
        if (loc is null)
            return Invalid($"Đặt tên bộ truyện bản '{language}' trước khi thêm bìa riêng.");

        string? sha = null;
        if (cmd.Content is not null)
        {
            if (cmd.Content.Length == 0)
                return Invalid("File ảnh rỗng.");
            if (await PanelForge.Application.Features.Quotas.Common.UploadLimits.CheckAsync(
                    _db, PanelForge.Application.Features.Quotas.Common.UploadKind.CoverImage, cmd.Content.Length, ct) is { } tooLarge)
                return Result<SeriesEditionMetadataDto>.Failure(tooLarge, ResultErrorCodes.FileTooLarge);
            var contentType = PanelForge.Application.Features.Assets.Common.AssetRules.DetectImageContentType(cmd.Content);
            if (contentType is null)
                return Invalid("Chỉ nhận ảnh PNG, JPEG hoặc WebP.");
            if (PanelForge.Application.Features.Assets.Common.AssetRules.ExceedsPixelLimit(cmd.Content))
                return Invalid(PanelForge.Application.Features.Assets.Common.AssetRules.ImageTooLargeMessage);

            sha = PanelForge.Application.Features.Assets.Common.AssetRules.ComputeSha256(cmd.Content);
            var key = PanelForge.Application.Features.Series.Commands.SetSeriesCover.SetSeriesCoverCommandHandler.StorageKey(series.Id, sha);
            if (!await PanelForge.Application.Features.Assets.Common.StorageQuota.TryReserveAsync(
                    _db, _storage, series.WorkspaceId, key, cmd.Content.Length, ct))
                return Result<SeriesEditionMetadataDto>.Failure(
                    PanelForge.Application.Features.Assets.Common.StorageQuota.ExceededMessage, ResultErrorCodes.Conflict);
            await _storage.SaveAsync(key, cmd.Content,
                new PanelForge.Application.Common.Interfaces.Services.AssetObjectInfo(
                    contentType, new Dictionary<string, string> { ["kind"] = "series-cover", ["lang"] = language }), ct);
        }

        var before = loc.CoverImageSha256;
        loc.SetCover(sha);
        loc.UpdatedBy = cmd.UserId.ToString();
        _db.AuditLogs.Add(AuditLog.Create(
            action: AuditAction,
            entityName: nameof(SeriesLocalization),
            entityId: loc.Id.ToString(),
            workspaceId: series.WorkspaceId,
            userId: cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { language, from = before, to = sha }),
            details: sha is null ? $"Xoá bìa bản [{language}]" : $"Đặt bìa bản [{language}]"));

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<SeriesEditionMetadataDto>.Failure(
                PanelForge.Application.Features.Assets.Common.StorageQuota.ConcurrentMessage, ResultErrorCodes.Conflict);
        }
        return await EditionLocalization.ReadAsync(_db, series.Id, language, ct);
    }

    private static Result<SeriesEditionMetadataDto> Invalid(string message) =>
        Result<SeriesEditionMetadataDto>.Failure(message, ResultErrorCodes.Validation);
}
