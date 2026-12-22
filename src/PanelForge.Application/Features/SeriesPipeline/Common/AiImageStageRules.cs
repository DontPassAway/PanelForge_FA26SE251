using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesPipeline.Common;

/// <summary>Luật gắn công cụ AI sinh ảnh cho chuỗi bước của một pipeline (KE_HOACH_AI_SINH_ANH mục 4, luật 3).</summary>
public static class AiImageStageRules
{
    /// <summary>
    /// Lỗi cấu hình của cả chuỗi, null nếu hợp lệ. Chỉ xét bước đang bật (Manga không có Color thì chuỗi dừng ở Ink):
    /// tối đa một bước Tạo ảnh từ chữ và nó phải đứng trước mọi bước Lên nét / Tô phẳng; công cụ biến đổi cần một bước trước
    /// để lấy bản đã duyệt.
    /// </summary>
    public static string? ChainError(IEnumerable<PipelineStage> stages)
    {
        var enabled = stages.Where(s => s.IsEnabled).OrderBy(s => s.StageOrder).ToList();
        var textToImage = enabled.Where(s => s.AiImageTool == AiImageTool.TextToImage).ToList();
        if (textToImage.Count > 1)
            return "Chỉ một bước được gắn Tạo ảnh từ chữ (bước đầu chuỗi vẽ).";

        for (var i = 0; i < enabled.Count; i++)
        {
            var stage = enabled[i];
            if (stage.AiImageTool is not (AiImageTool.LineArt or AiImageTool.FlatColor)) continue;
            if (i == 0)
                return $"Bước {stage.Name} không có bước trước để lấy bản đã duyệt, không gắn được {Label(stage.AiImageTool)}.";
            if (textToImage.Count == 1 && textToImage[0].StageOrder > stage.StageOrder)
                return "Tạo ảnh từ chữ phải ở bước đầu chuỗi, trước các bước Lên nét / Tô phẳng.";
        }
        return null;
    }

    /// <summary>Lỗi khi Producer gắn công cụ đang tắt; null nếu không đổi công cụ hoặc công cụ đang bật.</summary>
    public static string? DisabledToolError(AiImageTool? requested, AiImageTool current, IReadOnlyCollection<AiImageTool>? disabledTools) =>
        requested is { } tool && tool != current && disabledTools?.Contains(tool) == true
            ? $"Công cụ \"{Label(tool)}\" đang tạm tắt (chưa đạt ngưỡng chất lượng), chưa gắn vào bước được."
            : null;

    public static AiImageTool ToolForStage(string slug) => slug switch
    {
        "pencil" => AiImageTool.TextToImage,
        "ink" => AiImageTool.LineArt,
        "color" => AiImageTool.FlatColor,
        _ => AiImageTool.None
    };

    public static string Label(AiImageTool tool) => tool switch
    {
        AiImageTool.TextToImage => "Tạo ảnh từ chữ",
        AiImageTool.LineArt => "Lên nét",
        AiImageTool.FlatColor => "Tô phẳng",
        _ => "không có công cụ"
    };

    /// <summary>Mặc định cho pipeline mới dựng từ template (Series mới vẫn ở mức AI Tắt nên chưa có tác dụng tới khi Producer bật).</summary>
    /// <param name="disabledTools">Công cụ đang tắt (<c>AiService:DisabledImageTools</c>): bước mặc định gắn công cụ đó thì để None.</param>
    public static void ApplyDefaults(IEnumerable<PipelineStage> stages, IReadOnlyCollection<AiImageTool>? disabledTools = null)
    {
        foreach (var stage in stages)
        {
            if (stage.Slug is "pencil" or "thumbnail" or "ink" or "color" or "letter" or "lettering")
            {
                var tool = stage.Slug == "thumbnail" ? AiImageTool.TextToImage : ToolForStage(stage.Slug);
                stage.SetAiImage(tool, tool != AiImageTool.TextToImage);
            }
            if (disabledTools?.Contains(stage.AiImageTool) == true) stage.SetAiImage(AiImageTool.None, stage.AiPixelsInFinal);
        }
    }
}
