using MediatR;
using PanelForge.Application.Features.Catalog;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.SetChapterCover;
using PanelForge.Application.Features.Publisher.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;

public sealed record GetPublisherChaptersQuery(
    string? Status = null,
    Guid? WorkspaceId = null,
    Guid? SeriesId = null,
    string? Search = null,
    int PageIndex = 1,
    int PageSize = 50,
    IReadOnlyCollection<Guid>? ScopeWorkspaceIds = null,
    string? Language = null
) : IRequest<Result<PagedResult<PublisherChapterDto>>>;

public sealed class GetPublisherChaptersQueryHandler
    : IRequestHandler<GetPublisherChaptersQuery, Result<PagedResult<PublisherChapterDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetPublisherChaptersQueryHandler(IPanelForgeDbContext db)
    {
        _db = db;
    }

    public async Task<Result<PagedResult<PublisherChapterDto>>> Handle(
        GetPublisherChaptersQuery query,
        CancellationToken ct)
    {
        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        string? language = null;
        if (!string.IsNullOrWhiteSpace(query.Language))
        {
            language = ContentLanguages.Normalize(query.Language);
            if (language is null)
                return Result<PagedResult<PublisherChapterDto>>.Failure(
                    $"Ngôn ngữ '{query.Language}' không được hỗ trợ.", ResultErrorCodes.Validation);
        }

        var baseQuery = _db.Chapters
            .AsNoTracking()
            .Include(c => c.Series)
            .ThenInclude(s => s.Workspace)
            .Where(c =>
                (c.IsHandedOff || c.Editions.Any(e => e.HandedOverAt != null)) &&
                (c.Status == ChapterStatus.ChapterApproved ||
                 c.Status == ChapterStatus.HandedOffAndPublished));

        // Filter status (chỉ lọc trong tập chương đã bàn giao cho Publisher — AUD-BE-09)
        if (!string.IsNullOrWhiteSpace(query.Status) && !query.Status.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<ChapterStatus>(query.Status, true, out var parsedStatus))
            {
                baseQuery = baseQuery.Where(c => c.Status == parsedStatus);
            }
        }

        if (query.ScopeWorkspaceIds is { } scope)
        {
            baseQuery = baseQuery.Where(c => scope.Contains(c.Series.WorkspaceId));
        }

        // Filter workspace
        if (query.WorkspaceId.HasValue && query.WorkspaceId.Value != Guid.Empty)
        {
            baseQuery = baseQuery.Where(c => c.Series.WorkspaceId == query.WorkspaceId.Value);
        }

        // Filter series
        if (query.SeriesId.HasValue && query.SeriesId.Value != Guid.Empty)
        {
            baseQuery = baseQuery.Where(c => c.SeriesId == query.SeriesId.Value);
        }

        // Chương có ấn bản ngôn ngữ này đã bàn giao; chương bàn giao trước khi có ấn bản gốc tính theo ngôn ngữ gốc của Series.
        if (language is not null)
        {
            baseQuery = baseQuery.Where(c =>
                c.Editions.Any(e => e.LanguageCode == language && e.HandedOverAt != null) ||
                (c.IsHandedOff && c.Series.OriginalLanguage == language));
        }

        // Filter search keyword
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLower();
            baseQuery = baseQuery.Where(c =>
                (c.Title != null && c.Title.ToLower().Contains(search)) ||
                c.Series.Title.ToLower().Contains(search) ||
                c.Series.Workspace.Name.ToLower().Contains(search));
        }

        var totalCount = await baseQuery.CountAsync(ct);

        // Sorting: Approved first (needs action), then by updated date / created date descending
        var rawItems = await baseQuery
            .OrderByDescending(c => c.Status == ChapterStatus.ChapterApproved)
            .ThenByDescending(c => c.UpdatedAt ?? c.CreatedAt)
            .Skip(PaginationGuard.SafeSkip(pageIndex, pageSize))
            .Take(pageSize)
            .Select(c => new
            {
                c.Id,
                c.SeriesId,
                SeriesTitle = c.Series.Title,
                WorkspaceId = c.Series.WorkspaceId,
                WorkspaceName = c.Series.Workspace.Name,
                c.ChapterNumber,
                c.Title,
                c.TargetReleaseDate,
                c.VersionVector,
                c.CreatedAt,
                c.UpdatedAt,
                c.CreatedBy,
                PagesCount = c.Pages.Count,
                c.Status,
                c.PublishedAt,
                c.Outline,
                c.IsScriptFrozen,
                c.ScriptFrozenAt,
                c.ScriptFrozenById,
                c.CoverImageSha256,
                c.ScriptContentHash,
                c.Series.OriginalLanguage
            })
            .ToListAsync(ct);

        // BR-33: giá hiển thị = ấn bản ngôn ngữ gốc của chương.
        var terms = await ChapterReadAccess.EditionTermsAsync(_db, rawItems.Select(c => c.Id).ToList(), ct);

        var items = rawItems.Select(c => new PublisherChapterDto(
            Id: c.Id,
            SeriesId: c.SeriesId,
            SeriesTitle: c.SeriesTitle,
            WorkspaceId: c.WorkspaceId,
            WorkspaceName: c.WorkspaceName,
            ChapterNumber: c.ChapterNumber,
            Title: c.Title,
            TargetReleaseDate: c.TargetReleaseDate,
            VersionVector: c.VersionVector,
            CreatedAt: c.CreatedAt,
            UpdatedAt: c.UpdatedAt,
            CreatedBy: c.CreatedBy,
            PagesCount: c.PagesCount,
            Status: c.Status,
            PublishedAt: c.PublishedAt,
            Outline: c.Outline,
            IsScriptFrozen: c.IsScriptFrozen,
            ScriptFrozenAt: c.ScriptFrozenAt,
            ScriptFrozenById: c.ScriptFrozenById,
            CoverUrl: SetChapterCoverCommandHandler.CoverUrl(c.Id, c.CoverImageSha256),
            ScriptContentHash: c.ScriptContentHash,
            IsLocked: ChapterReadAccess.TermsOf(terms, c.Id, c.OriginalLanguage) is { IsConfigured: true, IsPaid: true },
            PriceVnd: ChapterReadAccess.TermsOf(terms, c.Id, c.OriginalLanguage) is { IsPaid: true } t ? t.PriceVnd : 0m,
            IsMonetizationConfigured: ChapterReadAccess.TermsOf(terms, c.Id, c.OriginalLanguage).IsConfigured
        )).ToList();

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        return Result<PagedResult<PublisherChapterDto>>.Success(new PagedResult<PublisherChapterDto>(
            Items: items,
            TotalCount: totalCount,
            PageIndex: pageIndex,
            PageSize: pageSize,
            TotalPages: totalPages
        ));
    }
}
