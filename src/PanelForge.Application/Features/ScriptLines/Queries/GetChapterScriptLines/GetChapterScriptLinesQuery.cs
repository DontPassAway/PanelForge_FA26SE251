using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ScriptLines.Queries.GetChapterScriptLines;

/// <summary>Một dòng kịch bản của chương; PageId/PageNumber/PanelNumber suy từ Panel, null khi dòng chưa neo.</summary>
public sealed record ChapterScriptLineDto(
    Guid Id,
    int LineOrder,
    string? DialogueText,
    string? StageDirection,
    Guid? PanelId,
    IReadOnlyList<Guid> BibleEntryIds,
    NarrationMode NarrationMode,
    ScriptLineKind Kind,
    string? SpeakerLabel,
    string? Text,
    Guid? PageId,
    int? PageNumber,
    int? PanelNumber,
    ScriptLineSfxHint? Sfx = null);

/// <summary>TASK-74.4: thay GET scenes/{id} — toàn bộ dòng kịch bản của chương theo LineOrder.</summary>
public sealed record GetChapterScriptLinesQuery(Guid ChapterId, Guid UserId)
    : IRequest<Result<IReadOnlyList<ChapterScriptLineDto>>>;

public sealed class GetChapterScriptLinesQueryHandler
    : IRequestHandler<GetChapterScriptLinesQuery, Result<IReadOnlyList<ChapterScriptLineDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetChapterScriptLinesQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<ChapterScriptLineDto>>> Handle(GetChapterScriptLinesQuery q, CancellationToken ct)
    {
        var workspaceId = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == q.ChapterId)
            .Join(_db.Series, c => c.SeriesId, s => s.Id, (c, s) => (Guid?)s.WorkspaceId)
            .FirstOrDefaultAsync(ct);
        if (workspaceId is null)
            return Result<IReadOnlyList<ChapterScriptLineDto>>.Failure($"Chương {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (await _auth.GetMemberRoleAsync(q.UserId, workspaceId.Value, ct) is null)
            return Result<IReadOnlyList<ChapterScriptLineDto>>.Failure("Bạn không phải thành viên của Workspace này.", ResultErrorCodes.Forbidden);

        var lines = await _db.ScriptLines.AsNoTracking()
            .Where(l => l.ChapterId == q.ChapterId)
            .OrderBy(l => l.LineOrder)
            .ToListAsync(ct);
        var lineIds = lines.Select(l => l.Id).ToList();
        var links = (await _db.ScriptLineBibleLinks.AsNoTracking()
                .Where(k => lineIds.Contains(k.ScriptLineId))
                .Select(k => new { k.ScriptLineId, k.BibleEntryId })
                .ToListAsync(ct))
            .ToLookup(k => k.ScriptLineId, k => k.BibleEntryId);
        var panelIds = lines.Where(l => l.PanelId != null).Select(l => l.PanelId!.Value).Distinct().ToList();
        var panels = await _db.Panels.AsNoTracking()
            .Where(p => panelIds.Contains(p.Id))
            .Select(p => new { p.Id, p.PageId, p.Page.PageNumber, p.PanelNumber })
            .ToDictionaryAsync(p => p.Id, ct);

        IReadOnlyList<ChapterScriptLineDto> result = lines.Select(l =>
        {
            var p = l.PanelId is { } pid ? panels.GetValueOrDefault(pid) : null;
            return new ChapterScriptLineDto(l.Id, l.LineOrder, l.DialogueText, l.StageDirection, l.PanelId,
                links[l.Id].ToList(), l.NarrationMode, l.Kind, l.SpeakerLabel, l.Text,
                p?.PageId, p?.PageNumber, p?.PanelNumber,
                l.SfxFontFamily is null && l.SfxSizeLevel is null ? null : new ScriptLineSfxHint(l.SfxFontFamily, l.SfxSizeLevel));
        }).ToList();
        return Result<IReadOnlyList<ChapterScriptLineDto>>.Success(result);
    }
}
