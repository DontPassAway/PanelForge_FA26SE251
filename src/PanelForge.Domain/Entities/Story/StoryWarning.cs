namespace PanelForge.Domain.Entities.Story;

/// <summary>Cảnh báo không chặn của luật tuyến (L1, L9, L10).</summary>
public sealed record StoryWarning(string Code, string Message);

/// <summary>Vị trí theo thứ tự đọc (N3): số chương, rồi thứ tự dòng trong chương (LineOrder đã theo trang, khung). Null = cả chương.</summary>
public readonly record struct ReadingPosition(decimal ChapterNumber, int? LineOrder) : IComparable<ReadingPosition>
{
    public int CompareTo(ReadingPosition other)
    {
        var byChapter = ChapterNumber.CompareTo(other.ChapterNumber);
        if (byChapter != 0 || LineOrder is null || other.LineOrder is null) return byChapter;
        return LineOrder.Value.CompareTo(other.LineOrder.Value);
    }
}
