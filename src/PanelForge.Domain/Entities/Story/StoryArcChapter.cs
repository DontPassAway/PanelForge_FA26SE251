namespace PanelForge.Domain.Entities.Story;

/// <summary>Chương thuộc arc (A6). Tạo qua <see cref="StoryArc.Link"/>.</summary>
public class StoryArcChapter
{
    public Guid StoryArcId { get; private set; }
    public Guid ChapterId { get; private set; }

    private StoryArcChapter() { }

    internal StoryArcChapter(Guid storyArcId, Guid chapterId)
    {
        StoryArcId = storyArcId;
        ChapterId = chapterId;
    }
}
