using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace PanelForge.AI.Gateway;

/// <summary>Pipeline timeout + retry có giới hạn + circuit breaker, dùng chung (singleton) để trạng thái mạch tồn tại qua nhiều run.</summary>
public sealed class LlmResilience
{
    /// <summary>Thử lại có giới hạn; mỗi lần thử đi qua <see cref="BreakerPipeline"/>.</summary>
    public ResiliencePipeline RetryPipeline { get; }
    /// <summary>Circuit breaker theo key, dùng chung cho cả cách gọi có thử lại và không thử lại.</summary>
    public ResiliencePipeline BreakerPipeline { get; }
    public ResiliencePipeline TimeoutPipeline { get; }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _cooldownBase, _cooldownMax;
    private DateTime _lastCallUtc = DateTime.MinValue;
    private DateTime _cooldownUntilUtc = DateTime.MinValue;
    private int _rateLimitStreak;
    private readonly ILogger _logger;
    private string? _lastFailure;

    /// <summary>Số giây ngừng gọi provider khi mạch mở.</summary>
    public int BreakSeconds { get; }

    /// <summary>Mô tả lỗi tạm thời gần nhất (mã HTTP, hết giờ, mất kết nối); không chứa nội dung phản hồi hay key.</summary>
    public string? LastFailure => _lastFailure;

    public void RecordFailure(Exception e, int attempt)
    {
        _lastFailure = LlmGateway.Describe(e);
        _logger.LogWarning("Gọi Gemini lỗi tạm thời ở lần thử {Attempt}: {Cause}", attempt + 1, _lastFailure);
    }

    /// <summary>
    /// Giãn cách THÍCH ỨNG (dùng chung mọi run): bình thường không chờ (trừ MinCallIntervalMs nếu cấu hình), chỉ khi provider đã trả 429
    /// thì mọi lần gọi sau chờ hết thời gian nghỉ (Retry-After hoặc lùi luỹ thừa), rồi trở lại tốc độ bình thường khi gọi thành công.
    /// </summary>
    public async Task ThrottleAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            DateTime cooldownUntil;
            lock (_sync) cooldownUntil = _cooldownUntilUtc;
            var notBefore = _lastCallUtc + _minInterval;
            if (cooldownUntil > notBefore) notBefore = cooldownUntil;
            var wait = notBefore - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _lastCallUtc = DateTime.UtcNow;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Provider trả 429: nghỉ theo Retry-After nếu có, không thì base × 2^(lần liên tiếp - 1), tối đa cooldownMax.</summary>
    public void RegisterRateLimited(TimeSpan? retryAfter)
    {
        lock (_sync)
        {
            _rateLimitStreak++;
            var backoff = retryAfter ?? TimeSpan.FromTicks(_cooldownBase.Ticks * (1L << Math.Min(_rateLimitStreak - 1, 6)));
            if (backoff > _cooldownMax) backoff = _cooldownMax;
            var until = DateTime.UtcNow + backoff;
            if (until > _cooldownUntilUtc) _cooldownUntilUtc = until;
        }
    }

    public void RegisterSuccess()
    {
        lock (_sync) _rateLimitStreak = 0;
    }

    /// <summary>Thời gian nghỉ còn lại (cho test/health).</summary>
    public TimeSpan CooldownRemaining
    {
        get
        {
            DateTime until;
            lock (_sync) until = _cooldownUntilUtc;
            return until > DateTime.UtcNow ? until - DateTime.UtcNow : TimeSpan.Zero;
        }
    }

