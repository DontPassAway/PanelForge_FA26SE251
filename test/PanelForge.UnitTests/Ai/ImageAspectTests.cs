using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Features.AiImages.Common;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// Ảnh AI theo đúng hình khung panel: tỉ lệ khung → tỉ lệ gần nhất nhà cung cấp nhận, gửi kèm request; model không nhận tham số tỉ lệ
/// thì gửi lại một lần không kèm (400 không sinh ảnh nên không tốn lượt).
/// </summary>
public class ImageAspectTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private sealed class Handler(Func<string?, HttpResponseMessage> f) : HttpMessageHandler
    {
        public List<string?> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? null : await r.Content.ReadAsStringAsync(ct);
            Bodies.Add(body);
            return f(body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage GeminiImage() =>
        Json($$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"{{{Convert.ToBase64String(Png)}}}"}}]}}]}""");

    private static HttpResponseMessage OpenAiImage() => Json($$$"""{"data":[{"b64_json":"{{{Convert.ToBase64String(Png)}}}"}]}""");

    private static Task<ImageGenResponse> GeminiAsync(Handler handler, double? aspect) =>
        new GeminiImageGenerator(new HttpClient(handler), new ImageGenOptions())
            .GenerateAsync(new ImageGenRequest(ImageProviders.Gemini, "gemini-2.5-flash-image", "k", "a fox", [], AspectRatio: aspect), default);

    private static Task<ImageGenResponse> OpenAiAsync(Handler handler, double? aspect, params ImageReference[] refs) =>
        new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions())
            .GenerateAsync(new ImageGenRequest(ImageProviders.OpenAi, "gpt-image-2", "k", "a fox", refs, AspectRatio: aspect), default);

    [Theory]
    [InlineData(1.0, "1:1", "1024x1024")]
    [InlineData(0.5, "9:16", "1024x1536")]
    [InlineData(0.78, "4:5", "1024x1536")]
    [InlineData(1.5, "3:2", "1536x1024")]
    [InlineData(3.0, "21:9", "1536x1024")]
    public void PanelRatio_MapsToClosestSupportedRatio(double ratio, string gemini, string openAi)
    {
        ImageAspect.ForGemini(ratio).Should().Be(gemini);
        ImageAspect.ForOpenAi(ratio).Should().Be(openAi);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidRatio_LetsModelChoose(double? ratio)
    {
        ImageAspect.ForGemini(ratio).Should().BeNull();
        ImageAspect.ForOpenAi(ratio).Should().BeNull();
    }

    [Theory]
    [InlineData("""{"x":10,"y":20,"width":300,"height":600}""", 0.5)]
    [InlineData("""{"normalized":{"x":0,"y":0,"w":0.5,"h":0.25}}""", 600.0 / 450.0)]
    public void PanelAspectRatio_ReadsPanelBoxOnPage(string box, double expected) =>
        AiImageDraftRules.PanelAspectRatio(box, 1200, 1800).Should().BeApproximately(expected, 1e-9);

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"x":0,"y":0,"width":0,"height":0}""")]
    [InlineData("not json")]
    public void PanelNotPlaced_HasNoAspectRatio(string box) =>
        AiImageDraftRules.PanelAspectRatio(box, 1200, 1800).Should().BeNull("khung chưa đặt thì để model tự chọn, không đoán");

    [Fact]
    public async Task Gemini_SendsAspectRatioInImageConfig()
    {
        var handler = new Handler(_ => GeminiImage());

        (await GeminiAsync(handler, 0.5)).Succeeded.Should().BeTrue();

        JsonNode.Parse(handler.Bodies.Single()!)!["generationConfig"]!["imageConfig"]!["aspectRatio"]!.GetValue<string>().Should().Be("9:16");
    }

    [Fact]
    public async Task Gemini_WithoutAspectRatio_SendsNoImageConfig()
    {
        var handler = new Handler(_ => GeminiImage());

        (await GeminiAsync(handler, null)).Succeeded.Should().BeTrue();

        JsonNode.Parse(handler.Bodies.Single()!)!["generationConfig"]!["imageConfig"].Should().BeNull();
    }

    [Fact]
    public async Task Gemini_ModelRejectsImageConfig_RetriesOnceWithoutIt()
    {
        var handler = new Handler(body => body!.Contains("imageConfig")
            ? Json("""{"error":{"code":400,"status":"INVALID_ARGUMENT"}}""", HttpStatusCode.BadRequest)
            : GeminiImage());

        var result = await GeminiAsync(handler, 0.5);
        result.Succeeded.Should().BeTrue();
        result.WasDowngraded.Should().BeTrue();
        result.ActualWidth.Should().BeNull();
        result.ActualHeight.Should().BeNull();

        handler.Bodies.Should().HaveCount(2);
        handler.Bodies[1].Should().NotContain("imageConfig");
    }

    [Fact]
    public async Task OpenAi_SendsSize_OnGenerationsAndEdits()
    {
        var handler = new Handler(_ => OpenAiImage());
        var sheet = new ImageReference("Rin", "image/png", Convert.ToBase64String(Png));

        (await OpenAiAsync(handler, 1.5)).Succeeded.Should().BeTrue();
        (await OpenAiAsync(handler, 0.5, sheet)).Succeeded.Should().BeTrue();

        JsonNode.Parse(handler.Bodies[0]!)!["size"]!.GetValue<string>().Should().Be("1536x1024");
        handler.Bodies[1].Should().Contain("1024x1536", "images/edits gửi size trong form multipart");
    }

    [Fact]
    public async Task OpenAi_SizeRejected_RetriesOnceWithoutSize()
    {
        var handler = new Handler(body => body!.Contains("\"size\"")
            ? Json("""{"error":{"code":"invalid_value","param":"size"}}""", HttpStatusCode.BadRequest)
            : OpenAiImage());

        var result = await OpenAiAsync(handler, 1.5);
        result.Succeeded.Should().BeTrue();
        result.WasDowngraded.Should().BeTrue();

        handler.Bodies.Should().HaveCount(2);
        handler.Bodies[1].Should().NotContain("\"size\"");
    }

    [Fact]
    public async Task OpenAi_ModerationBlock_IsNotResentWithoutSize()
    {
        var handler = new Handler(_ => Json("""{"error":{"code":"moderation_blocked","param":null}}""", HttpStatusCode.BadRequest));

        var res = await OpenAiAsync(handler, 1.5);

        res.SafetyBlocked.Should().BeTrue();
        handler.Bodies.Should().ContainSingle("prompt bị chặn không gửi lại");
    }

    private static IImageGenerator Generator(string provider, Handler handler) =>
        provider == ImageProviders.Gemini
            ? new GeminiImageGenerator(new HttpClient(handler), new())
            : new OpenAiImageGenerator(new HttpClient(handler), new());

    [Theory]
    [InlineData(ImageProviders.Gemini, "aspectRatio")]
    [InlineData(ImageProviders.Gemini, "ASPECT_RATIO")]
    [InlineData(ImageProviders.Gemini, "IMAGECONFIG")]
    [InlineData(ImageProviders.Gemini, "image_config")]
    [InlineData(ImageProviders.OpenAi, "size")]
    public async Task StrictAspect_RejectsUnsupportedSizeWithoutRetry(string provider, string field)
    {
        var handler = new Handler(_ => Json($$$"""{"error":{"param":"{{{field}}}"}}""", HttpStatusCode.BadRequest));
        var result = await Generator(provider, handler).GenerateAsync(
            new(provider, "model", "k", "a fox", [], AspectRatio: 1.5, StrictAspect: true), default);

        handler.Bodies.Should().ContainSingle();
        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be("PROVIDER_ERROR");
        result.ErrorMessage.Should().Contain("tỉ lệ");
        result.WasDowngraded.Should().BeFalse();
    }

    [Theory]
    [InlineData("API_KEY_INVALID")]
    [InlineData("Invalid contents")]
    public async Task Gemini_StrictAspect_UnrelatedBadRequestReturnsGenericError(string message)
    {
        var handler = new Handler(_ => Json($$$"""{"error":{"message":"{{{message}}}"}}""", HttpStatusCode.BadRequest));
        var result = await Generator(ImageProviders.Gemini, handler).GenerateAsync(
            new(ImageProviders.Gemini, "model", "k", "a fox", [], AspectRatio: 1.5, StrictAspect: true), default);

        handler.Bodies.Should().ContainSingle();
        result.ErrorCode.Should().Be("PROVIDER_ERROR");
        result.ErrorMessage.Should().Contain("HTTP 400").And.NotContain("tỉ lệ").And.NotContain(message);
        result.WasDowngraded.Should().BeFalse();
    }

    [Theory]
    [InlineData(ImageProviders.Gemini)]
    [InlineData(ImageProviders.OpenAi)]
    public async Task GuideFrame_DescribesCellsAndReportsActualImageDimensions(string provider)
    {
        using var bitmap = new SkiaSharp.SKBitmap(31, 19);
        bitmap.Erase(SkiaSharp.SKColors.White);
        using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var b64 = Convert.ToBase64String(png.ToArray());
        var handler = new Handler(_ => provider == ImageProviders.Gemini
            ? Json($$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"data":"{{{b64}}}"}}]}}]}""")
            : Json($$$"""{"data":[{"b64_json":"{{{b64}}}"}]}"""));
        var result = await Generator(provider, handler).GenerateAsync(
            new(provider, "model", "k", "a fox", [new(ImageReference.GuideFrameLabel, "image/png", b64)],
                AspectRatio: 1, Tool: "LineArt"), default);

        var body = handler.Bodies.Single()!;
        body.Should().NotContain("LineArt");
        var prompt = provider == ImageProviders.Gemini
            ? JsonNode.Parse(body)!["contents"]![0]!["parts"]![0]!["text"]!.GetValue<string>()
            : body;
        prompt.Should().Contain("guide frame: the page layout. Draw each scene inside its own box").And.NotContain("character");
        result.ActualWidth.Should().Be(31);
        result.ActualHeight.Should().Be(19);
        result.WasDowngraded.Should().BeFalse();
    }

    [Theory]
    [InlineData(""","thoughtsTokenCount":300""", 1420)]
    [InlineData("", 1120)]
    public async Task Gemini_CountsThinkingTokensAsOutput(string thoughts, long expected)
    {
        var body = $$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"{{{Convert.ToBase64String(Png)}}}"}}]}}],"usageMetadata":{"promptTokenCount":200,"candidatesTokenCount":1120{{{thoughts}}}}}""";

        var r = await GeminiAsync(new Handler(_ => Json(body)), null);

        r.PromptTokens.Should().Be(200);
        r.CompletionTokens.Should().Be(expected);
    }
}
