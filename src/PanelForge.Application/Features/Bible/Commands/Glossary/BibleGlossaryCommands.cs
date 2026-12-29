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
/// Quyền: Producer / Writer / Editor, hoặc người được giao một ấn bản đã mở của Series ở đúng ngôn ngữ đó
/// (người dịch, thường là Artist/Letterer). Controller chặn vai trò, handler kiểm người được giao khi có UserId.
/// </summary>
public sealed record UpsertBibleGlossaryTermCommand(Guid SeriesId, Guid EntryId, string LanguageCode, string Term, Guid? UserId = null)
    : IRequest<Result<BibleGlossaryTermDto>>;

public sealed record DeleteBibleGlossaryTermCommand(Guid SeriesId, Guid EntryId, string LanguageCode, Guid? UserId = null)
    : IRequest<Result<bool>>;

internal static class GlossaryGuard
{
    /// <summary>Mục thuộc Series và ngôn ngữ là ngôn ngữ dịch (khác ngôn ngữ gốc) được hỗ trợ.</summary>
    public static async Task<Result<(BibleEntry Entry, string Lang)>> ResolveAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid entryId, string languageCode, Guid? userId, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null)
            return Result<(BibleEntry, string)>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(languageCode);
        if (string.IsNullOrWhiteSpace(languageCode) || lang is null
            || lang.Equals(series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<(BibleEntry, string)>.Failure(
                $"Ngôn ngữ '{languageCode}' không phải ngôn ngữ dịch của Series.", ResultErrorCodes.Validation);

        if (userId is { } uid && !await CanEditAsync(db, series.WorkspaceId, seriesId, lang, uid, ct))
            return Result<(BibleEntry, string)>.Failure(
                "Chỉ Producer, Writer, Editor hoặc người được giao dịch sang ngôn ngữ này mới sửa được thuật ngữ.",
                ResultErrorCodes.Forbidden);

        var bibleIds = await db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == seriesId).Select(b => b.Id).ToListAsync(ct);
        var entry = await db.BibleEntries.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entryId && bibleIds.Contains(e.SeriesBibleId), ct);
        return entry is null
            ? Result<(BibleEntry, string)>.Failure("Mục Bible không tồn tại.", ResultErrorCodes.NotFound)
            : Result<(BibleEntry, string)>.Success((entry, lang));
    }

    /// <summary>
    /// Producer / Writer / Editor của Studio luôn sửa được; vai trò khác chỉ khi đang được giao một ấn bản đã mở của
    /// Series ở đúng ngôn ngữ này (người dịch chốt thuật ngữ của chính ngôn ngữ mình dịch).
    /// </summary>
    private static async Task<bool> CanEditAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, string lang, Guid userId, CancellationToken ct)
    {
        var role = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active)
            .Select(m => (WorkspaceRole?)m.Role).FirstOrDefaultAsync(ct);
        if (role is WorkspaceRole.Producer or WorkspaceRole.Writer or WorkspaceRole.Editor) return true;

        return await db.ChapterEditions.AsNoTracking().AnyAsync(e =>
            e.LanguageCode == lang && e.AssigneeUserId == userId && e.OpenedAt != null
            && db.Chapters.Any(c => c.Id == e.ChapterId && c.SeriesId == seriesId), ct);
    }
}

public sealed class UpsertBibleGlossaryTermCommandHandler
    : IRequestHandler<UpsertBibleGlossaryTermCommand, Result<BibleGlossaryTermDto>>
{
    private readonly IPanelForgeDbContext _db;
    public UpsertBibleGlossaryTermCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<BibleGlossaryTermDto>> Handle(UpsertBibleGlossaryTermCommand cmd, CancellationToken ct)
    {
        var resolved = await GlossaryGuard.ResolveAsync(_db, cmd.SeriesId, cmd.EntryId, cmd.LanguageCode, cmd.UserId, ct);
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
                "Thuật ngữ của mục này vừa được người khác lưu, tải lại rồi sửa.", ResultErrorCodes.StaleData);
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
        var resolved = await GlossaryGuard.ResolveAsync(_db, cmd.SeriesId, cmd.EntryId, cmd.LanguageCode, cmd.UserId, ct);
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
