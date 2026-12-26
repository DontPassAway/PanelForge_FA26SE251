namespace PanelForge.Domain.Enums;

/// <summary>ASG-11: lý do chuyển ô đang làm dở sang người khác (ghi vào nhật ký, báo cho hai bên).</summary>
public enum HandoverReason
{
    Absent,
    Slow,
    Quality,
    Other,
    /// <summary>Người giữ việc đã rời Studio hoặc Series (UHC-07, UHC-08).</summary>
    MemberLeft
}

/// <summary>ASG-11: người nhận làm tiếp bản đang có, hoặc làm lại từ bản đã duyệt của công đoạn trước (bản cũ vẫn giữ trong lịch sử).</summary>
public enum HandoverTakeover
{
    Continue,
    Restart
}
