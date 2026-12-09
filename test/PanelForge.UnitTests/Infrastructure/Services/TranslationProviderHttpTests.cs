using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.ExternalServices.Translation;

namespace PanelForge.UnitTests.Infrastructure.Services;

/// <summary>Plan 24: API dịch nhận key và model từ tuyến Dịch; 401/403 tách riêng để chuyển dự phòng và báo Admin.</summary>
public sealed class TranslationProviderHttpTests
{
    private static readonly TranslationBatch Batch = new("vi", "en",
        [new(Guid.NewGuid(), "Chào em."), new(Guid.NewGuid(), "Đi nào.")]);
    private const string TestKey = "fake-provider-key";

    [Theory]
    [InlineData(TranslationProvider.Gemini)]
    [InlineData(TranslationProvider.OpenAI)]
    public async Task StructuredProviders_SendSchemaAndUseReportedTokens(TranslationProvider id)
    {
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
            ? new GeminiTranslationProvider(factory)
            : new OpenAiTranslationProvider(factory);
        var endpoint = new TranslationEndpoint(Guid.NewGuid(), TestKey, id == TranslationProvider.Gemini ? "test-gemini" : "test-openai");
        var result = await provider.TranslateAsync(Batch, endpoint, default);
        result.Outcome.Should().Be(TranslationProviderOutcome.Success);
        result.Tokens.Should().Be(77);
        result.Elements!.Select(e => e.ElementId).Should().Equal(elements.Select(e => e.elementId));
        provider.ReserveUnits(Batch, 15).Should().BeGreaterThan(result.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, TranslationProviderOutcome.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, TranslationProviderOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.RequestTimeout, TranslationProviderOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.Unauthorized, TranslationProviderOutcome.AuthRejected)]
    [InlineData(HttpStatusCode.Forbidden, TranslationProviderOutcome.AuthRejected)]
    [InlineData(HttpStatusCode.BadRequest, TranslationProviderOutcome.Unavailable)]
    public async Task HttpFailure_MapsToOutcomeWithoutReturningRawError(HttpStatusCode status, TranslationProviderOutcome outcome)
    {
        var factory = new ReplyFactory((_, _) => Task.FromResult(Reply("{\"error\":\"raw provider detail\"}", status)));
        var endpoint = new TranslationEndpoint(Guid.NewGuid(), TestKey, "test-gemini");

        var result = await new GeminiTranslationProvider(factory).TranslateAsync(Batch, endpoint, default);

        result.Outcome.Should().Be(outcome);
        result.Elements.Should().BeNull();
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
