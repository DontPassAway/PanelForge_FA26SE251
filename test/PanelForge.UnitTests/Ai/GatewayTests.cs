using System.Net;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Moq;
using Polly.CircuitBreaker;
using PanelForge.AI.Contracts;
using PanelForge.AI.Demo;
using PanelForge.AI.Gateway;
using Xunit;

namespace PanelForge.UnitTests.Ai;

[Collection(TimingSensitiveCollection.Name)]
public class GatewayTests
{
    private sealed class FailingClient : IChatClient
    {
        public int Calls { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new HttpRequestException("provider down");
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Gateway_RetriesTransientErrors_ThenOpensCircuit_AndStopsCallingProvider()
    {
        var opts = Options.Create(new ProviderOptions
        {
            MaxRetries = 2, RetryBaseDelaySeconds = 0, MinCallIntervalMs = 0, BreakerMinimumThroughput = 4,
            BreakerFailureRatio = 0.5, BreakerBreakSeconds = 30, CallTimeoutSeconds = 5
        });
        var inner = new FailingClient();
        var gateway = new LlmGateway(inner, new LlmResilience(opts));
        var msgs = new[] { new ChatMessage(ChatRole.User, "hi") };

        var first = async () => await gateway.GetResponseAsync(msgs);
        await first.Should().ThrowAsync<HttpRequestException>();
        inner.Calls.Should().Be(3, "1 lần gọi + 2 lần thử lại");

        // Lần sau: các lỗi liên tiếp làm mạch mở
        var second = async () => await gateway.GetResponseAsync(msgs);
        await second.Should().ThrowAsync<Exception>();
        var callsWhenOpen = inner.Calls;

        var third = async () => await gateway.GetResponseAsync(msgs);
        var paused = (await third.Should().ThrowAsync<ProviderPausedException>()).Which;
        inner.Calls.Should().Be(callsWhenOpen, "mạch mở: không gọi provider nữa");
        paused.Cause.Should().Be("không kết nối được", "báo lại lỗi thật thay vì chỉ nói mạch mở");
        var (code, message) = LlmGateway.Classify(paused);
        code.Should().Be("PROVIDER_UNAVAILABLE");
        message.Should().Contain("30 giây").And.Contain("không kết nối được");

        LlmGateway.Classify(new BrokenCircuitException()).Code.Should().Be("PROVIDER_UNAVAILABLE");
        LlmGateway.Classify(new HttpRequestException()).Code.Should().Be("PROVIDER_UNAVAILABLE");
        LlmGateway.Classify(new InvalidOperationException("secret=abc")).Message.Should().NotContain("secret=abc");
    }

    /// <summary>NFR-03 (TC-NFR03-04): mỗi lần gọi model của workflow hết giờ sau tối đa 30 giây.</summary>
    [Fact]
    public void WorkflowCallTimeout_IsAtMost30Seconds() =>
        new ProviderOptions().CallTimeoutSeconds.Should().BeInRange(1, 30);

    private sealed class FakeHttpFactory(HttpStatusCode status) : IHttpClientFactory
    {
        public HttpRequestMessage? Last { get; private set; }
        public HttpClient CreateClient(string name) => new(new Handler(this, status));
        private sealed class Handler(FakeHttpFactory f, HttpStatusCode s) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                f.Last = r;
                return Task.FromResult(new HttpResponseMessage(s));
            }
        }
    }

    private static ChatClientFactory Factory(HttpStatusCode status, out FakeHttpFactory http)
    {
        var opts = Options.Create(new ProviderOptions());
        http = new FakeHttpFactory(status);
        return new ChatClientFactory(opts, http);
    }

    private static async Task<Exception?> CallAsync(string endpoint, int maxRetries)
    {
        var factory = new ChatClientFactory(Options.Create(new ProviderOptions
        {
            GeminiOpenAiEndpoint = endpoint, MaxRetries = maxRetries, RetryBaseDelaySeconds = 0, BreakerMinimumThroughput = 100
        }), new FakeHttpFactory(HttpStatusCode.OK));
        using var chat = factory.Create(new AiRunJob(Guid.NewGuid(), AiProtocol.ProviderGemini, "m", "k", 0));
        return await Record.ExceptionAsync(() => chat.GetResponseAsync([new ChatMessage(ChatRole.User, "x")]));
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task OnlyGatewayRetries_SdkDoesNotMultiplyRequests()
    {
        using var server = new HttpListener();
        var url = $"http://127.0.0.1:{FreePort()}/";
        server.Prefixes.Add(url);
        server.Start();
        var hits = 0;
        // Stop() huỷ GetContextAsync trước khi IsListening kịp về false, nên phải tự đánh dấu
        var stopping = false;
        var serving = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var c = await server.GetContextAsync();
                    Interlocked.Increment(ref hits);
                    c.Response.StatusCode = 503;
                    c.Response.Close();
                }
            }
            catch (Exception) when (Volatile.Read(ref stopping)) { }
        });

        var error = await CallAsync(url, maxRetries: 1);
        Volatile.Write(ref stopping, true);
        server.Stop();
        await serving;

        LlmGateway.Classify(error!).Code.Should().Be("PROVIDER_ERROR");
        hits.Should().Be(2, "một lần gọi + một lần thử lại của gateway");
    }

    [Fact]
    public async Task ConnectionFailure_IsTransient_AndAllowsFallback()
    {
        var error = await CallAsync($"http://127.0.0.1:{FreePort()}/", maxRetries: 1);

        LlmGateway.Classify(error!).Code.Should().Be("PROVIDER_UNAVAILABLE");
        FallbackChatClient.ShouldFallback(error!).Should().BeTrue();
    }

    [Fact]
    public void Factory_GeminiWithoutKeyIsRefused()
    {
        var f = Factory(HttpStatusCode.OK, out _);

        var noKey = () => f.Create(new AiRunJob(Guid.NewGuid(), "Gemini", "gemini-2.5-flash", null, 2));
        noKey.Should().Throw<InvalidOperationException>();
        f.Create(new AiRunJob(Guid.NewGuid(), "Gemini", "gemini-2.5-flash", "k", 2)).Should().BeOfType<FallbackChatClient>();
    }

    [Fact]
    public void RateLimitState_IsSeparatePerApiKey()
    {
        var f = Factory(HttpStatusCode.OK, out _);
        f.ResilienceFor("key-old").RegisterRateLimited(TimeSpan.FromMinutes(1));

        f.ResilienceFor("key-old").CooldownRemaining.Should().BePositive();
        f.ResilienceFor("key-new").CooldownRemaining.Should().Be(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.NotFound, "MODEL_UNAVAILABLE")]
    [InlineData(HttpStatusCode.Forbidden, "PROVIDER_AUTH_FAILED")]
    [InlineData(HttpStatusCode.InternalServerError, "PROVIDER_UNAVAILABLE")]
    public async Task Factory_ProbesGeminiModelAvailability_BeforeRunning(HttpStatusCode status, string? expectedCode)
    {
        var f = Factory(status, out var http);

        var probe = await f.ProbeGeminiModelAsync(new AiRunJob(Guid.NewGuid(), "Gemini", "gemini-2.5-flash", "key-xyz", 2), default);

        probe?.Code.Should().Be(expectedCode);
        if (expectedCode is null) probe.Should().BeNull();
        http.Last!.RequestUri!.AbsolutePath.Should().EndWith("/models/gemini-2.5-flash");
        http.Last.RequestUri.Query.Should().BeEmpty("key đi bằng header, không nằm trong URL/log");
        http.Last.Headers.GetValues("x-goog-api-key").Single().Should().Be("key-xyz");
    }
}