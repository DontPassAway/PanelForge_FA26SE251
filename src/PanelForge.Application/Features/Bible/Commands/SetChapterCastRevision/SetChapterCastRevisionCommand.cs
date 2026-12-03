using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.SetChapterCastRevision;

public sealed record SetChapterCastRevisionResultDto(
    Guid ChapterId,
    Guid BibleEntryId,
    Guid? BoundRevisionId,
    bool ChosenByWriter,
    IReadOnlyList<decimal> AffectedChapterNumbers,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// BIB-13 (Q18, Q19, Q23, Q24): Writer đổi bản cho chương hoặc trả về bản kế thừa.
/// Chỉ áp dụng khi kịch bản chưa Frozen. Tính lại kế thừa cho các chương phía sau
/// và cảnh báo các chương sau đã Frozen với bản khác.
/// </summary>
public sealed record SetChapterCastRevisionCommand(
    Guid ChapterId,
    Guid BibleEntryId,
    Guid? RevisionId,
    Guid UserId
) : IRequest<Result<SetChapterCastRevisionResultDto>>;

public sealed class SetChapterCastRevisionCommandHandler
    : IRequestHandler<SetChapterCastRevisionCommand, Result<SetChapterCastRevisionResultDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IChapterCastInheritanceResolver _inheritanceResolver;

    public SetChapterCastRevisionCommandHandler(
        IPanelForgeDbContext dbContext,
        IChapterCastInheritanceResolver inheritanceResolver)
    {
        _dbContext = dbContext;
        _inheritanceResolver = inheritanceResolver;
    }

    public async Task<Result<SetChapterCastRevisionResultDto>> Handle(
        SetChapterCastRevisionCommand cmd,
        CancellationToken ct)
    {
        var change = await new ChapterCastRevisionChange(_dbContext, _inheritanceResolver)
            .ApplyAsync(cmd.ChapterId, cmd.BibleEntryId, cmd.RevisionId, cmd.UserId, ct);

        if (!change.IsSuccess)
        {
            return Result<SetChapterCastRevisionResultDto>.Failure(change.ErrorMessage!, change.ErrorCode);
        }

        var applied = change.Value;

        // Ghi Audit log (BR-18, Q23)
        var workspaceId = await _dbContext.Series
            .Where(s => s.Id == applied.Chapter.SeriesId)
            .Select(s => (Guid?)s.WorkspaceId)
            .FirstOrDefaultAsync(ct);

        _dbContext.AuditLogs.Add(AuditLog.Create(
            action: "SET_CHAPTER_CAST_REVISION",
            entityName: nameof(ChapterBibleBinding),
            entityId: $"{applied.Chapter.Id}:{cmd.BibleEntryId}",
            workspaceId: workspaceId,
            userId: cmd.UserId,
            details: $"Đổi bản thực thể '{applied.Entry.Name}' cho Chương {applied.Chapter.ChapterNumber:0.##} thành {(cmd.RevisionId.HasValue ? cmd.RevisionId.Value.ToString() : "bản kế thừa")} (ChosenByWriter={applied.Binding.ChosenByWriter})."));

        await _dbContext.SaveChangesAsync(ct);

        return Result<SetChapterCastRevisionResultDto>.Success(applied.ToDto());
    }
}
