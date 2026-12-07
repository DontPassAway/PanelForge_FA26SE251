namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>Signals committed chapter changes. Clients reload the current state through authorized APIs.</summary>
public interface IChapterChangePublisher
{
    Task PublishAsync(IReadOnlyCollection<Guid> chapterIds);
}
