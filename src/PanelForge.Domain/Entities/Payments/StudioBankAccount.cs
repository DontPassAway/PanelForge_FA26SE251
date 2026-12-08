using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Payments;

/// <summary>
/// Tài khoản ngân hàng của một Studio nhận tiền độc giả mở khoá chương bằng VietQR (Q52). Tách khỏi
/// <see cref="PlatformBankAccount"/> của Admin (nhận tiền nạp Ví). Producer/Owner của Studio cấu hình.
/// Append-only: mỗi lần đổi thêm một bản ghi mới, bản ghi mới nhất của Studio là tài khoản đang dùng.
/// </summary>
public class StudioBankAccount : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public string BankBin { get; private set; } = default!;
    public string BankName { get; private set; } = default!;
    public string AccountNo { get; private set; } = default!;
    public string AccountName { get; private set; } = default!;
    public Guid ChangedByUserId { get; private set; }

    private StudioBankAccount() { }

    public static StudioBankAccount Create(
        Guid workspaceId, string bankBin, string bankName, string accountNo, string accountName, Guid changedByUserId)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Thiếu Studio.", nameof(workspaceId));
        var (bin, name, no, holder) = PlatformBankAccount.Normalize(bankBin, bankName, accountNo, accountName);
        return new StudioBankAccount
        {
            WorkspaceId = workspaceId,
            BankBin = bin,
            BankName = name,
            AccountNo = no,
            AccountName = holder,
            ChangedByUserId = changedByUserId
        };
    }
}
