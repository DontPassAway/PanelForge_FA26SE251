using FluentAssertions;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>KE_HOACH_AI_SINH_ANH mục 4 luật 3: Tạo ảnh từ chữ ở bước đầu chuỗi, công cụ biến đổi cần bước trước.</summary>
public sealed class AiImageStageRulesTests
{
    private static List<PipelineStage> Stages(params AiImageTool[] tools)
    {
        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "P", null, Guid.NewGuid(), false);
        return tools.Select((t, i) =>
        {
            var s = pipeline.AddStage($"S{i + 1}", $"s{i + 1}", i + 1);
            s.SetAiImage(t, false);
            return s;
        }).ToList();
    }

    [Fact]
    public void ValidChain_TextToImageThenLineArtThenFlatColor() =>
        AiImageStageRules.ChainError(Stages(AiImageTool.TextToImage, AiImageTool.LineArt, AiImageTool.FlatColor)).Should().BeNull();

    [Fact]
    public void TwoTextToImageStages_Rejected() =>
        AiImageStageRules.ChainError(Stages(AiImageTool.TextToImage, AiImageTool.TextToImage)).Should().NotBeNull();

    [Fact]
    public void TextToImageAfterLineArt_Rejected() =>
        AiImageStageRules.ChainError(Stages(AiImageTool.None, AiImageTool.LineArt, AiImageTool.TextToImage)).Should().NotBeNull();

    [Fact]
    public void TransformToolOnFirstStage_Rejected() =>
        AiImageStageRules.ChainError(Stages(AiImageTool.FlatColor, AiImageTool.None)).Should().NotBeNull();

    [Fact]
    public void DisabledStagesAreIgnored()
    {
        var stages = Stages(AiImageTool.TextToImage, AiImageTool.TextToImage);
        stages[1].SetEnabled(false);
        AiImageStageRules.ChainError(stages).Should().BeNull();
    }
}
