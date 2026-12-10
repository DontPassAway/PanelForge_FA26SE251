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

    /// <summary>R3: nhắc trước hạn bao nhiêu giờ.</summary>
    public static readonly int ReminderLeadHours = 24;

    /// <summary>R3: quá hạn bao nhiêu giờ thì báo thêm Producer/Owner.</summary>
    public static readonly int EscalationHours = 24;

    /// <summary>Dịch luôn có hai chế độ song song: nhập tay và gợi ý AI kèm ngữ cảnh Bible; người dịch quyết định.</summary>
    public static readonly TranslationSettings Translation = new(TranslationStrategy.Ai, UseBibleContext: true);

    /// <summary>Mọi Series phát hành đủ ba ngôn ngữ (BR-34).</summary>
    public static IReadOnlyList<string> ReleaseLanguages => ContentLanguages.All;
}
