using PanelForge.Application.Common;

namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>
/// Service kiểm tra tính hợp lệ của API Key khi lưu cấu hình AI Provider (UC-02 Alternate Flow).
/// </summary>
public interface IAiProviderValidator
{
    Task<Result<bool>> ValidateCredentialsAsync(string provider, string apiKey, CancellationToken cancellationToken = default);

    /// <summary>Gọi thử trực tiếp cho nút "Kiểm tra" của Admin: báo lỗi rõ cả khi bị giới hạn 429 hoặc lỗi máy chủ 5xx.</summary>
    Task<Result<bool>> ProbeAsync(string providerType, string? accountId, string apiKey, CancellationToken cancellationToken = default);
}
