using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Models;

namespace PanelForge.Application.Features.Bible.Commands.SetBibleDefaultStage;

/// <summary>
/// Q53: Writer chọn thời kỳ Mặc định của mục Bible (mặc định ban đầu là thời kỳ tạo đầu tiên).
/// Chương chưa chốt và chưa có chương trước dùng mục này sẽ kế thừa theo thời kỳ mới; chương đã chốt giữ nguyên.
/// </summary>
public sealed record SetBibleDefaultStageCommand(
    Guid SeriesId,
    Guid BibleEntryId,
    string StageName,
    Guid UserId
) : IRequest<Result<BibleEntryDto>>, ITransactionalCommand;

public sealed class SetBibleDefaultStageCommandHandler : IRequestHandler<SetBibleDefaultStageCommand, Result<BibleEntryDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IChapterCastInheritanceResolver _inheritanceResolver;

    public SetBibleDefaultStageCommandHandler(IPanelForgeDbContext dbContext, IChapterCastInheritanceResolver inheritanceResolver)
    {
        _dbContext = dbContext;
        _inheritanceResolver = inheritanceResolver;
    }

    public async Task<Result<BibleEntryDto>> Handle(SetBibleDefaultStageCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.StageName))
            return Result<BibleEntryDto>.Failure("Chọn một thời kỳ.", ResultErrorCodes.Validation);

        var entry = await _dbContext.BibleEntries
            .Include(e => e.Revisions).ThenInclude(r => r.Events)
            .Include(e => e.SeriesBible)
            .FirstOrDefaultAsync(e => e.Id == cmd.BibleEntryId && e.SeriesBible.SeriesId == cmd.SeriesId, ct);
        if (entry is null)
            return Result<BibleEntryDto>.Failure("Mục Bible không tồn tại.", ResultErrorCodes.NotFound);

        try
        {
            entry.SetDefaultStage(cmd.StageName);
        }
        catch (InvalidOperationException ex)
        {
            return Result<BibleEntryDto>.Failure(ex.Message, ResultErrorCodes.NotFound);
        }

        var display = BibleEntrySnapshot.From(entry, entry.GetDisplayRevision());
        entry.UpdateDetails(display.Description, display.DetailsJson, display.ReferenceImageUrl);
        entry.UpdatedBy = cmd.UserId.ToString();
        await _inheritanceResolver.ResolveInheritedAsync(cmd.SeriesId, 1, ct);
        await _dbContext.SaveChangesAsync(ct);

        return Result<BibleEntryDto>.Success(BibleEntryDto.From(entry));
    }
}
