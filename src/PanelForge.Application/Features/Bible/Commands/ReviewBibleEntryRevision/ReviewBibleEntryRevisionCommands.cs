using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.ReviewBibleEntryRevision;

/// <summary>
/// V2.6 (Q22): Writer, Editor hoặc Producer yêu cầu Artist vẽ lại kèm nhận xét (-> ReworkRequired).
/// Tự động thêm một bình luận gốc gắn với phiên bản concept đang nộp để hiện trong luồng hội thoại.
/// </summary>
public sealed record RequestReworkBibleEntryRevisionCommand(
    Guid SeriesId,
    Guid BibleEntryId,
    Guid RevisionId,
    Guid UserId,
    string Reason
) : IRequest<Result<BibleEntryRevisionDto>>;

public sealed class RequestReworkBibleEntryRevisionCommandHandler : IRequestHandler<RequestReworkBibleEntryRevisionCommand, Result<BibleEntryRevisionDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService? _authService;

    public RequestReworkBibleEntryRevisionCommandHandler(
        IPanelForgeDbContext dbContext,
        IWorkspaceAuthorizationService? authService = null)
    {
        _dbContext = dbContext;
        _authService = authService;
    }

    public async Task<Result<BibleEntryRevisionDto>> Handle(RequestReworkBibleEntryRevisionCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Reason))
            return Result<BibleEntryRevisionDto>.Failure("Lý do yêu cầu vẽ lại không được để trống.", ResultErrorCodes.Validation);

        var role = await GetSeriesMemberRoleAsync(cmd.UserId, cmd.SeriesId, ct);
        if (role is not (WorkspaceRole.Writer or WorkspaceRole.Editor or WorkspaceRole.Producer))
        {
            return Result<BibleEntryRevisionDto>.Failure(
                "Chỉ Writer, Editor hoặc Producer của Series mới có quyền yêu cầu vẽ lại.", ResultErrorCodes.Forbidden);
        }

        var bibleId = await _dbContext.SeriesBibles
            .Where(b => b.SeriesId == cmd.SeriesId)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);

        var entry = bibleId is null
            ? null
            : await _dbContext.BibleEntries
                .Include(e => e.Revisions).ThenInclude(r => r.Events)
                .FirstOrDefaultAsync(e => e.Id == cmd.BibleEntryId && e.SeriesBibleId == bibleId.Value, ct);

        if (entry is null)
            return Result<BibleEntryRevisionDto>.Failure("Mục Bible không tồn tại.", ResultErrorCodes.NotFound);

        var revision = entry.Revisions.FirstOrDefault(r => r.Id == cmd.RevisionId);
        if (revision is null)
            return Result<BibleEntryRevisionDto>.Failure("Revision không tồn tại.", ResultErrorCodes.NotFound);

        if (revision.IsLocked)
            return Result<BibleEntryRevisionDto>.Failure("Thiết kế này đã khoá Canon nên không yêu cầu vẽ lại được. Muốn đổi, Writer tạo thời kỳ mới.", ResultErrorCodes.CanonLocked);

        var targetConceptEventId = revision.CurrentConceptEventId;

        try
        {
            revision.RequestRework(cmd.UserId, cmd.Reason);
        }
        catch (InvalidOperationException ex)
        {
            return Result<BibleEntryRevisionDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        if (targetConceptEventId.HasValue)
        {
            var comment = BibleConceptComment.Create(
                revisionId: revision.Id,
                conceptEventId: targetConceptEventId.Value,
                authorId: cmd.UserId,
                body: $"[Yêu cầu vẽ lại]: {cmd.Reason.Trim()}"
            );
            _dbContext.BibleConceptComments.Add(comment);
        }

        await BibleNotifications.NotifyReworkRequestedAsync(_dbContext, cmd.SeriesId, entry, revision, cmd.UserId, cmd.Reason, ct);

        if (revision.ReworkRound >= 3)
        {
            await BibleNotifications.NotifyProducerReworkWarningAsync(_dbContext, cmd.SeriesId, entry, revision, ct);
        }

        entry.UpdatedBy = cmd.UserId.ToString();

        await _dbContext.SaveChangesAsync(ct);

        return Result<BibleEntryRevisionDto>.Success(BibleEntryRevisionDto.From(revision));
    }

    private async Task<WorkspaceRole?> GetSeriesMemberRoleAsync(Guid userId, Guid seriesId, CancellationToken ct)
    {
        if (_authService is not null)
        {
            var authRole = await _authService.GetSeriesMemberRoleAsync(userId, seriesId, ct);
            if (authRole.HasValue) return authRole;
        }

        if (_dbContext.SeriesMembers is not null)
        {
            var sm = await _dbContext.SeriesMembers.AsNoTracking()
                .FirstOrDefaultAsync(m => m.SeriesId == seriesId && m.UserId == userId && !m.IsDeleted, ct);
            if (sm != null) return sm.Role;
        }

        if (_dbContext.Series is not null)
        {
            var wsId = await _dbContext.Series.AsNoTracking()
                .Where(s => s.Id == seriesId)
                .Select(s => (Guid?)s.WorkspaceId)
                .FirstOrDefaultAsync(ct);

            if (wsId.HasValue)
            {
                if (_dbContext.StudioWorkspaces is not null)
                {
                    var isOwner = await _dbContext.StudioWorkspaces.AsNoTracking()
                        .AnyAsync(w => w.Id == wsId.Value && w.OwnerId == userId, ct);
                    if (isOwner) return WorkspaceRole.Producer;
                }

                if (_dbContext.WorkspaceMembers is not null)
                {
                    var isStudioProducer = await _dbContext.WorkspaceMembers.AsNoTracking()
                        .AnyAsync(m => m.WorkspaceId == wsId.Value && m.UserId == userId
                                       && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);
                    if (isStudioProducer) return WorkspaceRole.Producer;
                }
            }
        }

        return null;
    }
}
