using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Story;

/// <summary>Dấu mốc của tuyến (§7.4). Chỉ thêm; ghi sai thì rút lại bằng cờ (§11-A1). Giữ QuotedText nên vẫn đúng khi dòng bị xoá.</summary>
public class PlotThreadBeat
{
    public const int QuoteMaxLength = 300;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ThreadId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid? ScriptLineId { get; private set; }
    public string? QuotedText { get; private set; }
    public PlotBeatKind BeatKind { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime? RetractedAt { get; private set; }
    public Guid? RetractedBy { get; private set; }
    public string? RetractedReason { get; private set; }

    public bool IsLive => RetractedAt is null;

    private PlotThreadBeat() { }

    internal PlotThreadBeat(Guid threadId, PlotBeatKind kind, Guid chapterId, Guid? scriptLineId, string? quotedText, Guid createdBy)
    {
        ThreadId = threadId;
        BeatKind = kind;
        ChapterId = chapterId;
        ScriptLineId = scriptLineId;
        QuotedText = quotedText;
        CreatedBy = createdBy;
    }

    internal void Retract(Guid userId, string reason)
    {
        RetractedAt = DateTime.UtcNow;
        RetractedBy = userId;
        RetractedReason = reason;
    }
}
