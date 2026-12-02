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

internal abstract class TranslationHttpProvider(IHttpClientFactory factory, TranslationEndpointOptions settings)
    : ITranslationProvider
{
    internal const string HttpClientName = "TranslationProviders";
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    protected TranslationEndpointOptions Settings { get; } = settings;
    public abstract TranslationProvider Provider { get; }
    public abstract QuotaResourceType Meter { get; }
    public bool HasSecret => !string.IsNullOrWhiteSpace(Settings.ApiKey);
    public virtual bool IsConfigured => HasSecret;
    public bool IsEnabled => Settings.Enabled && IsConfigured;
    public abstract long ReserveUnits(TranslationBatch batch, long characters);
    protected abstract HttpRequestMessage CreateRequest(TranslationBatch batch);
    protected abstract TranslationProviderResult ParseResponse(JsonElement json, TranslationBatch batch);

    public async Task<TranslationProviderResult> TranslateAsync(TranslationBatch batch, CancellationToken ct)
    {
        if (!IsConfigured) return new(TranslationProviderOutcome.Unavailable);
        try
        {
            using var client = factory.CreateClient(HttpClientName);
            using var request = CreateRequest(batch);
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return new(TranslationProviderOutcome.RateLimited);
            if (response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
                return new(TranslationProviderOutcome.TransientFailure);
            if (!response.IsSuccessStatusCode) return new(TranslationProviderOutcome.Unavailable);

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return ParseResponse(body.RootElement, batch);
        }
        catch (HttpRequestException) { return new(TranslationProviderOutcome.TransientFailure); }
        catch (IOException) { return new(TranslationProviderOutcome.TransientFailure); }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return new(TranslationProviderOutcome.InvalidOutput);
        }
    }

    protected static HttpRequestMessage Post(string url, object body) => new(HttpMethod.Post, url)
    {
        Content = JsonContent.Create(body, options: Json)
    };
}
