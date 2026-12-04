using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.ExternalServices.Translation;

public sealed class TranslationProviderOptions
{
    public const string SectionName = "TranslationProviders";
    public TranslationEndpointOptions Azure { get; set; } = new();
    public TranslationEndpointOptions Gemini { get; set; } = new();
    public TranslationEndpointOptions OpenAI { get; set; } = new();
}

public sealed class TranslationEndpointOptions
{
    public bool Enabled { get; set; }
    public string? ApiKey { get; set; }
    public string? Region { get; set; }
    public string? Model { get; set; }
    public QuotaResourceType? Meter { get; set; }
}

internal abstract class TranslationHttpProvider(IHttpClientFactory factory, Func<TranslationEndpointOptions> settings)
    : ITranslationProvider
{
    internal const string HttpClientName = "TranslationProviders";
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // Đọc lúc cần: key có thể lấy từ DB (AdminAiTranslationKeys), không truy vấn khi chỉ dựng provider
    private readonly Lazy<TranslationEndpointOptions> _settings = new(settings);
    protected TranslationEndpointOptions Settings => _settings.Value;
    public abstract TranslationProvider Provider { get; }
    public abstract QuotaResourceType Meter { get; }
    public bool HasSecret => !string.IsNullOrWhiteSpace(Settings.ApiKey);
    public virtual bool IsConfigured => HasSecret;
    public bool IsEnabled => Settings.Enabled && IsConfigured;
    public abstract long ReserveUnits(TranslationBatch batch, long characters);
    protected abstract HttpRequestMessage CreateRequest(TranslationBatch batch);
    protected abstract TranslationProviderResult ParseResponse(JsonElement json, TranslationBatch batch);

    public Task<TranslationProviderResult> TranslateAsync(TranslationBatch batch, CancellationToken ct) =>
        SendAsync(() => CreateRequest(batch), json => ParseResponse(json, batch), o => new TranslationProviderResult(o), ct);

    /// <summary>Gửi một yêu cầu và quy lỗi HTTP về <see cref="TranslationProviderOutcome"/> giống nhau cho mọi loại gọi.</summary>
    protected async Task<TResult> SendAsync<TResult>(
        Func<HttpRequestMessage> create, Func<JsonElement, TResult> parse, Func<TranslationProviderOutcome, TResult> fail,
        CancellationToken ct)
    {
        if (!IsConfigured) return fail(TranslationProviderOutcome.Unavailable);
        try
        {
            using var client = factory.CreateClient(HttpClientName);
            using var request = create();
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return fail(TranslationProviderOutcome.RateLimited);
            if (response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
                return fail(TranslationProviderOutcome.TransientFailure);
            if (!response.IsSuccessStatusCode) return fail(TranslationProviderOutcome.Unavailable);

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return parse(body.RootElement);
        }
        catch (HttpRequestException) { return fail(TranslationProviderOutcome.TransientFailure); }
        catch (IOException) { return fail(TranslationProviderOutcome.TransientFailure); }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return fail(TranslationProviderOutcome.InvalidOutput);
        }
    }

    protected static HttpRequestMessage Post(string url, object body) => new(HttpMethod.Post, url)
    {
        Content = JsonContent.Create(body, options: Json)
    };
}
