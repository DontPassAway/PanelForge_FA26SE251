using System.Net;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Ai;

namespace PanelForge.Infrastructure.Services;

/// <summary>Kiểm tra API key trực tiếp với nhà cung cấp trước khi Admin lưu cấu hình.</summary>
public class AiProviderValidator : IAiProviderValidator
{
    public const string HttpClientName = "gemini-key-check";
    private const string ModelsUrl = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1";

    private readonly IHttpClientFactory _httpFactory;

    public AiProviderValidator(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

    public Task<Result<bool>> ValidateCredentialsAsync(
        string provider, string apiKey, CancellationToken cancellationToken = default) =>
        string.Equals(provider, AiProviderCredential.OpenAi, StringComparison.OrdinalIgnoreCase)
            ? CheckOpenAiAsync(apiKey, allowRateLimited: true, cancellationToken)
            : CheckGeminiAsync(provider, apiKey, allowRateLimited: true, cancellationToken);

    public Task<Result<bool>> ProbeAsync(
        string providerType, string? accountId, string apiKey, CancellationToken cancellationToken = default) =>
        providerType switch
        {
            var p when string.Equals(p, AiProviderCredential.OpenAi, StringComparison.OrdinalIgnoreCase)
                => CheckOpenAiAsync(apiKey, allowRateLimited: false, cancellationToken),
            _ => CheckGeminiAsync(providerType, apiKey, allowRateLimited: false, cancellationToken)
        };

    private async Task<Result<bool>> CheckOpenAiAsync(string apiKey, bool allowRateLimited, CancellationToken ct)
    {
        var key = apiKey.Trim();
        if (!IsValidHeaderToken(key))
            return Result<bool>.Failure("API key OpenAI không hợp lệ.");

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await _httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
            return response.IsSuccessStatusCode || (allowRateLimited && response.StatusCode == HttpStatusCode.TooManyRequests)
                ? Result<bool>.Success(true)
                : Result<bool>.Failure($"OpenAI không xác nhận được API key (HTTP {(int)response.StatusCode}).");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException or TaskCanceledException))
        {
            return Result<bool>.Failure("Không kết nối được OpenAI để kiểm tra API key.");
        }
    }

    private static bool IsValidHeaderToken(string token) =>
        token.Length > 0 && !token.StartsWith("••••", StringComparison.Ordinal) && token.All(c => c is >= '!' and <= '~');

    private async Task<Result<bool>> CheckGeminiAsync(
        string provider, string apiKey, bool allowRateLimited, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return Result<bool>.Failure("API Key không được để trống.");
        var trimmed = apiKey.Trim();
        if (!IsValidHeaderToken(trimmed))
            return Result<bool>.Failure("API Key chứa ký tự không hợp lệ hoặc là chuỗi đã che (••••). Hãy nhập API key gốc.");
        if (provider?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) != true)
            return Result<bool>.Failure("Hiện hệ thống chỉ hỗ trợ Google Gemini.");

        using var request = new HttpRequestMessage(HttpMethod.Get, ModelsUrl);
        request.Headers.TryAddWithoutValidation("x-goog-api-key", trimmed);
        try
        {
            using var response = await _httpFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Result<bool>.Failure("Google từ chối API key này. Hãy kiểm tra lại key.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return allowRateLimited
                    ? Result<bool>.Success(true)
                    : Result<bool>.Failure("API key hợp lệ nhưng đang bị giới hạn tần suất hoặc hết quota (HTTP 429).");
            if ((int)response.StatusCode >= 500)
                return Result<bool>.Failure($"Google đang lỗi máy chủ (HTTP {(int)response.StatusCode}), chưa kiểm tra được API key. Hãy thử lại sau.");
            return response.IsSuccessStatusCode
                ? Result<bool>.Success(true)
                : Result<bool>.Failure($"Google từ chối kiểm tra API key (HTTP {(int)response.StatusCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Result<bool>.Failure("Không kết nối được Google để kiểm tra API key. Hãy thử lại.");
        }
    }
}
