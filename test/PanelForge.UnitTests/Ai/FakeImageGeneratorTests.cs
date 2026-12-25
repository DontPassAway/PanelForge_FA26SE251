using FluentAssertions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Ai;

public class FakeImageGeneratorTests
{
    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Staging", true, false)]
    public void Factory_OnlyAllowsKeylessDemoInDevelopment(string environment, bool flag, bool fake)
    {
        var host = Mock.Of<IHostEnvironment>(h => h.EnvironmentName == environment);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(h => h.CreateClient(ImageGeneratorFactory.HttpClientName)).Returns(() => new HttpClient());
        var factory = new ImageGeneratorFactory(http.Object, Options.Create(new ImageGenOptions { UseFakeGenerator = flag }), host);
        var reference = new ImageReference("ref", "image/png", "AQ==");
        var req = new ImageGenRequest(ImageProviders.Gemini, "model", null, "fox", Enumerable.Repeat(reference, 8).ToArray());

        (factory.Create(req.Provider) is FakeImageGenerator).Should().Be(fake);
        (factory.Create(ImageProviders.OpenAi) is FakeImageGenerator).Should().Be(fake);
        factory.Create("unknown").Should().BeNull();
        factory.AcceptsInput(req).Should().Be(fake);
        factory.AcceptsInput(req with { ApiKey = "k" }).Should().BeTrue();
        factory.AcceptsInput(req with { ApiKey = "k", References = [.. req.References, reference] }).Should().BeFalse();
    }

    [Theory]
    [InlineData(ImageProviders.Gemini, "TextToImage", 0.5, 864, 1536, 241)]
    [InlineData(ImageProviders.Gemini, "LineArt", 3.0, 1536, 658, 255)]
    [InlineData(ImageProviders.OpenAi, "FlatColor", 0.5, 1024, 1536, 255)]
    [InlineData(ImageProviders.OpenAi, null, null, 1536, 1536, 222)]
    [InlineData(ImageProviders.Gemini, "unknown", null, 1536, 1536, 222)]
    public async Task Demo_UsesProviderAspectAndStageSample(string provider, string? tool, double? aspect,
        int width, int height, int skyRed)
    {
        var generator = new FakeImageGenerator();
        var request = new ImageGenRequest(provider, "model", null, "fox", [], AspectRatio: aspect, Tool: tool);
        var result = await generator.GenerateAsync(request, default);
        result.Succeeded.Should().BeTrue();
        result.PromptTokens.Should().Be(100);
        result.CompletionTokens.Should().Be(200);
        result.ActualWidth.Should().Be(width);
        result.ActualHeight.Should().Be(height);
        result.WasDowngraded.Should().BeFalse();
        using var bitmap = SKBitmap.Decode(Convert.FromBase64String(result.ImageBase64!));
        (bitmap.Width, bitmap.Height).Should().Be((width, height));
        var pixels = bitmap.Pixels;
        pixels.Count(p => p.Red == skyRed).Should().BeGreaterThan(pixels.Length / 10);
        pixels.Any(p => p.Red != p.Green || p.Green != p.Blue).Should().Be(tool == "FlatColor");
    }

    [Fact]
    public async Task Demo_RepeatedPromptChangesCentralPanel()
    {
        var generator = new FakeImageGenerator();
        var request = new ImageGenRequest(ImageProviders.Gemini, "model", null, "fox", []);
        var first = await generator.GenerateAsync(request, default);
        var second = await generator.GenerateAsync(request, default);
        using var a = SKBitmap.Decode(Convert.FromBase64String(first.ImageBase64!));
        using var b = SKBitmap.Decode(Convert.FromBase64String(second.ImageBase64!));
        var center = SKRectI.Create((a.Width - 256) / 2, (a.Height - 256) / 2, 256, 256);
        using var panelA = new SKBitmap();
        using var panelB = new SKBitmap();
        a.ExtractSubset(panelA, center).Should().BeTrue();
        b.ExtractSubset(panelB, center).Should().BeTrue();
        panelA.Pixels.SequenceEqual(panelB.Pixels).Should().BeFalse();
    }
}
