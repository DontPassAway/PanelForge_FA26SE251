using System.Threading.Channels;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.Infrastructure.Services;

/// <summary>
/// Hàng đợi beacon read-heartbeat trong bộ nhớ, có giới hạn: đầy thì <see cref="TryEnqueue"/> trả false và beacon bị
/// bỏ (mất vài giây số liệu thống kê còn hơn để request đọc truyện chờ). Mất khi tiến trình dừng đột ngột — chấp nhận
/// được cho số liệu thống kê; worker flush phần còn lại khi tắt bình thường.
/// </summary>
public sealed class ReadHeartbeatBuffer : IReadHeartbeatBuffer
{
    public const int Capacity = 50_000;

    private readonly Channel<ReadHeartbeat> _channel = Channel.CreateBounded<ReadHeartbeat>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryEnqueue(ReadHeartbeat heartbeat) => _channel.Writer.TryWrite(heartbeat);

    public IReadOnlyList<ReadHeartbeat> Drain(int maxItems)
    {
        var items = new List<ReadHeartbeat>();
        while (items.Count < maxItems && _channel.Reader.TryRead(out var item)) items.Add(item);
        return items;
    }
}