    public LlmResilience(IOptions<ProviderOptions> options, ILogger? logger = null)
    {
        var o = options.Value;
        _logger = logger ?? NullLogger.Instance;
        BreakSeconds = o.BreakerBreakSeconds;
        _minInterval = TimeSpan.FromMilliseconds(Math.Max(0, o.MinCallIntervalMs));
        _cooldownBase = TimeSpan.FromSeconds(Math.Max(1, o.RateLimitCooldownSeconds));
        _cooldownMax = TimeSpan.FromSeconds(Math.Max(o.RateLimitCooldownSeconds, o.RateLimitCooldownMaxSeconds));
        var transient = new PredicateBuilder()
            .Handle<HttpRequestException>()
            .Handle<TimeoutRejectedException>()
            .Handle<ClientResultException>(IsTransient);

        RetryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = transient,
                MaxRetryAttempts = o.MaxRetries,
                Delay = TimeSpan.FromSeconds(o.RetryBaseDelaySeconds),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    if (args.Outcome.Exception is { } e) RecordFailure(e, args.AttemptNumber);
                    return default;
                }
            })
            .Build();

        BreakerPipeline = new ResiliencePipelineBuilder()
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ShouldHandle = transient,
                FailureRatio = o.BreakerFailureRatio,
                SamplingDuration = TimeSpan.FromSeconds(o.BreakerSamplingSeconds),
                MinimumThroughput = o.BreakerMinimumThroughput,
                BreakDuration = TimeSpan.FromSeconds(o.BreakerBreakSeconds),
                OnOpened = _ =>
                {
                    _logger.LogWarning("Tạm dừng gọi Gemini {Seconds} giây vì lỗi liên tiếp; lỗi gần nhất: {Cause}",
                        o.BreakerBreakSeconds, _lastFailure ?? "không rõ");
                    return default;
                }
            })
            .Build();

        TimeoutPipeline = new ResiliencePipelineBuilder()
            .AddTimeout(TimeSpan.FromSeconds(o.CallTimeoutSeconds))
            .Build();
    }

    /// <summary>Status 0: SDK không nhận được phản hồi (mất kết nối).</summary>
    internal static bool IsTransient(ClientResultException e) => e.Status is 0 or 408 or 429 or >= 500;
}

/// <summary>Mạch đang mở: không gọi provider; mang theo lỗi gần nhất để báo người dùng lý do thật.</summary>
public sealed class ProviderPausedException(string? cause, int seconds)
    : Exception($"Tạm dừng gọi Gemini {seconds} giây; lỗi gần nhất: {cause ?? "không rõ"}.")
{
    public string? Cause { get; } = cause;
    public int Seconds { get; } = seconds;
}

/// <summary>
/// Cổng duy nhất tới model: mọi agent gọi qua IChatClient này. Thêm timeout/retry/circuit breaker;
/// lỗi tạm thời được thử lại có giới hạn, mạch mở thì trả lỗi ngay (BrokenCircuitException) mà không gọi provider.
/// <paramref name="retry"/> = false khi API này còn API dự phòng phía sau: lỗi tạm thời ném ra ngay để
/// <see cref="FallbackChatClient"/> chuyển sang dự phòng, thay vì chờ vài phút thử lại API đang lỗi (plan 24).
/// </summary>
public sealed class LlmGateway : DelegatingChatClient
{
    private readonly LlmResilience _resilience;
    private readonly bool _retry;

    public LlmGateway(IChatClient inner, LlmResilience resilience, bool retry = true) : base(inner)
    {
        _resilience = resilience;
        _retry = retry;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        try
        {
            return await ExecuteAsync(list, options, cancellationToken);
        }
        catch (BrokenCircuitException)
        {
            throw new ProviderPausedException(_resilience.LastFailure, _resilience.BreakSeconds);
        }
    }

    private async Task<ChatResponse> ExecuteAsync(IList<ChatMessage> list, ChatOptions? options, CancellationToken cancellationToken)
    {
        if (!_retry)
        {
            // Đang nghỉ sau 429: không chờ hết giờ nghỉ mà báo ngay để chuyển sang API dự phòng.
            if (_resilience.CooldownRemaining is { TotalSeconds: > 0 } wait)
                throw new ProviderPausedException(_resilience.LastFailure, (int)Math.Ceiling(wait.TotalSeconds));
            try
            {
                return await AttemptAsync(list, options, cancellationToken);
            }
            catch (Exception e) when (e is HttpRequestException or TimeoutRejectedException
                || e is ClientResultException c && LlmResilience.IsTransient(c))
            {
                _resilience.RecordFailure(e, 0);
                throw;
            }
        }
        return await _resilience.RetryPipeline.ExecuteAsync(ct => new ValueTask<ChatResponse>(AttemptAsync(list, options, ct)),
            cancellationToken);
    }

