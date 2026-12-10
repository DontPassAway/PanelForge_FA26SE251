namespace PanelForge.Domain.Entities.Content;

/// <summary>API dịch nằm trong tuyến Dịch của nền tảng (spec Q50). Chỉ Gemini và OpenAI.</summary>
public enum TranslationProvider { Gemini = 2, OpenAI = 3 }
public enum TranslationStrategy { Manual = 0, Ai = 2 }

/// <summary>Producer chỉ chọn cách dịch; API, dự phòng, timeout do tuyến Dịch của Admin quyết định.</summary>
public sealed record TranslationSettings(
    TranslationStrategy Strategy = TranslationStrategy.Manual,
    bool UseBibleContext = false);
