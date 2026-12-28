using MediatR;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Features.CanvasElements.Commands.AddElement;

namespace PanelForge.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Đăng ký MediatR — scan toàn bộ assembly Application
        // để tìm tất cả IRequestHandler<TCommand, TResult>
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);
            cfg.AddOpenBehavior(typeof(Common.ChapterChangeBehavior<,>));
            cfg.AddOpenBehavior(typeof(Common.TransactionBehavior<,>));
        });

        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.ChangeRequestDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.LotDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.CellsStaleDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.ThreadOverdueDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.SepayReconciliationDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.WalletDriftDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.ReviewLockDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.ReviewQueueDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.ReleaseRiskDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.EditionDueDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.BibleDesignDueDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.PreProductionIdleDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.OrphanWorkDetector>();
        services.AddScoped<Features.Attention.IAttentionDetector, Features.Attention.DownstreamSqueezeDetector>();
        services.AddScoped<Common.ChapterChangeBatch>();

        services.AddScoped<Features.Chapters.Services.IChapterCastService, Features.Chapters.Services.ChapterCastService>();
        services.AddScoped<Features.Chapters.Services.IChapterCastGate, Features.Chapters.Services.ChapterCastGate>();
        services.AddScoped<Features.Panels.Services.PageLayoutReplacer>();

        return services;
    }
}
