namespace PanelForge.Domain.Entities.Story;

/// <summary>Mục Series Bible liên quan tới tuyến (§7.2).</summary>
public class PlotThreadEntryLink
{
    public Guid ThreadId { get; private set; }
    public Guid BibleEntryId { get; private set; }

    private PlotThreadEntryLink() { }

    public PlotThreadEntryLink(Guid threadId, Guid bibleEntryId)
    {
        ThreadId = threadId;
        BibleEntryId = bibleEntryId;
    }
}
