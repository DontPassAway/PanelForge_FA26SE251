using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Panels.Common;

namespace PanelForge.Application.Features.Panels.Commands.AssignPanelScriptLines;

/// <summary>
/// V1.2: đặt tập ScriptLine neo vào Panel (thay thế tập cũ). Mỗi dòng neo tối đa một Panel nên dòng đang neo
/// ở Panel khác sẽ chuyển sang đây; dòng cũ của Panel không còn trong danh sách bị nhả (PanelId = null).
/// ScriptLine không đổi nội dung, nên phân trang lại chỉ cần gọi lại lệnh này.
/// </summary>
public sealed record AssignPanelScriptLinesCommand(Guid PanelId, IReadOnlyList<Guid> ScriptLineIds, Guid UserId)
    : IRequest<Result<IReadOnlyList<Guid>>>, ITransactionalCommand;

public sealed class AssignPanelScriptLinesCommandHandler
    : IRequestHandler<AssignPanelScriptLinesCommand, Result<IReadOnlyList<Guid>>>
{
    private readonly IPanelForgeDbContext _db;

    public AssignPanelScriptLinesCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<Guid>>> Handle(AssignPanelScriptLinesCommand command, CancellationToken ct)
    {
        var panel = await _db.Panels.Include(p => p.Page).FirstOrDefaultAsync(p => p.Id == command.PanelId, ct);
        if (panel is null)
            return Result<IReadOnlyList<Guid>>.Failure("Khung tranh này không tồn tại hoặc đã bị xoá.");
        if (await ChapterEditGuard.ReadOnlyReasonAsync(_db, panel.Page.ChapterId, ct) is { } readOnly)
            return Result<IReadOnlyList<Guid>>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        // Chỉ người giữ việc đang làm của phần này mới ghi (không đè phần đã chuyển giao cho người khác)
        var outOfScope = await WorkScopeGuard.DenyAsync(_db, command.UserId, panel.PageId, panel.Id, ct, layout: true);
        if (outOfScope?.Code == ResultErrorCodes.PageAwaitingReview)
            return Result<IReadOnlyList<Guid>>.Failure(outOfScope.Message, outOfScope.Code);
        if (await ScriptLayoutLock.StructureDeniedAsync(_db, panel.Page.ChapterId, command.UserId, ct) is { } locked)
            return Result<IReadOnlyList<Guid>>.Failure(locked.Message, locked.Code);
        if (outOfScope is not null)
            return Result<IReadOnlyList<Guid>>.Failure(outOfScope.Message, outOfScope.Code);

        var wanted = command.ScriptLineIds.Distinct().ToList();
        var lines = await _db.ScriptLines
            .Where(l => wanted.Contains(l.Id) || l.PanelId == panel.Id)
            .Select(l => new { Line = l, ChapterId = l.ChapterId })
            .ToListAsync(ct);

        var missing = wanted.Except(lines.Select(x => x.Line.Id)).ToList();
        if (missing.Count > 0)
            return Result<IReadOnlyList<Guid>>.Failure($"ScriptLine {missing[0]} không tồn tại.");
        if (lines.Any(x => wanted.Contains(x.Line.Id) && x.ChapterId != panel.Page.ChapterId))
            return Result<IReadOnlyList<Guid>>.Failure("ScriptLine và Panel phải thuộc cùng một Chapter.");

        // Dòng đang neo ở khung của trang khác: kéo sang đây là sửa bố cục trang đó, nên phải có quyền ghi trang đó
        // (không lấy dòng khỏi trang người khác đang giữ, đang chờ duyệt hay đã duyệt).
        var sourcePanelIds = lines
            .Where(x => wanted.Contains(x.Line.Id) && x.Line.PanelId is { } from && from != panel.Id)
            .Select(x => x.Line.PanelId!.Value).Distinct().ToList();
        var sourcePageIds = await _db.Panels.AsNoTracking()
            .Where(p => sourcePanelIds.Contains(p.Id) && p.PageId != panel.PageId)
            .Select(p => p.PageId).Distinct().ToListAsync(ct);
        foreach (var sourcePageId in sourcePageIds)
            if (await WorkScopeGuard.DenyAsync(_db, command.UserId, sourcePageId, null, ct, layout: true) is { } sourceDenied)
                return Result<IReadOnlyList<Guid>>.Failure(sourceDenied.Message, sourceDenied.Code);

        foreach (var x in lines)
            x.Line.AssignToPanel(wanted.Contains(x.Line.Id) ? panel.Id : null);

        await _db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<Guid>>.Success(wanted);
    }
}
