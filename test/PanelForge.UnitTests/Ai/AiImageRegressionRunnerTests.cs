using FluentAssertions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>Bộ kiểm hồi quy AI sinh ảnh (KE_HOACH mục 17, TASK-425.21): prompt như nháp thật, ảnh đầu vào đứng đầu, lưu ảnh + p50/p95.</summary>
public sealed class AiImageRegressionRunnerTests : IDisposable
{
    private const string Png1x1 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    private readonly string _dir = Directory.CreateTempSubdirectory("pf-regression-").FullName;
    private readonly AiAgentSettings _settings = new();
    private readonly Mock<IAiClient> _ai = new();
    private readonly List<ImageGenRequest> _calls = [];

    public AiImageRegressionRunnerTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "input"));
        File.WriteAllBytes(Path.Combine(_dir, "input", "pencil.png"), Convert.FromBase64String(Png1x1));
        _ai.Setup(a => a.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => _calls.Add(r))
            .ReturnsAsync(new ImageGenResponse(true, Png1x1, "image/png", false, null, null, DateTime.UtcNow, DateTime.UtcNow, null, null));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Manifest(string json)
    {
        var path = Path.Combine(_dir, "manifest.json");
        File.WriteAllText(path, json);
        return path;
    }

    private Task<int> RunAsync(string manifest, bool dryRun = false, string? key = "test-key") =>
        AiImageRegressionRunner.RunAsync(_ai.Object, _settings,
            new AiImageRegressionRunner.Options(manifest, Path.Combine(_dir, "out"), "model-x", key, dryRun), TextWriter.Null, default);

    private const string TwoSamples = """
        [ { "id": "t2i", "tool": "TextToImage", "scene": "A rooftop at sunset." },
          { "id": "ink", "tool": "LineArt", "inputImage": "input/pencil.png" } ]
        """;

    [Fact]
    public async Task Run_UsesProductionPrompt_InputFirst_SavesImagesCsvAndPercentiles()
    {
        (await RunAsync(Manifest(TwoSamples))).Should().Be(0);

        _calls.Should().HaveCount(2);
        _calls.Should().OnlyContain(c => c.Model == "model-x" && c.Provider == ImageProviders.Gemini && c.ApiKey == "test-key");
        _calls[1].References.Should().ContainSingle().Which.Label.Should().Be("input");
        _calls[1].Prompt.Should().Be(AiImageRegressionRunner.BuildPrompt(
            new AiImageRegressionRunner.Sample("ink", AiImageTool.LineArt, "input/pencil.png"), _settings.ThumbnailStylePrefix).Prompt);

        var run = Directory.GetDirectories(Path.Combine(_dir, "out")).Should().ContainSingle().Subject;
        File.Exists(Path.Combine(run, "t2i.png")).Should().BeTrue();
        File.Exists(Path.Combine(run, "ink.png")).Should().BeTrue();
        File.ReadAllText(Path.Combine(run, "ink.prompt.txt")).Should().StartWith("line-art@1");
        File.ReadAllLines(Path.Combine(run, "results.csv")).Should().HaveCount(3);
        File.ReadAllText(Path.Combine(run, "summary.txt")).Should().Contain("LineArt [line-art@1]: 1/1").And.Contain("p95");
    }

    [Fact]
    public async Task DryRun_PrintsPromptsWithoutCallingAiOrNeedingKey()
    {
        (await RunAsync(Manifest(TwoSamples), dryRun: true, key: null)).Should().Be(0);

        _calls.Should().BeEmpty();
        Directory.Exists(Path.Combine(_dir, "out")).Should().BeFalse();
    }

    [Fact]
    public async Task InvalidManifest_OrMissingKey_ExitsWithOne_WithoutCalls()
    {
        (await RunAsync(Manifest("""[ { "id": "flat", "tool": "FlatColor" }, { "id": "flat", "tool": "TextToImage" } ]"""))).Should().Be(1);
        (await RunAsync(Manifest(TwoSamples), key: null)).Should().Be(1);
        _calls.Should().BeEmpty();

        AiImageRegressionRunner.Validate([new("flat", AiImageTool.FlatColor), new("flat", AiImageTool.TextToImage)], _dir)
            .Should().HaveCount(3, "FlatColor thiếu ảnh đầu vào, trùng id, TextToImage thiếu scene");
    }

    [Theory]
    [InlineData(0.5, 3)]
    [InlineData(0.95, 5)]
    public void Percentile_IsNearestRank(double p, long expected) =>
        AiImageRegressionRunner.Percentile([1, 2, 3, 4, 5], p).Should().Be(expected);
}
