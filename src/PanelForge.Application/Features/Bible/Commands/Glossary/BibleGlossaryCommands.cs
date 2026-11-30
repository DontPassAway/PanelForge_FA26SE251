using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.Glossary;

public sealed record BibleGlossaryTermDto(
    Guid EntryId, string EntryName, BibleEntryCategory Category, string LanguageCode, string Term, DateTime? UpdatedAt);

/// <summary>
/// BR-34: chốt cách viết một mục Series Bible trong một ngôn ngữ dịch. Đã có thì đổi thuật ngữ, chưa có thì tạo.
/// Quyền (Producer / Writer / Editor của Series) kiểm ở controller bằng RequireWorkspaceRole.
/// </summary>
public sealed record UpsertBibleGlossaryTermCommand(Guid SeriesId, Guid EntryId, string LanguageCode, string Term)
    : IRequest<Result<BibleGlossaryTermDto>>;

public sealed record DeleteBibleGlossaryTermCommand(Guid SeriesId, Guid EntryId, string LanguageCode)
    : IRequest<Result<bool>>;

internal static class GlossaryGuard
{
    /// <summary>Mục thuộc Series và ngôn ngữ là ngôn ngữ dịch (khác ngôn ngữ gốc) được hỗ trợ.</summary>
    public static async Task<Result<(BibleEntry Entry, string Lang)>> ResolveAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid entryId, string languageCode, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null)
            return Result<(BibleEntry, string)>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(languageCode);
        if (string.IsNullOrWhiteSpace(languageCode) || lang is null
            || lang.Equals(series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<(BibleEntry, string)>.Failure(
                $"Ngôn ngữ '{languageCode}' không phải ngôn ngữ dịch của Series.", ResultErrorCodes.Validation);

        var bibleIds = await db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == seriesId).Select(b => b.Id).ToListAsync(ct);
        var entry = await db.BibleEntries.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entryId && bibleIds.Contains(e.SeriesBibleId), ct);
        return entry is null
            ? Result<(BibleEntry, string)>.Failure("Mục Bible không tồn tại.", ResultErrorCodes.NotFound)
            : Result<(BibleEntry, string)>.Success((entry, lang));
    }
}

public sealed class UpsertBibleGlossaryTermCommandHandler
    : IRequestHandler<UpsertBibleGlossaryTermCommand, Result<BibleGlossaryTermDto>>
{
    private readonly IPanelForgeDbContext _db;
    public UpsertBibleGlossaryTermCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<BibleGlossaryTermDto>> Handle(UpsertBibleGlossaryTermCommand cmd, CancellationToken ct)
    {
        var resolved = await GlossaryGuard.ResolveAsync(_db, cmd.SeriesId, cmd.EntryId, cmd.LanguageCode, ct);
        if (!resolved.IsSuccess)
            return Result<BibleGlossaryTermDto>.Failure(resolved.ErrorMessage!, resolved.ErrorCode);
        var (entry, lang) = resolved.Value;

        var term = await _db.BibleGlossaryTerms.FirstOrDefaultAsync(g => g.BibleEntryId == entry.Id && g.LanguageCode == lang, ct);
        try
        {
            if (term is null)
            {
                term = BibleGlossaryTerm.Create(entry.Id, lang, cmd.Term);
                _db.BibleGlossaryTerms.Add(term);
            }
            else
            {
                term.Rename(cmd.Term);
            }
        }
        catch (ArgumentException ex)
        {
            return Result<BibleGlossaryTermDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Hai người cùng tạo thuật ngữ cho một mục + ngôn ngữ: unique index giữ một bản, bên kia tải lại
            return Result<BibleGlossaryTermDto>.Failure(
                "Thuật ngữ của mục này vừa được người khác lưu, tải lại rồi sửa.", ResultErrorCodes.Conflict);
        }

        return Result<BibleGlossaryTermDto>.Success(
            new BibleGlossaryTermDto(entry.Id, entry.Name, entry.Category, lang, term.Term, term.UpdatedAt ?? term.CreatedAt));
    }
}

public sealed class DeleteBibleGlossaryTermCommandHandler : IRequestHandler<DeleteBibleGlossaryTermCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;
    public DeleteBibleGlossaryTermCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<bool>> Handle(DeleteBibleGlossaryTermCommand cmd, CancellationToken ct)
    {
        var resolved = await GlossaryGuard.ResolveAsync(_db, cmd.SeriesId, cmd.EntryId, cmd.LanguageCode, ct);
        if (!resolved.IsSuccess)
            return Result<bool>.Failure(resolved.ErrorMessage!, resolved.ErrorCode);
        var (entry, lang) = resolved.Value;

        var term = await _db.BibleGlossaryTerms.FirstOrDefaultAsync(g => g.BibleEntryId == entry.Id && g.LanguageCode == lang, ct);
        if (term is null)
            return Result<bool>.Failure("Mục này chưa có thuật ngữ cho ngôn ngữ đó.", ResultErrorCodes.NotFound);

        _db.BibleGlossaryTerms.Remove(term);
        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}
