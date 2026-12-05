namespace PanelForge.Domain.Entities.Content;

public enum TranslationProvider { Azure = 1, Gemini = 2, OpenAI = 3 }
public enum TranslationStrategy { Manual = 0, Machine = 1, Ai = 2 }

public sealed record TranslationSettings(
    TranslationStrategy Strategy = TranslationStrategy.Manual,
    TranslationProvider? PrimaryProvider = null,
    TranslationProvider? FallbackProvider = null,
    bool AutoFallback = false,
    int TimeoutSeconds = 30,
    int Retries = 1,
    bool UseBibleContext = false,
    bool EnforceBalloonFit = true);

public sealed class SeriesTranslationConfig
{
    public Guid SeriesId { get; private set; }
    public uint RowVersion { get; private set; }
    public TranslationStrategy Strategy { get; private set; }
    public TranslationProvider? PrimaryProvider { get; private set; }
    public TranslationProvider? FallbackProvider { get; private set; }
    public bool AutoFallback { get; private set; }
    public int TimeoutSeconds { get; private set; }
    public int Retries { get; private set; }
    public bool UseBibleContext { get; private set; }
    public bool EnforceBalloonFit { get; private set; }

    private SeriesTranslationConfig() { }

    public static SeriesTranslationConfig Create(Guid seriesId) => new() { SeriesId = seriesId };

    public TranslationSettings ToSettings() => new(Strategy, PrimaryProvider, FallbackProvider,
        AutoFallback, TimeoutSeconds, Retries, UseBibleContext, EnforceBalloonFit);

    public void Update(TranslationSettings settings)
    {
        if (!Enum.IsDefined(settings.Strategy)
            || (settings.PrimaryProvider is { } primary && !Enum.IsDefined(primary))
            || (settings.FallbackProvider is { } fallback && !Enum.IsDefined(fallback)))
            throw new ArgumentException("Chiến lược hoặc nhà cung cấp dịch không hợp lệ.");
        if (settings.Strategy != TranslationStrategy.Manual && settings.PrimaryProvider is null)
            throw new ArgumentException("Cần chọn nhà cung cấp chính khi bật dịch tự động.");
        if ((settings.AutoFallback && settings.FallbackProvider is null)
            || (settings.FallbackProvider is not null && settings.FallbackProvider == settings.PrimaryProvider))
            throw new ArgumentException("Nhà cung cấp dự phòng phải khác nhà cung cấp chính.");
        if (settings.TimeoutSeconds is < 1 or > 120 || settings.Retries is < 0 or > 3)
            throw new ArgumentException("Timeout phải từ 1 đến 120 giây và số lần thử lại từ 0 đến 3.");

        (Strategy, PrimaryProvider, FallbackProvider, AutoFallback, TimeoutSeconds, Retries, UseBibleContext, EnforceBalloonFit)
            = (settings.Strategy, settings.PrimaryProvider, settings.FallbackProvider, settings.AutoFallback,
                settings.TimeoutSeconds, settings.Retries, settings.UseBibleContext, settings.EnforceBalloonFit);
    }
}
