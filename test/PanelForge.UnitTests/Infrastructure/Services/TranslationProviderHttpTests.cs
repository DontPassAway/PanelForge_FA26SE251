using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.ExternalServices.Translation;

namespace PanelForge.UnitTests.Infrastructure.Services;

public sealed class TranslationProviderHttpTests
{
    private static readonly TranslationBatch Batch = new("vi", "en",
        [new(Guid.NewGuid(), "Chào em."), new(Guid.NewGuid(), "Đi nào.")]);
    private const string TestKey = "fake-provider-key";

    [Fact]
    public async Task Azure_SendsOrderedTextAndMapsOrderedRowsBackToElementIds()
    {
        var options = Options.Create(new TranslationProviderOptions
        {
            Azure = new() { Enabled = true, ApiKey = TestKey, Region = "test-region" }
        });
        var factory = new ReplyFactory(async (request, ct) =>
        {
            request.RequestUri!.Host.Should().Be("api.cognitive.microsofttranslator.com");
            request.RequestUri.Query.Should().Contain("api-version=3.0").And.Contain("from=vi").And.Contain("to=en");
            request.Headers.GetValues("Ocp-Apim-Subscription-Key").Should().ContainSingle().Which.Should().Be(TestKey);
            request.Headers.GetValues("Ocp-Apim-Subscription-Region").Should().ContainSingle().Which.Should().Be("test-region");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            json.RootElement.EnumerateArray().Select(e => e.GetProperty("Text").GetString())
                .Should().Equal(Batch.Elements.Select(e => e.Text));
            return Reply("""[{"translations":[{"text":"Hello.","to":"en"}]},{"translations":[{"text":"Let's go.","to":"en"}]}]""");
        });

        var result = await new AzureTranslationProvider(factory, options).TranslateAsync(Batch, default);
        result.Outcome.Should().Be(TranslationProviderOutcome.Success);
        result.Elements.Should().Equal(new TranslationText(Batch.Elements[0].ElementId, "Hello."),
            new TranslationText(Batch.Elements[1].ElementId, "Let's go."));
    }

    [Theory]
    [InlineData(TranslationProvider.Gemini)]
    [InlineData(TranslationProvider.OpenAI)]
    public async Task StructuredProviders_SendSchemaAndUseReportedTokens(TranslationProvider id)
    {
        var options = Options.Create(new TranslationProviderOptions
        {
            Gemini = new() { Enabled = true, Model = "test-gemini", ApiKey = TestKey },
            OpenAI = new() { Enabled = true, Model = "test-openai", ApiKey = TestKey, Meter = QuotaResourceType.TranslationTokens }
        });
        var elements = Batch.Elements.Reverse().Select(e => new { elementId = e.ElementId, text = "Translated" }).ToArray();
        var output = JsonSerializer.Serialize(new { elements });
        var factory = new ReplyFactory(async (request, ct) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = json.RootElement;
            string input;
            if (id == TranslationProvider.Gemini)
            {
                request.RequestUri!.AbsoluteUri.Should().Be("https://generativelanguage.googleapis.com/v1beta/models/test-gemini:generateContent");
                request.Headers.GetValues("x-goog-api-key").Should().ContainSingle().Which.Should().Be(TestKey);
                body.GetProperty("generationConfig").GetProperty("responseJsonSchema").GetProperty("type").GetString()
                    .Should().Be("object");
                input = body.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
            }
            else
            {
                request.RequestUri!.AbsoluteUri.Should().Be("https://api.openai.com/v1/chat/completions");
                request.Headers.Authorization!.Parameter.Should().Be(TestKey);
                body.GetProperty("model").GetString().Should().Be("test-openai");
                body.GetProperty("store").GetBoolean().Should().BeFalse();
                body.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean().Should().BeTrue();
                input = body.GetProperty("messages")[1].GetProperty("content").GetString()!;
            }
            using var submitted = JsonDocument.Parse(input);
            submitted.RootElement.GetProperty("elements").EnumerateArray().Select(e => e.GetProperty("elementId").GetGuid())
                .Should().Equal(Batch.Elements.Select(e => e.ElementId));

            return id == TranslationProvider.Gemini
                ? Reply(JsonSerializer.Serialize(new
                {
                    candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = output } } } } },
                    usageMetadata = new { totalTokenCount = 77 }
                }))
                : Reply(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { finish_reason = "stop", message = new { content = output } } },
                    usage = new { total_tokens = 77 }
                }));
        });

        ITranslationProvider provider = id == TranslationProvider.Gemini
            ? new GeminiTranslationProvider(factory, options)
            : new OpenAiTranslationProvider(factory, options);
        var result = await provider.TranslateAsync(Batch, default);
        result.Outcome.Should().Be(TranslationProviderOutcome.Success);
        result.Tokens.Should().Be(77);
        result.Elements!.Select(e => e.ElementId).Should().Equal(elements.Select(e => e.elementId));
        provider.ReserveUnits(Batch, 15).Should().BeGreaterThan(result.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "{}", TranslationProviderOutcome.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", TranslationProviderOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.OK, "[]", TranslationProviderOutcome.InvalidOutput)]
    public async Task Azure_MapsProviderFailureWithoutReturningRawHttpError(
        HttpStatusCode status, string body, TranslationProviderOutcome outcome)
    {
        var options = Options.Create(new TranslationProviderOptions { Azure = new() { Enabled = true, ApiKey = TestKey } });
        var factory = new ReplyFactory((_, _) => Task.FromResult(Reply(body, status)));
        var result = await new AzureTranslationProvider(factory, options).TranslateAsync(Batch, default);
        result.Outcome.Should().Be(outcome);
        result.Elements.Should().BeNull();
    }

    [Fact]
    public async Task OpenAi_RequiresAnExplicitMeterBeforeSendingAnyText()
    {
        var options = Options.Create(new TranslationProviderOptions
        {
            OpenAI = new() { Enabled = true, Model = "test-openai", ApiKey = TestKey }
        });
        var factory = new ReplyFactory((_, _) => throw new InvalidOperationException("Unexpected HTTP call"));
        var provider = new OpenAiTranslationProvider(factory, options);
        provider.IsEnabled.Should().BeFalse();
        (await provider.TranslateAsync(Batch, default)).Outcome.Should().Be(TranslationProviderOutcome.Unavailable);
    }

    [Fact]
    public async Task HealthCheck_UsesOnlyTheFixedSample()
    {
        var options = Options.Create(new TranslationProviderOptions { Azure = new() { Enabled = true, ApiKey = TestKey } });
        var factory = new ReplyFactory(async (request, ct) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            json.RootElement.GetArrayLength().Should().Be(1);
            json.RootElement[0].GetProperty("Text").GetString().Should().Be("Xin chào.");
            return Reply("""[{"translations":[{"text":"Hello.","to":"en"}]}]""");
        });
        var check = new TranslationProviderHealthCheck([new AzureTranslationProvider(factory, options)],
            NullLogger<TranslationProviderHealthCheck>.Instance);

        var result = await check.CheckAsync(TranslationProvider.Azure, default);
        result.Configured.Should().BeTrue();
        result.Healthy.Should().BeTrue();
        (await check.CheckAsync(TranslationProvider.Gemini, default)).Configured.Should().BeFalse();
    }

    private static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class ReplyFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new ReplyHandler(reply));
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request, ct);
    }
}
