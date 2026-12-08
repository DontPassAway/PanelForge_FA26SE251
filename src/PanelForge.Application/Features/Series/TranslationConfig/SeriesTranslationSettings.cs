using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Series.TranslationConfig;

/// <summary>Cách dịch của Series. API dịch nằm ở tuyến Dịch của Admin (plan 24), không chọn ở đây.</summary>
public sealed record SeriesTranslationSettingsDto(
    Guid SeriesId, IReadOnlyList<string> ReleaseLanguages, TranslationSettings Settings, uint? Version);

public sealed record GetSeriesTranslationSettingsQuery(Guid SeriesId) : IRequest<Result<SeriesTranslationSettingsDto>>;

public sealed record UpdateSeriesTranslationSettingsCommand(Guid SeriesId, TranslationSettings Settings, uint? ExpectedVersion)
    : IRequest<Result<SeriesTranslationSettingsDto>>, ITransactionalCommand;

public sealed class GetSeriesTranslationSettingsHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetSeriesTranslationSettingsQuery, Result<SeriesTranslationSettingsDto>>
{
    public async Task<Result<SeriesTranslationSettingsDto>> Handle(GetSeriesTranslationSettingsQuery request, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking().Where(s => s.Id == request.SeriesId)
            .Select(s => new { s.ReleaseLanguages }).SingleOrDefaultAsync(ct);
        if (series is null)
            return Result<SeriesTranslationSettingsDto>.Failure("Không tìm thấy Series.", ResultErrorCodes.NotFound);
        var config = await db.SeriesTranslationConfigs.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SeriesId == request.SeriesId, ct);
        return Result<SeriesTranslationSettingsDto>.Success(new(request.SeriesId, series.ReleaseLanguages,
            config?.ToSettings() ?? new(), config?.RowVersion));
    }
}

public sealed class UpdateSeriesTranslationSettingsHandler(IPanelForgeDbContext db)
    : IRequestHandler<UpdateSeriesTranslationSettingsCommand, Result<SeriesTranslationSettingsDto>>
{
    public async Task<Result<SeriesTranslationSettingsDto>> Handle(UpdateSeriesTranslationSettingsCommand request, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking().Where(s => s.Id == request.SeriesId)
            .Select(s => new { s.WorkspaceId, s.ReleaseLanguages }).SingleOrDefaultAsync(ct);
        if (series is null)
            return Result<SeriesTranslationSettingsDto>.Failure("Không tìm thấy Series.", ResultErrorCodes.NotFound);

        // Cùng một Series chỉ có một lần tạo cấu hình đầu tiên, kể cả khi cả hai client gửi version null.
        await db.LockWorkspaceAsync(series.WorkspaceId, ct);
        var config = await db.SeriesTranslationConfigs.SingleOrDefaultAsync(c => c.SeriesId == request.SeriesId, ct);
        if (request.ExpectedVersion != config?.RowVersion)
            return Conflict();
        if (request.Settings is null)
            return Result<SeriesTranslationSettingsDto>.Failure("Thiếu cấu hình dịch.", ResultErrorCodes.Validation);
        var isNew = config is null;
        config ??= SeriesTranslationConfig.Create(request.SeriesId);
        try { config.Update(request.Settings); }
        catch (ArgumentException ex)
        {
            return Result<SeriesTranslationSettingsDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
        if (isNew) db.SeriesTranslationConfigs.Add(config);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        return Result<SeriesTranslationSettingsDto>.Success(new(request.SeriesId, series.ReleaseLanguages,
            config.ToSettings(), config.RowVersion));
    }

    private static Result<SeriesTranslationSettingsDto> Conflict() =>
        Result<SeriesTranslationSettingsDto>.Failure("Cấu hình dịch vừa thay đổi. Vui lòng tải lại.", ResultErrorCodes.Conflict);
}
