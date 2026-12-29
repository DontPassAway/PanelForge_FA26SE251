using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Series.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Series.Commands.SetSeriesSchedulePolicy;

/// <summary>SWS-D15 / SWS-D17: Producer đặt chính sách khoá người duyệt và nhịp nhắc việc cho Series.</summary>
public sealed record SetSeriesSchedulePolicyCommand(
    Guid SeriesId,
    Guid UserId,
    ReviewerLockPolicy ReviewerLockPolicy,
    SlaPreset SlaPreset
) : IRequest<Result<SeriesDto>>;

public sealed class SetSeriesSchedulePolicyCommandHandler(
    IPanelForgeDbContext db,
    IWorkspaceAuthorizationService auth) : IRequestHandler<SetSeriesSchedulePolicyCommand, Result<SeriesDto>>
{
    public async Task<Result<SeriesDto>> Handle(SetSeriesSchedulePolicyCommand cmd, CancellationToken ct)
    {
        var series = await db.Series
            .Include(s => s.Chapters)
            .FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);

        if (series is null)
            return Result<SeriesDto>.Failure("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        if (!await auth.IsOwnerOrProducerAsync(cmd.UserId, series.WorkspaceId, ct))
            return Result<SeriesDto>.Failure("Chỉ Producer được chỉnh chính sách lịch và khoá duyệt của Series.", ResultErrorCodes.Forbidden);

        try
        {
            series.SetSchedulePolicy(cmd.ReviewerLockPolicy, cmd.SlaPreset);
            series.UpdatedBy = cmd.UserId.ToString();
        }
        catch (ArgumentOutOfRangeException)
        {
            return Result<SeriesDto>.Failure("Chính sách khoá duyệt hoặc nhịp nhắc việc không hợp lệ.", ResultErrorCodes.Validation);
        }

        await db.SaveChangesAsync(ct);
        return Result<SeriesDto>.Success(await SeriesDtoMapper.ToDtoAsync(db, series, canEditBasics: true, ct));
    }
}
