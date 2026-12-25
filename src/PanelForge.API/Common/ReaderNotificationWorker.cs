using MediatR;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.API.Common;

/// <summary>
/// Thông báo cho độc giả (TASK-43), chạy định kỳ và ngay khi Backend khởi động: báo Tập mới cho người theo dõi,
/// chuyển đơn nạp VietQR quá hạn sang Expired, rồi gửi push cho thông báo chưa xử lý.
/// Cấu hình (tuỳ chọn): <c>ReaderNotifications:Enabled</c> (true), <c>ReaderNotifications:IntervalMinutes</c> (2).
/// Lỗi ở một bước không chặn các bước sau và không ảnh hưởng request nghiệp vụ.
/// </summary>
public sealed class ReaderNotificationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<ReaderNotificationWorker> _logger;

    public ReaderNotificationWorker(IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<ReaderNotificationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("ReaderNotifications:Enabled", true)) return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(_config.GetValue("ReaderNotifications:IntervalMinutes", 2), 1, 60));

        using var timer = new PeriodicTimer(interval);
        do
        {
            await RunAsync("Tập mới", new SendNewEpisodeNotificationsCommand(), stoppingToken);
            await RunAsync("Đơn nạp quá hạn", new ExpireStaleTopupsCommand(), stoppingToken);
            await RunAsync("Push", new DispatchPushNotificationsCommand(), stoppingToken);
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private async Task RunAsync(string step, IRequest<int> command, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var count = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(command, ct);
            if (count > 0) _logger.LogInformation("Thông báo độc giả — {Step}: {Count}.", step, count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ReaderNotificationWorker lỗi ở bước {Step}; sẽ thử lại ở chu kỳ sau.", step);
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
