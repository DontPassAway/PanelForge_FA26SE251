namespace PanelForge.API.Common;

/// <summary>Beacon đọc gửi mỗi ~15 giây/chương; 120/phút/IP đủ cho nhiều tab và NAT nhỏ, chặn bơm số liệu ảo.</summary>
public static class ReadHeartbeatRateLimit
{
    public const string Policy = "read-heartbeat";
    public const int PermitPerMinute = 120;
}

/// <summary>
/// POST lượt xem chương: một lần mỗi lần mở chương; 60/phút/IP đủ cho người đọc lướt nhanh và NAT nhỏ,
/// chặn script bơm lượt xem (lượt trùng trong 30 phút vốn đã không tính).
/// </summary>
public static class ChapterViewRateLimit
{
    public const string Policy = "chapter-view";
    public const int PermitPerMinute = 60;
}
