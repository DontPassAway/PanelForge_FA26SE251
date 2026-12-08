using System.Text;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Common;

/// <summary>Kiểm tra và hiển thị khoá API trong bảng ai_provider_credentials. Chọn API cho một lượt gọi ở <see cref="AiRoutes"/>.</summary>
public static class AiCredentials
{
    /// <summary>Lỗi khai báo loại gói / số ngày lưu log (TASK-425.33); null = hợp lệ.</summary>
    public static string? DataPolicyError(AiKeyDataUse dataUse, int? logRetentionDays) =>
        !Enum.IsDefined(dataUse) ? "Loại gói của khoá API không hợp lệ."
        : logRetentionDays is < 0 or > AiProviderCredential.MaxLogRetentionDays
            ? $"Số ngày lưu log cần trong 0–{AiProviderCredential.MaxLogRetentionDays}."
            : null;

    public static string? Unprotect(IAiKeyProtector protector, string? encrypted) =>
        protector.Unprotect(encrypted ?? string.Empty) is { Length: > 0 } k ? k : null; // giữ đúng cách gọi cũ: luôn hỏi protector

    /// <summary>"••••abcd" để Admin nhận ra key mà không lộ key.</summary>
    public static string KeyHint(string? rawKey) =>
        string.IsNullOrEmpty(rawKey) ? "" : "••••" + rawKey[^Math.Min(4, rawKey.Length)..];

    /// <summary>Lỗi nhập liệu đầu tiên, null nếu hợp lệ.</summary>
    public static string? Validate(string? name, string? providerType, string? accountId, string? textModel, string? imageModel,
        string? imageFallbackModel = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100) return "Tên không được trống (tối đa 100 ký tự).";
        if (!AiProviderCredential.IsKnownProvider(providerType)) return "ProviderType phải là Gemini, Cloudflare hoặc OpenAI.";
        if (providerType == AiProviderCredential.Cloudflare && string.IsNullOrWhiteSpace(accountId))
            return "Cloudflare cần Account ID (xem trên dash.cloudflare.com).";
        if (accountId?.Trim().Length > 100) return "Account ID tối đa 100 ký tự.";
        if (string.IsNullOrWhiteSpace(textModel) || textModel.Trim().Length > 200) return "Model văn bản không được trống (tối đa 200 ký tự).";
        if (providerType == AiProviderCredential.OpenAi && !string.IsNullOrWhiteSpace(imageModel))
            return "OpenAI hiện chỉ hỗ trợ model văn bản.";
        if (imageModel?.Trim().Length > 200) return "Model ảnh tối đa 200 ký tự.";
        // TASK-425.34: ghim đúng version model, tên tự cập nhật (…latest) làm phong cách ảnh trôi
        if (ImageProviders.IsFloatingAlias(imageModel) || ImageProviders.IsFloatingAlias(imageFallbackModel))
            return "Model ảnh cần tên version cụ thể, không dùng tên tự cập nhật (…latest).";
        if (!string.IsNullOrWhiteSpace(imageFallbackModel))
        {
            if (string.IsNullOrWhiteSpace(imageModel)) return "Cần model ảnh chính trước khi khai model dự phòng.";
            if (imageFallbackModel.Trim().Length > 200) return "Model ảnh dự phòng tối đa 200 ký tự.";
            if (imageFallbackModel.Trim() == imageModel.Trim()) return "Model dự phòng phải khác model chính.";
        }
        return null;
    }

    /// <summary>Kiểm tra định dạng key thô trước khi gắn vào HTTP header (chặn chuỗi mask "••••" hoặc ký tự ngoài ASCII in được).</summary>
    public static string? ValidateApiKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return "API key không được để trống.";
        var trimmed = apiKey.Trim();
        if (trimmed.StartsWith("••••", StringComparison.Ordinal))
            return "Không thể lưu chuỗi gợi ý '••••'. Hãy nhập API key gốc hoặc để trống khi sửa để giữ key cũ.";
        if (trimmed.Length > 512 || trimmed.Any(c => c is < '!' or > '~'))
            return "API key chứa khoảng trắng hoặc ký tự không hợp lệ.";
        return null;
    }

    /// <summary>Gọi thử provider; 429 vẫn cho qua khi lưu (key đã qua xác thực), 5xx từ chối.</summary>
    public static Task<Result<bool>> CheckKeyAsync(IAiProviderValidator validator, string providerType, string? accountId,
        string apiKey, CancellationToken ct) =>
        providerType == AiProviderCredential.Cloudflare
            ? validator.ValidateCloudflareAsync(accountId!.Trim(), apiKey.Trim(), ct)
            : validator.ValidateCredentialsAsync(providerType, apiKey.Trim(), ct);

    public static AiProviderCredentialDto ToDto(AiProviderCredential c, IAiKeyProtector protector, IReadOnlyList<AiRouteUseDto> routeUses)
    {
        var raw = Unprotect(protector, c.ApiKeyEncrypted);
        return new(c.Id, c.Name, c.ProviderType, c.AccountId, KeyHint(raw), c.TextModel,
            c.ImageModel, c.IsEnabled, routeUses, c.CreatedAt, c.UpdatedAt,
            KeyDecryptable: raw is not null, DataUse: c.DataUse, LogRetentionDays: c.LogRetentionDays,
            ImageFallbackModel: c.ImageFallbackModel);
    }
}
