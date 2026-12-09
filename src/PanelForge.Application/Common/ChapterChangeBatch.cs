using MediatR;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.Application.Common;

/// <summary>Coalesces committed changes across the saves of a successful MediatR operation.</summary>
public sealed class ChapterChangeBatch(IChapterChangePublisher? publisher = null)
{
    private HashSet<Guid>? _active;

    public Task RecordAsync(IReadOnlyCollection<Guid> chapterIds)
    {
        if (publisher is null || chapterIds.Count == 0) return Task.CompletedTask;
        if (_active is null) return publisher.PublishAsync(chapterIds);

        _active.UnionWith(chapterIds);
        return Task.CompletedTask;
    }

    internal async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        if (publisher is null) return await operation();

        var parent = _active;
        var changes = new HashSet<Guid>();
        _active = changes;
        T result;
        try
        {
            result = await operation();
        }
        catch (OperationCanceledException)
        {
            // A disconnected caller cannot invalidate writes that already committed.
            _active = parent;
            await RecordAsync(changes);
            throw;
        }
        finally
        {
            _active = parent;
        }

        if (result is not IOperationResult { IsSuccess: false })
            await RecordAsync(changes);

        return result;
    }
}

public sealed class ChapterChangeBehavior<TRequest, TResponse>(ChapterChangeBatch changes)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
        => changes.RunAsync(() => next());
}
