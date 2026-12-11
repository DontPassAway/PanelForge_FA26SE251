using MediatR;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Readership;

namespace PanelForge.API.Common;

/// <summary>
/// RDR-02: định kỳ rút bộ đệm read-heartbeat và ghi theo lô (spec: batch 1–5 phút). Cấu hình tuỳ chọn
/// <c>Readership:FlushSeconds</c> (60, giới hạn 15–300). Khi Backend tắt bình thường thì flush nốt phần còn lại.
/// </summary>
public sealed class ReadHeartbeatFlushWorker : BackgroundService
{
    private const int BatchSize = 5_000;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IReadHeartbeatBuffer _buffer;
    private readonly IConfiguration _config;
    private readonly ILogger<ReadHeartbeatFlushWorker> _logger;

    public ReadHeartbeatFlushWorker(
        IServiceScopeFactory scopeFactory, IReadHeartbeatBuffer buffer, IConfiguration config, ILogger<ReadHeartbeatFlushWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _buffer = buffer;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("Readership:FlushSeconds", 60), 15, 300));
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }

        await FlushAsync(CancellationToken.None);
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        IReadOnlyList<ReadHeartbeat> batch;
        while ((batch = _buffer.Drain(BatchSize)).Count > 0)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var sessions = await scope.ServiceProvider.GetRequiredService<IMediator>()
                    .Send(new FlushReadHeartbeatsCommand(batch), ct);
                _logger.LogDebug("Ghi {Beats} beacon đọc → {Sessions} phiên.", batch.Count, sessions);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // Lô lỗi bị bỏ: số liệu thống kê, không chặn các lô sau.
                _logger.LogError(ex, "Ghi {Count} beacon đọc thất bại; bỏ lô này.", batch.Count);
            }
            if (batch.Count < BatchSize) break;
        }
    }
}
