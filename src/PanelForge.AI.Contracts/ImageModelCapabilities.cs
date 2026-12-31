namespace PanelForge.AI.Contracts;

public readonly record struct ImageModelCanvas(int Width, int Height, string NominalRatio);

/// <summary>Khả năng dùng được qua gateway. Tiền tố rỗng là mặc định của nhà cung cấp.</summary>
public sealed record ImageModelCapabilities(
    string Provider, string ModelPrefix, int MaxReferences, IReadOnlyList<ImageModelCanvas> Canvases, long DefaultTokens)
{
    // Chỉ lấy các khổ 1K ứng với tỉ lệ ImageAspect gửi được.
    // https://ai.google.dev/gemini-api/docs/image-generation#aspect-ratios-and-image-size
    private static readonly IReadOnlyList<ImageModelCanvas> Flash25 = Array.AsReadOnly<ImageModelCanvas>(
    [
        new(1024, 1024, "1:1"), new(832, 1248, "2:3"), new(1248, 832, "3:2"),
        new(864, 1184, "3:4"), new(1184, 864, "4:3"), new(896, 1152, "4:5"), new(1152, 896, "5:4"),
        new(768, 1344, "9:16"), new(1344, 768, "16:9"), new(1536, 672, "21:9")
    ]);

    private static readonly IReadOnlyList<ImageModelCanvas> NanoBanana21 = Array.AsReadOnly<ImageModelCanvas>(
    [
        new(1024, 1024, "1:1"), new(848, 1264, "2:3"), new(1264, 848, "3:2"),
        new(896, 1200, "3:4"), new(1200, 896, "4:3"), new(928, 1152, "4:5"), new(1152, 928, "5:4"),
        new(768, 1376, "9:16"), new(1376, 768, "16:9"), new(1584, 672, "21:9")
    ]);

    // https://developers.openai.com/api/reference/resources/images/methods/edit
    private static readonly IReadOnlyList<ImageModelCanvas> Gpt = Array.AsReadOnly<ImageModelCanvas>(
        [new(1024, 1024, "1:1"), new(1536, 1024, "3:2"), new(1024, 1536, "2:3")]);

    public static IReadOnlyList<ImageModelCapabilities> All { get; } = Array.AsReadOnly<ImageModelCapabilities>(
    [
        // https://ai.google.dev/gemini-api/docs/image-generation
        // Google khuyến nghị 3 ảnh cho 2.5, hệ thống đã dùng 4. Lite chưa có bảng riêng nên dùng
        // khổ và giới hạn bảo thủ của 2.5. Mức 3000 dựa trên lượt thực tế 2932 token.
        new(ImageProviders.Gemini, "", 4, Flash25, 3000),
        new(ImageProviders.Gemini, "gemini-2.5-flash-image", 4, Flash25, 3000),
        new(ImageProviders.Gemini, "gemini-3.1-flash-lite-image", 4, Flash25, 3000),
        // Nano Banana nhận 14 và GPT Image nhận 16 ảnh, gateway giới hạn 8.
        new(ImageProviders.Gemini, "gemini-nano-banana-2.1", 8, NanoBanana21, 3000),
        // Cùng nhận 14 ảnh. Khổ giữ theo mặc định của nhà cung cấp cho tới khi kiểm bằng ảnh thật.
        new(ImageProviders.Gemini, "gemini-nano-banana-3", 8, Flash25, 3000),
        new(ImageProviders.Gemini, "gemini-3.1-flash-image", 8, Flash25, 3000),
        new(ImageProviders.Gemini, "gemini-3-pro-image", 8, Flash25, 3000),
        // https://developers.openai.com/api/docs/guides/image-generation#cost-and-latency
        // GPT Image 1/1.5: high 1024x1536. GPT Image 2: 7040 là ước tính suy từ giá high
        // 1024x1024 (~0,211 USD ở 30 USD/triệu token), không phải số token được công bố.
        new(ImageProviders.OpenAi, "", 4, Gpt, 7040),
        new(ImageProviders.OpenAi, "gpt-image-1", 8, Gpt, 6240),
        new(ImageProviders.OpenAi, "gpt-image-1.5", 8, Gpt, 6240),
        new(ImageProviders.OpenAi, "gpt-image-2", 8, Gpt, 7040)
    ]);

    public static ImageModelCapabilities For(string provider, string model) =>
        All.Where(row => row.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)
                         && model.StartsWith(row.ModelPrefix, StringComparison.OrdinalIgnoreCase))
            .MaxBy(row => row.ModelPrefix.Length)
        ?? throw new ArgumentException("Nhà cung cấp ảnh không được hỗ trợ.", nameof(provider));
}
