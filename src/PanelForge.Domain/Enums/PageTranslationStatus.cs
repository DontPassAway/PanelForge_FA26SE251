namespace PanelForge.Domain.Enums;

/// <summary>
/// TASK-10.6: Trạng thái thẩm định bản dịch theo từng trang của một ấn bản.
/// </summary>
public enum PageTranslationStatus
{
    NotStarted = 0,
    InProgress = 1,
    Submitted = 2,
    Approved = 3,
    ReworkRequired = 4
}