    private async Task<ChatResponse> AttemptAsync(IList<ChatMessage> list, ChatOptions? options, CancellationToken cancellationToken)
    {
        return await _resilience.BreakerPipeline.ExecuteAsync(async ct =>
        {
            // Mỗi lần thử (kể cả retry) đều qua cổng giãn cách bên ngoài timeout từng lần gọi: tránh sleep 429 gây TimeoutRejectedException giả
            await _resilience.ThrottleAsync(ct);
            return await _resilience.TimeoutPipeline.ExecuteAsync(async callCt =>
            {
                try
                {
                    var response = await base.GetResponseAsync(list, options, callCt);
                    _resilience.RegisterSuccess();
                    return response;
                }
                catch (ClientResultException e) when (e.Status == 429)
                {
                    _resilience.RegisterRateLimited(RetryAfter(e));
                    throw;
                }
            }, ct);
        }, cancellationToken);
    }

    private static TimeSpan? RetryAfter(ClientResultException e)
    {
        var raw = e.GetRawResponse();
        if (raw is null || !raw.Headers.TryGetValue("Retry-After", out var value)) return null;
        return int.TryParse(value, out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(Math.Min(seconds, 120)) : null;
    }

    /// <summary>Mô tả ngắn một lỗi tạm thời cho log và thông báo; không chứa nội dung phản hồi hay key.</summary>
    public static string Describe(Exception e) => e switch
    {
        ClientResultException { Status: 429 } => "HTTP 429, giới hạn tần suất hoặc hết quota",
        ClientResultException { Status: >= 500 } c => $"HTTP {c.Status}, nhà cung cấp AI quá tải hoặc lỗi máy chủ",
        ClientResultException { Status: 0 } => "không kết nối được",
        ClientResultException c => $"HTTP {c.Status}",
        TimeoutRejectedException => "hết thời gian chờ phản hồi",
        HttpRequestException => "không kết nối được",
        _ => e.GetType().Name
    };

    /// <summary>Mã lỗi ổn định (ghi vào step) + thông điệp không chứa nội dung phản hồi/khoá của provider.</summary>
    public static (string Code, string Message) Classify(Exception ex) => ex switch
    {
        ProviderPausedException p => ("PROVIDER_UNAVAILABLE",
            $"Tạm dừng gọi nhà cung cấp AI {p.Seconds} giây vì lỗi liên tiếp (lỗi gần nhất: {p.Cause ?? "không rõ"}). Thử lại sau {p.Seconds} giây."),
        BrokenCircuitException => ("PROVIDER_UNAVAILABLE", "Tạm dừng gọi nhà cung cấp AI vì lỗi liên tiếp. Thử lại sau ít phút."),
        TimeoutRejectedException => ("PROVIDER_UNAVAILABLE", "Nhà cung cấp AI không phản hồi trong thời gian chờ. Thử lại sau."),
        HttpRequestException or ClientResultException { Status: 0 } => ("PROVIDER_UNAVAILABLE", "Không kết nối được nhà cung cấp AI. Kiểm tra mạng rồi thử lại."),
        ClientResultException { Status: 401 or 403 } e => ("PROVIDER_AUTH_FAILED", $"Nhà cung cấp AI từ chối API key (HTTP {e.Status})."),
        ClientResultException { Status: 404 } => ("MODEL_UNAVAILABLE", "Model không tồn tại hoặc không khả dụng cho API key này (HTTP 404)."),
        ClientResultException { Status: 429 } => ("PROVIDER_UNAVAILABLE",
            "Nhà cung cấp AI giới hạn tần suất hoặc API key đã hết quota (HTTP 429). Thử lại sau khoảng 1 phút; nếu vẫn lỗi, Admin kiểm tra quota của key."),
        ClientResultException { Status: >= 500 } e => ("PROVIDER_ERROR",
            $"Nhà cung cấp AI đang quá tải hoặc lỗi máy chủ (HTTP {e.Status}). Thử lại sau ít phút."),
        ClientResultException e => ("PROVIDER_ERROR", $"Nhà cung cấp AI trả lỗi HTTP {e.Status}."),
        OperationCanceledException => ("RUN_TIMEOUT", "Run bị huỷ hoặc quá thời gian."),
        _ => ("PROVIDER_ERROR", $"Lỗi khi gọi provider ({ex.GetType().Name}).")
    };
}