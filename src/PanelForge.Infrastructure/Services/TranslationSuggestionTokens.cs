using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using PanelForge.Application.Features.Chapters.Commands.Editions;

namespace PanelForge.Infrastructure.Services;

internal sealed class TranslationSuggestionTokens(IDataProtectionProvider provider) : ITranslationSuggestionTokens
{
    private readonly ITimeLimitedDataProtector _protector = provider
        .CreateProtector("PanelForge.TranslationSuggestion.v1").ToTimeLimitedDataProtector();

    public string Protect(TranslationSuggestionTicket ticket) =>
        _protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));

    public TranslationSuggestionTicket? Read(string token)
    {
        try { return JsonSerializer.Deserialize<TranslationSuggestionTicket>(_protector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return null; }
    }
}
