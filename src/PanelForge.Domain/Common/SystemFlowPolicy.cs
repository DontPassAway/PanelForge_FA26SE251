using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Common;

/// <summary>
/// Quyết định 2026-12-10: mọi Studio và Series chạy cùng một luồng. Producer không tự cấu hình automation,
/// ngôn ngữ phát hành hay cách dịch; các giá trị dưới đây thay cho cấu hình riêng trước đây.
/// </summary>
public static class SystemFlowPolicy
{
    /// <summary>Mẫu quy trình duy nhất cho mọi Series.</summary>
    public const string PipelineTemplateCode = "STANDARD_MANGA";

    /// <summary>R1: duyệt xong thì tự giao công đoạn kế tiếp, giữ người đã làm trang ở công đoạn trước.</summary>
    public static readonly AutoAssignMode AssignMode = AutoAssignMode.KeepPageOwner;

    /// <summary>Mọi Series phát hành đủ ba ngôn ngữ (BR-34).</summary>
    public static IReadOnlyList<string> ReleaseLanguages => ContentLanguages.All;
}
