using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Story;

/// <summary>
/// Arc của Series (spec V3 §7.2–7.3). Quyền đóng / mở lại chỉ của Writer (A5) do handler kiểm;
/// entity giữ luật trạng thái và độ dài (T3). Lỗi dữ liệu: <see cref="ArgumentException"/>; sai trạng thái:
/// <see cref="InvalidOperationException"/>.
/// </summary>
public class StoryArc : BaseEntity
{
    public const int TitleMaxLength = 150;
    public const int GoalMaxLength = 500;
    public const int ReasonMaxLength = 500;

    public Guid SeriesId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public int Order { get; private set; }
    public string? Goal { get; private set; }
    public StoryArcStatus Status { get; private set; } = StoryArcStatus.Planned;
    /// <summary>A3: lý do của lần mở lại gần nhất. Lịch sử đầy đủ nằm ở StoryRevision (P1).</summary>
    public string? ReopenReason { get; private set; }
    public uint RowVersion { get; private set; }

    private StoryArc() { }

    public static StoryArc Create(Guid seriesId, string title, string? goal, int order)
    {
        var arc = new StoryArc { SeriesId = seriesId, Order = order };
        arc.UpdateDetails(title, goal);
        return arc;
    }

    public void UpdateDetails(string title, string? goal)
    {
        title = title?.Trim() ?? string.Empty;
        if (title.Length == 0) throw new ArgumentException("Tên arc không được để trống.", nameof(title));
        if (title.Length > TitleMaxLength) throw new ArgumentException($"Tên arc tối đa {TitleMaxLength} ký tự.", nameof(title));
        goal = string.IsNullOrWhiteSpace(goal) ? null : goal.Trim();
        if (goal?.Length > GoalMaxLength) throw new ArgumentException($"Mục tiêu arc tối đa {GoalMaxLength} ký tự.", nameof(goal));
        Title = title;
        Goal = goal;
    }

    public void MoveTo(int order) => Order = order;

    /// <summary>COL-04: chép arc sang Series khác ở trạng thái Planned; chương nhập chưa Frozen nên không giữ Closed (A2).</summary>
    public StoryArc CopyTo(Guid seriesId) => Create(seriesId, Title, Goal, Order);

    /// <summary>A6: chương thuộc 0..n arc, cùng Series. Arc đã đóng phải mở lại trước khi đổi danh sách chương (giữ A2).</summary>
    public StoryArcChapter Link(Chapter chapter)
    {
        if (chapter.SeriesId != SeriesId) throw new ArgumentException("Chương không thuộc Series của arc.", nameof(chapter));
        EnsureChaptersEditable();
        return new StoryArcChapter(Id, chapter.Id);
    }

    public void EnsureChaptersEditable()
    {
        if (Status == StoryArcStatus.Closed)
            throw new InvalidOperationException($"Arc \"{Title}\" đã đóng; mở lại arc trước khi đổi chương.");
    }

    /// <summary>A2: arc có ít nhất một chương và mọi chương đã Frozen. <paramref name="chapters"/> = chương còn hiệu lực (không Archived).</summary>
    public void Close(IReadOnlyCollection<Chapter> chapters)
    {
        EnsureCanClose(chapters);
        Status = StoryArcStatus.Closed;
    }

    /// <summary>Kiểm A2 mà không đổi trạng thái (handler kiểm L13 xong mới đóng).</summary>
    public void EnsureCanClose(IReadOnlyCollection<Chapter> chapters)
    {
        if (Status == StoryArcStatus.Closed) throw new InvalidOperationException("Arc đã đóng.");
        if (chapters.Count == 0) throw new InvalidOperationException("Arc chưa có chương nào, chưa đóng được.");
        var open = chapters.Where(c => c.ScriptStatus != ScriptStatus.Frozen).Select(c => c.ChapterNumber).OrderBy(n => n).ToList();
        if (open.Count > 0)
            throw new InvalidOperationException($"Còn chương chưa Frozen: {string.Join(", ", open)}.");
    }

    /// <summary>WQ2: Gate 1 của một chương trong arc chuyển arc Planned → Active. Trạng thái khác giữ nguyên.</summary>
    public bool Activate()
    {
        if (Status != StoryArcStatus.Planned) return false;
        Status = StoryArcStatus.Active;
        return true;
    }

    /// <summary>A3: Closed → Active, lý do bắt buộc.</summary>
    public void Reopen(string reason)
    {
        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length == 0) throw new ArgumentException("Cần lý do để mở lại arc.", nameof(reason));
        if (reason.Length > ReasonMaxLength) throw new ArgumentException($"Lý do tối đa {ReasonMaxLength} ký tự.", nameof(reason));
        if (Status != StoryArcStatus.Closed) throw new InvalidOperationException("Chỉ mở lại được arc đã đóng.");
        Status = StoryArcStatus.Active;
        ReopenReason = reason;
    }
}
