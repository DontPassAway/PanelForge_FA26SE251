using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.SetChapterCastRevision;

namespace PanelForge.Application.Features.Bible.Queries.PreviewChapterCastRevision;

/// <summary>
/// TASK-28 / Q23 điểm 6: xem trước (dry-run) việc Writer đổi bản cho thực thể của chương.
/// Chạy đúng logic của <see cref="SetChapterCastRevisionCommand"/> rồi hoàn tác, không lưu gì,
/// để Writer thấy các chương sau sẽ kế thừa theo và các chương đã đóng băng bị cảnh báo trước khi xác nhận.
/// </summary>
public sealed record PreviewChapterCastRevisionQuery(
    Guid ChapterId,
    Guid BibleEntryId,
    Guid? RevisionId,
    Guid UserId
) : IRequest<Result<SetChapterCastRevisionResultDto>>;

public sealed class PreviewChapterCastRevisionQueryHandler
    : IRequestHandler<PreviewChapterCastRevisionQuery, Result<SetChapterCastRevisionResultDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IChapterCastInheritanceResolver _inheritanceResolver;

    public PreviewChapterCastRevisionQueryHandler(
        IPanelForgeDbContext dbContext,
        IChapterCastInheritanceResolver inheritanceResolver)
    {
        _dbContext = dbContext;
        _inheritanceResolver = inheritanceResolver;
    }

    public async Task<Result<SetChapterCastRevisionResultDto>> Handle(
        PreviewChapterCastRevisionQuery query,
        CancellationToken ct)
    {
        try
        {
            var change = await new ChapterCastRevisionChange(_dbContext, _inheritanceResolver)
                .ApplyAsync(query.ChapterId, query.BibleEntryId, query.RevisionId, query.UserId, ct);

            return change.IsSuccess
                ? Result<SetChapterCastRevisionResultDto>.Success(change.Value.ToDto())
                : Result<SetChapterCastRevisionResultDto>.Failure(change.ErrorMessage!, change.ErrorCode);
        }
        finally
        {
            _dbContext.DiscardChanges();
        }
    }
}
