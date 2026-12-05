using System.Text.Json;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Domain.Entities.Workspaces;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Model ảnh thực sự dùng cho một Series. <paramref name="Pinned"/> = lấy từ ghim của Series (không ghim lại).
/// <paramref name="FallbackModel"/> chỉ có khi dùng API Admin khai báo: cùng nhà cung cấp, cùng key với model chính.
/// </summary>
public sealed record AiImageModelChoice(string Provider, string Model, string? FallbackModel, bool UseCredential, bool Pinned);

/// <summary>
/// Một nơi chọn model sinh ảnh cho mọi đường gọi (nháp AI, worker, thumbnail), TASK-425.34 (KE_HOACH mục 10, rủi ro "phong cách trôi"
/// mục 18): API ảnh của Studio → model + dự phòng; Series đã ghim thì dùng model ghim nếu cùng nhà cung cấp, khác nhà cung cấp thì
/// chặn để Producer chủ động bỏ ghim (đổi model là đổi phong cách). Không giải mã key ở đây; key lấy từ <see cref="ResolvedAiCredential"/>.
/// </summary>
public static class AiImageModels
{
    /// <summary>Lỗi đáng thử model dự phòng. Không gồm SAFETY_BLOCKED (gửi prompt bị chặn sang model khác = lách bộ lọc) và
    /// AI_UNAVAILABLE (AI service hỏng, model khác cũng hỏng theo).</summary>
    public static bool ShouldFallBack(ImageGenResponse r) =>
        !r.Succeeded && !r.SafetyBlocked && r.ErrorCode is "PROVIDER_ERROR" or "NO_IMAGE" or "INVALID_OUTPUT";

    public static Result<AiImageModelChoice> Choose(AiAgentSettings settings, WorkspaceAiConfig config, ResolvedAiCredential cred,
        SeriesEntity series)
    {
        var (provider, model) = ThumbnailRules.ResolveProvider(settings);
        if (provider is null)
            return Result<AiImageModelChoice>.Failure($"AiService:ImageProvider '{settings.ImageProvider}' không được hỗ trợ (Gemini | Cloudflare).",
                ResultErrorCodes.AiDisabled);
        if (config.ImageProviderCredentialId is not null && (cred.ImageModel is null || string.IsNullOrEmpty(cred.ApiKey)))
            return Result<AiImageModelChoice>.Failure(
                "API sinh ảnh của Studio đang tắt, đã xoá hoặc chưa có model ảnh. Admin hãy kiểm tra mục Cấu hình AI.", ResultErrorCodes.AiUnavailable);
        var useCred = cred.FromCredential && cred.ImageModel is not null;
        string? fallback = null;
        if (useCred) (provider, model, fallback) = (cred.Provider, cred.ImageModel!, cred.ImageFallbackModel);

        var pinned = series.AiImageModel is not null;
        if (pinned)
        {
            if (series.AiImageProvider != provider)
                return Result<AiImageModelChoice>.Failure(
                    $"Series đang ghim model ảnh {series.AiImageModel} ({series.AiImageProvider}) nhưng API ảnh của Studio đã chuyển sang {provider}. "
                    + "Producer hãy bỏ ghim model trong cài đặt Series (ảnh mới sẽ theo phong cách của model mới).", ResultErrorCodes.Conflict);
            (model, fallback) = (series.AiImageModel!, useCred ? series.AiImageFallbackModel : null);
        }

        var allowed = JsonSerializer.Deserialize<List<string>>(config.AllowedModelsJson) ?? [];
        if (!useCred && !allowed.Contains(model, StringComparer.OrdinalIgnoreCase))
            return Result<AiImageModelChoice>.Failure($"Model ảnh '{model}' chưa nằm trong danh sách model được phép của Workspace.",
                ResultErrorCodes.Validation);
        return Result<AiImageModelChoice>.Success(new AiImageModelChoice(provider, model, fallback, useCred, pinned));
    }
}
