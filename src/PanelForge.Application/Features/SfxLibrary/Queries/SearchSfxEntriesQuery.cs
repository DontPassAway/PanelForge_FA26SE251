using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SfxLibrary.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SfxLibrary.Queries;

/// <summary>
/// Tìm trong kho SFX theo chữ, phiên âm, nghĩa hoặc khoá. Có <paramref name="Language"/> thì chỉ lấy mục
/// có cách viết ở ngôn ngữ đó. Mục lưu trữ chỉ hiện khi Admin xin (<paramref name="IncludeArchived"/>).
/// </summary>
public sealed record SearchSfxEntriesQuery(
    string? Q, SfxCategory? Category, string? Language, bool IncludeArchived = false, int Limit = 20)
    : IRequest<Result<IReadOnlyList<SfxEntryDto>>>;

public sealed class SearchSfxEntriesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<SearchSfxEntriesQuery, Result<IReadOnlyList<SfxEntryDto>>>
{
    public const int MaxLimit = 100;

    public async Task<Result<IReadOnlyList<SfxEntryDto>>> Handle(SearchSfxEntriesQuery query, CancellationToken ct)
    {
        string? language = null;
        if (!string.IsNullOrWhiteSpace(query.Language))
        {
            language = ContentLanguages.Normalize(query.Language);
            if (language is null)
                return Result<IReadOnlyList<SfxEntryDto>>.Failure($"Ngôn ngữ '{query.Language}' chưa được hỗ trợ.");
        }

        var entries = db.SfxEntries.AsNoTracking().Include(e => e.Variants).AsQueryable();
        if (!query.IncludeArchived) entries = entries.Where(e => !e.IsArchived);
        if (query.Category is { } category) entries = entries.Where(e => e.Category == category);
        if (language is not null) entries = entries.Where(e => e.Variants.Any(v => v.Language == language));

        var q = query.Q?.Trim().ToLower();
        if (!string.IsNullOrEmpty(q))
        {
            entries = entries.Where(e =>
                e.Key.Contains(q) ||
                e.Variants.Any(v =>
                    v.Text.ToLower().Contains(q) ||
                    (v.Reading != null && v.Reading.ToLower().Contains(q)) ||
                    (v.Meaning != null && v.Meaning.ToLower().Contains(q))));
        }

        var limit = Math.Clamp(query.Limit, 1, MaxLimit);
        var list = await entries
            .OrderBy(e => e.Category).ThenByDescending(e => e.Intensity).ThenBy(e => e.Key)
            .Take(limit)
            .ToListAsync(ct);

        // Gõ đúng đầu chữ thì lên trước: "bùm" gợi ý BÙM trước ẦM BÙM
        if (!string.IsNullOrEmpty(q))
        {
            list = list
                .OrderByDescending(e => e.Variants.Any(v => v.Text.ToLower().StartsWith(q)))
                .ToList();
        }

        return Result<IReadOnlyList<SfxEntryDto>>.Success(list.Select(e => e.ToDto()).ToList());
    }
}
