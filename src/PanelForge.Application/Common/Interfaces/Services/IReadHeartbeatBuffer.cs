namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>Một beacon đọc đã chuẩn hóa, chờ ghi xuống DB theo lô (RDR-02).</summary>
public sealed record ReadHeartbeat(
    Guid ChapterId,
    string SessionKey,
    string ViewerKey,
    string Language,
    string Platform,
    int PageIndex,
    int DwellSeconds,
    bool Completed,
    DateTime ReceivedAt);

/// <summary>
/// Bộ đệm trong bộ nhớ cho beacon read-heartbeat (spec §6.1.4 "Non-blocking Ingestion Buffer"): request chỉ xếp hàng,
/// một BackgroundService rút theo lô và gửi <c>FlushReadHeartbeatsCommand</c>. Đầy thì bỏ beacon (số liệu thống kê,
/// không phải dữ liệu nghiệp vụ) thay vì chặn request.
/// </summary>
public interface IReadHeartbeatBuffer
{
    bool TryEnqueue(ReadHeartbeat heartbeat);

    IReadOnlyList<ReadHeartbeat> Drain(int maxItems);
}
