using System.Text.Json;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.ExternalServices.Translation;

internal sealed class AzureTranslationProvider(IHttpClientFactory factory, IOptions<TranslationProviderOptions> options)
    : TranslationHttpProvider(factory, () => options.Value.Azure)
{
    public override TranslationProvider Provider => TranslationProvider.Azure;
    public override QuotaResourceType Meter => QuotaResourceType.TranslationCharacters;
    public override long ReserveUnits(TranslationBatch batch, long characters) => characters;

    protected override HttpRequestMessage CreateRequest(TranslationBatch batch)
    {
        var source = Uri.EscapeDataString(batch.SourceLanguage);
        var target = Uri.EscapeDataString(batch.TargetLanguage);
        var request = Post($"https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&from={source}&to={target}",
            batch.Elements.Select(e => new Dictionary<string, string> { ["Text"] = e.Text }).ToArray());
        request.Headers.Add("Ocp-Apim-Subscription-Key", Settings.ApiKey);
        if (!string.IsNullOrWhiteSpace(Settings.Region))
            request.Headers.Add("Ocp-Apim-Subscription-Region", Settings.Region);
        return request;
    }

    protected override TranslationProviderResult ParseResponse(JsonElement json, TranslationBatch batch)
    {
        if (json.GetArrayLength() != batch.Elements.Count) return new(TranslationProviderOutcome.InvalidOutput);
        var elements = new List<TranslationText>(batch.Elements.Count);
        for (var index = 0; index < batch.Elements.Count; index++)
        {
            var translations = json[index].GetProperty("translations");
            if (translations.GetArrayLength() != 1
                || !string.Equals(translations[0].GetProperty("to").GetString(), batch.TargetLanguage,
                    StringComparison.OrdinalIgnoreCase))
                return new(TranslationProviderOutcome.InvalidOutput);
            // Azure returns one row per submitted text in the same order.
            elements.Add(new(batch.Elements[index].ElementId, translations[0].GetProperty("text").GetString() ?? ""));
        }
        return new(TranslationProviderOutcome.Success, elements);
    }
}
