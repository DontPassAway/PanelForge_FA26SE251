namespace PanelForge.Domain.Enums;

/// <summary>SWS-D15: phạm vi khoá Duyệt của một Series. Producer chọn theo Series.</summary>
public enum ReviewerLockPolicy
{
    /// <summary>Mặc định: đã duyệt ở Series thì không nhận việc sản xuất ở cả Series.</summary>
    SeriesScoped = 0,
    /// <summary>Chỉ khoá việc sản xuất ở chương người đó đã duyệt; khe sản xuất mặc định cấp Series vẫn bị khoá.</summary>
    ChapterScoped = 1
}
