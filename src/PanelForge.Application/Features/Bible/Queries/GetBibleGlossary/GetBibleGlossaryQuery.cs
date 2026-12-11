using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Queries.GetBibleGlossary;

/// <summary>Một dòng bảng thuật ngữ: mục Bible và cách viết đã chốt cho ngôn ngữ (Term null = chưa chốt).</summary>
public sealed record BibleGlossaryRowDto(
    Guid EntryId, string EntryName, BibleEntryCategory Category, string LanguageCode, string? Term, DateTime? UpdatedAt);

/// <summary>
/// BR-34 / TASK-401: bảng thuật ngữ của Series cho một ngôn ngữ dịch. Gồm mọi mục có tên riêng
/// (Nhân vật, Địa điểm, Đạo cụ, Thuật ngữ; trừ mục đám đông), kể cả mục chưa chốt, để người dịch và Editor điền.
/// </summary>
public sealed record GetBibleGlossaryQuery(Guid SeriesId, string LanguageCode) : IRequest<Result<IReadOnlyList<BibleGlossaryRowDto>>>;

public sealed class GetBibleGlossaryQueryHandler : IRequestHandler<GetBibleGlossaryQuery, Result<IReadOnlyList<BibleGlossaryRowDto>>>
{
    private static readonly BibleEntryCategory[] NamedCategories =
        [BibleEntryCategory.Character, BibleEntryCategory.Location, BibleEntryCategory.Prop, BibleEntryCategory.Terminology];

    private readonly IPanelForgeDbContext _db;
    public GetBibleGlossaryQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<BibleGlossaryRowDto>>> Handle(GetBibleGlossaryQuery q, CancellationToken ct)
    {
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == q.SeriesId, ct);
        if (series is null)
            return Result<IReadOnlyList<BibleGlossaryRowDto>>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(q.LanguageCode);
        if (string.IsNullOrWhiteSpace(q.LanguageCode) || lang is null
            || lang.Equals(series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<IReadOnlyList<BibleGlossaryRowDto>>.Failure(
                $"Ngôn ngữ '{q.LanguageCode}' không phải ngôn ngữ dịch của Series.", ResultErrorCodes.Validation);

        var bibleIds = await _db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == q.SeriesId).Select(b => b.Id).ToListAsync(ct);
        var entries = await _db.BibleEntries.AsNoTracking()
            .Where(e => bibleIds.Contains(e.SeriesBibleId) && !e.IsCrowd && NamedCategories.Contains(e.Category))
            .OrderBy(e => e.Category).ThenBy(e => e.Name)
            .Select(e => new { e.Id, e.Name, e.Category })
            .ToListAsync(ct);
        var ids = entries.Select(e => e.Id).ToList();
        var terms = await _db.BibleGlossaryTerms.AsNoTracking()
            .Where(g => ids.Contains(g.BibleEntryId) && g.LanguageCode == lang)
            .ToDictionaryAsync(g => g.BibleEntryId, ct);

        IReadOnlyList<BibleGlossaryRowDto> rows = entries.Select(e =>
        {
            var t = terms.GetValueOrDefault(e.Id);
            return new BibleGlossaryRowDto(e.Id, e.Name, e.Category, lang, t?.Term, t is null ? null : t.UpdatedAt ?? t.CreatedAt);
        }).ToList();
        return Result<IReadOnlyList<BibleGlossaryRowDto>>.Success(rows);
    }
}
