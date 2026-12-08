using System.Net;
using FluentAssertions;
using Moq;
using PanelForge.Infrastructure.Services;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Services;

public class AiProviderValidatorTests
{
    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Key = request.Headers.GetValues("x-goog-api-key").Single();
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private static AiProviderValidator Create(Handler handler) =>
        new(Mock.Of<IHttpClientFactory>(f => f.CreateClient(It.IsAny<string>()) == new HttpClient(handler)));

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Gemini_UsesGoogleAnswer(HttpStatusCode status, bool ok)
    {
        var handler = new Handler(status);
        (await Create(handler).ValidateCredentialsAsync("Google Gemini", " key-123 ")).IsSuccess.Should().Be(ok);
        handler.Key.Should().Be("key-123");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task ProbeAsync_Reports429And5xxHonestlyForTestButton(HttpStatusCode status, bool ok)
    {
        var handler = new Handler(status);
        (await Create(handler).ProbeAsync("Gemini", null, "key-123")).IsSuccess.Should().Be(ok);
    }

    [Theory]
    [InlineData("••••abcd")]
    [InlineData("key with spaces")]
    public async Task MaskedOrInvalidToken_IsRejectedWithoutFormatException(string badToken)
    {
        var validator = new AiProviderValidator(Mock.Of<IHttpClientFactory>());
        (await validator.ValidateCredentialsAsync("Gemini", badToken)).IsSuccess.Should().BeFalse();
        (await validator.ValidateCredentialsAsync("OpenAI", badToken)).IsSuccess.Should().BeFalse();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f(r));
    }

    [Fact]
    public async Task OtherProviders_AreRejected_WithoutCallingNetwork()
    {
        var handler = new Handler(HttpStatusCode.OK);
        (await Create(handler).ValidateCredentialsAsync("Unknown", "unused-token")).IsSuccess.Should().BeFalse();
        handler.Key.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    public async Task OpenAiProbe_UsesBearerAuthentication(HttpStatusCode status, bool success)
    {
        var http = new HttpClient(new StubHandler(request =>
        {
            request.RequestUri!.AbsoluteUri.Should().Be("https://api.openai.com/v1/models");
            request.Headers.Authorization!.Scheme.Should().Be("Bearer");
            request.Headers.Authorization.Parameter.Should().Be("test-token");
            return new HttpResponseMessage(status);
        }));
        var validator = new AiProviderValidator(Mock.Of<IHttpClientFactory>(f => f.CreateClient(It.IsAny<string>()) == http));

        (await validator.ProbeAsync("OpenAI", null, "test-token")).IsSuccess.Should().Be(success);
    }
}
