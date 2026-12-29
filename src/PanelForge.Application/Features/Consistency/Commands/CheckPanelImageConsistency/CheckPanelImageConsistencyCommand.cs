using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Commands.CheckPanelImageConsistency;

/// <summary>
/// So ảnh một Panel với character sheet đã khoá. Quyền Producer/Editor/Artist ở controller (Artist phải là Artist của series);
/// chương chỉ đọc không ghi finding mới (BR-12).
/// </summary>
public sealed record CheckPanelImageConsistencyCommand(Guid PanelId, Guid UserId, string? RevisionRef, decimal? Threshold)
    : IRequest<Result<ImageConsistencyResultDto>>;

public sealed class CheckPanelImageConsistencyCommandHandler
    : IRequestHandler<CheckPanelImageConsistencyCommand, Result<ImageConsistencyResultDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IImageConsistencyService _vision;

    public CheckPanelImageConsistencyCommandHandler(IPanelForgeDbContext db, IImageConsistencyService vision)
    {
        _db = db;
        _vision = vision;
    }

    public async Task<Result<ImageConsistencyResultDto>> Handle(CheckPanelImageConsistencyCommand cmd, CancellationToken ct)
    {
        var chapter = await (from panel in _db.Panels.AsNoTracking()
                             join page in _db.Pages.AsNoTracking() on panel.PageId equals page.Id
                             join c in _db.Chapters.AsNoTracking() on page.ChapterId equals c.Id
                             where panel.Id == cmd.PanelId
                             select c).FirstOrDefaultAsync(ct);
        if (chapter is null)
            return Result<ImageConsistencyResultDto>.Failure("Khung tranh này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (!chapter.IsContentEditable)
            return Result<ImageConsistencyResultDto>.Failure(
                $"Chapter đang ở trạng thái {chapter.Status} (chỉ đọc), không chạy kiểm tra mới.", ResultErrorCodes.Conflict);

        // Artist tự kiểm panel trước khi nộp, nhưng chỉ trong series mình là Artist (Vision tốn quota của Studio)
        var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId)
            .Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var workspaceRole = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && m.UserId == cmd.UserId && m.Status == WorkspaceMemberStatus.Active)
            .Select(m => (WorkspaceRole?)m.Role).FirstOrDefaultAsync(ct);
        if (workspaceRole is { } studioRole && studioRole != WorkspaceRole.Producer
            && !await SeriesCapabilities.HasRoleAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, WorkspaceRole.Artist, ct)
            && !await SeriesCapabilities.HasRoleAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, WorkspaceRole.Editor, ct))
            return Result<ImageConsistencyResultDto>.Failure(
                "Chỉ Artist của series này mới tự kiểm ảnh panel được.", ResultErrorCodes.Forbidden);

        try
        {
            return Result<ImageConsistencyResultDto>.Success(
                await _vision.CheckPanelConsistencyAsync(cmd.PanelId, cmd.RevisionRef, cmd.Threshold, cmd.UserId, ct));
        }
        catch (KeyNotFoundException ex)
        {
            return Result<ImageConsistencyResultDto>.Failure(ex.Message, ResultErrorCodes.NotFound);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ImageConsistencyResultDto>.Failure(ex.Message, (ex as AiCallException)?.Code ?? ResultErrorCodes.Validation);
        }
    }
}
