using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using Microsoft.EntityFrameworkCore;

namespace PanelForge.Application.Features.Payments.Commands.UpdateStudioBankAccount;

/// <summary>
/// Q52: Producer/Owner đổi tài khoản ngân hàng Studio nhận tiền mở khoá chương bằng VietQR. Như tài khoản nền tảng, đổi
/// tài khoản là chuyển hướng dòng tiền nên bắt buộc 2FA, ghi bản ghi mới (append-only) và audit log. Đơn Pending đã tạo
/// giữ tài khoản cũ in trên mã QR.
/// </summary>
public sealed record UpdateStudioBankAccountCommand(
    Guid UserId,
    Guid WorkspaceId,
    string BankBin,
    string BankName,
    string AccountNo,
    string AccountName,
    string TwoFactorCode
) : IRequest<Result<PlatformBankAccountDto>>;

public sealed class UpdateStudioBankAccountCommandHandler
    : IRequestHandler<UpdateStudioBankAccountCommand, Result<PlatformBankAccountDto>>
{
    public const string AuditAction = "STUDIO_BANK_ACCOUNT_CHANGED";

    private readonly IPanelForgeDbContext _db;
    private readonly ITotpService _totp;

    public UpdateStudioBankAccountCommandHandler(IPanelForgeDbContext db, ITotpService totp)
    {
        _db = db;
        _totp = totp;
    }

    public async Task<Result<PlatformBankAccountDto>> Handle(UpdateStudioBankAccountCommand command, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, ct);
        if (user is null || !user.IsActive)
            return Result<PlatformBankAccountDto>.Failure("Người dùng không tồn tại hoặc đã bị vô hiệu hóa.", ResultErrorCodes.Unauthorized);

        if (!await StudioBank.CanManageAsync(_db, command.WorkspaceId, user.Id, ct))
            return Result<PlatformBankAccountDto>.Failure(
                "Chỉ Producer của Studio đổi được tài khoản nhận tiền.", ResultErrorCodes.Forbidden);

        if (!user.TwoFactorEnabled)
            return Result<PlatformBankAccountDto>.Failure(
                "Bật xác thực hai lớp (2FA) cho tài khoản trước khi đổi tài khoản nhận tiền.", ResultErrorCodes.Forbidden);

        if (SecondFactor.Verify(user, _totp, command.TwoFactorCode) is SecondFactor.Outcome.Invalid or SecondFactor.Outcome.AlreadyUsed)
            return Result<PlatformBankAccountDto>.Failure(
                "Mã 2FA hoặc mã khôi phục không đúng, đã hết hạn hoặc đã được dùng.", ResultErrorCodes.Validation);

        StudioBankAccount account;
        try
        {
            account = StudioBankAccount.Create(
                command.WorkspaceId, command.BankBin, command.BankName, command.AccountNo, command.AccountName, user.Id);
        }
        catch (ArgumentException ex)
        {
            return Result<PlatformBankAccountDto>.Failure(ex.Message.Split(" (Parameter")[0], ResultErrorCodes.Validation);
        }

        var previous = await StudioBank.CurrentAsync(_db, command.WorkspaceId, ct);

        _db.StudioBankAccounts.Add(account);
        _db.AuditLogs.Add(AuditLog.Create(
            action: AuditAction,
            entityName: nameof(StudioBankAccount),
            entityId: account.Id.ToString(),
            userId: user.Id,
            details: $"Đổi tài khoản nhận tiền của Studio {command.WorkspaceId}: " +
                     $"{Describe(previous?.Name, previous?.AccountNo)} → {Describe(account.BankName, account.AccountNo)}"));

        // Lưu cùng lúc bước TOTP đã dùng để mã không dùng lại được
        await _db.SaveChangesAsync(ct);

        return Result<PlatformBankAccountDto>.Success(new PlatformBankAccountDto(
            account.BankBin, account.BankName, account.AccountNo, account.AccountName,
            IsConfigured: true, ChangedAt: account.CreatedAt, ChangedByName: user.FullName));
    }

    /// <summary>Audit chỉ ghi 4 số cuối tài khoản.</summary>
    private static string Describe(string? bankName, string? accountNo) =>
        accountNo is null ? "tài khoản nền tảng" : $"{bankName} ****{accountNo[^Math.Min(4, accountNo.Length)..]}";
}
