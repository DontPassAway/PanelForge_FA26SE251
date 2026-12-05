using System.Text.Json;
using PanelForge.Application.Features.Assignments.Models;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>ASG-10: kế hoạch chia việc Gate 1 lưu ở <c>chapters.split_plan</c>, R1 đọc lại để giao công đoạn sau.</summary>
public static class ChapterSplitPlan
{
    public static string Write(IReadOnlyList<ProductionStageAssignmentRequest> plan) => JsonSerializer.Serialize(plan);

    public static IReadOnlyList<ProductionStageAssignmentRequest> Read(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<ProductionStageAssignmentRequest>>(json) ?? [];

    /// <summary>Người được kế hoạch giao trang <paramref name="pageNumber"/> của công đoạn <paramref name="stageId"/>.</summary>
    public static ProductionStageAssignmentRequest? For(IReadOnlyList<ProductionStageAssignmentRequest> plan, Guid stageId, int pageNumber) =>
        plan.FirstOrDefault(a => a.PipelineStageId == stageId && a.PageFrom <= pageNumber && pageNumber <= a.PageTo);
}
