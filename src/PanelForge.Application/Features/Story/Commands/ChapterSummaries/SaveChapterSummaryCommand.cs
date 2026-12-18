using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

using Microsoft.EntityFrameworkCore;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Commands.ChapterSummaries;

public sealed record SaveChapterSummaryCommand(Guid SeriesId, Guid ChapterId, Guid UserId, string Text,
    ChapterSummarySource Source, Guid? SuggestionId, uint? RowVersion) : IRequest<Result<ChapterSummaryDto>>;

public sealed class SaveChapterSummaryCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<SaveChapterSummaryCommand, Result<ChapterSummaryDto>>
{
    public async Task<Result<ChapterSummaryDto>> Handle(SaveChapterSummaryCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<ChapterSummaryDto>("Series Writer, Editor or Producer required.");
        var chapter = await StoryAccess.FindChapterAsync(db, cmd.SeriesId, cmd.ChapterId, ct);
        if (chapter == null) return Result<ChapterSummaryDto>.Failure("Chapter not found.", ResultErrorCodes.NotFound);
        if (chapter.ScriptStatus != ScriptStatus.Frozen || chapter.FrozenScriptVersionId is not Guid version)
            return Result<ChapterSummaryDto>.Failure("The chapter requires a Frozen script version.", ResultErrorCodes.Conflict);
        var summary = await db.ChapterSummaries.SingleOrDefaultAsync(x => x.ChapterId == chapter.Id, ct);
        if (cmd.RowVersion != summary?.RowVersion) return StoryAccess.Stale<ChapterSummaryDto>("Summary");
        if (cmd.Source == ChapterSummarySource.AiAccepted && !await db.AiSuggestions.AnyAsync(s =>
            s.Id == cmd.SuggestionId && s.ChapterId == chapter.Id && s.Kind == AiSuggestionKind.ChapterRecap, ct))
            return Result<ChapterSummaryDto>.Failure("A recap suggestion for this chapter is required.", ResultErrorCodes.Validation);
        var error = StoryAccess.Apply<ChapterSummaryDto>(() =>
        {
            if (summary == null)
            {
                summary = new ChapterSummary(chapter.Id, version, cmd.Text, cmd.Source, cmd.SuggestionId, cmd.UserId);
                db.ChapterSummaries.Add(summary);
            }
            else summary.Update(version, cmd.Text, cmd.Source, cmd.SuggestionId, cmd.UserId);
        });
        if (error != null) return error;
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, summary!, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return StoryAccess.Stale<ChapterSummaryDto>("Summary"); }
        catch (DbUpdateException) when (cmd.RowVersion == null)
        {
            if (await db.ChapterSummaries.AsNoTracking().AnyAsync(s => s.ChapterId == chapter.Id, ct))
                return StoryAccess.Stale<ChapterSummaryDto>("Summary");
            throw;
        }
        return Result<ChapterSummaryDto>.Success(ChapterSummaryDto.From(summary!, chapter));
    }
}
