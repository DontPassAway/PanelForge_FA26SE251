using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Commands;

/// <summary>
/// CF3 bước 5 (BR-21): Editor/Producer phân loại một finding đang mở: Confirmed, Rejected, Ignored (bắt buộc lý do)
/// hoặc NeedsClarification (bắt buộc câu hỏi). Chỉ người, không phải AI hay code, kết luận.
/// </summary>
public sealed record TriageConsistencyFindingCommand(
    Guid ChapterId, Guid FindingId, Guid UserId, ConsistencyFindingStatus Decision, string? Note)
    : IRequest<Result<ConsistencyFindingDto>>, ITransactionalCommand;

public sealed class TriageConsistencyFindingCommandHandler
    : IRequestHandler<TriageConsistencyFindingCommand, Result<ConsistencyFindingDto>>
{
    private readonly IPanelForgeDbContext _db;

    public TriageConsistencyFindingCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ConsistencyFindingDto>> Handle(TriageConsistencyFindingCommand cmd, CancellationToken ct)
    {
        // Cùng khoá chương với lượt kiểm (RunConsistencyCheck): triage không xen giữa lúc lượt kiểm đang đóng/mở lại finding
        await _db.LockChapterAsync(cmd.ChapterId, ct);
        var finding = await _db.ConsistencyFindings
            .FirstOrDefaultAsync(f => f.Id == cmd.FindingId && f.ChapterId == cmd.ChapterId, ct);
        if (finding is null)
            return Result<ConsistencyFindingDto>.Failure("Finding không tồn tại trong Chapter này.", ResultErrorCodes.NotFound);

        try
        {
            finding.Triage(cmd.Decision, cmd.Note, cmd.UserId);
        }
        catch (ArgumentException ex)
        {
            return Result<ConsistencyFindingDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ConsistencyFindingDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        finding.UpdatedBy = cmd.UserId.ToString();
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // xmin (BR-11): finding vừa đổi bởi lượt kiểm ảnh/AI hoặc người khác → không ghi đè lặng lẽ
            return Result<ConsistencyFindingDto>.Failure(
                "Finding vừa được cập nhật bởi lượt kiểm khác hoặc người khác. Tải lại rồi quyết định lại.", ResultErrorCodes.StaleData);
        }
        return Result<ConsistencyFindingDto>.Success(ConsistencyFindingDto.From(finding));
    }
}

/// <summary>Danh sách finding của Chapter (thành viên Workspace), lọc tuỳ chọn theo trạng thái; lỗi mở và nặng trước.</summary>
public sealed record GetConsistencyFindingsQuery(Guid ChapterId, ConsistencyFindingStatus? Status = null)
    : IRequest<Result<IReadOnlyList<ConsistencyFindingDto>>>;

public sealed class GetConsistencyFindingsQueryHandler
    : IRequestHandler<GetConsistencyFindingsQuery, Result<IReadOnlyList<ConsistencyFindingDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetConsistencyFindingsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<ConsistencyFindingDto>>> Handle(GetConsistencyFindingsQuery q, CancellationToken ct)
    {
        if (!await _db.Chapters.AsNoTracking().AnyAsync(c => c.Id == q.ChapterId, ct))
            return Result<IReadOnlyList<ConsistencyFindingDto>>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var query = _db.ConsistencyFindings.AsNoTracking().Where(f => f.ChapterId == q.ChapterId);
        if (q.Status is { } status) query = query.Where(f => f.Status == status);

        var findings = await query.ToListAsync(ct);
        return Result<IReadOnlyList<ConsistencyFindingDto>>.Success(
            ConsistencyFindingOrdering.Order(findings).Select(ConsistencyFindingDto.From).ToList());
    }
}
