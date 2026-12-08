using System.ClientModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PanelForge.AI.Gateway;

/// <summary>
/// Tuyến AI của một lượt (plan 24, spec Q50): gọi API chính, lỗi tạm thời hoặc key bị từ chối thì chuyển hẳn sang API dự phòng
/// cho các lần gọi còn lại của lượt đó. Chặn an toàn, lỗi nội dung (400) và 404 model không chuyển: đổi API không sửa được.
/// </summary>
public sealed class FallbackChatClient : IChatClient
{
    private readonly (AiEndpoint Endpoint, IChatClient Client)[] _routes;
    private volatile int _active;

    public FallbackChatClient(AiEndpoint primary, IChatClient primaryClient, AiEndpoint? fallback = null, IChatClient? fallbackClient = null)
    {
        _routes = fallback is null || fallbackClient is null
            ? [(primary, primaryClient)]
            : [(primary, primaryClient), (fallback, fallbackClient)];
    }

    public string ActiveProvider => _routes[_active].Endpoint.Provider;
    public string ActiveModel => _routes[_active].Endpoint.Model;
    public bool UsedFallback => _active > 0;
    public bool HasFallback => _routes.Length > 1;

    /// <summary>API chính bị từ chối key (401/403): Backend báo Admin (plan 24 quy tắc 8).</summary>
    public bool PrimaryAuthFailed { get; private set; }

    /// <summary>API chính đã hỏng trước khi gọi (vd kiểm tra model Gemini trả 401/5xx): đi thẳng sang dự phòng.</summary>
    public bool TrySwitchToFallback(bool primaryAuthFailed = false)
    {
        if (!HasFallback) return false;
        _active = 1;
        PrimaryAuthFailed |= primaryAuthFailed;
        return true;
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        for (var i = _active; ; i++)
        {
            var (endpoint, client) = _routes[i];
            try
            {
                return await client.GetResponseAsync(list, Adapt(options, endpoint), cancellationToken);
            }
            catch (Exception ex) when (i + 1 < _routes.Length && !cancellationToken.IsCancellationRequested && ShouldFallback(ex))
            {
                _active = i + 1;
                PrimaryAuthFailed |= i == 0 && ex is ClientResultException { Status: 401 or 403 };
            }
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (endpoint, client) = _routes[_active];
        await foreach (var update in client.GetStreamingResponseAsync(messages, Adapt(options, endpoint), cancellationToken))
            yield return update;
    }

    /// <summary>Quy tắc 2–4 của plan 24: hết giờ, 408, 429, 5xx, mạch đang mở, mất kết nối, 401/403.</summary>
    public static bool ShouldFallback(Exception ex) => ex switch
    {
        ProviderPausedException or BrokenCircuitException or TimeoutRejectedException or HttpRequestException => true,
        ClientResultException { Status: 401 or 403 or 408 or 429 or >= 500 } => true,
        _ => false
    };

    /// <summary>
    /// AgentRunner chọn tham số theo API chính. Khi chạy trên API khác thì bỏ tham số API đó không nhận:
    /// OpenAI và Cloudflare không nhận reasoning_effort, JSON mode của Cloudflare làm hỏng cú pháp.
    /// </summary>
    private static ChatOptions? Adapt(ChatOptions? options, AiEndpoint endpoint)
    {
        if (options is null) return null;
        var cloudflare = AgentRunner.IsCloudflare(endpoint.Provider, endpoint.Model);
        var noReasoning = cloudflare || endpoint.Provider == AiProtocol.ProviderOpenAi;
        if (!(noReasoning && options.Reasoning is not null) && !(cloudflare && options.ResponseFormat is not null)) return options;
        var copy = options.Clone();
        if (noReasoning) copy.Reasoning = null;
        if (cloudflare) copy.ResponseFormat = null;
        return copy;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : _routes[_active].Client.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        foreach (var (_, client) in _routes) client.Dispose();
    }
}
