namespace PanelForge.Domain.Entities.Story;

public enum ChapterSummarySource { Manual, AiAccepted }

public sealed class ChapterSummary
{
    public Guid ChapterId { get; private set; }
    public Guid ScriptVersionId { get; private set; }
    public string Text { get; private set; } = "";
    public ChapterSummarySource Source { get; private set; }
    public Guid? SourceSuggestionId { get; private set; }
    public Guid UpdatedBy { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public uint RowVersion { get; private set; }

    private ChapterSummary() { }
    public ChapterSummary(Guid chapterId, Guid version, string text, ChapterSummarySource source, Guid? suggestion, Guid user)
    {
        if (chapterId == Guid.Empty) throw new ArgumentException("Chapter is required.");
        ChapterId = chapterId;
        Update(version, text, source, suggestion, user);
    }

    public void Update(Guid version, string text, ChapterSummarySource source, Guid? suggestion, Guid user)
    {
        if (version == Guid.Empty || user == Guid.Empty) throw new ArgumentException("Version and author are required.");
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 2000)
            throw new ArgumentException("Summary must contain 1 to 2000 characters.");
        if (!Enum.IsDefined(source) || (source == ChapterSummarySource.AiAccepted) != suggestion.HasValue || suggestion == Guid.Empty)
            throw new ArgumentException("A suggestion ID is required only for an AI recap.");
        ScriptVersionId = version;
        Text = trimmed;
        Source = source;
        SourceSuggestionId = suggestion;
        UpdatedBy = user;
        UpdatedAt = DateTime.UtcNow;
    }
}
