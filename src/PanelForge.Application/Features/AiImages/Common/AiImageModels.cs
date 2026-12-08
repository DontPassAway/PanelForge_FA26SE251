using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiConfig.Common;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>Một lần thử sinh ảnh: API trong tuyến Ảnh và model trên API đó.</summary>
public sealed record AiImageAttempt(ResolvedAiCredential Credential, string Model, bool IsFallbackApi)
{
    public string Provider => Credential.Provider;
}

/// <summary>
/// Thứ tự thử model ảnh cho một Series. <paramref name="Pinned"/> = lấy từ ghim của Series (không ghim lại).
/// Lần thử đầu là API chính, model chính.
/// </summary>
public sealed record AiImageModelChoice(IReadOnlyList<AiImageAttempt> Attempts, bool Pinned)
{
    public string Provider => Attempts[0].Provider;
    public string Model => Attempts[0].Model;
}

/// <summary>
/// Một nơi chọn model sinh ảnh cho mọi đường gọi (nháp AI, worker), TASK-425.34 và plan 24 (Q3):
/// API chính → model chính, model dự phòng cùng API → API dự phòng (chỉ khi Series chưa ghim model).
/// Series đã ghim thì chỉ dùng model ghim trên API chính cùng nhà cung cấp; khác nhà cung cấp thì chặn để Producer chủ động bỏ ghim
/// (đổi model là đổi phong cách).
/// </summary>
public static class AiImageModels
{
    /// <summary>
    /// Lỗi đáng thử lần kế tiếp. Không gồm SAFETY_BLOCKED (gửi prompt bị chặn sang model khác = lách bộ lọc).
    /// Sang API khác thì nhận thêm AI_UNAVAILABLE (không gọi được nhà cung cấp của API chính).
    /// </summary>
    public static bool ShouldTryNext(ImageGenResponse r, AiImageAttempt current, AiImageAttempt next) =>
        !r.Succeeded && !r.SafetyBlocked
        && (r.ErrorCode is "PROVIDER_ERROR" or "NO_IMAGE" or "INVALID_OUTPUT"
            || (r.ErrorCode is ResultErrorCodes.AiUnavailable or AiAlerts.AuthFailedCode
                && next.Credential.CredentialId != current.Credential.CredentialId));

    public static Result<AiImageModelChoice> Choose(ResolvedAiRoute route, SeriesEntity series)
    {
        var primary = route.Primary;
        if (series.AiImageModel is not null)
        {
            if (series.AiImageProvider != primary.Provider)
                return Result<AiImageModelChoice>.Failure(
                    $"Series đang ghim model ảnh {series.AiImageModel} ({series.AiImageProvider}) nhưng API ảnh của nền tảng đã chuyển sang {primary.Provider}. "
                    + "Producer hãy bỏ ghim model trong cài đặt Series (ảnh mới sẽ theo phong cách của model mới).", ResultErrorCodes.Conflict);
            return Result<AiImageModelChoice>.Success(new AiImageModelChoice(
                Models(primary, series.AiImageModel, series.AiImageFallbackModel, false), Pinned: true));
        }

        var attempts = Models(primary, primary.ImageModel!, primary.ImageFallbackModel, false);
        if (route.Fallback is { } fallback)
            attempts.AddRange(Models(fallback, fallback.ImageModel!, fallback.ImageFallbackModel, true));
        return Result<AiImageModelChoice>.Success(new AiImageModelChoice(attempts, Pinned: false));
    }

    private static List<AiImageAttempt> Models(ResolvedAiCredential cred, string model, string? fallbackModel, bool fallbackApi) =>
        fallbackModel is null || fallbackModel == model
            ? [new(cred, model, fallbackApi)]
            : [new(cred, model, fallbackApi), new(cred, fallbackModel, fallbackApi)];
}
