namespace PanelForge.API.Common;

/// <summary>Beacon đọc gửi mỗi ~15 giây/chương; 120/phút/IP đủ cho nhiều tab và NAT nhỏ, chặn bơm số liệu ảo.</summary>
public static class ReadHeartbeatRateLimit
{
    public const string Policy = "read-heartbeat";
    public const int PermitPerMinute = 120;
}
