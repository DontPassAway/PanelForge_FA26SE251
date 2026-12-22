using MediatR;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Attention;

namespace PanelForge.API.Common;

/// <summary>
/// Định kỳ nhắc người nhận việc sắp đến hạn hoặc đã quá hạn (UC-14). Chạy cả ngay khi Backend khởi động.
/// Lỗi ở đây không ảnh hưởng request nghiệp vụ.
/// </summary>
public sealed class AttentionScanWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<AttentionOptions> _config;
    private readonly ILogger<AttentionScanWorker> _logger;

    public AttentionScanWorker(IServiceScopeFactory scopeFactory, IOptions<AttentionOptions> config, ILogger<AttentionScanWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.Value.Enabled) return;

        var interval = TimeSpan.FromMinutes(Math.Clamp(_config.Value.IntervalMinutes, 1, 1440));

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var count = await scope.ServiceProvider.GetRequiredService<IMediator>()
                    .Send(new ScanAttentionItemsCommand(), stoppingToken);
                if (count > 0) _logger.LogInformation("Đã gửi {Count} thông báo nhắc hạn.", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AttentionScanWorker lỗi; sẽ thử lại ở chu kỳ sau.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
