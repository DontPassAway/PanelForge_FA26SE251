using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Collaboration;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesCollaborations;

/// <summary>
/// Spec V3 §15.1 bước 3: chủ Series viết riêng đề nghị một Studio sản xuất. Studio lấy theo email Producer; email ứng với
/// nhiều Studio thì client phải gửi <c>StudioWorkspaceId</c> (400 kèm danh sách). COL-06: đã có hợp tác Pending/Active → 409.
/// </summary>
public sealed record ProposeSeriesCollaborationCommand(
    Guid SourceSeriesId, Guid UserId, string ProducerEmail, IReadOnlyList<Guid> SampleChapterIds,
    bool TermsAccepted, string? Message = null, Guid? StudioWorkspaceId = null) : IRequest<Result<SeriesCollaborationDto>>;

public sealed record WithdrawSeriesCollaborationCommand(Guid CollaborationId, Guid UserId) : IRequest<Result<SeriesCollaborationDto>>;

public sealed record DeclineSeriesCollaborationCommand(Guid CollaborationId, Guid UserId, string Reason) : IRequest<Result<SeriesCollaborationDto>>;

public sealed class SeriesCollaborationCommandHandlers(IPanelForgeDbContext db) :
    IRequestHandler<ProposeSeriesCollaborationCommand, Result<SeriesCollaborationDto>>,
    IRequestHandler<WithdrawSeriesCollaborationCommand, Result<SeriesCollaborationDto>>,
    IRequestHandler<DeclineSeriesCollaborationCommand, Result<SeriesCollaborationDto>>
{
    private static Result<SeriesCollaborationDto> Fail(string message, string code, object? details = null) =>
        Result<SeriesCollaborationDto>.Failure(message, code, details);

    public async Task<Result<SeriesCollaborationDto>> Handle(ProposeSeriesCollaborationCommand cmd, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking()
            .Where(s => s.Id == cmd.SourceSeriesId)
            .Select(s => new { s.Id, s.Title, s.Workspace.Kind, s.Workspace.OwnerId })
            .FirstOrDefaultAsync(ct);
        if (series is null) return Fail("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (series.Kind != WorkspaceKind.Personal || series.OwnerId != cmd.UserId)
            return Fail("Chỉ chủ Series trong không gian viết riêng được đề nghị hợp tác.", ResultErrorCodes.Forbidden);

        if (await db.SeriesCollaborations.AnyAsync(c => c.SourceSeriesId == series.Id
                && (c.Status == SeriesCollaborationStatus.Pending || c.Status == SeriesCollaborationStatus.Active), ct))
            return Fail("Series này đang có đề nghị chờ hoặc hợp tác đang chạy (COL-06).", ResultErrorCodes.Conflict);

        var chapterIds = (cmd.SampleChapterIds ?? []).Distinct().ToList();
        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => chapterIds.Contains(c.Id) && c.SeriesId == series.Id && c.Status != ChapterStatus.Archived)
            .Select(c => new
            {
                c.Id,
                c.ChapterNumber,
                LatestVersionId = db.ScriptVersions.Where(v => v.ChapterId == c.Id)
                    .OrderByDescending(v => v.VersionNumber).Select(v => (Guid?)v.Id).FirstOrDefault()
            })
            .ToListAsync(ct);
        if (chapters.Count != chapterIds.Count)
            return Fail("Chương mẫu phải thuộc Series này.", ResultErrorCodes.Validation);
        if (chapters.FirstOrDefault(c => c.LatestVersionId is null) is { } unsaved)
            return Fail($"Chương {unsaved.ChapterNumber} chưa có bản kịch bản đã lưu.", ResultErrorCodes.Validation);

        var email = (cmd.ProducerEmail ?? string.Empty).Trim().ToLowerInvariant();
        var producer = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email && u.IsActive, ct);
        var producerStudioIds = SeriesCollaborationAccess.ProducerStudioIds(db, producer?.Id ?? Guid.Empty);
        var studios = producer is null
            ? []
            : await db.StudioWorkspaces.AsNoTracking()
                .Where(w => producerStudioIds.Contains(w.Id))
                .OrderBy(w => w.Name)
                .Select(w => new CollaborationStudioOptionDto(w.Id, w.Name))
                .ToListAsync(ct);
        if (studios.Count == 0)
            return Fail("Không tìm thấy Studio có Producer dùng email này.", ResultErrorCodes.NotFound);

        CollaborationStudioOptionDto? studio;
        if (cmd.StudioWorkspaceId is { } studioId)
        {
            studio = studios.FirstOrDefault(s => s.Id == studioId);
            if (studio is null) return Fail("Producer này không thuộc Studio đã chọn.", ResultErrorCodes.NotFound);
        }
        else if (studios.Count > 1)
            return Fail("Producer này làm ở nhiều Studio. Chọn một Studio.", ResultErrorCodes.Validation, studios);
        else
            studio = studios[0];

        SeriesCollaboration collaboration;
        try
        {
            collaboration = SeriesCollaboration.Propose(series.Id, studio.Id, cmd.UserId, cmd.Message, cmd.TermsAccepted,
                chapters.Select(c => new SeriesCollaborationSample(c.Id, c.LatestVersionId!.Value)).ToList());
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Validation);
        }

        db.SeriesCollaborations.Add(collaboration);
        db.Notifications.Add(Notification.Create(producer!.Id, NotificationType.CollaborationProposed,
            "Đề nghị hợp tác mới", $"Có đề nghị sản xuất Series \"{series.Title}\" gửi tới {studio.Name}."));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, "ux_series_collaborations_source_open"))
        {
            return Fail("Series này đang có đề nghị chờ hoặc hợp tác đang chạy (COL-06).", ResultErrorCodes.Conflict);
        }

        return Result<SeriesCollaborationDto>.Success((await SeriesCollaborationAccess.ToDtosAsync(db, [collaboration], ct))[0]);
    }

    public async Task<Result<SeriesCollaborationDto>> Handle(WithdrawSeriesCollaborationCommand cmd, CancellationToken ct)
    {
        var collaboration = await db.SeriesCollaborations.FirstOrDefaultAsync(c => c.Id == cmd.CollaborationId, ct);
        if (collaboration is null || collaboration.ProposedByUserId != cmd.UserId)
            return Fail("Không tìm thấy đề nghị hợp tác.", ResultErrorCodes.NotFound);

        if (Apply(collaboration.Withdraw) is { } failed) return failed;
        await db.SaveChangesAsync(ct);
        return Result<SeriesCollaborationDto>.Success((await SeriesCollaborationAccess.ToDtosAsync(db, [collaboration], ct))[0]);
    }

    public async Task<Result<SeriesCollaborationDto>> Handle(DeclineSeriesCollaborationCommand cmd, CancellationToken ct)
    {
        var collaboration = await db.SeriesCollaborations.FirstOrDefaultAsync(c => c.Id == cmd.CollaborationId, ct);
        if (collaboration is null || !await SeriesCollaborationAccess.IsProducerOfAsync(db, cmd.UserId, collaboration.StudioWorkspaceId, ct))
            return Fail("Không tìm thấy đề nghị hợp tác.", ResultErrorCodes.NotFound);

        if (Apply(() => collaboration.Decline(cmd.UserId, cmd.Reason)) is { } failed) return failed;
        var title = await db.Series.Where(s => s.Id == collaboration.SourceSeriesId).Select(s => s.Title).FirstAsync(ct);
        db.Notifications.Add(Notification.Create(collaboration.ProposedByUserId, NotificationType.CollaborationDeclined,
            "Đề nghị hợp tác bị từ chối", $"Studio từ chối sản xuất \"{title}\": {collaboration.DeclineReason}",
            seriesId: collaboration.SourceSeriesId));
        await db.SaveChangesAsync(ct);
        return Result<SeriesCollaborationDto>.Success((await SeriesCollaborationAccess.ToDtosAsync(db, [collaboration], ct))[0]);
    }

    private static Result<SeriesCollaborationDto>? Apply(Action rule)
    {
        try
        {
            rule();
            return null;
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Validation);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Conflict);
        }
    }
}
