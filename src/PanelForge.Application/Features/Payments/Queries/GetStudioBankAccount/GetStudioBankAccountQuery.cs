using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;

namespace PanelForge.Application.Features.Payments.Queries.GetStudioBankAccount;

/// <summary>Tài khoản ngân hàng Studio đang nhận tiền mở khoá và lịch sử thay đổi (Q52). Producer/Owner và Publisher của Studio xem.</summary>
public sealed record GetStudioBankAccountQuery(Guid UserId, Guid WorkspaceId, int HistoryLimit = 20)
    : IRequest<Result<StudioBankAccountResponseDto>>;

public sealed class GetStudioBankAccountQueryHandler
    : IRequestHandler<GetStudioBankAccountQuery, Result<StudioBankAccountResponseDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetStudioBankAccountQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<StudioBankAccountResponseDto>> Handle(GetStudioBankAccountQuery q, CancellationToken ct)
    {
        if (!await StudioBank.CanViewAsync(_db, q.WorkspaceId, q.UserId, ct))
            return Result<StudioBankAccountResponseDto>.Failure(
                "Chỉ Producer hoặc Publisher của Studio xem được tài khoản nhận tiền.", ResultErrorCodes.Forbidden);

        var history = await _db.StudioBankAccounts
            .AsNoTracking()
            .Where(a => a.WorkspaceId == q.WorkspaceId && !a.IsDeleted)
            .OrderByDescending(a => a.CreatedAt)
            .Take(Math.Clamp(q.HistoryLimit, 1, 100))
            .Select(a => new PlatformBankAccountDto(
                a.BankBin,
                a.BankName,
                a.AccountNo,
                a.AccountName,
                true,
                a.CreatedAt,
                _db.Users.Where(u => u.Id == a.ChangedByUserId).Select(u => u.FullName).FirstOrDefault()))
            .ToListAsync(ct);

        return Result<StudioBankAccountResponseDto>.Success(new StudioBankAccountResponseDto(
            history.FirstOrDefault(),
            history,
            await StudioBank.CanManageAsync(_db, q.WorkspaceId, q.UserId, ct)));
    }
}
