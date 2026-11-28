using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Commands.RejectChangeRequest;

/// <summary>CF3 / BR-39: chấp nhận phản đối, đóng yêu cầu không sửa (Open → Rejected). Lý do bắt buộc, chỉ người tạo hoặc Producer của Series, khác người chịu trách nhiệm.</summary>
public sealed record RejectChangeRequestCommand(Guid ChapterId, Guid ChangeRequestId, Guid UserId, string? Reason)
    : IRequest<Result<ChangeRequestDto>>;

public sealed class RejectChangeRequestCommandHandler : IRequestHandler<RejectChangeRequestCommand, Result<ChangeRequestDto>>
{
    private readonly IPanelForgeDbContext _db;

    public RejectChangeRequestCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChangeRequestDto>> Handle(RejectChangeRequestCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Reason))
            return Result<ChangeRequestDto>.Failure("Từ chối yêu cầu sửa bắt buộc phải có lý do.", ResultErrorCodes.Validation);

        var loaded = await ChangeRequestRules.LoadAsync(_db, cmd.ChapterId, cmd.ChangeRequestId, ct);
        if (!loaded.IsSuccess)
            return Result<ChangeRequestDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var cr = loaded.Value!;
        if (cr.ResponsibleUserId == cmd.UserId)
            return Result<ChangeRequestDto>.Failure("Không thể tự đóng yêu cầu sửa của chính mình.", ResultErrorCodes.Forbidden);

        var isCreator = cr.CreatedByUserId == cmd.UserId;
        var isProducer = false;
        if (!isCreator)
        {
            var seriesId = await _db.Chapters.AsNoTracking()
                .Where(c => c.Id == cmd.ChapterId)
                .Select(c => (Guid?)c.SeriesId)
                .FirstOrDefaultAsync(ct);

            if (seriesId.HasValue)
            {
                if (_db.SeriesMembers is not null)
                {
                    isProducer = await _db.SeriesMembers.AsNoTracking()
                        .AnyAsync(sm => sm.SeriesId == seriesId.Value && sm.UserId == cmd.UserId && sm.Role == WorkspaceRole.Producer && !sm.IsDeleted, ct);
                }

                if (!isProducer && _db.Series is not null && _db.WorkspaceMembers is not null)
                {
                    var wsId = await _db.Series.AsNoTracking()
                        .Where(s => s.Id == seriesId.Value)
                        .Select(s => (Guid?)s.WorkspaceId)
                        .FirstOrDefaultAsync(ct);
                    if (wsId.HasValue)
                    {
                        isProducer = await _db.WorkspaceMembers.AsNoTracking()
                            .AnyAsync(m => m.WorkspaceId == wsId.Value && m.UserId == cmd.UserId && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);
                    }
                }
            }
        }

        if (!isCreator && !isProducer)
        {
            return Result<ChangeRequestDto>.Failure("Chỉ người tạo yêu cầu sửa hoặc Producer của Series mới có quyền đóng Rejected.", ResultErrorCodes.Forbidden);
        }

        try { cr.Reject(cmd.UserId, cmd.Reason); }
        catch (InvalidOperationException ex) { return Result<ChangeRequestDto>.Failure(ex.Message, ResultErrorCodes.Conflict); }

        cr.UpdatedBy = cmd.UserId.ToString();
        await _db.SaveChangesAsync(ct);
        return Result<ChangeRequestDto>.Success(ChangeRequestDto.From(cr));
    }
}
