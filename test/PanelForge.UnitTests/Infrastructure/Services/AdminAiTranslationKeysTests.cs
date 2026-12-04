using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.ExternalServices.Translation;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Services;

/// <summary>Plan 11: máy chủ chưa có key dịch thì dịch máy dùng API Admin khai báo ở "Cấu hình AI".</summary>
public sealed class AdminAiTranslationKeysTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IAiKeyProtector> _protector = new();

    public AdminAiTranslationKeysTests() =>
        _protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns((string s) => s.Replace("enc:", ""));

    private AdminAiTranslationKeys Keys => new(_db, _protector.Object);

    private AiProviderCredential AddCredential(string type, string key, string model, bool enabled = true)
    {
        var credential = AiProviderCredential.Create(type + " API", type, null, "enc:" + key, model, null);
        if (!enabled) credential.Update(credential.Name, null, null, model, null, isEnabled: false);
        _db.AiProviderCredentials.Add(credential);
        _db.SaveChanges();
        return credential;
    }

    [Fact]
    public async Task OpenAi_WithoutServerKey_UsesAdminCredentialKeyAndModel()
    {
        AddCredential(AiProviderCredential.OpenAi, "sk-admin", "gpt-admin");
        string? auth = null, body = null;
        var factory = new ReplyFactory(async (request, ct) =>
        {
            auth = request.Headers.Authorization?.ToString();
            body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        });
        var provider = new OpenAiTranslationProvider(factory, Options.Create(new TranslationProviderOptions()), Keys);

        provider.IsEnabled.Should().BeTrue();
        provider.Meter.Should().Be(QuotaResourceType.TranslationTokens);
        var result = await provider.TranslateAsync(
            new TranslationBatch("vi", "en", [new TranslationText(Guid.NewGuid(), "Xin chào")]), default);

        result.Outcome.Should().Be(TranslationProviderOutcome.RateLimited);
        auth.Should().Be("Bearer sk-admin");
        body.Should().Contain("\"model\":\"gpt-admin\"");
    }

    [Fact]
    public void ServerKey_TakesPrecedenceOverAdminCredential()
    {
        AddCredential(AiProviderCredential.Gemini, "admin-key", "gemini-admin");
        var server = new TranslationEndpointOptions { Enabled = false, ApiKey = "server-key", Model = "gemini-server" };

        Keys.Apply(server, AiProviderCredential.Gemini).Should().BeSameAs(server);
    }

    [Fact]
    public void DisabledOrOtherProviderCredential_IsIgnored()
    {
        AddCredential(AiProviderCredential.OpenAi, "sk-off", "gpt-off", enabled: false);
        AddCredential(AiProviderCredential.Gemini, "gemini-key", "gemini-model");
        var server = new TranslationEndpointOptions();

        Keys.Apply(server, AiProviderCredential.OpenAi).Should().BeSameAs(server);
        new GeminiTranslationProvider(new ReplyFactory((_, _) => throw new InvalidOperationException()),
            Options.Create(new TranslationProviderOptions()), Keys).IsEnabled.Should().BeTrue();
    }

    private sealed class ReplyFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new ReplyHandler(reply));
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            reply(request, ct);
    }
}
