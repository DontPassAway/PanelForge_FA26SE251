using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.ExternalServices.Translation;

/// <summary>
/// Plan 11 (user chốt 2026-12-04): máy chủ chưa khai báo key dịch thì dịch máy dùng API cùng loại mà Admin đã khai báo
/// ở "Cấu hình AI" (bảng ai_provider_credentials): API mặc định trước, rồi API sửa gần nhất. Key máy chủ luôn được ưu tiên.
/// </summary>
internal sealed class AdminAiTranslationKeys(IPanelForgeDbContext db, IAiKeyProtector protector)
{
    public TranslationEndpointOptions Apply(TranslationEndpointOptions server, string providerType)
    {
        if (!string.IsNullOrWhiteSpace(server.ApiKey)) return server;

        var credential = db.AiProviderCredentials.AsNoTracking()
            .Where(c => c.ProviderType == providerType && c.IsEnabled)
            .OrderByDescending(c => c.IsDefaultText).ThenByDescending(c => c.UpdatedAt)
            .Select(c => new { c.ApiKeyEncrypted, c.TextModel })
            .FirstOrDefault();
        if (credential is null || AiCredentials.Unprotect(protector, credential.ApiKeyEncrypted) is not { } key)
            return server;

        return new TranslationEndpointOptions
        {
            // API Admin đang bật nên dịch máy bật theo; Admin vẫn tắt riêng được ở trang nhà cung cấp dịch
            Enabled = true,
            ApiKey = key,
            Model = string.IsNullOrWhiteSpace(server.Model) ? credential.TextModel : server.Model,
            Meter = server.Meter ?? QuotaResourceType.TranslationTokens
        };
    }
}
