namespace PanelForge.Domain.Entities.Content;

/// <summary>API dịch nằm trong tuyến Dịch của nền tảng (spec Q50). Chỉ Gemini và OpenAI.</summary>
public enum TranslationProvider { Gemini = 2, OpenAI = 3 }
public enum TranslationStrategy { Manual = 0, Ai = 2 }

/// <summary>Producer chỉ chọn cách dịch; API, dự phòng, timeout do tuyến Dịch của Admin quyết định.</summary>
public sealed record TranslationSettings(
    TranslationStrategy Strategy = TranslationStrategy.Manual,
    bool UseBibleContext = false);

public sealed class SeriesTranslationConfig
{
    public Guid SeriesId { get; private set; }
    public uint RowVersion { get; private set; }
    public TranslationStrategy Strategy { get; private set; }
    public bool UseBibleContext { get; private set; }
    /// <summary>Không còn đọc (2026-12-09): ô "Ép vừa bóng" chưa từng có logic nên đã gỡ. Giữ cột, không xoá dữ liệu.</summary>
    public bool EnforceBalloonFit { get; private set; }

    private SeriesTranslationConfig() { }

    public static SeriesTranslationConfig Create(Guid seriesId) => new() { SeriesId = seriesId, EnforceBalloonFit = true };

    public TranslationSettings ToSettings() => new(Strategy, UseBibleContext);

    public void Update(TranslationSettings settings)
    {
        if (!Enum.IsDefined(settings.Strategy))
            throw new ArgumentException("Cách dịch không hợp lệ.");
        (Strategy, UseBibleContext) = (settings.Strategy, settings.UseBibleContext);
    }
}
