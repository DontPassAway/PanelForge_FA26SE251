namespace PanelForge.Domain.Enums;

/// <summary>ASG-09/10: cách Producer chia việc sản xuất ở Gate 1.</summary>
public enum ProductionSplitMode
{
    /// <summary>Các công đoạn Artist dùng chung người và cách chia trang.</summary>
    ByPage,
    /// <summary>Mỗi công đoạn một người làm cả chương.</summary>
    ByStage,
    /// <summary>Từng công đoạn tự chọn danh sách người.</summary>
    Combined
}
