using MediatR;
using PanelForge.Application.Features.AiImages.Commands.CheckNextAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.CleanupAiImageDraftFiles;
using PanelForge.Application.Features.AiImages.Commands.ExpireStaleAiImageDrafts;
using PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;
using PanelForge.Application.Features.Bible.Commands.ExtractNextVisualDna;

namespace PanelForge.API.Common;

/// <summary>
/// TASK-425.11: chạy nền các job nháp ảnh AI đang chờ, lần lượt từng job (hàng đợi công bằng nằm trong handler). Cấu hình
/// (tuỳ chọn): <c>AiImageDrafts:Enabled</c> (true), <c>AiImageDrafts:PollSeconds</c> (3). Lỗi ở đây không ảnh hưởng request nghiệp vụ.
/// TASK-425.23: cứ <c>AiImageDrafts:CleanupMinutes</c> (60) phút dọn file ảnh của nháp đã bỏ / lỗi quá hạn giữ (AiAgents:ImageDraftRetentionDays).
/// TASK-452: mỗi nhịp rút Visual DNA cho tối đa một ảnh Concept mới của Series Bible.
/// TASK-425.30: cùng chu kỳ đó, nháp chờ duyệt quá 30 ngày tự chuyển "đã bỏ".
/// </summary>
public sealed class AiImageDraftWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<AiImageDraftWorker> _logger;

    public AiImageDraftWorker(IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<AiImageDraftWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("AiImageDrafts:Enabled", true)) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("AiImageDrafts:PollSeconds", 3), 1, 300)));
        var cleanupEvery = TimeSpan.FromMinutes(Math.Clamp(_config.GetValue("AiImageDrafts:CleanupMinutes", 60), 1, 24 * 60));
        var nextCleanup = DateTime.UtcNow;
        do
        {
            try
            {
                if (DateTime.UtcNow >= nextCleanup)
                {
                    nextCleanup = DateTime.UtcNow + cleanupEvery;
                    using var cleanupScope = _scopeFactory.CreateScope();
                    var cleanupMediator = cleanupScope.ServiceProvider.GetRequiredService<IMediator>();
                    var expired = await cleanupMediator.Send(new ExpireStaleAiImageDraftsCommand(), stoppingToken);
                    if (expired > 0) _logger.LogInformation("Tự bỏ {Count} nháp AI chờ duyệt quá hạn.", expired);
                    var removed = await cleanupMediator.Send(new CleanupAiImageDraftFilesCommand(), stoppingToken);
                    if (removed > 0) _logger.LogInformation("Dọn ảnh nháp AI: đã xoá {Count} file.", removed);
                }

                try
                {
                    using var dnaScope = _scopeFactory.CreateScope();
                    await dnaScope.ServiceProvider.GetRequiredService<IMediator>().Send(new ExtractNextVisualDnaCommand(), stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Rút Visual DNA lỗi; vẫn tiếp tục hàng đợi nháp ảnh.");
                }

                bool processed;
                do
                {
                    using var scope = _scopeFactory.CreateScope();
                    processed = await scope.ServiceProvider.GetRequiredService<IMediator>()
                        .Send(new ProcessNextAiImageDraftCommand(), stoppingToken);
                    // TASK-453: kiểm ngay nháp vừa sinh. Nháp tự vẽ lại vào hàng đợi nên vòng này chạy tiếp để sinh nó.
                    using var checkScope = _scopeFactory.CreateScope();
                    processed |= await checkScope.ServiceProvider.GetRequiredService<IMediator>()
                        .Send(new CheckNextAiImageDraftCommand(), stoppingToken);
                }
                while (processed && !stoppingToken.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AiImageDraftWorker lỗi; sẽ thử lại ở chu kỳ sau.");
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
