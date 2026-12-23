using System.Globalization;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Notifications.Reader;

/// <summary>Thông báo cho độc giả (app Mobile, TASK-43): nhóm, nội dung và lối mở trong app.</summary>
public static class ReaderNotifications
{
    public static readonly IReadOnlySet<NotificationType> WalletTypes = new HashSet<NotificationType>
    {
        NotificationType.WalletTopupApproved,
        NotificationType.WalletTopupRejected,
        NotificationType.WalletTopupExpired,
        NotificationType.WalletRefunded,
    };

    /// <summary>Mọi loại thông báo có gửi push.</summary>
    public static readonly IReadOnlySet<NotificationType> PushTypes = new HashSet<NotificationType>(WalletTypes)
    {
        NotificationType.NewEpisode,
        NotificationType.SystemAnnouncement,
    };

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static string Vnd(decimal amount) => amount.ToString("#,0", Vi) + "đ";

    /// <summary>Thông báo Ví cho đơn <paramref name="tx"/> vừa đổi trạng thái; null nếu không phải đơn của Ví độc giả.</summary>
    public static Notification? ForWallet(PaymentTransaction tx)
    {
        var (type, title, message) = (tx.Type, tx.Status) switch
        {
            (PaymentTransactionType.Topup, PaymentTransactionStatus.Approved) => (NotificationType.WalletTopupApproved,
                "Nạp Ví thành công", $"Đã cộng {Vnd(tx.AmountVnd)} vào Ví (đơn {tx.OrderCode})."),
            (PaymentTransactionType.Topup, PaymentTransactionStatus.Rejected) => (NotificationType.WalletTopupRejected,
                "Đơn nạp bị từ chối",
                $"Đơn {tx.OrderCode} ({Vnd(tx.AmountVnd)}) không được duyệt"
                + (string.IsNullOrWhiteSpace(tx.RejectionReason) ? "." : $": {tx.RejectionReason}.")),
            (PaymentTransactionType.Topup, PaymentTransactionStatus.Expired) => (NotificationType.WalletTopupExpired,
                "Đơn nạp đã hết hạn",
                $"Chưa nhận được tiền cho đơn {tx.OrderCode} ({Vnd(tx.AmountVnd)}). Nếu đã chuyển khoản, Ví sẽ tự cộng khi ngân hàng báo về."),
            (PaymentTransactionType.Refund, PaymentTransactionStatus.Approved) => (NotificationType.WalletRefunded,
                "Đã hoàn tiền vào Ví", $"Đã hoàn {Vnd(tx.AmountVnd)} vào Ví (mã {tx.OrderCode})."),
            _ => (default(NotificationType), "", ""),
        };
        if (title.Length == 0) return null;
        return Notification.Create(tx.UserId, type, title, message, orderCode: tx.OrderCode, amountVnd: tx.AmountVnd);
    }

    /// <summary>Tùy chọn có cho phép nhóm của <paramref name="type"/> không (null = chưa đặt = bật hết).</summary>
    public static bool Allows(ReaderNotificationPreference? prefs, NotificationType type) => prefs is null || type switch
    {
        NotificationType.NewEpisode => prefs.NewEpisodes,
        NotificationType.SystemAnnouncement => prefs.System,
        _ when WalletTypes.Contains(type) => prefs.WalletTransactions,
        _ => true,
    };

    /// <summary>Dữ liệu kèm push để app mở đúng màn.</summary>
    public static Dictionary<string, string> PushData(Notification n)
    {
        var data = new Dictionary<string, string>
        {
            ["notificationId"] = n.Id.ToString(),
            ["type"] = n.Type.ToString(),
        };
        if (n.SeriesId is { } s) data["seriesId"] = s.ToString();
        if (n.ChapterId is { } c) data["chapterId"] = c.ToString();
        if (n.Language is { } l) data["language"] = l;
        if (n.OrderCode is { } o) data["orderCode"] = o;
        return data;
    }
}
