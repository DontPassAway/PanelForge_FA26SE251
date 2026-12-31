using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>OpenAI Images: không tham chiếu gọi images/generations (JSON); có tham chiếu gọi images/edits (multipart image[]).</summary>
public class OpenAiImageGeneratorTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Req, string? Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add((r, r.Content is null ? null : await r.Content.ReadAsStringAsync(ct)));
            return f(r);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Image() =>
        Json($$$"""{"data":[{"b64_json":"{{{Convert.ToBase64String(Png)}}}"}],"usage":{"input_tokens":50,"output_tokens":1056}}""");

    private static ImageGenRequest Req(params ImageReference[] refs) =>
        new(ImageProviders.OpenAi, "gpt-image-2", " oa-key ", "a fox", refs);

    [Fact]
    public async Task WithoutReferences_PostsJsonToGenerations_AndReturnsImageWithTokens()
    {
        var handler = new Handler(_ => Image());

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(Req(), default);

        res.Succeeded.Should().BeTrue();
        Convert.FromBase64String(res.ImageBase64!).Should().Equal(Png);
        res.MimeType.Should().Be("image/png");
        (res.PromptTokens, res.CompletionTokens).Should().Be((50L, 1056L));
        var (req, body) = handler.Calls.Single();
        req.RequestUri!.ToString().Should().Be("https://api.openai.com/v1/images/generations");
        req.Headers.Authorization!.Scheme.Should().Be("Bearer");
        req.Headers.Authorization.Parameter.Should().Be("oa-key");
        var json = JsonNode.Parse(body!)!;
        json["model"]!.GetValue<string>().Should().Be("gpt-image-2");
        json["prompt"]!.GetValue<string>().Should().Be("a fox");
        json["response_format"].Should().BeNull("model gpt-image không nhận response_format");
    }

    [Fact]
    public async Task WithReferences_PostsMultipartToEdits_WithEachImageAndItsRoleInPrompt()
    {
        var handler = new Handler(_ => Image());
        var sheet = new ImageReference("Rin", "image/png", Convert.ToBase64String(Png));
        var input = new ImageReference(ImageReference.InputLabel, "image/jpeg", Convert.ToBase64String(Png));

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(Req(input, sheet), default);

        res.Succeeded.Should().BeTrue();
        var (req, body) = handler.Calls.Single();
        req.RequestUri!.ToString().Should().Be("https://api.openai.com/v1/images/edits");
        req.Content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
        body.Should().Contain("name=\"image[]\"; filename=ref1.jpg").And.Contain("name=\"image[]\"; filename=ref2.png");
        body.Should().Contain("Image 1, input image").And.Contain("Image 2, character reference sheet: Rin").And.Contain("a fox");
    }

    [Theory]
    [InlineData("moderation_blocked")]
    [InlineData("content_policy_violation")]
    public async Task ModerationBlock_IsSafetyBlocked_NotProviderError(string code)
    {
        var handler = new Handler(_ => Json($$$"""{"error":{"code":"{{{code}}}","message":"blocked"}}""", HttpStatusCode.BadRequest));

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(Req(), default);

        res.SafetyBlocked.Should().BeTrue();
        res.ErrorCode.Should().Be("SAFETY_BLOCKED");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "PROVIDER_AUTH_FAILED")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "PROVIDER_ERROR")]
    public async Task HttpErrors_MapToCodesThatDriveFallback(HttpStatusCode status, string expected)
    {
        var handler = new Handler(_ => Json("""{"error":{"code":null,"message":"x"}}""", status));

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(Req(), default);

        res.Succeeded.Should().BeFalse();
        res.SafetyBlocked.Should().BeFalse();
        res.ErrorCode.Should().Be(expected);
    }

    [Fact]
    public async Task OkWithoutImage_IsNoImage()
    {
        var handler = new Handler(_ => Json("""{"data":[]}"""));

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(Req(), default);

        res.ErrorCode.Should().Be("NO_IMAGE");
    }
}
